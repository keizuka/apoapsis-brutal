using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Contrat : un jalon à atteindre avec le vaisseau actif, payé une fois.</summary>
public sealed record Contract(string Id, string Title, string Description, double Reward, Func<Game, Vessel, bool> Met, string? Requires = null);

/// <summary>
/// Programme spatial : une suite de contrats (du premier saut à Mars), vérifiés chaque
/// seconde sur le vaisseau actif. Chacun rapporte des crédits ; un contrat n'est proposé
/// que lorsque celui qu'il suppose est rempli. Les contrats remplis et le solde sont
/// sauvegardés avec la partie.
/// </summary>
public sealed class Missions
{
    public HashSet<string> Done { get; } = [];
    public double Funds { get; set; }

    /// <summary>Corps visités par un vaisseau habité (sphère d'influence), pour « revenir ».</summary>
    public HashSet<string> CrewedVisits { get; } = [];

    /// <summary>Points de science et mesures déjà créditées.</summary>
    public double Science { get; set; }
    public HashSet<string> ScienceDone { get; } = [];

    /// <summary>Corps où un drapeau a été planté.</summary>
    public HashSet<string> Flags { get; } = [];

    /// <summary>Échantillons déjà ramenés sur Terre (chacun ne paie qu'une fois).</summary>
    public HashSet<string> Samples { get; } = [];

    private double _clock;

    private static double Altitude(Vessel v) => v.Position.Length() - v.RefBody.Radius;
    private static double Peri(Vessel v) => v.OsculatingOrbit.Periapsis() - v.RefBody.Radius;
    private static bool Orbiting(Vessel v, string body, double minPeri) =>
        v.RefBody.Id == body && !v.Landed && v.OsculatingOrbit.E < 1.0 && Peri(v) > minPeri;

    public static readonly Contract[] All =
    [
        new("saut", "Premier saut", "Dépasser 10 km d'altitude.", 40_000, (_, v) => v.RefBody.Id == "earth" && Altitude(v) > 10e3),
        new("karman", "Ligne de Kármán", "Franchir 100 km : l'espace.", 120_000, (_, v) => v.RefBody.Id == "earth" && Altitude(v) > 100e3, "saut"),
        new("science", "Premières données", "Transmettre ou ramener une mesure scientifique.", 60_000, (g, _) => g.Missions.ScienceDone.Count > 0, "saut"),
        new("science_lune", "Science lunaire", "Obtenir des mesures faites sur ou autour de la Lune.", 300_000,
            (g, _) => g.Missions.ScienceDone.Any(s => s.Contains("@moon:")), "lune_survol"),
        new("orbite", "Mise en orbite", "Orbite terrestre au périapse de plus de 140 km.", 320_000, (_, v) => Orbiting(v, "earth", 140e3), "karman"),
        new("orbite_habitee", "Vol orbital habité", "Un équipage en orbite terrestre.", 480_000, (_, v) => v.IsCrewed && Orbiting(v, "earth", 140e3), "orbite"),
        new("amarrage", "Rendez-vous et amarrage", "Amarrer deux vaisseaux.", 400_000, (_, v) => v.Ports.Any(p => p.DockedTo is not null), "orbite"),
        new("geo", "Orbite géostationnaire", "Périapse et apoapse à 35 786 km (± 500 km).", 640_000,
            (_, v) => Orbiting(v, "earth", 35_286e3) && v.OsculatingOrbit.Apoapsis() - v.RefBody.Radius < 36_286e3, "orbite"),
        new("lune_survol", "Vers la Lune", "Entrer dans la sphère d'influence de la Lune.", 800_000, (_, v) => v.RefBody.Id == "moon", "orbite"),
        new("lune_orbite", "Orbite lunaire", "Se placer en orbite autour de la Lune (périapse > 15 km).", 960_000, (_, v) => Orbiting(v, "moon", 15e3), "lune_survol"),
        new("lune_sol", "Alunissage", "Se poser sur la Lune.", 1_600_000, (_, v) => v.RefBody.Id == "moon" && v.Landed && !v.Crashed, "lune_survol"),
        new("lune_retour", "Retour de la Lune", "Un équipage allé sur la Lune revient se poser sur Terre.", 2_400_000,
            (g, v) => v.IsCrewed && v.RefBody.Id == "earth" && v.Landed && !v.Crashed && g.Missions.CrewedVisits.Contains("moon"), "lune_sol"),
        new("eva", "Sortie extravéhiculaire", "Sortir un astronaute du vaisseau.", 320_000, (_, v) => v.Parts.Any(p => p.Id == "astronaute"), "orbite_habitee"),
        new("drapeau_lune", "Un petit pas", "Planter un drapeau sur la Lune.", 400_000, (g, _) => g.Missions.Flags.Contains("moon"), "lune_sol"),
        new("echantillons_lune", "Pierres de Lune", "Ramener sur Terre des échantillons lunaires (et récupérer le vaisseau).", 800_000,
            (g, _) => g.Missions.Samples.Any(s => s.StartsWith("moon:")), "lune_sol"),
        new("colonie", "Première colonie", "Fonder une colonie.", 2_000_000, (g, _) => g.Colonies.Any(), "lune_sol"),
        new("prospection", "Prospection", "Relever 10 % de la surface d'un corps au spectromètre.", 600_000,
            (g, _) => g.Surveys.Values.Any(x => x.Fraction >= 0.10), "lune_orbite"),
        new("glace_50", "Cinquante tonnes de glace", "Rassembler 50 t de glace d'eau dans les stocks d'une colonie (et de son réseau).", 1_500_000,
            (g, _) => g.Colonies.Any(c => ColonyEconomy.Available(g.NetworkOf(c, LinkKind.Pipe), Resources.Ice) >= 50_000.0), "colonie"),
        new("voie_ferree", "Le rail lunaire", "Relier deux gares par une voie ferrée et y faire circuler un train.", 1_200_000,
            (g, _) => g.Tracks.Count > 0 && g.Trains.Count > 0, "colonie"),
        new("deux_colonies", "Le réseau des colonies", "Relier par le rail deux colonies fondées (ou une colonie et un avant-poste à plus de 1 km).", 2_500_000,
            (g, _) => LinkedColonies(g), "voie_ferree"),
        new("gare_voyageurs", "Gare centrale", "Construire une gare voyageurs (halle et bâtiment).", 900_000,
            (g, _) => new[] { g.Vessel }.Concat(g.Others).Any(v => v.Parts.Any(p => p.Module("rail_station") is not null
                && p.Options.GetValueOrDefault("abri") >= 2 && p.Options.GetValueOrDefault("batiment") >= 2)), "voie_ferree"),
        new("orbite_ravitaillee", "Ravitaillement orbital", "Lancer 10 t de fret à la catapulte vers une colonie orbitale.", 2_000_000,
            (g, _) => new[] { g.Vessel }.Concat(g.Others).SelectMany(v => v.Parts).Sum(p => p.Module<MassDriverModule>()?.Sent ?? 0.0) >= 10_000.0, "colonie"),
        new("mars_survol", "Vers Mars", "Entrer dans la sphère d'influence de Mars.", 3_200_000, (_, v) => v.RefBody.Id == "mars", "lune_orbite"),
        new("mars_sol", "Se poser sur Mars", "Se poser sur Mars sans casse.", 6_400_000, (_, v) => v.RefBody.Id == "mars" && v.Landed && !v.Crashed, "mars_survol"),
    ];

    /// <summary>Deux gares à plus de 1 km l'une de l'autre, au moins l'une dans une colonie fondée, reliées par le rail.</summary>
    private static bool LinkedColonies(Game g)
    {
        var stations = new[] { g.Vessel }.Concat(g.Others).Where(v => Game.StationPart(v) is not null).ToList();
        var founded = stations.Where(v => g.Colonies.Contains(v) || g.NetworkOf(v, LinkKind.Pipe).Any(x => g.Colonies.Contains(x))).ToList();
        foreach (var a in founded)
            foreach (var b in stations)
                if (a != b && (a.Position - b.Position).Length() > 1000.0 && RailNetwork.Path(g.Tracks, a.Id, b.Id) is not null)
                    return true;
        return false;
    }

    public bool Available(Contract c) => !Done.Contains(c.Id) && (c.Requires is null || Done.Contains(c.Requires));

    public IEnumerable<Contract> Offered => All.Where(Available);

    public void Update(Game game, double dt)
    {
        _clock += dt;
        if (_clock < 1.0)
            return;
        _clock = 0.0;
        var v = game.Vessel;
        if (v.Crashed)
            return;
        if (v.IsCrewed && v.RefBody.Id != "earth")
            CrewedVisits.Add(v.RefBody.Id);
        foreach (var c in Offered.ToList())
            if (c.Met(game, v))
            {
                Done.Add(c.Id);
                Funds += c.Reward * game.RewardFactor;
                game.Log($"Contrat rempli : {c.Title} (+{c.Reward * game.RewardFactor:N0} crédits)");
            }
    }
}
