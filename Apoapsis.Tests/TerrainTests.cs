using System.Diagnostics;
using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Terrain voxel : relief ETOPO5 du projet Godot, repère du corps, champ de
/// distance, Surface Nets, octree LOD et arène GPU. Les tests de données sont
/// ignorés si <c>tools/setup_terrain.sh</c> n'a pas été lancé (comme SPICE et l'AGC).
/// </summary>
public class TerrainTests(ITestOutputHelper output)
{
    private static CelestialBody Earth() => new()
    {
        Id = "earth",
        Name = "Terre",
        Mu = 3.986004418e14,
        Radius = 6_371_000.0,
        SpinRate = 2.0 * Math.PI / 86164.0905,
        Color = new System.Numerics.Vector3(0.2f, 0.35f, 0.6f),
    };

    private static CelestialBody Moon() => new()
    {
        Id = "moon",
        Name = "Lune",
        Mu = 4.9048695e12,
        Radius = 1_737_400.0,
        Color = new System.Numerics.Vector3(0.6f, 0.6f, 0.58f),
    };

    [Fact]
    public void Everest_Is_High_And_Pacific_Is_Below_Sea_Level()
    {
        var map = ElevationMap.For(Earth());
        if (map is null)
            return; // relief non installé

        Assert.True(map.Sample(27.99, 86.93) > 4000.0, "Everest attendu au-dessus de 4 000 m");
        Assert.True(map.Sample(0.0, -140.0) < 0.0, "Pacifique attendu sous le niveau de la mer");
    }

    [Fact]
    public void Longitude_Wraps_Around_The_Date_Line()
    {
        var map = ElevationMap.For(Earth());
        if (map is null)
            return;

        Assert.Equal(map.Sample(10.0, 179.0), map.Sample(10.0, -181.0), 3);
        Assert.Equal(map.Sample(10.0, 179.0), map.Sample(10.0, 539.0), 3);
    }

    [Fact]
    public void Body_Frame_Round_Trips_And_Matches_The_Rotating_Elevation_Lookup()
    {
        var earth = Earth();
        var frame = BodyFrame.At(earth, 12345.0);
        var v = new DVec3(0.3, -0.5, 0.81).Normalized();

        var back = frame.ToInertial(frame.ToBody(v));
        Assert.True((back - v).Length() < 1e-12);

        // Le relief lu dans le repère du corps est celui que voit le repère inertiel tourné.
        var map = ElevationMap.For(earth);
        if (map is null)
            return;
        var spin = earth.SpinRate * 12345.0;
        Assert.Equal(map.SampleDirection(v, spin), map.SampleDirection(frame.ToBody(v), 0.0), 2);
    }

    [Fact]
    public void Surface_Nets_Meshes_A_Plane_Exactly()
    {
        // Plan z = 3,4 dans une grille 8³ de cellules d'un mètre.
        const int size = 8;
        var samples = new float[size * size * size];
        for (var z = 0; z < size; z++)
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                    samples[x + y * size + z * size * size] = z - 3.4f;

        var vertices = new List<TerrainVertex>();
        var indices = new List<ushort>();
        Assert.True(SurfaceNets.Mesh(samples, size, 1f, (0f, 0f, 0f), vertices, indices));

        // Une couche de 7 × 7 cellules → 49 sommets, 6 × 6 quads intérieurs.
        Assert.Equal(49, vertices.Count);
        Assert.Equal(36 * 6, indices.Count);
        foreach (var v in vertices)
        {
            Assert.Equal(3.4f, v.Z, 4);
            Assert.Equal(127, (sbyte)((v.Packed >> 16) & 0xFF)); // normale +Z, vers le vide
        }
    }

    [Fact]
    public void Surface_Nets_Puts_A_Sphere_On_Its_Radius()
    {
        const int size = 24;
        const float cell = 1f;
        const float radius = 8.5f;
        var c = (size - 1) * 0.5f;
        var samples = new float[size * size * size];
        for (var z = 0; z < size; z++)
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                    samples[x + y * size + z * size * size] =
                        MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c) + (z - c) * (z - c)) - radius;

        var vertices = new List<TerrainVertex>();
        var indices = new List<ushort>();
        Assert.True(SurfaceNets.Mesh(samples, size, cell, (-c, -c, -c), vertices, indices));
        Assert.NotEmpty(indices);

        foreach (var v in vertices)
        {
            var r = MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            Assert.InRange(r, radius - 0.35f * cell, radius + 0.35f * cell);

            // Normale tournée vers l'extérieur.
            var nx = (sbyte)(v.Packed & 0xFF) / 127f;
            var ny = (sbyte)((v.Packed >> 8) & 0xFF) / 127f;
            var nz = (sbyte)((v.Packed >> 16) & 0xFF) / 127f;
            Assert.True((nx * v.X + ny * v.Y + nz * v.Z) / r > 0.9f);
        }

        // Surface fermée : chaque arête est partagée par exactement deux triangles.
        var edges = new Dictionary<(int, int), int>();
        for (var i = 0; i < indices.Count; i += 3)
        {
            for (var e = 0; e < 3; e++)
            {
                int a = indices[i + e], b = indices[i + (e + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                edges[key] = edges.GetValueOrDefault(key) + 1;
            }
        }
        Assert.All(edges.Values, n => Assert.Equal(2, n));
    }

    [Fact]
    public void Range_Allocator_Reuses_And_Merges_Holes()
    {
        var arena = new RangeAllocator(100);
        var a = arena.Allocate(30);
        var b = arena.Allocate(30);
        var c = arena.Allocate(30);
        Assert.Equal((0, 30, 60), (a, b, c));
        Assert.Equal(-1, arena.Allocate(20));

        arena.Free(b, 30);
        Assert.Equal(30, arena.Allocate(25));
        arena.Free(30, 25);
        arena.Free(a, 30);
        arena.Free(c, 30);

        Assert.Equal(100, arena.FreeCount);
        Assert.Equal(1, arena.HoleCount);
        Assert.Equal(0, arena.Allocate(100));
    }

    [Fact]
    public void Field_Is_Rock_Below_And_Void_Above_And_Carves_Craters()
    {
        var field = new TerrainField(Moon());
        var dir = new DVec3(0.2, 0.4, 0.9).Normalized();
        var ground = field.Radius + field.Height(dir);

        Assert.True(field.Distance(dir * (ground - 50.0)) < 0.0);
        Assert.True(field.Distance(dir * (ground + 50.0)) > 0.0);

        // Un creusement transforme la roche en vide.
        var center = dir * (ground - 20.0);
        field.Excavate(center, 40.0);
        Assert.True(field.Distance(center) > 0.0);
        Assert.Equal(1, field.Revision);
    }

    [Fact]
    public void Voxel_Terrain_Converges_To_Fine_Chunks_Under_The_Camera()
    {
        var body = Moon();
        var terrain = new VoxelTerrain(body);
        var scene = new SceneView();
        var frame = new BodyFrame(1.0, 0.0);

        var dir = new DVec3(0.3, 0.2, 0.93).Normalized();
        var camera = dir * (body.Radius + terrain.SurfaceHeight(dir) + 300.0);
        var uploaded = new HashSet<int>();

        var watch = Stopwatch.StartNew();
        // Borné par le temps seul : un exécuteur de CI à 2 cœurs maille bien plus lentement.
        for (var i = 0; watch.Elapsed < TimeSpan.FromSeconds(120); i++)
        {
            scene.TerrainDraws.Clear();
            terrain.Update(camera, frame, -camera, scene);

            foreach (var up in scene.TerrainUploads)
                Assert.True(uploaded.Add(up.Id));
            foreach (var id in scene.TerrainFrees)
                Assert.True(uploaded.Remove(id), "libération d'un tronçon jamais téléversé");
            scene.TerrainUploads.Clear();
            scene.TerrainFrees.Clear();

            if (terrain.PendingJobs == 0 && i > 2)
                break;
            Thread.Sleep(2);
        }

        output.WriteLine($"{watch.ElapsedMilliseconds} ms, {terrain.DrawnChunks} tronçons dessinés, " +
                         $"{terrain.GpuChunks} sur le GPU, {terrain.GpuVertices} sommets, niveau {terrain.DeepestDrawnLevel}/{terrain.MaxLevel}, " +
                         $"{terrain.JobsDone} tâches ({terrain.EmptyJobs} vides, {terrain.DiscardedJobs} jetées, {terrain.RepeatJobs} refaites, {terrain.EvictedChunks} évincés), {terrain.MeshMilliseconds / Math.Max(terrain.JobsDone, 1):0.0} ms/tâche, " +
                         $"par niveau [{string.Join(' ', terrain.MeshedPerLevel())}]");

        Assert.Equal(0, terrain.PendingJobs);
        Assert.Equal(terrain.MaxLevel, terrain.DeepestDrawnLevel);
        Assert.InRange(terrain.GpuVertices, 1, SceneView.TerrainVertexBudget);
        Assert.All(scene.TerrainDraws, d => Assert.Contains(d.ChunkId, uploaded));

        // Le tronçon le plus proche est à quelques centaines de mètres de la caméra (km relatifs).
        var nearest = scene.TerrainDraws.Min(d => MathF.Sqrt(d.Ox * d.Ox + d.Oy * d.Oy + d.Oz * d.Oz));
        Assert.True(nearest < 1.0f, $"tronçon le plus proche à {nearest} km");
    }

    /// <summary>
    /// Vu de loin, le relief autour d'une zone aplanie (pas de tir, gare, colonie) reste à son niveau : les
    /// tronçons grossiers étaient abaissés d'une fois et demie leur cellule (fosses de 20 à 150 m qui se
    /// creusaient en dézoomant et se rebouchaient en rezoomant).
    /// </summary>
    [Fact]
    public void Coarse_Chunks_Keep_Flattened_Zones_At_Their_Level()
    {
        var body = Moon();
        var terrain = new VoxelTerrain(body);
        var field = terrain.Field;
        var center = new DVec3(0.3, 0.2, 0.93).Normalized();
        var level = field.FlattenPad(center, 300.0);
        var east = DVec3.UnitY.Cross(center).Normalized();
        var worst = 0.0;
        for (var lod = terrain.MaxLevel - 8; lod <= terrain.MaxLevel; lod++)
            foreach (var offset in new[] { 0.0, 80.0, 150.0, -150.0 })
            {
                var dir = (center + east * (offset / body.Radius)).Normalized();
                worst = Math.Max(worst, Math.Abs(terrain.ChunkHeight(dir, lod) - level));
            }
        Assert.True(worst < 1.0, $"tronçons grossiers à {worst:0.0} m du niveau de la zone aplanie");
    }
}
