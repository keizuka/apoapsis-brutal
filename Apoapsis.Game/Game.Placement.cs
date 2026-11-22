using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Pose guidée des structures au sol : emprise (rayon de la dalle d'un bâtiment), refus d'une pose qui en chevauche
/// une autre ou sort de portée, aimantation sur la structure voisine (même cap à 90° près, décalage arrondi au
/// mètre dans ses axes), cap d'une structure posée ; on ne traverse pas les bâtiments (volumes pleins).
/// </summary>
public sealed partial class Game
{
    /// <summary>Portée de l'aimantation : une structure dont le centre est à moins de ce rayon (m) sert de repère.</summary>
    public const double SnapRange = 45.0;

    /// <summary>Part des deux emprises en dessous de laquelle deux structures se chevauchent (les dalles sont rectangulaires).</summary>
    private const double OverlapFactor = 0.55;

    /// <summary>Rayon d'emprise au sol d'une pièce posée seule sur l'astre <paramref name="bodyId"/> (m).</summary>
    public static double Footprint(Part part, string? bodyId) =>
        PartModel.ForGround(part, bodyId)?.Footprint() ?? Math.Max(part.MaxRadius, part.Shape == "box" ? Math.Max(part.SizeX, part.SizeZ) * 0.5 : 0.0);

    /// <summary>Rayon d'emprise au sol d'une structure ou d'un vaisseau posé (m).</summary>
    public static double Footprint(Vessel v) =>
        PartModel.BuildingOf(v, v.Parts[0])?.Footprint() ?? Math.Max(v.BoundingRadius, 1.0);

    /// <summary>
    /// Raison pour laquelle <paramref name="part"/> ne peut pas se poser au point du sol <paramref name="ground"/>
    /// (repère du corps) : hors de portée, ou sur une autre structure ; "" si la place est libre.
    /// <paramref name="moving"/> : la structure qu'on déplace (ignorée).
    /// </summary>
    public string PlacementProblem(Part part, DVec3 ground, bool fromMap = false, Vessel? moving = null)
    {
        if ((fromMap ? OutOfMapReach(ground) : OutOfReach(ground)) is { Length: > 0 } far)
            return far;
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, System.Ut);
        var mine = Footprint(part, body.Id);
        foreach (var o in Structures().Append(Vessel))
        {
            if (o == moving || !o.Landed || o.RefBody != body || o.Parts is [{ Id: "astronaute" }])
                continue;
            var at = frame.ToBody(o.Position);
            var gap = Arc(at, ground);
            if (gap < OverlapFactor * (mine + Footprint(o)))
                return $"Trop près de {o.Name} ({gap:0} m) : il faut de la place pour la dalle.";
        }
        return "";
    }

    /// <summary>Cap d'une structure posée (°, 0 = est, sens trigonométrique vu du ciel) : axe X de sa première pièce.</summary>
    public double HeadingOf(Vessel v)
    {
        if (StationPart(v) is not null && v.Parts.Count == 1)
            return StationHeading(v);
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        var at = frame.ToBody(v.Position);
        var x = frame.ToBody(v.Attitude.Rotate(v.Parts[0].Rotation.Rotate(DVec3.UnitX)));
        var (east, north) = Compass(at);
        return (Math.Atan2(x.Dot(north), x.Dot(east)) * 180.0 / Math.PI + 360.0) % 360.0;
    }

    /// <summary>
    /// Aimantation : si une structure est à moins de <see cref="SnapRange"/> m, le cap prend le sien à 90° près
    /// (le plus proche du cap voulu) et le point se cale au mètre dans ses axes. Renvoie le point, le cap et la
    /// structure de repère (null : rien à proximité, point et cap inchangés).
    /// </summary>
    public (DVec3 Ground, double Heading, Vessel? Anchor) Snap(DVec3 ground, double heading, Vessel? moving = null)
    {
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, System.Ut);
        Vessel? anchor = null;
        var best = SnapRange;
        foreach (var o in Structures())
        {
            if (o == moving || o.RefBody != body)
                continue;
            var d = Arc(frame.ToBody(o.Position), ground);
            if (d < best)
                (anchor, best) = (o, d);
        }
        if (anchor is null)
            return (ground, heading, null);
        var reference = HeadingOf(anchor);
        var turns = Math.Round(((heading - reference) % 360.0 + 360.0) % 360.0 / 90.0);
        var snapped = (reference + turns * 90.0) % 360.0;
        // Décalage dans les axes du repère (son X et sa perpendiculaire au sol), arrondi au mètre.
        var center = frame.ToBody(anchor.Position);
        var (east, north) = Compass(center);
        var a = reference * Math.PI / 180.0;
        var ax = east * Math.Cos(a) + north * Math.Sin(a);
        var az = north * Math.Cos(a) - east * Math.Sin(a);
        var offset = ground - center;
        var (u, w) = (Math.Round(offset.Dot(ax)), Math.Round(offset.Dot(az)));
        var aligned = (center + ax * u + az * w).Normalized() * ground.Length();
        return (aligned, snapped, anchor);
    }

    /// <summary>
    /// On ne traverse pas les bâtiments : le vaisseau piloté (piéton, rover, vaisseau posé ou qui se pose) est
    /// repoussé hors des volumes pleins des bâtiments proches, par le plus court chemin à l'horizontale, et perd sa
    /// vitesse vers le mur. Au-dessus d'un toit, il passe (il s'y pose sur ses propres contacts).
    /// </summary>
    private void CollideWithBuildings()
    {
        var v = Vessel;
        if (OnTrack(v) || IsCarried(v))
            return;
        var radius = v.Parts is [{ Id: "astronaute" }] ? 0.35 : Math.Clamp(v.BoundingRadius * 0.6, 0.5, 6.0);
        foreach (var o in Others)
        {
            if (o.RefBody != v.RefBody || !o.Landed || (o.Position - v.Position).LengthSquared() > Math.Pow(45.0 + radius, 2))
                continue;
            if (PartModel.BuildingOf(o, o.Parts[0]) is not { Solids.Count: > 0 } building)
                continue;
            var part = o.Parts[0];
            var center = o.Position + o.Attitude.Rotate(part.Position - o.CenterOfMassLocal);
            var q = o.Attitude * part.Rotation;
            foreach (var (min, max) in building.Solids)
            {
                var local = q.RotateInverse(v.Position - center);
                if (local.Y > max.Y + 0.3 || local.Y < min.Y - 2.0)
                    continue;
                var (x0, x1, z0, z1) = (min.X - radius, max.X + radius, min.Z - radius, max.Z + radius);
                if (local.X <= x0 || local.X >= x1 || local.Z <= z0 || local.Z >= z1)
                    continue;
                // Sortie par la face la plus proche.
                var exits = new[] { (local.X - x0, -DVec3.UnitX), (x1 - local.X, DVec3.UnitX), (local.Z - z0, -DVec3.UnitZ), (z1 - local.Z, DVec3.UnitZ) };
                var (depth, outward) = exits.MinBy(e => e.Item1);
                v.Position = center + q.Rotate(local + outward * (depth + 0.01));
                var normal = q.Rotate(outward);
                var into = (v.Velocity - o.Velocity).Dot(normal);
                if (into < 0.0)
                    v.Velocity -= normal * into;
            }
        }
    }
}
