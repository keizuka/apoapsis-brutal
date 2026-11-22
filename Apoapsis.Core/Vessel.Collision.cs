namespace Apoapsis.Core;

/// <summary>
/// Collisions entre vaisseaux. Chaque vaisseau a un champ de distance signée
/// (troncs de cône et boîtes de ses pièces) ; les points de contact de l'un sont
/// testés contre la forme de l'autre, dans les deux sens. Un point enfoncé reçoit
/// un ressort amorti (sur la masse réduite) et un frottement ; la réaction part sur
/// l'autre vaisseau (sur rails : sa vitesse change, son orbite suit). Au-delà de la
/// tolérance d'impact, la pièce qui touche est détruite.
/// </summary>
public sealed partial class Vessel
{
    /// <summary>Vaisseaux voisins à tester ce pas-ci (posé par le jeu avant la physique).</summary>
    public IReadOnlyList<Vessel> Neighbors { get; set; } = [];

    /// <summary>Moitiés dont on vient de se séparer : ignorées par les contacts jusqu'à ce que les deux coques se soient dégagées.</summary>
    public HashSet<Vessel> NoContactWith { get; } = [];

    /// <summary>Points de contact de l'un enfoncés dans la coque de l'autre (moitiés emboîtées, comme les deux étages du LM).</summary>
    public bool Embedded(Vessel other)
    {
        bool Inside(Vessel a, Vessel b) => a._contactPoints.Any(c =>
            b.ShapeDistance(a.Position + a.Attitude.Rotate(c.Local - a.CenterOfMassLocal)) < 0.0);
        return Inside(this, other) || Inside(other, this);
    }

    /// <summary>Contact possible avec <paramref name="other"/> (pas une moitié qu'on vient de larguer, encore emboîtée).</summary>
    private bool Touchable(Vessel other)
    {
        if (other == this || other.Parts.Count == 0 || other.RefBody != RefBody)
            return false;
        if (!NoContactWith.Contains(other) && !other.NoContactWith.Contains(this))
            return true;
        // Dégagées (sphères englobantes disjointes) : les contacts reprennent.
        if ((other.Position - Position).Length() > _boundingRadius + other._boundingRadius + 0.5)
        {
            NoContactWith.Remove(other);
            other.NoContactWith.Remove(this);
        }
        return false;
    }

    /// <summary>Contacts avec d'autres vaisseaux pendant le dernier StepPhysics (tous sous-pas).</summary>
    public int VesselContacts { get; private set; }

    /// <summary>Rayon englobant autour du centre de masse (m).</summary>
    public double BoundingRadius => _boundingRadius;

    /// <summary>Distance signée (m) d'un point (relatif au corps) à la coque du vaisseau ; négative dedans.</summary>
    public double ShapeDistance(DVec3 point)
    {
        var local = CenterOfMassLocal + Attitude.RotateInverse(point - Position);
        var best = double.PositiveInfinity;
        foreach (var p in Parts)
            best = Math.Min(best, PartDistance(p, local));
        return best;
    }

    /// <summary>Normale sortante de la coque près du point (repère inertiel).</summary>
    public DVec3 ShapeNormal(DVec3 point)
    {
        const double e = 0.02;
        var g = new DVec3(
            ShapeDistance(point + DVec3.UnitX * e) - ShapeDistance(point - DVec3.UnitX * e),
            ShapeDistance(point + DVec3.UnitY * e) - ShapeDistance(point - DVec3.UnitY * e),
            ShapeDistance(point + DVec3.UnitZ * e) - ShapeDistance(point - DVec3.UnitZ * e));
        return g.LengthSquared() > 1e-12 ? g.Normalized() : (point - Position).Normalized();
    }

    /// <summary>Distance signée d'un point (repère du vaisseau) à une pièce.</summary>
    private static double PartDistance(Part p, DVec3 local)
    {
        var q = p.Rotation.RotateInverse(local - p.Position);
        var h = p.Height * 0.5;

        if (p.Shape is "box" or "wing")
        {
            var d = new DVec3(Math.Abs(q.X) - p.SizeX * 0.5, Math.Abs(q.Y) - p.SizeY * 0.5, Math.Abs(q.Z) - p.SizeZ * 0.5);
            var outside = new DVec3(Math.Max(d.X, 0.0), Math.Max(d.Y, 0.0), Math.Max(d.Z, 0.0)).Length();
            return outside + Math.Min(Math.Max(d.X, Math.Max(d.Y, d.Z)), 0.0);
        }

        // Tronc de cône d'axe Y : rayon interpolé à la hauteur du point.
        var t = Math.Clamp((q.Y + h) / Math.Max(p.Height, 1e-6), 0.0, 1.0);
        var r = p.Radius + (p.RadiusTop - p.Radius) * t;
        var radial = Math.Sqrt(q.X * q.X + q.Z * q.Z) - r;
        var axial = Math.Abs(q.Y) - h;
        var ox = Math.Max(radial, 0.0);
        var oy = Math.Max(axial, 0.0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(radial, axial), 0.0);
    }

    /// <summary>Un voisin est assez proche pour qu'un contact soit possible pendant <paramref name="dt"/>.</summary>
    private bool NearVessel(double dt)
    {
        foreach (var other in Neighbors)
        {
            if (!Touchable(other))
                continue;
            var reach = _boundingRadius + other._boundingRadius + (Velocity - other.Velocity).Length() * dt + 2.0;
            if ((other.Position - Position).Length() < reach)
                return true;
        }
        return false;
    }

    /// <summary>Forces de contact avec les vaisseaux voisins : force (inertiel) et couple (local).</summary>
    private (DVec3 Force, DVec3 TorqueLocal) VesselContactForces(double h)
    {
        var force = DVec3.Zero;
        var torque = DVec3.Zero;

        foreach (var other in Neighbors)
        {
            if (!Touchable(other))
                continue;
            if ((other.Position - Position).Length() > _boundingRadius + other._boundingRadius + 0.5)
                continue;

            var reduced = Mass * other.Mass / (Mass + other.Mass);
            var k = reduced * ContactOmega * ContactOmega / 4.0;
            var c = 2.0 * reduced * ContactOmega / 4.0;
            var wSelf = Attitude.Rotate(AngularVelocity);

            // Nos points dans sa coque, puis ses points dans la nôtre (réaction inversée).
            foreach (var (local, part) in _contactPoints)
            {
                var arm = Attitude.Rotate(local - CenterOfMassLocal);
                var point = Position + arm;
                var depth = -other.ShapeDistance(point);
                if (depth <= 0.0)
                    continue;

                var n = other.ShapeNormal(point);
                var v = Velocity + wSelf.Cross(arm) - other.Velocity;
                var f = ContactForce(n, v, depth, k, c, reduced, part);
                if (f is not { } contact)
                    continue;

                force += contact;
                torque += arm.Cross(contact);
                other.Velocity -= contact * (h / other.Mass);
                VesselContacts++;
            }

            foreach (var (local, part) in other._contactPoints)
            {
                var point = other.Position + other.Attitude.Rotate(local - other.CenterOfMassLocal);
                var depth = -ShapeDistance(point);
                if (depth <= 0.0)
                    continue;

                var arm = point - Position;
                var n = ShapeNormal(point); // sort de chez nous, vers lui
                var v = other.Velocity - (Velocity + wSelf.Cross(arm));
                var f = ContactForce(n, v, depth, k, c, reduced, part);
                if (f is not { } contact)
                    continue;

                // f pousse son point hors de notre coque : nous recevons l'opposé.
                force -= contact;
                torque += arm.Cross(-contact);
                other.Velocity += contact * (h / other.Mass);
                VesselContacts++;
            }
        }

        return (force, Attitude.RotateInverse(torque));
    }

    /// <summary>
    /// Ressort amorti + frottement pour un point enfoncé de <paramref name="depth"/> le
    /// long de <paramref name="n"/> à la vitesse relative <paramref name="v"/> ; null si
    /// le choc détruit la pièce.
    /// </summary>
    private DVec3? ContactForce(DVec3 n, DVec3 v, double depth, double k, double c, double mass, Part part)
    {
        var vn = v.Dot(n);
        if (-vn > part.CrashTolerance && Parts.Contains(part))
        {
            if (!_toDestroy.Any(d => d.Part == part))
                _toDestroy.Add((part, $"collision à {-vn:0} m/s"));
            return null;
        }

        var fn = Math.Max(k * depth - c * vn, 0.0);
        var vt = v - n * vn;
        var vtLen = vt.Length();
        var ft = vtLen > 1e-6 ? vt * (-Math.Min(Friction * fn, mass * 8.0 / 4.0 * vtLen) / vtLen) : DVec3.Zero;
        return n * fn + ft;
    }
}
