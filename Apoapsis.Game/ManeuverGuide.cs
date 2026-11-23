using System.Globalization;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Manœuvre du menu de la planchette : quand et pourquoi la faire, réglage éventuel (unité et
/// valeur par défaut) et calcul du ou des nœuds, qui remplacent le plan en cours. Plan rend
/// un compte rendu pour le joueur.
/// </summary>
public sealed record ManeuverKind(string Id, string Title, string When, string Why, string? Unit, double Default,
    Func<Game, bool> Available, Func<Game, double, string> Plan);

/// <summary>Commande du poste à mettre en place avant une poussée, et si elle l'est.</summary>
public sealed record BurnControl(string Text, string Name, string Position, bool Ok);

/// <summary>
/// Menu des manœuvres Apollo : catalogue (mise en orbite circulaire, changements d'orbite,
/// injection translunaire, insertion en orbite lunaire, retour vers la Terre, désorbitation,
/// rendez-vous), choix du moteur (SPS, DPS, APS ou RCS), commandes du poste à placer et
/// procédure complète pas à pas : P30 chargé touche par touche, P40/P41/P42, puis V82 pour
/// vérifier l'orbite obtenue, pour chaque nœud du plan.
/// </summary>
public static class ManeuverGuide
{
    /// <summary>Marge minimale avant l'allumage pour charger P30 et orienter le vaisseau (s).</summary>
    public const double MinLead = 300.0;

    /// <summary>En dessous, la poussée se fait aux propulseurs d'attitude (P41), m/s.</summary>
    public const double RcsLimit = 3.0;

    private static string Num(double v, string format) => v.ToString(format, CultureInfo.GetCultureInfo("fr-FR"));

    private static bool Closed(Game g) => g.Vessel.OsculatingOrbit.E < 1.0 && !g.Vessel.Landed;
    private static bool Around(Game g, string body) => g.Vessel.RefBody.Id == body && !g.Vessel.Landed;
    private static bool WithTarget(Game g) => Closed(g) && g.LiveTarget is { } t && t.RefBody == g.Vessel.RefBody;

    public static readonly IReadOnlyList<ManeuverKind> All =
    [
        new("circ_apo", "Circulariser à l'apoapse",
            "Après une mise en orbite ou un transfert : l'orbite est encore elliptique.",
            "Poussée vers l'avant au point le plus haut : le périapse remonte jusqu'à l'apoapse.",
            null, 0, Closed, (g, _) => Single(g, p => p.Circularize(g.Vessel, apoapsis: true))),
        new("circ_peri", "Circulariser au périapse",
            "Orbite elliptique que l'on veut abaisser et arrondir.",
            "Poussée vers l'arrière au point le plus bas : l'apoapse redescend jusqu'au périapse.",
            null, 0, Closed, (g, _) => Single(g, p => p.Circularize(g.Vessel, apoapsis: false))),
        new("apoapse", "Changer l'apoapse",
            "Pour monter (ou descendre) le point haut de l'orbite.",
            "Poussée au périapse : prograde pour monter l'apoapse, rétrograde pour la baisser.",
            "km", 300, Closed, (g, km) => Single(g, p => p.ChangeApoapsis(g.Vessel, km * 1000.0))),
        new("periapse", "Changer le périapse",
            "Pour monter (ou descendre) le point bas de l'orbite.",
            "Poussée à l'apoapse : prograde pour monter le périapse, rétrograde pour le baisser.",
            "km", 200, Closed, (g, km) => Single(g, p => p.ChangePeriapsis(g.Vessel, km * 1000.0))),
        new("hohmann", "Changer d'orbite circulaire (2 poussées)",
            "Orbite à peu près ronde, à monter ou à descendre à une autre altitude.",
            "Transfert de Hohmann : une poussée part sur une demi-ellipse, la seconde arrondit à l'arrivée.",
            "km", 400, Closed, Hohmann),
        new("inclinaison", "Changer d'inclinaison",
            "Pour changer le plan de l'orbite (passage au-dessus d'un site, rendez-vous).",
            "Poussée hors du plan au passage sur l'équateur ; coûteuse : la faire en orbite haute si possible.",
            "°", 30, Closed, (g, deg) => Single(g, p => p.ChangeInclination(g.Vessel, deg))),
        new("tli", "Injection translunaire (TLI)",
            "En orbite terrestre basse, une fois le vaisseau vérifié (Apollo : après 1 à 2 tours).",
            "Grosse poussée prograde (≈ 3 100 m/s) qui porte l'apoapse jusqu'à la Lune, au moment où "
            + "elle sera au rendez-vous. Le réglage est l'altitude visée au périsélène.",
            "km", 110, g => Around(g, "earth") && Closed(g), Tli),
        new("mcc", "Correction de trajectoire (périlune, périgée)",
            "Après l'injection translunaire, en route vers la Lune (Apollo : corrections à mi-parcours), à l'arrivée pour affiner, "
            + "ou au retour de la Lune pour viser le couloir de rentrée.",
            "Petite poussée dans 10 min qui déplace le point de passage à la Lune (ou le périgée du retour) : le plus tôt est le "
            + "moins cher. Le réglage est l'altitude visée au périlune (au retour : au périgée, ≈ 40 km).",
            "km", 110, g => (Around(g, "moon") && g.Vessel.OsculatingOrbit.E >= 1.0) || (Around(g, "earth") && (MoonAhead(g) || Returning(g))),
            (g, km) => Single(g, p => g.Vessel.RefBody.Id == "earth" && MoonAhead(g) ? EarthSideCorrection(g, km * 1000.0) : PerilunCorrection(g, km * 1000.0), lead: false)),
        new("loi", "Insertion en orbite lunaire (LOI)",
            "En arrivant chez la Lune, avant le périsélène (Apollo : derrière la Lune, hors contact radio).",
            "Freinage rétrograde au périsélène : le vaisseau est capturé sur une orbite circulaire.",
            null, 0, g => Around(g, "moon"), (g, _) => Single(g, p => p.Circularize(g.Vessel, apoapsis: false))),
        new("tei", "Injection transterrestre (TEI)",
            "En orbite lunaire, pour rentrer (Apollo : environ 1 000 m/s au SPS, derrière la Lune).",
            "Poussée prograde qui fait quitter la Lune avec un périgée dans le couloir de rentrée. "
            + "Le réglage est l'altitude visée au périgée (≈ 40 km pour une rentrée).",
            "km", 40, g => Around(g, "moon") && Closed(g), Tei),
        new("retour_libre", "Retour libre (contourner la Lune)",
            "En route vers la Lune, quand on ne peut plus s'y mettre en orbite (Apollo 13 : poussée DPS-1 au moteur du LM).",
            "Petite poussée dans 10 min qui fait passer derrière la Lune et revenir seul vers la Terre, périgée dans le couloir "
            + "de rentrée. Le réglage est l'altitude visée au périgée (≈ 40 km).",
            "km", 40, g => Around(g, "earth") && MoonAhead(g), FreeReturn),
        new("pc2", "Retour après survol de la Lune (PC+2)",
            "Survol de la Lune sans s'y mettre en orbite (Apollo 13 : deux heures après le périlune, au moteur de descente du LM).",
            "Poussée qui ramène vers la Terre avec un périgée dans le couloir de rentrée, et raccourcit le retour. "
            + "Le réglage est l'altitude visée au périgée (≈ 40 km).",
            "km", 40, g => Around(g, "moon") && g.Vessel.OsculatingOrbit.E >= 1.0, Pc2),
        new("desorbitation", "Désorbitation (rentrée)",
            "En orbite terrestre, pour revenir sur Terre ; séparer ensuite le CM du SM avant l'interface de rentrée.",
            "Poussée rétrograde à l'apoapse qui descend le périapse dans l'atmosphère (≈ 40 km).",
            "km", 40, g => Around(g, "earth") && Closed(g), (g, km) => Single(g, p => p.ChangePeriapsis(g.Vessel, km * 1000.0))),
        new("desorbitation_piste", "Désorbitation vers une piste (navette)",
            "Navette en orbite terrestre, réservoir largué : retour à Kennedy ou à Edwards.",
            "Poussée rétrograde aux OMS (périgée à 30 km) au passage qui amène une piste de la navette à la bonne "
            + "distance devant l'interface d'entrée ; ensuite, pilote automatique « Retour navette ».",
            null, 0, g => Around(g, "earth") && Closed(g), (g, _) => ShuttleEntry.Plan(g)),
        new("rdv", "Transfert vers la cible",
            "Cible choisie sur la même orbite ou presque, quelques centaines de km plus haut ou plus bas.",
            "Hohmann vers la cible au bon angle de phase ; finir par « Égaliser les vitesses ».",
            null, 0, WithTarget, (g, _) => Single(g, p => p.HohmannTo(g.Vessel, g.LiveTarget!, g.System.Ut), lead: false)),
        new("egaliser", "Égaliser les vitesses avec la cible",
            "Après un transfert, à l'approche de la cible.",
            "Annule la vitesse relative au point de rencontre le plus proche (souvent au RCS).",
            null, 0, WithTarget, (g, _) => Single(g, p => p.MatchVelocities(g.Vessel, g.LiveTarget!, g.System.Ut), lead: false)),
    ];

    /// <summary>Remplace le plan par un nœud ; trop proche, il est repoussé d'une orbite.</summary>
    /// <summary>
    /// Correction du périapse sur une trajectoire d'approche : poussée dans 10 min contre la vitesse transverse (vers
    /// l'astre) ou avec elle, réglée par dichotomie pour que le périapse tombe à <paramref name="altitude"/> m ; null si
    /// hors d'atteinte (plus de 1 000 m/s).
    /// </summary>
    private static ManeuverNode? PerilunCorrection(Game g, double altitude)
    {
        var v = g.Vessel;
        var orbit = v.OsculatingOrbit;
        var radius = v.RefBody.Radius;
        var node = g.Maneuvers.AddAt(g.System.Ut + 600.0);
        // Contre la composante transverse de la vitesse (dans le plan) : le moment cinétique, donc le périapse, baisse.
        var r = orbit.PositionAt(node.Ut);
        var vel = orbit.VelocityAt(node.Ut);
        var transverse = vel - r.Normalized() * vel.Dot(r.Normalized());
        var (pro, nrm, rad) = ManeuverPlanner.Frame(r, vel);
        var w = -transverse.Normalized();
        var local = new DVec3(w.Dot(pro), w.Dot(nrm), w.Dot(rad));
        double Pe(double k)
        {
            node.Dv = local * k;
            var after = ManeuverPlanner.OrbitAfter(orbit, node);
            // Trajectoire qui traverse le centre (k trop grand) : périapse négatif, au-dessous de toute cible.
            return after.Periapsis() - radius;
        }
        // Contre la vitesse transverse (k > 0) le périapse descend ; on cherche k entre 0 et la borne du bon côté.
        // Au-delà de la vitesse transverse, le moment cinétique s'inverse et le périapse remonte : borne à elle.
        var (lo, hi) = Pe(0.0) > altitude ? (0.0, Math.Min(1000.0, transverse.Length() * 0.999)) : (-1000.0, 0.0);
        if ((Pe(lo) - altitude) * (Pe(hi) - altitude) > 0.0)
        {
            g.Maneuvers.Nodes.Remove(node);
            return null;
        }
        for (var i = 0; i < 60; i++)
        {
            var mid = (lo + hi) * 0.5;
            if ((Pe(mid) - altitude) * (Pe(lo) - altitude) > 0.0)
                lo = mid;
            else
                hi = mid;
        }
        Pe((lo + hi) * 0.5);
        return node;
    }

    /// <summary>Retour de la Lune : orbite terrestre très allongée (apogée au-delà de 100 000 km) sans rencontre de la Lune.</summary>
    private static bool Returning(Game g) =>
        g.Vessel.OsculatingOrbit is { E: < 1.0 } o && o.Apoapsis() > 1e8 && !MoonAhead(g);

    private static bool MoonAhead(Game g) =>
        Navigation.NextEncounter(g.System, g.Vessel, g.System.Ut) is { } e && e.Body.Id == "moon";

    /// <summary>
    /// Correction à mi-parcours côté Terre : poussée dans 10 min, la plus petite qui amène le périlune de la rencontre
    /// prévue à <paramref name="altitude"/> m (Gauss-Newton à norme minimale sur les trois axes, dérivées numériques).
    /// Null sans rencontre de la Lune ou si l'on n'y arrive pas à 2 km près en moins de 300 m/s.
    /// </summary>
    private static ManeuverNode? EarthSideCorrection(Game g, double altitude)
    {
        var orbit = g.Vessel.OsculatingOrbit;
        var node = g.Maneuvers.AddAt(g.System.Ut + 600.0);
        double? Error(DVec3 dv)
        {
            node.Dv = dv;
            return Navigation.NextEncounter(g.System, g.Vessel.RefBody, ManeuverPlanner.OrbitAfter(orbit, node), node.Ut) is { Body.Id: "moon" } e
                ? e.PeriapsisAltitude - altitude
                : null;
        }
        var dv = DVec3.Zero;
        for (var i = 0; i < 25 && Error(dv) is { } f; i++)
        {
            if (Math.Abs(f) < 2000.0)
            {
                node.Dv = dv;
                return node;
            }
            // Gradient numérique (pas de 5 cm/s par axe), puis pas de norme minimale, borné à 20 m/s.
            const double h = 0.05;
            DVec3 axis(int k) => k == 0 ? DVec3.UnitX : k == 1 ? DVec3.UnitY : DVec3.UnitZ;
            var grad = DVec3.Zero;
            for (var k = 0; k < 3; k++)
                if (Error(dv + axis(k) * h) is { } fk)
                    grad += axis(k) * ((fk - f) / h);
            if (grad.LengthSquared() < 1e-9)
                break;
            var step = grad * (-f / grad.LengthSquared());
            if (step.Length() > 20.0)
                step = step.Normalized() * 20.0;
            dv += step;
            if (dv.Length() > 300.0)
                break;
        }
        g.Maneuvers.Nodes.Remove(node);
        return null;
    }

    private static string Single(Game g, Func<ManeuverPlanner, ManeuverNode?> make, bool lead = true)
    {
        g.Maneuvers.Nodes.Clear();
        if (make(g.Maneuvers) is not { } node)
            return "Impossible sur cette trajectoire.";
        var o = g.Vessel.OsculatingOrbit;
        if (lead && node.Ut - g.System.Ut < MinLead && o.E < 1.0)
            node.Ut += o.Period();
        return Posed(g);
    }

    private static string Hohmann(Game g, double km)
    {
        if (!MissionControl.Hohmann(g.Vessel, g.Maneuvers, km * 1000.0))
            return "Impossible sur cette trajectoire.";
        var o = g.Vessel.OsculatingOrbit;
        if (g.Maneuvers.Nodes[0].Ut - g.System.Ut < MinLead)
            foreach (var n in g.Maneuvers.Nodes)
                n.Ut += o.Period();
        return Posed(g);
    }

    private static string Posed(Game g)
    {
        var nodes = g.Maneuvers.Nodes;
        var total = nodes.Sum(n => n.Total);
        return nodes.Count == 1
            ? $"Nœud posé : {Num(total, "0.0")} m/s dans {Clock(nodes[0].Ut - g.System.Ut)}."
            : $"{nodes.Count} nœuds posés : {Num(total, "0.0")} m/s au total, premier dans {Clock(nodes[0].Ut - g.System.Ut)}.";
    }

    /// <summary>
    /// TLI : fenêtre de tir cherchée d'abord (la Lune, à l'arrivée, dans le plan de l'orbite de
    /// départ, sinon le changement de plan coûte des km/s) ; autour d'elle, pour chaque instant de
    /// départ et durée de trajet (2,5 à 4 jours), arc de Lambert jusqu'à la position future de la
    /// Lune ; le moins coûteux est gardé, puis instant et ΔV sont affinés pour que la rencontre
    /// passe au périsélène visé.
    /// </summary>
    private static string Tli(Game g, double km)
    {
        var v = g.Vessel;
        var o = v.OsculatingOrbit;
        if (g.System.GetBody("moon") is not { } moon || moon.Parent != v.RefBody)
            return "La Lune est introuvable.";
        var want = km * 1000.0;
        var start = g.System.Ut + MinLead;
        var period = o.Period();
        // Fenêtre : la Lune, à l'arrivée (≈ 3 jours plus tard), traverse le plan de l'orbite de départ.
        double OutOfPlane(double t) => g.System.PositionBetween(moon, v.RefBody, t + 3.0 * 86400.0).Normalized().Dot(o.W);
        var window = start;
        for (double t = start, prev = OutOfPlane(t); t < start + 30.0 * 86400.0; t += 3600.0)
        {
            var now = OutOfPlane(t + 3600.0);
            if (Math.Abs(prev) < 0.01 || Math.Sign(now) != Math.Sign(prev))
            {
                window = Math.Abs(prev) < 0.01 ? t : t + 3600.0 * prev / (prev - now);
                break;
            }
            prev = now;
        }
        var from = Math.Max(start, window - 12.0 * 3600.0);
        var best = (Ut: 0.0, Dv: DVec3.Zero, Cost: double.PositiveInfinity);
        for (var t = from; t < window + 12.0 * 3600.0; t += period / 36.0)
        {
            var (r1, v0) = (o.PositionAt(t), o.VelocityAt(t));
            for (var days = 2.5; days <= 4.01; days += 0.125)
            {
                var tof = days * 86400.0;
                var r2 = g.System.PositionBetween(moon, v.RefBody, t + tof);
                if (Lambert(r1, r2, tof, o.Mu, r1.Cross(v0)) is not { } v1)
                    continue;
                var dv = v1 - v0;
                if (dv.Length() < best.Cost)
                {
                    var (pro, nrm, rad) = ManeuverPlanner.Frame(r1, v0);
                    best = (t, new DVec3(dv.Dot(pro), dv.Dot(nrm), dv.Dot(rad)), dv.Length());
                }
            }
        }
        if (double.IsPositiveInfinity(best.Cost))
            return "Aucune trajectoire vers la Lune trouvée.";
        double Error(double[] x)
        {
            var after = ManeuverPlanner.OrbitAfter(o, new ManeuverNode { Ut = x[0], Dv = new DVec3(x[1], x[2], x[3]) });
            return x[0] >= start && Navigation.NextEncounter(g.System, v.RefBody, after, x[0]) is { Body.Id: "moon" } e
                ? Math.Abs(e.PeriapsisAltitude - want) : double.PositiveInfinity;
        }
        var x = Refine([best.Ut, best.Dv.X, best.Dv.Y, best.Dv.Z], Error, [30.0, 2.0, 2.0, 2.0], 6);
        if (double.IsPositiveInfinity(Error(x)))
            return "La trajectoire calculée manque la Lune : réessayer un peu plus tard.";
        g.Maneuvers.Nodes.Clear();
        var node = g.Maneuvers.AddAt(x[0]);
        node.Dv = new DVec3(x[1], x[2], x[3]);
        var arrival = Navigation.NextEncounter(g.System, v.RefBody, ManeuverPlanner.OrbitAfter(o, node), node.Ut);
        var wait = node.Ut - g.System.Ut > 6.0 * 3600.0
            ? " Fenêtre de tir : la Lune n'est dans le plan de l'orbite qu'à ce moment-là, accélérer le temps." : "";
        return arrival is { } e
            ? $"{Posed(g)} Périsélène prévu à {Num(e.PeriapsisAltitude / 1000.0, "0")} km, arrivée dans {Clock(e.Ut - g.System.Ut)}.{wait}"
            : Posed(g) + wait;
    }

    /// <summary>
    /// Problème de Lambert (variables universelles, moins d'un tour, sens de <paramref name="normal"/>) :
    /// vitesse de départ en <paramref name="r1"/> pour être en <paramref name="r2"/> après <paramref name="tof"/>.
    /// </summary>
    private static DVec3? Lambert(DVec3 r1, DVec3 r2, double tof, double mu, DVec3 normal)
    {
        double n1 = r1.Length(), n2 = r2.Length();
        var theta = Math.Acos(Math.Clamp(r1.Dot(r2) / (n1 * n2), -1.0, 1.0));
        if (r1.Cross(r2).Dot(normal) < 0.0)
            theta = 2.0 * Math.PI - theta;
        var a = Math.Sin(theta) * Math.Sqrt(n1 * n2 / (1.0 - Math.Cos(theta)));
        static double C(double z) => z > 1e-8 ? (1.0 - Math.Cos(Math.Sqrt(z))) / z
            : z < -1e-8 ? (Math.Cosh(Math.Sqrt(-z)) - 1.0) / -z : 0.5;
        static double S(double z) => z > 1e-8 ? (Math.Sqrt(z) - Math.Sin(Math.Sqrt(z))) / Math.Pow(z, 1.5)
            : z < -1e-8 ? (Math.Sinh(Math.Sqrt(-z)) - Math.Sqrt(-z)) / Math.Pow(-z, 1.5) : 1.0 / 6.0;
        double Y(double z) => n1 + n2 + a * (z * S(z) - 1.0) / Math.Sqrt(C(z));
        double F(double z) => Math.Pow(Y(z) / C(z), 1.5) * S(z) + a * Math.Sqrt(Y(z)) - Math.Sqrt(mu) * tof;
        double lo = -4.0 * Math.PI * Math.PI, hi = 4.0 * Math.PI * Math.PI * 0.999;
        while (Y(lo) < 0.0 && lo < hi)
            lo += 0.1;
        if (lo >= hi || F(lo) > 0.0 || F(hi) < 0.0)
            return null;
        for (var k = 0; k < 100; k++)
        {
            var mid = 0.5 * (lo + hi);
            if (F(mid) < 0.0)
                lo = mid;
            else
                hi = mid;
        }
        var y = Y(lo);
        var f = 1.0 - y / n1;
        var g = a * Math.Sqrt(y / mu);
        return (r2 - r1 * f) / g;
    }

    /// <summary>
    /// TEI : départ prograde depuis l'orbite lunaire ; instant (sur un tour) et ΔV choisis pour
    /// que le périgée après la sortie de la sphère d'influence lunaire tombe à l'altitude visée.
    /// </summary>
    private static string Tei(Game g, double km)
    {
        var v = g.Vessel;
        var o = v.OsculatingOrbit;
        var moon = v.RefBody;
        if (moon.Parent is not { } earth)
            return "Corps parent introuvable.";
        var want = km * 1000.0;
        double Perigee(double ut, double dv) => EarthPerigeeAfter(g, o, ut, dv);
        var start = g.System.Ut + MinLead;
        var period = o.Period();
        double Error(double ut, double dv) => ut >= start && Perigee(ut, dv) is var p && !double.IsNaN(p)
            ? Math.Abs(p - want) : double.PositiveInfinity;

        // Grossièrement : le plus petit ΔV qui approche le couloir (100 km d'écart ≈ 5 m/s).
        var best = (Ut: 0.0, Dv: 0.0, Err: double.PositiveInfinity);
        var bestScore = double.PositiveInfinity;
        for (var i = 0; i < 72; i++)
            for (var dv = 600.0; dv <= 1600.0; dv += 20.0)
            {
                var t = start + period * i / 72;
                var err = Error(t, dv);
                var score = err / 20_000.0 + dv;
                if (score < bestScore)
                    (best, bestScore) = ((t, dv, err), score);
            }
        if (double.IsPositiveInfinity(best.Err))
            return "Aucun départ vers la Terre trouvé sur ce tour.";
        var x = Refine([best.Ut, best.Dv], x => Error(x[0], x[1]), [60.0, 5.0], 8);
        g.Maneuvers.Nodes.Clear();
        g.Maneuvers.AddAt(x[0]).Dv = new DVec3(x[1], 0.0, 0.0);
        return $"{Posed(g)} Périgée prévu à {Num(Perigee(x[0], x[1]) / 1000.0, "0")} km.";
    }

    /// <summary>
    /// Altitude du périgée terrestre (m) après une poussée prograde de <paramref name="dv"/> m/s à <paramref name="ut"/> sur
    /// <paramref name="o"/> (orbite autour de la Lune), à la sortie de sa sphère d'influence ; NaN si le vaisseau reste
    /// lié à la Lune ou s'éloigne de la Terre.
    /// </summary>
    private static double EarthPerigeeAfter(Game g, Orbit o, double ut, double dv) => EarthPerigeeAfter(g, g.Vessel.RefBody, o, ut, new DVec3(dv, 0.0, 0.0));

    /// <summary>Même chose pour une orbite autour de <paramref name="moon"/> et une poussée quelconque (prograde, normale, radiale).</summary>
    private static double EarthPerigeeAfter(Game g, CelestialBody moon, Orbit o, double ut, DVec3 dv)
    {
        if (moon.Parent is not { } earth)
            return double.NaN;
        var after = ManeuverPlanner.OrbitAfter(o, new ManeuverNode { Ut = ut, Dv = dv });
        if (after.E < 1.0)
            return double.NaN;
        double lo = ut, hi = ut + 600.0;
        while (after.PositionAt(hi).Length() < moon.Soi)
        {
            (lo, hi) = (hi, hi + 3600.0);
            if (hi - ut > 10 * 86400.0)
                return double.NaN;
        }
        for (var k = 0; k < 30; k++)
        {
            var mid = 0.5 * (lo + hi);
            if (after.PositionAt(mid).Length() < moon.Soi)
                lo = mid;
            else
                hi = mid;
        }
        var r = after.PositionAt(hi) + g.System.PositionBetween(moon, earth, hi);
        var vel = after.VelocityAt(hi) + g.System.VelocityBetween(moon, earth, hi);
        var back = Orbit.FromState(r, vel, earth.Mu, hi);
        // Il faut redescendre vers la Terre (pas s'en éloigner sur une orbite ouverte).
        return back.E < 1.0 ? back.Periapsis() - earth.Radius : double.NaN;
    }

    /// <summary>
    /// Retour libre (Apollo 13, poussée « DPS-1 ») : en route vers la Lune, la plus petite poussée dans 10 min qui fait
    /// contourner la Lune (périlune au-dessus de 50 km) et revenir vers la Terre avec un périgée à <paramref name="km"/> km,
    /// sans autre poussée. Grille grossière, puis Gauss-Newton à norme minimale sur les trois axes.
    /// </summary>
    private static string FreeReturn(Game g, double km)
    {
        var orbit = g.Vessel.OsculatingOrbit;
        var earth = g.Vessel.RefBody;
        var want = km * 1000.0;
        var ut = g.System.Ut + 600.0;
        double? Error(DVec3 dv)
        {
            var after = ManeuverPlanner.OrbitAfter(orbit, new ManeuverNode { Ut = ut, Dv = dv });
            if (Navigation.NextEncounter(g.System, earth, after, ut) is not { Body.Id: "moon" } e || e.PeriapsisAltitude < 50e3)
                return null;
            var p = EarthPerigeeAfter(g, e.Body, e.Arrival, e.Ut, DVec3.Zero);
            return double.IsNaN(p) ? null : p - want;
        }
        var dv = DVec3.Zero;
        var best = Error(dv) is { } f0 ? Math.Abs(f0) : double.PositiveInfinity;
        for (var a = -60.0; a <= 60.0; a += 10.0)
            for (var b = -60.0; b <= 60.0; b += 10.0)
                for (var c = -60.0; c <= 60.0; c += 20.0)
                    if (Error(new DVec3(a, b, c)) is { } f && Math.Abs(f) < best)
                        (best, dv) = (Math.Abs(f), new DVec3(a, b, c));
        for (var i = 0; i < 40 && Error(dv) is { } f; i++)
        {
            if (Math.Abs(f) < 5000.0)
            {
                g.Maneuvers.Nodes.Clear();
                g.Maneuvers.AddAt(ut).Dv = dv;
                return $"{Posed(g)} Périgée du retour prévu à {Num((f + want) / 1000.0, "0")} km.";
            }
            const double h = 0.05;
            DVec3 axis(int k) => k == 0 ? DVec3.UnitX : k == 1 ? DVec3.UnitY : DVec3.UnitZ;
            var grad = DVec3.Zero;
            for (var k = 0; k < 3; k++)
                if (Error(dv + axis(k) * h) is { } fk)
                    grad += axis(k) * ((fk - f) / h);
            if (grad.LengthSquared() < 1e-9)
                break;
            var step = grad * (-f / grad.LengthSquared());
            if (step.Length() > 20.0)
                step = step.Normalized() * 20.0;
            dv += step;
            if (dv.Length() > 400.0)
                break;
        }
        return "Aucun retour libre trouvé.";
    }

    /// <summary>
    /// Poussée « PC+2 » d'Apollo 13 : sur une trajectoire de survol de la Lune, deux heures après le périlune (ou dans
    /// quelques minutes s'il est passé), poussée prograde ou rétrograde réglée pour que le retour tombe dans le couloir
    /// de rentrée (périgée à <paramref name="km"/> km) — et plus vite.
    /// </summary>
    private static string Pc2(Game g, double km)
    {
        var o = g.Vessel.OsculatingOrbit;
        var want = km * 1000.0;
        // Périlune : le point le plus proche dans les trois prochains jours (ou maintenant, s'il est passé).
        var periselene = g.System.Ut;
        var closest = double.MaxValue;
        for (var t = g.System.Ut; t < g.System.Ut + 3 * 86400.0; t += 60.0)
        {
            var r = o.PositionAt(t).Length();
            if (r > g.Vessel.RefBody.Soi)
                break;
            if (r < closest)
                (closest, periselene) = (r, t);
        }
        var ut = Math.Max(periselene + 2.0 * 3600.0, g.System.Ut + MinLead);
        if (o.PositionAt(ut).Length() > g.Vessel.RefBody.Soi * 0.9)
            ut = g.System.Ut + MinLead;
        double Error(double dv) => EarthPerigeeAfter(g, o, ut, dv) is var p && !double.IsNaN(p) ? Math.Abs(p - want) : double.PositiveInfinity;
        var best = (Dv: 0.0, Err: double.PositiveInfinity);
        for (var dv = -900.0; dv <= 900.0; dv += 5.0)
            if (Error(dv) is var e && e / 20_000.0 + Math.Abs(dv) < best.Err / 20_000.0 + Math.Abs(best.Dv))
                best = (dv, e);
        if (double.IsPositiveInfinity(best.Err))
            return "Aucun retour vers la Terre trouvé.";
        var x = Refine([best.Dv], x => Error(x[0]), [2.0], 8);
        g.Maneuvers.Nodes.Clear();
        g.Maneuvers.AddAt(ut).Dv = new DVec3(x[0], 0.0, 0.0);
        return $"{Posed(g)} Périgée prévu à {Num(EarthPerigeeAfter(g, o, ut, x[0]) / 1000.0, "0")} km.";
    }

    /// <summary>
    /// Descente par coordonnées vers le plus petit écart : pas de départ <paramref name="step"/>
    /// par variable, divisés par 4 à chacun des <paramref name="levels"/> niveaux.
    /// </summary>
    private static double[] Refine(double[] x, Func<double[], double> error, double[] step, int levels)
    {
        var best = error(x);
        var h = (double[])step.Clone();
        for (var level = 0; level < levels; level++, h = [.. h.Select(d => d / 4.0)])
            for (var guard = 0; guard < 60; guard++)
            {
                var moved = false;
                for (var i = 0; i < x.Length; i++)
                    foreach (var sign in new[] { 1.0, -1.0 })
                    {
                        var y = (double[])x.Clone();
                        y[i] += sign * h[i];
                        if (error(y) is var e && e < best)
                            (x, best, moved) = (y, e, true);
                    }
                if (!moved)
                    break;
            }
        return x;
    }

    /// <summary>Programme et moteur pour une poussée : SPS (CSM), DPS ou APS (LM), RCS si elle est petite.</summary>
    public static (string Program, string Engine) EngineFor(Game game, ManeuverNode node)
    {
        if (node.Total < RcsLimit)
            return ("P41", "RCS (propulseurs d'attitude, à la manette de translation)");
        if (game.Apollo?.CommandModule ?? true)
            return ("P40", "SPS (moteur du module de service)");
        return game.Vessel.Parts.Any(p => p.Id == "apollo_lm_descente")
            ? ("P40", "DPS (moteur de descente du LM)") : ("P42", "APS (moteur de remontée du LM)");
    }

    /// <summary>Durée de la poussée au moteur choisi (s), ou null (RCS, moteur absent).</summary>
    public static double? BurnSeconds(Game game, ManeuverNode node)
    {
        var (program, _) = EngineFor(game, node);
        var part = program switch
        {
            "P41" => null,
            "P42" => "apollo_lm_remontee",
            _ => game.Apollo?.CommandModule ?? true ? "apollo_sm" : "apollo_lm_descente",
        };
        if (game.Vessel.Parts.FirstOrDefault(p => p.Id == part)?.Module<EngineModule>() is not { ThrustVac: > 0 } e)
            return null;
        var ve = e.IspVac * StageStats.G0;
        return game.Vessel.Mass * ve / e.ThrustVac * (1.0 - Math.Exp(-node.Total / ve));
    }

    /// <summary>Commandes du poste du CSM à placer avant une poussée, avec leur état actuel.</summary>
    public static IReadOnlyList<BurnControl> Controls(Game game, ManeuverNode node)
    {
        if (game.Apollo is not { CommandModule: true } || game.CockpitIfBuilt is not { } c)
            return [];
        List<BurnControl> list =
        [
            new("Commande du vaisseau par l'ordinateur", "SC CONT", "CMC", c.SwitchState("P1.SC_CONT") == 1),
            new("L'ordinateur oriente le vaisseau", "CMC MODE", "AUTO", c.SwitchState("P1.CMC_MODE") == 1),
        ];
        if (EngineFor(game, node).Program == "P40")
        {
            list.Add(new("Cardan du SPS : tangage", "SPS GIMBAL MOTORS PITCH 1", "START", c.SwitchState("P1.SPS_GIMBAL_MOTORS_PITCH_1") == 1));
            list.Add(new("Cardan du SPS : lacet", "SPS GIMBAL MOTORS YAW 1", "START", c.SwitchState("P1.SPS_GIMBAL_MOTORS_YAW_1") == 1));
            list.Add(new("Moteur armé (cache levé), juste avant l'allumage", "ΔV THRUST A", "NORMAL", ApolloSwitchActions.SpsArmed(c)));
        }
        return list;
    }

    /// <summary>Nœuds encore à venir, dans l'ordre.</summary>
    public static List<ManeuverNode> Upcoming(Game game) =>
        [.. game.Maneuvers.Nodes.Where(n => n.Ut > game.System.Ut).OrderBy(n => n.Ut)];

    /// <summary>
    /// Procédure complète pour tous les nœuds à venir : pour chacun, P30 (heure et ΔV calculés,
    /// touche par touche), le programme de poussée du moteur choisi, puis V82 pour relire
    /// l'orbite obtenue. Null sans ordinateur Apollo ou sans nœud.
    /// </summary>
    public static Checklist? Procedure(Game game)
    {
        if (game.Apollo is not { } agc || Upcoming(game) is not { Count: > 0 } nodes)
            return null;
        var vehicle = agc.CommandModule ? "CSM" : "LM";
        List<ChecklistStep> steps = [];
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var (program, engine) = EngineFor(game, node);
            var label = nodes.Count > 1 ? $"Poussée {i + 1}/{nodes.Count} : " : "";
            if (i > 0)
                steps.Add(Manual($"{label}{Num(node.Total, "0.0")} m/s, {engine}. Attendre que l'allumage approche "
                    + "(bouton « Accélérer » de cette fenêtre), puis Fait."));
            steps.AddRange(P30Steps(agc, node, game.System.Ut, label));
            if (i == 0)
                steps.Add(Manual($"Moteur choisi : {engine}. La procédure {program} suit ; charger P30 tôt, "
                    + $"puis accélérer le temps jusqu'à {Num(MinLead / 60.0, "0")} min avant l'allumage (bouton « Accélérer »)."));
            if (ChecklistRunner.ForProgram(program, vehicle) is { } burn)
                steps.AddRange(burn.Steps);
            steps.Add(Keys($"{label}Vérifier l'orbite obtenue : VERB 82 ENTR. V04N12 demande de quel vaisseau "
                + "(R2 00001 = celui-ci).", "V82E", null));
            steps.Add(Keys("PRO : ce vaisseau. V16N44 montre l'apoapse, le périapse (milles nautiques) et le temps de chute libre.", "P", null));
            steps.Add(Keys("Orbite relue : PRO ferme l'affichage.", "P", null));
        }
        var total = nodes.Sum(n => n.Total);
        var title = nodes.Count == 1
            ? $"Poussée guidée : {Num(total, "0.0")} m/s ({EngineFor(game, nodes[0]).Program})"
            : $"Manœuvre guidée : {nodes.Count} poussées, {Num(total, "0.0")} m/s";
        return new Checklist("poussee", title, "Programme", steps, vehicle, "",
            "Charge chaque nœud de manœuvre dans l'ordinateur (P30) puis exécute la poussée guidée.");
    }

    /// <summary>P30 pas à pas : heure d'allumage (N33) et ΔV (N81) calculés pour le joueur.</summary>
    private static IEnumerable<ChecklistStep> P30Steps(AgcPilot agc, ManeuverNode node, double now, string label)
    {
        var lead = node.Ut - now;
        var (tig, lv) = MissionControl.P30Registers(agc.ClockCentiseconds, lead, node.Dv);
        static string R(string[] v) => string.Join(" ", v);
        yield return Keys($"{label}Lancer P30 (préparer une poussée) : VERB 37 ENTR 30 ENTR. Le DSKY affiche alors V06N33 "
            + "qui clignote : l'heure d'allumage.", "V37E30E", "30");
        yield return Keys($"Charger l'heure d'allumage (horloge de l'ordinateur) : VERB 25 ENTR, puis heures, minutes, secondes x100, "
            + $"chacun suivi d'ENTR. Ici {R(tig)} = {DskyGuide.Value(tig[0])} h {DskyGuide.Value(tig[1])} min "
            + $"{Num((DskyGuide.Value(tig[2]) ?? 0) / 100.0, "0.00")} s, soit dans {Num(lead / 60.0, "0.0")} min.",
            $"V25E{tig[0]}E{tig[1]}E{tig[2]}E", "30");
        yield return Keys("Heure vérifiée : PRO. Le DSKY passe à V06N81 : le ΔV.", "P", "30");
        yield return Keys($"Charger le ΔV en dixièmes de pied/s (repère local) : VERB 25 ENTR, puis X (vers l'avant), Y (hors plan), "
            + $"Z (vers le bas), chacun suivi d'ENTR. Ici {R(lv)} : {Num(node.Dv.X, "0.0")} m/s prograde, "
            + $"{Num(node.Dv.Y, "0.0")} m/s normale, {Num(node.Dv.Z, "0.0")} m/s radiale.",
            $"V25E{lv[0]}E{lv[1]}E{lv[2]}E", "30");
        yield return Keys("ΔV vérifié : PRO. V06N42 montre l'apoapse et le périapse après la poussée (en milles nautiques).", "P", "30");
        yield return Keys("Orbite prévue vérifiée : PRO. P30 est terminé, la poussée est en mémoire.", "P", null);
    }

    private static ChecklistStep Keys(string text, string keys, string? prog) => new(text, null, null, null, 1, keys, prog, false);
    private static ChecklistStep Manual(string text) => new(text, null, null, null, 1, null, null, true);

    /// <summary>Orbite en clair : corps, apoapse, périapse, inclinaison.</summary>
    public static string Describe(Orbit o, CelestialBody body)
    {
        var pe = Num((o.Periapsis() - body.Radius) / 1000.0, "0");
        var inc = Num(o.Inclination() * 180.0 / Math.PI, "0.0");
        return o.E < 1.0
            ? $"{body.Name} : apoapse {Num((o.Apoapsis() - body.Radius) / 1000.0, "0")} km, périapse {pe} km, inclinaison {inc}°"
            : $"{body.Name} : trajectoire ouverte, périapse {pe} km, inclinaison {inc}°";
    }

    /// <summary>Durée « 1 h 05 min », « 4 min 30 s ».</summary>
    public static string Clock(double seconds)
    {
        var s = Math.Max(seconds, 0.0);
        return s >= 86400.0 ? $"{(int)(s / 86400)} j {(int)(s % 86400 / 3600)} h"
            : s >= 3600.0 ? $"{(int)(s / 3600)} h {(int)(s % 3600 / 60):00} min"
            : $"{(int)(s / 60)} min {(int)(s % 60):00} s";
    }
}
