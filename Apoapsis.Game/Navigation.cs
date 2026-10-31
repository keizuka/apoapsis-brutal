using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Plus proche approche entre deux vaisseaux sur leurs orbites actuelles.</summary>
public readonly record struct Approach(double Ut, double Distance, double RelativeSpeed);

/// <summary>Entrée prévue dans la sphère d'influence d'un corps, et le périapse qui suivrait.</summary>
public readonly record struct Encounter(CelestialBody Body, double Ut, double PeriapsisAltitude, Orbit Arrival);

/// <summary>
/// Prédictions de la carte (comme KSP) : plus proche approche de la cible et
/// rencontres de sphères d'influence, par échantillonnage des orbites sur rails
/// puis affinage autour du meilleur échantillon.
/// </summary>
public static class Navigation
{
    /// <summary>Horizon de prédiction : une période de l'orbite, plafonnée à 30 jours (orbite ouverte : 30 jours).</summary>
    public static double Horizon(Orbit orbit) =>
        orbit.E < 1.0 ? Math.Min(orbit.Period(), 30.0 * 86400.0) : 30.0 * 86400.0;

    /// <summary>Position absolue (repère racine) d'un vaisseau sur rails à l'instant t.</summary>
    public static DVec3 PositionAt(SolarSystem system, Vessel v, double t) =>
        system.AbsolutePosition(v.RefBody, t) + v.OsculatingOrbit.PositionAt(t);

    public static DVec3 VelocityAt(SolarSystem system, Vessel v, double t) =>
        system.AbsoluteVelocity(v.RefBody, t) + v.OsculatingOrbit.VelocityAt(t);

    public static Approach ClosestApproach(SolarSystem system, Vessel a, Vessel b, double ut)
    {
        var horizon = Math.Max(Horizon(a.OsculatingOrbit), 600.0);
        const int samples = 400;
        double Distance(double t) => (PositionAt(system, a, t) - PositionAt(system, b, t)).Length();

        var bestT = ut;
        var best = double.PositiveInfinity;
        for (var i = 0; i <= samples; i++)
        {
            var t = ut + horizon * i / samples;
            var d = Distance(t);
            if (d < best)
                (best, bestT) = (d, t);
        }

        // Affinage par section dorée dans l'intervalle de l'échantillon gagnant.
        var step = horizon / samples;
        double lo = Math.Max(bestT - step, ut), hi = bestT + step;
        for (var i = 0; i < 40; i++)
        {
            var m1 = hi - (hi - lo) * 0.618;
            var m2 = lo + (hi - lo) * 0.618;
            if (Distance(m1) < Distance(m2))
                hi = m2;
            else
                lo = m1;
        }
        var tc = 0.5 * (lo + hi);
        var rel = (VelocityAt(system, a, tc) - VelocityAt(system, b, tc)).Length();
        return new Approach(tc, Distance(tc), rel);
    }

    /// <summary>Première entrée dans la SOI d'un satellite du corps de référence, sur l'horizon de prédiction.</summary>
    public static Encounter? NextEncounter(SolarSystem system, Vessel v, double ut) =>
        NextEncounter(system, v.RefBody, v.OsculatingOrbit, ut);

    /// <summary>Première entrée dans la SOI d'un satellite de <paramref name="body"/> en suivant <paramref name="orbit"/> à partir de <paramref name="ut"/>.</summary>
    public static Encounter? NextEncounter(SolarSystem system, CelestialBody body, Orbit orbit, double ut)
    {
        if (body.Children.Count == 0)
            return null;

        var horizon = Horizon(orbit);
        const int samples = 600;
        foreach (var child in body.Children)
        {
            for (var i = 1; i <= samples; i++)
            {
                var t = ut + horizon * i / samples;
                var r = orbit.PositionAt(t);
                if (r.Length() > body.Soi)
                    break; // sorti de la SOI du corps avant la rencontre
                var childPos = system.PositionBetween(child, body, t);
                if ((r - childPos).Length() > child.Soi)
                    continue;

                // Instant d'entrée affiné par dichotomie, puis orbite relative au satellite.
                double lo = ut + horizon * (i - 1) / samples, hi = t;
                for (var k = 0; k < 40; k++)
                {
                    var mid = 0.5 * (lo + hi);
                    if ((orbit.PositionAt(mid) - system.PositionBetween(child, body, mid)).Length() > child.Soi)
                        lo = mid;
                    else
                        hi = mid;
                }
                var entry = hi;
                var relPos = orbit.PositionAt(entry) - system.PositionBetween(child, body, entry);
                var relVel = orbit.VelocityAt(entry) - system.VelocityBetween(child, body, entry);
                var arrival = Orbit.FromState(relPos, relVel, child.Mu, entry);
                return new Encounter(child, entry, arrival.Periapsis() - child.Radius, arrival);
            }
        }
        return null;
    }
}
