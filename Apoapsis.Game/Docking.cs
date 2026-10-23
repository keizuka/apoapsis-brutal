using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Données d'approche entre notre port et le port libre le plus proche de la cible.</summary>
public readonly record struct ApproachInfo(
    DockingPortModule Own,
    DockingPortModule Port,
    DVec3 Offset,       // repère de notre port : x droite, y devant, z haut (m)
    double Distance,
    double Closing,     // > 0 : on se rapproche (m/s)
    DVec3 RelativeVelocity,
    double AngleDeg,    // désalignement des axes
    (double X, double Z) AxisError);

/// <summary>
/// Amarrage en vol (port de <c>docking.gd</c>) : entre le vaisseau actif et les
/// autres vaisseaux proches, deux ports libres à moins de 1,5 m et 25° s'attirent
/// doucement (force et couple d'alignement sur le vaisseau actif — l'autre est sur
/// rails) ; sous les seuils de capture des deux ports, les vaisseaux fusionnent.
/// </summary>
public static class Docking
{
    public const double AttractRange = 1.5;
    public static readonly double AttractAngle = 25.0 * Math.PI / 180.0;

    /// <summary>Raideur de l'attraction (N par mètre d'écart, comme le jeu Godot × masse réduite).</summary>
    public const double AttractStiffness = 0.02; // s⁻² : accélération par mètre d'écart

    /// <summary>Un pas d'amarrage ; renvoie le vaisseau absorbé (à retirer), ou null.</summary>
    public static Vessel? Update(Vessel active, IEnumerable<Vessel> others)
    {
        foreach (var other in others)
        {
            if (other.RefBody != active.RefBody || other.Parts.Count == 0)
                continue;
            if ((other.Position - active.Position).Length() > 500.0)
                continue;

            foreach (var a in active.Ports)
            {
                if (!a.IsFree)
                    continue;
                foreach (var b in other.Ports)
                {
                    if (!b.IsFree)
                        continue;

                    var faceA = active.PortFace(a);
                    var faceB = other.PortFace(b);
                    var d = faceB - faceA;
                    var dist = d.Length();
                    if (dist > AttractRange)
                        continue;

                    var axisA = active.PortAxis(a);
                    var axisB = other.PortAxis(b);
                    var angle = Angle(axisA, -axisB);
                    if (angle > AttractAngle)
                        continue;

                    var rel = (other.PortVelocity(b) - active.PortVelocity(a)).Length();
                    if (dist < Math.Min(a.CaptureRange, b.CaptureRange)
                        && angle < Math.Min(a.CaptureAngle, b.CaptureAngle)
                        && rel < Math.Min(a.CaptureSpeed, b.CaptureSpeed))
                    {
                        active.Merge(a, other, b);
                        return other;
                    }

                    // Attraction douce : rapproche et aligne les ports (seul l'actif bouge).
                    var falloff = 1.0 - dist / AttractRange;
                    active.AddForceAt(d * (AttractStiffness * active.Mass * falloff), faceA);
                    var align = axisA.Cross(-axisB);
                    active.AddTorque(align * (active.Inertia.X * 0.05 * falloff));
                }
            }
        }
        return null;
    }

    /// <summary>Approche du port libre le plus proche de <paramref name="target"/> (null : pas de paire libre).</summary>
    public static ApproachInfo? Approach(Vessel active, Vessel target)
    {
        if (target.RefBody != active.RefBody)
            return null;
        var mine = active.Ports.Where(p => p.DockedTo is null).ToList();
        var theirs = target.Ports.Where(p => p.DockedTo is null).ToList();
        if (mine.Count == 0 || theirs.Count == 0)
            return null;

        var best = (A: mine[0], B: theirs[0], D: double.PositiveInfinity);
        foreach (var a in mine)
            foreach (var b in theirs)
            {
                var dd = (target.PortFace(b) - active.PortFace(a)).Length();
                if (dd < best.D)
                    best = (a, b, dd);
            }

        var (own, port, _) = best;
        var q = active.Attitude * own.Part.Rotation; // x droite, y axe du port, z haut
        var offset = q.RotateInverse(target.PortFace(port) - active.PortFace(own));
        var rv = q.RotateInverse(target.PortVelocity(port) - active.PortVelocity(own));
        var axisErr = q.RotateInverse(-target.PortAxis(port));
        return new ApproachInfo(own, port, offset, offset.Length(), -rv.Y, rv,
            Angle(active.PortAxis(own), -target.PortAxis(port)) * 180.0 / Math.PI, (axisErr.X, axisErr.Z));
    }

    private static double Angle(DVec3 a, DVec3 b) => Math.Acos(Math.Clamp(a.Dot(b), -1.0, 1.0));
}
