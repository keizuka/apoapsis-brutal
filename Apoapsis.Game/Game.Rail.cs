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
    /// Embranchement : coupe la voie à l'abscisse <paramref name="s"/> par un aiguillage et pose
    /// une voie de l'aiguillage à la gare de <paramref name="station"/>. Renvoie "" ou la raison du refus.
    /// </summary>
    public string Branch(Vessel station, Track track, double s)
    {
        if (StationPart(station) is not { } part)
            return "Il faut une gare.";
        if (!Tracks.Contains(track) || s < 40.0 || s > track.Length - 40.0)
            return "Point d'embranchement hors de la voie.";
        var at = TrackPoint(track, s);
        var end = PartOnBody(station, part);
        var junction = new Junction($"aig-{Guid.NewGuid():N}", track.Body, at, $"Aiguillage {Junctions.Count + 1}");
        var branch = new Track(Guid.NewGuid().ToString("N"), track.Body, junction.Id, -1, at, station.Id, part, end);
        if (Career)
        {
            var cost = branch.Length * RailNetwork.CostPerMeter;
            var group = NetworkOf(station, LinkKind.Pipe);
            if (ColonyEconomy.Available(group, Resources.Materials) < cost)
                return $"Matériaux insuffisants : {cost / 1000.0:0.0} t requises.";
            ColonyEconomy.Take(group, Resources.Materials, cost);
        }

        // La voie coupée garde son identifiant jusqu'à l'aiguillage ; la suite en prend un nouveau.
        var first = track with { B = junction.Id, PartB = -1, EndB = at };
        var rest = new Track(Guid.NewGuid().ToString("N"), track.Body, junction.Id, -1, at, track.B, track.PartB, track.EndB);
        Tracks[Tracks.IndexOf(track)] = first;
        Tracks.Add(rest);
        Tracks.Add(branch);
        Junctions.Add(junction);
        var split = first.Length;
        foreach (var state in Trains.Values.Where(x => x.Track == track.Id && x.S > split))
            (state.Track, state.S) = (rest.Id, state.S - split);
        foreach (var state in Trains.Values)
            state.Route.Clear(); // les itinéraires se recalculent au prochain arrêt
        Log($"{junction.Name} posé : embranchement vers {station.Name} ({Distance(branch.Length)})");
        return "";
    }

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
        var red = next is not null && Occupied(next.Id, v);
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
        if (v.Brakes || v != Vessel)
            speed = Toward(speed, 0.0, TrainBrake * h);
        else if (Math.Abs(input) < 1e-3)
            speed = Toward(speed, 0.0, 0.02 * h); // roulement
        else
            speed = Math.Clamp(speed + input * loco.Acceleration * s.Facing * h, -loco.MaxSpeed, loco.MaxSpeed);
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
        var protect = authority <= vabs * vabs / (2.0 * TrainBrake) + 0.5;
        if (protect)
            vabs = Math.Max(vabs - TrainBrake * h, Math.Min(1.0, Math.Max(authority, 0.0))); // freinage automatique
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
                var summary = Exchange(v, station, out var moved);
                if (moved >= 500.0)
                    Log($"{v.Name} - {summary}");
                s.NextStop = (s.NextStop + 1) % s.Stops.Count;
                s.Dwell = DwellTime;
                s.Route.Clear();
                s.State = $"à quai : {station.Name}";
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
                if (path[0].Id != track.Id || !leaving)
                {
                    if (Occupied(path[0].Id, v))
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
        var (authority, allowed, red) = Authority(v, s, track, s.Facing, next);
        var speed = Math.Abs(s.Speed);
        speed = authority <= speed * speed / (2.0 * TrainBrake) + 0.5
            ? Math.Max(speed - TrainBrake * h, Math.Min(1.0, Math.Max(authority, 0.0)))
            : Math.Min(speed + loco.Acceleration * h, loco.MaxSpeed);
        if (Move(v, s, track, s.Facing, speed, h, authority, allowed))
            s.Route.RemoveAt(0);
        s.State = red && Math.Abs(s.Speed) < 0.05
            ? $"signal fermé : {NodeName(s.Facing > 0 ? track.B : track.A)}, voie suivante occupée"
            : $"vers {NodeName(stop)} : {Math.Abs(s.Speed) * 3.6:0} km/h";
    }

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
}
