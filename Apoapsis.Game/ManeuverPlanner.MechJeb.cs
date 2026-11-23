using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Manœuvres calculées, à la manière du planificateur de MechJeb : changer l'apoapse ou
/// le périapse, l'inclinaison (aux nœuds sur l'équateur), transfert de Hohmann vers la
/// cible, correction pour la rencontre la plus proche et égalisation des vitesses.
/// Chacune pose un nœud ordinaire, exécutable ensuite.
/// </summary>
public sealed partial class ManeuverPlanner
{
    /// <summary>Nœud au prochain périapse qui place l'apoapse à <paramref name="altitude"/> (m au-dessus du corps).</summary>
    public ManeuverNode? ChangeApoapsis(Vessel vessel, double altitude) => ChangeOpposite(vessel, altitude, atApoapsis: false);

    /// <summary>Nœud à la prochaine apoapse qui place le périapse à <paramref name="altitude"/>.</summary>
    public ManeuverNode? ChangePeriapsis(Vessel vessel, double altitude) => ChangeOpposite(vessel, altitude, atApoapsis: true);

    private ManeuverNode? ChangeOpposite(Vessel vessel, double altitude, bool atApoapsis)
    {
        var orbit = vessel.OsculatingOrbit;
        if (orbit.E >= 1.0)
            return null;
        var node = AddAtApsis(vessel, atApoapsis);
        if (node is null)
            return null;
        var r = orbit.PositionAt(node.Ut).Length();
        var target = vessel.RefBody.Radius + altitude;
        var a = (r + target) * 0.5;
        var speed = Math.Sqrt(orbit.Mu * Math.Max(2.0 / r - 1.0 / a, 0.0));
        node.Dv = new DVec3(speed - orbit.VelocityAt(node.Ut).Length(), 0.0, 0.0);
        return node;
    }

    /// <summary>Nœud au prochain passage sur l'équateur du corps qui donne l'inclinaison voulue (degrés).</summary>
    public ManeuverNode? ChangeInclination(Vessel vessel, double degrees)
    {
        var orbit = vessel.OsculatingOrbit;
        if (orbit.E >= 1.0)
            return null;
        var pole = DVec3.UnitY;
        // Nœuds : r·pôle = 0, soit tan ν = −(P·pôle)/(Q·pôle).
        var nu = Math.Atan2(-orbit.P.Dot(pole), orbit.Q.Dot(pole));
        var t1 = orbit.NextTimeAtTrue(nu, vessel.Ut);
        var t2 = orbit.NextTimeAtTrue(nu + Math.PI, vessel.Ut);
        var ut = Math.Min(t1, t2);
        var r = orbit.PositionAt(ut);
        var v = orbit.VelocityAt(ut);
        var want = degrees * Math.PI / 180.0;
        // Tourner la vitesse autour du rayon : on garde le sens qui donne l'inclinaison voulue.
        var best = DVec3.Zero;
        var bestErr = double.PositiveInfinity;
        var current = orbit.Inclination();
        foreach (var sign in new[] { 1.0, -1.0 })
        {
            var turned = DQuat.FromAxisAngle(r.Normalized(), sign * Math.Abs(want - current)).Rotate(v);
            var err = Math.Abs(Orbit.FromState(r, turned, orbit.Mu, ut).Inclination() - want);
            if (err < bestErr)
                (best, bestErr) = (turned, err);
        }
        return AddWorld(orbit, ut, best - v);
    }

    /// <summary>
    /// Transfert de Hohmann vers la cible (même corps, orbites presque circulaires et
    /// coplanaires) : départ quand l'angle de phase est le bon.
    /// </summary>
    public ManeuverNode? HohmannTo(Vessel vessel, Vessel target, double ut)
    {
        if (target.RefBody != vessel.RefBody)
            return null;
        var mine = vessel.OsculatingOrbit;
        var theirs = target.OsculatingOrbit;
        if (mine.E >= 1.0 || theirs.E >= 1.0)
            return null;
        var mu = mine.Mu;
        var r1 = mine.A;
        var r2 = theirs.A;
        var transfer = Math.PI * Math.Sqrt(Math.Pow((r1 + r2) * 0.5, 3.0) / mu);
        var n2 = theirs.MeanMotion();
        var phase = Math.PI - n2 * transfer; // avance de la cible voulue au départ
        var normal = mine.W;
        double PhaseAt(double t)
        {
            var a = mine.PositionAt(t);
            var b = theirs.PositionAt(t);
            var ang = Math.Atan2(normal.Dot(a.Cross(b)), a.Dot(b));
            return ang;
        }
        double Wrap(double x) => Math.Atan2(Math.Sin(x), Math.Cos(x));
        var synodic = Math.Abs(1.0 / (1.0 / mine.Period() - 1.0 / theirs.Period()));
        var span = Math.Min(Math.Max(synodic, mine.Period()), 40.0 * mine.Period());
        var best = ut + 60.0;
        var bestErr = double.PositiveInfinity;
        const int steps = 720;
        for (var i = 0; i <= steps; i++)
        {
            var t = ut + 60.0 + span * i / steps;
            var err = Math.Abs(Wrap(PhaseAt(t) - phase));
            if (err < bestErr)
                (best, bestErr) = (t, err);
        }
        // Affinage autour du meilleur pas.
        var step = span / steps;
        for (var k = 0; k < 30; k++)
        {
            step *= 0.5;
            foreach (var t in new[] { best - step, best + step })
            {
                var err = Math.Abs(Wrap(PhaseAt(t) - phase));
                if (err < bestErr)
                    (best, bestErr) = (t, err);
            }
        }
        var r = mine.PositionAt(best).Length();
        var speed = Math.Sqrt(mu * (2.0 / r - 2.0 / (r + r2)));
        var node = AddAt(best);
        node.Dv = new DVec3(speed - mine.VelocityAt(best).Length(), 0.0, 0.0);
        return node;
    }

    /// <summary>Instant et distance de la rencontre la plus proche (sur une période, orbite après le dernier nœud).</summary>
    public (double Ut, double Distance) ClosestApproach(Vessel vessel, Vessel target, double ut)
    {
        var mine = Nodes.Count > 0 ? OrbitAfter(vessel.OsculatingOrbit, Nodes[^1]) : vessel.OsculatingOrbit;
        var start = Nodes.Count > 0 ? Math.Max(Nodes[^1].Ut, ut) : ut;
        var theirs = target.OsculatingOrbit;
        var span = mine.E < 1.0 ? mine.Period() : 6.0 * 3600.0;
        var best = (Ut: start, Distance: double.PositiveInfinity);
        for (var i = 0; i <= 2000; i++)
        {
            var t = start + span * i / 2000;
            var d = (mine.PositionAt(t) - theirs.PositionAt(t)).Length();
            if (d < best.Distance)
                best = (t, d);
        }
        return best;
    }

    /// <summary>Nœud à la rencontre la plus proche qui annule la vitesse relative.</summary>
    public ManeuverNode? MatchVelocities(Vessel vessel, Vessel target, double ut)
    {
        if (target.RefBody != vessel.RefBody)
            return null;
        var (when, _) = ClosestApproach(vessel, target, ut);
        var mine = Nodes.Count > 0 ? OrbitAfter(vessel.OsculatingOrbit, Nodes[^1]) : vessel.OsculatingOrbit;
        // Freinage avant le point le plus proche, la cible encore à 1 km environ : un transfert bien visé passe dessus
        // (et la percute) ; l'approche finale fait le reste.
        var closing = (target.OsculatingOrbit.VelocityAt(when) - mine.VelocityAt(when)).Length();
        if (closing > 1.0)
            when = Math.Max(when - Math.Min(1000.0 / closing, 120.0), ut + 1.0);
        var dv = target.OsculatingOrbit.VelocityAt(when) - mine.VelocityAt(when);
        return AddWorld(mine, when, dv);
    }

    /// <summary>Nœud dont le Δv est donné dans le repère inertiel.</summary>
    private ManeuverNode AddWorld(Orbit orbit, double ut, DVec3 dv)
    {
        var (pro, nrm, rad) = Frame(orbit.PositionAt(ut), orbit.VelocityAt(ut));
        var node = AddAt(ut);
        node.Dv = new DVec3(dv.Dot(pro), dv.Dot(nrm), dv.Dot(rad));
        return node;
    }
}
