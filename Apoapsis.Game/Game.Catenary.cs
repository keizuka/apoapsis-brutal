using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Électrification : une caténaire posée sur les voies d'une ligne branche les trains qui y roulent
/// sur le réseau électrique des gares qu'elle dessert (lignes électriques de la colonie) : la traction
/// et la recharge des batteries viennent alors des panneaux et des réacteurs de la colonie.
/// </summary>
public sealed partial class Game
{
    /// <summary>Matériaux par mètre de caténaire (kg), en carrière.</summary>
    public const double CatenaryCostPerMeter = 6.0;

    /// <summary>Voies de la ligne entre deux gares (chemin le plus court et voies à quai parallèles), pour l'électrifier.</summary>
    public List<Track> LineTracks(Vessel a, Vessel b)
    {
        if (RailNetwork.Path(Tracks, a.Id, b.Id) is not { } path)
            return [];
        return [.. path.SelectMany(t => Tracks.Where(x => x.Id == t.Id || x.Parallel(t))).Distinct()];
    }

    /// <summary>Électrifie les voies d'une ligne qui ne le sont pas ; "" ou la raison du refus.</summary>
    public string Electrify(IReadOnlyList<Track> tracks)
    {
        var todo = tracks.Where(t => !t.Electrified && Tracks.Contains(t)).ToList();
        if (todo.Count == 0)
            return "Ces voies sont déjà électrifiées.";
        if (!Researched("rail"))
            return "Il faut d'abord la recherche « Chemin de fer » (fenêtre Recherche).";
        var length = todo.Sum(t => t.Length);
        if (PaysColonies)
        {
            var cost = length * CatenaryCostPerMeter;
            var group = ConstructionSupply();
            if (ColonyEconomy.Available(group, Resources.Materials) < cost)
                return $"Matériaux insuffisants : {cost / 1000.0:0.0} t pour {Distance(length)} de caténaire.";
            ColonyEconomy.Take(group, Resources.Materials, cost);
        }
        foreach (var t in todo)
            Tracks[Tracks.IndexOf(t)] = t with { Electrified = true };
        Log($"Caténaire posée : {Distance(length)} de voie électrifiée");
        return "";
    }

    /// <summary>
    /// Gare qui alimente la caténaire de la voie <paramref name="t"/> : la plus proche en suivant les voies
    /// électrifiées (à travers jalons et aiguillages) ; null si la voie n'est pas électrifiée ou n'atteint aucune gare.
    /// </summary>
    public Vessel? FeedingStation(Track t)
    {
        if (!t.Electrified)
            return null;
        var seen = new HashSet<string>();
        var todo = new Queue<string>([t.A, t.B]);
        while (todo.TryDequeue(out var node))
        {
            if (!seen.Add(node))
                continue;
            if (!IsJunction(node) && VesselById(node) is { } station)
                return station;
            foreach (var next in TracksAt(node).Where(x => x.Electrified))
                todo.Enqueue(next.Other(node));
        }
        return null;
    }

    /// <summary>Liaisons électriques des trains sous caténaire vers la gare qui l'alimente (bilan électrique de la colonie).</summary>
    private IEnumerable<ColonyLink> CatenaryLinks()
    {
        if (Trains.Count == 0)
            yield break;
        var feeds = new Dictionary<string, Vessel?>();
        foreach (var (id, s) in Trains)
        {
            if (TrackById(s.Track) is not { Electrified: true } t)
                continue;
            if (!feeds.TryGetValue(t.Id, out var station))
                feeds[t.Id] = station = FeedingStation(t);
            if (station is not null && StationPart(station) is { } part)
                yield return new ColonyLink(LinkKind.Power, id, 0, station.Id, part, 0.0);
        }
    }

    /// <summary>Le train roule sous une caténaire alimentée par une gare.</summary>
    public bool UnderCatenary(Vessel v) =>
        Trains.TryGetValue(v.Id, out var s) && TrackById(s.Track) is { Electrified: true } t && FeedingStation(t) is not null;
}
