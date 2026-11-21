using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Gares déplaçables (leurs voies suivent) et liaison automatique de deux gares, à n'importe quelle
/// distance : tracé qui sort dans l'axe des quais puis cherche sur le relief le chemin le moins
/// pentu (A* sur une grille du terrain), posé en voies courbes par des jalons.
/// </summary>
public sealed partial class Game
{
    /// <summary>Portée de la liaison automatique entre deux gares (m).</summary>
    public const double AutoRouteRange = 300_000.0;

    /// <summary>Écart minimal entre deux jalons d'une ligne à grande vitesse (m) et surcoût de sa construction.</summary>
    public const double HighSpeedSpacing = 2_000.0, HighSpeedCostFactor = 1.5;

    /// <summary>Pente que le tracé automatique cherche à ne pas dépasser, et pente qu'il ne prend qu'en dernier recours.</summary>
    public const double RouteGrade = 0.04, RouteMaxGrade = 0.10;

    /// <summary>Ligne droite dans l'axe des quais à la sortie d'une gare, avant le premier virage (m, au-delà de la gorge).</summary>
    public const double RouteExit = 300.0;

    /// <summary>Hors de portée de construction du vaisseau actif : "" ou la raison du refus.</summary>
    /// <summary>
    /// Construction depuis la carte du réseau : n'importe où sur l'astre du vaisseau actif, à moins de
    /// <see cref="AutoRouteRange"/> d'une gare ou d'une colonie posée (d'où partira la voie) ; "" ou la raison du refus.
    /// </summary>
    public string OutOfMapReach(DVec3 ground)
    {
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, System.Ut);
        var anchors = new[] { Vessel }.Concat(Others).Where(o => o.RefBody == body && o.Landed && !o.IsDebris
            && (StationPart(o) is not null || o.Parts.Any(p => p.Module("colony") is not null || p.Module<StorageModule>() is not null)));
        var nearest = anchors.Select(o => Math.Acos(Math.Clamp(frame.ToBody(o.Position).Normalized().Dot(ground.Normalized()), -1.0, 1.0)) * body.Radius)
            .DefaultIfEmpty(double.PositiveInfinity).Min();
        return nearest > AutoRouteRange
            ? double.IsInfinity(nearest) ? $"Aucune gare ni colonie posée sur {body.Name} : commence par une base."
              : $"Trop loin : {nearest / 1000.0:0} km de la gare ou colonie la plus proche (au plus {AutoRouteRange / 1000.0:0} km)."
            : "";
    }

    private string OutOfReach(DVec3 ground)
    {
        var body = Vessel.RefBody;
        var here = BodyFrame.At(body, System.Ut).ToBody(Vessel.Position);
        var distance = Math.Acos(Math.Clamp(here.Normalized().Dot(ground.Normalized()), -1.0, 1.0)) * body.Radius;
        return distance > StationBuildRange
            ? $"Trop loin : {distance / 1000.0:0.0} km (portée {StationBuildRange / 1000.0:0} km autour de {Vessel.Name})."
            : "";
    }

    /// <summary>
    /// Déplace une gare ou un dépôt posé au point <paramref name="ground"/>, quai au cap <paramref name="heading"/> :
    /// ses voies (et la gorge d'entrée d'une gare à plusieurs quais) suivent, les trains à quai aussi.
    /// En carrière, les mètres de voie en plus se paient. "" ou la raison du refus.
    /// </summary>
    public string MoveStation(Vessel v, DVec3 ground, double heading, bool fromMap = false)
    {
        if (StationPart(v) is not { } part || !v.Landed || OnTrack(v) || IsCarried(v))
            return "Seule une gare ou un dépôt posé se déplace.";
        if (v.Parts.Count > 1)
            return "Seules les gares et les dépôts construits seuls se déplacent (pas une base entière).";
        if (v.RefBody != Vessel.RefBody)
            return "La gare est sur un autre astre.";
        if ((fromMap ? OutOfMapReach(ground) : OutOfReach(ground)) is { Length: > 0 } far)
            return far;
        var touching = Tracks.Where(t => t.A == v.Id || t.B == v.Id).ToList();
        // Gorges d'entrée : aiguillages où arrivent plusieurs voies à quai de cette gare.
        var throats = touching.Select(t => t.Other(v.Id)).Where(IsJunction).GroupBy(id => id)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var affected = touching.Union(throats.SelectMany(TracksAt)).Distinct().ToList();
        if (affected.Any(t => TrainsOn(t.Id).Any(kv => Math.Abs(kv.Value.Speed) > 0.1)))
            return "Un train roule sur une voie de la gare : attends qu'il soit arrêté.";

        var (oldPosition, oldAttitude) = (v.Position, v.Attitude);
        var oldGround = BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position);
        v.Attitude = StationAttitude(v.RefBody, ground, heading);
        PlaceOnGround(v, ground);

        var moved = new Dictionary<string, Track>();
        var newJunctions = new List<Junction>();
        Track Current(Track t) => moved.GetValueOrDefault(t.Id, t);
        foreach (var throatId in throats)
        {
            var line = TracksAt(throatId).Where(t => t.Other(throatId) != v.Id).ToList();
            var platforms = TracksAt(throatId).Where(t => t.Other(throatId) == v.Id)
                .OrderBy(t => t.Platform).ThenBy(t => t.Offset).ToList();
            var toward = line.Count > 0 ? (line[0].A == throatId ? line[0].EndB : line[0].EndA) : oldGround;
            var (entry, outward) = StationThroat(v, part, toward, throatId);
            if (Junctions.FirstOrDefault(j => j.Id == throatId) is { } old)
                newJunctions.Add(old with { Position = entry.Position });
            foreach (var t in line)
                moved[t.Id] = t.B == throatId ? t with { EndB = entry.Position, TanB = -outward } : t with { EndA = entry.Position, TanA = outward };
            for (var q = 0; q < platforms.Count; q++)
            {
                var t = platforms[q];
                var end = PlatformEnd(v, part, toward, q);
                moved[t.Id] = t.B == v.Id
                    ? t with { EndA = entry.Position, EndB = end, TanA = -outward, TanB = -outward, Offset = 0.0, OpenAtB = false, Platform = q }
                    : t with { EndA = end, EndB = entry.Position, TanA = outward, TanB = outward, Offset = 0.0, OpenAtB = false, Platform = q };
            }
        }
        foreach (var t in touching.Where(t => !throats.Contains(t.Other(v.Id))))
        {
            var other = t.A == v.Id ? t.EndB : t.EndA;
            var end = PlatformEnd(v, part, other, t.Platform);
            var axis = StationAxis(v, part);
            moved[t.Id] = t.A == v.Id
                ? t with { EndA = end, TanA = Oriented(axis, end, other), Offset = 0.0, OpenAtB = false }
                : t with { EndB = end, TanB = Oriented(axis, other, end), Offset = 0.0, OpenAtB = false };
        }

        string Undo(string why)
        {
            v.Attitude = oldAttitude;
            PlaceOnGround(v, oldGround);
            v.Position = oldPosition;
            return why;
        }
        foreach (var t in moved.Values)
            if (t.Length < 15.0 || t.Length > RailNetwork.MaxLength)
                return Undo($"La voie vers {NodeName(t.A == v.Id ? t.B : t.A)} ferait {Distance(t.Length)}.");
        var extra = moved.Values.Sum(t => t.Length) - affected.Sum(t => t.Length);
        if (PaysColonies && extra > 0.0)
        {
            var cost = extra * RailNetwork.CostPerMeter;
            var group = ConstructionSupply();
            if (ColonyEconomy.Available(group, Resources.Materials) < cost)
                return Undo($"Matériaux insuffisants : {cost / 1000.0:0.0} t pour {Distance(extra)} de voie en plus.");
            ColonyEconomy.Take(group, Resources.Materials, cost);
        }

        // Trains arrêtés : ceux à quai gardent leur place au quai, les autres leur abscisse.
        var keep = new List<(TrainState State, Vessel Train, bool FromB, double D)>();
        foreach (var t in affected)
            foreach (var (id, state) in TrainsOn(t.Id).ToList())
                if (VesselById(id) is { } train)
                    keep.Add((state, train, t.B == v.Id, t.B == v.Id ? t.Length - state.S : state.S));
        foreach (var t in affected)
            Tracks[Tracks.FindIndex(x => x.Id == t.Id)] = Current(t);
        foreach (var j in newJunctions)
            Junctions[Junctions.FindIndex(x => x.Id == j.Id)] = j;
        foreach (var (state, train, fromB, d) in keep)
            if (TrackById(state.Track) is { } t)
            {
                state.S = Math.Clamp(fromB ? t.Length - d : d, 0.0, t.Length);
                state.Route.Clear();
                PlaceTrain(train, state);
            }
        Log($"{v.Name} déplacée{(touching.Count > 0 ? " : ses voies suivent" : "")}");
        return "";
    }

    /// <summary>Gares posées sur le même astre que <paramref name="v"/>, pas encore reliées à elle par une voie directe, à portée de liaison automatique.</summary>
    public IEnumerable<(Vessel Other, double Distance)> StationsToLink(Vessel v)
    {
        if (!v.Landed || StationPart(v) is not { } part)
            yield break;
        var here = PartOnBody(v, part);
        foreach (var o in new[] { Vessel }.Concat(Others))
        {
            if (o == v || o.IsDebris || !o.Landed || o.RefBody != v.RefBody || OnTrack(o) || IsCarried(o) || StationPart(o) is not { } op)
                continue;
            if (Linked(v, o))
                continue;
            var there = PartOnBody(o, op);
            var d = Math.Acos(Math.Clamp(here.Normalized().Dot(there.Normalized()), -1.0, 1.0)) * here.Length();
            if (d <= AutoRouteRange && d > 20.0)
                yield return (o, d);
        }
    }

    /// <summary>Une ligne va de <paramref name="a"/> à <paramref name="b"/> sans passer par une autre gare (par des jalons et des aiguillages).</summary>
    public bool Linked(Vessel a, Vessel b)
    {
        var seen = new HashSet<string> { a.Id };
        var todo = new Queue<string>([a.Id]);
        while (todo.TryDequeue(out var node))
            foreach (var t in TracksAt(node))
            {
                var next = t.Other(node);
                if (next == b.Id)
                    return true;
                if (IsJunction(next) && seen.Add(next))
                    todo.Enqueue(next);
            }
        return false;
    }

    /// <summary>
    /// Relie deux gares par une voie tracée toute seule : sortie dans l'axe des quais, puis le chemin le
    /// moins pentu sur le relief (jalons aux virages). Les deux gares n'ont pas besoin d'être en vue. "" ou la raison du refus.
    /// </summary>
    public string LinkStations(Vessel from, Vessel to, bool highSpeed = false)
    {
        if (StationPart(from) is not { } pf || StationPart(to) is not { } pt)
            return "Il faut une gare à chaque bout.";
        if (from == to)
            return "Une voie relie deux gares différentes.";
        if (!from.Landed || !to.Landed)
            return "Les deux gares doivent être posées.";
        if (from.RefBody != to.RefBody)
            return "Les deux gares doivent être sur le même astre.";
        if (Linked(from, to))
            return "Ces deux gares sont déjà reliées.";
        if (!Researched("rail"))
            return "Il faut d'abord la recherche « Chemin de fer » (fenêtre Recherche).";
        if (AutoRoute(from, pf, to, pt, out var why, highSpeed) is not { } route)
            return why;
        return LayTrackVia(from, route, to, null, graded: true, highSpeed);
    }

    /// <summary>Tracé automatique prévu entre deux gares (rien n'est construit) : jalons, tronçons, longueur, pente la plus forte sur 200 m, coût.</summary>
    public sealed record LinkPlan(string From, string To, List<DVec3> Waypoints, List<Track> Route, double Length, double MaxGrade, double Cost,
        bool HighSpeed = false);

    /// <summary>Aperçu de la liaison automatique (affiché dans la scène et sur la carte du réseau), sinon null.</summary>
    public LinkPlan? PlannedLink { get; set; }

    /// <summary>Calcule le tracé automatique de <paramref name="from"/> à <paramref name="to"/> sans le construire ; null et la raison si impossible.</summary>
    public LinkPlan? PlanLink(Vessel from, Vessel to, out string why, bool highSpeed = false)
    {
        why = "";
        if (StationPart(from) is not { } pf || StationPart(to) is not { } pt || from == to || from.RefBody != to.RefBody)
        {
            why = "Il faut deux gares posées sur le même astre.";
            return null;
        }
        if (Linked(from, to))
        {
            why = "Ces deux gares sont déjà reliées.";
            return null;
        }
        if (AutoRoute(from, pf, to, pt, out why, highSpeed) is not { } waypoints)
            return null;
        var route = PlanRoute(from, waypoints, to, PartOnBody(to, pt), null, graded: true, highSpeed);
        var length = route.Sum(t => t.Length);
        // Pente sur 200 m (les petites bosses du relief n'y comptent pas).
        var grade = 0.0;
        foreach (var t in route)
            for (var x = 0.0; x + 200.0 <= t.Length; x += 50.0)
                grade = Math.Max(grade, Math.Abs(TrackPoint(t, x + 200.0).Length() - TrackPoint(t, x).Length()) / 200.0);
        return new LinkPlan(from.Id, to.Id, waypoints, route, length, grade,
            PaysColonies ? length * RailNetwork.CostPerMeter * (highSpeed ? HighSpeedCostFactor : 1.0) : 0.0, highSpeed);
    }

    /// <summary>Construit le tracé prévu (celui de l'aperçu) ; "" ou la raison du refus.</summary>
    public string BuildLink(LinkPlan plan)
    {
        if (VesselById(plan.From) is not { } from || VesselById(plan.To) is not { } to)
            return "Une des deux gares a disparu.";
        if (Linked(from, to))
            return "Ces deux gares sont déjà reliées.";
        if (!Researched("rail"))
            return "Il faut d'abord la recherche « Chemin de fer » (fenêtre Recherche).";
        var why = LayTrackVia(from, plan.Waypoints, to, null, graded: true, plan.HighSpeed);
        if (why.Length == 0 && PlannedLink == plan)
            PlannedLink = null;
        return why;
    }

    /// <summary>
    /// Jalons du tracé automatique de la gare <paramref name="from"/> à la gare <paramref name="to"/> (points du sol,
    /// repère du corps), vide pour deux gares toutes proches (une seule courbe) ; null et la raison si impossible.
    /// </summary>
    public List<DVec3>? AutoRoute(Vessel from, int partFrom, Vessel to, int partTo, out string why, bool highSpeed = false)
    {
        why = "";
        if (GroundFor(from.RefBody)?.Field is not { } field)
        {
            why = "Relief inconnu sur cet astre.";
            return null;
        }
        var (a, b) = (PartOnBody(from, partFrom), PartOnBody(to, partTo));
        var distance = Math.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1.0, 1.0)) * field.Radius;
        if (distance > AutoRouteRange)
        {
            why = $"Trop loin : {distance / 1000.0:0} km (au plus {AutoRouteRange / 1000.0:0} km).";
            return null;
        }
        if (distance < 2.0 * (RouteExit + ThroatDistance) + 200.0)
            return [];
        var exitA = RouteExitPoint(from, partFrom, b);
        var exitB = RouteExitPoint(to, partTo, a);
        var path = TerrainPath(field, exitA, exitB, highSpeed ? 3.0 : 1.0);

        // Sortie de chaque gare, virages du chemin, entrée de l'autre ; au moins 80 m entre deux jalons
        // (2 km sur une ligne à grande vitesse : courbes de grand rayon, le profil nivelé passe le relief
        // en pont ou en tunnel), au plus 40 km (un tronçon fait au plus 50 km).
        var spacing = highSpeed ? HighSpeedSpacing : 80.0;
        var dirs = new List<DVec3> { exitA };
        foreach (var p in path.Skip(1).SkipLast(1))
            if (Math.Acos(Math.Clamp(dirs[^1].Dot(p), -1.0, 1.0)) * field.Radius >= spacing)
                dirs.Add(p);
        while (dirs.Count > 1 && Math.Acos(Math.Clamp(dirs[^1].Dot(exitB), -1.0, 1.0)) * field.Radius < spacing)
            dirs.RemoveAt(dirs.Count - 1);
        dirs.Add(exitB);
        var points = new List<DVec3> { dirs[0] };
        for (var i = 1; i < dirs.Count; i++)
        {
            var span = Math.Acos(Math.Clamp(dirs[i - 1].Dot(dirs[i]), -1.0, 1.0)) * field.Radius;
            var cuts = (int)Math.Ceiling(span / 40_000.0);
            for (var k = 1; k < cuts; k++)
                points.Add((dirs[i - 1] * (1.0 - (double)k / cuts) + dirs[i] * ((double)k / cuts)).Normalized());
            points.Add(dirs[i]);
        }
        // Jalons à la hauteur du profil lissé de la ligne : ponts sur les creux, tranchées sous les bosses.
        return GradeWaypoints(from, to, [.. points.Select(d => d * (field.Radius + field.Height(d)))], field);
    }

    /// <summary>Sortie d'une gare (direction, repère du corps) : dans l'axe du faisceau des quais, côté <paramref name="toward"/>, au-delà de la gorge.</summary>
    private DVec3 RouteExitPoint(Vessel v, int part, DVec3 toward)
    {
        var (center, axis, side, length, width) = StationFrame(v, part);
        var outward = Oriented(axis, center, toward);
        var middle = width * 0.5 + PlatformTrack + (Platforms(v) - 1) * 0.5 * LoopSpacing;
        return (center + outward * (length * 0.5 + ThroatDistance + RouteExit) + side * middle).Normalized();
    }

    /// <summary>
    /// Chemin le moins coûteux sur le relief de <paramref name="start"/> à <paramref name="goal"/> (directions
    /// unitaires) : A* sur une grille d'environ 150 mailles dans la longueur, chaque pas coûtant sa longueur
    /// majorée selon sa pente (doublée à <see cref="RouteGrade"/>, prohibitive au-delà de <see cref="RouteMaxGrade"/>),
    /// puis simplifié (Douglas-Peucker) en virages. Renvoie les directions du chemin, bouts compris.
    /// </summary>
    public static List<DVec3> TerrainPath(TerrainField field, DVec3 start, DVec3 goal, double gradeTolerance = 1.0)
    {
        var radius = field.Radius;
        var o = start.Normalized();
        var ex = TrackCurve.Horizontal(o, goal - o);
        var ey = o.Cross(ex).Normalized();
        DVec3 Dir(double x, double y) => (o + ex * (x / radius) + ey * (y / radius)).Normalized();
        var g = goal.Normalized() / goal.Normalized().Dot(o) - o;
        var (gx, gy) = (g.Dot(ex) * radius, g.Dot(ey) * radius);
        var length = Math.Sqrt(gx * gx + gy * gy);

        var cell = Math.Clamp(length / 150.0, 20.0, 2000.0);
        var margin = Math.Max(0.3 * length, 400.0);
        var (x0, y0) = (Math.Min(0.0, gx) - margin, Math.Min(0.0, gy) - margin);
        var nx = (int)Math.Ceiling((Math.Abs(gx) + 2.0 * margin) / cell) + 1;
        var ny = (int)Math.Ceiling((Math.Abs(gy) + 2.0 * margin) / cell) + 1;
        var heights = new double[nx * ny];
        Array.Fill(heights, double.NaN);
        double Height(int i)
        {
            if (double.IsNaN(heights[i]))
                heights[i] = field.Height(Dir(x0 + i % nx * cell, y0 + i / nx * cell));
            return heights[i];
        }
        int Cell(double x, double y) =>
            Math.Clamp((int)Math.Round((y - y0) / cell), 0, ny - 1) * nx + Math.Clamp((int)Math.Round((x - x0) / cell), 0, nx - 1);
        var (from, to) = (Cell(0.0, 0.0), Cell(gx, gy));
        double Remaining(int i)
        {
            var (dx, dy) = (i % nx - to % nx, i / nx - to / nx);
            return Math.Sqrt(dx * dx + dy * dy) * cell;
        }

        // Seize directions (pas de cavalier compris) : virages de 27° au plus fin.
        (int X, int Y)[] steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1),
            (2, 1), (2, -1), (-2, 1), (-2, -1), (1, 2), (1, -2), (-1, 2), (-1, -2)];
        var cost = new double[nx * ny];
        Array.Fill(cost, double.PositiveInfinity);
        var came = new int[nx * ny];
        Array.Fill(came, -1);
        var done = new bool[nx * ny];
        var open = new PriorityQueue<int, double>();
        cost[from] = 0.0;
        open.Enqueue(from, Remaining(from));
        while (open.TryDequeue(out var cur, out _))
        {
            if (done[cur])
                continue;
            done[cur] = true;
            if (cur == to)
                break;
            var (cx, cy) = (cur % nx, cur / nx);
            foreach (var (sx, sy) in steps)
            {
                var (x, y) = (cx + sx, cy + sy);
                if (x < 0 || y < 0 || x >= nx || y >= ny)
                    continue;
                var next = y * nx + x;
                if (done[next])
                    continue;
                var step = Math.Sqrt(sx * sx + sy * sy) * cell;
                // Ligne à grande vitesse : pente tolérée plus forte (ponts et tunnels du profil nivelé), chemin plus droit.
                var grade = Math.Abs(Height(next) - Height(cur)) / step / gradeTolerance;
                var c = step * (1.0 + grade / RouteGrade * (grade / RouteGrade)) + (grade > RouteMaxGrade ? step * 50.0 : 0.0);
                if (cost[cur] + c >= cost[next])
                    continue;
                cost[next] = cost[cur] + c;
                came[next] = cur;
                open.Enqueue(next, cost[next] + Remaining(next));
            }
        }

        // Chemin de la grille, bouts exacts, puis virages seulement.
        var cells = new List<(double X, double Y)>();
        for (var i = to; i >= 0 && i != from; i = came[i])
            cells.Add((x0 + i % nx * cell, y0 + i / nx * cell));
        cells.Reverse();
        var path = new List<(double X, double Y)> { (0.0, 0.0) };
        path.AddRange(cells.Count > 0 ? cells.Take(cells.Count - 1) : []);
        path.Add((gx, gy));
        var kept = Simplify(path, cell * 0.9);
        return [.. kept.Select(p => p == kept[0] ? o : p == kept[^1] ? goal.Normalized() : Dir(p.X, p.Y))];
    }

    /// <summary>Douglas-Peucker : points d'une ligne brisée à plus de <paramref name="tolerance"/> de la corde gardés.</summary>
    private static List<(double X, double Y)> Simplify(List<(double X, double Y)> line, double tolerance)
    {
        if (line.Count < 3)
            return line;
        var (a, b) = (line[0], line[^1]);
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var len = Math.Max(Math.Sqrt(dx * dx + dy * dy), 1e-9);
        var (worst, at) = (0.0, 0);
        for (var i = 1; i < line.Count - 1; i++)
        {
            var d = Math.Abs((line[i].X - a.X) * dy - (line[i].Y - a.Y) * dx) / len;
            if (d > worst)
                (worst, at) = (d, i);
        }
        if (worst <= tolerance)
            return [a, b];
        var left = Simplify(line[..(at + 1)], tolerance);
        var right = Simplify(line[at..], tolerance);
        return [.. left, .. right.Skip(1)];
    }
}
