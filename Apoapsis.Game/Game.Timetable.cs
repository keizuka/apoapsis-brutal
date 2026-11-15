using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Horaires des navettes : heure prévue à chaque arrêt (calculée au départ de la première gare,
/// à 80 % de la vitesse de pointe, temps d'arrêt compris), retard constaté à l'arrivée, et attente
/// des correspondances (un autre train attendu dans les 3 minutes : on le laisse arriver).
/// </summary>
public sealed partial class Game
{
    /// <summary>Attente d'une correspondance : train attendu dans ce délai (s), attente au plus (s).</summary>
    public const double ConnectionWindow = 180.0, ConnectionMaxWait = 300.0;

    /// <summary>Temps de trajet nominal (s) entre deux nœuds du réseau pour cette locomotive, ou +∞.</summary>
    public double NominalTravel(string from, string to, TrainModule loco)
    {
        if (from == to)
            return 0.0;
        if (RailNetwork.Path(Tracks, from, to) is not { Count: > 0 } path)
            return double.PositiveInfinity;
        // Marche à 80 % de la pointe, plus démarrage et freinage, et la traversée lente des deux gares.
        var cruise = Math.Max(loco.MaxSpeed * 0.8, 1.0);
        var length = path.Sum(t => t.Length);
        return length / cruise + cruise / Math.Max(loco.Acceleration, 0.1) + 2.0 * StationZone * (1.0 / StationSpeed - 1.0 / cruise);
    }

    /// <summary>Planifie le tour qui commence : heures prévues aux arrêts suivants (départ de la première gare maintenant).</summary>
    private void PlanRound(TrainState s, TrainModule loco)
    {
        s.Planned.Clear();
        var at = System.Ut;
        for (var k = 1; k <= s.Stops.Count; k++)
        {
            var leg = NominalTravel(s.Stops[k - 1], s.Stops[k % s.Stops.Count], loco);
            if (!double.IsFinite(leg))
                break;
            at += leg;
            s.Planned.Add(at); // arrivée à l'arrêt k (le dernier : retour à la première gare)
            at += DwellTime;
        }
    }

    /// <summary>Retard (s) à l'arrivée à l'arrêt d'indice <paramref name="stop"/> (positif : en retard), null sans horaire.</summary>
    private static double? DelayAt(TrainState s, int stop, double ut)
    {
        var k = stop == 0 ? s.Stops.Count - 1 : stop - 1;
        return k >= 0 && k < s.Planned.Count ? ut - s.Planned[k] : null;
    }

    /// <summary>Arrivée estimée (s depuis maintenant) d'un train à une gare : trajet par les voies à sa vitesse (8 m/s au moins).</summary>
    public double EtaTo(TrainState state, Vessel station)
    {
        if (TrackById(state.Track) is not { } track)
            return double.PositiveInfinity;
        var best = double.PositiveInfinity;
        foreach (var (node, along) in new[] { (track.A, state.S), (track.B, track.Length - state.S) })
        {
            var length = node == station.Id ? 0.0 : RailNetwork.Path(Tracks, node, station.Id)?.Sum(t => t.Length) ?? double.PositiveInfinity;
            best = Math.Min(best, length + along);
        }
        return best / Math.Max(Math.Abs(state.Speed), 8.0) + state.Dwell;
    }

    /// <summary>Correspondance attendue à cette gare : un autre train en navette qui y va, arrivée dans les 3 minutes.</summary>
    public (Vessel Train, double Eta)? IncomingConnection(Vessel station, Vessel except)
    {
        (Vessel, double)? best = null;
        foreach (var (id, other) in Trains)
        {
            if (id == except.Id || !other.Auto || other.Stops.Count == 0 || VesselById(id) is not { } train || StationAt(train) == station
                || other.Stops[other.NextStop % other.Stops.Count] != station.Id)
                continue;
            var eta = EtaTo(other, station);
            if (eta <= ConnectionWindow && (best is null || eta < best.Value.Item2))
                best = (train, eta);
        }
        return best;
    }

    /// <summary>Horaire du tour en cours : arrêt, heure prévue, heure estimée (ou d'arrivée), retard (min).</summary>
    public List<(string Stop, double Planned, double Expected, double DelayMinutes, bool Passed)> Timetable(Vessel v)
    {
        var rows = new List<(string, double, double, double, bool)>();
        if (!Trains.TryGetValue(v.Id, out var s) || s.Stops.Count == 0)
            return rows;
        var next = s.NextStop % s.Stops.Count;
        var lateNow = s.LastDelay;
        for (var k = 0; k < s.Planned.Count; k++)
        {
            var stopIndex = (k + 1) % s.Stops.Count;
            var name = VesselById(s.Stops[stopIndex])?.Name ?? "?";
            // Arrêts déjà desservis dans ce tour : avant le prochain (le tour repart de la première gare).
            var passed = next != 0 && stopIndex != 0 && stopIndex < next;
            var expected = passed ? s.Planned[k] + lateNow * 60.0
                : stopIndex == next && VesselById(s.Stops[next]) is { } target && StationAt(v) != target ? System.Ut + EtaTo(s, target)
                : s.Planned[k] + lateNow * 60.0;
            rows.Add((name, s.Planned[k], expected, (expected - s.Planned[k]) / 60.0, passed));
        }
        return rows;
    }
}
