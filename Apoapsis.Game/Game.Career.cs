using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Mode carrière : chaque lancement se paie sur les crédits des contrats, les pièces
/// se débloquent avec eux (<see cref="PartCost"/>), et un vaisseau posé sur Terre peut
/// être récupéré (80 % du prix de ses pièces restantes).
/// </summary>
public sealed partial class Game
{
    public const double CareerStartFunds = 100_000.0;
    public const double RecoveryShare = 0.8;

    /// <summary>Partie en carrière (sinon bac à sable : tout est libre et gratuit).</summary>
    public bool Career { get; set; }

    public void StartCareer()
    {
        Career = true;
        Missions = new Missions { Funds = CareerStartFunds };
        Research.Clear();
        Log($"Nouvelle carrière : {CareerStartFunds:N0} crédits ; pièces à débloquer par les contrats et la recherche");
    }

    /// <summary>
    /// Partie bac à sable : toutes les pièces et recherches disponibles, rien ne se paie (lancements,
    /// gares, voies, trains, chantiers des colonies, réparations) ; les contrats restent proposés.
    /// </summary>
    public void StartSandbox()
    {
        Career = false;
        FreeColonies = true;
        (Difficulty, Debt, GoalReached) = (Difficulty.Normal, 0.0, double.NaN);
        Missions = new Missions();
        Research.Clear();
        Log("Nouvelle partie bac à sable : tout est débloqué et gratuit");
    }

    /// <summary>
    /// Triche du bac à sable : colonies sans coût (gares, voies, liaisons, trains, chantiers,
    /// réparations). Décochée, on paie matériaux et pièces comme en carrière, sans crédits ni recherche.
    /// </summary>
    public bool FreeColonies { get; set; } = true;

    /// <summary>Les constructions et réparations des colonies se paient (carrière, ou bac à sable sans la triche).</summary>
    public bool PaysColonies => Career || !FreeColonies;

    /// <summary>Nom du mode de la partie, pour l'affichage.</summary>
    public string ModeName => Career ? "Carrière" : "Bac à sable";

    public bool Unlocked(Part template) =>
        !Career || ((PartCost.UnlockedBy(template) is not { } contract || Missions.Done.Contains(contract))
                    && (TechOf(template.Id) is not { } tech || Research.Contains(tech.Id)));

    /// <summary>Recherche des colonies : technologie, nom, coût en points de science, pièces débloquées.</summary>
    public sealed record Tech(string Id, string Name, double Cost, string[] Parts, string Description);

    public static readonly Tech[] Techs =
    [
        new("industrie", "Industrie lunaire", 30, ["usine_u1", "raffinerie_r1", "usine_vie", "serre_s1", "reserve_vie_rv1", "abri_radiations_ar1"],
            "Fonderie, raffinerie ISRU, eau et oxygène, serre, réserve de vie."),
        new("rail", "Chemin de fer", 60, ["gare_g1", "gare_voyageurs", "gare_marchandises", "depot_ferroviaire_df1", "locomotive_l1", "wagon_minerai", "wagon_plat", "wagon_citerne", "voiture_passagers"],
            "Gares, locomotive, wagons ; voies, aiguillages et signaux."),
        new("energie", "Stockage d'énergie", 60, ["accumulateur_ac1", "pile_combustible_pc1"], "Accumulateur colonial, pile à combustible à la demande."),
        new("electronique", "Électronique", 90, ["usine_electronique_ue1", "atelier_pieces_ap1"], "Composants et pièces de rechange : entretien des machines."),
        new("automatisation", "Automatisation", 100, ["grue_gr4"], "Rovers miniers automatiques, grue de rover."),
        new("fusion", "Fusion D-³He", 250, ["reacteur_fusion_rf1"], "Réacteur à fusion à l'hélium-3 : 2 MW."),
        new("catapulte", "Catapulte électromagnétique", 200, ["catapulte_ce1"], "Fret lancé vers la colonie orbitale."),
        new("ascenseur", "Ascenseur orbital", 400, ["ascenseur_orbital_ao1"], "Câble en nanotubes vers la colonie orbitale : 5 t/h dans les deux sens, près de l'équateur."),
    ];

    /// <summary>Technologies recherchées (carrière).</summary>
    public HashSet<string> Research { get; } = [];

    public static Tech? TechOf(string partId) =>
        partId.StartsWith(PartDesign.Prefix + "gare", StringComparison.Ordinal) ? Techs[1] : Techs.FirstOrDefault(t => t.Parts.Contains(partId));

    /// <summary>La technologie est acquise (toujours en bac à sable).</summary>
    public bool Researched(string tech) => !Career || Research.Contains(tech);

    /// <summary>Achète une technologie avec les points de science ; "" ou la raison du refus.</summary>
    public string Buy(Tech tech)
    {
        if (Research.Contains(tech.Id))
            return "Déjà acquise.";
        if (Missions.Science < tech.Cost)
            return $"Il faut {tech.Cost:0} points de science ({Missions.Science:0} disponibles).";
        Missions.Science -= tech.Cost;
        Research.Add(tech.Id);
        Log($"Recherche acquise : {tech.Name}");
        return "";
    }

    public double CostOf(Craft craft) =>
        CostFactor * craft.Parts.Sum(p => Catalog.Template(p.PartId) is { } t ? PartCost.Of(t) : 0.0);

    /// <summary>Raison pour laquelle on ne peut pas lancer ce plan (vide : d'accord).</summary>
    public string CareerRefusal(Craft craft)
    {
        if (!Career)
            return "";
        if (craft.Parts.Select(p => Catalog.Template(p.PartId)).FirstOrDefault(t => t is not null && !Unlocked(t)) is { } locked)
            return $"{locked.Name} n'est pas encore débloquée (contrat « {Missions.All.FirstOrDefault(c => c.Id == PartCost.UnlockedBy(locked))?.Title} »)";
        var cost = CostOf(craft);
        return cost > Missions.Funds ? $"Il faut {cost:N0} crédits, il en reste {Missions.Funds:N0}" : "";
    }

    /// <summary>Vaisseau actif posé sur Terre : récupérable contre crédits.</summary>
    public bool CanRecover => Vessel != _recovered && Vessel.RefBody.Id == "earth" && Vessel.Landed && !Vessel.Crashed && !IsPassenger;

    private Vessel? _recovered;

    public double RecoveryValue(Vessel v) => RecoveryShare * v.Parts.Sum(PartCost.Of);

    /// <summary>Récupère le vaisseau actif : crédits, puis retour au menu (aucun vaisseau en vol).</summary>
    public bool Recover()
    {
        if (!CanRecover)
            return false;
        var value = Career ? RecoveryValue(Vessel) : 0.0;
        // Échantillons ramenés : payés une fois chacun.
        var fresh = Vessel.Samples.Where(Missions.Samples.Add).ToList();
        value += fresh.Sum(SampleValue);
        // Mesures scientifiques ramenées.
        var before = Missions.Funds;
        var points = Vessel.ScienceData.Sum(Credit);
        Vessel.ScienceData.Clear();
        value += Missions.Funds - before;
        if (points > 0.0)
            Log($"Science ramenée : {points:0.#} points");
        Missions.Funds = before;
        Missions.Funds += value;
        Log(fresh.Count > 0
            ? $"{Vessel.Name} récupéré avec {fresh.Count} échantillon(s) : +{value:N0} crédits"
            : $"{Vessel.Name} récupéré : +{value:N0} crédits");
        var recovered = Vessel;
        _recovered = recovered;
        // Un autre vaisseau en vol ? On le reprend ; sinon l'interface revient au menu.
        if (Controllable.Count > 1)
        {
            SwitchVessel(1);
            Others.Remove(recovered);
            if (Target == recovered)
                Target = null;
        }
        return true;
    }
}
