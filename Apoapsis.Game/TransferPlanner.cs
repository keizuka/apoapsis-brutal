using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Une case du diagramme : départ, durée du trajet, Δv d'injection et de capture, vitesse d'arrivée.</summary>
public readonly record struct TransferCell(double Departure, double FlightTime, double DepartureDv, double CaptureDv, DVec3 VInfinity, double ArrivalVInf)
{
    public double Total => DepartureDv + CaptureDv;
}

/// <summary>
/// Planificateur de fenêtres de tir (diagramme « porkchop ») : pour chaque date de
/// départ et durée de trajet, un problème de Lambert entre la planète de départ et la
/// cible (orbites képlériennes autour de leur étoile) donne les vitesses d'excès
/// hyperbolique au départ et à l'arrivée, puis le Δv d'injection depuis l'orbite de
/// parking et celui de capture en orbite basse autour de la cible. Le nœud d'injection
/// est ensuite cherché sur l'orbite du vaisseau : heure et Δv dont l'hyperbole de
/// sortie part dans la bonne direction.
/// </summary>
public sealed class TransferPlanner
{
    public const int Size = 64;

    public CelestialBody? Origin { get; private set; }
    public CelestialBody? Destination { get; private set; }
    public TransferCell[,]? Grid { get; private set; }
    public (int I, int J) Best { get; private set; }
    public double StartUt { get; private set; }
    public double DepartureSpan { get; private set; }
    public (double Min, double Max) FlightTimes { get; private set; }

    /// <summary>Planète de départ : celle autour de laquelle tourne le vaisseau, si elle tourne autour d'une étoile.</summary>
    public static CelestialBody? OriginFor(Vessel vessel) =>
        vessel.RefBody is { Parent: { IsStar: true }, Orbit: not null } planet ? planet : null;

    /// <summary>Cibles possibles : les autres corps qui tournent autour de la même étoile.</summary>
    public static IEnumerable<CelestialBody> Destinations(CelestialBody origin) =>
        origin.Parent!.Children.Where(b => b != origin && b.Orbit is not null && !b.IsStar);

    /// <summary>Calcule le diagramme : départs sur 1,5 période synodique (3 ans au plus), trajets de 0,5 à 1,6 Hohmann.</summary>
    public void Compute(CelestialBody origin, CelestialBody destination, double ut, double parkingRadius)
    {
        var star = origin.Parent!;
        var a1 = origin.Orbit!.A;
        var a2 = destination.Orbit!.A;
        var hohmann = Math.PI * Math.Sqrt(Math.Pow((a1 + a2) / 2.0, 3) / star.Mu);
        var p1 = origin.Orbit.Period();
        var p2 = destination.Orbit.Period();
        var synodic = Math.Abs(1.0 / (1.0 / p1 - 1.0 / p2));
        DepartureSpan = Math.Min(1.5 * synodic, 3.0 * 365.25 * 86400.0);
        FlightTimes = (0.5 * hohmann, 1.6 * hohmann);
        StartUt = ut;
        (Origin, Destination) = (origin, destination);

        var captureRadius = destination.Radius + Math.Max(destination.AtmoHeight + 20e3, 0.05 * destination.Radius);
        var grid = new TransferCell[Size, Size];
        var best = double.PositiveInfinity;
        for (var i = 0; i < Size; i++)
        {
            var dep = ut + DepartureSpan * i / (Size - 1);
            var r1 = origin.Orbit.PositionAt(dep);
            var vo = origin.Orbit.VelocityAt(dep);
            for (var j = 0; j < Size; j++)
            {
                var tof = FlightTimes.Min + (FlightTimes.Max - FlightTimes.Min) * j / (Size - 1);
                var r2 = destination.Orbit.PositionAt(dep + tof);
                var vt = destination.Orbit.VelocityAt(dep + tof);
                var cell = new TransferCell(dep, tof, double.PositiveInfinity, double.PositiveInfinity, DVec3.Zero, double.PositiveInfinity);
                if (Lambert(r1, r2, tof, star.Mu, origin.Orbit.W) is var (v1, v2))
                {
                    var vInfOut = v1 - vo;
                    var vInfIn = (v2 - vt).Length();
                    cell = new TransferCell(dep, tof,
                        Math.Sqrt(vInfOut.LengthSquared() + 2.0 * origin.Mu / parkingRadius) - Math.Sqrt(origin.Mu / parkingRadius),
                        Math.Sqrt(vInfIn * vInfIn + 2.0 * destination.Mu / captureRadius) - Math.Sqrt(destination.Mu / captureRadius),
                        vInfOut, vInfIn);
                    if (cell.Total < best)
                        (best, Best) = (cell.Total, (i, j));
                }
                grid[i, j] = cell;
            }
        }
        Grid = grid;
    }

    // ------------------------------------------------------------------ Lambert

    /// <summary>
    /// Problème de Lambert (variables universelles, un seul tour, sens prograde par
    /// rapport à <paramref name="normal"/>) : vitesses au départ et à l'arrivée pour
    /// aller de r1 à r2 en <paramref name="tof"/> secondes. Null sans solution.
    /// </summary>
    public static (DVec3 V1, DVec3 V2)? Lambert(DVec3 r1, DVec3 r2, double tof, double mu, DVec3 normal)
    {
        var n1 = r1.Length();
        var n2 = r2.Length();
        var cos = Math.Clamp(r1.Dot(r2) / (n1 * n2), -1.0, 1.0);
        var dnu = Math.Acos(cos);
        if (r1.Cross(r2).Dot(normal) < 0.0)
            dnu = 2.0 * Math.PI - dnu;
        var a = Math.Sin(dnu) * Math.Sqrt(n1 * n2 / (1.0 - cos));
        if (Math.Abs(a) < 1e-9 || tof <= 0.0)
            return null;

        double Y(double z) => n1 + n2 + a * (z * S(z) - 1.0) / Math.Sqrt(C(z));
        double F(double z)
        {
            var y = Y(z);
            return Math.Pow(y / C(z), 1.5) * S(z) + a * Math.Sqrt(y) - Math.Sqrt(mu) * tof;
        }

        // F croît avec z : bisection entre la borne basse (y ≥ 0, trajectoires
        // hyperboliques) et 4π² (un tour complet). Pour a > 0, y s'annule à un z fini :
        // on cherche d'abord ce z, en dessous il n'y a pas de solution.
        var lo = -64.0 * Math.PI * Math.PI;
        var hi = 4.0 * Math.PI * Math.PI - 1e-6;
        if (a > 0.0 && Y(lo) < 0.0)
        {
            var (l, h) = (lo, hi);
            for (var k = 0; k < 80; k++)
            {
                var m = (l + h) / 2.0;
                if (Y(m) < 0.0) l = m; else h = m;
            }
            lo = h;
        }
        if (F(lo) > 0.0 || F(hi) < 0.0)
            return null;
        for (var k = 0; k < 100; k++)
        {
            var m = (lo + hi) / 2.0;
            if (F(m) < 0.0) lo = m; else hi = m;
        }
        var zz = (lo + hi) / 2.0;
        var yy = Y(zz);
        var f = 1.0 - yy / n1;
        var g = a * Math.Sqrt(yy / mu);
        var gdot = 1.0 - yy / n2;
        return ((r2 - r1 * f) / g, (r2 * gdot - r1) / g);
    }

    private static double C(double z) => z > 1e-8 ? (1.0 - Math.Cos(Math.Sqrt(z))) / z
        : z < -1e-8 ? (Math.Cosh(Math.Sqrt(-z)) - 1.0) / -z : 0.5;

    private static double S(double z) => z > 1e-8 ? (Math.Sqrt(z) - Math.Sin(Math.Sqrt(z))) / Math.Pow(z, 1.5)
        : z < -1e-8 ? (Math.Sinh(Math.Sqrt(-z)) - Math.Sqrt(-z)) / Math.Pow(-z, 1.5) : 1.0 / 6.0;

    // ------------------------------------------------------------- nœud d'injection

    /// <summary>Vitesse d'excès hyperbolique (vecteur) en sortie d'une orbite hyperbolique, null si elle est fermée.</summary>
    public static DVec3? OutgoingVInfinity(Orbit o)
    {
        if (o.E <= 1.0)
            return null;
        var nu = o.MaxTrueAnomaly();
        var dir = (o.P * -Math.Sin(nu) + o.Q * (o.E + Math.Cos(nu))).Normalized();
        return dir * Math.Sqrt(o.Mu / -o.A);
    }

    /// <summary>
    /// Nœud d'injection sur l'orbite <paramref name="parking"/>, autour de l'heure
    /// <paramref name="departure"/> : on balaie l'orbite pour le meilleur point de
    /// poussée prograde, puis on affine l'heure et les trois composantes du Δv (simplexe
    /// de Nelder-Mead) pour que l'hyperbole sorte avec <paramref name="vInfinity"/>.
    /// </summary>
    public static ManeuverNode EjectionNode(Orbit parking, double departure, DVec3 vInfinity, double notBefore)
    {
        var period = parking.E < 1.0 ? parking.Period() : 3600.0;
        var start = Math.Max(departure - period / 2.0, notBefore + 60.0);
        var target = vInfinity.Length();

        double Error(double ut, DVec3 dv)
        {
            var node = new ManeuverNode { Ut = ut, Dv = dv };
            if (OutgoingVInfinity(ManeuverPlanner.OrbitAfter(parking, node)) is not { } out_)
                return 1e12 + (target - dv.Length()) * (target - dv.Length());
            return (out_ - vInfinity).LengthSquared();
        }

        // Balayage : meilleur instant pour une poussée prograde de la bonne énergie.
        var (bestUt, bestDv, bestErr) = (start, DVec3.Zero, double.PositiveInfinity);
        for (var k = 0; k < 180; k++)
        {
            var ut = start + period * k / 180.0;
            var r = parking.PositionAt(ut);
            var v = parking.VelocityAt(ut);
            var pro = Math.Sqrt(target * target + 2.0 * parking.Mu / r.Length()) - v.Length();
            var dv = new DVec3(pro, 0.0, 0.0);
            var err = Error(ut, dv);
            if (err < bestErr)
                (bestUt, bestDv, bestErr) = (ut, dv, err);
        }

        // Affinage : (heure, prograde, normale, radiale).
        var scale = new[] { period / 90.0, target * 0.05 + 10.0, target * 0.05 + 10.0, target * 0.05 + 10.0 };
        double Cost(double[] x) => x[0] < notBefore + 30.0 ? 1e15 : Error(x[0], new DVec3(x[1], x[2], x[3]));
        var simplex = new double[5][];
        simplex[0] = [bestUt, bestDv.X, bestDv.Y, bestDv.Z];
        for (var d = 0; d < 4; d++)
        {
            simplex[d + 1] = (double[])simplex[0].Clone();
            simplex[d + 1][d] += scale[d];
        }
        var costs = simplex.Select(Cost).ToArray();
        for (var iter = 0; iter < 1500; iter++)
        {
            Array.Sort(costs, simplex);
            if (costs[0] < 1e-4)
                break;
            var centroid = new double[4];
            for (var p = 0; p < 4; p++)
                for (var d = 0; d < 4; d++)
                    centroid[d] += simplex[p][d] / 4.0;
            double[] Along(double t) => [.. Enumerable.Range(0, 4).Select(d => centroid[d] + t * (simplex[4][d] - centroid[d]))];
            var reflected = Along(-1.0);
            var cr = Cost(reflected);
            if (cr < costs[0])
            {
                var expanded = Along(-2.0);
                var ce = Cost(expanded);
                (simplex[4], costs[4]) = ce < cr ? (expanded, ce) : (reflected, cr);
            }
            else if (cr < costs[3])
                (simplex[4], costs[4]) = (reflected, cr);
            else
            {
                var contracted = Along(0.5);
                var cc = Cost(contracted);
                if (cc < costs[4])
                    (simplex[4], costs[4]) = (contracted, cc);
                else
                    for (var p = 1; p < 5; p++)
                    {
                        for (var d = 0; d < 4; d++)
                            simplex[p][d] = simplex[0][d] + 0.5 * (simplex[p][d] - simplex[0][d]);
                        costs[p] = Cost(simplex[p]);
                    }
            }
        }
        Array.Sort(costs, simplex);
        return new ManeuverNode { Ut = simplex[0][0], Dv = new DVec3(simplex[0][1], simplex[0][2], simplex[0][3]) };
    }
}
