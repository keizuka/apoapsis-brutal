using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Flotte : une ligne est l'ensemble des trains qui font la même navette (mêmes arrêts dans le même
/// ordre). On y ajoute un train en lui donnant la mission d'un autre, et on espace leurs départs.
/// </summary>
public sealed partial class Game
{
    /// <summary>Lignes de l'astre du vaisseau actif : arrêts (dans l'ordre) et trains qui les desservent.</summary>
    public List<(List<string> Stops, List<Vessel> Trains)> Lines()
    {
        var lines = new List<(List<string>, List<Vessel>)>();
        foreach (var group in Trains.Where(kv => kv.Value.Stops.Count >= 2).GroupBy(kv => string.Join(">", kv.Value.Stops)))
        {
            var trains = group.Select(kv => VesselById(kv.Key)).OfType<Vessel>().Where(v => v.RefBody == Vessel.RefBody).OrderBy(v => v.Name).ToList();
            if (trains.Count > 0)
                lines.Add((group.First().Value.Stops, trains));
        }
        return lines;
    }

    /// <summary>
    /// Donne au train <paramref name="to"/> la mission de <paramref name="from"/> (arrêts, chargements, passagers,
    /// quais, horaires) ; il part en navette. "" ou la raison du refus.
    /// </summary>
    public string CopyMission(Vessel from, Vessel to)
    {
        if (!Trains.TryGetValue(from.Id, out var a) || !Trains.TryGetValue(to.Id, out var b))
            return "Les deux trains doivent être sur la voie.";
        if (from == to)
            return "C'est le même train.";
        if (a.Stops.Count == 0)
            return $"{from.Name} n'a pas d'arrêts.";
        b.Stops = [.. a.Stops];
        b.Rules = a.Rules.ToDictionary(r => r.Key, r => new StopRule { Unload = [.. r.Value.Unload], Load = [.. r.Value.Load] });
        b.Passengers = new Dictionary<string, int>(a.Passengers);
        b.Platform = new Dictionary<string, int>(a.Platform);
        (b.WaitFull, b.WaitConnections, b.Interval, b.AutoService) = (a.WaitFull, a.WaitConnections, a.Interval, a.AutoService);
        (b.NextStop, b.Arrived, b.Service, b.Auto) = (0, false, null, true);
        b.Route.Clear();
        Log($"{to.Name} reprend la ligne de {from.Name} ({string.Join(" - ", a.Stops.Select(NodeName))})");
        return "";
    }

    /// <summary>
    /// Espace les trains d'une ligne : départs de la première gare toutes les <paramref name="headway"/> minutes,
    /// à tour de rôle (chaque train y repart toutes les <paramref name="headway"/> × nombre de trains).
    /// </summary>
    public string SpaceLine(IReadOnlyList<Vessel> trains, double headway)
    {
        if (trains.Count == 0 || headway < 1.0)
            return "Il faut au moins un train et un intervalle d'une minute.";
        for (var k = 0; k < trains.Count; k++)
        {
            if (!Trains.TryGetValue(trains[k].Id, out var s))
                continue;
            s.Interval = headway * trains.Count;
            s.LastDeparture = System.Ut + (k * headway - s.Interval) * 60.0;
            s.Auto = true;
        }
        Log($"Ligne espacée : un départ toutes les {headway:0} min ({trains.Count} train{(trains.Count > 1 ? "s" : "")})");
        return "";
    }
}
