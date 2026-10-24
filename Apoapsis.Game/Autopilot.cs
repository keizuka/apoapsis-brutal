using Apoapsis.Core;

namespace Apoapsis.Game;

public enum AutopilotMode { Off, Ascent, Landing, LunarLanding, Rendezvous, Docking }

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
public sealed class Autopilot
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
        Mode = AutopilotMode.Off;
        Phase = "";
    }

    public void Update(Game game, double dt)
    {
        if (Mode == AutopilotMode.Off || dt <= 0.0)
            return;
        var v = game.Vessel;
        if (v.Crashed || game.IsPassenger)
        {
            Stop(v);
            return;
        }
        switch (Mode)
        {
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

    private void Point(Vessel v, DVec3 direction)
    {
        v.ManeuverTarget = direction.Normalized();
        if (!v.SasOn || v.SasMode != SasMode.Maneuver)
            v.SetSas(SasMode.Maneuver);
    }

    private void Ascent(Game game, Vessel v, double dt)
    {
        var body = v.RefBody;
        var up = v.Position.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() > 1e-9 ? east.Normalized() : DVec3.UnitX;
        var altitude = v.Position.Length() - body.Radius;
        var orbit = v.OsculatingOrbit;
        var apo = orbit.Apoapsis() - body.Radius;
        var peri = orbit.Periapsis() - body.Radius;

        // Étage épuisé : on largue (une fois par seconde au plus).
        _stageCooldown -= dt;
        if (v.Throttle > 0.0 && v.AvailableThrust() <= 0.0 && v.CurrentStage > 0 && _stageCooldown <= 0.0)
        {
            game.Stage();
            _stageCooldown = 1.0;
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
        var speed = Math.Clamp(Math.Sqrt(2.0 * amax * 0.3 * Math.Max(dist - standoff, 0.0)), 0.0, 100.0);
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
        // Notre port face au leur : le nez suit l'axe opposé (port au nez) ou le même (port en bas).
        var axis = target.PortAxis(theirs);
        var portLocal = ours.Part.Rotation.Rotate(DVec3.UnitY);
        Point(v, portLocal.Y >= 0.0 ? -axis : axis);

        var face = v.PortFace(ours);
        var error = face - target.PortFace(theirs); // même corps de référence : même repère
        var along = error.Dot(axis);
        var lateral = error - axis * along;
        var aligned = v.PortAxis(ours).Dot(-axis) > 0.995;
        // Hors de l'axe ou de travers : on recule jusqu'à 8 m et on corrige ; dans l'axe,
        // on avance (0,1–0,8 m/s, plus lent près du port) ; trop loin (face dépassée) : recul.
        var onAxis = aligned && lateral.Length() < 0.3;
        var approach = along < -0.05 ? -0.3
            : onAxis ? Math.Clamp(along * 0.04, 0.1, 0.8)
            : along < 8.0 ? -0.3 : 0.0;
        var desired = -lateral.Normalized() * Math.Min(lateral.Length() * 0.1, 0.5) - axis * approach;
        if (lateral.LengthSquared() < 1e-8)
            desired = -axis * approach;
        var ourVel = v.PortVelocity(ours) - target.PortVelocity(theirs);
        Translate(v, desired - ourVel, 4.0);
        Phase = aligned ? $"accostage {along:0.0} m" : "alignement";
    }
}
