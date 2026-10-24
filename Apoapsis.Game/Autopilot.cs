using Apoapsis.Core;

namespace Apoapsis.Game;

public enum AutopilotMode { Off, Ascent, Landing }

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

    public void Stop(Vessel v)
    {
        if (Mode != AutopilotMode.Off)
            v.Throttle = 0.0;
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
        if (Mode == AutopilotMode.Ascent)
            Ascent(game, v, dt);
        else
            Landing(game, v);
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
}
