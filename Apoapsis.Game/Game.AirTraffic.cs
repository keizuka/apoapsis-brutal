using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Trafic des aéroports : autour de chaque aéroport proche de la caméra, un avion décolle puis un autre se pose, toutes
/// les <see cref="TrafficCycle"/> secondes. Leurs trajectoires sont tirées de l'heure (comme les colons), sans physique :
/// roulage, rotation et montée dans l'axe ; approche sur la pente de 3°, arrondi, freinage puis dégagement de la piste.
/// Pas de trafic sur la piste où l'on roule ou vers laquelle on approche, ni en accéléré.
/// </summary>
public sealed partial class Game
{
    /// <summary>Durée d'un cycle d'un aéroport (s) : un décollage au début, un atterrissage à mi-cycle.</summary>
    public const double TrafficCycle = 300.0;

    /// <summary>Distance de la caméra à l'aéroport au-delà de laquelle son trafic n'est pas dessiné (m).</summary>
    public const double TrafficRange = 40_000.0;

    // Décollage : accélération au sol, vitesse de rotation, montée ; approche : distance de départ, vitesse, freinage.
    private const double RollAccel = 2.5, RotateSpeed = 70.0, ClimbRate = 9.0, ClimbAccel = 1.2, CruiseSpeed = 150.0;
    private const double ApproachStart = 15_000.0, ApproachSpeed = 70.0, RollOutDecel = 2.0, TaxiSpeed = 10.0;

    /// <summary>Vol en cours d'un aéroport : position le long de l'axe depuis le point visé (m), hauteur (m), vitesse au sol, pente (rad), train sorti.</summary>
    public readonly record struct TrafficState(bool Departure, double Along, double Height, double Speed, double Climb, bool Gear);

    /// <summary>
    /// État d'un vol du cycle à <paramref name="t"/> secondes de son début (null : fini, l'avion n'est plus là). Départ :
    /// part du seuil ; arrivée : part à <see cref="ApproachStart"/> m du point visé (200 m après le seuil).
    /// </summary>
    public static TrafficState? TrafficAt(bool departure, double t)
    {
        if (t < 0.0)
            return null;
        if (departure)
        {
            var rotate = RotateSpeed / RollAccel;
            if (t < rotate)
                return new TrafficState(true, -200.0 + 0.5 * RollAccel * t * t, 0.0, RollAccel * t, 0.0, true);
            var tau = t - rotate;
            var speed = Math.Min(RotateSpeed + ClimbAccel * tau, CruiseSpeed);
            var accelTime = (CruiseSpeed - RotateSpeed) / ClimbAccel;
            var flown = tau < accelTime
                ? RotateSpeed * tau + 0.5 * ClimbAccel * tau * tau
                : RotateSpeed * accelTime + 0.5 * ClimbAccel * accelTime * accelTime + CruiseSpeed * (tau - accelTime);
            var along = -200.0 + 0.5 * RotateSpeed * rotate + flown;
            if (along > 30_000.0)
                return null;
            var height = ClimbRate * tau;
            return new TrafficState(true, along, height, speed, Math.Atan2(ClimbRate, speed), height < 300.0);
        }
        var glide = 3.0 * Math.PI / 180.0;
        var approach = ApproachStart / ApproachSpeed;
        if (t < approach)
        {
            var left = ApproachStart - ApproachSpeed * t;
            // Arrondi : sous 15 m, la descente s'adoucit jusqu'au contact.
            var height = Math.Tan(glide) * left;
            var flare = height < 15.0 ? 15.0 * Math.Pow(height / 15.0, 1.6) : height;
            return new TrafficState(false, -left, flare, ApproachSpeed, height < 15.0 ? -glide * 0.3 : -glide, true);
        }
        var rollTime = (ApproachSpeed - TaxiSpeed) / RollOutDecel;
        var r = t - approach;
        if (r > rollTime)
            return null;
        return new TrafficState(false, ApproachSpeed * r - 0.5 * RollOutDecel * r * r, 0.0, ApproachSpeed - RollOutDecel * r, 0.0, true);
    }

    /// <summary>Hauteur du centre de masse au-dessus du revêtement quand l'avion est posé sur ses roues (m), amortisseurs
    /// écrasés d'environ 25 cm sous son poids.</summary>
    public static double RestHeight(Vessel v)
    {
        var com = v.CenterOfMassLocal;
        var best = 0.0;
        foreach (var p in v.Parts)
            if (p.Module<WheelModule>() is { } w)
            {
                var (mount, leg, _, _) = Vessel.WheelFrame(p, w);
                best = Math.Max(best, -((mount - com) + leg * w.Reach).Z);
            }
        return Math.Max(best - 0.25, 0.0);
    }

    private readonly Dictionary<string, (Vessel Departure, Vessel Arrival)> _traffic = [];

    /// <summary>Avions du trafic dessinés à la dernière frame (tests, compte rendu).</summary>
    public List<Vessel> TrafficShown { get; } = [];

    private Vessel? NewTrafficPlane(string name)
    {
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "faucon");
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } v)
            return null;
        v.Name = name;
        v.IsDebris = false;
        foreach (var e in v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
            e.Active = true;
        return v;
    }

    /// <summary>Place et dessine les avions du trafic des aéroports proches de <paramref name="camPos"/>.</summary>
    private void AppendTraffic(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        TrafficShown.Clear();
        var body = Vessel.RefBody;
        if (System.WarpIndex > 0 || !body.HasAtmosphere)
            return;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        var mine = Approach()?.Runway;
        foreach (var c in _complexes.Where(c => c.Body == body && c.Site.IsAirport && c.RunwayDirection is not null))
        {
            var dirBody = c.RunwayDirection!.Value;
            var level = body.Radius + c.RunwayLevel + TerrainField.DeckThickness;
            var center = frame.ToInertial(dirBody) * level;
            if ((bodyAbs + center - camPos).Length() > TrafficRange)
                continue;
            // On roule sur cette piste, ou on s'y pose : elle est à nous.
            var axisI = frame.ToInertial(c.RunwayAxis);
            var upI = center.Normalized();
            var offset = Vessel.Position - center;
            var onRunway = (Vessel.Landed || RadarAltitude < 50.0) && Math.Abs(offset.Dot(axisI)) < LaunchComplex.RunwayHalfLength + 500.0
                && Math.Abs(offset.Dot(axisI.Cross(upI))) < 300.0;
            if (onRunway || mine == c.Site.Name)
                continue;
            if (!_traffic.TryGetValue(c.Site.Id, out var planes))
            {
                if (NewTrafficPlane($"Vol au départ de {c.Site.Name}") is not { } dep || NewTrafficPlane($"Vol à l'arrivée à {c.Site.Name}") is not { } arr)
                    continue;
                _traffic[c.Site.Id] = planes = (dep, arr);
            }
            // Cycles décalés d'un aéroport à l'autre.
            var phase = (uint)c.Site.Id.Aggregate(17, (h, ch) => h * 31 + ch) % (uint)TrafficCycle;
            var cycle = ((ut + phase) % TrafficCycle + TrafficCycle) % TrafficCycle;
            // Point visé : 200 m après le seuil (seuil à 250 m du début de la piste).
            var aim = center - axisI * (LaunchComplex.RunwayHalfLength - 450.0);
            foreach (var (plane, start) in new[] { (planes.Departure, 0.0), (planes.Arrival, TrafficCycle * 0.5) })
            {
                // Le vol commencé au cycle précédent peut être encore en l'air.
                var t = cycle - start;
                if (t < 0.0)
                    t += TrafficCycle;
                if (TrafficAt(plane == planes.Departure, t) is not { } s)
                    continue;
                var at = aim + axisI * s.Along;
                var up = at.Normalized();
                var axis = (axisI - up * axisI.Dot(up)).Normalized();
                var nose = (axis * Math.Cos(s.Climb) + up * Math.Sin(s.Climb)).Normalized();
                // Assiette : nez un peu au-dessus de la trajectoire (incidence), plus en montée.
                var pitch = s.Height > 0.5 ? (s.Departure ? 0.08 : 0.05) : 0.0;
                var noseUp = (nose * Math.Cos(pitch) + up * Math.Sin(pitch)).Normalized();
                var top = (up - noseUp * up.Dot(noseUp)).Normalized();
                plane.Ut = ut;
                plane.Attitude = DQuat.FromBasis(noseUp.Cross(top), noseUp, top).Normalized();
                plane.Position = up * (level + s.Height + RestHeight(plane));
                plane.Velocity = Vessel.SurfaceVelocity(body, plane.Position) + nose * s.Speed;
                plane.GearDown = s.Gear;
                plane.Flaps = s.Departure ? (s.Gear ? 0.4 : 0.0) : 1.0;
                plane.Throttle = s.Departure ? 1.0 : s.Height > 0.0 ? 0.35 : 0.05;
                foreach (var w in plane.Wheels)
                    w.Extension = Math.Clamp(w.Extension + ((s.Gear ? 1.0 : 0.0) - w.Extension) * 0.05, 0.0, 1.0);
                foreach (var e in plane.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
                    e.Rpm = plane.Throttle;
                VesselMesh.Append(plane, bodyAbs + plane.Position, camPos, scene);
                TrafficShown.Add(plane);
            }
        }
    }
}
