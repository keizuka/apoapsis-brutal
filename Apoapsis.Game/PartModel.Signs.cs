using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Panneaux de gare : le nom écrit en points lumineux (police 5 × 7), sur une plaque montée sur
/// deux poteaux ; lisible des deux côtés. Un modèle par nom, gardé en cache.
/// </summary>
public sealed partial class PartModel
{
    private static readonly Dictionary<string, PartModel> Signs = [];

    /// <summary>Police 5 × 7 : sept rangées de cinq bits (bit 4 à gauche), de haut en bas.</summary>
    private static readonly Dictionary<char, byte[]> Glyphs = new()
    {
        ['A'] = [14, 17, 17, 31, 17, 17, 17], ['B'] = [30, 17, 17, 30, 17, 17, 30], ['C'] = [14, 17, 16, 16, 16, 17, 14],
        ['D'] = [30, 17, 17, 17, 17, 17, 30], ['E'] = [31, 16, 16, 30, 16, 16, 31], ['F'] = [31, 16, 16, 30, 16, 16, 16],
        ['G'] = [14, 17, 16, 23, 17, 17, 15], ['H'] = [17, 17, 17, 31, 17, 17, 17], ['I'] = [14, 4, 4, 4, 4, 4, 14],
        ['J'] = [7, 2, 2, 2, 2, 18, 12], ['K'] = [17, 18, 20, 24, 20, 18, 17], ['L'] = [16, 16, 16, 16, 16, 16, 31],
        ['M'] = [17, 27, 21, 21, 17, 17, 17], ['N'] = [17, 17, 25, 21, 19, 17, 17], ['O'] = [14, 17, 17, 17, 17, 17, 14],
        ['P'] = [30, 17, 17, 30, 16, 16, 16], ['Q'] = [14, 17, 17, 17, 21, 18, 13], ['R'] = [30, 17, 17, 30, 20, 18, 17],
        ['S'] = [15, 16, 16, 14, 1, 1, 30], ['T'] = [31, 4, 4, 4, 4, 4, 4], ['U'] = [17, 17, 17, 17, 17, 17, 14],
        ['V'] = [17, 17, 17, 17, 17, 10, 4], ['W'] = [17, 17, 17, 21, 21, 21, 10], ['X'] = [17, 17, 10, 4, 10, 17, 17],
        ['Y'] = [17, 17, 10, 4, 4, 4, 4], ['Z'] = [31, 1, 2, 4, 8, 16, 31],
        ['0'] = [14, 17, 19, 21, 25, 17, 14], ['1'] = [4, 12, 4, 4, 4, 4, 14], ['2'] = [14, 17, 1, 2, 4, 8, 31],
        ['3'] = [31, 2, 4, 2, 1, 17, 14], ['4'] = [2, 6, 10, 18, 31, 2, 2], ['5'] = [31, 16, 30, 1, 1, 17, 14],
        ['6'] = [6, 8, 16, 30, 17, 17, 14], ['7'] = [31, 1, 2, 4, 8, 8, 8], ['8'] = [14, 17, 17, 14, 17, 17, 14],
        ['9'] = [14, 17, 17, 15, 1, 2, 12], ['-'] = [0, 0, 0, 31, 0, 0, 0], ['.'] = [0, 0, 0, 0, 0, 12, 12],
        ['\''] = [4, 4, 8, 0, 0, 0, 0], [' '] = [0, 0, 0, 0, 0, 0, 0],
    };

    /// <summary>Lettre affichable : majuscule sans accent (é → E, ç → C), « ? » plein sinon.</summary>
    private static byte[] Glyph(char c)
    {
        var plain = c.ToString().Normalize(global::System.Text.NormalizationForm.FormD)[0];
        return Glyphs.TryGetValue(char.ToUpperInvariant(plain), out var g) ? g : [14, 17, 1, 6, 4, 0, 4];
    }

    /// <summary>
    /// Panneau du nom <paramref name="name"/> (repère local : +X le long du texte, +Y en haut, pied
    /// des poteaux à l'origine) ; hauteur des lettres 0,7 m, au plus 24 caractères.
    /// </summary>
    public static PartModel StationSign(string name)
    {
        var text = name.Trim();
        if (text.Length > 24)
            text = text[..24];
        if (Signs.TryGetValue(text, out var cached))
            return cached;
        const double dot = 0.1, pitch = 0.6, top = 3.4;
        var width = Math.Max(text.Length * pitch + 0.4, 2.0);
        var m = new PartModel { Material = Mat.Brushed };
        foreach (var x in new[] { -width * 0.5 + 0.2, width * 0.5 - 0.2 })
            m.Strut(new DVec3(x, 0.0, 0.0), new DVec3(x, top + 0.3, 0.0), 0.06, DarkSteel, segs: 8);
        m.Material = Mat.Plain;
        m.Box(new DVec3(0.0, top - 0.35, 0.0), Axes, new DVec3(width, 1.15, 0.1), Color(0.08, 0.1, 0.16, Finish.Matte));
        m.Box(new DVec3(0.0, top + 0.26, 0.0), Axes, new DVec3(width + 0.06, 0.06, 0.14), WhitePaint);
        m.Box(new DVec3(0.0, top - 0.96, 0.0), Axes, new DVec3(width + 0.06, 0.06, 0.14), WhitePaint);
        var light = Color(1.0, 0.82, 0.35, Finish.Emissive);
        var start = -text.Length * pitch * 0.5;
        for (var i = 0; i < text.Length; i++)
        {
            var g = Glyph(text[i]);
            for (var row = 0; row < 7; row++)
                for (var col = 0; col < 5; col++)
                {
                    if ((g[row] >> (4 - col) & 1) == 0)
                        continue;
                    var x = start + i * pitch + (col + 0.5) * dot + 0.05;
                    var y = top - row * dot;
                    // Recto (+Z) lu de gauche à droite ; verso (−Z) en miroir pour rester lisible.
                    m.Box(new DVec3(x, y, 0.06), Axes, new DVec3(dot * 0.8, dot * 0.8, 0.02), light);
                    m.Box(new DVec3(-x, y, -0.06), Axes, new DVec3(dot * 0.8, dot * 0.8, 0.02), light);
                }
        }
        if (Signs.Count > 200)
            Signs.Clear();
        return Signs[text] = m;
    }

    private static readonly Dictionary<string, PartModel> Boards = [];

    /// <summary>
    /// Tableau des départs (sous le panneau du nom, mêmes poteaux) : jusqu'à quatre lignes de
    /// 20 caractères en points ambre de 5 cm, sur fond noir ; un modèle par texte, en cache.
    /// </summary>
    public static PartModel DepartureBoard(IReadOnlyList<string> lines)
    {
        var rows = lines.Take(4).Select(l => l.Length > 20 ? l[..20] : l).ToList();
        var key = string.Join("|", rows);
        if (Boards.TryGetValue(key, out var cached))
            return cached;
        const double dot = 0.05, pitch = 0.3, lineHeight = 0.42, top = 1.85;
        var width = 20 * pitch + 0.3;
        var m = new PartModel { Material = Mat.Plain };
        m.Box(new DVec3(0.0, top - 0.76, 0.0), Axes, new DVec3(width, 1.82, 0.08), Color(0.04, 0.04, 0.05, Finish.Matte));
        var light = Color(1.0, 0.7, 0.15, Finish.Emissive);
        for (var r = 0; r < rows.Count; r++)
        {
            var text = rows[r];
            var start = -width * 0.5 + 0.15;
            for (var i = 0; i < text.Length; i++)
            {
                var g = Glyph(text[i]);
                for (var row = 0; row < 7; row++)
                    for (var col = 0; col < 5; col++)
                    {
                        if ((g[row] >> (4 - col) & 1) == 0)
                            continue;
                        var x = start + i * pitch + (col + 0.5) * dot;
                        var y = top - r * lineHeight - row * dot;
                        m.Box(new DVec3(x, y, 0.05), Axes, new DVec3(dot * 0.8, dot * 0.8, 0.02), light);
                        m.Box(new DVec3(-x, y, -0.05), Axes, new DVec3(dot * 0.8, dot * 0.8, 0.02), light);
                    }
            }
        }
        if (Boards.Count > 300)
            Boards.Clear();
        return Boards[key] = m;
    }

    private static PartModel? _tether, _climber;

    /// <summary>Câble d'ascenseur orbital : ruban de nanotubes de <paramref name="length"/> m (+Y), balisé tous les 50 m.</summary>
    public static PartModel ElevatorTether(double length)
    {
        if (_tether is not null)
            return _tether;
        var m = new PartModel { Material = Mat.Plain };
        m.Box(new DVec3(0.0, length * 0.5, 0.0), Axes, new DVec3(0.6, length, 0.08), Color(0.12, 0.12, 0.14, Finish.Metal));
        var beacon = Color(1.0, 0.25, 0.15, Finish.Emissive);
        for (var y = 50.0; y < Math.Min(length, 2000.0); y += 50.0)
            m.Box(new DVec3(0.0, y, 0.0), Axes, new DVec3(0.8, 0.3, 0.3), beacon);
        return _tether = m;
    }

    /// <summary>Cabine de l'ascenseur (pince le câble en son centre) : caisson de fret, pinces, feux.</summary>
    public static PartModel ElevatorClimber()
    {
        if (_climber is not null)
            return _climber;
        var m = new PartModel { Material = Mat.Panels };
        m.Box(new DVec3(0.0, 0.0, 1.6), Axes, new DVec3(3.0, 3.0, 2.2), Color(0.85, 0.85, 0.82));
        m.Box(new DVec3(0.0, 0.0, -1.6), Axes, new DVec3(3.0, 3.0, 2.2), Color(0.85, 0.85, 0.82));
        m.Material = Mat.Brushed;
        foreach (var y in new[] { -1.2, 1.2 })
            m.Box(new DVec3(0.0, y, 0.0), Axes, new DVec3(1.2, 0.5, 1.4), DarkSteel);
        m.Material = Mat.Solar;
        foreach (var z in new[] { -2.75, 2.75 })
            m.Box(new DVec3(0.0, 0.0, z), Axes, new DVec3(2.6, 2.6, 0.06), Color(0.1, 0.15, 0.35, Finish.Metal));
        m.Material = Mat.Plain;
        m.Box(new DVec3(0.0, 1.6, 0.0), Axes, new DVec3(0.3, 0.2, 0.3), Color(0.3, 1.0, 0.4, Finish.Emissive));
        return _climber = m;
    }

    private static PartModel? _crate, _impact;

    /// <summary>Caisse de pièces de rechange portée à la main (0,4 × 0,3 × 0,3 m) : orange, bandeau, poignée.</summary>
    private static readonly Dictionary<string, PartModel> CargoCrates = [];

    /// <summary>Caisse d'une ressource portée ou posée : couleur selon la ressource (orange : pièces de rechange).</summary>
    public static PartModel CargoCrate(string resource)
    {
        if (resource == Resources.Spares)
            return SparesCrate();
        lock (CargoCrates)
        {
            if (CargoCrates.TryGetValue(resource, out var cached))
                return cached;
            var tint = resource switch
            {
                Resources.Ice or Resources.Water => Color(0.35, 0.6, 0.9),
                Resources.Regolith => Color(0.55, 0.5, 0.45),
                Resources.Metals => Color(0.6, 0.62, 0.66, Finish.Metal),
                Resources.Helium3 => Color(0.55, 0.85, 0.55),
                Resources.Food => Color(0.45, 0.75, 0.3),
                Resources.Oxygen => Color(0.85, 0.85, 0.9),
                Resources.Electronics => Color(0.25, 0.45, 0.35),
                _ => Color(0.75, 0.7, 0.4),
            };
            var m = new PartModel { Material = Mat.Panels };
            m.Box(DVec3.Zero, Axes, new DVec3(0.28, 0.3, 0.4), tint);
            m.Material = Mat.Plain;
            m.Box(DVec3.Zero, Axes, new DVec3(0.285, 0.06, 0.405), WhitePaint);
            m.Material = Mat.Brushed;
            m.Box(new DVec3(0.0, 0.17, 0.0), Axes, new DVec3(0.04, 0.03, 0.2), DarkSteel);
            return CargoCrates[resource] = m;
        }
    }

    public static PartModel SparesCrate()
    {
        if (_crate is not null)
            return _crate;
        var m = new PartModel { Material = Mat.Panels };
        m.Box(DVec3.Zero, Axes, new DVec3(0.28, 0.3, 0.4), Color(0.9, 0.48, 0.12));
        m.Material = Mat.Plain;
        m.Box(new DVec3(0.0, 0.0, 0.0), Axes, new DVec3(0.285, 0.06, 0.405), WhitePaint);
        m.Material = Mat.Brushed;
        m.Box(new DVec3(0.0, 0.17, 0.0), Axes, new DVec3(0.04, 0.03, 0.2), DarkSteel);
        return _crate = m;
    }

    /// <summary>Impact de micrométéorite (repère : +Y la verticale) : tache noircie, cratère, éclats.</summary>
    public static PartModel ImpactMark()
    {
        if (_impact is not null)
            return _impact;
        var m = new PartModel { Material = Mat.Plain };
        m.Lathe([(0.0, 0.0), (0.45, 0.0), (0.45, 0.01)], Color(0.08, 0.07, 0.06, Finish.Matte), segs: 16, caps: true);
        m.Lathe([(0.18, 0.0), (0.22, 0.05), (0.12, 0.02), (0.0, 0.0)], Color(0.25, 0.22, 0.2, Finish.Matte), segs: 12, smooth: true);
        var rng = new Random(7);
        for (var k = 0; k < 7; k++)
        {
            var a = rng.NextDouble() * Math.PI * 2.0;
            var r = 0.25 + rng.NextDouble() * 0.35;
            m.Box(new DVec3(Math.Cos(a) * r, 0.02, Math.Sin(a) * r), Axes, new DVec3(0.05, 0.03, 0.04), Color(0.55, 0.55, 0.58, Finish.Metal));
        }
        m.Box(new DVec3(0.0, 0.03, 0.0), Axes, new DVec3(0.06, 0.04, 0.06), Color(1.0, 0.45, 0.1, Finish.Emissive)); // fil arraché qui grésille
        return _impact = m;
    }
}
