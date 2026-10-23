using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Relief équirectangulaire d'un corps (format du projet Godot) : float32
/// petit-boutiste en mètres, lignes de +90° à -90°, colonnes de -180° à +180°.
/// Les fichiers vivent dans <c>data/&lt;corps&gt;/elevation.f32</c> (+ .json) ;
/// <c>tools/setup_terrain.sh</c> les relie depuis le projet Godot.
/// </summary>
public sealed class ElevationMap
{
    public int Width { get; private init; }
    public int Height { get; private init; }
    public float[] Data { get; private init; } = [];
    public string Source { get; private init; } = "";
    public float Min { get; private init; } = -11000f;
    public float Max { get; private init; } = 9000f;

    private static readonly Dictionary<string, ElevationMap?> Cache = [];

    /// <summary>Charge (une fois) le relief du corps ; null si les données manquent.</summary>
    public static ElevationMap? For(CelestialBody body)
    {
        if (Cache.TryGetValue(body.Id, out var cached))
            return cached;

        var map = TryLoad(body);
        Cache[body.Id] = map;
        return map;
    }

    private static ElevationMap? TryLoad(CelestialBody body)
    {
        foreach (var dir in CandidateDirectories(body.Id))
        {
            var path = Path.Combine(dir, "elevation.f32");
            if (!File.Exists(path))
                continue;

            try
            {
                var bytes = File.ReadAllBytes(path);
                var data = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, data, 0, data.Length * 4);

                var (width, height) = ReadSize(Path.Combine(dir, "elevation.json"), data.Length);
                if (width <= 1 || height <= 1 || width * height != data.Length)
                    continue;

                var (min, max) = (float.MaxValue, float.MinValue);
                foreach (var h in data)
                {
                    if (h < min) min = h;
                    if (h > max) max = h;
                }

                Console.WriteLine($"[apoapsis] relief {body.Name} : {width}x{height} ({path})");
                return new ElevationMap
                {
                    Width = width,
                    Height = height,
                    Data = data,
                    Source = path,
                    Min = min,
                    Max = max,
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[apoapsis] relief illisible ({path}) : {ex.Message}");
            }
        }

        return null;
    }

    private static (int Width, int Height) ReadSize(string jsonPath, int samples)
    {
        if (File.Exists(jsonPath))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("width"u8, out var w) && root.TryGetProperty("height"u8, out var h))
                    return (w.GetInt32(), h.GetInt32());
            }
            catch
            {
                // métadonnées illisibles : on retombe sur les tailles connues
            }
        }

        // Tailles des jeux de données du projet Godot.
        foreach (var (w, h) in new[] { (4320, 2160), (1440, 720), (720, 360) })
            if (w * h == samples)
                return (w, h);

        return (0, 0);
    }

    /// <summary>Dossiers où chercher les données d'un corps : $APOAPSIS_TERRAIN puis data/&lt;corps&gt; en remontant.</summary>
    internal static IEnumerable<string> CandidateDirectories(string id)
    {
        var env = Environment.GetEnvironmentVariable("APOAPSIS_TERRAIN");
        if (!string.IsNullOrWhiteSpace(env))
        {
            yield return Path.Combine(env, id);
            yield return env;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            yield return Path.Combine(dir.FullName, "data", id);
            yield return Path.Combine(dir.FullName, "data", "terrain", id);
        }
    }

    /// <summary>Hauteur (m) à une latitude/longitude en degrés, interpolation bilinéaire.</summary>
    public float Sample(double latDeg, double lonDeg)
    {
        var fx = (lonDeg + 180.0) / 360.0 * Width - 0.5;
        var fy = (90.0 - latDeg) / 180.0 * Height - 0.5;
        var x0 = (int)Math.Floor(fx);
        var y0 = (int)Math.Floor(fy);
        var tx = fx - x0;
        var ty = fy - y0;

        var a = Lerp(At(x0, y0), At(x0 + 1, y0), tx);
        var b = Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), tx);
        return Lerp(a, b, ty);
    }

    /// <summary>Hauteur dans une direction du repère inertiel (pôle = +Y du jeu).</summary>
    public float SampleDirection(DVec3 direction, double spinAngle)
    {
        var d = direction.Normalized();
        var lat = Math.Asin(Math.Clamp(d.Y, -1.0, 1.0)) * 180.0 / Math.PI;
        var lon = Math.Atan2(-d.Z, d.X) - spinAngle;
        lon = (lon * 180.0 / Math.PI + 540.0) % 360.0 - 180.0;
        return Sample(lat, lon);
    }

    // Pyramide min/max : la cellule (x, y) du niveau k couvre les texels
    // [x·2^k, (x+1)·2^k] (bornes incluses, support de l'interpolation bilinéaire).
    private (float[] Min, float[] Max, int Width, int Height)[]? _pyramid;
    private readonly object _pyramidLock = new();

    /// <summary>
    /// Altitudes extrêmes (m) sur une boîte de latitude/longitude en degrés —
    /// la longitude peut déborder de ±180°. Coût constant : au plus 3 × 3 cellules
    /// du niveau de pyramide adapté à la taille de la boîte.
    /// </summary>
    public (float Min, float Max) RangeOver(double latMin, double latMax, double lonMin, double lonMax)
    {
        var pyramid = Pyramid();

        var fx0 = (lonMin + 180.0) / 360.0 * Width - 0.5;
        var fx1 = (lonMax + 180.0) / 360.0 * Width - 0.5;
        var fy0 = (90.0 - latMax) / 180.0 * Height - 0.5;
        var fy1 = (90.0 - latMin) / 180.0 * Height - 0.5;
        var span = Math.Max(Math.Max(fx1 - fx0, fy1 - fy0), 1.0);
        var level = Math.Clamp((int)Math.Ceiling(Math.Log2(span)), 0, pyramid.Length - 1);
        var (mins, maxs, w, h) = pyramid[level];
        var scale = 1.0 / (1 << level);

        var x0 = (int)Math.Floor(fx0 * scale);
        var x1 = (int)Math.Floor(fx1 * scale);
        var y0 = Math.Clamp((int)Math.Floor(fy0 * scale), 0, h - 1);
        var y1 = Math.Clamp((int)Math.Floor(fy1 * scale), 0, h - 1);
        if (x1 - x0 >= w)
            (x0, x1) = (0, w - 1);

        var (min, max) = (float.MaxValue, float.MinValue);
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var i = y * w + ((x % w) + w) % w;
                if (mins[i] < min) min = mins[i];
                if (maxs[i] > max) max = maxs[i];
            }
        }
        return (min, max);
    }

    private (float[] Min, float[] Max, int Width, int Height)[] Pyramid()
    {
        if (_pyramid is { } ready)
            return ready;

        lock (_pyramidLock)
        {
            if (_pyramid is { } built)
                return built;

            var levels = new List<(float[] Min, float[] Max, int Width, int Height)>();
            var mins = new float[Width * Height];
            var maxs = new float[Width * Height];
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    float a = At(x, y), b = At(x + 1, y), c = At(x, y + 1), d = At(x + 1, y + 1);
                    mins[y * Width + x] = Math.Min(Math.Min(a, b), Math.Min(c, d));
                    maxs[y * Width + x] = Math.Max(Math.Max(a, b), Math.Max(c, d));
                }
            }
            levels.Add((mins, maxs, Width, Height));

            while (levels[^1].Width > 1 || levels[^1].Height > 1)
            {
                var (pmin, pmax, pw, ph) = levels[^1];
                int w = (pw + 1) / 2, h = (ph + 1) / 2;
                var nmin = new float[w * h];
                var nmax = new float[w * h];
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var (lo, hi) = (float.MaxValue, float.MinValue);
                        for (var j = 0; j < 2; j++)
                        {
                            for (var i = 0; i < 2; i++)
                            {
                                var sx = Math.Min(x * 2 + i, pw - 1);
                                var sy = Math.Min(y * 2 + j, ph - 1);
                                lo = Math.Min(lo, pmin[sy * pw + sx]);
                                hi = Math.Max(hi, pmax[sy * pw + sx]);
                            }
                        }
                        nmin[y * w + x] = lo;
                        nmax[y * w + x] = hi;
                    }
                }
                levels.Add((nmin, nmax, w, h));
            }

            _pyramid = [.. levels];
            return _pyramid;
        }
    }

    private float At(int x, int y)
    {
        x = ((x % Width) + Width) % Width;
        y = Math.Clamp(y, 0, Height - 1);
        return Data[y * Width + x];
    }

    private static float Lerp(float a, float b, double t) => (float)(a + (b - a) * t);
}
