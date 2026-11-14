using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Trains : voies de gare à gare posées sur le relief, trains qui les suivent sans physique
/// (position et attitude données par la voie), conduite à la main (Z / S, B) ou navette
/// automatique entre des gares, avec échange de chargement à chaque arrêt.
/// </summary>
public sealed partial class Game
{
    /// <summary>État d'un train sur la voie.</summary>
    public sealed class TrainState
    {
        /// <summary>Voie courante et abscisse du centre du train depuis le bout A (m).</summary>
        public string Track = "";
        public double S;
        /// <summary>Vitesse le long de la voie (m/s), positive vers le bout B.</summary>
        public double Speed;
        /// <summary>+1 : l'avant du train regarde vers B ; −1 : vers A.</summary>
        public int Facing = 1;
        public bool Auto;
        /// <summary>Gares de la navette (identifiants des vaisseaux-gares), parcourues en boucle.</summary>
        public List<string> Stops = [];
        public int NextStop;
        /// <summary>Temps restant à quai (s).</summary>
        public double Dwell;
        public string State = "";
    }

    /// <summary>Hauteur du dessus des rails au-dessus du sol (ballast, traverses, rails).</summary>
    public const double RailTop = 0.45;

    /// <summary>Temps d'arrêt en gare en automatique (s).</summary>
    public const double DwellTime = 30.0;

    /// <summary>Freinage de service (m/s²).</summary>
    private const double TrainBrake = 1.0;

    public List<Track> Tracks { get; } = [];
    /// <summary>Voies des autres joueurs (multijoueur), dessinées seulement.</summary>
    public Dictionary<string, List<Track>> RemoteTracks { get; } = [];
    /// <summary>Trains sur la voie, par identifiant de vaisseau.</summary>
    public Dictionary<string, TrainState> Trains { get; } = [];

    public bool OnTrack(Vessel v) => Trains.ContainsKey(v.Id);

    public static JsonObject TrackJson(Track t) => new()
    {
        ["id"] = t.Id, ["body"] = t.Body,
        ["a"] = t.A, ["part_a"] = t.PartA, ["end_a"] = VesselSnapshot.Vec(t.EndA),
        ["b"] = t.B, ["part_b"] = t.PartB, ["end_b"] = VesselSnapshot.Vec(t.EndB),
    };

    public static Track? TrackFromJson(JsonNode? node)
    {
        if (node is not JsonObject o || (string?)o["id"] is not { } id || (string?)o["a"] is not { } a || (string?)o["b"] is not { } b
            || o["end_a"] is not JsonArray ea || o["end_b"] is not JsonArray eb || ea.Count < 3 || eb.Count < 3)
            return null;
        static DVec3 V(JsonArray x) => new((double?)x[0] ?? 0.0, (double?)x[1] ?? 0.0, (double?)x[2] ?? 0.0);
        return new Track(id, (string?)o["body"] ?? "moon", a, (int?)o["part_a"] ?? 0, V(ea), b, (int?)o["part_b"] ?? 0, V(eb));
    }

    public static int? StationPart(Vessel v)
    {
        for (var i = 0; i < v.Parts.Count; i++)
            if (v.Parts[i].Module("rail_station") is not null)
                return i;
        return null;
    }

    public static TrainModule? Locomotive(Vessel v) =>
        v.Parts.Select(p => p.Module<TrainModule>()).FirstOrDefault(t => t is not null);

    public Track? TrackById(string id) => Tracks.FirstOrDefault(t => t.Id == id);

    /// <summary>Point de la voie à l'abscisse <paramref name="s"/> : direction (repère du corps), hauteur du dessus des rails.</summary>
    public DVec3 TrackPoint(Track t, double s)
    {
        var length = Math.Max(t.Length, 1e-6);
        var f = Math.Clamp(s / length, 0.0, 1.0);
        var (a, b) = (t.EndA.Normalized(), t.EndB.Normalized());
        var angle = Math.Acos(Math.Clamp(a.Dot(b), -1.0, 1.0));
        var dir = angle < 1e-9 ? a : (a * Math.Sin((1.0 - f) * angle) + b * Math.Sin(f * angle)) / Math.Sin(angle);
        dir = dir.Normalized();
        var body = System.GetBody(t.Body);
        var field = body is null ? null : GroundFor(body)?.Field;
        var ground = field is null ? (t.EndA.Length() + t.EndB.Length()) * 0.5 : field.Radius + field.Height(dir);
        return dir * (ground + RailTop);
    }

    /// <summary>Gares de nos vaisseaux posés à portée de voie de <paramref name="v"/> (et pas encore reliées).</summary>
    public IEnumerable<(Vessel Other, double Distance)> TrackCandidates(Vessel v)
    {
        if (!v.Landed || StationPart(v) is not { } part)
            yield break;
        var here = PartOnBody(v, part);
        foreach (var o in new[] { Vessel }.Concat(Others))
        {
            if (o == v || o.IsDebris || !o.Landed || o.RefBody != v.RefBody || OnTrack(o) || IsCarried(o) || StationPart(o) is not { } op)
                continue;
            if (Tracks.Any(t => (t.A == v.Id && t.B == o.Id) || (t.A == o.Id && t.B == v.Id)))
                continue;
            var there = PartOnBody(o, op);
            var d = Math.Acos(Math.Clamp(here.Normalized().Dot(there.Normalized()), -1.0, 1.0)) * here.Length();
            if (d <= RailNetwork.MaxLength && d > 20.0)
                yield return (o, d);
        }
    }

    /// <summary>Pose une voie entre les gares de deux vaisseaux posés ; renvoie "" ou la raison du refus.</summary>
    public string LayTrack(Vessel a, Vessel b)
    {
        if (StationPart(a) is not { } pa || StationPart(b) is not { } pb)
            return "Il faut une gare à chaque bout.";
        if (!TrackCandidates(a).Any(c => c.Other == b))
            return "Gare hors de portée, déjà reliée, ou pas posée.";
        var track = new Track(Guid.NewGuid().ToString("N"), a.RefBody.Id, a.Id, pa, PartOnBody(a, pa), b.Id, pb, PartOnBody(b, pb));
        if (Career)
        {
            var cost = track.Length * RailNetwork.CostPerMeter;
            var group = NetworkOf(a, LinkKind.Pipe);
            if (ColonyEconomy.Available(group, Resources.Materials) < cost)
                return $"Matériaux insuffisants : {cost / 1000.0:0.0} t requises.";
            ColonyEconomy.Take(group, Resources.Materials, cost);
        }
        Tracks.Add(track);
        Log($"Voie posée : {a.Name} - {b.Name} ({Distance(track.Length)})");
        return "";
    }

    public void RemoveTrack(Track track)
    {
        if (!Tracks.Remove(track))
            return;
        foreach (var (id, state) in Trains.Where(kv => kv.Value.Track == track.Id).ToList())
            if (VesselById(id) is { } train)
                LeaveTrack(train);
        Log("Voie démontée");
    }

    private static string Distance(double m) => m >= 1000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";

    /// <summary>Bout de voie le plus proche du vaisseau (à 80 m au plus) : voie et bout (A ou B).</summary>
    public (Track Track, bool AtA, double Distance)? NearestTrackEnd(Vessel v)
    {
        var here = BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position);
        (Track, bool, double)? best = null;
        foreach (var t in Tracks.Where(t => t.Body == v.RefBody.Id))
            foreach (var atA in new[] { true, false })
            {
                var d = ((atA ? t.EndA : t.EndB) - here).Length();
                if (d <= 80.0 && (best is null || d < best.Value.Item3))
                    best = (t, atA, d);
            }
        return best;
    }

    /// <summary>Met un train (vaisseau à locomotive, posé près d'une gare) sur la voie ; "" ou la raison du refus.</summary>
    public string PutOnTrack(Vessel v)
    {
        if (Locomotive(v) is null)
            return "Pas de locomotive.";
        if (OnTrack(v))
            return "Déjà sur la voie.";
        if (!v.Landed || IsCarried(v))
            return "Le train doit être posé.";
        if (NearestTrackEnd(v) is not { } end)
            return "Aucune gare avec une voie à moins de 80 m.";
        foreach (var link in Links.Where(l => l.A == v.Id || l.B == v.Id).ToList())
            Unlink(link);
        var margin = Margin(v);
        Trains[v.Id] = new TrainState
        {
            Track = end.Track.Id,
            S = end.AtA ? margin : end.Track.Length - margin,
            Facing = end.AtA ? 1 : -1,
            State = "à quai",
        };
        PlaceTrain(v, Trains[v.Id]);
        Log($"{v.Name} sur la voie");
        return "";
    }

    /// <summary>Descend le train de la voie : il est posé là où il est.</summary>
    public void LeaveTrack(Vessel v)
    {
        if (!Trains.Remove(v.Id))
            return;
        PlaceOnGround(v, BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position));
        Log($"{v.Name} quitte la voie");
    }

    /// <summary>Distance du centre du train au bout de voie quand il est à quai (demi-longueur + 8 m).</summary>
    private static double Margin(Vessel v)
    {
        var (min, max) = Extent(v, DVec3.UnitY);
        return Math.Max(-min, max) + 8.0;
    }

    /// <summary>Place le vaisseau sur sa voie : roues sur les rails, avant dans le sens <see cref="TrainState.Facing"/>.</summary>
    private void PlaceTrain(Vessel v, TrainState s)
    {
        if (TrackById(s.Track) is not { } track)
            return;
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        var at = TrackPoint(track, s.S);
        var ahead = TrackPoint(track, Math.Min(s.S + 2.0, track.Length)) - TrackPoint(track, Math.Max(s.S - 2.0, 0.0));
        var forward = frame.ToInertial(ahead.Normalized() * s.Facing);
        var up = frame.ToInertial(at.Normalized());
        up = (up - forward * up.Dot(forward)).Normalized();
        v.Attitude = DQuat.FromBasis(forward.Cross(up), forward, up).Normalized();
        var (bottom, _) = Extent(v, DVec3.UnitZ);
        v.Position = frame.ToInertial(at) + up * (-bottom);
        var speed = s.Speed;
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + frame.ToInertial(ahead.Normalized()) * speed;
        v.AngularVelocity = DVec3.Zero;
        v.RestoreGroundState(landed: true, crashed: false);
    }

    /// <summary>Gare au bout de la voie où se trouve le train (à quai), sinon null.</summary>
    public Vessel? StationAt(Vessel v)
    {
        if (!Trains.TryGetValue(v.Id, out var s) || TrackById(s.Track) is not { } t)
            return null;
        var margin = Margin(v);
        if (s.S <= margin + 1.0)
            return VesselById(t.A);
        if (s.S >= t.Length - margin - 1.0)
            return VesselById(t.B);
        return null;
    }

    /// <summary>
    /// Échange en gare selon le rôle de la gare pour chaque ressource : le train décharge ce que
    /// son réseau consomme (entrée d'une usine) ou ne produit pas (dépôt), puis charge ce qu'il
    /// produit (foreuse en marche, sortie d'une usine) sans le consommer. Renvoie un résumé.
    /// </summary>
    public string Exchange(Vessel train, Vessel station) => Exchange(train, station, out _);

    public string Exchange(Vessel train, Vessel station, out double moved)
    {
        var group = NetworkOf(station, LinkKind.Pipe);
        var machines = group.SelectMany(v => v.Parts).ToList();
        var drilling = machines.Any(p => p.Module<DrillModule>() is { On: true });
        bool Consumes(string r) => machines.Any(p => p.Module<ConverterModule>() is { On: true } c && c.Inputs.ContainsKey(r));
        bool Produces(string r) => (drilling && Resources.IsRaw(r))
            || machines.Any(p => p.Module<ConverterModule>() is { On: true } c && c.Outputs.ContainsKey(r));
        var (down, up) = (0.0, 0.0);
        foreach (var r in Resources.All.Where(r => Consumes(r) || !Produces(r)))
        {
            var put = ColonyEconomy.Add(group, r, ColonyEconomy.Available([train], r));
            if (put <= 0.01)
                continue;
            ColonyEconomy.Take([train], r, put);
            down += put;
        }
        foreach (var r in Resources.All.Where(r => Produces(r) && !Consumes(r)))
        {
            var take = Math.Min(ColonyEconomy.Available(group, r), ColonyEconomy.Space([train], r));
            if (take <= 0.01)
                continue;
            ColonyEconomy.Take(group, r, take);
            ColonyEconomy.Add([train], r, take);
            up += take;
        }
        train.Rebuild();
        foreach (var v in group)
            v.Rebuild();
        moved = down + up;
        return $"{station.Name} : déchargé {down / 1000.0:0.0} t, chargé {up / 1000.0:0.0} t";
    }

    /// <summary>Prend la voie <paramref name="track"/> qui part de la gare où le train est à quai.</summary>
    public string TakeTrack(Vessel v, Track track)
    {
        if (!Trains.TryGetValue(v.Id, out var s) || StationAt(v) is not { } station)
            return "Le train n'est pas à quai.";
        if (track.A != station.Id && track.B != station.Id)
            return "Cette voie ne part pas de cette gare.";
        var margin = Margin(v);
        var fromA = track.A == station.Id;
        (s.Track, s.S, s.Facing, s.Speed) = (track.Id, fromA ? margin : track.Length - margin, fromA ? 1 : -1, 0.0);
        PlaceTrain(v, s);
        return "";
    }

    /// <summary>Démonte les voies dont une gare a disparu ou bougé (grue, décollage).</summary>
    private void PruneTracks()
    {
        foreach (var t in Tracks.ToList())
        {
            var a = VesselById(t.A);
            var b = VesselById(t.B);
            var moved = a is null || b is null
                || (PartOnBody(a, t.PartA) - t.EndA).Length() > 3.0 || (PartOnBody(b, t.PartB) - t.EndB).Length() > 3.0;
            if (moved)
            {
                RemoveTrack(t);
                Log("Une gare a bougé : voie démontée");
            }
        }
        foreach (var id in Trains.Keys.Where(id => VesselById(id) is null).ToList())
            Trains.Remove(id);
    }

    /// <summary>Fait rouler les trains (pas de 1 s au plus, même en accéléré) puis les replace sur la voie.</summary>
    private void UpdateTrains(double delta)
    {
        if (delta <= 0.0 || (Trains.Count == 0 && Tracks.Count == 0))
            return;
        PruneTracks();
        foreach (var (id, s) in Trains.ToList())
        {
            if (VesselById(id) is not { } v || TrackById(s.Track) is null || Locomotive(v) is not { } loco)
                continue;
            var step = Math.Max(1.0, delta / 2000.0);
            for (var done = 0.0; done < delta - 1e-9;)
            {
                var h = Math.Min(step, delta - done);
                done += h;
                if (s.Auto)
                    DriveAuto(v, s, loco, h);
                else
                    DriveManual(v, s, loco, h);
            }
            PlaceTrain(v, s);
        }
    }

    private void DriveManual(Vessel v, TrainState s, TrainModule loco, double h)
    {
        var track = TrackById(s.Track)!;
        var margin = Margin(v);
        var input = v == Vessel && !Paused ? Math.Clamp(v.DriveInput, -1.0, 1.0) : 0.0;
        var accel = input * loco.Acceleration * s.Facing;
        if (v.Brakes || (v != Vessel && Math.Abs(s.Speed) > 0.0))
            accel = -Math.Sign(s.Speed) * Math.Min(TrainBrake, Math.Abs(s.Speed) / h);
        else if (Math.Abs(input) < 1e-3)
            accel = -Math.Sign(s.Speed) * Math.Min(0.02, Math.Abs(s.Speed) / h); // roulement
        s.Speed = Math.Clamp(s.Speed + accel * h, -loco.MaxSpeed, loco.MaxSpeed);
        s.S += s.Speed * h;
        if (s.S <= margin || s.S >= track.Length - margin)
        {
            s.S = Math.Clamp(s.S, margin, track.Length - margin);
            s.Speed = 0.0;
        }
        s.State = StationAt(v) is { } st ? $"à quai : {st.Name}" : $"{Math.Abs(s.Speed) * 3.6:0} km/h";
    }

    private void DriveAuto(Vessel v, TrainState s, TrainModule loco, double h)
    {
        var track = TrackById(s.Track)!;
        var margin = Margin(v);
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

        // À quai : arrêt de la navette, échange, puis route vers la gare suivante.
        if (Math.Abs(s.Speed) < 1e-3 && StationAt(v) is { } station)
        {
            s.NextStop %= s.Stops.Count;
            if (s.Stops[s.NextStop] == station.Id)
            {
                var summary = Exchange(v, station, out var moved);
                if (moved >= 500.0)
                    Log($"{v.Name} - {summary}");
                s.NextStop = (s.NextStop + 1) % s.Stops.Count;
                s.Dwell = DwellTime;
                s.State = $"à quai : {station.Name}";
                return;
            }
            var path = RailNetwork.Path(Tracks, station.Id, s.Stops[s.NextStop]);
            if (path is null || path.Count == 0)
            {
                s.State = $"pas de voie vers {VesselById(s.Stops[s.NextStop])?.Name ?? "?"}";
                return;
            }
            if (path[0].Id != track.Id || (track.A == station.Id ? s.Facing < 0 : s.Facing > 0))
            {
                TakeTrack(v, path[0]); // demi-tour ou changement de voie à quai
                track = path[0];
            }
        }

        // En ligne : accélère jusqu'à la vitesse de pointe, freine pour s'arrêter au bout.
        var target = s.Facing > 0 ? track.Length - margin : margin;
        var remaining = (target - s.S) * s.Facing;
        var speed = Math.Abs(s.Speed);
        speed = remaining <= speed * speed / (2.0 * TrainBrake) + 0.5
            ? Math.Max(speed - TrainBrake * h, Math.Min(1.0, remaining))
            : Math.Min(speed + loco.Acceleration * h, loco.MaxSpeed);
        var move = Math.Min(speed * h, Math.Max(remaining, 0.0));
        s.S += move * s.Facing;
        s.Speed = speed * s.Facing;
        if (remaining - move <= 0.05)
        {
            s.S = target;
            s.Speed = 0.0;
        }
        s.State = $"vers {VesselById(s.Stops[s.NextStop % s.Stops.Count])?.Name ?? "?"} : {speed * 3.6:0} km/h";
    }

    /// <summary>Tronçons de voie (100 m) déjà maillés : voie, numéro → point de départ (repère du corps) et modèle.</summary>
    private readonly Dictionary<(string Track, int Chunk), (DVec3 Anchor, PartModel Model)> _trackChunks = [];
    private const double ChunkLength = 100.0;

    /// <summary>Voies du corps courant : tronçons à moins de 2,5 km de la caméra.</summary>
    private void AppendTracks(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        var body = Vessel.RefBody;
        var all = Tracks.Concat(RemoteTracks.Values.SelectMany(t => t)).Where(t => t.Body == body.Id).ToList();
        if (all.Count == 0)
            return;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        var camBody = frame.ToBody(camPos - bodyAbs);
        var turn = DQuat.FromAxisAngle(DVec3.UnitY, Math.Atan2(frame.Sin, frame.Cos));
        foreach (var t in all)
        {
            var length = t.Length;
            var chunks = (int)Math.Ceiling(length / ChunkLength);
            // Tronçons proches : ceux dont le milieu est à moins de 2,5 km (estimé sur l'arc).
            for (var c = 0; c < chunks; c++)
            {
                var mid = TrackPoint(t, Math.Min((c + 0.5) * ChunkLength, length));
                if ((mid - camBody).Length() > 2_500.0)
                    continue;
                if (!_trackChunks.TryGetValue((t.Id, c), out var chunk))
                {
                    var (s0, s1) = (c * ChunkLength, Math.Min((c + 1) * ChunkLength, length));
                    var anchor = TrackPoint(t, s0);
                    var points = new List<DVec3>();
                    var ups = new List<DVec3>();
                    for (var x = s0; x < s1 + 1.0; x += 2.0)
                    {
                        var at = TrackPoint(t, Math.Min(x, s1));
                        points.Add(at - anchor);
                        ups.Add(at.Normalized());
                    }
                    chunk = (anchor, PartModel.TrackChunk(points, ups));
                    _trackChunks[(t.Id, c)] = chunk;
                }
                VesselMesh.AddModel(scene, chunk.Model, bodyAbs + frame.ToInertial(chunk.Anchor) - camPos, turn);
            }
        }
        foreach (var gone in _trackChunks.Keys.Where(k => !all.Any(t => t.Id == k.Track)).ToList())
            _trackChunks.Remove(gone);
    }
}
