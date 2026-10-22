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

    private static IEnumerable<string> CandidateDirectories(string id)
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

    private float At(int x, int y)
    {
        x = ((x % Width) + Width) % Width;
        y = Math.Clamp(y, 0, Height - 1);
        return Data[y * Width + x];
    }

    private static float Lerp(float a, float b, double t) => (float)(a + (b - a) * t);
}
