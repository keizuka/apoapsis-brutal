using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Mailleur Surface Nets (Gibson 1998, forme de Mikola Lysenko) : un sommet par
/// cellule que traverse l'isosurface zéro, placé à la moyenne des points de
/// passage sur ses arêtes, puis un quadrilatère par arête de grille qui change
/// de signe, reliant les quatre cellules qui la bordent.
///
/// Comparé aux Marching Cubes, il donne moitié moins de triangles, des quads
/// réguliers et aucune table de cas — idéal pour un terrain lisse à LOD.
/// </summary>
public static class SurfaceNets
{
    /// <summary>
    /// Maille une grille de <paramref name="size"/>³ échantillons (x le plus rapide).
    /// L'échantillon (i, j, k) est en <c>origin + (i, j, k) · cell</c>, en mètres
    /// relatifs au centre du tronçon. Renvoie false si le maillage déborde.
    /// </summary>
    public static bool Mesh(
        ReadOnlySpan<float> samples,
        int size,
        float cell,
        (float X, float Y, float Z) origin,
        List<TerrainVertex> vertices,
        List<ushort> indices,
        Func<int, int, int, byte>? material = null)
    {
        vertices.Clear();
        indices.Clear();

        var cells = size - 1;
        var cellIndex = new int[cells * cells * cells];
        var s1 = size;
        var s2 = size * size;

        Span<float> corner = stackalloc float[8];

        // 1) Un sommet par cellule traversée.
        for (var z = 0; z < cells; z++)
        {
            for (var y = 0; y < cells; y++)
            {
                for (var x = 0; x < cells; x++)
                {
                    var baseIndex = x + y * s1 + z * s2;
                    var mask = 0;
                    for (var c = 0; c < 8; c++)
                    {
                        var v = samples[baseIndex + (c & 1) + ((c >> 1) & 1) * s1 + ((c >> 2) & 1) * s2];
                        corner[c] = v;
                        if (v < 0f)
                            mask |= 1 << c;
                    }

                    var ci = x + y * cells + z * cells * cells;
                    if (mask == 0 || mask == 0xFF)
                    {
                        cellIndex[ci] = -1;
                        continue;
                    }

                    // Moyenne des points de passage sur les 12 arêtes.
                    float sx = 0f, sy = 0f, sz = 0f;
                    var crossings = 0;
                    for (var e = 0; e < 12; e++)
                    {
                        var (a, b) = Edges[e];
                        var da = corner[a];
                        var db = corner[b];
                        if ((da < 0f) == (db < 0f))
                            continue;

                        var t = da / (da - db);
                        sx += (a & 1) + (((b & 1) - (a & 1)) * t);
                        sy += ((a >> 1) & 1) + ((((b >> 1) & 1) - ((a >> 1) & 1)) * t);
                        sz += ((a >> 2) & 1) + ((((b >> 2) & 1) - ((a >> 2) & 1)) * t);
                        crossings++;
                    }

                    sx /= crossings;
                    sy /= crossings;
                    sz /= crossings;

                    // Normale : gradient de l'interpolation trilinéaire au centre de la cellule.
                    var gx = (corner[1] - corner[0]) + (corner[3] - corner[2]) + (corner[5] - corner[4]) + (corner[7] - corner[6]);
                    var gy = (corner[2] - corner[0]) + (corner[3] - corner[1]) + (corner[6] - corner[4]) + (corner[7] - corner[5]);
                    var gz = (corner[4] - corner[0]) + (corner[5] - corner[1]) + (corner[6] - corner[2]) + (corner[7] - corner[3]);

                    if (vertices.Count >= ushort.MaxValue)
                        return false;

                    cellIndex[ci] = vertices.Count;
                    vertices.Add(TerrainVertex.Create(
                        origin.X + (x + sx) * cell,
                        origin.Y + (y + sy) * cell,
                        origin.Z + (z + sz) * cell,
                        gx, gy, gz,
                        material?.Invoke(x, y, z) ?? 0));
                }
            }
        }

        // 2) Un quad par arête qui change de signe, entre les 4 cellules qui la bordent.
        for (var z = 0; z < cells; z++)
        {
            for (var y = 0; y < cells; y++)
            {
                for (var x = 0; x < cells; x++)
                {
                    var p = x + y * s1 + z * s2;
                    var inside = samples[p] < 0f;

                    for (var axis = 0; axis < 3; axis++)
                    {
                        // Les deux autres axes ; il faut la rangée de cellules d'avant.
                        var u = (axis + 1) % 3;
                        var v = (axis + 2) % 3;
                        var coords = (x, y, z);
                        if (Get(coords, u) == 0 || Get(coords, v) == 0)
                            continue;

                        var q = p + Step(axis, s1, s2);
                        if ((samples[q] < 0f) == inside)
                            continue;

                        var du = StepCell(u, cells);
                        var dv = StepCell(v, cells);
                        var c0 = x + y * cells + z * cells * cells;
                        var a = cellIndex[c0];
                        var b = cellIndex[c0 - du];
                        var c = cellIndex[c0 - du - dv];
                        var d = cellIndex[c0 - dv];
                        if (a < 0 || b < 0 || c < 0 || d < 0)
                            continue;

                        // Orientation selon le sens de traversée (sortie de la roche).
                        if (inside)
                            AddQuad(indices, a, b, c, d);
                        else
                            AddQuad(indices, a, d, c, b);
                    }
                }
            }
        }

        return true;
    }

    private static void AddQuad(List<ushort> indices, int a, int b, int c, int d)
    {
        indices.Add((ushort)a);
        indices.Add((ushort)b);
        indices.Add((ushort)c);
        indices.Add((ushort)a);
        indices.Add((ushort)c);
        indices.Add((ushort)d);
    }

    private static int Get((int X, int Y, int Z) c, int axis) => axis switch { 0 => c.X, 1 => c.Y, _ => c.Z };

    private static int Step(int axis, int s1, int s2) => axis switch { 0 => 1, 1 => s1, _ => s2 };

    private static int StepCell(int axis, int cells) => axis switch { 0 => 1, 1 => cells, _ => cells * cells };

    /// <summary>Les 12 arêtes du cube, par numéros de coins (bit 0 = x, 1 = y, 2 = z).</summary>
    private static readonly (int A, int B)[] Edges =
    [
        (0, 1), (2, 3), (4, 5), (6, 7), // selon x
        (0, 2), (1, 3), (4, 6), (5, 7), // selon y
        (0, 4), (1, 5), (2, 6), (3, 7), // selon z
    ];
}
