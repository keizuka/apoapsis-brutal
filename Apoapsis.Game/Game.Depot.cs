using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Dépôts ferroviaires : une gare à module « depot » fabrique les trains des plans (tout plan
/// dont une pièce est une locomotive) et les pose sur sa voie ; elle révise les locomotives
/// arrêtées à son quai (usure remise à zéro, batteries rechargées).
/// </summary>
public sealed partial class Game
{
    public static bool IsDepot(Vessel v) => StationPart(v) is { } i && v.Parts[i].Module("depot") is not null;

    /// <summary>Plans de trains : ceux qui ont une locomotive (plans du jeu et du joueur), avec leur masse à vide.</summary>
    public List<(string Id, string Name, double Mass)> TrainCrafts()
    {
        var list = new List<(string, string, double)>();
        foreach (var (id, craft, _) in Craft.Catalog())
        {
            if (!craft.Parts.Any(p => Catalog.Templates.GetValueOrDefault(p.PartId)?.Module<TrainModule>() is not null))
                continue;
            var mass = craft.Parts.Sum(p => Catalog.Templates.GetValueOrDefault(p.PartId)?.DryMass ?? 0.0);
            list.Add((id, craft.Name, mass));
        }
        return [.. list.OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Dépôt le plus proche d'un astronaute à pied ou du vaisseau actif (200 m), sinon null.</summary>
    public Vessel? NearbyDepot() =>
        new[] { Vessel }.Concat(Others)
            .Where(o => o.Landed && o.RefBody == Vessel.RefBody && IsDepot(o))
            .OrderBy(o => (o.Position - Vessel.Position).Length())
            .FirstOrDefault(o => o == Vessel || (o.Position - Vessel.Position).Length() < 200.0);

    /// <summary>
    /// Fabrique un train d'après le plan <paramref name="craftId"/> et le pose au bout de voie du
    /// dépôt ; "" ou la raison du refus. En carrière, payé en matériaux par le réseau de tuyaux du dépôt.
    /// </summary>
    public string BuildTrain(Vessel depot, string craftId)
    {
        if (!IsDepot(depot) || !depot.Landed)
            return "Ce n'est pas un dépôt posé.";
        if (Craft.Catalog().FirstOrDefault(c => c.Id == craftId).Craft is not { } craft)
            return "Plan introuvable.";
        var exits = Tracks.Where(t => t.A == depot.Id || t.B == depot.Id).ToList();
        if (exits.Count == 0)
            return "Le dépôt n'est relié à aucune voie : pose d'abord une voie vers une gare.";
        if (exits.All(t => Occupied(t.Id)))
            return "La voie du dépôt est occupée : fais d'abord partir le train qui y est.";
        var track = exits.First(t => !Occupied(t.Id));
        var train = Vessel.FromCraft(craft, Catalog);
        if (train is null || Locomotive(train) is null)
            return "Ce plan n'a pas de locomotive.";
        if (Career)
        {
            if (!Researched("rail"))
                return "Il faut d'abord la recherche « Chemin de fer » (fenêtre Recherche).";
            var group = NetworkOf(depot, LinkKind.Pipe);
            if (ColonyEconomy.Available(group, Resources.Materials) < train.DryMass)
                return $"Matériaux insuffisants : {train.DryMass / 1000.0:0.0} t requises au dépôt.";
            ColonyEconomy.Take(group, Resources.Materials, train.DryMass);
        }
        var n = Others.Count(o => Locomotive(o) is not null) + 1;
        train.Name = $"{craft.Name} {n}";
        train.RefBody = depot.RefBody;
        train.Ground = depot.Ground;
        train.Ut = System.Ut;
        train.CurrentStage = -1;
        train.Position = depot.Position;
        train.Velocity = depot.Velocity;
        Others.Add(train);
        var atA = track.A == depot.Id;
        var margin = Margin(train);
        Trains[train.Id] = new TrainState
        {
            Track = track.Id,
            S = atA ? margin : track.Length - margin,
            Facing = atA ? 1 : -1,
            State = "au dépôt",
        };
        PlaceTrain(train, Trains[train.Id]);
        Log($"{train.Name} sort du dépôt {depot.Name}");
        return "";
    }

    /// <summary>
    /// Usure des locomotives (heures de roulage) et révision au dépôt : un train arrêté au quai d'un
    /// dépôt repart à neuf, batteries pleines.
    /// </summary>
    private void UpdateDepots(double delta)
    {
        foreach (var (id, state) in Trains)
        {
            if (VesselById(id) is not { } v || Locomotive(v) is not { } loco)
                continue;
            if (Math.Abs(state.Speed) > 0.5)
            {
                var before = loco.Wear;
                loco.Wear += delta / 3600.0;
                if (before <= TrainModule.ServiceHours && loco.Wear > TrainModule.ServiceHours)
                    Log($"{v.Name} : locomotive usée ({TrainModule.ServiceHours:0} h), traction réduite : passe au dépôt.");
                continue;
            }
            if (StationAt(v) is not { } station || !IsDepot(station))
                continue;
            var batteries = v.Parts.Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().ToList();
            var tired = loco.Wear > 1.0 || batteries.Any(b => b.Stored < b.Capacity * 0.99);
            if (!tired)
                continue;
            if (loco.Wear > TrainModule.ServiceHours * 0.5)
                Log($"{v.Name} révisée au dépôt {station.Name}");
            loco.Wear = 0.0;
            foreach (var b in batteries)
                b.Stored = b.Capacity;
        }
    }
}
