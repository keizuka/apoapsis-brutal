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
        TrainsOn(trackId).Any(kv => kv.Key != except?.Id);

    /// <summary>Trains par voie pendant la marche des trains (tenu à jour à chaque changement de voie), sinon null.</summary>
    private Dictionary<string, List<KeyValuePair<string, TrainState>>>? _byTrack;

    /// <summary>Trains sur une voie (index pendant la marche, sinon parcours de tous les trains).</summary>
    private IEnumerable<KeyValuePair<string, TrainState>> TrainsOn(string trackId) =>
        _byTrack is { } index ? index.GetValueOrDefault(trackId) ?? [] : Trains.Where(kv => kv.Value.Track == trackId);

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
        // Une voie qui finit en gare (terminus, quai) n'admet qu'un train : celui qui y arrive fera demi-tour.
        var exit = fromA ? t.B : t.A;
        var single = !IsJunction(exit);
        foreach (var (id, other) in TrainsOn(trackId))
        {
            if (id == except?.Id || other.Track != trackId || VesselById(id) is not { } o)
                continue;
            var motion = Math.Abs(other.Speed) > 0.01 ? Math.Sign(other.Speed) : other.Facing;
            var away = fromA ? motion > 0 : motion < 0;
            var rear = (fromA ? other.S : t.Length - other.S) - HalfLength(o);
            if (single || !away || rear < FollowSpacing)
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
        // Voie courbe : chaque moitié garde la direction de la voie au point de coupure.
        var cut = track.Curved ? TangentAt(track, s) : DVec3.Zero;
        var first = track with { B = junction.Id, PartB = -1, EndB = at, TanB = cut };
        var rest = new Track(Guid.NewGuid().ToString("N"), track.Body, junction.Id, -1, at, track.B, track.PartB, track.EndB, track.Offset,
            TanA: cut, TanB: track.TanB, Graded: track.Graded, Electrified: track.Electrified, HighSpeed: track.HighSpeed);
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
    public string LayTrackVia(Vessel from, IReadOnlyList<DVec3> waypoints, Vessel? to, (Track Track, double S)? onTrack, bool graded = true,
        bool highSpeed = false)
    {
        if (StationPart(from) is not { } partFrom)
            return "Il faut une gare au départ.";
        if (!Researched("rail"))
            return "Il faut d'abord la recherche « Chemin de fer » (fenêtre Recherche).";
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
        // Aux gares, la voie aboutit au bout du quai, côté voie de la dalle.
        var last = to is not null ? PartOnBody(to, partTo) : TrackPoint(onTrack!.Value.Track, onTrack.Value.S);
        var points = new List<DVec3> { PlatformEnd(from, partFrom, waypoints.Count > 0 ? waypoints[0] : last) };
        points.AddRange(waypoints);
        points.Add(to is not null ? PlatformEnd(to, partTo, waypoints.Count > 0 ? waypoints[^1] : PartOnBody(from, partFrom)) : last);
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
        if (PaysColonies)
        {
            var cost = total * RailNetwork.CostPerMeter * (highSpeed ? HighSpeedCostFactor : 1.0);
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
        var branchTangent = onTrack is { } joint ? TangentAt(joint.Track, joint.S) : DVec3.Zero;
        if (to is not null)
            nodes.Add((to.Id, partTo, points[^1]));
        else
        {
            var junction = SplitAt(onTrack!.Value.Track, onTrack.Value.S, $"Aiguillage {Junctions.Count(j => j.Name.StartsWith("Aiguillage", StringComparison.Ordinal)) + 1}");
            nodes.Add((junction.Id, -1, junction.Position));
        }
        // Sens de marche en chaque nœud (de la gare de départ vers l'arrivée) : dans l'axe du quai aux
        // gares, lissé aux jalons (virage qui passe par eux), le long de la voie existante à l'aiguillage.
        var heading = RouteHeadings([.. nodes.Select(n => n.At)], StationAxis(from, partFrom),
            to is not null ? StationAxis(to, partTo) : TrackCurve.Horizontal(nodes[^1].At, branchTangent));
        for (var i = 0; i + 1 < nodes.Count; i++)
        {
            // Bout de ligne à une gare à plusieurs quais (au départ, à l'arrivée ou les deux) : aiguillage
            // d'entrée dans l'axe des quais et voies à quai parallèles ; la ligne part de l'aiguillage.
            var (n0, n1) = (nodes[i], nodes[i + 1]);
            var segment = Arc(n0.At, n1.At);
            var (a, aPart, aAt, aTan) = (n0.Id, n0.Part, n0.At, Oriented(heading[i], n0.At, n1.At));
            var (b, bPart, bAt, bTan) = (n1.Id, n1.Part, n1.At, Oriented(heading[i + 1], n0.At, n1.At));
            foreach (var (station, part, toward, atStart) in new[] { (i == 0 ? from : null, n0.Part, n1.At, true),
                         (i + 1 == nodes.Count - 1 ? to : null, n1.Part, n0.At, false) })
            {
                if (station is null || Platforms(station) <= 1 || segment <= 300.0)
                    continue;
                var (entry, outward) = StationThroat(station, part, toward);
                Junctions.Add(entry);
                for (var q = 0; q < Platforms(station); q++)
                    Tracks.Add(new Track(Guid.NewGuid().ToString("N"), from.RefBody.Id, entry.Id, -1, entry.Position, station.Id, part,
                        PlatformEnd(station, part, toward, q), TanA: -outward, TanB: -outward, Platform: q));
                if (atStart)
                    (a, aPart, aAt, aTan) = (entry.Id, -1, entry.Position, outward);
                else
                    (b, bPart, bAt, bTan) = (entry.Id, -1, entry.Position, -outward);
            }
            // Voies à quai et gorges : ligne normale (on y roule au pas) ; la ligne elle-même selon sa classe.
            var curve = new Track(Guid.NewGuid().ToString("N"), from.RefBody.Id, a, aPart, aAt, b, bPart, bAt, TanA: aTan, TanB: bTan, Graded: graded,
                HighSpeed: highSpeed);
            Tracks.Add(curve);
            if (TrackCurve.Of(curve).MinRadius < TightRadius)
                Log($"Virage serré ({TrackCurve.Of(curve).MinRadius:0} m de rayon) vers {NodeName(n1.Id)} : les trains y ralentissent ; un jalon l'adoucit.");
        }
        var end = to?.Name ?? NodeName(nodes[^1].Id);
        Log(waypoints.Count > 0
            ? $"{(highSpeed ? "Ligne à grande vitesse" : "Voie")} posée : {from.Name} - {end} par {waypoints.Count} jalon{(waypoints.Count > 1 ? "s" : "")} ({Distance(total)})"
            : to is not null ? $"Voie posée : {from.Name} - {end} ({Distance(total)})" : $"{end} posé : embranchement vers {from.Name} ({Distance(total)})");
        return "";
    }

    /// <summary>Distance de la gorge d'entrée d'une gare à plusieurs quais au bout du quai côté ligne (m).</summary>
    public const double ThroatDistance = 140.0;

    /// <summary>
    /// Gorge d'entrée d'une gare à plusieurs quais (aiguillage pas encore ajouté au réseau) : dans
    /// l'axe du faisceau des quais, à <see cref="ThroatDistance"/> du quai du côté de <paramref name="toward"/>.
    /// Renvoie aussi le sens de la gare vers la ligne.
    /// </summary>
    private (Junction Entry, DVec3 Outward) StationThroat(Vessel station, int part, DVec3 toward, string? id = null)
    {
        var (center, axis, side, length, width) = StationFrame(station, part);
        var outward = Oriented(axis, center, toward);
        var middle = width * 0.5 + PlatformTrack + (Platforms(station) - 1) * 0.5 * LoopSpacing;
        var at = center + outward * (length * 0.5 + ThroatDistance) + side * middle;
        return (new Junction(id ?? $"aig-{Guid.NewGuid():N}", station.RefBody.Id, at.Normalized() * center.Length(), $"Entrée de {station.Name}"), outward);
    }

    /// <summary>Rayon (m) sous lequel un virage est signalé au journal (les trains y passent à moins de 20 km/h).</summary>
    public const double TightRadius = 30.0;

    /// <summary>
    /// Sens de marche en chaque point d'un tracé (du premier au dernier) : l'axe donné aux deux bouts
    /// (quai d'une gare, voie existante ; nul : vers le point voisin), la direction du précédent au
    /// suivant ailleurs (le virage passe en douceur par les jalons).
    /// </summary>
    private static DVec3[] RouteHeadings(IReadOnlyList<DVec3> at, DVec3 startAxis, DVec3 endAxis)
    {
        var heading = new DVec3[at.Count];
        for (var i = 0; i < at.Count; i++)
        {
            var travel = TrackCurve.Horizontal(at[i], at[Math.Min(i + 1, at.Count - 1)] - at[Math.Max(i - 1, 0)]);
            var dir = i == 0 && startAxis.LengthSquared() > 0.25 ? startAxis
                : i == at.Count - 1 && endAxis.LengthSquared() > 0.25 ? endAxis
                : travel;
            heading[i] = dir.Dot(travel) < 0.0 ? -dir : dir;
        }
        return heading;
    }

    /// <summary>
    /// Tracé prévu d'une voie (aperçu de pose, rien n'est construit) : de la gare de départ par les jalons
    /// jusqu'à <paramref name="end"/> (gare <paramref name="to"/>, point d'une voie, ou sol), en courbes.
    /// </summary>
    public List<Track> PlanRoute(Vessel from, IReadOnlyList<DVec3> waypoints, Vessel? to, DVec3 end, (Track Track, double S)? onTrack, bool graded = true,
        bool highSpeed = false)
    {
        if (StationPart(from) is not { } partFrom)
            return [];
        if (to is not null && StationPart(to) is { } toPart)
            end = PlatformEnd(to, toPart, waypoints.Count > 0 ? waypoints[^1] : PartOnBody(from, partFrom));
        List<DVec3> at = [PlatformEnd(from, partFrom, waypoints.Count > 0 ? waypoints[0] : end), .. waypoints, end];
        var endAxis = to is not null && StationPart(to) is { } partTo ? StationAxis(to, partTo)
            : onTrack is { } o ? TangentAt(o.Track, o.S) : DVec3.Zero;
        var heading = RouteHeadings(at, StationAxis(from, partFrom), endAxis);
        var route = new List<Track>();
        for (var i = 0; i + 1 < at.Count; i++)
            if ((at[i + 1] - at[i]).Length() > 1.0)
                route.Add(new Track($"apercu-{i}", from.RefBody.Id, i == 0 ? "" : $"aig-apercu-{i}", -1, at[i], i + 2 == at.Count ? "" : $"aig-apercu-{i + 1}", -1, at[i + 1],
                    TanA: Oriented(heading[i], at[i], at[i + 1]), TanB: Oriented(heading[i + 1], at[i], at[i + 1]), Graded: graded,
                    HighSpeed: highSpeed));
        return route;
    }

    /// <summary><paramref name="tangent"/> dans le sens de <paramref name="from"/> vers <paramref name="to"/>.</summary>
    internal static DVec3 Oriented(DVec3 tangent, DVec3 from, DVec3 to) => tangent.Dot(to - from) < 0.0 ? -tangent : tangent;

    /// <summary>Tangente horizontale de la voie à l'abscisse <paramref name="s"/> (sens A → B).</summary>
    public DVec3 TangentAt(Track t, double s)
    {
        if (t.Curved)
            return TrackCurve.Of(t).At(s).Tangent;
        var at = TrackPoint(t, s);
        return TrackCurve.Horizontal(at, TrackPoint(t, Math.Min(s + 1.0, t.Length)) - TrackPoint(t, Math.Max(s - 1.0, 0.0)));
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
        if (PaysColonies)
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
        // Voie courbe : les morceaux gardent la direction de la voie aux deux aiguillages.
        var (t1, t2) = track.Curved ? (TangentAt(track, s1), TangentAt(track, s2)) : (DVec3.Zero, DVec3.Zero);
        var first = track with { B = j1.Id, PartB = -1, EndB = p1, TanB = t1 };
        var main = new Track(Guid.NewGuid().ToString("N"), track.Body, j1.Id, -1, p1, j2.Id, -1, p2, TanA: t1, TanB: t2, Graded: track.Graded, Electrified: track.Electrified, HighSpeed: track.HighSpeed);
        var loop = main with { Id = Guid.NewGuid().ToString("N"), Offset = LoopSpacing };
        var last = new Track(Guid.NewGuid().ToString("N"), track.Body, j2.Id, -1, p2, track.B, track.PartB, track.EndB, TanA: t2, TanB: track.TanB,
            Graded: track.Graded, Electrified: track.Electrified, HighSpeed: track.HighSpeed);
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
        Tracks.FirstOrDefault(t => t.Parallel(track) && !Blocked(t.Id, node, v) && !Reserved(t.Id, v) && t.Length >= 2.0 * HalfLength(v) + 20.0);

    /// <summary>
    /// Quai réservé : la voie est la prochaine (ou la dernière) de l'itinéraire d'un autre train qui
    /// arrive ; deux trains n'y visent plus le même quai libre en même temps.
    /// </summary>
    public bool Reserved(string trackId, Vessel v) =>
        Trains.Any(kv => kv.Key != v.Id && kv.Value.Track != trackId && kv.Value.Route.Count > 0
                         && (kv.Value.Route[0] == trackId || kv.Value.Route[^1] == trackId));

    /// <summary>Voies qui partent d'un nœud.</summary>
    public List<Track> TracksAt(string node) => [.. Tracks.Where(t => t.A == node || t.B == node)];

    /// <summary>
    /// Où mène la voie <paramref name="t"/> en partant de <paramref name="from"/> : en suivant les jalons (nœuds
    /// où ne se touchent que deux voies), la gare ou le vrai aiguillage du bout, la longueur et le nombre de jalons.
    /// </summary>
    public (string Node, double Length, int Jalons) LineEnd(Track t, string from)
    {
        var (node, length, jalons) = (t.Other(from), t.Length, 0);
        var seen = new HashSet<string> { t.Id };
        while (IsJunction(node) && TracksAt(node) is { Count: 2 } two && two.FirstOrDefault(x => seen.Add(x.Id)) is { } next)
        {
            (node, length, jalons) = (next.Other(node), length + next.Length, jalons + 1);
        }
        return (node, length, jalons);
    }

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
        var camBody = frame.ToBody(camPos - bodyAbs);
        var rayBody = frame.ToBody(ray);
        double Miss(DVec3 p, out double along)
        {
            var d = p - camBody;
            along = d.Dot(rayBody);
            return along <= 0.0 ? double.MaxValue : (d - rayBody * along).Length();
        }
        (Track, double, double)? best = null;
        var bestMiss = double.MaxValue;
        foreach (var t in Tracks.Where(t => t.Body == body.Id))
        {
            // Grossier : l'arc sans le relief, tous les 40 m, tolérance large (le relief décale de quelques dizaines de mètres).
            var length = t.Length;
            var (a, b) = (t.EndA.Normalized(), t.EndB.Normalized());
            var radius = (t.EndA.Length() + t.EndB.Length()) * 0.5;
            var angle = Math.Acos(Math.Clamp(a.Dot(b), -1.0, 1.0));
            var (coarse, coarseMiss) = (-1.0, double.MaxValue);
            for (var s = 0.0; s <= length; s += 40.0)
            {
                var f = s / Math.Max(length, 1e-6);
                var dir = angle < 1e-9 ? a : ((a * Math.Sin((1.0 - f) * angle) + b * Math.Sin(f * angle)) / Math.Sin(angle)).Normalized();
                var miss = Miss(dir * radius, out var along);
                if (along > 5_000.0 || miss > 150.0 + along * 0.05)
                    continue;
                if (miss < coarseMiss)
                    (coarse, coarseMiss) = (s, miss);
            }
            if (coarse < 0.0)
                continue;
            // Fin : avec le relief, tous les 2 m autour du meilleur point grossier.
            for (var s = Math.Max(0.0, coarse - 80.0); s <= Math.Min(length, coarse + 80.0); s += 2.0)
            {
                var miss = Miss(TrackPoint(t, s), out var along);
                if (along <= 0.0 || along > 5_000.0)
                    continue;
                if (miss < Math.Max(4.0, along * 0.01) && miss < bestMiss)
                    (best, bestMiss) = ((t, s, along), miss);
            }
        }
        return best;
    }


    /// <summary>
    /// Déplace un jalon ou un aiguillage (pas une gare) au point du sol <paramref name="ground"/> ;
    /// les voies qui y arrivent suivent. Refusé si un train y roule ou si un tronçon devient trop court ou trop long.
    /// </summary>
    public string MoveJunction(string junctionId, DVec3 ground)
    {
        if (Junctions.FirstOrDefault(j => j.Id == junctionId) is not { } junction)
            return "Seuls les jalons et les aiguillages se déplacent.";
        var touching = TracksAt(junctionId);
        if (touching.Any(t => Occupied(t.Id)))
            return "Un train est sur une voie qui y arrive : déplace-le d'abord.";
        var at = ground.Normalized() * junction.Position.Length();
        foreach (var t in touching)
        {
            var other = t.A == junctionId ? t.EndB : t.EndA;
            var d = Math.Acos(Math.Clamp(at.Normalized().Dot(other.Normalized()), -1.0, 1.0)) * at.Length();
            if (d < 15.0 || d > RailNetwork.MaxLength)
                return $"Le tronçon vers {NodeName(t.Other(junctionId))} ferait {d:0} m.";
        }
        Junctions[Junctions.IndexOf(junction)] = junction with { Position = at };
        // Jalon entre deux voies courbes : le virage repasse en douceur par sa nouvelle place.
        var through = touching.Count == 2 && touching.All(t => t.Curved)
            ? TrackCurve.Horizontal(at, (touching[1].A == junctionId ? touching[1].EndB : touching[1].EndA)
                                        - (touching[0].A == junctionId ? touching[0].EndB : touching[0].EndA))
            : DVec3.Zero;
        foreach (var t in touching)
        {
            var moved = t.A == junctionId ? t with { EndA = at } : t with { EndB = at };
            if (through.LengthSquared() > 0.25)
            {
                var other = t.A == junctionId ? t.EndB : t.EndA;
                var along = t.A == junctionId ? Oriented(through, at, other) : Oriented(through, other, at);
                moved = t.A == junctionId ? moved with { TanA = along } : moved with { TanB = along };
            }
            Tracks[Tracks.IndexOf(t)] = moved;
        }
        Log($"{junction.Name} déplacé");
        return "";
    }
}
