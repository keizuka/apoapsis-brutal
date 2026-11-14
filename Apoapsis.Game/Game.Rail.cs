using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Aiguillages et signaux : une voie peut être coupée par un aiguillage d'où part un
/// embranchement vers une gare ; chaque voie est un canton qui n'admet qu'un train (signal
/// rouge à l'entrée tant qu'il est occupé). Conduite commune aux trains à la main et en
/// navette : autorisation de mouvement jusqu'au prochain signal fermé, au bout de l'itinéraire
/// ou au train qui précède, freinage automatique pour s'arrêter avant.
/// </summary>
public sealed partial class Game
{
    /// <summary>Aiguillage : nœud du réseau ferré au milieu des voies (position dans le repère du corps).</summary>
    public sealed record Junction(string Id, string Body, DVec3 Position, string Name);

    public List<Junction> Junctions { get; } = [];

    /// <summary>Position des aiguillages : voie vers laquelle chacun envoie les trains conduits à la main.</summary>
    public Dictionary<string, string> SwitchSet { get; } = [];

    /// <summary>Distance du signal au bout de sa voie (m).</summary>
    public const double SignalSetback = 15.0;

    public static bool IsJunction(string id) => id.StartsWith("aig-", StringComparison.Ordinal);

    /// <summary>Nom d'un nœud du réseau : gare (vaisseau) ou aiguillage.</summary>
    public string NodeName(string id) =>
        VesselById(id)?.Name ?? Junctions.FirstOrDefault(j => j.Id == id)?.Name ?? "?";

    /// <summary>Un autre train que <paramref name="except"/> occupe ce canton.</summary>
    public bool Occupied(string trackId, Vessel? except = null) =>
        Trains.Any(kv => kv.Value.Track == trackId && kv.Key != except?.Id);

    /// <summary>Écart minimal derrière un train qui précède dans le même sens pour entrer après lui (m).</summary>
    public const double FollowSpacing = 300.0;

    /// <summary>
    /// Signal d'entrée de la voie <paramref name="trackId"/> par le nœud <paramref name="node"/> fermé
    /// pour <paramref name="except"/> : un train y vient en face (ou y est arrêté tourné vers ce nœud),
    /// ou un train qui s'éloigne dans le même sens n'est pas encore à <see cref="FollowSpacing"/> m.
    /// </summary>
    public bool Blocked(string trackId, string node, Vessel? except = null)
    {
        if (TrackById(trackId) is not { } t)
            return false;
        var fromA = t.A == node;
        foreach (var (id, other) in Trains)
        {
            if (id == except?.Id || other.Track != trackId || VesselById(id) is not { } o)
                continue;
            var motion = Math.Abs(other.Speed) > 0.01 ? Math.Sign(other.Speed) : other.Facing;
            var away = fromA ? motion > 0 : motion < 0;
            var rear = (fromA ? other.S : t.Length - other.S) - HalfLength(o);
            if (!away || rear < FollowSpacing)
                return true;
        }
        return false;
    }

    /// <summary>Signal fermé à l'entrée de la voie par l'un ou l'autre bout (dessin des signaux, fenêtre F3).</summary>
    public bool BlockedFrom(Track t, bool fromA) => Blocked(t.Id, fromA ? t.A : t.B);

    /// <summary>Voies d'une gare à portée d'embranchement : voie, point le plus proche (abscisse), distance.</summary>
    public IEnumerable<(Track Track, double S, double Distance)> BranchCandidates(Vessel v)
    {
        if (!v.Landed || StationPart(v) is not { } part)
            yield break;
        var here = PartOnBody(v, part);
        foreach (var t in Tracks.Where(t => t.Body == v.RefBody.Id && t.A != v.Id && t.B != v.Id).ToList())
        {
            var length = t.Length;
            var steps = Math.Max(20, (int)(length / 25.0));
            var (best, bestD) = (0.0, double.MaxValue);
            for (var k = 0; k <= steps; k++)
            {
                var s = length * k / steps;
                var d = (TrackPoint(t, s) - here).Length();
                if (d < bestD)
                    (best, bestD) = (s, d);
            }
            if (best < 40.0 || best > length - 40.0 || bestD > RailNetwork.MaxLength || bestD < 20.0)
                continue;
            yield return (t, best, bestD);
        }
    }

    /// <summary>
    /// Coupe la voie à l'abscisse <paramref name="s"/> par un aiguillage : la voie garde son
    /// identifiant jusqu'à l'aiguillage, la suite en prend un nouveau ; les trains suivent.
    /// </summary>
    private Junction SplitAt(Track track, double s, string name)
    {
        var at = TrackPoint(track, s);
        var junction = new Junction($"aig-{Guid.NewGuid():N}", track.Body, at, name);
        var first = track with { B = junction.Id, PartB = -1, EndB = at };
        var rest = new Track(Guid.NewGuid().ToString("N"), track.Body, junction.Id, -1, at, track.B, track.PartB, track.EndB, track.Offset);
        Tracks[Tracks.IndexOf(track)] = first;
        Tracks.Add(rest);
        Junctions.Add(junction);
        var split = first.Length;
        foreach (var state in Trains.Values.Where(x => x.Track == track.Id && x.S > split))
            (state.Track, state.S) = (rest.Id, state.S - split);
        foreach (var state in Trains.Values)
            state.Route.Clear(); // les itinéraires se recalculent au prochain arrêt
        return junction;
    }

    /// <summary>
    /// Embranchement : coupe la voie à l'abscisse <paramref name="s"/> par un aiguillage et pose
    /// une voie de l'aiguillage à la gare de <paramref name="station"/>. Renvoie "" ou la raison du refus.
    /// </summary>
    public string Branch(Vessel station, Track track, double s) => LayTrackVia(station, [], null, (track, s));

    /// <summary>
    /// Voie de la gare de <paramref name="from"/> à travers des jalons (points du sol, repère du
    /// corps) jusqu'à la gare de <paramref name="to"/> ou jusqu'à un point d'une voie existante
    /// (aiguillage). Chaque tronçon fait au plus <see cref="RailNetwork.MaxLength"/>. "" ou la raison du refus.
    /// </summary>
    public string LayTrackVia(Vessel from, IReadOnlyList<DVec3> waypoints, Vessel? to, (Track Track, double S)? onTrack)
    {
        if (StationPart(from) is not { } partFrom)
            return "Il faut une gare au départ.";
        if (!from.Landed)
            return "La gare de départ doit être posée.";
        int partTo = -1;
        if (to is not null && (StationPart(to) is not { } pt || !to.Landed))
            return $"{to.Name} n'a pas de gare posée.";
        if (to is not null)
            partTo = StationPart(to)!.Value;
        if (onTrack is { } ot && (!Tracks.Contains(ot.Track) || ot.S < 40.0 || ot.S > ot.Track.Length - 40.0))
            return "Point de raccordement trop près d'un bout de voie (40 m au moins).";
        if (to is null && onTrack is null)
            return "Termine sur une gare ou sur une voie.";
        if (to == from && waypoints.Count == 0)
            return "Une voie relie deux gares différentes.";

        // Points du tracé et longueur de chaque tronçon.
        var points = new List<DVec3> { PartOnBody(from, partFrom) };
        points.AddRange(waypoints);
        points.Add(to is not null ? PartOnBody(to, partTo) : TrackPoint(onTrack!.Value.Track, onTrack.Value.S));
        double Arc(DVec3 a, DVec3 b) => Math.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1.0, 1.0)) * a.Length();
        var total = 0.0;
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var d = Arc(points[i], points[i + 1]);
            if (d > RailNetwork.MaxLength)
                return $"Tronçon {i + 1} trop long : {d / 1000.0:0.0} km (au plus {RailNetwork.MaxLength / 1000.0:0} km ; ajoute un jalon).";
            if (d < 15.0)
                return $"Tronçon {i + 1} trop court ({d:0} m).";
            total += d;
        }
        if (to is not null && waypoints.Count == 0 && Tracks.Any(t => (t.A == from.Id && t.B == to.Id) || (t.A == to.Id && t.B == from.Id)))
            return "Ces deux gares sont déjà reliées.";
        if (Career)
        {
            var cost = total * RailNetwork.CostPerMeter;
            var group = NetworkOf(from, LinkKind.Pipe);
            if (ColonyEconomy.Available(group, Resources.Materials) < cost)
                return $"Matériaux insuffisants : {cost / 1000.0:0.0} t requises.";
            ColonyEconomy.Take(group, Resources.Materials, cost);
        }

        // Nœuds : la gare de départ, les jalons, puis la gare d'arrivée ou l'aiguillage.
        var nodes = new List<(string Id, int Part, DVec3 At)> { (from.Id, partFrom, points[0]) };
        var jalons = Junctions.Count(j => j.Name.StartsWith("Jalon", StringComparison.Ordinal));
        foreach (var w in waypoints)
        {
            var j = new Junction($"aig-{Guid.NewGuid():N}", from.RefBody.Id, w, $"Jalon {++jalons}");
            Junctions.Add(j);
            nodes.Add((j.Id, -1, w));
        }
        if (to is not null)
            nodes.Add((to.Id, partTo, points[^1]));
        else
        {
            var junction = SplitAt(onTrack!.Value.Track, onTrack.Value.S, $"Aiguillage {Junctions.Count(j => j.Name.StartsWith("Aiguillage", StringComparison.Ordinal)) + 1}");
            nodes.Add((junction.Id, -1, junction.Position));
        }
        for (var i = 0; i + 1 < nodes.Count; i++)
            Tracks.Add(new Track(Guid.NewGuid().ToString("N"), from.RefBody.Id, nodes[i].Id, nodes[i].Part, nodes[i].At,
                nodes[i + 1].Id, nodes[i + 1].Part, nodes[i + 1].At));
        var end = to?.Name ?? NodeName(nodes[^1].Id);
        Log(waypoints.Count > 0
            ? $"Voie posée : {from.Name} - {end} par {waypoints.Count} jalon{(waypoints.Count > 1 ? "s" : "")} ({Distance(total)})"
            : to is not null ? $"Voie posée : {from.Name} - {end} ({Distance(total)})" : $"{end} posé : embranchement vers {from.Name} ({Distance(total)})");
        return "";
    }

    /// <summary>Écart entre la voie principale et la voie d'évitement (m, d'axe en axe).</summary>
    public const double LoopSpacing = 4.5;

    /// <summary>
    /// Voie d'évitement centrée sur l'abscisse <paramref name="s"/> : deux aiguillages à
    /// ±<paramref name="length"/>/2, la voie principale entre eux et une voie parallèle décalée
    /// sur le côté ; deux trains s'y croisent. Renvoie "" ou la raison du refus.
    /// </summary>
    public string AddPassingLoop(Track track, double s, double length)
    {
        length = Math.Clamp(length, 120.0, 2_000.0);
        var (s1, s2) = (s - length * 0.5, s + length * 0.5);
        if (!Tracks.Contains(track))
            return "Voie introuvable.";
        if (s1 < 40.0 || s2 > track.Length - 40.0)
            return $"Pas la place : il faut {length:0} m de voie et 40 m de marge à chaque bout (voie de {track.Length:0} m).";
        var cost = length * RailNetwork.CostPerMeter;
        if (Career)
        {
            var group = ConstructionSupply();
            if (ColonyEconomy.Available(group, Resources.Materials) < cost)
                return $"Matériaux insuffisants : {cost / 1000.0:0.0} t requises.";
            ColonyEconomy.Take(group, Resources.Materials, cost);
        }
        var (p1, p2) = (TrackPoint(track, s1), TrackPoint(track, s2));
        var number = Junctions.Count(j => j.Name.StartsWith("Évitement", StringComparison.Ordinal)) / 2 + 1;
        var j1 = new Junction($"aig-{Guid.NewGuid():N}", track.Body, p1, $"Évitement {number} (entrée {NodeName(track.A)})");
        var j2 = new Junction($"aig-{Guid.NewGuid():N}", track.Body, p2, $"Évitement {number} (entrée {NodeName(track.B)})");
        var first = track with { B = j1.Id, PartB = -1, EndB = p1 };
        var main = new Track(Guid.NewGuid().ToString("N"), track.Body, j1.Id, -1, p1, j2.Id, -1, p2);
        var loop = main with { Id = Guid.NewGuid().ToString("N"), Offset = LoopSpacing };
        var last = new Track(Guid.NewGuid().ToString("N"), track.Body, j2.Id, -1, p2, track.B, track.PartB, track.EndB);
        Tracks[Tracks.IndexOf(track)] = first;
        Tracks.AddRange([main, loop, last]);
        Junctions.AddRange([j1, j2]);
        var (l1, lm) = (first.Length, main.Length);
        foreach (var state in Trains.Values.Where(x => x.Track == track.Id))
        {
            if (state.S > l1 + lm)
                (state.Track, state.S) = (last.Id, state.S - l1 - lm);
            else if (state.S > l1)
                (state.Track, state.S) = (main.Id, state.S - l1);
        }
        foreach (var state in Trains.Values)
            state.Route.Clear();
        Log($"Voie d'évitement {number} posée ({length:0} m)");
        var longest = Trains.Keys.Select(VesselById).OfType<Vessel>().Select(t => 2.0 * HalfLength(t)).DefaultIfEmpty(0.0).Max();
        if (longest + 20.0 > length)
            Log($"Attention : évitement de {length:0} m plus court qu'un train de {longest:0} m ; ce train n'y attendra pas");
        return "";
    }

    /// <summary>
    /// Voie libre parallèle à <paramref name="track"/> (voie d'évitement ou principale) en y entrant
    /// par <paramref name="node"/>, assez longue pour le train ; sinon null.
    /// </summary>
    public Track? FreeParallel(Track track, string node, Vessel v) =>
        Tracks.FirstOrDefault(t => t.Parallel(track) && !Blocked(t.Id, node, v) && t.Length >= 2.0 * HalfLength(v) + 20.0);

    /// <summary>Voies qui partent d'un nœud.</summary>
    public List<Track> TracksAt(string node) => [.. Tracks.Where(t => t.A == node || t.B == node)];

    /// <summary>Direction de la voie en partant du nœud <paramref name="node"/> (repère du corps).</summary>
    private DVec3 Leaving(Track t, string node)
    {
        var fromA = t.A == node;
        var s0 = fromA ? 0.0 : t.Length;
        var s1 = fromA ? Math.Min(20.0, t.Length) : Math.Max(t.Length - 20.0, 0.0);
        return (TrackPoint(t, s1) - TrackPoint(t, s0)).Normalized();
    }

    /// <summary>
    /// Voie que prend un train arrivant au nœud par <paramref name="from"/> : celle où est réglé
    /// l'aiguillage, ou à défaut la plus droite ; null en bout de ligne (ou en gare).
    /// </summary>
    public Track? SwitchRoute(string node, Track from)
    {
        if (!IsJunction(node))
            return null;
        var others = TracksAt(node).Where(t => t.Id != from.Id).ToList();
        if (others.Count == 0)
            return null;
        if (SwitchSet.TryGetValue(node, out var set) && others.FirstOrDefault(t => t.Id == set) is { } chosen)
            return chosen;
        var arriving = -Leaving(from, node);
        return others.MaxBy(t => Leaving(t, node).Dot(arriving));
    }

    /// <summary>Bascule l'aiguillage sur la voie suivante (dans l'ordre des voies qui en partent).</summary>
    public void ToggleSwitch(string junction, Track? from = null)
    {
        var options = TracksAt(junction).Where(t => t.Id != from?.Id).ToList();
        if (options.Count == 0)
            return;
        var current = SwitchSet.TryGetValue(junction, out var set) ? options.FindIndex(t => t.Id == set) : -1;
        if (current < 0 && from is not null && SwitchRoute(junction, from) is { } shown)
            current = options.IndexOf(shown);
        SwitchSet[junction] = options[(current + 1) % options.Count].Id;
    }

    /// <summary>Prochain aiguillage dans le sens de marche du train (sens de son avant à l'arrêt).</summary>
    public (string Junction, Track? Route)? NextSwitch(Vessel v)
    {
        if (!Trains.TryGetValue(v.Id, out var s) || TrackById(s.Track) is not { } t)
            return null;
        var motion = Math.Abs(s.Speed) > 0.01 ? Math.Sign(s.Speed) : s.Facing;
        var node = motion > 0 ? t.B : t.A;
        return IsJunction(node) ? (node, SwitchRoute(node, t)) : null;
    }

    /// <summary>Demi-longueur du train (m).</summary>
    private static double HalfLength(Vessel v) => Margin(v) - 8.0;

    /// <summary>Place libre devant le train sur sa voie, jusqu'à 10 m de l'arrière du train qui précède.</summary>
    private double GapAhead(Vessel v, TrainState s, int motion)
    {
        var gap = double.PositiveInfinity;
        foreach (var (id, other) in Trains)
        {
            if (id == v.Id || other.Track != s.Track || VesselById(id) is not { } o)
                continue;
            var d = (other.S - s.S) * motion;
            if (d > 0.0)
                gap = Math.Min(gap, d - HalfLength(v) - HalfLength(o) - 10.0);
        }
        return gap;
    }

    /// <summary>
    /// Autorisation de mouvement (m) dans le sens <paramref name="motion"/> : jusqu'au bout de la
    /// voie suivante si son canton est libre, sinon jusqu'au signal (le train s'arrête la tête à
    /// 8 m du nœud) ; jamais plus près que 10 m du train qui précède.
    /// </summary>
    private (double Authority, Track? Next, bool Red) Authority(Vessel v, TrainState s, Track track, int motion, Track? next)
    {
        var margin = Margin(v);
        var toNode = motion > 0 ? track.Length - s.S : s.S;
        var node = motion > 0 ? track.B : track.A;
        var red = next is not null && Blocked(next.Id, node, v);
        var authority = next is not null && !red ? toNode + next.Length - margin : toNode - margin;
        return (Math.Min(authority, GapAhead(v, s, motion)), red ? null : next, red);
    }

    /// <summary>
    /// Avance le train de <paramref name="speed"/> (m/s, ≥ 0) dans le sens <paramref name="motion"/>
    /// pendant <paramref name="h"/> s sans dépasser l'autorisation ; passe sur la voie suivante au
    /// nœud. Renvoie vrai si le train a pris une nouvelle voie.
    /// </summary>
    private bool Move(Vessel v, TrainState s, Track track, int motion, double speed, double h, double authority, Track? next)
    {
        var move = Math.Min(speed * h, Math.Max(authority, 0.0));
        s.S += move * motion;
        var stopped = authority - move <= 0.05;
        s.Speed = stopped ? 0.0 : speed * motion;
        var overshoot = motion > 0 ? s.S - track.Length : -s.S;
        if (overshoot <= 0.0 || next is null)
        {
            s.S = Math.Clamp(s.S, 0.0, track.Length);
            return false;
        }
        // Au nœud : sur la voie suivante, dans le même sens de marche par rapport au train.
        var node = motion > 0 ? track.B : track.A;
        var enter = next.A == node ? 1 : -1;
        var forward = motion == s.Facing;
        s.Track = next.Id;
        s.S = enter > 0 ? overshoot : next.Length - overshoot;
        s.Facing = forward ? enter : -enter;
        s.Speed = stopped ? 0.0 : speed * enter;
        return true;
    }

    /// <summary>Un pas de conduite : navette automatique ou commandes du conducteur, sous la protection des signaux.</summary>
    private void Drive(Vessel v, TrainState s, TrainModule loco, double h)
    {
        var track = TrackById(s.Track)!;
        if (s.Auto)
            DriveAuto(v, s, loco, track, h);
        else
            DriveManual(v, s, loco, track, h);
    }

    private void DriveManual(Vessel v, TrainState s, TrainModule loco, Track track, double h)
    {
        var input = v == Vessel && !Paused ? Math.Clamp(v.DriveInput, -1.0, 1.0) : 0.0;
        var speed = s.Speed;
        var brake = TrainBraking(v, loco);
        if (v.Brakes || v != Vessel)
            speed = Toward(speed, 0.0, brake * h);
        else if (Math.Abs(input) < 1e-3)
            speed = Toward(speed, 0.0, 0.02 * h); // roulement
        else
            speed = Math.Clamp(speed + input * TrainAccel(v, loco) * s.Facing * h, -loco.MaxSpeed, loco.MaxSpeed);
        var motion = Math.Sign(speed);
        if (motion == 0)
        {
            s.Speed = 0.0;
            s.State = StationAt(v) is { } st ? $"à quai : {st.Name}" : "à l'arrêt";
            return;
        }
        var node = motion > 0 ? track.B : track.A;
        var (authority, next, red) = Authority(v, s, track, motion, SwitchRoute(node, track));
        var vabs = Math.Abs(speed);
        var protect = authority <= vabs * vabs / (2.0 * brake) + 0.5;
        if (protect)
            vabs = Math.Max(vabs - brake * h, Math.Min(1.0, Math.Max(authority, 0.0))); // freinage automatique
        Move(v, s, track, motion, vabs, h, authority, next);
        s.State = red ? $"signal fermé : {NodeName(node)}, voie suivante occupée"
            : protect && Math.Abs(s.Speed) < 0.05 ? (StationAt(v) is { } here ? $"à quai : {here.Name}" : "arrêt au signal")
            : $"{Math.Abs(s.Speed) * 3.6:0} km/h";
    }

    private void DriveAuto(Vessel v, TrainState s, TrainModule loco, Track track, double h)
    {
        if (s.Stops.Count < 2)
        {
            s.State = "navette : choisis au moins deux gares";
            s.Speed = 0.0;
            return;
        }
        if (s.Dwell > 0.0)
        {
            s.Dwell -= h;
            return;
        }
        s.NextStop %= s.Stops.Count;
        var stop = s.Stops[s.NextStop];

        // À quai : arrêt de la navette (échange), puis itinéraire vers la gare suivante.
        if (Math.Abs(s.Speed) < 1e-3 && StationAt(v) is { } station)
        {
            if (stop == station.Id)
            {
                var rule = s.Rules.GetValueOrDefault(station.Id);
                if (!s.Arrived)
                {
                    // Arrivée : échange, temps d'arrêt.
                    var summary = Exchange(v, station, out var moved, rule);
                    (s.Trips, s.Moved) = (s.Trips + 1, s.Moved + moved);
                    if (moved >= 500.0)
                        Log($"{v.Name} - {summary}");
                    // Passagers : descente (tous) ou montée (autant que de places, la gare garde un colon).
                    var mode = s.Passengers.GetValueOrDefault(station.Id);
                    var people = mode == Alighting ? MoveCrew(v, station, int.MaxValue)
                        : mode == Boarding ? MoveCrew(station, v, int.MaxValue, keepOne: true) : 0;
                    if (people > 0)
                        Log($"{v.Name} - {station.Name} : {people} passager{(people > 1 ? "s" : "")} {(mode == Alighting ? "descendu" : "monté")}{(people > 1 ? "s" : "")}");
                    (s.Arrived, s.ArrivedAt, s.Dwell) = (true, System.Ut, DwellTime);
                    s.State = $"à quai : {station.Name}";
                    return;
                }
                var loaded = StationRoles(station, rule).Load;
                if (s.WaitFull && loaded.Count > 0 && LoadFraction(v, loaded) < 0.9 && System.Ut - s.ArrivedAt < 7200.0)
                {
                    // Attendre le plein : on recharge ce qui a été produit entre-temps.
                    Exchange(v, station, out _, rule);
                    s.Dwell = 60.0;
                    s.State = $"à quai : {station.Name}, attend le plein ({LoadFraction(v, loaded) * 100.0:0} %)";
                    return;
                }
                if (s.Interval > 0.0 && s.NextStop == 0 && System.Ut < s.LastDeparture + s.Interval * 60.0)
                {
                    var wait = s.LastDeparture + s.Interval * 60.0 - System.Ut;
                    s.Dwell = Math.Min(60.0, wait);
                    s.State = $"à quai : {station.Name}, départ dans {wait / 60.0:0} min";
                    return;
                }
                if (s.NextStop == 0)
                    s.LastDeparture = System.Ut;
                s.Arrived = false;
                s.NextStop = (s.NextStop + 1) % s.Stops.Count;
                s.Route.Clear();
                stop = s.Stops[s.NextStop];
                if (stop == station.Id)
                    return;
            }
            var leaving = s.Facing > 0 ? track.A == station.Id : track.B == station.Id;
            if (s.Route.Count == 0 || !leaving)
            {
                var path = RailNetwork.Path(Tracks, station.Id, stop);
                if (path is null || path.Count == 0)
                {
                    s.State = $"pas de voie vers {NodeName(stop)}";
                    return;
                }
                if (Blocked(path[0].Id, station.Id, v) && FreeParallel(path[0], station.Id, v) is { } freeStart)
                    path[0] = freeStart;
                if (path[0].Id != track.Id || !leaving)
                {
                    if (Blocked(path[0].Id, station.Id, v))
                    {
                        s.State = $"signal fermé en gare : voie vers {NodeName(path[0].Other(station.Id))} occupée";
                        return;
                    }
                    TakeTrack(v, path[0]); // demi-tour ou changement de voie à quai
                    track = path[0];
                }
                s.Route = [.. path.Skip(1).Select(t => t.Id)];
            }
        }

        // En ligne : vitesse de pointe, freinage pour s'arrêter au signal ou au bout de l'itinéraire.
        var next = s.Route.Count > 0 ? TrackById(s.Route[0]) : null;
        var ahead = s.Facing > 0 ? track.B : track.A;
        if (next is not null && Blocked(next.Id, ahead, v) && FreeParallel(next, ahead, v) is { } free)
        {
            next = free; // voie d'évitement libre : l'aiguillage y envoie le train
            s.Route[0] = free.Id;
        }
        var (authority, allowed, red) = Authority(v, s, track, s.Facing, next);
        var speed = Math.Abs(s.Speed);
        var braking = TrainBraking(v, loco);
        speed = authority <= speed * speed / (2.0 * braking) + 0.5
            ? Math.Max(speed - braking * h, Math.Min(1.0, Math.Max(authority, 0.0)))
            : Math.Min(speed + TrainAccel(v, loco) * h, loco.MaxSpeed);
        if (Move(v, s, track, s.Facing, speed, h, authority, allowed))
            s.Route.RemoveAt(0);
        DetectDeadlock(v, s, red && Math.Abs(s.Speed) < 0.05 ? next : null, h);
        s.State = red && Math.Abs(s.Speed) < 0.05
            ? $"signal fermé : {NodeName(s.Facing > 0 ? track.B : track.A)}, voie suivante occupée"
            : $"vers {NodeName(stop)} : {Math.Abs(s.Speed) * 3.6:0} km/h";
    }

    /// <summary>Accélération du train (m/s²) : effort de traction sur sa masse, au plus celle de la locomotive.</summary>
    public static double TrainAccel(Vessel v, TrainModule loco) => Math.Min(loco.Acceleration, loco.Force / Math.Max(v.Mass, 1.0));

    /// <summary>Décélération de freinage du train (m/s²) : effort de freinage sur sa masse, au plus 1 m/s².</summary>
    public static double TrainBraking(Vessel v, TrainModule loco) => Math.Min(TrainBrake, loco.BrakeForce / Math.Max(v.Mass, 1.0));

    private static double Toward(double x, double target, double step) =>
        x > target ? Math.Max(x - step, target) : Math.Min(x + step, target);

    /// <summary>
    /// Voie sous le rayon de la souris (<paramref name="camPos"/> absolu, <paramref name="ray"/>
    /// unitaire, repère inertiel) : voie, abscisse du point visé et distance le long du rayon ;
    /// null si aucune voie ne passe à moins de 4 m du rayon (plus loin, l'écart toléré grandit).
    /// </summary>
    public (Track Track, double S, double Distance)? PickTrack(DVec3 camPos, DVec3 ray)
    {
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, System.Ut);
        var bodyAbs = System.AbsolutePosition(body, System.Ut);
        (Track, double, double)? best = null;
        var bestMiss = double.MaxValue;
        foreach (var t in Tracks.Where(t => t.Body == body.Id))
        {
            var length = t.Length;
            for (var s = 0.0; s <= length; s += 5.0)
            {
                var at = bodyAbs + frame.ToInertial(TrackPoint(t, s)) - camPos;
                var along = at.Dot(ray);
                if (along <= 0.0 || along > 5_000.0)
                    continue;
                var miss = (at - ray * along).Length();
                if (miss < Math.Max(4.0, along * 0.01) && miss < bestMiss)
                    (best, bestMiss) = ((t, s, along), miss);
            }
        }
        return best;
    }

    /// <summary>Temps d'attente au signal par train (s), et interblocages déjà signalés.</summary>
    private readonly Dictionary<string, double> _waiting = [];
    private readonly HashSet<(string, string)> _deadlocks = [];

    /// <summary>
    /// Interblocage : deux trains arrêtés depuis plus de 2 min devant la voie de l'autre. Signalé
    /// une fois au journal (et dans l'état du train), avec le remède : une voie d'évitement.
    /// </summary>
    private void DetectDeadlock(Vessel v, TrainState s, Track? waitingFor, double h)
    {
        if (waitingFor is null)
        {
            _waiting.Remove(v.Id);
            return;
        }
        var waited = _waiting[v.Id] = _waiting.GetValueOrDefault(v.Id) + h;
        if (waited < 120.0)
            return;
        foreach (var (id, other) in Trains)
        {
            if (id == v.Id || other.Track != waitingFor.Id || _waiting.GetValueOrDefault(id) < 120.0 || other.Route.Count == 0 || other.Route[0] != s.Track)
                continue;
            s.State = $"interblocage avec {VesselById(id)?.Name ?? "?"} : ajoute une voie d'évitement";
            var key = string.CompareOrdinal(v.Id, id) < 0 ? (v.Id, id) : (id, v.Id);
            if (_deadlocks.Add(key))
                Log($"Interblocage : {v.Name} et {VesselById(id)?.Name} s'attendent ; pose une voie d'évitement entre eux");
        }
    }
}
