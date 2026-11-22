using System.Text.Json.Nodes;
using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Centre spatial d'un seul tenant (format « apoapsis-centre », projet space_center :
/// data/models/centres/&lt;id&gt;/center.json et ses GLB) : bâtiments, pas de tir, piste,
/// couloirs et passerelles, posés sur un site de lancement.
///
/// Repère du centre (celui des fichiers) : X = est, Y = haut, Z = sud, mètres, origine au sol
/// du centre de contrôle. Il est posé sur le plan tangent au milieu de son sol (la courbure ne
/// fait que quelques centimètres aux bords), tourné pour que son ancre « Pad » tombe sur la
/// verticale du site : le lanceur part de là, à la hauteur du socle.
///
/// Collisions : les surfaces marchables (walk.glb) servent de sol (un point jusqu'à 90 cm sous
/// la surface y est encore repoussé ; la marche à pied, elle, monte 50 cm au plus) et les obstacles (solids.glb, pavés) de volumes pleins ; la distance signée
/// au centre s'ajoute à celle du relief (<see cref="TerrainField.GroundDistance"/>), si bien
/// que vaisseaux et astronautes s'y posent et y marchent comme sur le sol.
/// </summary>
public sealed class SpaceCenter : TerrainField.IStructure
{
    public const string Folder = "centres";
    /// <summary>Surface encore reconnue comme support sous les pieds enfoncés (m) : au-delà
    /// d'une marche (la marche à pied monte 50 cm au plus), pour qu'un pas physique long (première
    /// image, à-coup) n'enfonce pas un astronaute à travers le plancher.</summary>
    private const double SupportReach = 0.9;
    private const double Cell = 4.0;

    public string Id { get; }
    public string Name { get; private set; } = "";

    /// <summary>Ancres : position et direction, repère du centre.</summary>
    public Dictionary<string, (DVec3 Position, DVec3 Forward)> Anchors { get; } = [];

    /// <summary>Halls et scène du jeu qu'ils ouvrent (atelier, hangar, centre, reseau).</summary>
    public List<(string Anchor, string Scene)> Entries { get; } = [];

    public (DVec3 Position, double Radius)? Pad { get; private set; }
    public (DVec3 A, DVec3 B, double Width)? Runway { get; private set; }

    /// <summary>Rectangle du sol (X, Z) du centre.</summary>
    public (double X0, double Z0, double X1, double Z1) Ground { get; private set; }

    private sealed class Model(string file, DVec3 min, DVec3 max, bool interior)
    {
        public string File { get; } = file;
        public DVec3 Min { get; } = min;
        public DVec3 Max { get; } = max;
        public bool Interior { get; } = interior;
        public PartModel? Mesh;
        public PartModel? GlassMesh;

        /// <summary>Bras d'accès de l'équipage (nœud Pad.CrewArm), dessiné à part pour pivoter, et son axe (côté tour).</summary>
        public PartModel? Arm;
        public DVec3 ArmPivot;

        /// <summary>Triangles horizontaux opaques (planchers, plafonds, toits), par case de 4 m.</summary>
        public float[] Flat = [];
        public Dictionary<(int, int), List<int>> FlatCells = [];
    }

    private readonly List<Model> _models = [];

    /// <summary>Modèles du centre (fichier sans dossier ni extension : « mcc », « vab »…) et leurs bornes.</summary>
    public IEnumerable<(string Name, DVec3 Min, DVec3 Max)> Footprints =>
        _models.Select(m => (Path.GetFileNameWithoutExtension(m.File), m.Min, m.Max));
    private readonly List<(DVec3 P, float R, float G, float B, double Size)> _lights = [];

    // collisions : triangles marchables et pavés, rangés par case de 4 m (X, Z)
    private float[] _walk = [];
    private bool[] _walkUp = []; // face tournée vers le haut (plancher) ; sinon sous-face (plafond)
    private readonly Dictionary<(int, int), List<int>> _walkCells = [];
    private readonly List<(DVec3 Min, DVec3 Max)> _boxes = [];

    /// <summary>Nœuds masqués des modèles (préfixes de nom) : mobilier remplacé par le jeu.</summary>
    private string[] _hidden = [];

    /// <summary>
    /// Remplace un mobilier : masque les nœuds dont le nom commence par un des
    /// <paramref name="hiddenPrefixes"/>, retire les obstacles contenus dans <paramref name="clear"/>
    /// et ajoute <paramref name="boxes"/> (repère du centre).
    /// </summary>
    public void Refurnish(string[] hiddenPrefixes, (DVec3 Min, DVec3 Max) clear, IEnumerable<(DVec3 Min, DVec3 Max)> boxes)
    {
        _hidden = hiddenPrefixes;
        foreach (var m in _models)
            (m.Mesh, m.GlassMesh) = (null, null);
        static bool Inside((DVec3 Min, DVec3 Max) b, (DVec3 Min, DVec3 Max) z) =>
            b.Min.X >= z.Min.X && b.Max.X <= z.Max.X && b.Min.Y >= z.Min.Y && b.Max.Y <= z.Max.Y && b.Min.Z >= z.Min.Z && b.Max.Z <= z.Max.Z;
        var kept = _boxes.Where(b => !Inside(b, clear)).Concat(boxes).ToList();
        _boxes.Clear();
        _boxCells.Clear();
        foreach (var (min, max) in kept)
        {
            var index = _boxes.Count;
            _boxes.Add((min, max));
            foreach (var key in CellsOf(min.X, max.X, min.Z, max.Z))
                (_boxCells.TryGetValue(key, out var l) ? l : _boxCells[key] = []).Add(index);
        }
    }

    /// <summary>Nœud du bras d'accès de l'équipage, qui pivote vers la tour au lancement.</summary>
    private const string CrewArmNode = "Pad.CrewArm";

    /// <summary>
    /// Ouverture du bras d'accès de l'équipage : 0 contre le lanceur, 1 replié vers la tour (le jeu le mène à
    /// l'allumage).
    /// </summary>
    public double CrewArmSwing { get; set; }

    /// <summary>Maillage d'un modèle (vitrages à part), sans les nœuds masqués ; le bras d'accès part dans <paramref name="m"/>.</summary>
    private PartModel BuildMesh(Models.ImportedModel source, Model? m = null)
    {
        var mesh = source.Mesh;
        if (m is not null && source.Subtrees.TryGetValue(CrewArmNode, out var arm) && arm.Count > 0)
        {
            // Le bras sort du maillage fixe ; son axe est son bout le plus éloigné du pas de tir (côté tour).
            var inArm = new bool[mesh.Positions.Count];
            Array.Fill(inArm, true, arm.First, arm.Count);
            m.Arm = SplitGlass(Models.ModelLibrary.Place(mesh, new DVec3(1.0, 1.0, 1.0), DQuat.Identity, DVec3.Zero, keep: inArm));
            var pad = Anchors.TryGetValue("Pad", out var a) ? a.Position : DVec3.Zero;
            var far = Enumerable.Range(arm.First, arm.Count).Select(i => mesh.Positions[i])
                .MaxBy(p => new DVec3(p.X - pad.X, 0.0, p.Z - pad.Z).Length());
            m.ArmPivot = far;
            var rest = new bool[mesh.Positions.Count];
            Array.Fill(rest, true);
            Array.Fill(rest, false, arm.First, arm.Count);
            mesh = Models.ModelLibrary.Place(mesh, new DVec3(1.0, 1.0, 1.0), DQuat.Identity, DVec3.Zero, keep: rest);
        }
        if (_hidden.Length > 0)
        {
            var keep = new bool[mesh.Positions.Count];
            Array.Fill(keep, true);
            var any = false;
            foreach (var (name, (first, count)) in source.Subtrees)
                if (_hidden.Any(h => name.StartsWith(h, StringComparison.Ordinal)))
                {
                    Array.Fill(keep, false, first, count);
                    any = true;
                }
            if (any)
                mesh = Models.ModelLibrary.Place(mesh, new DVec3(1.0, 1.0, 1.0), DQuat.Identity, DVec3.Zero, keep: keep);
        }
        return SplitGlass(mesh);
    }
    private readonly Dictionary<(int, int), List<int>> _boxCells = [];
    private double _top;

    // pose sur le corps (repère du corps) : point tangent, base est / haut / sud
    private DVec3 _tangent, _east, _up, _south;
    private DVec3 _groundCenter;
    private double _radius;
    private double _level;

    private SpaceCenter(string id) => Id = id;

    /// <summary>Hauteur du point le plus haut du centre au-dessus de son sol (m).</summary>
    public double Top => _top;

    /// <summary>Lit data/models/centres/&lt;id&gt;/center.json ; null s'il manque ou n'est pas lisible.</summary>
    public static SpaceCenter? Load(string id)
    {
        var dir = $"{Folder}/{id}/";
        if (Models.ModelLibrary.PathOf(dir + "center.json") is not { } path)
            return null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject j || (string?)j["format"] != "apoapsis-centre")
                return null;
            var c = new SpaceCenter(id) { Name = (string?)j["name"] ?? id };
            static DVec3 V(JsonNode? n) => n is JsonArray { Count: >= 3 } a ? new DVec3((double)a[0]!, (double)a[1]!, (double)a[2]!) : DVec3.Zero;
            var g = j["ground"]!;
            c.Ground = ((double)g["min"]![0]!, (double)g["min"]![1]!, (double)g["max"]![0]!, (double)g["max"]![1]!);
            foreach (var m in j["models"]!.AsArray().OfType<JsonObject>())
            {
                var b = m["bounds"]!.AsArray();
                c._models.Add(new Model(dir + (string)m["file"]!, V(b[0]), V(b[1]), (bool?)m["interior"] ?? false));
                c._top = Math.Max(c._top, V(b[1]).Y);
            }
            foreach (var (name, a) in j["anchors"]!.AsObject())
                c.Anchors[name] = (V(a!["position"]), V(a["forward"]));
            if (j["pad"] is JsonObject pad)
                c.Pad = (V(pad["position"]), (double?)pad["radius"] ?? 50.0);
            if (j["runway"] is JsonObject rw && rw["ends"] is JsonArray ends && ends.Count == 2)
                c.Runway = (V(ends[0]), V(ends[1]), (double?)rw["width"] ?? 45.0);
            foreach (var e in (j["entries"] as JsonArray ?? []).OfType<JsonObject>())
                c.Entries.Add(((string)e["anchor"]!, (string)e["scene"]!));
            if (j["lights"] is JsonObject lights)
            {
                foreach (var p in (lights["street"] as JsonArray ?? []))
                    c._lights.Add((V(p), 1f, 0.86f, 0.62f, 0.5));
                if (lights["runway"] is JsonObject runway)
                    foreach (var (kind, pts) in runway)
                    {
                        var (r, gg, bb) = kind switch { "threshold" => (0.2f, 1f, 0.3f), "end" => (1f, 0.15f, 0.1f), _ => (1f, 1f, 0.9f) };
                        foreach (var p in (pts as JsonArray ?? []))
                            c._lights.Add((V(p), r, gg, bb, 0.6));
                    }
            }
            c.LoadCollisions(dir + (string?)j["walk"]);
            c.LoadObstacles(j["obstacles"] as JsonArray);
            MissionControlScene.Furnish(c); // la salle vitrée du centre de contrôle reçoit les pupitres du centre de mission
            Console.WriteLine($"[apoapsis] centre {id} : {c._models.Count} modèles, {c.Anchors.Count} ancres, "
                              + $"{c._walk.Length / 9} triangles de marche, {c._boxes.Count} obstacles");
            return c;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or NullReferenceException or InvalidOperationException)
        {
            Console.WriteLine($"[apoapsis] centre {id} illisible : {ex.Message}");
            return null;
        }
    }

    private void LoadCollisions(string walkFile)
    {
        if (Models.ModelLibrary.File(walkFile)?.Mesh is { } walk)
        {
            var tris = new List<float>();
            var up = new List<bool>();
            for (var t = 0; t + 2 < walk.Indices.Count; t += 3)
            {
                var a = walk.Positions[walk.Indices[t]];
                var b = walk.Positions[walk.Indices[t + 1]];
                var c = walk.Positions[walk.Indices[t + 2]];
                var n = (b - a).Cross(c - a);
                if (n.LengthSquared() < 1e-12 || Math.Abs(n.Y) / n.Length() < 0.5)
                    continue;                                   // surfaces verticales : pas un sol
                // Sens d'après les normales du fichier (l'ordre des sommets peut être retourné à l'import).
                up.Add(walk.Normals[walk.Indices[t]].Y + walk.Normals[walk.Indices[t + 1]].Y + walk.Normals[walk.Indices[t + 2]].Y > 0.0);
                var index = tris.Count / 9;
                tris.AddRange([(float)a.X, (float)a.Y, (float)a.Z, (float)b.X, (float)b.Y, (float)b.Z, (float)c.X, (float)c.Y, (float)c.Z]);
                foreach (var key in CellsOf(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Max(a.X, Math.Max(b.X, c.X)),
                             Math.Min(a.Z, Math.Min(b.Z, c.Z)), Math.Max(a.Z, Math.Max(b.Z, c.Z))))
                    (_walkCells.TryGetValue(key, out var l) ? l : _walkCells[key] = []).Add(index);
            }
            _walk = [.. tris];
            _walkUp = [.. up];
        }
    }

    /// <summary>Obstacles : pavés englobants du manifeste (« obstacles »), un par pièce.</summary>
    private void LoadObstacles(JsonArray? list)
    {
        foreach (var o in (list ?? []).OfType<JsonArray>())
        {
            if (o.Count < 6)
                continue;
            var min = new DVec3((double)o[0]!, (double)o[1]!, (double)o[2]!);
            var max = new DVec3((double)o[3]!, (double)o[4]!, (double)o[5]!);
            var index = _boxes.Count;
            _boxes.Add((min, max));
            foreach (var key in CellsOf(min.X, max.X, min.Z, max.Z))
                (_boxCells.TryGetValue(key, out var l) ? l : _boxCells[key] = []).Add(index);
        }
    }

    private static IEnumerable<(int, int)> CellsOf(double x0, double x1, double z0, double z1)
    {
        for (var i = (int)Math.Floor(x0 / Cell); i <= (int)Math.Floor(x1 / Cell); i++)
            for (var k = (int)Math.Floor(z0 / Cell); k <= (int)Math.Floor(z1 / Cell); k++)
                yield return (i, k);
    }

    // ------------------------------------------------------------------ pose sur le site

    /// <summary>Hauteur minimale du sol du centre au-dessus de la mer (m).</summary>
    public const double MinLevel = 2.0;

    /// <summary>Orientation retenue (degrés, autour de la verticale ; 0 : X du centre vers l'est).</summary>
    public double Yaw { get; private set; }

    /// <summary>
    /// Pose le centre pour que son pas de tir soit à la verticale <paramref name="padDirection"/>
    /// (repère du corps) et aplanit le relief sous tout son sol. Le centre tourne autour de son pas
    /// de tir, par pas de 30°, vers l'orientation où son sol a le moins de mer puis le moins de
    /// relief (l'est d'abord : à Cap Canaveral, le centre s'étend vers l'intérieur des terres).
    /// Renvoie la hauteur du socle du pas de tir au-dessus de la sphère (m).
    /// </summary>
    public double Place(TerrainField field, DVec3 padDirection)
    {
        _radius = field.Radius;
        var (x0, z0, x1, z1) = Ground;
        _groundCenter = new DVec3((x0 + x1) / 2, 0.0, (z0 + z1) / 2);
        var padLocal = Pad?.Position ?? DVec3.Zero;
        var site = padDirection.Normalized();

        (double Score, double Yaw, DVec3 Tangent) best = (double.PositiveInfinity, 0.0, site);
        for (var k = 0; k < 12; k++)
        {
            var yaw = k * Math.PI / 6.0;
            var tangent = Solve(site, padLocal, yaw);
            // mer et dénivelé sous le sol du centre (grille de 13 × 5 points)
            double wet = 0.0, lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            for (var i = 0; i <= 12; i++)
                for (var j = 0; j <= 4; j++)
                {
                    var local = new DVec3(x0 + (x1 - x0) * i / 12.0, 0.0, z0 + (z1 - z0) * j / 4.0);
                    var raw = field.RawHeight(ToBody(local).Normalized());
                    if (raw <= 0.0)
                        wet++;
                    (lo, hi) = (Math.Min(lo, raw), Math.Max(hi, raw));
                }
            // à égalité (à 5 m de dénivelé près), l'orientation la plus proche de l'est
            var score = wet * 1000.0 + Math.Max(hi - lo, 0.0) + Math.Min(k, 12 - k) * 0.4;
            if (score < best.Score)
                best = (score, yaw, tangent);
        }

        Yaw = best.Yaw * 180.0 / Math.PI;
        var halfX = (x1 - x0) / 2;
        var halfZ = (z1 - z0) / 2;
        var radius = Math.Min(halfX, halfZ) * 1.5;            // cœur plat sur les deux tiers
        SetFrame(best.Tangent, 0.0, best.Yaw);
        var level = field.FlattenZone(best.Tangent, _east, Math.Max(halfX - Math.Min(halfX, halfZ), 0.0), radius, 0.0,
            minLevel: MinLevel);
        SetFrame(best.Tangent, level, best.Yaw);
        field.AddStructure(this);
        return ToBody(padLocal).Length() - field.Radius;
    }

    /// <summary>Point tangent tel que le pas de tir tombe sur la verticale du site (trois
    /// corrections suffisent : le pas de tir est à moins de 2 km du point tangent).</summary>
    private DVec3 Solve(DVec3 site, DVec3 padLocal, double yaw)
    {
        var tangent = site;
        for (var k = 0; k < 3; k++)
        {
            SetFrame(tangent, 0.0, yaw);
            var miss = ToBody(padLocal).Normalized() - site;
            tangent = (tangent - miss).Normalized();
        }
        SetFrame(tangent, 0.0, yaw);
        return tangent;
    }

    private void SetFrame(DVec3 tangentDir, double level, double yaw)
    {
        _up = tangentDir.Normalized();
        var east = DVec3.UnitY.Cross(_up).Normalized();
        var south = east.Cross(_up);
        _east = (east * Math.Cos(yaw) + south * Math.Sin(yaw)).Normalized();
        _south = _east.Cross(_up);
        _tangent = _up * (_radius + level);
        _level = level;
    }

    /// <summary>Point du centre (repère du centre) → repère du corps.</summary>
    public DVec3 ToBody(DVec3 local)
    {
        var d = local - _groundCenter;
        return _tangent + _east * d.X + _up * d.Y + _south * d.Z;
    }

    /// <summary>Rotation du repère du centre (est, haut, sud) vers le repère inertiel.</summary>
    public DQuat Rotation(BodyFrame frame) =>
        DQuat.FromBasis(frame.ToInertial(_east), frame.ToInertial(_up), frame.ToInertial(_south));

    /// <summary>Direction du centre (est, haut, sud) → repère du corps.</summary>
    public DVec3 DirectionToBody(DVec3 local) => _east * local.X + _up * local.Y + _south * local.Z;

    /// <summary>Point du corps → repère du centre.</summary>
    public DVec3 ToLocal(DVec3 body)
    {
        var d = body - _tangent;
        return new DVec3(d.Dot(_east), d.Dot(_up), d.Dot(_south)) + _groundCenter;
    }

    /// <summary>Hauteur au-dessus de la sphère et verticale (repère du corps) d'un point du centre.</summary>
    public (DVec3 Direction, double Level) Vertical(DVec3 local)
    {
        var p = ToBody(local);
        return (p.Normalized(), p.Length() - _radius);
    }

    // ------------------------------------------------------------------ collisions

    double TerrainField.IStructure.Top => _level + _top + 5.0;

    /// <summary>Distance signée (m) d'un point du corps au centre : au-dessus de la surface
    /// marchable qui le porte, ou au pavé d'obstacle le plus proche ; +∞ loin du centre.</summary>
    public double Distance(DVec3 body)
    {
        var p = ToLocal(body);
        var (x0, z0, x1, z1) = Ground;
        if (p.X < x0 - 5 || p.X > x1 + 5 || p.Z < z0 - 5 || p.Z > z1 + 5 || p.Y > _top + 5 || p.Y < -20)
            return double.PositiveInfinity;
        var key = ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Z / Cell));
        var best = double.PositiveInfinity;
        if (_walkCells.TryGetValue(key, out var tris))
        {
            // Un point coiffé d'une sous-face (dalle, volée d'escalier) et à plus d'un mètre du
            // premier sol sous lui est à l'air libre : il ne s'appuie que sur ce qui est dessous.
            // Sans ça, la dalle du toit au-dessus de la dernière volée de l'escalier du centre de
            // contrôle passait pour un sol à moins de 90 cm de la poitrine et de la tête, et
            // arrêtait la marche. Un pied, lui, a toujours un sol tout près : il garde l'appui à
            // 90 cm qui le fait monter sur une dalle abordée par en dessous (paliers, mezzanine).
            var above = double.PositiveInfinity;
            var aboveUp = false;
            var below = double.NegativeInfinity;
            foreach (var t in tris)
            {
                if (HeightIn(t, p.X, p.Z) is not { } h)
                    continue;
                if (h > p.Y && h < above)
                    (above, aboveUp) = (h, _walkUp[t]);
                else if (h <= p.Y && _walkUp[t] && h > below)
                    below = h;
            }
            var reach = !aboveUp && p.Y - below > 1.0 ? 0.0 : SupportReach;
            var support = double.NegativeInfinity;
            foreach (var t in tris)
                if (HeightIn(t, p.X, p.Z) is { } h && h <= p.Y + reach && h > support)
                    support = h;
            if (!double.IsNegativeInfinity(support))
                best = p.Y - support;
        }
        if (_boxCells.TryGetValue(key, out var boxes))
            foreach (var b in boxes)
                best = Math.Min(best, BoxDistance(_boxes[b], p));
        return best;
    }

    private double? HeightIn(int t, double x, double z) => HeightIn(_walk, t, x, z);

    private static double? HeightIn(float[] w, int t, double x, double z)
    {
        var i = t * 9;
        double ax = w[i], ay = w[i + 1], az = w[i + 2], bx = w[i + 3], by = w[i + 4], bz = w[i + 5], cx = w[i + 6], cy = w[i + 7], cz = w[i + 8];
        var d = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
        if (Math.Abs(d) < 1e-12)
            return null;
        var l1 = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / d;
        var l2 = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / d;
        var l3 = 1 - l1 - l2;
        const double eps = -1e-4;
        if (l1 < eps || l2 < eps || l3 < eps)
            return null;
        return l1 * ay + l2 * by + l3 * cy;
    }

    private static double BoxDistance((DVec3 Min, DVec3 Max) b, DVec3 p)
    {
        var c = (b.Min + b.Max) * 0.5;
        var h = (b.Max - b.Min) * 0.5;
        var q = new DVec3(Math.Abs(p.X - c.X) - h.X, Math.Abs(p.Y - c.Y) - h.Y, Math.Abs(p.Z - c.Z) - h.Z);
        var outside = new DVec3(Math.Max(q.X, 0), Math.Max(q.Y, 0), Math.Max(q.Z, 0)).Length();
        var inside = Math.Min(Math.Max(q.X, Math.Max(q.Y, q.Z)), 0.0);
        return outside + inside;
    }

    // ------------------------------------------------------------------ rendu

    /// <summary>Range les triangles horizontaux opaques du modèle (planchers, plafonds, toits).</summary>
    private static void IndexFlat(Model m)
    {
        var mesh = m.Mesh!;
        var tris = new List<float>();
        for (var t = 0; t + 2 < mesh.Indices.Count; t += 3)
        {
            var a = mesh.Positions[mesh.Indices[t]];
            var b = mesh.Positions[mesh.Indices[t + 1]];
            var c = mesh.Positions[mesh.Indices[t + 2]];
            var n = (b - a).Cross(c - a);
            if (n.LengthSquared() < 1e-12 || Math.Abs(n.Y) / n.Length() < 0.7)
                continue;
            var index = tris.Count / 9;
            tris.AddRange([(float)a.X, (float)a.Y, (float)a.Z, (float)b.X, (float)b.Y, (float)b.Z, (float)c.X, (float)c.Y, (float)c.Z]);
            foreach (var key in CellsOf(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Max(a.X, Math.Max(b.X, c.X)),
                         Math.Min(a.Z, Math.Min(b.Z, c.Z)), Math.Max(a.Z, Math.Max(b.Z, c.Z))))
                (m.FlatCells.TryGetValue(key, out var l) ? l : m.FlatCells[key] = []).Add(index);
        }
        m.Flat = [.. tris];
    }

    /// <summary>Le point du centre est-il à l'intérieur d'un bâtiment (sous son toit, sur son plancher) ?</summary>
    public bool IsIndoors(DVec3 local)
    {
        foreach (var m in _models.Where(m => m.Interior))
        {
            if (m.Mesh is null && Models.ModelLibrary.File(m.File) is { } source)
            {
                m.Mesh = BuildMesh(source, m);
                m.GlassMesh = m.Mesh.Glass;
                IndexFlat(m);
            }
            if (m.Mesh is not null && Inside(m, local))
                return true;
        }
        return false;
    }

    /// <summary>Le point est-il dans le bâtiment : un plancher du modèle à moins de 8 m dessous,
    /// un plafond ou un toit du modèle au-dessus ?</summary>
    private static bool Inside(Model m, DVec3 p)
    {
        if (p.X < m.Min.X || p.X > m.Max.X || p.Y < m.Min.Y || p.Y > m.Max.Y || p.Z < m.Min.Z || p.Z > m.Max.Z)
            return false;
        if (!m.FlatCells.TryGetValue(((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Z / Cell)), out var tris))
            return false;
        bool above = false, below = false;
        foreach (var t in tris)
        {
            if (HeightIn(m.Flat, t, p.X, p.Z) is not { } h)
                continue;
            if (h > p.Y)
                above = true;
            else if (h > p.Y - 8.0)
                below = true;
            if (above && below)
                return true;
        }
        return false;
    }

    /// <summary>Copie d'un modèle importé dont les triangles de verre (fini Glass, alpha 0,55)
    /// passent dans <see cref="PartModel.Glass"/> : dessinés à part, transparents (on voit le
    /// pas de tir et la piste depuis la salle de contrôle).</summary>
    private static PartModel SplitGlass(PartModel source)
    {
        static bool IsGlass(uint c) => (c >> 24) is >= 135 and <= 145;
        var opaque = new PartModel();
        var glass = new PartModel { Material = PartModel.Mat.Canopy };
        var mapO = new Dictionary<int, int>();
        var mapG = new Dictionary<int, int>();
        int Copy(PartModel into, Dictionary<int, int> map, int i)
        {
            if (map.TryGetValue(i, out var j))
                return j;
            var (u, v, layer) = source.Tex[i];
            return map[i] = into.AddVertex(source.Positions[i], source.Normals[i], source.Colors[i], u, v, layer, source.Materials[i]);
        }
        for (var t = 0; t + 2 < source.Indices.Count; t += 3)
        {
            var (a, b, c) = (source.Indices[t], source.Indices[t + 1], source.Indices[t + 2]);
            var isGlass = IsGlass(source.Colors[a]) && IsGlass(source.Colors[b]) && IsGlass(source.Colors[c]);
            var (into, map) = isGlass ? (glass, mapG) : (opaque, mapO);
            into.Indices.Add(Copy(into, map, a));
            into.Indices.Add(Copy(into, map, b));
            into.Indices.Add(Copy(into, map, c));
        }
        if (glass.Indices.Count > 0)
            opaque.Glass = glass;
        return opaque;
    }

    /// <summary>Bâtiments à moins de 30 km, sol à moins de 20 km, abords à moins de 4 km ;
    /// lampadaires et balisage la nuit.</summary>
    public void Append(SceneView scene, BodyFrame frame, DVec3 bodyAbs, DVec3 camPos, double night, double time)
    {
        var origin = bodyAbs + frame.ToInertial(ToBody(DVec3.Zero));
        if ((origin - camPos).Length() > 60e3)
            return;
        var q = DQuat.FromBasis(frame.ToInertial(_east), frame.ToInertial(_up), frame.ToInertial(_south));
        var camLocal = ToLocal(frame.ToBody(camPos - bodyAbs));
        foreach (var m in _models)
        {
            var center = bodyAbs + frame.ToInertial(ToBody((m.Min + m.Max) * 0.5));
            var size = (m.Max - m.Min).Length();
            var range = m.File.EndsWith("abords.glb", StringComparison.Ordinal) ? 4e3 : m.Interior ? 30e3 : 20e3;
            if ((center - camPos).Length() - size * 0.5 > range)
                continue;
            if (m.Mesh is null && Models.ModelLibrary.File(m.File) is { } source)
            {
                m.Mesh = BuildMesh(source, m);
                m.GlassMesh = m.Mesh.Glass;
                IndexFlat(m);
            }
            // Bras d'accès de l'équipage : pivote de 75° vers la tour, autour de son axe vertical côté tour.
            if (m.Arm is { } armMesh)
            {
                var swing = DQuat.FromAxisAngle(DVec3.UnitY, -CrewArmSwing * 75.0 * Math.PI / 180.0);
                VesselMesh.AddModel(scene, armMesh, origin - camPos + q.Rotate(m.ArmPivot - swing.Rotate(m.ArmPivot)), q * swing);
            }
            if (m.Mesh is { } mesh)
            {
                // Vitrages : vus du dehors ; de l'intérieur du bâtiment on les ôte (le verre des
                // verrières n'est pas une vitre claire) : la salle de contrôle voit le pas de tir.
                // « Dedans » : sous un toit et sur un plancher du bâtiment ; la boîte englobante ne
                // suffit pas (celle des liaisons couvre presque tout le centre, celle des antennes
                // leur champ : dehors, couloirs et façades perdaient leurs vitres).
                mesh.Glass = m.Interior && Inside(m, camLocal) ? null : m.GlassMesh;
                // Chargé une fois sur le GPU ; le sol et les abords (plats) ne projettent pas d'ombre.
                var flat = m.File.EndsWith("sol.glb", StringComparison.Ordinal) || m.File.EndsWith("abords.glb", StringComparison.Ordinal);
                VesselMesh.AddStatic(scene, mesh, origin - camPos, q, castsShadow: !flat);
            }
        }
        if (night < 0.05)
            return;
        static System.Numerics.Vector3 F(DVec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
        var (ax, ay, az) = (F(q.Rotate(DVec3.UnitX)), F(q.Rotate(DVec3.UnitY)), F(q.Rotate(DVec3.UnitZ)));
        var brightness = (float)(0.35 + 0.65 * night);
        foreach (var (p, r, g, b, s) in _lights)
        {
            var rel = origin - camPos + q.Rotate(p);
            if (rel.Length() > 15e3)
                continue;
            var size = Math.Max(s, rel.Length() * scene.PixelAngle * 3.0 * night);
            VesselMesh.AddLight(scene, rel, ax, ay, az, size, MeshVertex.Rgba(r * brightness, g * brightness, b * brightness, 0f));
        }
    }
}
