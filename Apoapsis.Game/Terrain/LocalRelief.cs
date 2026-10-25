namespace Apoapsis.Game;

/// <summary>
/// Relief fin (~45 m) autour des sites de lancement, d'après les tuiles d'altitude
/// Terrarium (<c>tools/relief_local.py</c>) : grilles latitude/longitude en float32,
/// lignes du nord au sud, dans <c>data/&lt;corps&gt;/local</c>. Fondu dans le relief
/// mondial sur le dernier cinquième de chaque bord.
/// </summary>
public sealed class LocalRelief
{
    public double Lat0, Lat1, Lon0, Lon1;
    public int Width, Height;
    public float[] Data = [];
    public double Min, Max;

    private static readonly Dictionary<string, LocalRelief[]> Cache = [];

    public static LocalRelief[] For(string bodyId)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(bodyId, out var hit))
                return hit;
            var list = new List<LocalRelief>();
            foreach (var dir in ElevationMap.CandidateDirectories(bodyId).Select(d => Path.Combine(d, "local")).Where(Directory.Exists).Take(1))
                foreach (var json in Directory.GetFiles(dir, "*.json"))
                {
                    try
                    {
                        var o = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(json))!;
                        var bytes = File.ReadAllBytes(Path.ChangeExtension(json, ".f32"));
                        var r = new LocalRelief
                        {
                            Lat0 = (double)o["lat0"]!, Lat1 = (double)o["lat1"]!, Lon0 = (double)o["lon0"]!, Lon1 = (double)o["lon1"]!,
                            Width = (int)o["width"]!, Height = (int)o["height"]!,
                        };
                        r.Data = new float[bytes.Length / 4];
                        Buffer.BlockCopy(bytes, 0, r.Data, 0, r.Data.Length * 4);
                        if (r.Data.Length == r.Width * r.Height)
                        {
                            (r.Min, r.Max) = (r.Data.Min(), r.Data.Max());
                            list.Add(r);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[apoapsis] relief local illisible ({json}) : {ex.Message}");
                    }
                }
            if (list.Count > 0)
                Console.WriteLine($"[apoapsis] relief local {bodyId} : {list.Count} sites");
            return Cache[bodyId] = [.. list];
        }
    }

    /// <summary>Hauteur (m) et poids du relief local (1 au centre, 0 hors de la grille).</summary>
    public (double Height, double Weight) Sample(double lat, double lon)
    {
        var u = (lon - Lon0) / (Lon1 - Lon0);
        var v = (Lat1 - lat) / (Lat1 - Lat0);
        if (u <= 0.0 || u >= 1.0 || v <= 0.0 || v >= 1.0)
            return (0.0, 0.0);
        var edge = Math.Min(Math.Min(u, 1.0 - u), Math.Min(v, 1.0 - v));
        var w = Math.Clamp(edge / 0.2, 0.0, 1.0);
        w = w * w * (3.0 - 2.0 * w);

        var fx = u * Width - 0.5;
        var fy = v * Height - 0.5;
        var x0 = Math.Clamp((int)Math.Floor(fx), 0, Width - 2);
        var y0 = Math.Clamp((int)Math.Floor(fy), 0, Height - 2);
        var tx = Math.Clamp(fx - x0, 0.0, 1.0);
        var ty = Math.Clamp(fy - y0, 0.0, 1.0);
        var i = y0 * Width + x0;
        var a = Data[i] + (Data[i + 1] - Data[i]) * tx;
        var b = Data[i + Width] + (Data[i + Width + 1] - Data[i + Width]) * tx;
        return (a + (b - a) * ty, w);
    }
}
