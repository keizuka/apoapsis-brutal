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
    private readonly (LocalRelief Relief, DVec3 Center, double CosReach)[] _local;

    public TerrainField(CelestialBody body)
    {
        Body = body;
        _map = ElevationMap.For(body);
        _local = _map is null ? [] : [.. LocalRelief.For(body.Id).Select(r =>
        {
            double lat = (r.Lat0 + r.Lat1) * 0.5 * Math.PI / 180.0, lon = (r.Lon0 + r.Lon1) * 0.5 * Math.PI / 180.0;
            var half = Math.Max(r.Lat1 - r.Lat0, r.Lon1 - r.Lon0) * Math.PI / 180.0;
            return (r, new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon)), Math.Cos(half));
        })];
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
        {
            var h = (double)_map.SampleDirection(d, 0.0);
            // Relief fin près des sites : il remplace la carte mondiale et presque tout
            // le grain fractal (sinon une côte basse comme Canaveral devient un archipel).
            foreach (var (relief, center, cosReach) in _local)
            {
                if (d.Dot(center) < cosReach)
                    continue;
                var lat = Math.Asin(Math.Clamp(d.Y, -1.0, 1.0)) * 180.0 / Math.PI;
                var lon = Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI;
                var (local, w) = relief.Sample(lat, lon);
                if (w <= 0.0)
                    continue;
                h += (local - h) * w;
                detail *= 1.0 - 0.95 * w;
            }
            return h + detail;
        }

        // Repli procédural : deux octaves de bruit sur la direction, sans couture.
        return Signed(d * 24.0) * 1500.0 + Signed(d * 96.0) * 320.0 + detail;
    }

    /// <summary>Hauteur du sol (m), l'océan ramené au niveau de la mer, pas de tir aplanis.</summary>
    public double Height(DVec3 direction) => Height(direction, _pads);

    /// <summary>
    /// Zones aplanies dont la portée passe à moins de <paramref name="radius"/> m (à la surface) de la direction : une
    /// grille de tronçon n'interroge qu'elles (une ou deux, au lieu de toutes celles d'un centre spatial).
    /// </summary>
    internal Crater[] PadsNear(DVec3 direction, double radius) =>
        [.. _pads.Where(p => Math.Acos(Math.Clamp(direction.Dot(p.Center), -1.0, 1.0)) * Radius < radius + p.Radius + p.HalfLength)];

    /// <summary>Hauteur du sol en ne tenant compte que des zones <paramref name="pads"/> (celles à portée de la direction).</summary>
    internal double Height(DVec3 direction, Crater[] pads)
    {
        var h = RawHeight(direction);
        if (HasSea)
            h = Math.Max(h, 0.0);

        foreach (var pad in pads)
        {
            // Rejet rapide : zone (et bande) entière plus loin que sa portée.
            var reach = (pad.Radius + pad.HalfLength) / Radius;
            if (direction.Dot(pad.Center) < 1.0 - 0.5 * reach * reach)
                continue;
            var arc = ZoneArc(direction, pad);
            if (arc >= pad.Radius)
                continue;
            var t = Math.Clamp((arc - pad.Radius * 0.65) / (pad.Radius * 0.35), 0.0, 1.0);
            t = t * t * (3.0 - 2.0 * t);
            h = pad.Level + (h - pad.Level) * t;
        }
        return h;
    }

    /// <summary>
    /// Plafond d'un tronçon grossier : le niveau le plus bas des zones aplanies à moins de leur rayon +
    /// <paramref name="margin"/> m de cette direction (+∞ sinon). Une surface grossière qui l'ignore passerait
    /// au-dessus du revêtement et des vaisseaux posés en attendant les tronçons fins.
    /// </summary>
    public double ZoneCap(DVec3 direction, double margin) => ZoneCap(direction, margin, _pads);

    internal double ZoneCap(DVec3 direction, double margin, Crater[] pads)
    {
        var cap = double.PositiveInfinity;
        foreach (var pad in pads)
        {
            var reach = (pad.Radius + pad.HalfLength + margin) / Radius;
            if (direction.Dot(pad.Center) < 1.0 - 0.5 * reach * reach)
                continue;
            if (ZoneArc(direction, pad) < pad.Radius + margin)
                cap = Math.Min(cap, pad.Level);
        }
        return cap;
    }

    /// <summary>Part (0..1) d'aplanissement d'un pas de tir ou d'une piste dans cette direction (1 = plein).</summary>
    public double FlattenWeight(DVec3 direction) => FlattenWeight(direction, _pads);

    internal double FlattenWeight(DVec3 direction, Crater[] pads)
    {
        var w = 0.0;
        foreach (var pad in pads)
        {
            var reach = (pad.Radius + pad.HalfLength) / Radius;
            if (direction.Dot(pad.Center) < 1.0 - 0.5 * reach * reach)
                continue;
            var arc = ZoneArc(direction, pad);
            if (arc >= pad.Radius)
                continue;
            var t = Math.Clamp((arc - pad.Radius * 0.65) / (pad.Radius * 0.35), 0.0, 1.0);
            w = Math.Max(w, 1.0 - t * t * (3.0 - 2.0 * t));
        }
        return w;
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
        var holes = _holes;
        foreach (var c in holes)
        {
            var inside = c.Radius - (p - c.Center).Length();
            if (inside > distance)
                distance = inside;
        }
        // Tubes (voies ferrées) : seulement ceux de la case du point (ils sont des centaines le long d'une ligne).
        if (_tubes.Count > 0 && _tubes.TryGetValue(TubeCell(p), out var near))
            foreach (var c in near)
            {
                var inside = c.Radius - TubeGap(p, c);
                if (inside > distance)
                    distance = inside;
            }
        return distance;
    }

    /// <summary>Creusements sphériques (ni pas de tir ni tubes), pour <see cref="Carve"/>.</summary>
    private Crater[] _holes = [];

    /// <summary>Tubes par case de <see cref="TubeCellSize"/> m (repère du corps) qu'ils touchent ; remplacé en entier à chaque ajout.</summary>
    private Dictionary<(long, long, long), Crater[]> _tubes = [];

    private const double TubeCellSize = 64.0;

    private static (long, long, long) TubeCell(DVec3 p) =>
        ((long)Math.Floor(p.X / TubeCellSize), (long)Math.Floor(p.Y / TubeCellSize), (long)Math.Floor(p.Z / TubeCellSize));

    /// <summary>Distance de <paramref name="p"/> à l'axe d'un tube (segment de ±HalfLength selon Axis autour de Center).</summary>
    private static double TubeGap(DVec3 p, Crater c)
    {
        var d = p - c.Center;
        var along = Math.Clamp(d.Dot(c.Axis), -c.HalfLength, c.HalfLength);
        return (d - c.Axis * along).Length();
    }

    /// <summary>
    /// Creuse un tube de <paramref name="radius"/> m de rayon de <paramref name="a"/> à <paramref name="b"/>
    /// (repère du corps) : tranchée d'une voie ferrée (ouverte quand le tube dépasse du sol) ou tunnel.
    /// Pas sauvegardé : on le refait d'après la voie au chargement.
    /// </summary>
    public void Bore(IReadOnlyList<(DVec3 A, DVec3 B)> pieces, double radius)
    {
        if (pieces.Count == 0)
            return;
        var tubes = _tubes.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
        var added = new List<Crater>();
        foreach (var (a, b) in pieces)
        {
            var half = (b - a).Length() * 0.5;
            var axis = half > 1e-9 ? (b - a) / (2.0 * half) : DVec3.UnitX;
            var tube = new Crater((a + b) * 0.5, radius, Axis: axis, HalfLength: half, Permanent: true, Tube: true);
            added.Add(tube);
            var lo = TubeCell(new DVec3(Math.Min(a.X, b.X) - radius, Math.Min(a.Y, b.Y) - radius, Math.Min(a.Z, b.Z) - radius));
            var hi = TubeCell(new DVec3(Math.Max(a.X, b.X) + radius, Math.Max(a.Y, b.Y) + radius, Math.Max(a.Z, b.Z) + radius));
            for (var x = lo.Item1; x <= hi.Item1; x++)
                for (var y = lo.Item2; y <= hi.Item2; y++)
                    for (var z = lo.Item3; z <= hi.Item3; z++)
                    {
                        if (!tubes.TryGetValue((x, y, z), out var list))
                            tubes[(x, y, z)] = list = [];
                        list.Add(tube);
                    }
        }
        // Copie à l'écriture : les tâches de maillage lisent sans verrou.
        _tubes = tubes.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
        _craters = [.. _craters, .. added];
        Revision += added.Count;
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
        // Relief fin des sites : ses extrêmes peuvent dépasser ceux de la carte mondiale.
        var dir = center / r;
        foreach (var (relief, c, cosReach) in _local)
            if (dir.Dot(c) >= cosReach - halfDiagonal / Radius)
                (low, high) = (Math.Min(low, relief.Min - DetailAmplitude), Math.Max(high, relief.Max + DetailAmplitude));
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
            var reach = c.Radius + c.HalfLength;
            if (dx * dx + dy * dy + dz * dz <= reach * reach)
                range.Low = Math.Min(range.Low, c.Center.Length() - reach - Radius);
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
            if (ZoneArc(d, pad) < pad.Radius)
                return false; // un pas de tir (ou une piste) sur la côte n'est pas de la mer
        return RawHeight(d) <= 0.0;
    }

    /// <summary>Creuse une sphère de <paramref name="radius"/> m dans le sol.</summary>
    public void Excavate(DVec3 center, double radius)
    {
        // Copie à l'écriture : les tâches de maillage lisent le tableau sans verrou.
        _craters = [.. _craters, new Crater(center, radius)];
        _holes = [.. _holes, new Crater(center, radius)];
        Revision++;
    }

    /// <summary>Un vrai trou (foreuse, tranchée ou tunnel, pas une zone aplanie) touche la boîte [min, max].</summary>
    public bool TouchesHoles(DVec3 min, DVec3 max)
    {
        foreach (var c in _craters)
        {
            if (c.Pad)
                continue;
            var dx = Math.Max(Math.Max(min.X - c.Center.X, 0.0), c.Center.X - max.X);
            var dy = Math.Max(Math.Max(min.Y - c.Center.Y, 0.0), c.Center.Y - max.Y);
            var dz = Math.Max(Math.Max(min.Z - c.Center.Z, 0.0), c.Center.Z - max.Z);
            var reach = c.Tube ? c.Radius + c.HalfLength : c.Radius;
            if (dx * dx + dy * dy + dz * dz <= reach * reach)
                return true;
        }
        return false;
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
            var reach = c.Tube ? c.Radius + c.HalfLength : c.Radius;
            if (dx * dx + dy * dy + dz * dz <= reach * reach)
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

    /// <summary>
    /// Zone aplanie permanente d'un complexe de lancement : disque (<paramref name="halfLength"/> = 0)
    /// ou bande de <paramref name="halfLength"/> m selon <paramref name="axis"/> (piste), raccordée
    /// au relief sur le dernier tiers de <paramref name="radius"/>. Sur le cœur de rayon
    /// <paramref name="deck"/>, le sol des collisions est relevé de <see cref="DeckHeight"/>
    /// (dalle, asphalte). Recréée à chaque partie : elle n'entre pas dans <see cref="Edits"/>.
    /// <paramref name="minLevel"/> : hauteur minimale du sol aplani (un centre spatial au bord de
    /// la mer est posé au-dessus de l'eau).
    /// </summary>
    public double FlattenZone(DVec3 direction, DVec3 axis, double halfLength, double radius, double deck,
        double minLevel = double.NegativeInfinity)
    {
        var d = direction.Normalized();
        var level = Math.Max(Height(d), minLevel);
        var tangent = halfLength > 0.0 ? (axis - d * axis.Dot(d)).Normalized() : DVec3.Zero;
        var zone = new Crater(d, radius, Pad: true, Level: level, Axis: tangent, HalfLength: halfLength, Deck: deck, Permanent: true);
        _pads = [.. _pads, zone];
        _craters = [.. _craters, zone with { Center = d * (Radius + level), Radius = radius + halfLength }];
        Revision++;
        return level;
    }

    /// <summary>Épaisseur des dalles et pistes au-dessus du sol aplani (m).</summary>
    public const double DeckThickness = 0.3;

    /// <summary>Ouvrage posé sur le sol (centre spatial) : distance signée d'un point du corps
    /// à ses surfaces et obstacles (+∞ loin de lui), hauteur de son sommet au-dessus de la sphère.</summary>
    public interface IStructure
    {
        double Distance(DVec3 bodyPoint);
        double Top { get; }
    }

    private IStructure[] _structures = [];

    /// <summary>Sommet des ouvrages au-dessus de la sphère (m) : les collisions vont jusque-là.</summary>
    public double StructureTop { get; private set; } = double.NegativeInfinity;

    /// <summary>Ajoute un ouvrage aux collisions (sol des vaisseaux et des piétons).</summary>
    public void AddStructure(IStructure structure)
    {
        _structures = [.. _structures, structure];
        StructureTop = Math.Max(StructureTop, structure.Top);
    }

    /// <summary>Surélévation du sol des collisions (m) : dalle d'un pas de tir ou asphalte d'une piste.</summary>
    public double DeckHeight(DVec3 direction)
    {
        foreach (var pad in _pads)
            if (pad.Deck > 0.0 && ZoneArc(direction, pad) < pad.Deck)
                return DeckThickness;
        return 0.0;
    }

    /// <summary>Distance signée au sol des collisions : le relief, plus dalles et pistes.</summary>
    public double GroundDistance(DVec3 p)
    {
        var d = Distance(p) - DeckHeight(p / p.Length());
        foreach (var s in _structures)
            d = Math.Min(d, s.Distance(p));
        return d;
    }

    /// <summary>Distance au sol (m) d'une direction à une zone aplanie : disque, ou bande à bouts arrondis.</summary>
    private double ZoneArc(DVec3 direction, Crater zone)
    {
        var delta = (direction - zone.Center) * Radius;
        if (zone.HalfLength <= 0.0)
            return delta.Length(); // corde × rayon : les zones font quelques kilomètres au plus
        var along = delta.Dot(zone.Axis);
        var lateral = (delta - zone.Axis * along).Length();
        var beyond = Math.Max(Math.Abs(along) - zone.HalfLength, 0.0);
        return Math.Sqrt(beyond * beyond + lateral * lateral);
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
            {
                var pad = pads[p++];
                if (!pad.Permanent)
                    yield return (true, pad.Center, c.Radius);
            }
            else if (!c.Tube)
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
    internal readonly record struct Crater(DVec3 Center, double Radius, bool Pad = false, double Level = 0.0,
        DVec3 Axis = default, double HalfLength = 0.0, double Deck = 0.0, bool Permanent = false, bool Tube = false);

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
