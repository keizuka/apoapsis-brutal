using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Prévision de rentrée du module de rentrée de Gemini, avec portance : celle de l'OBC
/// (TD PRE à demi-portance, guidage de RE-ENT). Mêmes lois que la physique du jeu
/// (Vessel.Aero) : traînée du bouclier ½ρu²·Cd·S·f(Mach), portance = finesse × traînée
/// au-delà de Mach 2 (pleine à Mach 5), air qui tourne avec la Terre, gravité centrale.
/// La portance se règle par sa part verticale (λ = cos de l'inclinaison, demi-portance :
/// λ = 0,5) et sa part latérale (μ, + vers la droite de la trajectoire).
/// </summary>
public static class GeminiEntry
{
    /// <summary>Point d'arrivée au sol (niveau de la mer) : position dans le repère fixe du
    /// corps à l'arrivée, latitude et longitude (degrés), instant.</summary>
    public readonly record struct Landing(DVec3 Fixed, double Latitude, double Longitude, double Ut);

    /// <summary>Masse (kg) et Cd·S (m²) du module de rentrée, lus sur les pièces du vaisseau
    /// (capsule, bouclier, nez, parachutes, RCS : sans section rétro ni d'équipement).</summary>
    public static (double Mass, double DragArea, double LiftToDrag) Module(Vessel v)
    {
        string[] ids = ["gemini_capsule", "gemini_bouclier", "gemini_nez", "gemini_parachutes", "gemini_rcs"];
        var parts = v.Parts.Where(p => ids.Contains(p.Id)).ToList();
        var mass = parts.Sum(p => p.TotalMass);
        var shield = parts.FirstOrDefault(p => p.Id == "gemini_bouclier") ?? parts.FirstOrDefault(p => p.Id == "gemini_capsule");
        if (shield is null || mass <= 0.0)
            return (0.0, 0.0, 0.0);
        return (mass, shield.DragBase * shield.FrontalArea(false), shield.BluntOffset > 0.0 ? shield.LiftToDrag : 0.0);
    }

    /// <summary>
    /// Vol de (r, v) à <paramref name="ut"/> jusqu'au sol, portance verticale
    /// <paramref name="lambda"/> et latérale <paramref name="mu"/> (fractions de la portance).
    /// Null : pas de retombée en moins de <paramref name="horizon"/> s.
    /// </summary>
    public static Landing? Predict(CelestialBody body, DVec3 r, DVec3 v, double ut, double mass, double dragArea,
        double liftToDrag, double lambda, double mu, double horizon = 7200.0)
    {
        var air = body.Atmosphere;
        if (air is null || mass <= 0.0)
            return null;
        var top = body.Radius + air.Height;
        var t = ut;
        DVec3 Acc(DVec3 p, DVec3 vel)
        {
            var rr = p.Length();
            var g = p * (-body.Mu / (rr * rr * rr));
            var alt = rr - body.Radius;
            if (alt >= air.Height)
                return g;
            var u = vel - Vessel.SurfaceVelocity(body, p);
            var speed = u.Length();
            if (speed < 1.0)
                return g;
            var mach = speed / air.SpeedOfSound;
            var drag = 0.5 * air.DensityAt(alt) * speed * speed * dragArea * Atmosphere.MachFactor(mach) / mass;
            var uh = u / speed;
            var a = g - uh * drag;
            var lift = drag * liftToDrag * Math.Clamp((mach - 2.0) / 3.0, 0.0, 1.0);
            if (lift > 0.0)
            {
                var up = p / rr;
                var vert = up - uh * up.Dot(uh);
                if (vert.LengthSquared() > 1e-12)
                {
                    vert = vert.Normalized();
                    var side = uh.Cross(vert);
                    a += (vert * lambda + side * mu) * lift;
                }
            }
            return a;
        }
        while (t - ut < horizon)
        {
            var alt = r.Length() - body.Radius;
            // pas : large dans le vide, fin dans l'air
            var dt = alt > air.Height + 20e3 ? 10.0 : alt > air.Height ? 2.0 : 0.5;
            var k1v = Acc(r, v);
            var k1r = v;
            var k2v = Acc(r + k1r * (dt / 2), v + k1v * (dt / 2));
            var k2r = v + k1v * (dt / 2);
            var k3v = Acc(r + k2r * (dt / 2), v + k2v * (dt / 2));
            var k3r = v + k2v * (dt / 2);
            var k4v = Acc(r + k3r * dt, v + k3v * dt);
            var k4r = v + k3v * dt;
            var r1 = r + (k1r + k2r * 2 + k3r * 2 + k4r) * (dt / 6);
            var v1 = v + (k1v + k2v * 2 + k3v * 2 + k4v) * (dt / 6);
            var h0 = r.Length() - body.Radius;
            var h1 = r1.Length() - body.Radius;
            if (h1 <= 0.0)
            {
                var f = h0 / Math.Max(h0 - h1, 1e-9);
                var hit = r + (r1 - r) * f;
                var hitT = t + dt * f;
                var fixedPos = BodyFrame.At(body, hitT).ToBody(hit);
                return new Landing(fixedPos, Math.Asin(Math.Clamp(fixedPos.Y / fixedPos.Length(), -1.0, 1.0)) * 180.0 / Math.PI,
                    Math.Atan2(-fixedPos.Z, fixedPos.X) * 180.0 / Math.PI, hitT);
            }
            // remonte au-dessus de l'atmosphère sans retomber : orbite
            if (h0 > top - body.Radius + 50e3 && r1.Dot(v1) > 0.0 && Orbit.FromState(r1, v1, body.Mu, t).Periapsis() > top)
                return null;
            (r, v, t) = (r1, v1, t + dt);
        }
        return null;
    }

    /// <summary>Point du repère fixe d'après latitude et longitude (degrés), rayon unité.</summary>
    public static DVec3 FixedDirection(double latDeg, double lonDeg)
    {
        var la = latDeg * Math.PI / 180.0;
        var lo = lonDeg * Math.PI / 180.0;
        return new DVec3(Math.Cos(la) * Math.Cos(lo), Math.Sin(la), -Math.Cos(la) * Math.Sin(lo));
    }
}
