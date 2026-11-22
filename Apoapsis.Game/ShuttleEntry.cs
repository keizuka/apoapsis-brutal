using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Retour de la navette, de la désorbitation à l'arrêt sur la piste (pilote automatique, mode
/// <see cref="AutopilotMode.ShuttleEntry"/>) :
/// - désorbitation : poussée rétrograde aux OMS qui amène le périgée à 30 km, à l'instant où la piste (Kennedy ou
///   Edwards) se trouve à la bonne distance devant l'interface d'entrée et dans la portée latérale (<see cref="Plan"/>) ;
/// - rentrée : incidence de 40° (réduite vers 15° en ralentissant), inclinaison choisie par un prédicteur (masse
///   balistique et finesse mesurées en vol) pour arriver au début de l'approche (TAEM) à la bonne distance de la piste ;
///   virages vers la piste, renversés quand l'écart de cap dépasse un seuil (les virages en S de la vraie navette) ;
/// - TAEM : plané vers le point d'entrée de l'approche, 12 km avant le point visé, sur une pente qui y arrive à la
///   hauteur de la pente de 20° ;
/// - approche : pente de 20° vers un point 2 km avant le seuil, aérofrein qui tient 150 m/s ; arrondi sous 600 m
///   (pente de 1,5°), train sorti, contact, parachute de freinage et freins jusqu'à l'arrêt.
/// </summary>
public static class ShuttleEntry
{
    public const double EntryInterface = 122e3, DeorbitPerigee = 30e3;
    public const double TaemSpeed = 750.0, TaemAltitude = 27e3, TaemRange = 10e3;
    public const double GateDistance = 12e3, AimBefore = 4500.0, OuterGlide = 20.0 * Math.PI / 180.0, ApproachSpeed = 150.0;

    /// <summary>Distance nominale de l'interface d'entrée au point de TAEM (m), et portée latérale admise.</summary>
    public const double NominalRange = 9000e3, CrossRange = 500e3;

    /// <summary>Pistes de la navette (Kennedy, Edwards), repère du corps : seuil, axe d'atterrissage, hauteur.</summary>
    public static List<(string Name, DVec3 Threshold, DVec3 Axis, double Level)> Runways(Game game, CelestialBody body)
    {
        var frame = BodyFrame.At(body, game.System.Ut);
        var all = game.Runways(body).Select(r => (r.Name, frame.ToBody(r.Threshold), frame.ToBody(r.Axis), r.Level)).ToList();
        var shuttle = all.Where(r => r.Name.Contains("Kennedy") || r.Name.Contains("Edwards")).ToList();
        return shuttle.Count > 0 ? shuttle : all;
    }

    /// <summary>Distance sur la sphère entre deux directions (m, au rayon du corps).</summary>
    public static double Arc(CelestialBody body, DVec3 a, DVec3 b) =>
        Math.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1.0, 1.0)) * body.Radius;

    /// <summary>Point visé par la rentrée (repère du corps) : dans l'axe de la piste, 30 km avant l'entrée de l'approche.</summary>
    public static DVec3 EntryTarget(DVec3 threshold, DVec3 axis) =>
        (threshold - axis.Normalized() * (AimBefore + GateDistance + 30e3)).Normalized() * threshold.Length();

    /// <summary>Distance (m) de <paramref name="from"/> au point <paramref name="end"/> projeté sur la route vers <paramref name="to"/>.</summary>
    public static double Along(CelestialBody body, DVec3 from, DVec3 to, DVec3 end)
    {
        var a = from.Normalized();
        var m = a.Cross(to.Normalized());
        if (m.LengthSquared() < 1e-12)
            return Arc(body, from, end);
        m = m.Normalized();
        var e = end.Normalized();
        e -= m * e.Dot(m);
        return Math.Atan2(a.Cross(e).Dot(m), a.Dot(e)) * body.Radius;
    }

    // ------------------------------------------------------------------ désorbitation

    /// <summary>
    /// Pose la poussée de désorbitation : premier instant des 24 prochaines heures où une piste de la navette tombe,
    /// au moment de l'arrivée, à la distance nominale devant l'interface d'entrée (± 600 km) et à moins de
    /// <see cref="CrossRange"/> de la trace. Renvoie le compte rendu.
    /// </summary>
    public static string Plan(Game g)
    {
        var v = g.Vessel;
        var body = v.RefBody;
        var orbit = v.OsculatingOrbit;
        var runways = Runways(g, body);
        if (runways.Count == 0)
            return "Aucune piste.";
        var start = g.System.Ut + ManeuverGuide.MinLead;
        // Δv rétrograde qui amène le périgée à 30 km (l'orbite est presque ronde : le même partout).
        double Perigee(double ut, double dv) =>
            ManeuverPlanner.OrbitAfter(orbit, new ManeuverNode { Ut = ut, Dv = new DVec3(-dv, 0.0, 0.0) }).Periapsis() - body.Radius;
        double lo = 0.0, hi = 400.0;
        for (var k = 0; k < 40; k++)
        {
            var mid = (lo + hi) / 2.0;
            if (Perigee(start, mid) > DeorbitPerigee)
                lo = mid;
            else
                hi = mid;
        }
        var dv = (lo + hi) / 2.0;
        (double Ut, string Runway, double Error)? best = null;
        for (var t = start; t < start + 86400.0; t += 30.0)
        {
            var after = ManeuverPlanner.OrbitAfter(orbit, new ManeuverNode { Ut = t, Dv = new DVec3(-dv, 0.0, 0.0) });
            // Interface d'entrée : première descente sous 122 km.
            double? ei = null;
            for (var s = t; s < t + after.Period(); s += 20.0)
                if (after.PositionAt(s).Length() < body.Radius + EntryInterface)
                {
                    ei = s;
                    break;
                }
            if (ei is not { } eiUt)
                continue;
            var arrival = eiUt + 1500.0;
            var p = after.PositionAt(eiUt);
            var n = p.Cross(after.VelocityAt(eiUt)).Normalized();
            var frame = BodyFrame.At(body, arrival);
            foreach (var r in runways)
            {
                var w = frame.ToInertial(r.Threshold).Normalized();
                var cross = Math.Asin(Math.Clamp(w.Dot(n), -1.0, 1.0)) * body.Radius;
                var inPlane = (w - n * w.Dot(n)).Normalized();
                var along = Math.Atan2(p.Normalized().Cross(inPlane).Dot(n), p.Normalized().Dot(inPlane));
                if (along < 0.0)
                    along += 2.0 * Math.PI;
                var range = along * body.Radius;
                var err = Math.Abs(range - (NominalRange + TaemRange));
                if (Math.Abs(cross) < CrossRange && err < 600e3 && (best is null || err < best.Value.Error))
                {
                    best = (t, r.Name, err);
                    LastPlan = $"EI {eiUt - g.System.Ut:0} s après maintenant, piste à {range / 1000:0} km le long, {cross / 1000:0} km de côté";
                }
            }
            // Le premier passage favorable suffit : on prend son meilleur instant.
            if (best is { } b && t > b.Ut + 1200.0)
                break;
        }
        if (best is not { } found)
            return "Aucune piste à portée dans les 24 heures.";
        g.Maneuvers.Nodes.Clear();
        g.Maneuvers.AddAt(found.Ut).Dv = new DVec3(-dv, 0.0, 0.0);
        Target = found.Runway;
        return $"Poussée de {dv:0} m/s dans {ManeuverGuide.Clock(found.Ut - g.System.Ut)}, vers {found.Runway}.";
    }

    /// <summary>Géométrie retenue par la dernière désorbitation (mise au point).</summary>
    public static string LastPlan { get; private set; } = "";

    /// <summary>Piste visée par la dernière désorbitation (null : la plus proche).</summary>
    public static string? Target { get; set; }

    // ------------------------------------------------------------------ prédicteur

    /// <summary>
    /// Vol plané prévu jusqu'au TAEM (vitesse air sous <see cref="TaemSpeed"/> ou altitude sous
    /// <see cref="TaemAltitude"/>) : point d'arrivée (repère du corps) ; null si la trajectoire rebondit hors de l'air. <paramref name="ballistic"/> = Cd·S/m (m²/kg, hors facteur de Mach),
    /// <paramref name="lift"/> finesse ; λ part verticale de la portance, μ part latérale (+ à droite).
    /// </summary>
    public static DVec3? Predict(CelestialBody body, double ut, DVec3 r, DVec3 v, double ballistic, double lift, double lambda, double mu)
    {
        if (body.Atmosphere is not { } air)
            return null;
        var t = ut;
        DVec3 Acc(DVec3 p, DVec3 vel)
        {
            var rr = p.Length();
            var a = p * (-body.Mu / (rr * rr * rr));
            var alt = rr - body.Radius;
            if (alt >= air.Height)
                return a;
            var u = vel - Vessel.SurfaceVelocity(body, p);
            var speed = u.Length();
            if (speed < 1.0)
                return a;
            var drag = 0.5 * air.DensityAt(alt) * speed * speed * ballistic * Atmosphere.MachFactor(speed / air.SpeedOfSound);
            var uh = u / speed;
            a -= uh * drag;
            var up = p / rr;
            var vert = up - uh * up.Dot(uh);
            if (vert.LengthSquared() > 1e-12)
            {
                vert = vert.Normalized();
                var right = uh.Cross(vert);
                a += (vert * lambda + right * mu) * (drag * lift);
            }
            return a;
        }
        var entered = false;
        for (var k = 0; k < 20000; k++)
        {
            var alt = r.Length() - body.Radius;
            // Rebond hors de l'atmosphère : trop de portance (null, « bien trop long »).
            entered |= alt < 80e3;
            if (entered && alt > 95e3)
                return null;
            var speed = (v - Vessel.SurfaceVelocity(body, r)).Length();
            if (alt < 15_000.0 || speed < TaemSpeed)
                return BodyFrame.At(body, t).ToBody(r);
            var dt = alt > air.Height ? 10.0 : 2.0;
            var k1v = Acc(r, v);
            var k2v = Acc(r + v * (dt / 2), v + k1v * (dt / 2));
            var k3v = Acc(r + (v + k1v * (dt / 2)) * (dt / 2), v + k2v * (dt / 2));
            var k4v = Acc(r + (v + k2v * (dt / 2)) * dt, v + k3v * dt);
            r += (v + (v + k1v * (dt / 2)) * 2 + (v + k2v * (dt / 2)) * 2 + (v + k3v * dt)) * (dt / 6);
            v += (k1v + k2v * 2 + k3v * 2 + k4v) * (dt / 6);
            t += dt;
        }
        return null;
    }

    // ------------------------------------------------------------------ attitude

    /// <summary>
    /// Attitude d'un avion (Y nez, Z dessus) qui vole à l'incidence <paramref name="aoa"/> et à l'inclinaison
    /// <paramref name="bank"/> (rad, + à droite) par rapport au vent relatif.
    /// </summary>
    public static DQuat Attitude(Vessel v, double aoa, double bank)
    {
        var u = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        u = u.LengthSquared() > 1.0 ? u.Normalized() : v.Nose;
        var up = v.Position.Normalized();
        var vert = up - u * up.Dot(u);
        vert = vert.LengthSquared() > 1e-9 ? vert.Normalized() : u.AnyPerpendicular().Normalized();
        var right = u.Cross(vert);
        var liftDir = vert * Math.Cos(bank) + right * Math.Sin(bank);
        var nose = (u * Math.Cos(aoa) + liftDir * Math.Sin(aoa)).Normalized();
        var top = (liftDir * Math.Cos(aoa) - u * Math.Sin(aoa)).Normalized();
        return DQuat.FromBasis(nose.Cross(top), nose, top);
    }
}
