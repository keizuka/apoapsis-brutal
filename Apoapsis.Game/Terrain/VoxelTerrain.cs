using System.Collections.Concurrent;
using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Terrain voxel d'un corps : un octree de tronçons cubiques posé sur le champ de
/// distance <see cref="TerrainField"/>, maillés par <see cref="SurfaceNets"/>.
///
/// LOD : un nœud se subdivise tant que la caméra est à moins de
/// <see cref="SplitFactor"/> fois sa taille, jusqu'à des cellules de
/// <see cref="FinestCell"/> m. Chaque tronçon fait <see cref="Cells"/>³ cellules,
/// plus une cellule de recouvrement de chaque côté qui masque les fissures entre
/// niveaux. Seuls les nœuds qui coupent la coquille du relief et qui ne sont pas
/// sous l'horizon sont visités.
///
/// Les tronçons vivent dans le repère du corps : une fois maillés et téléversés,
/// ils restent sur le GPU tant qu'ils servent ; seule leur position relative à la
/// caméra change chaque frame. Le maillage tourne sur le pool de threads ; tant
/// que les enfants d'un nœud ne sont pas prêts, le parent reste affiché.
/// </summary>
public sealed class VoxelTerrain
{
    /// <summary>Cellules par arête de tronçon.</summary>
    public const int Cells = 32;

    /// <summary>Une cellule de recouvrement de chaque côté : échantillons −1 … Cells+1.</summary>
    private const int Samples = Cells + 3;

    /// <summary>Subdivision quand la caméra est à moins de SplitFactor × taille du nœud.</summary>
    public static double SplitFactor { get; set; } = 2.0;

    /// <summary>Plus petite cellule (m).</summary>
    public const double FinestCell = 2.0;

    /// <summary>Tronçons inutilisés gardés en cache (hors GPU : surtout des vides).</summary>
    private const int MaxCachedChunks = 20000;

    /// <summary>Un tronçon reste en cache au moins ce nombre de frames après sa dernière visite.</summary>
    private const int KeepFrames = 240;

    /// <summary>Côté de la grille de hauteurs 2D d'un tronçon (interpolée pour les échantillons 3D).</summary>
    private const int HeightGrid = 40;

    private readonly Dictionary<ChunkKey, Chunk> _chunks = [];
    private readonly ConcurrentQueue<Chunk> _finished = new();
    private readonly List<Chunk> _requests = [];
    private readonly int _maxJobs = Math.Max(1, Environment.ProcessorCount - 2);
    private readonly double _rootHalf;

    private int _running;
    private int _nextGpuId = 1;
    private long _frame;
    private int _seenRevision;
    private double _shellLow;
    private DVec3 _camera;
    private double _horizon;
    private bool _cullHorizon;

    public VoxelTerrain(CelestialBody body) : this(new TerrainField(body))
    {
    }

    /// <summary>Terrain affichant <paramref name="field"/> (partagé avec la physique du sol).</summary>
    public VoxelTerrain(TerrainField field)
    {
        Field = field;
        var body = field.Body;
        _rootHalf = body.Radius + Field.MaxHeight + 1000.0;
        _shellLow = body.Radius + Field.MinHeight;

        var level = 0;
        while (_rootHalf * 2.0 / (1L << level) / Cells > FinestCell && level < 24)
            level++;
        MaxLevel = level;
    }

    public TerrainField Field { get; }

    public CelestialBody Body => Field.Body;

    /// <summary>Niveau le plus fin de l'octree (cellules de ~<see cref="FinestCell"/> m).</summary>
    public int MaxLevel { get; }

    // — Statistiques pour l'interface de débogage —
    public int DrawnChunks { get; private set; }

    /// <summary>Tronçons prêts mais hors du champ de vision à la dernière image (non dessinés).</summary>
    public int CulledChunks { get; private set; }
    public int GpuChunks { get; private set; }
    public int GpuVertices { get; private set; }
    public int GpuIndices { get; private set; }
    public int PendingJobs => _running + _requests.Count;
    public int DeepestDrawnLevel { get; private set; }
    public int JobsDone { get; private set; }
    public int EmptyJobs { get; private set; }
    public int DiscardedJobs { get; private set; }
    public int RepeatJobs { get; private set; }
    public int EvictedChunks { get; private set; }
    public double MeshMilliseconds => Interlocked.Read(ref _meshTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Tronçons maillés non vides par niveau (diagnostic).</summary>
    public int[] MeshedPerLevel()
    {
        var counts = new int[MaxLevel + 1];
        foreach (var c in _chunks.Values)
            if (c.GpuId != 0)
                counts[c.Key.Level]++;
        return counts;
    }

    private long _meshTicks;

    /// <summary>
    /// Prépare la frame : récupère les maillages finis, parcourt l'octree depuis
    /// la caméra (repère du corps, m), demande les tronçons manquants et ajoute
    /// les dessins (positions relatives à la caméra en km) à la scène.
    /// </summary>
    public void Update(DVec3 cameraBody, BodyFrame frame, DVec3 bodyCenterRelCamera, SceneView scene)
    {
        _frame++;
        _camera = cameraBody;
        RefreshEdits();

        var rc = cameraBody.Length();
        var rLow = _shellLow;
        var rHigh = Body.Radius + Field.MaxHeight;
        _cullHorizon = rc > rLow + 1.0;
        _horizon = _cullHorizon
            ? Math.Sqrt(rc * rc - rLow * rLow) + Math.Sqrt(Math.Max(rHigh * rHigh - rLow * rLow, 0.0))
            : double.PositiveInfinity;

        CollectFinished(scene);

        _requests.Clear();
        CulledChunks = 0;
        var drawn = 0;
        var deepest = 0;
        var rootKey = new ChunkKey(0, 0, 0, 0);
        var (rootMin, rootSize) = Bounds(rootKey);
        if (ShellRelevant(rootMin, rootSize))
            Visit(GetOrCreate(rootKey, rootMin, rootSize), frame, bodyCenterRelCamera, scene, ref drawn, ref deepest);
        DrawnChunks = drawn;
        DeepestDrawnLevel = deepest;

        StartJobs();
        Evict(scene);
    }

    /// <summary>Libère tous les tronçons du GPU (changement de corps).</summary>
    public void Release(SceneView scene)
    {
        foreach (var chunk in _chunks.Values)
            FreeGpu(chunk, scene);
        _chunks.Clear();
    }

    /// <summary>
    /// Hauteur (m) que donne au point <paramref name="directionBody"/> le tronçon de niveau <paramref name="level"/>
    /// qui le contient (grille de hauteurs interpolée) : diagnostic et tests de l'écart au vrai relief.
    /// </summary>
    public double ChunkHeight(DVec3 directionBody, int level)
    {
        var dir = directionBody.Normalized();
        var p = dir * (Body.Radius + Field.Height(dir));
        var size = _rootHalf * 2.0 / (1L << level);
        var key = new ChunkKey(level, (int)Math.Floor((p.X + _rootHalf) / size), (int)Math.Floor((p.Y + _rootHalf) / size),
            (int)Math.Floor((p.Z + _rootHalf) / size));
        var (min, chunkSize) = Bounds(key);
        var chunk = new Chunk(key, new DVec3(min.X + chunkSize * 0.5, min.Y + chunkSize * 0.5, min.Z + chunkSize * 0.5), chunkSize);
        return new FaceGrid(Field, chunk, min, chunkSize / Cells).Height(p);
    }

    /// <summary>Hauteur du sol (m) sous une direction du repère du corps.</summary>
    public double SurfaceHeight(DVec3 directionBody) => Field.Height(directionBody.Normalized());

    // ------------------------------------------------------------------ octree

    private void Visit(Chunk chunk, BodyFrame frame, DVec3 bodyRelCam, SceneView scene, ref int drawn, ref int deepest)
    {
        chunk.LastSeen = _frame;
        var size = chunk.Size;
        var distance = DistanceToBox(_camera, chunk.Min, size);
        if (BeyondHorizon(distance, size))
            return;

        if (chunk.Key.Level < MaxLevel && distance < SplitFactor * size)
        {
            // Les enfants ne remplacent le parent que lorsqu'ils sont tous prêts.
            var kids = KidsOf(chunk);
            var ready = true;
            foreach (var c in kids)
            {
                c.LastSeen = _frame;
                var d = DistanceToBox(_camera, c.Min, c.Size);
                if (BeyondHorizon(d, c.Size) || c.IsMeshed)
                    continue;
                Request(c, d);
                ready = false;
            }

            if (ready)
            {
                foreach (var c in kids)
                    Visit(c, frame, bodyRelCam, scene, ref drawn, ref deepest);
                return;
            }
        }

        if (chunk.IsMeshed)
        {
            if (chunk.Stale)
                Request(chunk, distance);
            Draw(chunk, frame, bodyRelCam, scene, ref drawn, ref deepest);
            return;
        }

        Request(chunk, distance);

        // Repli pendant la fusion : les enfants encore en cache tiennent la place.
        if (chunk.Kids is { } cached)
            foreach (var c in cached)
                if (!c.Removed && c.IsMeshed)
                    Draw(c, frame, bodyRelCam, scene, ref drawn, ref deepest);
    }

    /// <summary>
    /// Enfants utiles d'un nœud (ceux qui coupent la coquille du relief), gardés sur le nœud :
    /// recalculés après un creusement ou l'éviction de l'un d'eux. Le parcours de chaque frame
    /// ne refait que les tests d'horizon et de distance.
    /// </summary>
    private Chunk[] KidsOf(Chunk chunk)
    {
        if (chunk.Kids is { } kids && chunk.KidsRevision == Field.Revision && !kids.Any(k => k.Removed))
            return kids;
        var list = new List<Chunk>(8);
        for (var i = 0; i < 8; i++)
        {
            var child = chunk.Key.Child(i);
            var (cmin, csize) = Bounds(child);
            if (ShellRelevant(cmin, csize))
                list.Add(GetOrCreate(child, cmin, csize));
        }
        chunk.KidsRevision = Field.Revision;
        return chunk.Kids = [.. list];
    }

    private bool BeyondHorizon(double distance, double size) => _cullHorizon && distance > _horizon + size / Cells * 2.0;

    private void Draw(Chunk chunk, BodyFrame frame, DVec3 bodyRelCam, SceneView scene, ref int drawn, ref int deepest)
    {
        chunk.LastUsed = _frame;
        if (chunk.GpuId == 0)
            return; // tronçon vide (aucune surface) ou en attente de place sur le GPU

        // Hors du champ de vision (derrière la caméra, sur les côtés) : gardé sur le GPU, pas dessiné.
        // Le relief n'a pas de passe d'ombre : rien d'autre n'en a besoin cette image.
        var relative = bodyRelCam + frame.ToInertial(chunk.Center);
        if (!VesselMesh.InView(scene, relative, chunk.Size * 0.87))
        {
            CulledChunks++;
            return;
        }
        var km = 1.0 / 1000.0;
        var o = relative * km;
        var c = chunk.Center * km;
        scene.TerrainDraws.Add(new TerrainDraw
        {
            ChunkId = chunk.GpuId,
            Ox = (float)o.X, Oy = (float)o.Y, Oz = (float)o.Z,
            Cx = (float)c.X, Cy = (float)c.Y, Cz = (float)c.Z,
        });
        drawn++;
        deepest = Math.Max(deepest, chunk.Key.Level);
    }

    /// <summary>Le nœud coupe la coquille du relief (bornes globales puis locales de la pyramide).</summary>
    private bool ShellRelevant((double X, double Y, double Z) min, double size)
    {
        // Coquille globale d'abord (gratuit), puis bornes locales de la pyramide.
        var (near, far) = RadialRange(min, size);
        var margin = size / Cells * 2.0;
        if (far < _shellLow - margin || near > Body.Radius + Field.MaxHeight + margin)
            return false;

        var (low, high) = Field.HeightRange(new DVec3(min.X, min.Y, min.Z), size);
        if (far < Body.Radius + low - margin || near > Body.Radius + high + margin)
            return false;

        return true;
    }

    private Chunk GetOrCreate(ChunkKey key, (double X, double Y, double Z) min, double size)
    {
        if (_chunks.TryGetValue(key, out var chunk))
        {
            chunk.LastSeen = _frame;
            return chunk;
        }

        chunk = new Chunk(key, new DVec3(min.X + size * 0.5, min.Y + size * 0.5, min.Z + size * 0.5), size)
        {
            LastSeen = _frame,
        };
        _chunks[key] = chunk;
        return chunk;
    }

    private void Request(Chunk chunk, double distance)
    {
        if (chunk.Busy || chunk.Queued)
            return;
        chunk.Queued = true;
        chunk.Priority = distance / chunk.Size; // les nœuds proches de leur seuil d'abord
        _requests.Add(chunk);
    }

    private (double X, double Y, double Z) MinOf(ChunkKey key) => Bounds(key).Min;

    private ((double X, double Y, double Z) Min, double Size) Bounds(ChunkKey key)
    {
        var size = _rootHalf * 2.0 / (1L << key.Level);
        return ((-_rootHalf + key.X * size, -_rootHalf + key.Y * size, -_rootHalf + key.Z * size), size);
    }

    // ------------------------------------------------------------------ maillage

    private void StartJobs()
    {
        // Les niveaux grossiers d'abord (ils couvrent tout), puis les plus proches.
        _requests.Sort((a, b) => a.Key.Level != b.Key.Level
            ? a.Key.Level.CompareTo(b.Key.Level)
            : a.Priority.CompareTo(b.Priority));

        foreach (var chunk in _requests)
        {
            if (_running >= _maxJobs)
            {
                chunk.Queued = false;
                continue;
            }

            chunk.Queued = false;
            chunk.Busy = true;
            chunk.JobRevision = Field.Revision;
            _running++;
            var min = MinOf(chunk.Key);
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    MeshChunk(chunk, min);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[apoapsis] maillage {chunk.Key} : {ex.Message}");
                    chunk.Result = null;
                }
                Interlocked.Add(ref _meshTicks, System.Diagnostics.Stopwatch.GetTimestamp() - start);
                _finished.Enqueue(chunk);
            }, null);
        }
        _requests.Clear();
    }

    [ThreadStatic] private static float[]? _samples;
    [ThreadStatic] private static List<TerrainVertex>? _vertices;
    [ThreadStatic] private static List<ushort>? _indices;

    /// <summary>Échantillonne le champ sur la grille du tronçon puis le maille (thread de travail).</summary>
    private void MeshChunk(Chunk chunk, (double X, double Y, double Z) min)
    {
        var samples = _samples ??= new float[Samples * Samples * Samples];
        var vertices = _vertices ??= new List<TerrainVertex>(8192);
        var indices = _indices ??= new List<ushort>(32768);

        var field = Field;
        var cell = chunk.Size / Cells;
        var radius = Body.Radius;
        var (low, high) = field.HeightRange(new DVec3(min.X, min.Y, min.Z), chunk.Size);
        var top = radius + high + cell * 2.0;
        var bottom = radius + low - cell * 2.0;
        // Creusements (et zones aplanies, comptées comme tels pour l'invalidation) : seulement s'ils touchent ce
        // tronçon. Avant, une seule zone aplanie sur l'astre faisait calculer Carve partout, roche comprise.
        var hasCraters = field.Revision > 0 && TouchesEdits(chunk, 0);
        var grid = chunk.Size < radius * 0.25 ? new FaceGrid(field, chunk, min, cell) : null;
        var any = false;
        var anyInside = false;

        var i = 0;
        for (var z = 0; z < Samples; z++)
        {
            var pz = min.Z + (z - 1) * cell;
            for (var y = 0; y < Samples; y++)
            {
                var py = min.Y + (y - 1) * cell;
                for (var x = 0; x < Samples; x++, i++)
                {
                    var p = new DVec3(min.X + (x - 1) * cell, py, pz);
                    var r = p.Length();
                    double d;
                    if (r > top)
                        d = r - top + cell * 2.0;      // au-dessus de tout relief : vide
                    else if (r < bottom && !hasCraters)
                        d = r - bottom - cell * 2.0;   // sous tout relief : roche
                    else
                        d = r - (radius + (grid?.Height(p) ?? field.Height(p / r)));

                    if (hasCraters)
                        d = field.Carve(p, d);

                    var f = (float)d;
                    samples[i] = f;
                    if (f < 0f) anyInside = true;
                    else any = true;
                }
            }
        }

        if (!any || !anyInside)
        {
            chunk.Result = MeshResult.Empty;
            return;
        }

        var half = (float)(chunk.Size * 0.5 + cell);
        Func<int, int, int, byte>? material = null;
        if (field.HasSea)
        {
            material = (cx, cy, cz) =>
            {
                var p = new DVec3(min.X + (cx - 0.5) * cell, min.Y + (cy - 0.5) * cell, min.Z + (cz - 0.5) * cell);
                return p.Length() - radius < cell + 2.0 && field.IsWater(p) ? (byte)1 : (byte)0;
            };
        }

        if (!SurfaceNets.Mesh(samples, Samples, (float)cell, (-half, -half, -half), vertices, indices, material)
            || indices.Count == 0)
        {
            chunk.Result = MeshResult.Empty;
            return;
        }

        // Géomorphing : écart de chaque sommet au relief du parent (dans sa grille de hauteurs), borné à
        // deux cellules du parent ; rien près des creusements (tunnels, foreuses), qui ne suivent pas le relief.
        var result = vertices.ToArray();
        if (grid is not null && chunk.Key.Level > 0)
        {
            var parentKey = new ChunkKey(chunk.Key.Level - 1, chunk.Key.X >> 1, chunk.Key.Y >> 1, chunk.Key.Z >> 1);
            var (parentMin, parentSize) = Bounds(parentKey);
            var parentCenter = new DVec3(parentMin.X + parentSize * 0.5, parentMin.Y + parentSize * 0.5, parentMin.Z + parentSize * 0.5);
            var parentCell = parentSize / Cells;
            // Même source de hauteur que le maillage du parent : sa grille s'il en a une, le relief exact sinon
            // (au-delà d'un quart du rayon, la grille n'est pas fiable — les écarts montaient à des kilomètres).
            var parentGrid = parentSize < radius * 0.25 ? new FaceGrid(field, new Chunk(parentKey, parentCenter, parentSize), parentMin, parentCell) : null;
            var limit = Math.Min(2.0 * parentCell, chunk.Size * 0.25);
            var h = chunk.Size * 0.5 + cell * 2.0;
            var carved = hasCraters && field.TouchesHoles(chunk.Center - new DVec3(h, h, h), chunk.Center + new DVec3(h, h, h));
            var center = chunk.Center;
            for (var k = 0; k < result.Length; k++)
            {
                if (carved)
                    break;
                var pos = center + new DVec3(result[k].X, result[k].Y, result[k].Z);
                var delta = pos.Length() - (radius + (parentGrid?.Height(pos) ?? field.Height(pos.Normalized())));
                result[k].Morph = (float)Math.Clamp(double.IsFinite(delta) ? delta : 0.0, -limit, limit);
                result[k].Size = (float)chunk.Size;
            }
        }
        chunk.Result = new MeshResult(result, [.. indices]);
    }

    private void CollectFinished(SceneView scene)
    {
        while (_finished.TryDequeue(out var chunk))
        {
            _running--;
            chunk.Busy = false;
            var result = chunk.Result ?? MeshResult.Empty;
            chunk.Result = null;
            JobsDone++;
            if (result.Vertices.Length == 0)
                EmptyJobs++;

            if (!_chunks.TryGetValue(chunk.Key, out var current) || current != chunk)
            {
                DiscardedJobs++;
                continue; // évincé pendant le maillage
            }
            if (chunk.Generation++ > 0)
                RepeatJobs++;

            // Un creusement est arrivé pendant le calcul : on recommencera.
            chunk.Stale = chunk.JobRevision < Field.Revision && TouchesEdits(chunk, chunk.JobRevision);

            FreeGpu(chunk, scene);
            chunk.IsMeshed = true;
            chunk.Revision = chunk.JobRevision;
            if (result.Vertices.Length == 0)
                continue;

            if (GpuVertices + result.Vertices.Length > SceneView.TerrainVertexBudget
                || GpuIndices + result.Indices.Length > SceneView.TerrainIndexBudget)
            {
                EvictForSpace(scene, result.Vertices.Length, result.Indices.Length);
            }

            if (GpuVertices + result.Vertices.Length > SceneView.TerrainVertexBudget
                || GpuIndices + result.Indices.Length > SceneView.TerrainIndexBudget)
            {
                chunk.IsMeshed = false; // pas de place : on réessaiera
                continue;
            }

            chunk.GpuId = _nextGpuId++;
            chunk.GpuVertexCount = result.Vertices.Length;
            chunk.GpuIndexCount = result.Indices.Length;
            GpuVertices += chunk.GpuVertexCount;
            GpuIndices += chunk.GpuIndexCount;
            GpuChunks++;
            scene.TerrainUploads.Add(new TerrainChunkUpload
            {
                Id = chunk.GpuId,
                Vertices = result.Vertices,
                Indices = result.Indices,
            });
        }
    }

    /// <summary>
    /// Hauteurs du sol sur une grille 2D couvrant l'empreinte du tronçon, en
    /// projection gnomonique sur la face du cube que regarde son centre (les
    /// droites restent droites : l'empreinte est l'enveloppe des 8 coins). Les
    /// échantillons 3D l'interpolent : ~1 600 lectures du relief au lieu de ~43 000.
    /// </summary>
    private sealed class FaceGrid
    {
        private readonly int _a, _u, _v;
        private readonly double _sign;
        private readonly double _u0, _v0, _du, _dv;
        private readonly double[] _h = new double[HeightGrid * HeightGrid];
        private readonly TerrainField _field;

        /// <summary>Point de grille entièrement dans une zone aplanie (poids 1).</summary>
        private readonly bool[] _full = new bool[HeightGrid * HeightGrid];

        /// <summary>Zones aplanies (pas de tir, piste, gare, colonie) à portée du tronçon : on y lit la hauteur exacte.</summary>
        private readonly TerrainField.Crater[] _pads;

        public FaceGrid(TerrainField field, Chunk chunk, (double X, double Y, double Z) min, double cell)
        {
            _field = field;
            var c = chunk.Center;
            _a = Math.Abs(c.X) >= Math.Abs(c.Y) && Math.Abs(c.X) >= Math.Abs(c.Z) ? 0 : Math.Abs(c.Y) >= Math.Abs(c.Z) ? 1 : 2;
            _u = (_a + 1) % 3;
            _v = (_a + 2) % 3;
            _sign = c[_a] < 0.0 ? -1.0 : 1.0;

            // Empreinte des coins de la grille d'échantillons (une cellule de marge).
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            var lo = new DVec3(min.X - cell, min.Y - cell, min.Z - cell);
            var span = chunk.Size + cell * 3.0;
            for (var i = 0; i < 8; i++)
            {
                var p = new DVec3(lo.X + (i & 1) * span, lo.Y + ((i >> 1) & 1) * span, lo.Z + ((i >> 2) & 1) * span);
                var (gu, gv) = Project(p);
                u0 = Math.Min(u0, gu); u1 = Math.Max(u1, gu);
                v0 = Math.Min(v0, gv); v1 = Math.Max(v1, gv);
            }

            _u0 = u0;
            _v0 = v0;
            _du = (u1 - u0) / (HeightGrid - 1);
            _dv = (v1 - v0) / (HeightGrid - 1);
            _pads = field.PadsNear(c.Normalized(), span * 0.9 + cell * 1.5);

            for (var j = 0; j < HeightGrid; j++)
            {
                for (var i = 0; i < HeightGrid; i++)
                {
                    var dir = Compose(_sign, u0 + i * _du, v0 + j * _dv).Normalized();
                    // Autour d'une zone aplanie (sur une cellule et demie), plafonné à son niveau : la surface grossière ne
                    // recouvre pas la base en attendant les tronçons fins, sans creuser de fosse (ancienne parade).
                    var cap = cell > FinestCell && _pads.Length > 0 ? field.ZoneCap(dir, cell * 1.5, _pads) : double.PositiveInfinity;
                    _h[j * HeightGrid + i] = Math.Min(field.Height(dir, _pads), cap);
                    _full[j * HeightGrid + i] = _pads.Length > 0 && field.FlattenWeight(dir, _pads) >= 1.0;
                }
            }
        }

        /// <summary>Vecteur de composantes (axe de la face, u, v) remises dans l'ordre x, y, z.</summary>
        private DVec3 Compose(double a, double u, double v) => _a switch
        {
            0 => new DVec3(a, u, v),
            1 => new DVec3(v, a, u),
            _ => new DVec3(u, v, a),
        };

        private (double U, double V) Project(DVec3 p)
        {
            var a = Math.Abs(p[_a]);
            return (p[_u] / a, p[_v] / a);
        }

        public double Height(DVec3 p)
        {
            var (gu, gv) = Project(p);
            var fx = Math.Clamp((gu - _u0) / _du, 0.0, HeightGrid - 1.000001);
            var fy = Math.Clamp((gv - _v0) / _dv, 0.0, HeightGrid - 1.000001);
            var x = (int)fx;
            var y = (int)fy;
            var tx = fx - x;
            var ty = fy - y;
            var k = y * HeightGrid + x;
            // Dans une zone aplanie, hauteur exacte (la grille arrondirait le bord du revêtement, ou manquerait une
            // petite zone entre ses points), sauf au cœur : les quatre coins y sont au même niveau, l'interpolation
            // est exacte. Seules les zones à portée du tronçon sont interrogées. (L'ancienne parade, tronçon grossier
            // abaissé d'une fois et demie sa cellule, creusait des fosses de 20 à 150 m autour des bases vues de loin.)
            if (_pads.Length > 0 && !(_full[k] && _full[k + 1] && _full[k + HeightGrid] && _full[k + HeightGrid + 1]))
            {
                var dir = p.Normalized();
                if (_field.FlattenWeight(dir, _pads) >= 1.0)
                    return _field.Height(dir, _pads);
            }
            var a = _h[k] + (_h[k + 1] - _h[k]) * tx;
            var b = _h[k + HeightGrid] + (_h[k + HeightGrid + 1] - _h[k + HeightGrid]) * tx;
            return a + (b - a) * ty;
        }
    }

    // ------------------------------------------------------------------ creusements

    private void RefreshEdits()
    {
        if (Field.Revision == _seenRevision)
            return;

        foreach (var chunk in _chunks.Values)
            if (chunk.IsMeshed && TouchesEdits(chunk, chunk.Revision))
                chunk.Stale = true;

        _seenRevision = Field.Revision;
    }

    private bool TouchesEdits(Chunk chunk, int sinceRevision)
    {
        var h = chunk.Size * 0.5 + chunk.Size / Cells * 2.0;
        var c = chunk.Center;
        return Field.TouchesEdits(new DVec3(c.X - h, c.Y - h, c.Z - h), new DVec3(c.X + h, c.Y + h, c.Z + h), sinceRevision);
    }

    // ------------------------------------------------------------------ éviction

    private void Evict(SceneView scene)
    {
        if (_chunks.Count <= MaxCachedChunks || _frame % 30 != 0)
            return;

        var old = _chunks.Values
            .Where(c => !c.Busy && !c.Queued && c.LastSeen < _frame - KeepFrames)
            .OrderBy(c => c.LastSeen)
            .Take(_chunks.Count - MaxCachedChunks + MaxCachedChunks / 10)
            .ToList();

        foreach (var chunk in old)
        {
            FreeGpu(chunk, scene);
            _chunks.Remove(chunk.Key);
            chunk.Removed = true;
        }
        EvictedChunks += old.Count;
    }

    private void EvictForSpace(SceneView scene, int vertices, int indices)
    {
        foreach (var chunk in _chunks.Values
                     .Where(c => c.GpuId != 0 && c.LastUsed < _frame - 2)
                     .OrderBy(c => c.LastUsed)
                     .ToList())
        {
            if (GpuVertices + vertices <= SceneView.TerrainVertexBudget * 0.9
                && GpuIndices + indices <= SceneView.TerrainIndexBudget * 0.9)
                break;

            FreeGpu(chunk, scene);
            chunk.IsMeshed = false;
        }
    }

    private void FreeGpu(Chunk chunk, SceneView scene)
    {
        if (chunk.GpuId == 0)
            return;

        scene.TerrainFrees.Add(chunk.GpuId);
        GpuVertices -= chunk.GpuVertexCount;
        GpuIndices -= chunk.GpuIndexCount;
        GpuChunks--;
        chunk.GpuId = 0;
        chunk.GpuVertexCount = 0;
        chunk.GpuIndexCount = 0;
    }

    // ------------------------------------------------------------------ géométrie

    private static double DistanceToBox(DVec3 p, (double X, double Y, double Z) min, double size)
    {
        var dx = Math.Max(Math.Max(min.X - p.X, 0.0), p.X - (min.X + size));
        var dy = Math.Max(Math.Max(min.Y - p.Y, 0.0), p.Y - (min.Y + size));
        var dz = Math.Max(Math.Max(min.Z - p.Z, 0.0), p.Z - (min.Z + size));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>Distances min et max du centre du corps à la boîte.</summary>
    private static (double Near, double Far) RadialRange((double X, double Y, double Z) min, double size)
    {
        var near = DistanceToBox(DVec3.Zero, min, size);
        var fx = Math.Max(Math.Abs(min.X), Math.Abs(min.X + size));
        var fy = Math.Max(Math.Abs(min.Y), Math.Abs(min.Y + size));
        var fz = Math.Max(Math.Abs(min.Z), Math.Abs(min.Z + size));
        return (near, Math.Sqrt(fx * fx + fy * fy + fz * fz));
    }

    // ------------------------------------------------------------------ types

    /// <summary>Nœud de l'octree : niveau et coordonnées entières dans la grille de ce niveau.</summary>
    public readonly record struct ChunkKey(int Level, int X, int Y, int Z)
    {
        public ChunkKey Child(int i) => new(Level + 1, X * 2 + (i & 1), Y * 2 + ((i >> 1) & 1), Z * 2 + ((i >> 2) & 1));
    }

    private sealed record MeshResult(TerrainVertex[] Vertices, ushort[] Indices)
    {
        public static readonly MeshResult Empty = new([], []);
    }

    private sealed class Chunk(ChunkKey key, DVec3 center, double size)
    {
        public ChunkKey Key { get; } = key;
        public DVec3 Center { get; } = center;
        public double Size { get; } = size;
        public (double X, double Y, double Z) Min { get; } = (center.X - size * 0.5, center.Y - size * 0.5, center.Z - size * 0.5);

        /// <summary>Enfants utiles (voir KidsOf), révision du relief à leur calcul ; retiré du cache.</summary>
        public Chunk[]? Kids;
        public int KidsRevision;
        public bool Removed;

        public bool IsMeshed;
        public bool Stale;
        public bool Busy;
        public bool Queued;
        public double Priority;
        public long LastUsed;
        public long LastSeen;
        public int Revision;

        public int JobRevision;
        public volatile MeshResult? Result;

        public int Generation;
        public int GpuId;
        public int GpuVertexCount;
        public int GpuIndexCount;
    }
}
