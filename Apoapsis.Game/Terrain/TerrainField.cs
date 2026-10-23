using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Champ de distance signée du sol d'un corps, dans son repère fixe (mètres) :
/// négatif dans la roche, positif dans le vide. C'est la « matière » du terrain
/// voxel : <see cref="SurfaceNets"/> en extrait l'isosurface zéro.
///
/// La forme de base est la sphère de référence relevée par le relief réel
/// (<see cref="ElevationMap"/> : ETOPO5, LOLA, MOLA), plus un bruit fractal qui
/// donne du grain sous la résolution des cartes (~7 km/pixel). Les creusements
/// (<see cref="Excavate"/>) sont soustraits en CSG : c'est ce qui fait de ce
/// terrain un volume et non une simple carte de hauteur.
/// </summary>
public sealed class TerrainField
{
    private readonly ElevationMap? _map;
    // Retouches du sol, dans l'ordre (l'indice = révision) : creusements et pas de tir.
    private Crater[] _craters = [];
    private Crater[] _pads = [];

    public TerrainField(CelestialBody body)
    {
        Body = body;
        _map = ElevationMap.For(body);
        HasSea = body.Id == "earth";

        // Marges du bruit de détail ajoutées aux extrêmes de la carte.
        var (min, max) = _map is null ? (-2500.0, 2500.0) : (_map.Min, _map.Max);
        MinHeight = (HasSea ? Math.Max(min, 0.0) : min) - DetailAmplitude;
        MaxHeight = max + DetailAmplitude;
    }

    /// <summary>Somme des amplitudes du bruit de détail (m).</summary>
    public const double DetailAmplitude = 218.0;

    public CelestialBody Body { get; }

    public double Radius => Body.Radius;

    /// <summary>Le corps a un océan (niveau 0 m) : la Terre.</summary>
    public bool HasSea { get; }

    /// <summary>Altitude minimale du sol (m), creusements non compris.</summary>
    public double MinHeight { get; }

    /// <summary>Altitude maximale du sol (m).</summary>
    public double MaxHeight { get; }

    public bool HasRelief => _map is not null;

    public string Source => _map?.Source ?? "procédural";

    /// <summary>Incrémenté à chaque creusement : les tronçons touchés sont remaillés.</summary>
    public int Revision { get; private set; }

    /// <summary>Hauteur du sol (m) au-dessus de la sphère, sans l'océan.</summary>
    public double RawHeight(DVec3 direction)
    {
        var d = direction;
        var p = d * Radius;

        // Grain fractal en mètres : de 6 km (collines) à 45 m (bosses). Les
        // octaves fines restent douces (pentes < ~10°) : on doit pouvoir s'y poser.
        var detail = Signed(p / 6000.0) * 120.0
                   + Signed(p / 1800.0) * 70.0
                   + Signed(p / 520.0) * 20.0
                   + Signed(p / 150.0) * 6.0
                   + Signed(p / 45.0) * 2.0;

        if (_map is not null)
            return _map.SampleDirection(d, 0.0) + detail;

        // Repli procédural : deux octaves de bruit sur la direction, sans couture.
        return Signed(d * 24.0) * 1500.0 + Signed(d * 96.0) * 320.0 + detail;
    }

    /// <summary>Hauteur du sol (m), l'océan ramené au niveau de la mer, pas de tir aplanis.</summary>
    public double Height(DVec3 direction)
    {
        var h = RawHeight(direction);
        if (HasSea)
            h = Math.Max(h, 0.0);

        var pads = _pads;
        foreach (var pad in pads)
        {
            // Distance au sol ≈ corde × rayon (les pas de tir font quelques dizaines de mètres).
            var arc = (direction - pad.Center).Length() * Radius;
            if (arc >= pad.Radius)
                continue;
            var t = Math.Clamp((arc - pad.Radius * 0.65) / (pad.Radius * 0.35), 0.0, 1.0);
            t = t * t * (3.0 - 2.0 * t);
            h = pad.Level + (h - pad.Level) * t;
        }
        return h;
    }

    /// <summary>
    /// Distance signée approchée (m) du point <paramref name="p"/> (repère du
    /// corps) à la surface : r − (R + h), puis les creusements.
    /// </summary>
    public double Distance(DVec3 p)
    {
        var r = p.Length();
        var d = r - (Radius + Height(p / r));
        return Carve(p, d);
    }

    /// <summary>Distance pour une hauteur déjà connue (les tronçons la calculent par lot).</summary>
    public double Carve(DVec3 p, double distance)
    {
        var craters = _craters;
        foreach (var c in craters)
        {
            if (c.Pad)
                continue;
            var inside = c.Radius - (p - c.Center).Length();
            if (inside > distance)
                distance = inside;
        }
        return distance;
    }

    /// <summary>
    /// Bornes de l'altitude du sol (m) sur la boîte <paramref name="min"/> +
    /// <paramref name="size"/> (repère du corps) : pyramide min/max de la carte
    /// sur l'empreinte angulaire de la boîte, plus le bruit de détail et les
    /// creusements. Les nœuds de l'octree hors de ces bornes ne sont pas maillés.
    /// </summary>
    public (double Low, double High) HeightRange(DVec3 min, double size)
    {
        var global = (MinHeight, MaxHeight);
        if (_map is null)
            return WithCraters(global, min, size);

        var center = min + new DVec3(size, size, size) * 0.5;
        var r = center.Length();
        var halfDiagonal = size * 0.8660254;

        // Boîte trop grosse ou traversée par l'axe des pôles : bornes globales.
        var horizontal = Math.Sqrt(center.X * center.X + center.Z * center.Z);
        if (r < halfDiagonal * 4.0 || horizontal < halfDiagonal * 1.5)
            return WithCraters(global, min, size);

        // Empreinte : latitude/longitude du centre ± demi-diagonale vue du centre du corps.
        var lat = Math.Asin(Math.Clamp(center.Y / r, -1.0, 1.0)) * 180.0 / Math.PI;
        var lon = Math.Atan2(-center.Z, center.X) * 180.0 / Math.PI;
        var dLat = Math.Asin(Math.Min(halfDiagonal / r, 1.0)) * 180.0 / Math.PI;
        var dLon = Math.Asin(Math.Min(halfDiagonal / horizontal, 1.0)) * 180.0 / Math.PI;

        var (lo, hi) = _map.RangeOver(lat - dLat, lat + dLat, lon - dLon, lon + dLon);
        double low = lo - DetailAmplitude, high = hi + DetailAmplitude;
        if (HasSea)
            (low, high) = (Math.Max(low, 0.0), Math.Max(high, 0.0));
        return WithCraters((low, high), min, size);
    }

    private (double Low, double High) WithCraters((double Low, double High) range, DVec3 min, double size)
    {
        var craters = _craters;
        foreach (var c in craters)
        {
            if (c.Pad)
                continue;
            var max = min + new DVec3(size, size, size);
            var dx = Math.Max(Math.Max(min.X - c.Center.X, 0.0), c.Center.X - max.X);
            var dy = Math.Max(Math.Max(min.Y - c.Center.Y, 0.0), c.Center.Y - max.Y);
            var dz = Math.Max(Math.Max(min.Z - c.Center.Z, 0.0), c.Center.Z - max.Z);
            if (dx * dx + dy * dy + dz * dz <= c.Radius * c.Radius)
                range.Low = Math.Min(range.Low, c.Center.Length() - c.Radius - Radius);
        }
        return range;
    }

    /// <summary>Le point est sur la mer (pour la teinte et le reflet de l'eau).</summary>
    public bool IsWater(DVec3 p)
    {
        if (!HasSea)
            return false;
        var d = p.Normalized();
        foreach (var pad in _pads)
            if ((d - pad.Center).Length() * Radius < pad.Radius)
                return false; // un pas de tir sur la côte n'est pas de la mer
        return RawHeight(d) <= 0.0;
    }

    /// <summary>Creuse une sphère de <paramref name="radius"/> m dans le sol.</summary>
    public void Excavate(DVec3 center, double radius)
    {
        // Copie à l'écriture : les tâches de maillage lisent le tableau sans verrou.
        _craters = [.. _craters, new Crater(center, radius)];
        Revision++;
    }

    /// <summary>Un creusement touche la boîte [min, max] (repère du corps).</summary>
    public bool TouchesEdits(DVec3 min, DVec3 max, int sinceRevision)
    {
        var craters = _craters;
        for (var i = Math.Max(sinceRevision, 0); i < craters.Length; i++)
        {
            var c = craters[i];
            var dx = Math.Max(Math.Max(min.X - c.Center.X, 0.0), c.Center.X - max.X);
            var dy = Math.Max(Math.Max(min.Y - c.Center.Y, 0.0), c.Center.Y - max.Y);
            var dz = Math.Max(Math.Max(min.Z - c.Center.Z, 0.0), c.Center.Z - max.Z);
            if (dx * dx + dy * dy + dz * dz <= c.Radius * c.Radius)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Aplanit un disque de <paramref name="radius"/> m autour de la direction
    /// <paramref name="direction"/> (repère du corps) à la hauteur du sol en son
    /// centre, raccordé au relief sur le dernier tiers : un pas de tir.
    /// Renvoie l'altitude du plateau (m).
    /// </summary>
    public double FlattenPad(DVec3 direction, double radius)
    {
        var d = direction.Normalized();
        var level = Height(d);
        var pad = new Crater(d, radius, Pad: true, Level: level);
        _pads = [.. _pads, pad];

        // Pour l'invalidation des tronçons, le plateau est vu comme une sphère posée au sol.
        _craters = [.. _craters, pad with { Center = d * (Radius + level) }];
        Revision++;
        return level;
    }

    /// <summary>Retouches dans l'ordre (sauvegarde) : creusement ou pas de tir, centre (repère du corps / direction) et rayon.</summary>
    public IEnumerable<(bool Pad, DVec3 Center, double Radius)> Edits()
    {
        var pads = _pads;
        var p = 0;
        foreach (var c in _craters)
        {
            // Un pas de tir apparaît dans les deux listes : on rend sa direction.
            if (c.Pad)
                yield return (true, pads[p++].Center, c.Radius);
            else
                yield return (false, c.Center, c.Radius);
        }
    }

    /// <summary>Rejoue des retouches sauvegardées (dans l'ordre).</summary>
    public void Apply(IEnumerable<(bool Pad, DVec3 Center, double Radius)> edits)
    {
        foreach (var (pad, center, radius) in edits)
        {
            if (pad)
                FlattenPad(center, radius);
            else
                Excavate(center, radius);
        }
    }

    /// <summary>Retouche : creusement (sphère vidée) ou pas de tir (Center = direction, Level = altitude).</summary>
    private readonly record struct Crater(DVec3 Center, double Radius, bool Pad = false, double Level = 0.0);

    private static double Signed(DVec3 p) => Noise(p) * 2.0 - 1.0;

    /// <summary>Bruit de valeur 3D déterministe, dans [0, 1].</summary>
    public static double Noise(DVec3 p)
    {
        var fx0 = Math.Floor(p.X);
        var fy0 = Math.Floor(p.Y);
        var fz0 = Math.Floor(p.Z);
        var x = (long)fx0;
        var y = (long)fy0;
        var z = (long)fz0;

        var u = Smooth(p.X - fx0);
        var v = Smooth(p.Y - fy0);
        var w = Smooth(p.Z - fz0);

        return Lerp(
            Lerp(Lerp(Hash(x, y, z), Hash(x + 1, y, z), u), Lerp(Hash(x, y + 1, z), Hash(x + 1, y + 1, z), u), v),
            Lerp(Lerp(Hash(x, y, z + 1), Hash(x + 1, y, z + 1), u), Lerp(Hash(x, y + 1, z + 1), Hash(x + 1, y + 1, z + 1), u), v),
            w);
    }

    private static double Hash(long i, long j, long k)
    {
        var h = (ulong)(i * 374761393L + j * 668265263L + k * 2147483647L);
        h = (h ^ (h >> 13)) * 1274126177UL;
        h ^= h >> 16;
        return (h & 0xFFFF) / 65535.0;
    }

    private static double Smooth(double t) => t * t * (3.0 - 2.0 * t);

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
