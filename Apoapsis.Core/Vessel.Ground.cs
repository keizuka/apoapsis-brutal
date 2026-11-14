namespace Apoapsis.Core;

/// <summary>
/// Contact avec le sol : des points de contact sur le bord des pièces (anneaux
/// haut et bas des cylindres, coins des boîtes) sont testés contre le champ de
/// distance du sol. Chaque point enfoncé reçoit un ressort amorti le long de la
/// normale et un frottement de Coulomb régularisé, appliqués au point (donc avec
/// leur couple : le vaisseau bascule s'il se pose de travers).
///
/// Le sol tourne avec le corps : la vitesse relative se mesure par rapport à
/// ω × r. Au-delà de la tolérance de la pièce qui touche, le vaisseau est détruit ;
/// immobile au sol, il est « posé » et l'accélération du temps le garde fixé au
/// sol au lieu de le mettre en orbite.
/// </summary>
public sealed partial class Vessel
{
    /// <summary>Vitesse d'impact (m/s) retenue quand une orbite sur rails traverse le relief.</summary>
    public const double CrashSpeed = 15.0;

    /// <summary>Pulsation propre de la suspension de contact (rad/s, ~2 Hz).</summary>
    private const double ContactOmega = 2.0 * Math.PI * 2.0;

    /// <summary>Coefficient de frottement sol / coque.</summary>
    private const double Friction = 0.8;

    /// <summary>Pas maximal d'intégration près du sol (s).</summary>
    private const double ContactStep = 1.0 / 250.0;

    private const int RimPoints = 8;

    // Repère du vaisseau (origine en bas de pile) et pièce porteuse (tolérance d'impact).
    private readonly List<(DVec3 Local, Part Part)> _contactPoints = [];
    private double _boundingRadius;

    /// <summary>Sol du corps de référence (null : pas de collision, ex. géantes gazeuses).</summary>
    public IGround? Ground { get; set; }

    /// <summary>Au sol et immobile (par rapport au sol).</summary>
    public bool Landed { get; private set; }

    /// <summary>Détruit par un impact trop violent : la physique s'arrête.</summary>
    public bool Crashed { get; private set; }

    /// <summary>Vitesse du dernier impact (m/s).</summary>
    public double ImpactSpeed { get; private set; }

    /// <summary>Points en contact au dernier pas.</summary>
    public int ContactCount { get; private set; }

    /// <summary>Hauteur du point le plus bas du vaisseau au-dessus du sol (m), +∞ sans sol.</summary>
    public double GroundClearance { get; private set; } = double.PositiveInfinity;

    /// <summary>Vitesse du sol (repère inertiel) au point <paramref name="p"/> : ω × r, ω selon +Y.</summary>
    public static DVec3 SurfaceVelocity(CelestialBody body, DVec3 p) =>
        new(body.SpinRate * p.Z, 0.0, -body.SpinRate * p.X);

    /// <summary>Recalcule les points de contact (après un changement de pièces).</summary>
    private void BuildContactPoints()
    {
        _contactPoints.Clear();
        foreach (var p in Parts)
        {
            if (p.Shape is "box" or "wing")
            {
                for (var i = 0; i < 8; i++)
                {
                    var c = new DVec3(
                        ((i & 1) == 0 ? -0.5 : 0.5) * p.SizeX,
                        ((i & 2) == 0 ? -0.5 : 0.5) * p.SizeY,
                        ((i & 4) == 0 ? -0.5 : 0.5) * p.SizeZ);
                    _contactPoints.Add((p.Position + p.Rotation.Rotate(c), p));
                }
                continue;
            }

            // Astronaute debout : il ne touche le sol que par les pieds (les murs arrêtent la marche
            // par ses sondes au genou et à la poitrine). L'anneau de tête prenait pour un sol une
            // dalle à moins de 90 cm au-dessus de lui (toit au-dessus de la dernière volée d'escalier).
            var walker = Parts.Count == 1 && p.Id == "astronaute";
            for (var i = 0; i < RimPoints; i++)
            {
                var (s, c) = Math.SinCos(i * 2.0 * Math.PI / RimPoints);
                _contactPoints.Add((p.Position + p.Rotation.Rotate(new DVec3(c * p.Radius, -p.Height * 0.5, s * p.Radius)), p));
                if (!walker)
                    _contactPoints.Add((p.Position + p.Rotation.Rotate(new DVec3(c * p.RadiusTop, p.Height * 0.5, s * p.RadiusTop)), p));
            }
        }

        _boundingRadius = 0.0;
        foreach (var (c, _) in _contactPoints)
            _boundingRadius = Math.Max(_boundingRadius, (c - CenterOfMassLocal).Length());
    }

    /// <summary>Le vaisseau peut toucher le sol pendant les <paramref name="dt"/> prochaines secondes.</summary>
    private bool NearGround(double dt)
    {
        if (Ground is null || Crashed)
            return false;
        var reach = _boundingRadius + Velocity.Length() * dt + 50.0;
        return Position.Length() - (RefBody.Radius + Ground.MaxHeight) < reach;
    }

    /// <summary>
    /// Forces de contact du pas courant : force (repère inertiel) et couple (repère
    /// local). Met à jour <see cref="GroundClearance"/>, <see cref="ContactCount"/>
    /// et détecte l'écrasement.
    /// </summary>
    private (DVec3 Force, DVec3 TorqueLocal) ContactForces()
    {
        ContactCount = 0;
        if (Ground is null || _contactPoints.Count == 0)
            return (DVec3.Zero, DVec3.Zero);

        var force = DVec3.Zero;
        var torque = DVec3.Zero;
        var clearance = double.PositiveInfinity;
        var wWorld = Attitude.Rotate(AngularVelocity);

        // Raideur et amortissement critique répartis sur ~4 appuis.
        var k = Mass * ContactOmega * ContactOmega / 4.0;
        var c = 2.0 * Mass * ContactOmega / 4.0;
        var tangentGain = Mass * 8.0 / 4.0;

        foreach (var (local, part) in _contactPoints)
        {
            var arm = Attitude.Rotate(local - CenterOfMassLocal);
            var p = Position + arm;
            var depth = -Ground.Distance(p, Ut);
            clearance = Math.Min(clearance, -depth);
            if (depth <= 0.0)
                continue;

            var n = Ground.Normal(p, Ut);
            var v = Velocity + wWorld.Cross(arm) - SurfaceVelocity(RefBody, p);
            var vn = v.Dot(n);

            // Choc au-delà de la tolérance de la pièce qui touche : le vaisseau est détruit.
            if (-vn > part.CrashTolerance)
            {
                Crash(-vn);
                return (DVec3.Zero, DVec3.Zero);
            }

            // Ressort amorti, jamais attractif ; une jambe d'atterrissage est un amortisseur.
            var fn = part.Leg
                ? Math.Max(k * 0.5 * depth - c * 1.6 * vn, 0.0)
                : Math.Max(k * depth - c * vn, 0.0);

            // Frottement : visqueux à basse vitesse (adhérence), plafonné par Coulomb.
            var vt = v - n * vn;
            var vtLen = vt.Length();
            var ft = DVec3.Zero;
            if (vtLen > 1e-6)
                ft = vt * (-Math.Min(Friction * fn, tangentGain * vtLen) / vtLen);

            var f = n * fn + ft;
            force += f;
            torque += arm.Cross(f);
            ContactCount++;
        }

        GroundClearance = clearance;
        return (force, Attitude.RotateInverse(torque));
    }

    private void Crash(double speed)
    {
        Crashed = true;
        Landed = false;
        ImpactSpeed = speed;
        Throttle = 0.0;
        AngularVelocity = DVec3.Zero;
        Velocity = SurfaceVelocity(RefBody, Position);
        foreach (var e in Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
            e.CurrentThrust = 0.0;
    }

    /// <summary>Met à jour l'état « posé » en fin de pas physique.</summary>
    private void UpdateLanded()
    {
        if (ContactCount == 0 && GroundedWheels == 0)
        {
            Landed = false;
            return;
        }

        var relative = Velocity - SurfaceVelocity(RefBody, Position);
        if (relative.Length() < 0.3 && AngularVelocity.Length() < 0.05)
            Landed = true;
        else if (relative.Length() > 1.0)
            Landed = false;
    }

    /// <summary>
    /// Accélération du temps au sol : le vaisseau tourne avec le corps (position,
    /// vitesse et attitude), au lieu de suivre une orbite qui passerait sous terre.
    /// </summary>
    public void PropagateLanded(double dt)
    {
        var turn = DQuat.FromAxisAngle(DVec3.UnitY, RefBody.SpinRate * dt);
        Position = turn.Rotate(Position);
        Velocity = SurfaceVelocity(RefBody, Position);
        Attitude = (turn * Attitude).Normalized();
        AngularVelocity = DVec3.Zero;
        Ut += dt;
    }

    /// <summary>
    /// Après une propagation sur rails : si l'orbite a fait passer le vaisseau
    /// sous le relief, il s'écrase (à sa vitesse d'impact relative au sol).
    /// </summary>
    public void CheckRailsImpact()
    {
        if (Ground is null || Crashed || Landed)
            return;
        if (Position.Length() > RefBody.Radius + Ground.MaxHeight + _boundingRadius)
            return;

        var clearance = Ground.Distance(Position, Ut) - _boundingRadius * 0.5;
        if (clearance >= 0.0)
            return;

        var n = Ground.Normal(Position, Ut);
        var vn = (Velocity - SurfaceVelocity(RefBody, Position)).Dot(n);
        Crash(Math.Max(-vn, CrashSpeed));
    }

    /// <summary>État au sol relu d'une sauvegarde.</summary>
    public void RestoreGroundState(bool landed, bool crashed)
    {
        Landed = landed;
        Crashed = crashed;
    }

    /// <summary>Remise à zéro de l'état de contact (relance, nouveau vaisseau).</summary>
    public void ResetGroundState()
    {
        Crashed = false;
        Landed = false;
        ImpactSpeed = 0.0;
        ContactCount = 0;
        GroundClearance = double.PositiveInfinity;
    }
}
