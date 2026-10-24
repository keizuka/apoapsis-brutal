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
        Log($"Nouvelle carrière : {CareerStartFunds:N0} crédits");
    }

    public bool Unlocked(Part template) =>
        !Career || PartCost.UnlockedBy(template) is not { } contract || Missions.Done.Contains(contract);

    public double CostOf(Craft craft) =>
        craft.Parts.Sum(p => Catalog.Template(p.PartId) is { } t ? PartCost.Of(t) : 0.0);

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
