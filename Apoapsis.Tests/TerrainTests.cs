using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Relief : lecture du format ETOPO5 du projet Godot, échantillonnage et
/// construction du maillage. Les tests de données sont ignorés si
/// <c>tools/setup_terrain.sh</c> n'a pas été lancé (comme SPICE et l'AGC).
/// </summary>
public class TerrainTests
{
    private static CelestialBody Earth() => new()
    {
        Id = "earth",
        Name = "Terre",
        Mu = 3.986004418e14,
        Radius = 6_371_000.0,
        Color = new System.Numerics.Vector3(0.2f, 0.35f, 0.6f),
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
    public void Terrain_Builds_A_Clipped_Mesh()
    {
        var body = Earth();
        var terrain = new PlanetTerrain(body);
        terrain.Update(new DVec3(1.0, 0.0, 0.0), 0.0, 80e3);

        var scene = new SceneView
        {
            MeshVertices = new MeshVertex[SceneView.MaxMeshVertices],
            MeshIndices = new uint[SceneView.MaxMeshIndices],
        };

        // Caméra au centre du carré, regardant vers +Z : la moitié avant reste.
        terrain.Fill(new DVec3(body.Radius, 0.0, 0.0), new DVec3(0.0, 0.0, 1.0), scene);

        Assert.Equal((PlanetTerrain.Segments + 1) * (PlanetTerrain.Segments + 1), scene.MeshVertexCount);
        Assert.InRange(scene.MeshIndexCount, 1, SceneView.MaxMeshIndices);
        Assert.Equal(0, scene.MeshIndexCount % 3);

        // Aucun triangle ne doit passer derrière le plan proche.
        for (var i = 0; i < scene.MeshIndexCount; i++)
        {
            var v = scene.MeshVertices[scene.MeshIndices[i]];
            Assert.True(v.Z > 0.25f, "triangle conservé derrière la caméra");
        }
    }
}
