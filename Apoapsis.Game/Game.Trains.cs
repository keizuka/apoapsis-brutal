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
        /// <summary>Navette : voies à suivre après la voie courante jusqu'au prochain arrêt.</summary>
        public List<string> Route = [];
        /// <summary>Horaires : attendre d'être plein à 90 % (2 h au plus), départ de la première gare toutes les N minutes (0 : dès que prêt).</summary>
        public bool WaitFull;
        public double Interval;
        public double LastDeparture = double.NegativeInfinity;
        /// <summary>À quai à l'arrêt courant depuis <see cref="ArrivedAt"/> (premier échange fait).</summary>
        public bool Arrived;
        public double ArrivedAt;
        /// <summary>Chargement choisi par arrêt (identifiant de la gare) ; absent : règle automatique.</summary>
        public Dictionary<string, StopRule> Rules = [];
        /// <summary>Voie de dégagement où le train se gare pour laisser passer un autre (interblocage), sinon null.</summary>
        public string? Parking;
        public string ParkingFrom = "";
        /// <summary>Bilan : arrêts desservis et tonnage chargé ou déchargé (kg).</summary>
        public int Trips;
        public double Moved;
        /// <summary>Passagers par arrêt : <see cref="Boarding"/> (montée) ou <see cref="Alighting"/> (descente).</summary>
        public Dictionary<string, int> Passengers = [];
        public string State = "";
        /// <summary>Freine en ce moment (crissement des freins) ; raison du ralentissement (« gare », « courbe »), sinon vide.</summary>
        public bool Braking;
        public string Slowing = "";
        /// <summary>Horaire du tour en cours : arrivée prévue à chaque arrêt après la première gare (temps universel).</summary>
        public List<double> Planned = [];
        /// <summary>Retard à la dernière arrivée (min, négatif : en avance) ; attente de correspondance commencée (temps universel) ou NaN.</summary>
        public double LastDelay;
        public double ConnectionSince = double.NaN;
        /// <summary>Attendre les correspondances (un autre train qui arrive dans les 3 minutes).</summary>
        public bool WaitConnections = true;
        /// <summary>Quai voulu par arrêt (gare à plusieurs quais, 0 = le premier) ; absent : le premier libre.</summary>
        public Dictionary<string, int> Platform = [];
        /// <summary>Entretien automatique : usé, le train passe de lui-même au dépôt entre deux arrêts.</summary>
        public bool AutoService = true;
        /// <summary>Dépôt où il va se faire réviser (détour avant l'arrêt suivant), sinon null.</summary>
        public string? Service;
        /// <summary>Bilan : passagers transportés, distance parcourue (m), heures de marche, valeur livrée (crédits au cours de référence).</summary>
        public int Riders;
        public double Odometer;
        public double Hours;
        public double Value;
    }

    public const int Boarding = 1, Alighting = 2;

    /// <summary>
    /// Fait passer jusqu'à <paramref name="count"/> membres d'équipage de <paramref name="from"/> à
    /// <paramref name="to"/> selon les places libres (un au moins reste à bord d'un vaisseau qui en a
    /// besoin pour être piloté, sauf une gare). Renvoie le nombre déplacé.
    /// </summary>
    public static int MoveCrew(Vessel from, Vessel to, int count, bool keepOne = false)
    {
        // Dans un train, seuls les sièges de passagers comptent : les conducteurs restent dans la locomotive.
        static bool Passenger(Vessel v, Part p) => Locomotive(v) is null || p.Module<CommandModule>() is null;
        var moved = 0;
        foreach (var seat in to.Parts.Where(p => p.CrewCapacity > p.Crew && Passenger(to, p)))
            while (moved < count && seat.Crew < seat.CrewCapacity)
            {
                var donor = from.Parts.FirstOrDefault(p => p.Crew > 0 && p.Id != "astronaute" && Passenger(from, p));
                if (donor is null || (keepOne && from.Parts.Sum(p => p.Crew) <= 1))
                    return moved;
                donor.Crew--;
                seat.Crew++;
                moved++;
            }
        return moved;
    }

    /// <summary>Chargement choisi pour un arrêt : ressources à décharger, ressources à charger.</summary>
    public sealed class StopRule
    {
        public HashSet<string> Unload = [];
        public HashSet<string> Load = [];
    }

    /// <summary>
    /// Taux de remplissage du train pour les ressources <paramref name="loaded"/> (celles que la gare
    /// charge) : seuls comptent les wagons qui peuvent les prendre ; 1 si aucun.
    /// </summary>
    public static double LoadFraction(Vessel train, IReadOnlyCollection<string> loaded)
    {
        var (have, room) = (0.0, 0.0);
        foreach (var p in train.Parts)
        {
            if (p.Module<StorageModule>() is { } st && loaded.Any(st.Accepts))
                (have, room) = (have + st.Total, room + st.Capacity);
            if (p.Module<TankModule>() is { } tank && loaded.Contains(Resources.Propellant))
                (have, room) = (have + tank.Amount, room + tank.Capacity);
        }
        return room > 0.0 ? have / room : 1.0;
    }

    /// <summary>
    /// Rôle de la gare pour chaque ressource : ce que le train y décharge (consommé par une usine du
    /// réseau, ou pas produit : dépôt) et ce qu'il y charge (produit sans être consommé) ; avec une
    /// règle choisie pour cet arrêt, les ressources de la règle.
    /// </summary>
    public (HashSet<string> Unload, HashSet<string> Load) StationRoles(Vessel station, StopRule? rule)
    {
        if (rule is not null)
            return (rule.Unload, rule.Load);
        var machines = NetworkOf(station, LinkKind.Pipe).SelectMany(v => v.Parts).ToList();
        var drilling = machines.Any(p => p.Module<DrillModule>() is { On: true });
        bool Consumes(string r) => machines.Any(p => p.Module<ConverterModule>() is { On: true } c && c.Inputs.ContainsKey(r));
        bool Produces(string r) => (drilling && Resources.IsRaw(r))
            || machines.Any(p => p.Module<ConverterModule>() is { On: true } c && c.Outputs.ContainsKey(r));
        return ([.. Resources.All.Where(r => Consumes(r) || !Produces(r))], [.. Resources.All.Where(r => Produces(r) && !Consumes(r))]);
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
        ["offset"] = t.Offset, ["open_b"] = t.OpenAtB,
        ["tan_a"] = t.Curved ? VesselSnapshot.Vec(t.TanA) : null, ["tan_b"] = t.Curved ? VesselSnapshot.Vec(t.TanB) : null,
        ["quai"] = t.Platform, ["nivele"] = t.Graded ? true : null, ["elec"] = t.Electrified ? true : null,
    };

    public static Track? TrackFromJson(JsonNode? node)
    {
        if (node is not JsonObject o || (string?)o["id"] is not { } id || (string?)o["a"] is not { } a || (string?)o["b"] is not { } b
            || o["end_a"] is not JsonArray ea || o["end_b"] is not JsonArray eb || ea.Count < 3 || eb.Count < 3)
            return null;
        static DVec3 V(JsonArray x) => new((double?)x[0] ?? 0.0, (double?)x[1] ?? 0.0, (double?)x[2] ?? 0.0);
        return new Track(id, (string?)o["body"] ?? "moon", a, (int?)o["part_a"] ?? 0, V(ea), b, (int?)o["part_b"] ?? 0, V(eb),
            (double?)o["offset"] ?? 0.0, (bool?)o["open_b"] ?? false,
            o["tan_a"] is JsonArray { Count: >= 3 } ta ? V(ta) : default, o["tan_b"] is JsonArray { Count: >= 3 } tb ? V(tb) : default,
            (int?)o["quai"] ?? 0, (bool?)o["nivele"] ?? false, (bool?)o["elec"] ?? false);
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

    /// <summary>Point de la voie sur l'arc, sans le relief ni le décalage (choix des tronçons à dessiner, carte).</summary>
    public static DVec3 ArcPoint(Track t, double s)
    {
        if (t.Curved)
            return TrackCurve.Of(t).At(s).Direction * ((t.EndA.Length() + t.EndB.Length()) * 0.5);
        var f = Math.Clamp(s / Math.Max(t.Length, 1e-6), 0.0, 1.0);
        var (a, b) = (t.EndA.Normalized(), t.EndB.Normalized());
        var angle = Math.Acos(Math.Clamp(a.Dot(b), -1.0, 1.0));
        var dir = angle < 1e-9 ? a : ((a * Math.Sin((1.0 - f) * angle) + b * Math.Sin(f * angle)) / Math.Sin(angle)).Normalized();
        return dir * ((t.EndA.Length() + t.EndB.Length()) * 0.5);
    }

    /// <summary>Point de la voie à l'abscisse <paramref name="s"/> : direction (repère du corps), hauteur du dessus des rails.</summary>
    public DVec3 TrackPoint(Track t, double s)
    {
        if (t.Curved)
        {
            // Voie courbe : point du tracé, décalé sur le côté pour une voie d'évitement ou un quai.
            var (curveDir, tangent) = TrackCurve.Of(t).At(s);
            if (t.Offset != 0.0)
                curveDir = (curveDir * t.EndA.Length() + curveDir.Cross(tangent).Normalized() * t.OffsetAt(s)).Normalized();
            return OnGround(t, curveDir, s);
        }
        var length = Math.Max(t.Length, 1e-6);
        var f = Math.Clamp(s / length, 0.0, 1.0);
        var (a, b) = (t.EndA.Normalized(), t.EndB.Normalized());
        var angle = Math.Acos(Math.Clamp(a.Dot(b), -1.0, 1.0));
        var dir = angle < 1e-9 ? a : (a * Math.Sin((1.0 - f) * angle) + b * Math.Sin(f * angle)) / Math.Sin(angle);
        dir = dir.Normalized();
        if (t.Offset != 0.0 && angle > 1e-9)
        {
            // Voie d'évitement : décalée sur le côté (normale du grand cercle, horizontale partout).
            var side = a.Cross(b).Normalized();
            dir = (dir * t.EndA.Length() + side * t.OffsetAt(s)).Normalized();
        }
        return OnGround(t, dir, s);
    }

    /// <summary>Dessus des rails à la verticale de <paramref name="dir"/> (posé sur le relief).</summary>
    private DVec3 OnGround(Track t, DVec3 dir, double s)
    {
        // Voie nivelée : à la hauteur de son profil en long (pont, tranchée), pas sur le relief.
        if (t.Graded && ProfileOf(t) is { } profile)
            return dir * (profile.Radius + profile.RailAt(s) + RailTop);
        var body = System.GetBody(t.Body);
        var field = body is null ? null : GroundFor(body)?.Field;
        var ground = field is null ? (t.EndA.Length() + t.EndB.Length()) * 0.5 : field.Radius + field.Height(dir);
        return dir * (ground + RailTop);
    }

    /// <summary>
    /// Axe du quai d'une gare (repère du corps, horizontal) : le grand côté de sa dalle. Les voies
    /// partent et arrivent dans cet axe, et les trains s'y alignent à quai.
    /// </summary>
    public DVec3 StationAxis(Vessel v, int part) => StationFrame(v, part).Axis;

    /// <summary>Distance de l'axe de la voie à quai au bord de la dalle (m) : le modèle de la gare et la rotonde du dépôt l'y attendent.</summary>
    public const double PlatformTrack = 2.7;

    /// <summary>
    /// Repère du quai d'une gare (repère du corps) : centre de la dalle, axe du quai (grand côté),
    /// côté de la voie (+Z du modèle), longueur et largeur de la dalle.
    /// </summary>
    public (DVec3 Center, DVec3 Axis, DVec3 Side, double Length, double Width) StationFrame(Vessel v, int part)
    {
        var p = v.Parts[Math.Clamp(part, 0, v.Parts.Count - 1)];
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        var center = PartOnBody(v, part);
        var up = center.Normalized();
        // Axes de la pièce dans le repère du corps : le plus vertical est la hauteur de la dalle (+Y
        // pour une gare posée droite), le plus long des deux autres le quai, le dernier le côté de la
        // voie (+Z du modèle, ou +X pour une dalle plus longue en Z).
        var box = p.Shape == "box";
        (DVec3 Dir, double Size, int Rank)[] axes =
        [
            (frame.ToBody(v.Attitude.Rotate(p.Rotation.Rotate(DVec3.UnitX))), box ? p.SizeX : p.Radius * 2.0, 1),
            (frame.ToBody(v.Attitude.Rotate(p.Rotation.Rotate(DVec3.UnitY))), box ? p.SizeY : p.Height, 0),
            (frame.ToBody(v.Attitude.Rotate(p.Rotation.Rotate(DVec3.UnitZ))), box ? p.SizeZ : p.Radius * 2.0, 2),
        ];
        var flat = axes.OrderBy(a => Math.Abs(a.Dir.Dot(up))).Take(2).OrderByDescending(a => a.Size).ThenBy(a => a.Rank).ToArray();
        var (along, side) = (flat[0], flat[1]);
        return (center, TrackCurve.Horizontal(center, along.Dir), TrackCurve.Horizontal(center, side.Dir), along.Size, side.Size);
    }

    /// <summary>
    /// Bout de la voie du quai n° <paramref name="platform"/> d'une gare (repère du corps) : le long
    /// de la dalle côté voie, au bout du quai opposé à <paramref name="toward"/> (d'où vient la ligne),
    /// pour que le train à quai longe tout le quai.
    /// </summary>
    public DVec3 PlatformEnd(Vessel v, int part, DVec3 toward, int platform = 0)
    {
        var (center, axis, side, length, width) = StationFrame(v, part);
        var outward = Oriented(axis, center, toward);
        var at = center - outward * (length * 0.5) + side * (width * 0.5 + PlatformTrack + platform * LoopSpacing);
        return at.Normalized() * center.Length();
    }

    /// <summary>Cap du quai d'une gare (degrés, 0 = est, 90 = nord), comme à la pose.</summary>
    public double StationHeading(Vessel v)
    {
        if (StationPart(v) is not { } part)
            return 0.0;
        var (center, axis, _, _, _) = StationFrame(v, part);
        var up = center.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = up.Cross(east);
        var deg = Math.Atan2(axis.Dot(north), axis.Dot(east)) * 180.0 / Math.PI;
        return (deg + 360.0) % 360.0;
    }

    /// <summary>Nombre de quais de la gare du vaisseau (option « quais » de la pièce, 1 par défaut).</summary>
    public static int Platforms(Vessel v) =>
        StationPart(v) is { } i ? Math.Clamp((int)v.Parts[i].Options.GetValueOrDefault("quais", 1.0), 1, 4) : 1;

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
        if (StationPart(a) is null || StationPart(b) is null)
            return "Il faut une gare à chaque bout.";
        if (!TrackCandidates(a).Any(c => c.Other == b))
            return "Gare hors de portée, déjà reliée, ou pas posée.";
        return LayTrackVia(a, [], b, null);
    }

    public void RemoveTrack(Track track)
    {
        if (!Tracks.Remove(track))
            return;
        foreach (var (id, state) in Trains.Where(kv => kv.Value.Track == track.Id).ToList())
            if (VesselById(id) is { } train)
                LeaveTrack(train);
        foreach (var j in Junctions.Where(j => !Tracks.Any(t => t.A == j.Id || t.B == j.Id)).ToList())
        {
            Junctions.Remove(j);
            SwitchSet.Remove(j.Id);
        }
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
                if (IsJunction(atA ? t.A : t.B))
                    continue; // on monte en gare, pas sur un aiguillage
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
        var margin = StopDistance(v, end.Track, end.AtA ? end.Track.A : end.Track.B);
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

    /// <summary>Demi-longueur du quai à chaque bout d'une voie (NaN : pas encore calculée, 0 : aiguillage ou ancienne voie).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Track, double[]> PlatformHalves = new();

    /// <summary>
    /// Distance du centre du train au bout de voie <paramref name="node"/> quand il s'y arrête : au milieu
    /// du quai quand le train y tient, sinon la tête à 8 m du bout (aiguillage, quai trop court).
    /// </summary>
    private double StopDistance(Vessel v, Track t, string node)
    {
        var halves = PlatformHalves.GetValue(t, _ => [double.NaN, double.NaN]);
        var i = node == t.A ? 0 : 1;
        if (double.IsNaN(halves[i]))
            halves[i] = PlatformHalf(t, i == 0);
        return Math.Max(Margin(v), halves[i]);
    }

    /// <summary>Demi-longueur du quai au bout A (ou B) d'une voie qui finit au bout du quai ; 0 sinon.</summary>
    private double PlatformHalf(Track t, bool atA)
    {
        var (id, part, end) = atA ? (t.A, t.PartA, t.EndA) : (t.B, t.PartB, t.EndB);
        if (IsJunction(id) || VesselById(id) is not { } station || StationPart(station) is null)
            return 0.0;
        var (center, axis, _, length, _) = StationFrame(station, part);
        // Voie d'une ancienne partie (au milieu de la dalle) : pas de quai à longer.
        var along = Math.Abs((end.Normalized() * center.Length() - center).Dot(axis));
        return along > length * 0.25 ? length * 0.5 : 0.0;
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
        if (s.S <= StopDistance(v, t, t.A) + 1.0)
            return VesselById(t.A);
        if (s.S >= t.Length - StopDistance(v, t, t.B) - 1.0)
            return VesselById(t.B);
        return null;
    }

    /// <summary>
    /// Échange en gare selon le rôle de la gare pour chaque ressource : le train décharge ce que
    /// son réseau consomme (entrée d'une usine) ou ne produit pas (dépôt), puis charge ce qu'il
    /// produit (foreuse en marche, sortie d'une usine) sans le consommer. Renvoie un résumé.
    /// </summary>
    public string Exchange(Vessel train, Vessel station) => Exchange(train, station, out _);

    public string Exchange(Vessel train, Vessel station, out double moved) => Exchange(train, station, out moved, null);

    /// <summary>Échange en gare ; avec <paramref name="rule"/>, seulement les ressources choisies pour cet arrêt.</summary>
    public string Exchange(Vessel train, Vessel station, out double moved, StopRule? rule)
    {
        var group = NetworkOf(station, LinkKind.Pipe);
        var (unload, load) = StationRoles(station, rule);
        var (down, up) = (0.0, 0.0);
        _lastExchangeValue = 0.0;
        foreach (var r in Resources.All.Where(unload.Contains))
        {
            var put = ColonyEconomy.Add(group, r, ColonyEconomy.Available([train], r));
            if (put <= 0.01)
                continue;
            ColonyEconomy.Take([train], r, put);
            Delivered(group, r, put);
            down += put;
            _lastExchangeValue += put * BasePrices.GetValueOrDefault(r, 10.0);
        }
        foreach (var r in Resources.All.Where(load.Contains))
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

    /// <summary>Valeur (crédits au cours de référence) de ce qu'a déchargé le dernier échange en gare.</summary>
    private double _lastExchangeValue;

    /// <summary>Prend la voie <paramref name="track"/> qui part de la gare où le train est à quai.</summary>
    public string TakeTrack(Vessel v, Track track)
    {
        if (!Trains.TryGetValue(v.Id, out var s) || StationAt(v) is not { } station)
            return "Le train n'est pas à quai.";
        if (track.A != station.Id && track.B != station.Id)
            return "Cette voie ne part pas de cette gare.";
        if (track.Id != s.Track && Blocked(track.Id, station.Id, v))
            return "Signal fermé : la voie est occupée par un autre train.";
        var fromA = track.A == station.Id;
        var stop = StopDistance(v, track, station.Id);
        var at = fromA ? stop : track.Length - stop;
        // Gare de passage : la voie suivante longe le même quai, le train y garde sa place (pas de saut).
        if (TrackById(s.Track) is { } current && track.Id != current.Id && current.Offset == 0.0 && track.Offset == 0.0)
        {
            // Sur l'arc (sans le relief, qui coûte cher) : même point à 60 cm près.
            var here = ArcPoint(current, s.S).Normalized();
            var radius = (track.EndA.Length() + track.EndB.Length()) * 0.5;
            var reach = Math.Min(track.Length - Margin(v), stop + 200.0);
            for (var d = Margin(v); d <= reach; d += 0.5)
                if ((ArcPoint(track, fromA ? d : track.Length - d).Normalized() - here).Length() * radius < 0.6)
                {
                    at = fromA ? d : track.Length - d;
                    break;
                }
        }
        (s.Track, s.S, s.Facing, s.Speed) = (track.Id, at, fromA ? 1 : -1, 0.0);
        PlaceTrain(v, s);
        return "";
    }

    /// <summary>
    /// Le bout de voie <paramref name="end"/> est bien à sa place à la gare : au bout du quai n° <paramref name="platform"/>,
    /// côté voie (ou au milieu de la dalle pour une voie d'une ancienne partie), à 3 m près.
    /// </summary>
    private bool AtPlatform(Vessel station, int part, DVec3 end, int platform)
    {
        var (center, axis, side, length, width) = StationFrame(station, part);
        var d = end.Normalized() * center.Length() - center;
        if (d.Length() <= 3.0)
            return true;
        var lateral = d.Dot(side) - (width * 0.5 + PlatformTrack + platform * LoopSpacing);
        var along = Math.Abs(d.Dot(axis)) - length * 0.5;
        return Math.Sqrt(lateral * lateral + along * along) <= 3.0;
    }

    /// <summary>Démonte les voies dont une gare a disparu ou bougé (grue, décollage).</summary>
    private void PruneTracks()
    {
        foreach (var t in Tracks.ToList())
        {
            bool Gone(string id, int part, DVec3 end) => !IsJunction(id)
                && (VesselById(id) is not { } station || !AtPlatform(station, part, end, t.Platform));
            var moved = Gone(t.A, t.PartA, t.EndA) || Gone(t.B, t.PartB, t.EndB);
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
        SyncCuttings();
        var running = Trains.ToList()
            .Select(kv => (State: kv.Value, Vessel: VesselById(kv.Key), Loco: VesselById(kv.Key) is { } x ? Locomotive(x) : null))
            .Where(t => t.Vessel is not null && t.Loco is not null && TrackById(t.State.Track) is not null).ToList();
        // Pas communs à tous les trains : en accéléré, aucun ne fait tout son trajet avant que les
        // autres aient bougé (deux trains face à face se traverseraient entre deux signaux).
        var step = Math.Max(1.0, delta / 2000.0);
        _byTrack = Trains.GroupBy(kv => kv.Value.Track).ToDictionary(g => g.Key, g => g.ToList());
        try
        {
            for (var done = 0.0; done < delta - 1e-9;)
            {
                var h = Math.Min(step, delta - done);
                done += h;
                foreach (var (state, vessel, loco) in running)
                {
                    if (loco!.Broken)
                    {
                        // En panne : immobile sur la voie (le canton reste occupé).
                        state.Speed = 0.0;
                        state.State = double.IsNaN(loco.RescueUt)
                            ? "en panne : à réparer à pied (pièces)"
                            : $"en panne : dépanneuse dans {Math.Max(0.0, loco.RescueUt - System.Ut) / 60.0:0} min";
                        continue;
                    }
                    Drive(vessel!, state, loco, h);
                }
            }
        }
        finally
        {
            _byTrack = null;
        }
        foreach (var (state, vessel, _) in running)
            PlaceTrain(vessel!, state);
    }

    /// <summary>Tronçons de voie (100 m) déjà maillés : voie, numéro → point de départ (repère du corps) et modèle.</summary>
    /// <summary>Tronçons de voie dessinés, par voie (sa valeur : une voie retracée, coupée ou courbée en a de nouveaux) et rang.</summary>
    private readonly Dictionary<(Track Track, int Chunk), (DVec3 Anchor, PartModel Model)> _trackChunks = [];
    private const double ChunkLength = 100.0;

    /// <summary>
    /// Bruit des trains proches de l'astronaute ou du vaisseau actif (400 m) : roulement (suivant la
    /// vitesse), crissement des freins quand un train ralentit, et vitesse du plus bruyant (hauteur).
    /// </summary>
    public (double Rolling, double Squeal, double Speed) TrainSound()
    {
        var (rolling, squeal, speed) = (0.0, 0.0, 0.0);
        foreach (var (id, s) in Trains)
        {
            if (VesselById(id) is not { } train || train.RefBody != Vessel.RefBody)
                continue;
            var near = train == Vessel ? 1.0 : Math.Clamp(1.0 - (train.Position - Vessel.Position).Length() / 400.0, 0.0, 1.0);
            var v = Math.Abs(s.Speed);
            var roll = near * near * Math.Min(v / 20.0, 1.0);
            if (roll > rolling)
                (rolling, speed) = (roll, v);
            if (s.Braking)
                squeal = Math.Max(squeal, near * near * Math.Min(v / 5.0, 1.0));
        }
        return (rolling, squeal, speed);
    }

    /// <summary>Bras des sémaphores (0 baissé : arrêt, 1 levé : voie libre), par voie et bout.</summary>
    public Dictionary<(string Track, bool FromA), double> SignalArms { get; } = [];

    /// <summary>Lames des aiguilles : angle (rad) vers la voie réglée, par aiguillage.</summary>
    public Dictionary<string, double> SwitchBlades { get; } = [];

    private long _lastTrackFrame;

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
                var mid = ArcPoint(t, Math.Min((c + 0.5) * ChunkLength, length));
                if ((mid - camBody).Length() > 2_600.0)
                    continue;
                if (!_trackChunks.TryGetValue((t, c), out var chunk))
                {
                    var (s0, s1) = (c * ChunkLength, Math.Min((c + 1) * ChunkLength, length));
                    var anchor = TrackPoint(t, s0);
                    var points = new List<DVec3>();
                    var ups = new List<DVec3>();
                    var profile = ProfileOf(t);
                    var clearance = profile is null ? null : new List<double>();
                    for (var x = s0; x < s1 + 1.0; x += 2.0)
                    {
                        var at = TrackPoint(t, Math.Min(x, s1));
                        points.Add(at - anchor);
                        ups.Add(at.Normalized());
                        clearance?.Add(profile!.Clearance(Math.Min(x, s1)));
                    }
                    chunk = (anchor, PartModel.TrackChunk(points, ups, clearance, s0, t.Electrified));
                    _trackChunks[(t, c)] = chunk;
                }
                VesselMesh.AddStatic(scene, chunk.Model, bodyAbs + frame.ToInertial(chunk.Anchor) - camPos, turn);
            }
        }
        var live = all.ToHashSet();
        foreach (var gone in _trackChunks.Keys.Where(k => !live.Contains(k.Track)).ToList())
            _trackChunks.Remove(gone);

        // Animations des signaux et des aiguilles : pas de temps réel (indépendant de l'accéléré).
        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
        var step = _lastTrackFrame == 0 ? 0.0 : Math.Min((now - _lastTrackFrame) / (double)global::System.Diagnostics.Stopwatch.Frequency, 0.1);
        _lastTrackFrame = now;

        // Signaux à l'entrée de chaque canton (nos voies) : rouge s'il est occupé, vert s'il est libre ;
        // le bras du sémaphore se lève (voie libre) ou s'abaisse (fermé) en une seconde et demie.
        foreach (var t in Tracks.Where(t => t.Body == body.Id))
        {
            foreach (var fromA in new[] { true, false })
            {
                var red = BlockedFrom(t, fromA);
                var length = t.Length;
                var s = fromA ? Math.Min(SignalSetback, length * 0.5) : Math.Max(length - SignalSetback, length * 0.5);
                var at = TrackPoint(t, s);
                if ((at - camBody).Length() > 2_500.0)
                    continue;
                var node = TrackPoint(t, fromA ? 0.0 : length);
                var up = at.Normalized();
                var outward = node - at; // face aux trains qui entrent par ce bout
                outward = (outward - up * outward.Dot(up)).Normalized();
                var side = up.Cross(outward).Normalized();
                var basis = DQuat.FromBasis(side, up, outward);
                var foot = at + side * 2.6 - up * RailTop;
                if (t.Electrified)
                {
                    // Ligne électrifiée : signal lumineux (rouge / vert), pas de sémaphore.
                    VesselMesh.AddModel(scene, PartModel.LightSignal(!red), bodyAbs + frame.ToInertial(foot) - camPos, (turn * basis).Normalized());
                    continue;
                }
                VesselMesh.AddModel(scene, PartModel.Signal(!red), bodyAbs + frame.ToInertial(foot) - camPos, (turn * basis).Normalized());
                var arm = SignalArms.TryGetValue((t.Id, fromA), out var a) ? a : (red ? 0.0 : 1.0);
                arm = red ? Math.Max(arm - step / 1.5, 0.0) : Math.Min(arm + step / 1.5, 1.0);
                SignalArms[(t.Id, fromA)] = arm;
                var pivot = foot + basis.Rotate(PartModel.SignalArmPivot);
                var raise = DQuat.FromAxisAngle(DVec3.UnitZ, arm * Math.PI / 4.0);
                VesselMesh.AddModel(scene, PartModel.SignalArm(), bodyAbs + frame.ToInertial(pivot) - camPos, (turn * basis * raise).Normalized());
            }
        }
        foreach (var j in Junctions.Where(j => j.Body == body.Id && (j.Position - camBody).Length() < 2_500.0))
        {
            if (TracksAt(j.Id).FirstOrDefault() is not { } first)
                continue;
            var up = j.Position.Normalized();
            var along = Leaving(first, j.Id);
            along = (along - up * along.Dot(up)).Normalized();
            var side = up.Cross(along).Normalized(); // à côté de la voie, pas dessus
            var basis = DQuat.FromBasis(side, up, along);
            VesselMesh.AddModel(scene, PartModel.PointMachine(), bodyAbs + frame.ToInertial(j.Position + side * 3.0 - up * RailTop) - camPos,
                (turn * basis).Normalized());
            // Aiguilles : les lames pivotent vers la voie où l'aiguillage est réglé (une seconde pour basculer).
            var route = SwitchSet.TryGetValue(j.Id, out var set) && TrackById(set) is { } chosen ? chosen : SwitchRoute(j.Id, first) ?? first;
            var toward = Leaving(route, j.Id);
            toward = (toward - up * toward.Dot(up)).Normalized();
            var wanted = route == first ? 0.0 : Math.Clamp(Math.Atan2(toward.Dot(side), toward.Dot(along)), -0.25, 0.25);
            var yaw = SwitchBlades.TryGetValue(j.Id, out var y) ? y : wanted;
            yaw = wanted > yaw ? Math.Min(yaw + step * 0.25, wanted) : Math.Max(yaw - step * 0.25, wanted);
            SwitchBlades[j.Id] = yaw;
            var bladeAxis = DQuat.FromAxisAngle(up, yaw) * basis;
            VesselMesh.AddModel(scene, PartModel.SwitchBlades(), bodyAbs + frame.ToInertial(j.Position - up * 0.04) - camPos,
                (turn * bladeAxis).Normalized());
        }
    }
}
