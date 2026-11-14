using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Prospection d'un corps : cases de 2° × 2° balayées par un spectromètre en orbite, avec
/// les teneurs relevées (glace, régolithe, métaux, hélium-3) et les gisements remarquables.
/// </summary>
public sealed class ResourceSurvey
{
    public const int W = 180, H = 90;
    public const double Cell = 2.0;

    /// <summary>Demi-ouverture du champ du spectromètre (la bande au sol s'élargit avec l'altitude).</summary>
    public const double FieldHalfAngle = 30.0 * Math.PI / 180.0;

    /// <summary>Demi-largeur de bande au sol maximale (angle au centre du corps).</summary>
    public const double MaxSwath = 12.0 * Math.PI / 180.0;

    public readonly bool[] Covered = new bool[W * H];
    /// <summary>Teneurs relevées, par ressource brute (même ordre que <see cref="Resources.Raw"/>).</summary>
    public readonly float[][] Grade = [.. Resources.Raw.Select(_ => new float[W * H])];
    public int Count { get; private set; }
    /// <summary>Augmente à chaque case relevée (cache des cartes et des gisements).</summary>
    public int Version { get; private set; }

    /// <summary>Part de la surface relevée (cases pondérées par leur aire).</summary>
    public double Fraction
    {
        get
        {
            double done = 0.0, total = 0.0;
            for (var j = 0; j < H; j++)
            {
                var weight = Math.Cos(Lat(j) * Math.PI / 180.0);
                for (var i = 0; i < W; i++)
                {
                    total += weight;
                    if (Covered[j * W + i])
                        done += weight;
                }
            }
            return done / total;
        }
    }

    public static double Lat(int j) => 90.0 - (j + 0.5) * Cell;
    public static double Lon(int i) => -180.0 + (i + 0.5) * Cell;

    /// <summary>Direction (repère du corps) d'une latitude et d'une longitude en degrés.</summary>
    public static DVec3 Direction(double latDeg, double lonDeg)
    {
        var (lat, lon) = (latDeg * Math.PI / 180.0, lonDeg * Math.PI / 180.0);
        return new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
    }

    public static (double Lat, double Lon) LatLon(DVec3 bodyDirection)
    {
        var d = bodyDirection.Normalized();
        return (Math.Asin(Math.Clamp(d.Y, -1.0, 1.0)) * 180.0 / Math.PI, Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI);
    }

    public static int Index(double latDeg, double lonDeg)
    {
        var j = Math.Clamp((int)((90.0 - latDeg) / Cell), 0, H - 1);
        var i = ((int)Math.Floor((lonDeg + 180.0) / Cell) % W + W) % W;
        return j * W + i;
    }

    public bool Has(double latDeg, double lonDeg) => Covered[Index(latDeg, lonDeg)];

    /// <summary>Demi-largeur de la bande relevée (angle au centre) depuis cette altitude.</summary>
    public static double Swath(double altitude, double radius) =>
        Math.Clamp(altitude * Math.Tan(FieldHalfAngle) / radius, 0.3 * Math.PI / 180.0, MaxSwath);

    /// <summary>Relève les cases à moins de <paramref name="swath"/> (rad) de la direction donnée ; renvoie le nombre de nouvelles.</summary>
    public int Mark(CelestialBody body, DVec3 bodyDirection, double swath, TerrainField? field)
    {
        var d = bodyDirection.Normalized();
        var (lat, lon) = LatLon(d);
        var swathDeg = swath * 180.0 / Math.PI;
        var cosSwath = Math.Cos(swath);
        var j0 = Math.Clamp((int)((90.0 - Math.Min(lat + swathDeg + Cell, 90.0)) / Cell), 0, H - 1);
        var j1 = Math.Clamp((int)((90.0 - Math.Max(lat - swathDeg - Cell, -90.0)) / Cell), 0, H - 1);
        var added = 0;
        for (var j = j0; j <= j1; j++)
        {
            var cosLat = Math.Cos(Lat(j) * Math.PI / 180.0);
            var span = cosLat < 1e-3 ? 180.0 : Math.Min(180.0, (swathDeg + Cell) / cosLat);
            var steps = (int)Math.Ceiling(span / Cell);
            var center = (int)Math.Floor((lon + 180.0) / Cell);
            for (var k = -steps; k <= steps; k++)
            {
                var i = ((center + k) % W + W) % W;
                var index = j * W + i;
                if (Covered[index] || Direction(Lat(j), Lon(i)).Dot(d) < cosSwath)
                    continue;
                Covered[index] = true;
                var grades = Deposits.At(body, Direction(Lat(j), Lon(i)), field);
                for (var r = 0; r < Resources.Raw.Length; r++)
                    Grade[r][index] = (float)grades.GetValueOrDefault(Resources.Raw[r]);
                added++;
            }
        }
        if (added > 0)
        {
            Count += added;
            Version++;
        }
        return added;
    }

    /// <summary>Tout relevé d'un coup (anciennes sauvegardes, triche de test).</summary>
    public void MarkAll(CelestialBody body, TerrainField? field)
    {
        for (var j = 0; j < H; j++)
            for (var i = 0; i < W; i++)
                Mark(body, Direction(Lat(j), Lon(i)), 0.01 * Math.PI / 180.0, field);
    }

    /// <summary>Gisement remarquable : teneur relevée en un lieu.</summary>
    public readonly record struct Hotspot(string Resource, double Lat, double Lon, double Grade);

    /// <summary>Teneur à partir de laquelle un gisement vaut d'être signalé.</summary>
    public static double Notable(string resource) => resource switch
    {
        Resources.Ice => 0.03,
        Resources.Metals => 0.15,
        Resources.Helium3 => 3.5e-5,
        _ => double.PositiveInfinity, // le régolithe est partout : pas de gisement à signaler
    };

    /// <summary>
    /// Meilleurs gisements relevés de chaque ressource : les plus riches, à plus de 12° les uns
    /// des autres, au-dessus du seuil de <see cref="Notable"/>.
    /// </summary>
    public List<Hotspot> Hotspots(int perResource = 5)
    {
        var list = new List<Hotspot>();
        var cosApart = Math.Cos(12.0 * Math.PI / 180.0);
        for (var r = 0; r < Resources.Raw.Length; r++)
        {
            var resource = Resources.Raw[r];
            var floor = Notable(resource);
            var grade = Grade[r];
            var picked = new List<DVec3>();
            foreach (var index in Enumerable.Range(0, W * H).Where(k => Covered[k] && grade[k] >= floor).OrderByDescending(k => grade[k]))
            {
                var (lat, lon) = (Lat(index / W), Lon(index % W));
                var dir = Direction(lat, lon);
                if (picked.Any(p => p.Dot(dir) > cosApart))
                    continue;
                picked.Add(dir);
                list.Add(new Hotspot(resource, lat, lon, grade[index]));
                if (picked.Count >= perResource)
                    break;
            }
        }
        return list;
    }

    /// <summary>Cases relevées en texte compact (bits en base 64) pour la sauvegarde.</summary>
    public string Encode()
    {
        var bytes = new byte[(W * H + 7) / 8];
        for (var k = 0; k < W * H; k++)
            if (Covered[k])
                bytes[k >> 3] |= (byte)(1 << (k & 7));
        return Convert.ToBase64String(bytes);
    }

    public static ResourceSurvey Decode(string text, CelestialBody body, TerrainField? field)
    {
        var survey = new ResourceSurvey();
        var bytes = Convert.FromBase64String(text);
        for (var k = 0; k < W * H && (k >> 3) < bytes.Length; k++)
            if ((bytes[k >> 3] & (1 << (k & 7))) != 0)
                survey.Mark(body, Direction(Lat(k / W), Lon(k % W)), 0.01 * Math.PI / 180.0, field);
        return survey;
    }
}
