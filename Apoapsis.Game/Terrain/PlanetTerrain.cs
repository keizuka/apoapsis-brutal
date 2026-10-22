using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Terrain d'un corps céleste : un carré de relief centré sous le vaisseau,
/// projeté sur la sphère, maillé en triangles et coloré par altitude.
///
/// Le relief vient de <see cref="ElevationMap"/> quand les données sont là
/// (ETOPO5 pour la Terre, LOLA pour la Lune, MOLA pour Mars), sinon d'un bruit
/// procédural. La grille est reconstruite quatre fois par seconde ; chaque
/// frame, les sommets sont seulement ramenés dans le repère de la caméra (km),
/// ce qui garde la précision à l'échelle planétaire.
///
/// Ce n'est pas encore du voxel : c'est la hauteur géométrique qui servira de
/// champ de distance au mailleur Surface Nets (étape suivante).
/// </summary>
public sealed class PlanetTerrain
{
    /// <summary>Segments par côté de la grille (96 → 9 409 sommets, 18 432 triangles).</summary>
    public const int Segments = 96;

    private readonly DVec3[] _positions; // repère du corps, mètres
    private readonly DVec3[] _normals;
    private readonly uint[] _colors;
    private readonly uint[] _indices;
    private readonly float[] _viewDepth;
    private readonly bool _seaLevel;
    private readonly ElevationMap? _map;

    private int _count;
    private double _lastUt = double.NegativeInfinity;
    private double _lastSize = -1.0;
    private DVec3 _lastDir;

    public PlanetTerrain(CelestialBody body)
    {
        Body = body;
        _map = ElevationMap.For(body);
        _seaLevel = body.Id == "earth";

        var n = (Segments + 1) * (Segments + 1);
        _positions = new DVec3[n];
        _normals = new DVec3[n];
        _colors = new uint[n];
        _indices = new uint[Segments * Segments * 6];
        _viewDepth = new float[n];

        var k = 0;
        for (var j = 0; j < Segments; j++)
        {
            for (var i = 0; i < Segments; i++)
            {
                var a = (uint)(j * (Segments + 1) + i);
                var b = a + 1;
                var c = a + (uint)(Segments + 1);
                var d = c + 1;

                _indices[k++] = a;
                _indices[k++] = c;
                _indices[k++] = b;
                _indices[k++] = b;
                _indices[k++] = c;
                _indices[k++] = d;
            }
        }
    }

    public CelestialBody Body { get; }

    public bool HasRelief => _map is not null;

    public string Source => _map?.Source ?? "procédural";

    /// <summary>Reconstruit la grille si besoin (centre, altitude ou temps ont changé).</summary>
    public void Update(DVec3 subDirection, double ut, double altitude)
    {
        var size = Math.Clamp(altitude * 3.0, 25e3, 900e3);
        var moved = (subDirection - _lastDir).Length() > 0.0008; // ~5 km au sol
        if (_count > 0 && ut - _lastUt < 0.25 && !moved && Math.Abs(size - _lastSize) < size * 0.25)
            return;

        Build(subDirection, ut, size);
        _lastUt = ut;
        _lastDir = subDirection;
        _lastSize = size;
    }

    private void Build(DVec3 subDirection, double ut, double size)
    {
        var up = subDirection.Normalized();
        var pole = Math.Abs(up.Y) > 0.985 ? DVec3.UnitX : DVec3.UnitY;
        var east = pole.Cross(up).Normalized();
        var north = up.Cross(east);

        var radius = Body.Radius;
        var half = size * 0.5;
        var spin = Body.SpinRate * ut;

        // 1) Positions sur la sphère, altitude lue dans le modèle.
        for (var j = 0; j <= Segments; j++)
        {
            var v = j / (double)Segments * 2.0 - 1.0;
            for (var i = 0; i <= Segments; i++)
            {
                var u = i / (double)Segments * 2.0 - 1.0;
                var local = east * (u * half) + north * (v * half);
                var dir = (up * radius + local).Normalized();
                var height = HeightAt(dir, spin);

                _positions[j * (Segments + 1) + i] = dir * (radius + height);

                // Fondu sur le bord du carré : le relief se dissout dans l'espace
                // au lieu de finir sur une falaise nette.
                var edge = Math.Max(Math.Abs(u), Math.Abs(v));
                var fade = Math.Clamp((1.0 - edge) / 0.18, 0.0, 1.0);
                var alpha = (uint)(fade * fade * (3.0 - 2.0 * fade) * 255.0) << 24;
                _colors[j * (Segments + 1) + i] = (ColorFor(height) & 0x00FFFFFFu) | alpha;
            }
        }
        _count = (Segments + 1) * (Segments + 1);

        // 2) Normales par différences finies sur la grille.
        var stride = Segments + 1;
        for (var j = 0; j <= Segments; j++)
        {
            for (var i = 0; i <= Segments; i++)
            {
                var i0 = Math.Max(i - 1, 0);
                var i1 = Math.Min(i + 1, Segments);
                var j0 = Math.Max(j - 1, 0);
                var j1 = Math.Min(j + 1, Segments);

                var du = _positions[j * stride + i1] - _positions[j * stride + i0];
                var dv = _positions[j1 * stride + i] - _positions[j0 * stride + i];
                var n = du.Cross(dv);
                var outward = _positions[j * stride + i];

                if (n.LengthSquared() < 1e-9)
                    n = outward.Normalized();
                else
                {
                    n = n.Normalized();
                    if (n.Dot(outward) < 0.0)
                        n = -n;
                }

                _normals[j * stride + i] = n;
            }
        }
    }

    /// <summary>Hauteur (m) au-dessus de la sphère de référence.</summary>
    private double HeightAt(DVec3 direction, double spin)
    {
        // Détail procédural fin : donne du relief entre les mailles (ETOPO5 est à
        // ~9 km/pixel, la grille descend à 1-3 km).
        var detail = (Noise(direction * 900.0) * 2.0 - 1.0) * 90.0
                   + (Noise(direction * 3200.0) * 2.0 - 1.0) * 25.0;

        if (_map is not null)
        {
            var h = _map.SampleDirection(direction, spin);
            // Les océans sont ramenés au niveau de la mer, les cuvettes lunaires gardées.
            return (_seaLevel ? Math.Max(h, 0.0) : h) + (_seaLevel && h < 0.0 ? 0.0 : detail);
        }

        // Repli procédural : deux octaves de bruit sur la direction, sans couture.
        var a = Noise(direction * 24.0) * 2.0 - 1.0;
        var b = Noise(direction * 96.0) * 2.0 - 1.0;
        return a * 1500.0 + b * 320.0 + detail;
    }

    private uint ColorFor(double height)
    {
        if (_seaLevel && height <= 0.5)
            return MeshVertex.Rgb(28, 62, 118);

        if (height < 120.0)
            return MeshVertex.Rgb(196, 186, 150); // sable, côte

        if (height < 900.0)
            return MeshVertex.Rgb(74, 116, 68); // plaine

        if (height < 2200.0)
            return MeshVertex.Rgb(104, 100, 82); // relief

        if (height < 3200.0)
            return MeshVertex.Rgb(148, 142, 132); // roche

        return MeshVertex.Rgb(238, 242, 248); // neige
    }

    /// <summary>Bruit de valeur 3D déterministe, dans [0, 1].</summary>
    private static double Noise(DVec3 p)
    {
        var x = (int)Math.Floor(p.X);
        var y = (int)Math.Floor(p.Y);
        var z = (int)Math.Floor(p.Z);
        var fx = p.X - x;
        var fy = p.Y - y;
        var fz = p.Z - z;

        double H(int i, int j, int k)
        {
            var h = (uint)(i * 374761393 + j * 668265263 + k * 2147483647);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
        }

        var c000 = H(x, y, z);
        var c100 = H(x + 1, y, z);
        var c010 = H(x, y + 1, z);
        var c110 = H(x + 1, y + 1, z);
        var c001 = H(x, y, z + 1);
        var c101 = H(x + 1, y, z + 1);
        var c011 = H(x, y + 1, z + 1);
        var c111 = H(x + 1, y + 1, z + 1);

        double S(double t) => t * t * (3.0 - 2.0 * t);

        var u = S(fx);
        var v = S(fy);
        var w = S(fz);

        return Lerp(Lerp(Lerp(c000, c100, u), Lerp(c010, c110, u), v),
                    Lerp(Lerp(c001, c101, u), Lerp(c011, c111, u), v), w);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>
    /// Écrit les sommets (km relatifs caméra) et les indices dans la scène.
    /// Les triangles qui passent derrière le plan proche sont retirés : sans ça,
    /// un sommet à z ≈ 0 est projeté à l'infini et barre l'écran de grands éclats.
    /// </summary>
    public void Fill(DVec3 cameraRelativeToBody, DVec3 forward, SceneView scene)
    {
        if (_count == 0)
            return;

        var km = 1.0 / 1000.0;
        var n = Math.Min(_count, SceneView.MaxMeshVertices);
        var viewDepth = _viewDepth;
        for (var i = 0; i < n; i++)
        {
            var p = (_positions[i] - cameraRelativeToBody) * km;
            var normal = _normals[i];
            viewDepth[i] = (float)p.Dot(forward);
            scene.MeshVertices[i] = new MeshVertex
            {
                X = (float)p.X,
                Y = (float)p.Y,
                Z = (float)p.Z,
                Nx = (float)normal.X,
                Ny = (float)normal.Y,
                Nz = (float)normal.Z,
                Color = _colors[i],
            };
        }
        scene.MeshVertexCount = n;

        const float near = 0.25f; // km
        var write = 0;
        var maxIndices = Math.Min(_indices.Length, SceneView.MaxMeshIndices);
        for (var t = 0; t < _indices.Length; t += 3)
        {
            var a = _indices[t];
            var b = _indices[t + 1];
            var c = _indices[t + 2];
            if (viewDepth[a] < near || viewDepth[b] < near || viewDepth[c] < near)
                continue;

            scene.MeshIndices[write++] = a;
            scene.MeshIndices[write++] = b;
            scene.MeshIndices[write++] = c;
        }
        scene.MeshIndexCount = write;
    }
}
