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
    public string BuildTrain(Vessel depot, string craftId) =>
        Craft.Catalog().FirstOrDefault(c => c.Id == craftId).Craft is { } craft ? BuildTrain(depot, craft) : "Plan introuvable.";

    /// <summary>Voitures et wagons qu'un dépôt sait atteler (pièces de la recherche « rail » qui ne sont ni gares ni locomotives).</summary>
    public IReadOnlyList<Part> RollingStock() =>
        [.. Techs.Where(t => t.Id is "rail" or "grande_vitesse").SelectMany(t => t.Parts).Select(id => Catalog.Templates.GetValueOrDefault(id))
            .OfType<Part>().Where(p => p.Module("rail_station") is null && p.Module<TrainModule>() is null)];

    /// <summary>Motrices qu'un dépôt sait construire : régionale et grande vitesse.</summary>
    public IReadOnlyList<Part> Locomotives() =>
        [.. Techs.Where(t => t.Id is "rail" or "grande_vitesse").SelectMany(t => t.Parts).Select(id => Catalog.Templates.GetValueOrDefault(id))
            .OfType<Part>().Where(p => p.Module<TrainModule>() is not null)];

    /// <summary>
    /// Plan d'un train composé au dépôt : la locomotive puis les voitures dans l'ordre, attelées
    /// bout à bout avec 50 cm d'intervalle (7,5 m d'un centre à l'autre pour les voitures de 7 m, comme les
    /// plans du jeu), caisses calées sur le bas de la locomotive.
    /// </summary>
    public Craft ComposeTrain(IReadOnlyList<string> cars, string locomotive = "locomotive_l1")
    {
        var loco = Catalog.Templates[locomotive];
        var parts = new System.Text.StringBuilder();
        parts.Append($$"""{"part": "{{locomotive}}", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1}""");
        var (y, previous) = (0.0, loco.SizeY);
        for (var i = 0; i < cars.Count; i++)
        {
            var car = Catalog.Templates[cars[i]];
            var z = -(loco.SizeZ - car.SizeZ) * 0.5;
            y -= (previous + car.SizeY) * 0.5 + 0.5;
            previous = car.SizeY;
            var empty = car.Module<TankModule>() is not null ? ", \"fuel\": 0.0" : "";
            parts.Append(FormattableString.Invariant(
                $$""", {"part": "{{cars[i]}}", "pos": [0, {{y}}, {{z}}], "rot": [0, 0, 0, 1], "parent": {{i}}, "stage": -1, "sym": -1{{empty}}}"""));
        }
        var name = cars.Count == 0 ? "Locomotive" : $"Rame {cars.Count + 1} véhicules";
        return Craft.ParseOrThrow($$"""{"id": "rame", "name": "{{name}}", "version": 2, "parts": [{{parts}}]}""");
    }

    /// <summary>Fabrique le train <paramref name="craft"/> et le pose au bout de voie du dépôt ; "" ou la raison du refus.</summary>
    public string BuildTrain(Vessel depot, Craft craft)
    {
        if (!IsDepot(depot) || !depot.Landed)
            return "Ce n'est pas un dépôt posé.";
        var exits = Tracks.Where(t => t.A == depot.Id || t.B == depot.Id).ToList();
        if (exits.Count == 0)
            return "Le dépôt n'est relié à aucune voie : pose d'abord une voie vers une gare.";
        if (exits.All(t => Occupied(t.Id)))
            return "La voie du dépôt est occupée : fais d'abord partir le train qui y est.";
        var track = exits.First(t => !Occupied(t.Id));
        var train = Vessel.FromCraft(craft, Catalog);
        if (train is null || Locomotive(train) is null)
            return "Ce plan n'a pas de locomotive.";
        if (!Researched("rail"))
            return "Il faut d'abord la recherche « Chemin de fer » (fenêtre Recherche).";
        if (PaysColonies)
        {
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
        var margin = StopDistance(train, track, depot.Id);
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

    /// <summary>Part des matériaux d'un train rendue quand il est démantelé au dépôt.</summary>
    public const double ScrapShare = 0.5;

    /// <summary>
    /// Démantèle un train arrêté (pas celui qu'on conduit) : il disparaît ; à quai d'un dépôt, la moitié de
    /// ses matériaux revient au réseau du dépôt. "" ou la raison du refus.
    /// </summary>
    public string ScrapTrain(Vessel train)
    {
        if (Locomotive(train) is null)
            return "Ce n'est pas un train.";
        if (train == Vessel)
            return "Prends d'abord les commandes d'un autre vaisseau.";
        if (Trains.TryGetValue(train.Id, out var state) && Math.Abs(state.Speed) > 0.1)
            return "Arrête d'abord le train.";
        var depot = StationAt(train) is { } st && IsDepot(st) ? st : null;
        Trains.Remove(train.Id);
        Others.Remove(train);
        if (Target == train)
            Target = null;
        var back = depot is not null ? ColonyEconomy.Add(NetworkOf(depot, LinkKind.Pipe), Resources.Materials, train.DryMass * ScrapShare) : 0.0;
        Log(back > 0.0 ? $"{train.Name} démantelé au dépôt {depot!.Name} : {back / 1000.0:0.0} t de matériaux récupérées" : $"{train.Name} démantelé");
        return "";
    }

    /// <summary>Dépôt le plus proche d'un train par les voies (null sans dépôt relié).</summary>
    public Vessel? NearestDepot(Vessel train)
    {
        if (!Trains.TryGetValue(train.Id, out var state) || TrackById(state.Track) is not { } track)
            return null;
        Vessel? best = null;
        var bestLength = double.PositiveInfinity;
        foreach (var depot in Others.Append(Vessel).Where(o => o.RefBody == train.RefBody && IsDepot(o)))
            foreach (var (node, along) in new[] { (track.A, state.S), (track.B, track.Length - state.S) })
            {
                var length = node == depot.Id ? 0.0 : RailNetwork.Path(Tracks, node, depot.Id)?.Sum(t => t.Length) ?? double.PositiveInfinity;
                if (length + along < bestLength)
                    (best, bestLength) = (depot, length + along);
            }
        return best;
    }

    /// <summary>Renvoie un train au dépôt le plus proche (navette d'un seul arrêt : il y reste) ; "" ou la raison.</summary>
    public string SendToDepot(Vessel train)
    {
        if (!Trains.TryGetValue(train.Id, out var state))
            return "Le train n'est pas sur la voie.";
        if (NearestDepot(train) is not { } depot)
            return "Aucun dépôt relié à cette voie.";
        state.Stops = [depot.Id];
        state.NextStop = 0;
        state.Auto = true;
        Log($"{train.Name} rentre au dépôt {depot.Name}");
        return "";
    }

    /// <summary>Vitesse de la dépanneuse sur la voie (m/s) et durée de la réparation sur place (s).</summary>
    public const double RescueSpeed = 15.0, RescueWork = 1200.0;

    /// <summary>
    /// Panne d'une locomotive : elle s'arrête sur la voie ; la dépanneuse part du dépôt le plus
    /// proche par les voies (trajet à 15 m/s puis 20 min de réparation), sinon réparation à pied.
    /// </summary>
    public void BreakDown(Vessel v, TrainModule loco, TrainState state)
    {
        loco.Broken = true;
        loco.RescueUt = double.NaN;
        if (TrackById(state.Track) is not { } track)
            return;
        var best = double.PositiveInfinity;
        Vessel? from = null;
        foreach (var depot in Others.Append(Vessel).Where(o => o.RefBody == v.RefBody && IsDepot(o)))
            foreach (var (node, along) in new[] { (track.A, state.S), (track.B, track.Length - state.S) })
            {
                var length = node == depot.Id ? 0.0 : RailNetwork.Path(Tracks, depot.Id, node)?.Sum(t => t.Length) ?? double.PositiveInfinity;
                if (length + along < best)
                    (best, from) = (length + along, depot);
            }
        if (from is null)
        {
            Log($"Panne : {v.Name} arrêtée sur la voie ; aucun dépôt relié : réparation à pied ({ColonyEconomy.RepairSpares:0} kg de pièces).");
            return;
        }
        loco.RescueUt = System.Ut + best / RescueSpeed + RescueWork;
        Log($"Panne : {v.Name} arrêtée sur la voie ; dépanneuse partie du dépôt {from.Name} ({(loco.RescueUt - System.Ut) / 60.0:0} min).");
    }

    /// <summary>
    /// Usure des locomotives (heures de roulage) et révision au dépôt : un train arrêté au quai d'un
    /// dépôt repart à neuf, batteries pleines.
    /// </summary>
    /// <summary>Durée d'une révision au dépôt (s) : le train reste à quai.</summary>
    public const double ServiceDwell = 120.0;

    private void UpdateDepots(double delta)
    {
        foreach (var (id, state) in Trains)
        {
            if (VesselById(id) is not { } v || Locomotive(v) is not { } loco)
                continue;
            // Navette sans arrêt : le train rentre de lui-même au dépôt (s'il y en a un).
            if (state.Auto && state.Stops.Count == 0 && NearestDepot(v) is { } home)
            {
                state.Stops = [home.Id];
                state.NextStop = 0;
                Log($"{v.Name} sans mission : retour au dépôt {home.Name}");
            }
            if (loco.Broken)
            {
                if (!double.IsNaN(loco.RescueUt) && System.Ut >= loco.RescueUt)
                {
                    (loco.Broken, loco.Wear, loco.RescueUt) = (false, 0.0, double.NaN);
                    Log($"{v.Name} réparée par la dépanneuse : elle repart.");
                }
                continue;
            }
            if (Math.Abs(state.Speed) > 0.5)
            {
                var before = loco.Wear;
                loco.Wear += NoBreakdowns ? 0.0 : delta / 3600.0;
                if (before <= TrainModule.ServiceHours && loco.Wear > TrainModule.ServiceHours)
                    Log($"{v.Name} : locomotive usée ({TrainModule.ServiceHours:0} h), traction réduite : passe au dépôt.");
                // Panne : 0,3 % par heure de roulage, jusqu'à 3 % une fois usée.
                var perHour = loco.Wear > TrainModule.ServiceHours ? 0.03 : 0.003;
                if (!NoBreakdowns && _faults.NextDouble() < 1.0 - Math.Exp(-perHour * BreakdownFactor * delta / 3600.0))
                    BreakDown(v, loco, state);
                continue;
            }
            if (StationAt(v) is not { } station || !IsDepot(station))
                continue;
            var batteries = v.Parts.Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().ToList();
            var tired = loco.Wear > 1.0 || batteries.Any(b => b.Stored < b.Capacity * 0.99);
            if (!tired)
                continue;
            if (loco.Wear > TrainModule.ServiceHours * 0.5)
            {
                Log($"{v.Name} révisée au dépôt {station.Name}");
                state.Dwell = Math.Max(state.Dwell, ServiceDwell); // la révision prend son temps
            }
            loco.Wear = 0.0;
            foreach (var b in batteries)
                b.Stored = b.Capacity;
        }
    }
}
