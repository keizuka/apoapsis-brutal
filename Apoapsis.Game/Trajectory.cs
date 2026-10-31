using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Point d'impact prévu : position (relative au corps, repère inertiel au moment du choc), heure, vitesse sol, coordonnées.</summary>
public readonly record struct ImpactPoint(DVec3 Position, double Ut, double Speed, double Latitude, double Longitude);

/// <summary>
/// Trajectoire prévue en roue libre (sans poussée) : points relatifs au corps (repère
/// inertiel, chacun à l'heure de son passage), point d'impact s'il y en a un, et orbite
/// de sortie si le vaisseau traverse l'atmosphère et en ressort (aérofreinage).
/// </summary>
public sealed class Trajectory
{
    public required CelestialBody Body { get; init; }
    public required DVec3[] Points { get; init; }
    public ImpactPoint? Impact { get; init; }

    /// <summary>Orbite au sortir de l'atmosphère (null : pas de traversée, ou le vaisseau ne ressort pas).</summary>
    public Orbit? Exit { get; init; }

    /// <summary>La trajectoire passe dans l'atmosphère.</summary>
    public bool Atmospheric { get; init; }
}

/// <summary>
/// Prévision de trajectoire : coniques tant qu'on est au-dessus de l'air et du relief,
/// puis intégration pas à pas (RK4) de la gravité et de la traînée jusqu'au sol, à la
/// sortie de l'atmosphère ou au bout de l'horizon. La traînée est celle que le vaisseau
/// subit vraiment (surface équivalente mesurée en vol), plus ses parachutes armés ;
/// avant la première mesure, une estimation d'après sa plus grande section.
/// </summary>
public sealed class TrajectoryPredictor
{
    /// <summary>Horizon de prévision (s).</summary>
    public const double Horizon = 6.0 * 3600.0;

    private const int MaxSteps = 40_000;
    private const int MaxPoints = 600;

    private string? _vesselId;
    private double _dragArea; // Cd·S (m²) mesuré, 0 = inconnu

    /// <summary>Dernière prévision (null : orbite stable, rien à montrer).</summary>
    public Trajectory? Current { get; private set; }

    private double _clock = double.PositiveInfinity;
    private Task<Trajectory?>? _pending;

    /// <summary>
    /// Refait la prévision deux fois par seconde (temps réel), en tâche de fond : le
    /// calcul (quelques dizaines de ms près du relief) ne doit pas faire hoqueter l'image.
    /// </summary>
    /// <param name="start">Départ ailleurs que l'état actuel (après un nœud de manœuvre) : position, vitesse, heure.</param>
    public void Update(Vessel vessel, double dt, (DVec3 R, DVec3 V, double Ut)? start = null)
    {
        Measure(vessel);
        if (_pending is { IsCompleted: true } done)
        {
            if (done.Exception is { } failure)
                Console.WriteLine($"[apoapsis] prévision de trajectoire impossible : {failure.GetBaseException()}");
            Current = done.IsCompletedSuccessfully ? done.Result : null;
            _pending = null;
        }
        _clock += dt;
        if (_clock < 0.5 || _pending is not null)
            return;
        _clock = 0.0;
        if (vessel.Landed || vessel.Crashed)
        {
            Current = null;
            return;
        }
        // Fil dédié : le pool partagé peut être pris (maillage du terrain) et retarder la prévision.
        _pending = Task.Factory.StartNew(Snapshot(vessel, start), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Oublie la prévision (plus de nœud, par exemple).</summary>
    public void Clear() => (Current, _clock) = (null, double.PositiveInfinity);

    /// <summary>Calcul immédiat (tests, outils).</summary>
    public Trajectory? Predict(Vessel vessel)
    {
        Measure(vessel);
        return Snapshot(vessel)();
    }

    /// <summary>Copie de l'état du vaisseau, utilisable hors du fil principal.</summary>
    private Func<Trajectory?> Snapshot(Vessel vessel, (DVec3 R, DVec3 V, double Ut)? start = null)
    {
        var (body, ground, mass) = (vessel.RefBody, vessel.Ground, Math.Max(vessel.Mass, 1.0));
        var (r, v, ut) = start ?? (vessel.Position, vessel.Velocity, vessel.Ut);
        var dragArea = vessel.Id == _vesselId && _dragArea > 0.0 ? _dragArea : EstimatedDragArea(vessel);
        var chuteArea = ChuteArea(vessel, open: false);
        var chute = vessel.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>().FirstOrDefault()?.Clone() as ParachuteModule;
        return () => Predict(body, ground, r, v, ut, mass, dragArea, chuteArea, chute);
    }

    /// <summary>Surface de traînée équivalente lue sur la traînée du dernier pas (m²).</summary>
    private void Measure(Vessel vessel)
    {
        if (vessel.Id != _vesselId)
            (_vesselId, _dragArea) = (vessel.Id, 0.0);
        if (vessel.DynamicPressure > 20.0 && vessel.DragForce > 0.0)
            _dragArea = vessel.DragForce / (vessel.DynamicPressure * Atmosphere.MachFactor(vessel.Mach));
    }

    /// <summary>Cd·S des parachutes ouverts (open) ou de ceux qui s'ouvriront (pleine voile).</summary>
    private static double ChuteArea(Vessel vessel, bool open) =>
        vessel.Parts.Sum(p => p.Module<ParachuteModule>() is { } c
            ? open ? c.Cd * c.CurrentArea : c.State is ParachuteState.Armed or ParachuteState.Drogue or ParachuteState.Deployed ? c.Cd * c.Area : 0.0
            : 0.0);

    /// <summary>Cd·S estimé sans mesure : la plus grande section, Cd ≈ 1.</summary>
    private static double EstimatedDragArea(Vessel vessel) =>
        vessel.Parts.Where(p => !p.Shielded).Select(p => Math.Max(p.FrontalArea(false), p.FrontalArea(true))).DefaultIfEmpty(1.0).Max();

    /// <summary>
    /// Prévision depuis l'état (r, v) relatif au corps. <paramref name="dragArea"/> : Cd·S
    /// du vaisseau ; <paramref name="chuteArea"/> : Cd·S des parachutes une fois ouverts,
    /// sous <paramref name="chute"/> (pression et vitesse d'ouverture).
    /// </summary>
    public static Trajectory? Predict(CelestialBody body, IGround? ground, DVec3 r, DVec3 v, double ut, double mass,
        double dragArea, double chuteArea = 0.0, ParachuteModule? chute = null)
    {
        var air = body.Atmosphere;
        var relief = ground?.MaxHeight ?? 0.0;
        var top = body.Radius + Math.Max(air?.Height ?? 0.0, relief) + 1.0;
        var orbit = Orbit.FromState(r, v, body.Mu, ut);
        if (orbit.Periapsis() > top && r.Length() > top)
            return null; // orbite au-dessus de tout : la conique suffit

        var points = new List<DVec3> { r };
        var t = ut;

        // Au-dessus : on suit la conique jusqu'à l'entrée (sous la vitesse radiale négative).
        if (r.Length() > top)
        {
            var nuEntry = -orbit.TrueAtRadius(top);
            var entry = orbit.NextTimeAtTrue(nuEntry, ut);
            if (double.IsNaN(entry) || entry < ut || entry - ut > Horizon)
                return null;
            for (var i = 1; i <= 64; i++)
                points.Add(orbit.PositionAt(ut + (entry - ut) * i / 64.0));
            t = entry;
            r = orbit.PositionAt(entry);
            v = orbit.VelocityAt(entry);
        }

        var wentIn = false;
        var atmospheric = false;
        var every = 1;
        for (var step = 0; step < MaxSteps && t - ut < Horizon; step++)
        {
            var radius = r.Length();
            var altitude = radius - body.Radius;
            atmospheric |= air is not null && altitude < air.Height;
            wentIn |= radius < top - 1.0;

            // Ressort par le haut en montant : orbite de sortie.
            if (wentIn && radius > top && r.Dot(v) > 0.0)
            {
                points.Add(r);
                return new Trajectory
                {
                    Body = body, Points = [.. points], Atmospheric = atmospheric,
                    Exit = atmospheric ? Orbit.FromState(r, v, body.Mu, t) : null,
                };
            }
            if (radius > body.Soi)
                break;

            // Pas : une petite part de la hauteur au-dessus du sol, au moins 300 m (finesse de la
            // carte de relief), plus fin dans l'air dense.
            var speed = Math.Max(v.Length(), 1.0);
            var d0 = Clearance(body, ground, r, t);
            var dt = Math.Clamp(Math.Max(0.05 * d0, 300.0) / speed, 0.05, 30.0);
            if (air is not null && altitude < air.Height)
                dt = Math.Min(dt, Math.Clamp(0.1 * air.ScaleHeight / speed, 0.05, 2.0));

            var (r1, v1) = Rk4(body, r, v, t, dt, mass, dragArea, chuteArea, chute);
            var t1 = t + dt;
            var d1 = Clearance(body, ground, r1, t1);
            if (d1 <= 0.0)
            {
                var f = d0 > 0.0 ? d0 / (d0 - d1) : 0.0;
                var hit = r + (r1 - r) * f;
                var hitV = v + (v1 - v) * f;
                var hitT = t + dt * f;
                points.Add(hit);
                var fixedPos = BodyFrame.At(body, hitT).ToBody(hit);
                return new Trajectory
                {
                    Body = body, Points = [.. points], Atmospheric = atmospheric,
                    Impact = new ImpactPoint(hit, hitT, (hitV - Vessel.SurfaceVelocity(body, hit)).Length(),
                        Math.Asin(Math.Clamp(fixedPos.Y / fixedPos.Length(), -1.0, 1.0)) * 180.0 / Math.PI,
                        Math.Atan2(-fixedPos.Z, fixedPos.X) * 180.0 / Math.PI),
                };
            }

            (r, v, t) = (r1, v1, t1);
            if (step % every == 0)
            {
                points.Add(r);
                if (points.Count >= MaxPoints)
                {
                    // Trop de points : on en garde un sur deux et on espace les suivants.
                    points = [.. points.Where((_, i) => i % 2 == 0)];
                    every *= 2;
                }
            }
        }
        points.Add(r);
        return new Trajectory { Body = body, Points = [.. points], Atmospheric = atmospheric };
    }

    /// <summary>Hauteur au-dessus du sol (relief, ou sphère sans relief connu).</summary>
    private static double Clearance(CelestialBody body, IGround? ground, DVec3 r, double t)
    {
        var sphere = r.Length() - body.Radius;
        if (ground is null || sphere > ground.MaxHeight + 100.0)
            return sphere;
        return ground.Distance(r, t);
    }

    private static DVec3 Acceleration(CelestialBody body, DVec3 r, DVec3 v, double mass, double dragArea, double chuteArea, ParachuteModule? chute)
    {
        var radius = r.Length();
        var a = r * (-body.Mu / (radius * radius * radius));
        if (body.Atmosphere is not { } air)
            return a;
        var altitude = radius - body.Radius;
        if (altitude >= air.Height)
            return a;
        var density = air.DensityAt(altitude);
        if (density <= 0.0)
            return a;
        var u = v - Vessel.SurfaceVelocity(body, r);
        var speed = u.Length();
        if (speed < 0.01)
            return a;
        var area = dragArea * Atmosphere.MachFactor(speed / air.SpeedOfSound);
        if (chute is not null && chuteArea > 0.0 && air.PressureAtmAt(altitude) > chute.MinPressure && speed < chute.MaxSpeed)
            area += chuteArea;
        return a - u * (0.5 * density * speed * area / mass);
    }

    private static (DVec3 R, DVec3 V) Rk4(CelestialBody body, DVec3 r, DVec3 v, double t, double h, double mass,
        double dragArea, double chuteArea, ParachuteModule? chute)
    {
        DVec3 A(DVec3 rr, DVec3 vv) => Acceleration(body, rr, vv, mass, dragArea, chuteArea, chute);
        var k1v = A(r, v); var k1r = v;
        var k2v = A(r + k1r * (h / 2), v + k1v * (h / 2)); var k2r = v + k1v * (h / 2);
        var k3v = A(r + k2r * (h / 2), v + k2v * (h / 2)); var k3r = v + k2v * (h / 2);
        var k4v = A(r + k3r * h, v + k3v * h); var k4r = v + k3v * h;
        return (r + (k1r + k2r * 2 + k3r * 2 + k4r) * (h / 6), v + (k1v + k2v * 2 + k3v * 2 + k4v) * (h / 6));
    }
}
