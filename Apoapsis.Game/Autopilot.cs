using Apoapsis.Core;

namespace Apoapsis.Game;

public enum AutopilotMode { Off, Ascent, Landing, LunarLanding, Rendezvous, Docking, Attitude, Aircraft, RunwayLanding, Translatron, ShuttleEntry }

/// <summary>Orientations du Smart A.S.S.</summary>
public enum AttitudeMode
{
    Prograde, Retrograde, Normal, AntiNormal, RadialOut, RadialIn,
    SurfacePrograde, SurfaceRetrograde, Up, TargetPlus, TargetMinus, RelativePlus, RelativeMinus, Heading,
    /// <summary>Rentrée d'une capsule portante (Apollo) : bouclier en avant, portance vers le haut (voir <see cref="Autopilot.Entry"/>).</summary>
    Entry,
}

/// <summary>
/// Pilote automatique (à ×1) : il oriente le vaisseau par le SAS (mode nœud, direction
/// libre) et règle les gaz.
///
/// Ascension : montée verticale, puis virage gravitationnel vers l'est (la pente suit
/// √(altitude / altitude de fin de virage)) jusqu'à ce que l'apoapse atteigne l'orbite
/// visée ; roue libre jusqu'à l'apoapse, puis circularisation prograde. Les étages
/// vides sont largués d'eux-mêmes.
///
/// Atterrissage : rétrograde par rapport au sol ; la vitesse de descente visée découle
/// de la distance d'arrêt (v = √(2·a·h) avec 70 % de la décélération disponible),
/// puis 2 m/s au contact ; train sorti sous 2 km.
/// </summary>
public sealed partial class Autopilot
{
    public AutopilotMode Mode { get; private set; }
    public double TargetAltitude { get; private set; } = 200e3;
    public string Phase { get; private set; } = "";

    private double _stageCooldown;

    public void StartAscent(double altitude)
    {
        Mode = AutopilotMode.Ascent;
        TargetAltitude = altitude;
        Phase = "montée verticale";
    }

    public void StartLanding()
    {
        Mode = AutopilotMode.Landing;
        Phase = "descente";
    }

    /// <summary>
    /// Alunissage guidé comme Apollo : P63 (freinage vers la « porte haute », 2,2 km au-dessus
    /// et 4 km avant le site), P64 (approche jusqu'à 30 m au-dessus du site), P66 (descente
    /// verticale à 1 m/s). Chaque phase suit la loi de guidage quadratique d'Apollo :
    /// a = 6(r_T − r)/t² − (4v + 2v_T)/t, plus la gravité. Le site est pris devant, à la
    /// distance de freinage. Ce n'est pas le code de Luminary : une réimplémentation de ses lois.
    /// </summary>
    public void StartLunarLanding(Game game)
    {
        var v = game.Vessel;
        var body = v.RefBody;
        var up = v.Position.Normalized();
        var surface = v.Velocity - Vessel.SurfaceVelocity(body, v.Position);
        var horizontal = surface - up * surface.Dot(up);
        var track = horizontal.LengthSquared() > 1.0 ? horizontal.Normalized() : up.AnyPerpendicular().Normalized();
        var accel = Math.Max(MaxAccel(v), 0.5);
        var g = body.Mu / v.Position.LengthSquared();
        // Distance de freinage (avec la gravité à compenser), puis le site au sol.
        _ = g;
        var downrange = horizontal.LengthSquared() / (2.0 * accel * 0.85) + 4000.0;
        var angle = downrange / body.Radius;
        var siteDir = (up * Math.Cos(angle) + track * Math.Sin(angle)).Normalized();
        var height = game.GroundFor(body)?.Field.Height(BodyFrame.At(body, game.System.Ut).ToBody(siteDir)) ?? 0.0;
        _site = siteDir * (body.Radius + height);
        _track = track;
        Mode = AutopilotMode.LunarLanding;
        BeginPhase(v, "P63 freinage");
        game.Log($"Pilote auto : alunissage guidé, site à {downrange / 1000:0} km");
    }

    /// <summary>Rendez-vous final avec la cible (moins de 50 km), puis amarrage automatique.</summary>
    public bool StartRendezvous(Game game)
    {
        if (game.Target is not { } target || target.RefBody != game.Vessel.RefBody)
            return false;
        Mode = AutopilotMode.Rendezvous;
        Phase = "approche";
        game.Vessel.RcsOn = true;
        return true;
    }

    public void Stop(Vessel v)
    {
        if (Mode != AutopilotMode.Off)
        {
            v.Throttle = 0.0;
            v.Translate = DVec3.Zero;
        }
        if (Mode == AutopilotMode.Attitude && AttitudeTarget == AttitudeMode.Entry)
            v.UserControl = DVec3.Zero; // le roulis de rentrée rend la main
        v.PitchTrim = 0.0;
        Mode = AutopilotMode.Off;
        Phase = "";
    }

    public void Update(Game game, double dt)
    {
        _dtNow = Math.Max(dt, 0.0);
        if ((Mode == AutopilotMode.Off && !AutoStage) || dt <= 0.0)
            return;
        var v = game.Vessel;
        if (v.Crashed || game.IsPassenger)
        {
            Stop(v);
            return;
        }
        // Étagement automatique (indépendant du mode) : étage vide largué.
        _stageCooldown -= dt;
        if (AutoStage && v.CurrentStage > 0 && _stageCooldown <= 0.0 && v.Throttle > 0.0
            && ((v.ActiveEngines.Any() && v.AvailableThrust() <= 0.0) || SpentBoosters(v)))
        {
            game.Stage();
            _stageCooldown = 1.0;
        }
        switch (Mode)
        {
            case AutopilotMode.Attitude:
                Attitude(game, v);
                break;
            case AutopilotMode.Aircraft:
                Aircraft(game, v, dt);
                break;
            case AutopilotMode.RunwayLanding:
                RunwayLanding(game, v, dt);
                break;
            case AutopilotMode.Translatron:
                Translatron(game, v);
                break;
            case AutopilotMode.ShuttleEntry:
                ShuttleReturn(game, v, dt);
                break;
            case AutopilotMode.Ascent:
                Ascent(game, v, dt);
                break;
            case AutopilotMode.Landing:
                Landing(game, v);
                break;
            case AutopilotMode.LunarLanding:
                LunarLanding(game, v, dt);
                break;
            case AutopilotMode.Rendezvous:
                Rendezvous(game, v);
                break;
            case AutopilotMode.Docking:
                Docking(game, v);
                break;
        }
    }

    /// <summary>
    /// L'étage suivant ne fait que larguer des moteurs éteints après leur durée programmée
    /// (jupe des propulseurs de l'Atlas après le BECO), ou un poids mort marqué « jettison »
    /// (tour de sauvetage) une fois sorti de l'atmosphère dense : on le déclenche sans
    /// attendre que le moteur en marche s'épuise.
    /// </summary>
    private static bool SpentBoosters(Vessel v)
    {
        var next = v.Parts.Where(p => p.Stage == v.CurrentStage - 1).ToList();
        if (next.Count == 0 || next.Any(p => p.Module<DecouplerModule>() is not { Fired: false }))
            return false;
        if (next.All(p => p.Module<DecouplerModule>()!.Jettison))
            return !v.RefBody.HasAtmosphere || v.AltitudeM > v.RefBody.AtmoHeight * 0.5;
        var engines = next.SelectMany(Part.Subtree).Select(p => p.Module<EngineModule>()).OfType<EngineModule>().ToList();
        // Épuisés : coupure programmée, ou propulseur qui n'a plus d'ergols (boosters à poudre de la navette, blocs
        // latéraux à liquide de la R-7).
        return engines.Count > 0 && engines.All(e => e.Cutoff || e.Flameout);
    }

    private void Point(Vessel v, DVec3 direction)
    {
        v.ManeuverTarget = direction.Normalized();
        if (!v.SasOn || v.SasMode != SasMode.Maneuver)
            v.SetSas(SasMode.Maneuver);
    }

    /// <summary>
    /// Montée sans atmosphère (LM qui quitte la Lune, comme P12) : une dizaine de secondes à la verticale pour dégager
    /// le sol, puis presque toute la poussée à l'horizontale ; la part verticale suit une vitesse de montée qui amène à
    /// l'altitude visée (et compense la pesanteur moins la force centrifuge). Moteur coupé à la vitesse orbitale :
    /// orbite à peu près circulaire, sans roue libre ni circularisation (c'est le plus économe).
    /// </summary>
    private void AirlessAscent(Game game, Vessel v, DVec3 up, DVec3 along, double altitude)
    {
        var body = v.RefBody;
        var r = v.Position.Length();
        var vz = v.Velocity.Dot(up);
        var vh = (v.Velocity - up * vz).Dot(along);
        var circular = Math.Sqrt(body.Mu / r);
        var aMax = v.AvailableThrust() / Math.Max(v.Mass, 1.0);
        if (vh >= circular - 0.3)
        {
            game.Log($"Pilote auto : en orbite ({altitude / 1000:0} km)");
            Stop(v);
            v.SetSas(SasMode.Stability);
            return;
        }
        v.Throttle = 1.0;
        if (game.RadarAltitude < 60.0 && vz < 12.0)
        {
            Phase = "montée verticale";
            Point(v, up);
            return;
        }
        // Vitesse de montée voulue : vers l'altitude visée en une minute, nulle à l'approche de la vitesse orbitale (sinon
        // l'orbite reste elliptique, périapse bien plus bas), au moins 15 m/s tant que le sol est proche.
        var missing = circular - vh;
        var climb = Math.Clamp((TargetAltitude - altitude) / 60.0, -15.0, 40.0) * Math.Clamp(missing / 600.0, 0.0, 1.0);
        if (game.RadarAltitude < 2000.0)
            climb = Math.Max(climb, 15.0);
        var g = body.Mu / (r * r) - vh * vh / r;
        var av = Math.Clamp(g + (climb - vz) * 0.25, -aMax * 0.5, aMax * 0.95);
        var ah = Math.Sqrt(Math.Max(aMax * aMax - av * av, 0.0));
        // Près de la vitesse orbitale, la poussée baisse pour couper juste.
        if (missing < 20.0 && aMax > 0.0)
            v.Throttle = Math.Clamp(missing / (aMax * 3.0), 0.05, 1.0);
        Phase = $"insertion {vh:0} / {circular:0} m/s";
        Point(v, up * av + along * ah);
    }

    private void Ascent(Game game, Vessel v, double dt)
    {
        var body = v.RefBody;
        var up = v.Position.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() > 1e-9 ? east.Normalized() : DVec3.UnitX;
        // Sans atmosphère, avec une cible en orbite (CSM pour le LM qui remonte, comme P12) : la montée suit son plan.
        if (!body.HasAtmosphere && game.LiveTarget is { } target && target.RefBody == body && !target.Landed)
        {
            var along = target.Position.Cross(target.Velocity).Cross(up);
            if (along.LengthSquared() > 1e-9)
                east = along.Normalized();
        }
        var altitude = v.Position.Length() - body.Radius;
        if (!body.HasAtmosphere)
        {
            AirlessAscent(game, v, up, east, altitude);
            return;
        }
        var orbit = v.OsculatingOrbit;
        var apo = orbit.Apoapsis() - body.Radius;
        var peri = orbit.Periapsis() - body.Radius;

        // Étage épuisé : on largue (une fois par seconde au plus).
        _stageCooldown -= dt;
        if (v.Throttle > 0.0 && (v.AvailableThrust() <= 0.0 || SpentBoosters(v)) && v.CurrentStage > 0 && _stageCooldown <= 0.0)
        {
            game.Stage();
            _stageCooldown = 1.0;
        }

        // Navette : une fois l'apogée visée atteinte, les SSME continuent à l'horizontale (l'assiette tient l'apogée)
        // jusqu'à presque la vitesse orbitale ; MECO quand le périgée sort du sol (ou réservoir vide). Le réservoir externe
        // reste accroché : on le largue, puis les OMS font l'insertion à l'apogée (OMS-2), comme sur le vrai.
        if (v.Parts.Any(p => p.Id == "navette_reservoir") && (Phase == "deuxième étage" || apo >= TargetAltitude))
        {
            if (peri > 40e3 || (v.ActiveEngines.Any() && v.AvailableThrust() <= 0.0))
            {
                game.Log($"Pilote auto : MECO, apogée {apo / 1000:0} km, périgée {peri / 1000:0} km");
                Stop(v);
                v.SetSas(SasMode.Stability);
                return;
            }
            Phase = "deuxième étage";
            var radialSpeed = v.Velocity.Dot(up);
            var level = (v.Velocity - up * radialSpeed).Normalized();
            var tilt = Math.Clamp((TargetAltitude - apo) / 20e3 - radialSpeed / 400.0, -0.7, 0.35);
            Point(v, level * Math.Cos(tilt) + up * Math.Sin(tilt));
            v.Throttle = 1.0;
            return;
        }

        var turnEnd = body.HasAtmosphere ? Math.Min(body.AtmoHeight * 0.65, 60e3) : 12e3;
        if (apo < TargetAltitude && Phase != "circularisation")
        {
            var surfaceSpeed = (v.Velocity - Vessel.SurfaceVelocity(body, v.Position)).Length();
            if (surfaceSpeed < 60.0 && altitude < 1500.0)
            {
                Phase = "montée verticale";
                Point(v, up);
            }
            else
            {
                Phase = "virage gravitationnel";
                var pitchFromVertical = Math.Clamp(Math.Sqrt(Math.Max(altitude, 0.0) / turnEnd), 0.0, 1.0) * (Math.PI / 2.0 * 0.95);
                // Étage supérieur peu puissant : on relève le nez si l'apoapse arrive trop vite
                // (sinon la fusée retombe en gagnant de la vitesse horizontale).
                var radial = v.Velocity.Dot(up);
                var toApoNow = radial > 0.0 ? radial / (body.Mu / v.Position.LengthSquared()) : 0.0;
                if (altitude > turnEnd * 0.5 && toApoNow < 60.0)
                    pitchFromVertical -= Math.Clamp((60.0 - toApoNow) / 60.0, 0.0, 1.0) * 0.7;
                Point(v, up * Math.Cos(pitchFromVertical) + east * Math.Sin(pitchFromVertical));
            }
            v.Throttle = 1.0;
            return;
        }

        if (Phase != "circularisation")
        {
            // Roue libre jusqu'à l'apoapse (on garde la pointe vers l'horizon prograde).
            Phase = "roue libre";
            v.Throttle = 0.0;
            Point(v, v.Velocity);
            var accel = v.AvailableThrust() / Math.Max(v.Mass, 1.0);
            var ra = body.Radius + apo;
            var sma = (orbit.Periapsis() + ra) / 2.0;
            var needed = Math.Sqrt(body.Mu / ra) - Math.Sqrt(body.Mu * (2.0 / ra - 1.0 / sma));
            var burn = accel > 0.0 ? needed / accel : 0.0;
            var toApo = orbit.NextTimeAtTrue(Math.PI, v.Ut) - v.Ut;
            if (toApo < burn * 0.5 + 2.0 || v.Velocity.Dot(up) < 0.0)
                Phase = "circularisation";
            return;
        }

        // Circularisation : on vise la vitesse circulaire horizontale à l'altitude courante
        // (vitesse radiale annulée) et on pousse dans le sens de l'écart.
        var horizontal = (v.Velocity - up * v.Velocity.Dot(up)).Normalized();
        var circular = horizontal * Math.Sqrt(body.Mu / v.Position.Length());
        var dv = circular - v.Velocity;
        var a = v.AvailableThrust() / Math.Max(v.Mass, 1.0);
        Point(v, dv);
        var aligned = v.Nose.Dot(dv.Normalized()) > 0.95;
        v.Throttle = aligned && a > 0.0 ? Math.Clamp(dv.Length() / (a * 2.0), 0.05, 1.0) : 0.0;
        if (v.CurrentStage > 0 && a <= 0.0 && _stageCooldown <= 0.0)
        {
            game.Stage();
            _stageCooldown = 1.0;
        }
        if (dv.Length() < 2.0 || peri >= TargetAltitude * 0.97)
        {
            v.Throttle = 0.0;
            game.Log($"Pilote auto : orbite atteinte ({apo / 1000:0} × {peri / 1000:0} km)");
            Stop(v);
            v.SetSas(SasMode.Prograde);
        }
    }

    private void Landing(Game game, Vessel v)
    {
        var body = v.RefBody;
        var up = v.Position.Normalized();
        var surface = v.Velocity - Vessel.SurfaceVelocity(body, v.Position);
        var height = game.RadarAltitude;
        if (v.Landed || height < 0.3 && surface.Length() < 1.0)
        {
            v.Throttle = 0.0;
            game.Log("Pilote auto : posé");
            Stop(v);
            return;
        }
        if (height < 2000.0)
            v.GearDown = true;

        var g = body.Mu / v.Position.LengthSquared();
        var maxAccel = v.AvailableThrust() / Math.Max(v.Mass, 1.0);
        var descent = -surface.Dot(up);
        var safe = Math.Sqrt(2.0 * Math.Max(maxAccel * 0.7 - g, 0.1) * Math.Max(height - 3.0, 0.0)) + 2.0;

        // Orientation : contre la vitesse sol (et droit vers le haut à la fin).
        var retro = surface.LengthSquared() > 4.0 ? -surface.Normalized() : up;
        Point(v, height < 50.0 ? (retro + up * 2.0).Normalized() : retro);

        Phase = descent > safe ? "freinage" : "descente";
        var error = descent - safe;
        var wanted = g + Math.Clamp(error * 0.8, -g, maxAccel);
        v.Throttle = maxAccel > 0.0 ? Math.Clamp(wanted / maxAccel, 0.0, 1.0) : 0.0;
        if (height > 5000.0 && descent < safe * 0.5)
            v.Throttle = 0.0;
    }

    // ------------------------------------------------------------------ alunissage guidé

    private DVec3 _site, _track;
    private double _tgo;

    private static double MaxAccel(Vessel v) => v.AvailableThrust() / Math.Max(v.Mass, 1.0);

    private void BeginPhase(Vessel v, string phase)
    {
        Phase = phase;
        _tgo = -1.0; // estimé au premier pas de la phase
    }

    private void LunarLanding(Game game, Vessel v, double dt)
    {
        var body = v.RefBody;
        var up = v.Position.Normalized();
        var surface = v.Velocity - Vessel.SurfaceVelocity(body, v.Position);
        var g = body.Mu / v.Position.LengthSquared();
        var amax = MaxAccel(v);
        if (amax <= 0.0)
        {
            if (v.CurrentStage > 0 && _stageCooldown <= 0.0)
            {
                game.Stage(); // moteur de descente pas encore allumé
                _stageCooldown = 1.0;
            }
            _stageCooldown -= dt;
            return;
        }
        if (v.Landed || v.Crashed)
        {
            v.Throttle = 0.0;
            game.Log(v.Crashed ? "Pilote auto : alunissage manqué" : "Pilote auto : posé (« The Eagle has landed »)");
            Stop(v);
            return;
        }
        if (game.RadarAltitude < 2000.0)
            v.GearDown = true;

        var siteUp = _site.Normalized();
        DVec3 targetPos, targetVel;
        if (Phase == "P63 freinage")
        {
            targetPos = _site + siteUp * 2200.0 - _track * 4000.0;
            targetVel = _track * 45.0 - siteUp * 30.0;
        }
        else if (Phase == "P64 approche")
        {
            targetPos = _site + siteUp * 30.0;
            targetVel = -siteUp * 1.0;
        }
        else
        {
            // P66 : descente verticale, vitesse horizontale annulée.
            var horizontal = surface - up * surface.Dot(up);
            var wanted = -up * Math.Clamp(game.RadarAltitude * 0.1, 0.8, 3.0);
            var acc = (wanted - surface) * 0.8 + up * g;
            acc -= horizontal * 0.3;
            Steer(v, acc, amax);
            return;
        }

        var toGo = targetPos - v.Position;
        if (_tgo < 0.0)
        {
            // Durée de la phase : freinage à ~85 % de la poussée (P63), ou le temps de parcourir
            // l'écart à vitesse moyenne (P64).
            var dvNeed = (targetVel - surface).Length();
            _tgo = Phase == "P63 freinage"
                ? Math.Max(dvNeed / (amax * 0.85), 20.0)
                : Math.Max(2.0 * toGo.Length() / Math.Max((surface + targetVel).Length(), 1.0), 20.0);
        }
        _tgo -= dt;
        // Le relief sous la trajectoire n'est pas celui du site : sous 60 m (ou 300 m en P63),
        // on passe en descente verticale.
        var low = Phase == "P63 freinage" ? 300.0 : 60.0;
        if (game.RadarAltitude < low && Phase != "P66 descente verticale")
        {
            BeginPhase(v, Phase == "P63 freinage" ? "P64 approche" : "P66 descente verticale");
            if (game.RadarAltitude < 60.0)
                Phase = "P66 descente verticale";
            return;
        }
        if (_tgo < 3.0)
        {
            BeginPhase(v, Phase == "P63 freinage" ? "P64 approche" : "P66 descente verticale");
            return;
        }
        var command = toGo * (6.0 / (_tgo * _tgo)) - (surface * 4.0 + targetVel * 2.0) / _tgo;
        Steer(v, command + up * g, amax);
    }

    /// <summary>Oriente la poussée selon <paramref name="thrustAccel"/> et règle les gaz.</summary>
    private void Steer(Vessel v, DVec3 thrustAccel, double amax)
    {
        var need = thrustAccel.Length();
        if (need < 1e-6)
        {
            v.Throttle = 0.0;
            return;
        }
        var dir = thrustAccel / need;
        Point(v, dir);
        var aligned = Math.Max(v.Nose.Dot(dir), 0.0);
        v.Throttle = Math.Clamp(need / amax, 0.1, 1.0) * (aligned > 0.9 ? 1.0 : aligned * 0.5);
    }

    // ------------------------------------------------------------------ rendez-vous, amarrage

    private static (DVec3 Offset, DVec3 RelVel) Relative(Game game, Vessel target) =>
        (game.AbsoluteOf(target) - game.AbsoluteOf(game.Vessel), target.Velocity - game.Vessel.Velocity);

    /// <summary>Translation RCS (repère du vaisseau) pour corriger l'écart de vitesse <paramref name="dv"/>.</summary>
    private static void Translate(Vessel v, DVec3 dv, double gain)
    {
        var local = v.Attitude.RotateInverse(dv) * gain;
        v.Translate = local.Length() > 1.0 ? local.Normalized() : local;
    }

    private void Rendezvous(Game game, Vessel v)
    {
        if (game.Target is not { } target || target.RefBody != v.RefBody)
        {
            Stop(v);
            return;
        }
        var (offset, relVel) = Relative(game, target);
        var dist = offset.Length();
        var amax = Math.Max(MaxAccel(v), 0.05);
        // Point d'attente au-delà de la cible (sa taille + 30 m), puis l'accostage prend la main.
        var standoff = Size(target) + Size(v) + 30.0;
        // Vitesse qu'on peut encore annuler ; un grand vaisseau (l'orbiteur) tourne lentement pour freiner : ≈ 2 s par
        // mètre de taille.
        var speed = Math.Clamp(Math.Sqrt(2.0 * amax * 0.3 * Math.Max(dist - standoff, 0.0)), 0.0, 100.0);
        if (Size(v) > 10.0)
            speed = Math.Min(speed, Math.Max(dist - standoff, 0.0) / (2.0 * Size(v)) + 0.2);
        // Les derniers m/s s'annulent au RCS : sur un vaisseau lourd (navette), il est faible, la vitesse se règle sur
        // ce qu'il peut arrêter à temps.
        var rcsAccel = v.Parts.Sum(p => p.Module<RcsModule>()?.Thrust ?? 0.0) / Math.Max(v.Mass, 1.0);
        if (rcsAccel > 0.0 && Size(v) > 10.0)
            speed = Math.Min(speed, Math.Max(Math.Sqrt(2.0 * rcsAccel * 0.5 * Math.Max(dist - standoff, 0.0)), 0.2));
        var desired = dist > 1e-3 ? offset / dist * speed : DVec3.Zero;
        var dv = desired - (-relVel); // notre vitesse relative à la cible = −relVel
        if (dv.Length() > 3.0 && MaxAccel(v) > 0.0)
        {
            // Gros écart : moteur principal (pointer puis pousser).
            Phase = $"approche {dist:0} m";
            v.Translate = DVec3.Zero;
            Point(v, dv);
            v.Throttle = v.Nose.Dot(dv.Normalized()) > 0.98 ? Math.Clamp(dv.Length() / (amax * 2.0), 0.02, 1.0) : 0.0;
        }
        else
        {
            v.Throttle = 0.0;
            Phase = $"approche fine {dist:0} m";
            Point(v, offset);
            Translate(v, dv, 1.0);
        }
        if (dist < standoff + 20.0 && relVel.Length() < 0.5)
        {
            v.Throttle = 0.0;
            Mode = AutopilotMode.Docking;
            Phase = "alignement";
        }
    }

    /// <summary>Rayon du vaisseau autour de son centre de masse (m).</summary>
    private static double Size(Vessel v) =>
        v.Parts.Count == 0 ? 0.0 : v.Parts.Max(p => (p.Position - v.CenterOfMassLocal).Length() + Math.Max(p.Radius, p.Height * 0.5));

    private void Docking(Game game, Vessel v)
    {
        if (v.Ports.Any(p => p.DockedTo is not null))
        {
            game.Log("Pilote auto : amarré");
            Stop(v);
            v.SetSas(SasMode.Stability);
            return;
        }
        if (game.Target is not { } target || v.Ports.FirstOrDefault(p => p.DockedTo is null) is not { } ours
            || target.Ports.Where(p => p.DockedTo is null).MinBy(p => (target.PortFace(p) - v.Position).Length()) is not { } theirs)
        {
            Phase = "pas de port libre";
            Stop(v);
            return;
        }
        v.RcsOn = true;
        v.Throttle = 0.0;
        // Notre port face au leur, où qu'il soit sur le vaisseau (au nez, dessous, ou dans la soute de la navette) :
        // le vaisseau tourne pour amener l'axe de son port sur l'axe opposé à celui de la cible.
        var axis = target.PortAxis(theirs);
        v.HoldAttitude((DQuat.FromTo(v.PortAxis(ours), -axis) * v.Attitude).Normalized());

        var face = v.PortFace(ours);
        var error = face - target.PortFace(theirs); // même corps de référence : même repère
        var along = error.Dot(axis);
        var lateral = error - axis * along;
        var aligned = v.PortAxis(ours).Dot(-axis) > 0.995;
        // Hors de l'axe ou de travers : on recule (8 m, ou la taille du vaisseau : la coque de la navette ne doit pas
        // frôler la station en corrigeant) et on corrige ; dans l'axe, on avance (0,1–0,8 m/s, plus lent près du port) ;
        // trop loin (face dépassée) : recul.
        var onAxis = aligned && lateral.Length() < 0.3;
        var backOff = Size(v) > 10.0 ? 1.5 * Size(v) : 8.0;
        var approach = along < -0.05 ? -0.3
            : onAxis ? Math.Clamp(along * 0.04, 0.1, 0.8)
            : along < backOff || (lateral.Length() > 1.0 && v.Embedded(target)) ? -0.3 : 0.0;
        var desired = -lateral.Normalized() * Math.Min(lateral.Length() * 0.1, 0.5) - axis * approach;
        if (lateral.LengthSquared() < 1e-8)
            desired = -axis * approach;
        var ourVel = v.PortVelocity(ours) - target.PortVelocity(theirs);
        Translate(v, desired - ourVel, 4.0);
        Phase = aligned ? $"accostage {along:0.0} m" : "alignement";
    }

    // ------------------------------------------------------------------ Smart A.S.S.

    /// <summary>Étagement automatique hors des modes (moteurs à sec → étage suivant).</summary>
    public bool AutoStage { get; set; }

    public AttitudeMode AttitudeTarget { get; private set; }
    public double Heading { get; set; } = 90.0;
    public double Pitch { get; set; } = 0.0;

    public void StartAttitude(AttitudeMode mode)
    {
        if (mode == AttitudeMode.Entry)
            (SplashTarget, SplashPredicted, _splashTimer, _splashLambda, _splashSide) = (null, null, 0.0, 1.0, 0.0);
        Mode = AutopilotMode.Attitude;
        AttitudeTarget = mode;
        Phase = mode.ToString();
    }

    /// <summary>Repère local : haut, nord, est (repère inertiel).</summary>
    public static (DVec3 Up, DVec3 North, DVec3 East) Local(Vessel v)
    {
        var up = v.Position.Normalized();
        var north = DVec3.UnitY - up * DVec3.UnitY.Dot(up);
        north = north.LengthSquared() > 1e-9 ? north.Normalized() : up.AnyPerpendicular().Normalized();
        return (up, north, north.Cross(up));
    }

    /// <summary>Cap (°, 0 = nord, 90 = est), assiette et inclinaison (°, droite positive) du vaisseau.</summary>
    public static (double Heading, double Pitch, double Bank) Angles(Vessel v)
    {
        var (up, north, east) = Local(v);
        var nose = v.Nose;
        var heading = Math.Atan2(nose.Dot(east), nose.Dot(north)) * 180.0 / Math.PI;
        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0)) * 180.0 / Math.PI;
        var right = v.Attitude.Rotate(DVec3.UnitX);
        var bank = Math.Asin(Math.Clamp(-right.Dot(up), -1.0, 1.0)) * 180.0 / Math.PI;
        return ((heading + 360.0) % 360.0, pitch, bank);
    }

    private static DVec3 HeadingVector(Vessel v, double headingDeg, double pitchDeg)
    {
        var (up, north, east) = Local(v);
        var h = headingDeg * Math.PI / 180.0;
        var p = pitchDeg * Math.PI / 180.0;
        return (north * Math.Cos(h) + east * Math.Sin(h)) * Math.Cos(p) + up * Math.Sin(p);
    }

    /// <summary>Point d'amerrissage visé par la rentrée guidée (repère du corps), et le dernier point prévu.</summary>
    public DVec3? SplashTarget { get; private set; }
    public DVec3? SplashPredicted { get; private set; }

    private double _splashTimer, _splashLambda = 1.0, _splashSide, _dtNow;

    /// <summary>
    /// Rentrée d'une capsule à centre de masse décalé (Apollo : finesse 0,3 le long de son axe −Z) : hors de l'air, bouclier
    /// en avant (rétrograde au SAS) ; dans l'air, SAS coupé, la capsule se tient seule bouclier en avant et l'on ne commande
    /// que le roulis. À l'entrée dans l'air, le point d'amerrissage visé est celui d'une rentrée à demi-portance (comme la
    /// cible du sol, P67 d'Apollo) ; ensuite, toutes les deux secondes, la part verticale de la portance λ qui y mène est
    /// cherchée sur le prédicteur (GeminiEntry.Predict) et la portance latérale va du côté de la cible (renversée quand
    /// l'écart change de côté). Un rebond hors de l'air prévu compte comme bien trop long : la portance passe vers le bas.
    /// </summary>
    private void Entry(Game game, Vessel v)
    {
        var air = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        if (v.DynamicPressure < 50.0 || air.LengthSquared() < 1.0)
        {
            Point(v, -air);
            Phase = "bouclier en avant";
            return;
        }
        if (v.SasOn)
            v.ToggleSas();
        var body = v.RefBody;
        var u = air.Normalized();
        var up = v.Position.Normalized();
        var shield = v.Parts.Where(p => p.BluntOffset > 0.0).MaxBy(p => p.FrontalArea(false));
        if (shield is not null && v.Mass > 0.0 && (_splashTimer -= _dtNow) <= 0.0 && air.Length() > 1500.0)
        {
            _splashTimer = 2.0;
            var dragArea = shield.DragBase * shield.FrontalArea(false);
            var here = BodyFrame.At(body, game.System.Ut).ToBody(v.Position);
            DVec3? Land(double lambda, double mu) => GeminiEntry.Predict(body, v.Position, v.Velocity, game.System.Ut, v.Mass, dragArea,
                shield.LiftToDrag, lambda, mu) is { } hit ? hit.Fixed : null;
            SplashTarget ??= Land(0.5, 0.0);
            if (SplashTarget is { } target)
            {
                // Côté de la cible : signe de l'écart latéral par rapport à la route.
                var n = here.Normalized().Cross(target.Normalized());
                var track = BodyFrame.At(body, game.System.Ut).ToBody(air);
                var cross = n.LengthSquared() > 1e-12 ? -track.Normalized().Dot(n.Normalized()) : 0.0;
                if (_splashSide == 0.0 || Math.Abs(cross) > 0.02)
                    _splashSide = cross >= 0.0 ? 1.0 : -1.0;
                // Portée prévue sans portance latérale : les renversements de l'inclinaison l'annulent en moyenne.
                // Pas de point de chute (rebond hors de l'air) : bien trop long.
                double Downrange(double lambda) =>
                    Land(lambda, 0.0) is { } p ? ShuttleEntry.Along(body, here, target, p) : double.MaxValue;
                var want = ShuttleEntry.Along(body, here, target, target);
                double lo = -1.0, hi = 1.0;
                if (Downrange(hi) <= want)
                    _splashLambda = hi;
                else if (Downrange(lo) >= want)
                    _splashLambda = lo;
                else
                {
                    for (var k = 0; k < 10; k++)
                    {
                        var mid = (lo + hi) / 2.0;
                        if (Downrange(mid) < want)
                            lo = mid;
                        else
                            hi = mid;
                    }
                    _splashLambda = (lo + hi) / 2.0;
                }
                SplashPredicted = Land(_splashLambda, 0.0);
            }
        }
        // Inclinaison voulue : celle du guidage (λ) ; un rebond prévu le pousse lui-même vers le bas. Garde anti-rebond
        // (comme la phase « upcontrol » d'Apollo) : remonter au-dessus de 55 km plus vite que la vitesse circulaire, c'est
        // ressortir de l'air ; la portance ne pousse plus vers le haut.
        var lambda = _splashLambda;
        var circular = Math.Sqrt(body.Mu / v.Position.Length());
        if (v.Velocity.Dot(up) > 0.0 && v.AltitudeM > 55e3 && v.Velocity.Length() > circular)
            lambda = Math.Min(lambda, 0.0);
        // Allègement de la charge en descente : au-delà de 5 g, la portance se relève (l'équipage d'Apollo ne dépassait
        // guère 6,5 g).
        var load = v.ProperAcceleration.Length() / 9.81;
        if (v.Velocity.Dot(up) < 0.0 && load > 5.0)
            lambda = Math.Max(lambda, Math.Clamp((load - 5.0) / 1.5, 0.0, 1.0));
        var bank = Math.Acos(Math.Clamp(lambda, -1.0, 1.0));
        bank *= _splashSide == 0.0 ? 1.0 : _splashSide;
        var lift = v.Attitude.Rotate(-DVec3.UnitZ);
        var liftP = lift - u * lift.Dot(u);
        var upP = up - u * up.Dot(u);
        if (liftP.LengthSquared() < 1e-9 || upP.LengthSquared() < 1e-9)
            return;
        liftP = liftP.Normalized();
        upP = upP.Normalized();
        // Angle actuel de la portance depuis la verticale, autour du vent (sens direct autour de −u).
        var current = Math.Atan2(upP.Cross(liftP).Dot(-u), upP.Dot(liftP));
        var err = Math.IEEERemainder(bank - current, 2.0 * Math.PI);
        var w = v.AngularVelocity;
        var along = v.Nose.Dot(-u) >= 0.0 ? 1.0 : -1.0;
        v.UserControl = new DVec3(Math.Clamp(-2.0 * w.X, -1.0, 1.0),
            Math.Clamp(2.0 * err * along - 2.5 * w.Y, -1.0, 1.0),
            Math.Clamp(-2.0 * w.Z, -1.0, 1.0));
        var miss = SplashTarget is { } t2 && SplashPredicted is { } p2 ? (t2 - p2).Length() / 1000.0 : double.NaN;
        Phase = $"portance λ {_splashLambda:0.00}, écart prévu {miss:0} km";
    }

    private void Attitude(Game game, Vessel v)
    {
        if (AttitudeTarget == AttitudeMode.Entry)
        {
            Entry(game, v);
            return;
        }
        var (up, _, _) = Local(v);
        var orbit = (v.Velocity, v.Position.Cross(v.Velocity));
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var radial = (v.Position - v.Velocity.Normalized() * v.Position.Dot(v.Velocity.Normalized())).Normalized();
        DVec3? dir = AttitudeTarget switch
        {
            AttitudeMode.Prograde => v.Velocity,
            AttitudeMode.Retrograde => -v.Velocity,
            AttitudeMode.Normal => orbit.Item2,
            AttitudeMode.AntiNormal => -orbit.Item2,
            AttitudeMode.RadialOut => radial,
            AttitudeMode.RadialIn => -radial,
            AttitudeMode.SurfacePrograde => surface,
            AttitudeMode.SurfaceRetrograde => -surface,
            AttitudeMode.Up => up,
            AttitudeMode.TargetPlus when game.Target is { } t => game.AbsoluteOf(t) - game.AbsoluteOf(v),
            AttitudeMode.TargetMinus when game.Target is { } t => game.AbsoluteOf(v) - game.AbsoluteOf(t),
            AttitudeMode.RelativePlus when game.Target is { } t => v.Velocity - t.Velocity,
            AttitudeMode.RelativeMinus when game.Target is { } t => t.Velocity - v.Velocity,
            AttitudeMode.Heading => HeadingVector(v, Heading, Pitch),
            _ => null,
        };
        if (dir is { } d && d.LengthSquared() > 1e-9)
            Point(v, d);
    }

    // ------------------------------------------------------------------ avion

    public double HoldHeading { get; set; } = 90.0;
    public double HoldAltitude { get; set; } = 2000.0;
    public double HoldSpeed { get; set; } = 120.0;
    public bool HoldHeadingOn { get; set; } = true;
    public bool HoldAltitudeOn { get; set; } = true;
    public bool HoldSpeedOn { get; set; } = true;

    private double _lastPitch, _lastBank;

    /// <summary>Ralliement : l'avion met le cap sur ce vaisseau ou cette structure (même astre), jusqu'à 2 km.</summary>
    public Vessel? Destination { get; set; }

    public void StartAircraft(Vessel v)
    {
        Mode = AutopilotMode.Aircraft;
        Destination = null;
        Phase = "tenue";
        var (h, _, _) = Angles(v);
        HoldHeading = Math.Round(h);
        HoldAltitude = Math.Round(Math.Max(v.Position.Length() - v.RefBody.Radius, 500.0) / 50.0) * 50.0;
        var speed = (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length();
        HoldSpeed = Math.Round(Math.Max(speed, 80.0));
        ResetRates(v);
    }

    private void ResetRates(Vessel v)
    {
        var (_, p, b) = Angles(v);
        (_lastPitch, _lastBank) = (p, b);
        if (v.SasOn)
            v.ToggleSas();
    }

    /// <summary>Gouvernes d'avion : assiette et inclinaison visées, gaz pour la vitesse.</summary>
    private void Fly(Vessel v, double dt, double targetPitch, double targetBank, double? targetSpeed, double rudder = 0.0)
    {
        if (v.SasOn)
            v.ToggleSas();
        var (_, pitch, bank) = Angles(v);
        var pitchRate = (pitch - _lastPitch) / dt;
        var bankRate = (bank - _lastBank) / dt;
        (_lastPitch, _lastBank) = (pitch, bank);
        v.UserControl = new DVec3(
            Math.Clamp(0.08 * (targetPitch - pitch) - 0.03 * pitchRate, -1.0, 1.0),
            Math.Clamp(0.03 * (targetBank - bank) - 0.035 * bankRate, -1.0, 1.0),
            Math.Clamp(rudder, -1.0, 1.0));
        if (targetSpeed is { } want)
        {
            var speed = (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length();
            v.Throttle = Math.Clamp(v.Throttle + (want - speed) * 0.02 * dt * 10.0, 0.0, 1.0);
        }
    }

    private static double Wrap180(double deg) => ((deg + 540.0) % 360.0) - 180.0;

    private void Aircraft(Game game, Vessel v, double dt)
    {
        // Ralliement : cap au plus court vers la destination ; à 2 km, on la survole et on garde le cap.
        if (Destination is { } goal)
        {
            var toGoal = goal.RefBody == v.RefBody ? goal.Position - v.Position : DVec3.Zero;
            var (gUp, gNorth, gEast) = Local(v);
            var flat = toGoal - gUp * toGoal.Dot(gUp);
            if (goal.RefBody != v.RefBody || flat.Length() < 2000.0)
            {
                game.Log(goal.RefBody != v.RefBody ? "Pilote auto : destination sur un autre astre" : $"Pilote auto : {goal.Name} rallié");
                Destination = null;
            }
            else
                HoldHeading = Math.Round((Math.Atan2(flat.Dot(gEast), flat.Dot(gNorth)) * 180.0 / Math.PI + 360.0) % 360.0);
        }
        var (heading, _, _) = Angles(v);
        var (up, _, _) = Local(v);
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var speed = Math.Max(surface.Length(), 30.0);
        var altitude = v.Position.Length() - v.RefBody.Radius;
        var vs = surface.Dot(up);
        var targetVs = HoldAltitudeOn ? Math.Clamp((HoldAltitude - altitude) * 0.08, -25.0, 25.0) : vs;
        var targetPitch = Math.Clamp(Math.Asin(Math.Clamp(targetVs / speed, -0.5, 0.5)) * 180.0 / Math.PI + 3.0 + (targetVs - vs) * 0.3, -15.0, 20.0);
        var targetBank = HoldHeadingOn ? Math.Clamp(Wrap180(HoldHeading - heading) * 1.2, -30.0, 30.0) : 0.0;
        Fly(v, dt, targetPitch, targetBank, HoldSpeedOn ? HoldSpeed : null);
        Phase = $"cap {heading:000}  alt {altitude:0} m  {speed:0} m/s"
                + (Destination is { } d ? $"  → {d.Name} {(d.Position - v.Position).Length() / 1000.0:0.0} km" : "");
    }

    // ------------------------------------------------------------------ atterrissage sur piste

    private string _runwayName = "";
    private double _vsIntegral, _lastHeading;

    public bool StartRunwayLanding(Game game, Vessel v)
    {
        if (game.NearestRunway(v) is not { } runway)
            return false;
        _runwayName = runway.Name;
        Mode = AutopilotMode.RunwayLanding;
        Phase = "ralliement";
        _vsIntegral = 0.0;
        ResetRates(v);
        return true;
    }

    /// <summary>
    /// Atterrissage sur la piste la plus proche : ralliement d'un point à 8 km dans l'axe à
    /// 600 m, finale sur un plan de descente de 3° vers un point à 200 m du seuil (axe tenu
    /// par l'écart latéral), arrondi sous 12 m, puis gaz coupés et freins jusqu'à l'arrêt.
    /// </summary>
    private void RunwayLanding(Game game, Vessel v, double dt)
    {
        if (game.NearestRunway(v) is not { } runway)
        {
            Stop(v);
            return;
        }
        var (up, _, _) = Local(v);
        var axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
        var side = axis.Cross(up);
        var aim = runway.Threshold + axis * 200.0;
        var toAim = aim - v.Position;
        var along = toAim.Dot(axis);          // distance restante jusqu'au point visé (le long de l'axe)
        var lateral = -toAim.Dot(side);       // écart à droite de l'axe
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var speed = surface.Length();
        var height = v.Position.Length() - (v.RefBody.Radius + runway.Level);
        var (heading, _, _) = Angles(v);
        double HeadingOf(DVec3 d)
        {
            var (_, north, east) = Local(v);
            return (Math.Atan2(d.Dot(east), d.Dot(north)) * 180.0 / Math.PI + 360.0) % 360.0;
        }

        if (v.GroundedWheels > 0 || v.Landed)
        {
            // Roulage : gaz coupés, freins, nez dans l'axe.
            Phase = "roulage";
            v.Throttle = 0.0;
            v.Brakes = true;
            // Axe tenu par l'écart latéral, amorti par la vitesse de lacet.
            var wanted = HeadingOf(axis) - Math.Clamp(lateral / 15.0, -8.0, 8.0);
            var err = Wrap180(wanted - heading);
            var yawRate = Wrap180(heading - _lastHeading) / dt;
            _lastHeading = heading;
            v.UserControl = new DVec3(0.0, 0.0, -Math.Clamp(err * 0.04 - yawRate * 0.15, -1.0, 1.0));
            if (speed < 1.0)
            {
                game.Log($"Pilote auto : posé sur la piste de {_runwayName}");
                Stop(v);
            }
            return;
        }

        if (height < 2000.0)
            v.GearDown = true;
        if (Phase == "ralliement")
        {
            // Point d'entrée en finale : 8 km avant, à 600 m.
            var faf = aim - axis * 8000.0;
            var toFaf = faf - v.Position;
            var horizontal = toFaf - up * toFaf.Dot(up);
            var targetHeading = HeadingOf(horizontal);
            var targetBank = Math.Clamp(Wrap180(targetHeading - heading) * 1.2, -30.0, 30.0);
            var vs = surface.Dot(up);
            var targetVs = Math.Clamp((600.0 - height) * 0.06, -15.0, 15.0);
            var pitch = Math.Clamp(Math.Asin(Math.Clamp(targetVs / Math.Max(speed, 30.0), -0.5, 0.5)) * 180.0 / Math.PI + 3.0 + (targetVs - vs) * 0.3, -12.0, 15.0);
            Fly(v, dt, pitch, targetBank, 95.0);
            if (horizontal.Length() < 1500.0 || (along > 3000.0 && Math.Abs(lateral) < 300.0 && Math.Abs(Wrap180(HeadingOf(axis) - heading)) < 25.0))
                Phase = "finale";
            return;
        }

        // Finale : plan à 3°, axe tenu par l'écart latéral.
        var glide = Math.Max(along, 0.0) * Math.Tan(3.0 * Math.PI / 180.0);
        var flare = height < 12.0;
        var trackHeading = HeadingOf(axis) - Math.Clamp(lateral / 20.0, -25.0, 25.0); // à droite de l'axe → virer à gauche
        // Route sol plutôt que cap du nez : par vent de travers, l'avion se met en crabe pour rester sur l'axe.
        var flat = surface - up * surface.Dot(up);
        var track = flat.Length() > 5.0 ? HeadingOf(flat) : heading;
        var bankWanted = Math.Clamp(Wrap180(trackHeading - track) * 1.5, flare ? -5.0 : -20.0, flare ? 5.0 : 20.0);
        var vsNow = surface.Dot(up);
        double pitchWanted;
        if (flare)
        {
            Phase = "arrondi";
            pitchWanted = 5.0 + Math.Clamp(-1.5 - vsNow, -2.0, 4.0) * 1.5;
            v.Throttle = 0.0;
        }
        else
        {
            Phase = $"finale {along / 1000.0:0.0} km";
            var targetVs = Math.Clamp((glide - height) * 0.15 - speed * Math.Tan(3.0 * Math.PI / 180.0), -12.0, 4.0);
            // Intégrateur : l'assiette d'équilibre dépend de la masse et de la vitesse.
            _vsIntegral = Math.Clamp(_vsIntegral + (targetVs - vsNow) * dt, -40.0, 40.0);
            pitchWanted = Math.Clamp(Math.Asin(Math.Clamp(targetVs / Math.Max(speed, 30.0), -0.5, 0.5)) * 180.0 / Math.PI + 4.0
                                     + (targetVs - vsNow) * 0.5 + _vsIntegral * 0.25, -10.0, 15.0);
        }
        // Commande de lacet positive = à gauche : un cap à rattraper vers la droite (écart positif) se corrige en négatif.
        var rudder = -Math.Clamp(Wrap180(HeadingOf(axis) - heading) * (flare ? 0.05 : 0.0), -1.0, 1.0);
        Fly(v, dt, pitchWanted, bankWanted, flare ? null : 85.0, rudder);
    }

    // ------------------------------------------------------------------ Translatron

    /// <summary>Vitesse verticale tenue (m/s, + vers le haut) par le Translatron.</summary>
    public double HoldVerticalSpeed { get; set; }

    public void StartTranslatron(double verticalSpeed)
    {
        Mode = AutopilotMode.Translatron;
        HoldVerticalSpeed = verticalSpeed;
        Phase = "vitesse verticale";
    }

    private void Translatron(Game game, Vessel v)
    {
        var (up, _, _) = Local(v);
        var g = v.RefBody.Mu / v.Position.LengthSquared();
        var amax = MaxAccel(v);
        var vs = (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Dot(up);
        Point(v, up);
        var tilt = Math.Max(v.Nose.Dot(up), 0.2);
        var want = (g + (HoldVerticalSpeed - vs) * 1.0) / tilt;
        v.Throttle = amax > 0.0 ? Math.Clamp(want / amax, 0.0, 1.0) : 0.0;
        Phase = $"vit. verticale {vs:+0.0;-0.0} / {HoldVerticalSpeed:+0.0;-0.0} m/s";
    }
}
