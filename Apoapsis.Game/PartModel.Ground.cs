using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Bâtiments au sol des modules de colonie : un module posé seul sur un astre n'est plus le cylindre
/// empilable de l'atelier (étage de base ou module orbital) mais un bâtiment sur sa dalle de régolithe fritté
/// — habitat semi-enterré sous sa butte, halls d'usine, colonnes de raffinerie, tunnels de serre, silos,
/// réservoirs couchés, réacteurs et leurs radiateurs. Repère de la pièce : +Y vers le haut, sol à −h/2,
/// façade (portes) vers −Z. Les bâtiments débordent de la pièce : ils ne servent qu'à l'affichage.
/// </summary>
public sealed partial class PartModel
{
    // Dalle frittée, dessus de dalle, régolithe : teintes de l'astre (voir Palette).
    private uint Sinter = Color(0.40, 0.38, 0.35, Finish.Matte), SinterTop = Color(0.47, 0.45, 0.42, Finish.Matte), Regolith = Color(0.5, 0.47, 0.43, Finish.Matte);
    private static readonly uint DarkGlass = Color(0.1, 0.12, 0.15, Finish.Glass);
    private static readonly uint EmergencyRed = Color(1.0, 0.12, 0.08, Finish.Emissive);
    private static readonly uint Hull = Color(0.86, 0.86, 0.83);
    private static readonly uint Trim = Color(0.30, 0.32, 0.35, Finish.Metal);
    private static readonly uint LitWindow = Color(1.0, 0.85, 0.55, Finish.Emissive);
    private static readonly uint GreenLed = Color(0.3, 1.0, 0.4, Finish.Emissive);
    private static readonly uint RedLed = Color(1.0, 0.25, 0.2, Finish.Emissive);
    private static readonly uint WaterBlue = Color(0.25, 0.45, 0.8);
    private static readonly uint Plants = Color(0.25, 0.55, 0.22, Finish.Matte);

    private static readonly Dictionary<string, PartModel?> GroundCache = [];

    /// <summary>
    /// Éclairage du bâtiment (fenêtres, lampes, coupole, rampes de culture), dessiné à part : la nuit seulement,
    /// en lumière chaude avec du courant, en rouge de secours sans (<see cref="LitRed"/>).
    /// </summary>
    public PartModel? Lit, LitRed;

    private PartModel LitLayer => Lit ??= new PartModel { Material = Mat.Plain };

    /// <summary>Teintes du sol fritté et du régolithe selon l'astre : gris lunaire, ocre martien, béton terrestre.</summary>
    private static string Palette(string? bodyId) => bodyId switch
    {
        "mars" or "phobos" or "deimos" => "mars",
        "earth" => "terre",
        _ => "lune",
    };

    /// <summary>
    /// Bâtiment au sol de la pièce sur l'astre <paramref name="bodyId"/> (mis en cache par pièce et teinte du sol),
    /// ou null si elle n'en a pas : elle garde alors son modèle d'atelier.
    /// </summary>
    public static PartModel? ForGround(Part part, string? bodyId = null)
    {
        var palette = Palette(bodyId);
        var key = $"{part.Id}@{palette}";
        lock (CacheLock)
        {
            if (GroundCache.TryGetValue(key, out var cached))
                return cached;
            var m = new PartModel();
            (m.Sinter, m.SinterTop, m.Regolith) = palette switch
            {
                "mars" => (Color(0.5, 0.33, 0.22, Finish.Matte), Color(0.58, 0.39, 0.27, Finish.Matte), Color(0.62, 0.37, 0.22, Finish.Matte)),
                "terre" => (Color(0.55, 0.55, 0.53, Finish.Matte), Color(0.66, 0.66, 0.63, Finish.Matte), Color(0.42, 0.36, 0.28, Finish.Matte)),
                _ => (m.Sinter, m.SinterTop, m.Regolith),
            };
            var body = Color(part.Cr, part.Cg, part.Cb, part.Metallic >= 0.5 ? Finish.Metal : Finish.Paint);
            var accent = part.Ar >= 0f ? Color(part.Ar, part.Ag, part.Ab) : Color(part.Cr * 0.45, part.Cg * 0.45, part.Cb * 0.45, Finish.Matte);
            var model = m.Building(part, body, accent) ? m : null;
            if (model?.Lit is { } lit)
                model.LitRed = lit.Recolored(EmergencyRed);
            GroundCache[key] = model;
            return model;
        }
    }

    /// <summary>Copie du maillage, toute d'une couleur (éclairage de secours).</summary>
    public PartModel Recolored(uint color)
    {
        var copy = new PartModel { Material = Material };
        copy.Positions.AddRange(Positions);
        copy.Normals.AddRange(Normals);
        copy.Colors.AddRange(Enumerable.Repeat(color, Colors.Count));
        copy.Materials.AddRange(Materials);
        copy.Tex.AddRange(Tex);
        copy.Indices.AddRange(Indices);
        return copy;
    }

    /// <summary>Module posé seul au sol (pas dans un plan à plusieurs pièces, ni en vol) : dessiné en bâtiment.</summary>
    public static bool StandsAlone(Vessel v) => v.Parts.Count == 1 && v.Landed && Game.Groundable(v.Parts[0]);

    /// <summary>Bâtiment de la pièce d'un module posé seul (teinte de son astre), ou null.</summary>
    public static PartModel? BuildingOf(Vessel v, Part part) => StandsAlone(v) ? ForGround(part, v.RefBody.Id) : null;

    /// <summary>Modèle affiché d'une pièce de <paramref name="v"/> : bâtiment pour un module posé seul, sinon celui de l'atelier.</summary>
    public static PartModel Shown(Vessel v, Part part) => BuildingOf(v, part) ?? For(part);

    /// <summary>
    /// Volumes pleins du bâtiment (boîtes alignées sur ses axes, repère de la pièce) : on ne les traverse ni à pied
    /// ni en rover (voir Game.CollideWithBuildings).
    /// </summary>
    public readonly List<(DVec3 Min, DVec3 Max)> Solids = [];

    /// <summary>Volume plein : boîte de centre <paramref name="c"/>, de taille <paramref name="size"/> dans <paramref name="axes"/> (sa boîte englobante).</summary>
    private void Solid(DVec3 c, DVec3 size, (DVec3 X, DVec3 Y, DVec3 Z)? axes = null)
    {
        var (x, y, z) = axes ?? Axes;
        static DVec3 Abs(DVec3 v) => new(Math.Abs(v.X), Math.Abs(v.Y), Math.Abs(v.Z));
        var half = (Abs(x) * size.X + Abs(y) * size.Y + Abs(z) * size.Z) * 0.5;
        Solids.Add((c - half, c + half));
    }

    /// <summary>Devant de chaque porte (au sol, 1,6 m dehors, repère de la pièce) : là où vont et viennent les colons.</summary>
    public readonly List<DVec3> Doors = [];

    /// <summary>Sas de chaque porte (même ordre que <see cref="Doors"/>) : pied du mur et direction du dehors.</summary>
    public readonly List<(DVec3 At, DVec3 Outward)> DoorFrames = [];

    private static PartModel? _openDoor;

    /// <summary>
    /// Porte de sas ouverte, repère de la façade (côté, haut, dehors ; origine au pied du mur) : baie sombre et vantail
    /// jaune glissé sur le côté, à dessiner par-dessus le bâtiment.
    /// </summary>
    public static PartModel OpenDoor => _openDoor ??= BuildOpenDoor();

    private static PartModel BuildOpenDoor()
    {
        var m = new PartModel { Material = Mat.Plain };
        m.Box(new DVec3(0.0, 1.05, 0.235), Axes, new DVec3(1.0, 1.9, 0.02), Color(0.04, 0.04, 0.05, Finish.Matte));
        m.Box(new DVec3(1.02, 1.05, 0.25), Axes, new DVec3(1.0, 1.9, 0.04), Yellow);
        return m;
    }

    private double _footprint = -1.0;

    /// <summary>Rayon d'emprise au sol (m) : demi-diagonale de la dalle (sommets du premier mètre au-dessus du bas).</summary>
    public double Footprint()
    {
        if (_footprint >= 0.0)
            return _footprint;
        var low = Positions.Count == 0 ? 0.0 : Positions.Min(p => p.Y);
        return _footprint = Positions.Where(p => p.Y < low + 1.0).Select(p => Math.Sqrt(p.X * p.X + p.Z * p.Z)).DefaultIfEmpty(0.0).Max();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartModel, PartModel> Warnings = new();

    /// <summary>Le modèle tout en rouge (fantôme d'une pose refusée).</summary>
    public PartModel Warning() => Warnings.GetValue(this, m => m.Recolored(Color(0.85, 0.15, 0.1)));

    /// <summary>Rayon de la sphère qui contient le modèle (sélection au clic).</summary>
    public double Extent() => Positions.Count == 0 ? 0.0 : Positions.Max(p => p.Length());

    private bool Building(Part p, uint body, uint accent)
    {
        var y0 = -p.Height * 0.5;
        switch (p.Pattern.Length > 0 ? p.Pattern : p.Id)
        {
            case "habitat": GroundHabitat(y0); break;
            case "chantier": GroundShipyard(y0, accent); break;
            case "serre": GroundGreenhouse(y0); break;
            case "fonderie": GroundFoundry(y0, body); break;
            case "raffinerie": GroundRefinery(y0, body); break;
            case "usine_vie": GroundLifeFactory(y0, body); break;
            case "conteneur": GroundStore(p, y0, body, accent); break;
            case "fusion": GroundFusion(y0, accent); break;
            case "accumulateur": GroundAccumulator(y0, body); break;
            case "pile": GroundFuelCell(y0, body); break;
            case "electronique": GroundElectronics(y0, accent); break;
            case "atmospherique": GroundAtmosphere(y0, body); break;
            case "atelier": GroundWorkshop(y0, body); break;
            case "magasin_vivres": GroundFoodStore(y0); break;
            case "reservoir_eau": GroundTankFarm(y0, WaterBlue, Hull); break;
            case "reservoir_oxygene": GroundTankFarm(y0, WhitePaint, WaterBlue); break;
            case "reacteur_kp10": GroundFissionReactor(y0); break;
            default: return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ éléments communs

    /// <summary>Dalle de régolithe fritté (enfoncée de 0,6 m : elle suit une pente douce), bord avant rayé ; renvoie le niveau du sol fini.</summary>
    private double Pad(double y0, double w, double d, double cx = 0.0, double cz = 0.0)
    {
        Material = Mat.Plain;
        Box(new DVec3(cx, y0 - 0.15, cz), Axes, new DVec3(w, 0.9, d), Sinter);
        Box(new DVec3(cx, y0 + 0.32, cz), Axes, new DVec3(w - 0.5, 0.05, d - 0.5), SinterTop);
        var stripes = (int)(w / 0.8);
        for (var k = 0; k < stripes; k++)
            Box(new DVec3(cx - w * 0.5 + (k + 0.5) * w / stripes, y0 + 0.31, cz - d * 0.5 + 0.12), Axes, new DVec3(w / stripes, 0.04, 0.2), k % 2 == 0 ? Yellow : Black);
        return y0 + 0.3;
    }

    /// <summary>Hall rectangulaire : murs à nervures, plinthe, toit débordant ; <paramref name="c"/> au sol, au centre.</summary>
    private void Hall(DVec3 c, double w, double hgt, double d, uint wall, uint roof)
    {
        Material = Mat.Panels;
        Box(c + DVec3.UnitY * (hgt * 0.5), Axes, new DVec3(w, hgt, d), wall);
        Solid(c + DVec3.UnitY * (hgt * 0.5), new DVec3(w + 0.2, hgt, d + 0.2));
        Material = Mat.Plain;
        Box(c + DVec3.UnitY * 0.2, Axes, new DVec3(w + 0.1, 0.4, d + 0.1), Trim);
        Box(c + DVec3.UnitY * (hgt + 0.1), Axes, new DVec3(w + 0.3, 0.2, d + 0.3), roof);
        for (var x = -w * 0.5 + 0.75; x <= w * 0.5 - 0.7; x += 1.5)
            foreach (var z in new[] { -d * 0.5 - 0.04, d * 0.5 + 0.04 })
                Box(c + new DVec3(x, hgt * 0.5, z), Axes, new DVec3(0.12, hgt, 0.08), Trim);
    }

    /// <summary>Repère d'une façade tournée vers <paramref name="outward"/> (horizontale) : (côté, haut, dehors).</summary>
    private static (DVec3 X, DVec3 Y, DVec3 Z) Facing(DVec3 outward) => (DVec3.UnitY.Cross(outward), DVec3.UnitY, outward);

    /// <summary>Sas : cadre, porte jaune, voyant vert, marche ; <paramref name="at"/> au pied du mur.</summary>
    private void Door(DVec3 at, DVec3 outward)
    {
        var axes = Facing(outward);
        Doors.Add(at + outward * 1.6);
        DoorFrames.Add((at, outward));
        Material = Mat.Plain;
        Box(at + DVec3.UnitY * 1.15 + outward * 0.1, axes, new DVec3(1.5, 2.3, 0.2), Trim);
        Box(at + DVec3.UnitY * 1.05 + outward * 0.21, axes, new DVec3(1.0, 1.9, 0.04), Yellow);
        Box(at + DVec3.UnitY * 2.4 + outward * 0.22, axes, new DVec3(0.25, 0.1, 0.05), GreenLed);
        Box(at + outward * 0.6 + DVec3.UnitY * 0.1, axes, new DVec3(1.4, 0.2, 0.8), Sinter);
    }

    /// <summary>Rangée de fenêtres éclairées sur une façade, de <paramref name="from"/> à <paramref name="to"/>.</summary>
    private void Windows(DVec3 from, DVec3 to, DVec3 outward, int count, double size = 0.7)
    {
        var axes = Facing(outward);
        Material = Mat.Plain;
        for (var k = 0; k < count; k++)
        {
            var at = from + (to - from) * ((k + 0.5) / count) + outward * 0.06;
            Box(at, axes, new DVec3(size + 0.16, size * 0.7 + 0.16, 0.05), Trim);
            Box(at + outward * 0.02, axes, new DVec3(size, size * 0.7, 0.05), DarkGlass);
            LitLayer.Box(at + outward * 0.035, axes, new DVec3(size, size * 0.7, 0.05), LitWindow);
        }
    }

    /// <summary>Poutre de section rectangulaire entre deux points (convoyeur, passerelle).</summary>
    private void Beam(DVec3 a, DVec3 b, double width, double thick, uint color)
    {
        var d = b - a;
        var length = d.Length();
        if (length < 1e-6)
            return;
        var x = d / length;
        var up = DVec3.UnitY - x * x.Dot(DVec3.UnitY);
        up = up.LengthSquared() < 1e-9 ? DVec3.UnitZ : up.Normalized();
        Box((a + b) * 0.5, (x, up, x.Cross(up)), new DVec3(length, thick, width), color);
    }

    /// <summary>Réservoir couché (axe X) à fonds bombés, sur deux berceaux ; <paramref name="c"/> au centre du réservoir.</summary>
    private void LyingTank(DVec3 c, double length, double r, uint color, double floor, uint? band = null)
    {
        var straight = length * 0.5 - r;
        var profile = new List<(double R, double Y)>();
        for (var k = 0; k <= 6; k++)
        {
            var a = -Math.PI * 0.5 + k * Math.PI / 12.0;
            profile.Add((r * Math.Cos(a), -straight + r * Math.Sin(a)));
        }
        for (var k = 0; k <= 6; k++)
        {
            var a = k * Math.PI / 12.0;
            profile.Add((r * Math.Cos(a), straight + r * Math.Sin(a)));
        }
        var lying = DQuat.FromAxisAngle(DVec3.UnitZ, -Math.PI * 0.5);
        Material = Mat.Brushed;
        Lathe(profile, color, segs: 24, smooth: true, offset: c, rotation: lying);
        Solid(new DVec3(c.X, (floor + c.Y + r) * 0.5, c.Z), new DVec3(length, c.Y + r - floor, 2.0 * r));
        if (band is { } b)
            Lathe([(r + 0.02, -0.25), (r + 0.02, 0.25)], b, segs: 24, offset: c, rotation: lying);
        Material = Mat.Plain;
        foreach (var x in new[] { -straight * 0.7, straight * 0.7 })
        {
            Box(new DVec3(c.X + x, (floor + c.Y - r * 0.6) * 0.5, c.Z), Axes, new DVec3(0.35, c.Y - r * 0.6 - floor, r * 1.5), Trim);
            Box(new DVec3(c.X + x, floor + 0.1, c.Z), Axes, new DVec3(0.6, 0.2, r * 1.8), Sinter);
        }
    }

    /// <summary>Réservoir sphérique sur quatre pieds ; <paramref name="c"/> au centre de la sphère.</summary>
    private void SphereTank(DVec3 c, double r, uint color, double floor)
    {
        Material = Mat.Brushed;
        Sphere(c, r, color, 24);
        Solid(new DVec3(c.X, (floor + c.Y + r) * 0.5, c.Z), new DVec3(2.0 * r, c.Y + r - floor, 2.0 * r));
        Lathe([(r + 0.03, -0.08), (r + 0.03, 0.08)], Trim, segs: 24, offset: c);
        for (var k = 0; k < 4; k++)
        {
            var az = (k + 0.5) * Math.PI * 0.5;
            var side = new DVec3(Math.Cos(az), 0.0, Math.Sin(az));
            Strut(c + side * (r * 0.98), new DVec3(c.X, floor, c.Z) + side * (r * 1.05), 0.1, Trim, segs: 6);
        }
    }

    /// <summary>Tuyau en hauteur sur poteaux, de <paramref name="a"/> à <paramref name="b"/> (même hauteur).</summary>
    private void PipeRack(DVec3 a, DVec3 b, double floor, uint color)
    {
        Material = Mat.Brushed;
        Strut(a, b, 0.12, color, segs: 8);
        var n = Math.Max(1, (int)((b - a).Length() / 3.0));
        for (var k = 0; k <= n; k++)
        {
            var at = a + (b - a) * ((double)k / n);
            Strut(new DVec3(at.X, floor, at.Z), at, 0.06, Trim, segs: 5);
        }
    }

    /// <summary>Mât d'éclairage : poteau, lampe allumée en tête.</summary>
    private void LightMast(DVec3 foot, double height)
    {
        Material = Mat.Brushed;
        Strut(foot, foot + DVec3.UnitY * height, 0.08, Trim, segs: 6);
        Material = Mat.Plain;
        Box(foot + DVec3.UnitY * (height + 0.1), Axes, new DVec3(0.6, 0.2, 0.35), Trim);
        Box(foot + DVec3.UnitY * height, Axes, new DVec3(0.5, 0.04, 0.28), DarkGlass);
        LitLayer.Box(foot + DVec3.UnitY * (height - 0.01), Axes, new DVec3(0.5, 0.04, 0.28), LitWindow);
    }

    /// <summary>Radiateur : panneau blanc vertical à ailettes sombres sur deux poteaux, dans le plan (X, Y) tourné vers <paramref name="outward"/>.</summary>
    private void Radiator(DVec3 foot, double width, double height, DVec3 outward)
    {
        var axes = Facing(outward);
        var mid = foot + DVec3.UnitY * (0.8 + height * 0.5);
        Material = Mat.Panels;
        Box(mid, axes, new DVec3(width, height, 0.12), WhitePaint);
        Solid(foot + DVec3.UnitY * ((0.8 + height) * 0.5), new DVec3(width, 0.8 + height, 0.3), axes);
        Material = Mat.Plain;
        for (var k = 1; k < 6; k++)
            Box(mid + axes.X * (width * (k / 6.0 - 0.5)), axes, new DVec3(0.06, height, 0.16), Trim);
        foreach (var s in new[] { -0.45, 0.45 })
            Box(foot + axes.X * (width * s) + DVec3.UnitY * 0.4, axes, new DVec3(0.15, 0.8, 0.15), Trim);
    }

    /// <summary>Trémie : entonnoir sur quatre pieds (entrée du régolithe), ouverture en haut à <paramref name="top"/>.</summary>
    private void Hopper(DVec3 foot, double top, double r)
    {
        Solid(new DVec3(foot.X, (foot.Y + top) * 0.5, foot.Z), new DVec3(2.0 * r, top - foot.Y, 2.0 * r));
        Material = Mat.Brushed;
        Lathe([(0.35, top - 2.0), (r, top - 0.6), (r, top)], Steel, segs: 20, offset: new DVec3(foot.X, 0.0, foot.Z));
        Lathe([(r - 0.05, top), (0.3, top - 1.9)], DarkSteel, segs: 20, offset: new DVec3(foot.X, 0.0, foot.Z));
        for (var k = 0; k < 4; k++)
        {
            var az = (k + 0.5) * Math.PI * 0.5;
            var side = new DVec3(Math.Cos(az), 0.0, Math.Sin(az)) * (r * 0.9);
            Strut(foot + side, new DVec3(foot.X, top - 0.6, foot.Z) + side, 0.08, Yellow, segs: 6);
        }
    }

    /// <summary>Tas de régolithe (cône aplati, un peu irrégulier).</summary>
    private void Heap(DVec3 foot, double r, double height)
    {
        Material = Mat.Plain;
        Lathe([(r, foot.Y), (r * 0.75, foot.Y + height * 0.45), (r * 0.35, foot.Y + height * 0.9), (0.0, foot.Y + height)], Regolith,
            segs: 11, offset: new DVec3(foot.X, 0.0, foot.Z));
    }

    // ------------------------------------------------------------------ bâtiments

    /// <summary>
    /// Module de fondation : habitat semi-enterré (tube couché de 10 m) sous une butte de régolithe contre les
    /// radiations, extrémités dégagées avec hublots, deux sas en vestibule, coupole de commandement, mât d'antenne
    /// à parabole qui tourne, mâts d'éclairage.
    /// </summary>
    private void GroundHabitat(double y0)
    {
        var f = Pad(y0, 16.5, 10.0);
        var lying = DQuat.FromAxisAngle(DVec3.UnitZ, -Math.PI * 0.5);
        var r = 2.4;
        var at = new DVec3(0.0, f, 0.0);
        Material = Mat.Panels;
        Lathe([(r, -5.0), (r, 5.0)], Hull, segs: 24, offset: at, rotation: lying, start: Math.PI * 0.5, sweep: Math.PI);
        Solid(at + DVec3.UnitY * ((r + 0.75) * 0.5), new DVec3(10.0, r + 0.75, 2.0 * (r + 0.75)));
        foreach (var x in new[] { -5.0, 5.0 })
            Lathe([(0.0, x), (r, x)], Hull, segs: 24, offset: at, rotation: lying, start: Math.PI * 0.5, sweep: Math.PI);
        // Butte : facettes grossières de régolithe ensaché, les deux bouts du tube dégagés.
        Material = Mat.Plain;
        Lathe([(r + 0.05, -3.6), (r + 0.75, -2.8), (r + 0.75, 2.8), (r + 0.05, 3.6)], Regolith, segs: 9, offset: at, rotation: lying,
            start: Math.PI * 0.5, sweep: Math.PI);
        for (var k = 0; k < 7; k++)
            Box(new DVec3(-3.0 + k, f + 0.2, -r - 0.9), Axes, new DVec3(0.9, 0.4, 0.5), Regolith);
        // Hublots sur les bouts dégagés, des deux côtés.
        foreach (var z in new[] { -1.0, 1.0 })
            foreach (var x in new[] { -4.3, 4.3 })
            {
                var outward = new DVec3(0.0, 0.5, z).Normalized();
                var porthole = (DVec3.UnitX, outward.Cross(DVec3.UnitX) * -1.0, outward);
                Box(at + new DVec3(x, r * 0.5, z * r * 0.866), porthole, new DVec3(0.55, 0.4, 0.06), DarkGlass);
                LitLayer.Box(at + new DVec3(x, r * 0.5, z * r * 0.866) + outward * 0.015, porthole, new DVec3(0.55, 0.4, 0.06), LitWindow);
            }
        // Sas en vestibule aux deux bouts.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            Material = Mat.Panels;
            Box(new DVec3(s * 5.9, f + 1.3, 0.0), Axes, new DVec3(1.8, 2.6, 2.0), Hull);
            Solid(new DVec3(s * 5.9, f + 1.3, 0.0), new DVec3(1.8, 2.6, 2.0));
            Material = Mat.Plain;
            Box(new DVec3(s * 5.9, f + 2.7, 0.0), Axes, new DVec3(2.0, 0.2, 2.2), Trim);
            Door(new DVec3(s * 6.8, f, 0.0), DVec3.UnitX * s);
        }
        // Coupole de commandement sur la butte, bandeau vitré.
        var top = f + r + 0.7;
        Material = Mat.Panels;
        Lathe([(1.1, top - 0.4), (1.1, top + 0.9), (0.8, top + 1.25), (0.0, top + 1.3)], Hull, segs: 20, smooth: true, caps: true, offset: new DVec3(1.0, 0.0, 0.0));
        Material = Mat.Plain;
        Lathe([(1.13, top + 0.3), (1.13, top + 0.65)], DarkGlass, segs: 20, offset: new DVec3(1.0, 0.0, 0.0));
        LitLayer.Lathe([(1.145, top + 0.3), (1.145, top + 0.65)], LitWindow, segs: 20, offset: new DVec3(1.0, 0.0, 0.0));
        // Mât d'antenne et parabole tournante, balise rouge.
        Material = Mat.Brushed;
        Strut(new DVec3(-2.5, top - 0.3, 0.0), new DVec3(-2.5, top + 3.2, 0.0), 0.1, Trim, segs: 6);
        Box(new DVec3(-2.5, top + 3.35, 0.0), Axes, new DVec3(0.12, 0.12, 0.12), RedLed);
        var pivot = new DVec3(-2.5, top + 2.6, 0.0);
        AddMoving(pivot, DVec3.UnitY, 0.4, 0.0, DVec3.Zero, m =>
        {
            var tilt = DQuat.FromAxisAngle(DVec3.UnitX, -Math.PI * 0.3);
            m.Material = Mat.Plain;
            m.Lathe([(0.0, 0.0), (0.5, 0.08), (0.9, 0.3)], WhitePaint, segs: 20, caps: false, offset: pivot + new DVec3(0.0, 0.0, -0.25), rotation: tilt);
            m.Lathe([(0.9, 0.3), (0.5, 0.08), (0.0, 0.0)], Color(0.7, 0.7, 0.68), segs: 20, offset: pivot + new DVec3(0.0, 0.0, -0.25), rotation: tilt);
        });
        LightMast(new DVec3(-7.5, f, -4.3), 4.5);
        LightMast(new DVec3(7.5, f, 4.3), 4.5);
    }

    /// <summary>Chantier : portique jaune de 9 m avec chariot et crochet, berceau au centre, abri à outils, piles de matériaux.</summary>
    private void GroundShipyard(double y0, uint accent)
    {
        var f = Pad(y0, 21.0, 13.0);
        Material = Mat.Plain;
        var h = 9.0;
        foreach (var x in new[] { -6.0, 6.0 })
            foreach (var z in new[] { -4.5, 4.5 })
            {
                Box(new DVec3(x, f + h * 0.5, z), Axes, new DVec3(0.5, h, 0.5), Yellow);
                Solid(new DVec3(x, f + h * 0.5, z), new DVec3(1.2, h, 1.2));
                Box(new DVec3(x, f + 0.25, z), Axes, new DVec3(1.2, 0.5, 1.2), Trim);
            }
        foreach (var z in new[] { -4.5, 4.5 })
            Box(new DVec3(0.0, f + h + 0.3, z), Axes, new DVec3(12.8, 0.6, 0.6), Yellow);
        // Chariot et crochet (va-et-vient quand le chantier travaille).
        var pivot = new DVec3(0.0, f + h + 0.3, 0.0);
        AddMoving(pivot, DVec3.UnitY, 0.0, 0.0, new DVec3(4.0, 0.0, 0.0), m =>
        {
            m.Material = Mat.Plain;
            m.Box(pivot, Axes, new DVec3(0.9, 0.7, 9.6), Color(0.85, 0.6, 0.08));
            m.Box(pivot + new DVec3(0.0, -0.55, 0.0), Axes, new DVec3(1.0, 0.5, 1.0), Trim);
            m.Strut(pivot + new DVec3(0.0, -0.8, 0.0), pivot + new DVec3(0.0, -4.5, 0.0), 0.04, Black, segs: 4);
            m.Box(pivot + new DVec3(0.0, -4.7, 0.0), Axes, new DVec3(0.5, 0.4, 0.5), Yellow);
        }, period: 20.0);
        // Berceau : longerons et cales.
        Box(new DVec3(0.0, f + 0.5, -1.2), Axes, new DVec3(7.0, 0.4, 0.4), Trim);
        Box(new DVec3(0.0, f + 0.5, 1.2), Axes, new DVec3(7.0, 0.4, 0.4), Trim);
        for (var k = -1; k <= 1; k++)
            Box(new DVec3(k * 2.8, f + 0.85, 0.0), Axes, new DVec3(0.6, 0.4, 3.0), Yellow);
        Hall(new DVec3(8.8, f, 2.5), 2.6, 3.0, 4.5, Hull, Trim);
        Door(new DVec3(8.8, f, 0.25), -DVec3.UnitZ);
        for (var k = 0; k < 5; k++)
            Box(new DVec3(-8.6 + (k % 2) * 0.2, f + 0.4 + k * 0.62, -3.5 + (k % 3) * 0.3), Axes, new DVec3(2.4, 0.6, 1.4), k % 2 == 0 ? accent : Steel);
        LightMast(new DVec3(-9.8, f, 5.8), 6.0);
        LightMast(new DVec3(9.8, f, -5.8), 6.0);
    }

    /// <summary>Serre : deux tunnels vitrés à arceaux, plates-bandes et rampes de lumière horticole, bâtiment technique et cuve d'eau.</summary>
    private void GroundGreenhouse(double y0)
    {
        var f = Pad(y0, 15.5, 9.5, cx: 0.5);
        var lying = DQuat.FromAxisAngle(DVec3.UnitZ, -Math.PI * 0.5);
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        var r = 1.9;
        foreach (var z in new[] { -2.2, 2.2 })
        {
            var at = new DVec3(2.0, f, z);
            Solid(at + DVec3.UnitY * (r * 0.5), new DVec3(9.0, r, 2.0 * r));
            glass.Lathe([(r, -4.5), (r, 4.5)], Color(0.55, 0.7, 0.62, Finish.Glass), segs: 20, offset: at, rotation: lying, start: Math.PI * 0.5, sweep: Math.PI);
            glass.Lathe([(0.0, 4.5), (r, 4.5)], Color(0.55, 0.7, 0.62, Finish.Glass), segs: 20, offset: at, rotation: lying, start: Math.PI * 0.5, sweep: Math.PI);
            Material = Mat.Brushed;
            for (var x = -4.5; x <= 4.51; x += 1.5)
                Lathe([(r + 0.03, x - 0.05), (r + 0.03, x + 0.05)], WhitePaint, segs: 20, offset: at, rotation: lying, start: Math.PI * 0.5, sweep: Math.PI);
            Box(at + new DVec3(0.0, 0.1, r - 0.05), Axes, new DVec3(9.0, 0.2, 0.12), Trim);
            Box(at + new DVec3(0.0, 0.1, -r + 0.05), Axes, new DVec3(9.0, 0.2, 0.12), Trim);
            // Plates-bandes et rampes de lumière.
            Material = Mat.Plain;
            foreach (var dz in new[] { -0.9, 0.0, 0.9 })
            {
                Box(at + new DVec3(0.0, 0.3, dz), Axes, new DVec3(8.4, 0.6, 0.6), Color(0.35, 0.28, 0.2, Finish.Matte));
                Box(at + new DVec3(0.0, 0.75, dz), Axes, new DVec3(8.2, 0.3, 0.5), Plants);
                Box(at + new DVec3(0.0, 1.57, dz), Axes, new DVec3(8.0, 0.05, 0.12), Trim);
                LitLayer.Box(at + new DVec3(0.0, 1.54, dz), Axes, new DVec3(8.0, 0.02, 0.1), Color(0.9, 0.45, 0.85, Finish.Emissive));
            }
        }
        Hall(new DVec3(-4.8, f, 0.0), 3.2, 3.2, 8.0, Hull, Trim);
        Door(new DVec3(-4.8, f, -4.0), -DVec3.UnitZ);
        Windows(new DVec3(-6.2, f + 2.2, -4.0), new DVec3(-3.4, f + 2.2, -4.0), -DVec3.UnitZ, 1);
        Material = Mat.Brushed;
        Lathe([(0.9, f), (0.9, f + 2.6), (0.6, f + 3.0), (0.0, f + 3.05)], WaterBlue, segs: 18, smooth: true, caps: true, offset: new DVec3(-6.3, 0.0, 3.2));
    }

    /// <summary>Fonderie : hall d'usine, cheminée, gueule de four rougeoyante, trémie et convoyeur depuis le tas de régolithe, radiateurs sur le toit.</summary>
    private void GroundFoundry(double y0, uint body)
    {
        var f = Pad(y0, 19.0, 11.0, cx: -1.0);
        Hall(new DVec3(2.0, f, 0.0), 8.0, 4.5, 6.0, body, Trim);
        Door(new DVec3(4.6, f, -3.0), -DVec3.UnitZ);
        Material = Mat.Plain;
        Box(new DVec3(0.5, f + 1.3, -3.06), Facing(-DVec3.UnitZ), new DVec3(2.4, 1.9, 0.08), Trim);
        Box(new DVec3(0.5, f + 1.2, -3.1), Facing(-DVec3.UnitZ), new DVec3(2.0, 1.5, 0.05), Color(1.0, 0.45, 0.12, Finish.Emissive));
        Windows(new DVec3(-1.8, f + 3.4, -3.0), new DVec3(5.8, f + 3.4, -3.0), -DVec3.UnitZ, 4, 0.6);
        // Cheminée et son anneau.
        Material = Mat.Brushed;
        Lathe([(0.55, f + 4.5), (0.45, f + 11.0)], DarkSteel, segs: 16, offset: new DVec3(4.5, 0.0, 1.6));
        Lathe([(0.6, f + 10.4), (0.6, f + 10.9)], Yellow, segs: 16, offset: new DVec3(4.5, 0.0, 1.6));
        Lathe([(0.42, f + 11.0), (0.2, f + 10.6)], Color(0.9, 0.35, 0.1, Finish.Emissive), segs: 16, offset: new DVec3(4.5, 0.0, 1.6));
        // Groupes sur le toit.
        Material = Mat.Plain;
        for (var k = 0; k < 3; k++)
            Box(new DVec3(-0.8 + k * 1.6, f + 5.0, 1.5), Axes, new DVec3(1.2, 0.8, 1.2), Steel);
        // Régolithe : tas, convoyeur, trémie au-dessus du toit qui verse dans le hall.
        Heap(new DVec3(-8.0, f, -1.5), 2.2, 1.8);
        Hopper(new DVec3(-3.6, f, -1.0), f + 5.2, 1.3);
        Material = Mat.Plain;
        Beam(new DVec3(-7.2, f + 0.8, -1.2), new DVec3(-4.3, f + 5.3, -1.0), 0.7, 0.25, Steel);
        Beam(new DVec3(-7.2, f + 0.95, -1.2), new DVec3(-4.3, f + 5.45, -1.0), 0.6, 0.05, Black);
        Strut(new DVec3(-5.8, f, -1.1), new DVec3(-5.8, f + 2.9, -1.1), 0.08, Yellow, segs: 6);
        Beam(new DVec3(-3.6, f + 3.2, -1.0), new DVec3(-2.0, f + 3.2, -1.0), 0.5, 0.4, DarkSteel);
        LightMast(new DVec3(-9.8, f, 4.5), 5.0);
    }

    /// <summary>Raffinerie ISRU : deux colonnes de distillation à plates-formes, réservoirs couchés, salle de contrôle, tuyauteries.</summary>
    private void GroundRefinery(double y0, uint body)
    {
        var f = Pad(y0, 15.0, 11.0);
        foreach (var (x, r, hgt) in new[] { (2.0, 0.85, 9.0), (4.6, 0.6, 7.0) })
        {
            Material = Mat.Brushed;
            Lathe([(r, f), (r, f + hgt), (r * 0.6, f + hgt + 0.5), (0.0, f + hgt + 0.55)], body, segs: 18, smooth: true, caps: true, offset: new DVec3(x, 0.0, 1.5));
            Solid(new DVec3(x, f + hgt * 0.5, 1.5), new DVec3(2.0 * r + 1.4, hgt, 2.0 * r + 1.4));
            Material = Mat.Plain;
            for (var y = f + 2.5; y < f + hgt; y += 2.5)
            {
                Lathe([(r, y), (r + 0.7, y), (r + 0.7, y + 0.08), (r, y + 0.08)], Trim, segs: 18, offset: new DVec3(x, 0.0, 1.5));
                Lathe([(r + 0.68, y + 0.08), (r + 0.68, y + 1.0)], Yellow, segs: 18, offset: new DVec3(x, 0.0, 1.5), start: Math.PI, sweep: Math.PI);
            }
            Strut(new DVec3(x - r - 0.3, f, 1.5), new DVec3(x - r - 0.3, f + hgt, 1.5), 0.05, Yellow, segs: 4);
        }
        LyingTank(new DVec3(1.5, f + 1.6, -3.2), 6.0, 1.0, WhitePaint, f, Yellow);
        LyingTank(new DVec3(-4.5, f + 1.4, -3.2), 4.0, 0.85, Hull, f, WaterBlue);
        Hall(new DVec3(-4.0, f, 2.0), 4.5, 3.0, 4.0, Hull, Trim);
        Door(new DVec3(-4.8, f, 0.0), -DVec3.UnitZ);
        Windows(new DVec3(-3.6, f + 2.0, 0.0), new DVec3(-1.9, f + 2.0, 0.0), -DVec3.UnitZ, 1);
        PipeRack(new DVec3(2.0, f + 3.0, 0.5), new DVec3(2.0, f + 3.0, -2.2), f, Steel);
        PipeRack(new DVec3(4.6, f + 2.6, 0.8), new DVec3(4.6, f + 2.6, -2.4), f, Copper);
        PipeRack(new DVec3(-1.8, f + 2.6, -1.0), new DVec3(4.6, f + 2.6, -1.0), f, Steel);
        LightMast(new DVec3(7.0, f, -5.0), 5.0);
    }

    /// <summary>Usine eau et oxygène : hall d'électrolyse, sphères d'eau (bleue) et d'oxygène (blanche), radiateur.</summary>
    private void GroundLifeFactory(double y0, uint body)
    {
        var f = Pad(y0, 14.0, 10.0);
        Hall(new DVec3(-2.5, f, 0.0), 6.0, 3.5, 5.5, body, Trim);
        Door(new DVec3(-4.0, f, -2.75), -DVec3.UnitZ);
        Windows(new DVec3(-2.8, f + 2.3, -2.75), new DVec3(0.3, f + 2.3, -2.75), -DVec3.UnitZ, 2);
        SphereTank(new DVec3(3.6, f + 2.4, -2.2), 1.5, WaterBlue, f);
        SphereTank(new DVec3(3.6, f + 2.4, 2.2), 1.5, WhitePaint, f);
        PipeRack(new DVec3(0.5, f + 2.4, -2.2), new DVec3(2.1, f + 2.4, -2.2), f, Steel);
        PipeRack(new DVec3(0.5, f + 2.4, 2.2), new DVec3(2.1, f + 2.4, 2.2), f, Copper);
        Radiator(new DVec3(-2.5, f + 3.6, 0.6), 4.0, 1.4, DVec3.UnitZ);
        LightMast(new DVec3(6.3, f, 0.0), 4.5);
    }

    /// <summary>
    /// Stockage : conteneurs empilés (matériaux), silo à trémie et tas de minerai avec convoyeur (minerai brut),
    /// réservoirs couchés et magasin (réserve de vie).
    /// </summary>
    private void GroundStore(Part p, double y0, uint body, uint accent)
    {
        if (p.Id.Contains("minerai", StringComparison.Ordinal))
        {
            var f = Pad(y0, 12.0, 9.0);
            Material = Mat.Brushed;
            Lathe([(0.4, f + 2.0), (2.0, f + 3.4), (2.0, f + 8.0), (1.2, f + 8.8), (0.0, f + 8.9)], body, segs: 24, caps: true, offset: new DVec3(1.5, 0.0, 0.0));
            Solid(new DVec3(1.5, f + 4.45, 0.0), new DVec3(4.0, 8.9, 4.0));
            Lathe([(2.03, f + 5.5), (2.03, f + 6.0)], accent, segs: 24, offset: new DVec3(1.5, 0.0, 0.0));
            for (var k = 0; k < 4; k++)
            {
                var az = (k + 0.5) * Math.PI * 0.5;
                var side = new DVec3(Math.Cos(az), 0.0, Math.Sin(az)) * 1.8;
                Strut(new DVec3(1.5, f, 0.0) + side, new DVec3(1.5, f + 3.4, 0.0) + side, 0.12, Trim, segs: 6);
            }
            Material = Mat.Plain;
            Box(new DVec3(1.5, f + 1.0, 0.0), Axes, new DVec3(1.2, 2.0, 1.2), Trim);
            Heap(new DVec3(-3.8, f, 0.5), 2.0, 1.6);
            Beam(new DVec3(-3.0, f + 0.8, 0.0), new DVec3(0.2, f + 8.8, 0.0), 0.6, 0.25, Steel);
            Beam(new DVec3(-3.0, f + 0.95, 0.0), new DVec3(0.2, f + 8.95, 0.0), 0.5, 0.05, Black);
            Strut(new DVec3(-1.4, f, 0.0), new DVec3(-1.4, f + 4.8, 0.0), 0.08, Yellow, segs: 6);
            LightMast(new DVec3(5.0, f, 3.5), 4.5);
            return;
        }
        if (p.Id.Contains("vie", StringComparison.Ordinal))
        {
            var f = Pad(y0, 12.0, 9.0);
            LyingTank(new DVec3(1.0, f + 1.3, -2.4), 5.5, 0.9, WaterBlue, f, Hull);
            LyingTank(new DVec3(1.0, f + 1.3, 0.0), 5.5, 0.9, WhitePaint, f, WaterBlue);
            Hall(new DVec3(1.0, f, 3.0), 5.0, 2.6, 2.8, body, Trim);
            Door(new DVec3(-3.0, f, 3.0), -DVec3.UnitX);
            Material = Mat.Plain;
            for (var k = 0; k < 4; k++)
                Box(new DVec3(-4.0 + (k % 2) * 1.1, f + 0.35 + (k / 2) * 0.7, -2.0), Axes, new DVec3(1.0, 0.7, 1.0), accent);
            return;
        }
        {
            // Conteneurs de matériaux : deux au sol, un dessus, à nervures et portes au bout.
            var f = Pad(y0, 10.0, 8.0);
            foreach (var (c, color) in new[] { (new DVec3(0.0, f + 1.25, -1.35), body), (new DVec3(0.0, f + 1.25, 1.35), accent), (new DVec3(0.3, f + 3.75, 0.0), body) })
            {
                Material = Mat.Panels;
                Box(c, Axes, new DVec3(6.0, 2.5, 2.5), color);
                Solid(c, new DVec3(6.0, 2.5, 2.5));
                Material = Mat.Plain;
                for (var x = -2.7; x <= 2.71; x += 0.45)
                    foreach (var z in new[] { -1.27, 1.27 })
                        Box(c + new DVec3(x, 0.0, z), Axes, new DVec3(0.12, 2.3, 0.05), color);
                Box(c + new DVec3(3.02, 0.0, 0.0), Axes, new DVec3(0.05, 2.4, 2.4), Trim);
                foreach (var z in new[] { -0.5, 0.5 })
                    Box(c + new DVec3(3.06, 0.0, z), Axes, new DVec3(0.04, 2.2, 0.06), Steel);
            }
            LightMast(new DVec3(-4.2, f, -3.2), 4.0);
        }
    }

    /// <summary>Réacteur à fusion : bâtiment cylindrique à dôme, bandeau lumineux bleu, radiateurs de part et d'autre, transformateurs.</summary>
    private void GroundFusion(double y0, uint accent)
    {
        var f = Pad(y0, 20.0, 13.0);
        Material = Mat.Panels;
        Lathe([(3.6, f), (3.6, f + 4.0), (3.2, f + 5.3), (2.0, f + 6.3), (0.0, f + 6.7)], WhitePaint, segs: 32, smooth: true, caps: true);
        Solid(new DVec3(0.0, f + 3.35, 0.0), new DVec3(7.2, 6.7, 7.2));
        Material = Mat.Plain;
        Lathe([(3.63, f + 2.6), (3.63, f + 3.0)], Color(0.35, 0.7, 1.0, Finish.Emissive), segs: 32);
        Lathe([(3.65, f + 0.6), (3.65, f + 1.0)], accent, segs: 32);
        for (var k = 0; k < 24; k++)
        {
            var az = k * Math.PI / 12.0;
            Box(new DVec3(Math.Cos(az) * 3.66, f + 0.15, Math.Sin(az) * 3.66), (new DVec3(-Math.Sin(az), 0.0, Math.Cos(az)), DVec3.UnitY, new DVec3(Math.Cos(az), 0.0, Math.Sin(az))),
                new DVec3(0.45, 0.3, 0.05), k % 2 == 0 ? Yellow : Black);
        }
        Door(new DVec3(0.0, f, -3.6), -DVec3.UnitZ);
        foreach (var s in new[] { -1.0, 1.0 })
        {
            Radiator(new DVec3(s * 7.0, f, -2.6), 4.5, 3.5, DVec3.UnitX * s);
            Radiator(new DVec3(s * 7.0, f, 2.6), 4.5, 3.5, DVec3.UnitX * s);
            PipeRack(new DVec3(s * 3.4, f + 2.0, 0.0), new DVec3(s * 6.8, f + 2.0, 0.0), f, Steel);
        }
        Material = Mat.Plain;
        for (var k = 0; k < 3; k++)
        {
            var c = new DVec3(-2.5 + k * 2.5, f, 5.2);
            Box(c + DVec3.UnitY * 0.9, Axes, new DVec3(1.6, 1.8, 1.2), Color(0.35, 0.4, 0.35));
            Solid(c + DVec3.UnitY * 0.9, new DVec3(1.6, 1.8, 1.2));
            foreach (var x in new[] { -0.45, 0.0, 0.45 })
                Strut(c + new DVec3(x, 1.8, 0.0), c + new DVec3(x, 2.5, 0.0), 0.08, Color(0.6, 0.45, 0.3), segs: 6);
        }
        LightMast(new DVec3(-9.3, f, -5.8), 6.0);
        LightMast(new DVec3(9.3, f, 5.8), 6.0);
    }

    /// <summary>Accumulateur : deux rangées d'armoires de batteries (grilles, voyants), chemin de câbles, poste de transformation.</summary>
    private void GroundAccumulator(double y0, uint body)
    {
        var f = Pad(y0, 13.0, 8.5);
        Material = Mat.Plain;
        foreach (var z in new[] { -1.8, 1.8 })
            for (var k = 0; k < 4; k++)
            {
                var c = new DVec3(-3.6 + k * 2.2, f + 1.2, z);
                var outward = new DVec3(0.0, 0.0, Math.Sign(z));
                Material = Mat.Panels;
                Box(c, Axes, new DVec3(1.9, 2.4, 1.3), body);
                Solid(c, new DVec3(1.9, 2.4, 1.3));
                Material = Mat.Plain;
                Box(c + outward * 0.66 + DVec3.UnitY * 0.3, Facing(outward), new DVec3(1.4, 0.8, 0.03), DarkSteel);
                Box(c + outward * 0.67 + new DVec3(0.6, 0.9, 0.0), Facing(outward), new DVec3(0.12, 0.08, 0.03), GreenLed);
                Box(c + DVec3.UnitY * 1.25, Axes, new DVec3(2.0, 0.1, 1.4), Trim);
            }
        Beam(new DVec3(-4.8, f + 2.9, 0.0), new DVec3(4.8, f + 2.9, 0.0), 0.6, 0.15, Steel);
        foreach (var x in new[] { -4.5, 0.0, 4.5 })
            Strut(new DVec3(x, f, 0.0), new DVec3(x, f + 2.85, 0.0), 0.07, Trim, segs: 6);
        Box(new DVec3(5.4, f + 1.0, 0.0), Axes, new DVec3(1.4, 2.0, 2.0), Color(0.35, 0.4, 0.35));
        Solid(new DVec3(5.4, f + 1.0, 0.0), new DVec3(1.4, 2.0, 2.0));
        Box(new DVec3(5.4, f + 2.1, 0.0), Axes, new DVec3(0.3, 0.25, 0.3), Yellow);
    }

    /// <summary>Pile à combustible : local technique, réservoirs couchés d'hydrogène (bande rouge) et d'oxygène (bande bleue), tuyaux.</summary>
    private void GroundFuelCell(double y0, uint body)
    {
        var f = Pad(y0, 11.0, 8.0);
        Hall(new DVec3(-2.8, f, 0.0), 3.4, 2.8, 4.0, body, Trim);
        Door(new DVec3(-2.8, f, -2.0), -DVec3.UnitZ);
        LyingTank(new DVec3(2.0, f + 1.2, -1.6), 4.5, 0.8, WhitePaint, f, RedLed);
        LyingTank(new DVec3(2.0, f + 1.2, 1.6), 4.5, 0.8, WhitePaint, f, WaterBlue);
        PipeRack(new DVec3(-1.0, f + 2.3, -1.6), new DVec3(0.2, f + 2.3, -1.6), f, Copper);
        PipeRack(new DVec3(-1.0, f + 2.3, 1.6), new DVec3(0.2, f + 2.3, 1.6), f, Steel);
        Material = Mat.Plain;
        Box(new DVec3(-2.8, f + 3.1, 0.0), Axes, new DVec3(1.4, 0.5, 1.4), Steel);
    }

    /// <summary>Usine électronique : salle blanche à bandeau coloré, vestibule, centrales de traitement d'air sur le toit, fenêtres.</summary>
    private void GroundElectronics(double y0, uint accent)
    {
        var f = Pad(y0, 14.0, 9.5);
        Hall(new DVec3(0.5, f, 0.5), 9.0, 4.0, 6.0, WhitePaint, Trim);
        Material = Mat.Plain;
        foreach (var z in new[] { -2.54, 3.54 })
            Box(new DVec3(0.5, f + 3.2, z), Axes, new DVec3(9.0, 0.35, 0.05), accent);
        Material = Mat.Panels;
        Box(new DVec3(-2.0, f + 1.3, -3.4), Axes, new DVec3(2.2, 2.6, 1.8), Hull);
        Solid(new DVec3(-2.0, f + 1.3, -3.4), new DVec3(2.2, 2.6, 1.8));
        Door(new DVec3(-2.0, f, -4.3), -DVec3.UnitZ);
        Windows(new DVec3(0.0, f + 2.0, -2.5), new DVec3(4.8, f + 2.0, -2.5), -DVec3.UnitZ, 3, 0.8);
        for (var k = 0; k < 3; k++)
        {
            var c = new DVec3(-2.0 + k * 2.6, f + 4.6, 0.8);
            Material = Mat.Plain;
            Box(c, Axes, new DVec3(1.8, 0.8, 1.8), Steel);
            Lathe([(0.6, 0.41), (0.0, 0.42)], Black, segs: 16, offset: c);
        }
        LightMast(new DVec3(6.3, f, -4.0), 4.5);
    }

    /// <summary>Processeur atmosphérique : deux tours de prise d'air à ventilateur (qui tourne en marche), compresseurs, réservoirs.</summary>
    private void GroundAtmosphere(double y0, uint body)
    {
        var f = Pad(y0, 13.0, 10.0);
        foreach (var x in new[] { -3.5, -0.5 })
        {
            var c = new DVec3(x, 0.0, 2.2);
            Solid(new DVec3(x, f + 3.5, 2.2), new DVec3(2.3, 7.0, 2.3));
            Material = Mat.Panels;
            Lathe([(1.0, f), (1.0, f + 6.0), (1.15, f + 6.2), (1.15, f + 7.0)], body, segs: 20, caps: false, offset: c);
            Material = Mat.Plain;
            Lathe([(1.02, f + 4.0), (1.02, f + 5.4)], DarkSteel, segs: 20, offset: c);
            Lathe([(1.1, f + 6.9), (0.0, f + 6.9)], Black, segs: 20, offset: c);
            var pivot = c + DVec3.UnitY * (f + 7.0);
            AddMoving(pivot, DVec3.UnitY, 6.0, 0.0, DVec3.Zero, m =>
            {
                m.Material = Mat.Plain;
                for (var k = 0; k < 5; k++)
                {
                    var az = k * 2.0 * Math.PI / 5.0;
                    var dir = new DVec3(Math.Cos(az), 0.0, Math.Sin(az));
                    m.Box(pivot + dir * 0.5 + DVec3.UnitY * 0.05, (dir, DVec3.UnitY, dir.Cross(DVec3.UnitY)), new DVec3(0.9, 0.04, 0.25), Steel);
                }
                m.Box(pivot + DVec3.UnitY * 0.08, Axes, new DVec3(0.3, 0.12, 0.3), Trim);
            });
        }
        Hall(new DVec3(2.8, f, 2.0), 4.5, 3.0, 4.0, Hull, Trim);
        Door(new DVec3(2.0, f, 0.0), -DVec3.UnitZ);
        LyingTank(new DVec3(0.5, f + 1.2, -2.8), 5.0, 0.8, WhitePaint, f, WaterBlue);
        LyingTank(new DVec3(-4.0, f + 1.0, -2.8), 3.0, 0.65, Color(0.75, 0.55, 0.35), f);
        PipeRack(new DVec3(-3.5, f + 2.0, 1.1), new DVec3(-3.5, f + 2.0, -2.0), f, Steel);
        PipeRack(new DVec3(-0.5, f + 2.0, 1.1), new DVec3(-0.5, f + 2.0, -2.0), f, Steel);
    }

    /// <summary>Atelier de pièces : hangar à grande porte roulante, porte de service, potence, établi et râteliers.</summary>
    private void GroundWorkshop(double y0, uint body)
    {
        var f = Pad(y0, 14.0, 11.0);
        Hall(new DVec3(1.0, f, 1.0), 9.0, 5.0, 7.0, body, Trim);
        Material = Mat.Plain;
        var front = Facing(-DVec3.UnitZ);
        Box(new DVec3(0.0, f + 2.0, -2.54), front, new DVec3(5.0, 4.0, 0.1), Yellow);
        Box(new DVec3(0.0, f + 1.9, -2.6), front, new DVec3(4.4, 3.8, 0.06), DarkSteel);
        for (var y = f + 0.4; y < f + 3.8; y += 0.4)
            Box(new DVec3(0.0, y, -2.64), front, new DVec3(4.4, 0.05, 0.03), Trim);
        Door(new DVec3(4.3, f, -2.5), -DVec3.UnitZ);
        Windows(new DVec3(-3.4, f + 3.8, -2.5), new DVec3(-2.6, f + 3.8, -2.5), -DVec3.UnitZ, 1);
        // Potence, établi, râtelier de barres.
        Material = Mat.Brushed;
        Strut(new DVec3(-5.2, f, -3.8), new DVec3(-5.2, f + 4.5, -3.8), 0.15, Yellow, segs: 8);
        Strut(new DVec3(-5.2, f + 4.3, -3.8), new DVec3(-2.2, f + 4.3, -3.8), 0.1, Yellow, segs: 8);
        Strut(new DVec3(-2.6, f + 4.3, -3.8), new DVec3(-2.6, f + 2.6, -3.8), 0.03, Black, segs: 4);
        Material = Mat.Plain;
        Box(new DVec3(-5.6, f + 0.5, 3.5), Axes, new DVec3(1.2, 1.0, 3.0), Steel);
        for (var k = 0; k < 4; k++)
            Box(new DVec3(5.9, f + 0.3 + k * 0.45, 3.0), Axes, new DVec3(0.8, 0.12, 3.5), k % 2 == 0 ? Copper : Steel);
        LightMast(new DVec3(-6.3, f, -4.8), 4.5);
    }

    /// <summary>Magasin de vivres : petit entrepôt isolé et caisses empilées devant.</summary>
    private void GroundFoodStore(double y0)
    {
        var f = Pad(y0, 7.0, 6.0);
        Hall(new DVec3(0.5, f, 0.6), 4.0, 2.6, 3.5, Hull, Trim);
        Door(new DVec3(0.5, f, -1.15), -DVec3.UnitZ);
        Material = Mat.Plain;
        for (var k = 0; k < 3; k++)
            Box(new DVec3(-2.4, f + 0.35 + k * 0.7, -1.5 + (k % 2) * 0.2), Axes, new DVec3(1.0, 0.7, 1.0), Color(0.55, 0.65, 0.3));
    }

    /// <summary>Réservoir de liquide ou de gaz au sol : grand réservoir couché sur berceaux, bande de couleur, vanne.</summary>
    private void GroundTankFarm(double y0, uint color, uint band)
    {
        var f = Pad(y0, 8.0, 5.0);
        LyingTank(new DVec3(0.0, f + 1.4, 0.0), 6.0, 1.1, color, f, band);
        Material = Mat.Plain;
        Box(new DVec3(-3.4, f + 0.6, -1.6), Axes, new DVec3(0.6, 1.2, 0.6), Trim);
        Box(new DVec3(-3.4, f + 1.3, -1.6), Axes, new DVec3(0.35, 0.15, 0.35), Yellow);
    }

    /// <summary>Petit réacteur à fission : cœur enterré dans son puits, radiateur conique à ailettes, clôture et panneaux de danger.</summary>
    private void GroundFissionReactor(double y0)
    {
        var f = Pad(y0, 10.0, 10.0);
        Material = Mat.Plain;
        Lathe([(1.4, f), (1.4, f + 0.6), (0.6, f + 0.7), (0.0, f + 0.7)], Sinter, segs: 24, caps: true);
        Solid(new DVec3(0.0, f + 3.2, 0.0), new DVec3(3.2, 6.4, 3.2));
        Material = Mat.Brushed;
        Strut(new DVec3(0.0, f + 0.6, 0.0), new DVec3(0.0, f + 2.2, 0.0), 0.3, Steel, segs: 12);
        Lathe([(0.25, f + 6.5), (1.6, f + 2.4), (1.6, f + 2.2)], Color(0.2, 0.2, 0.2, Finish.Metal), segs: 32, caps: true);
        for (var k = 0; k < 12; k++)
        {
            var az = k * Math.PI / 6.0;
            var dir = new DVec3(Math.Cos(az), 0.0, Math.Sin(az));
            Material = Mat.Plain;
            Beam(dir * 1.65 + DVec3.UnitY * (f + 2.3), dir * 0.3 + DVec3.UnitY * (f + 6.4), 0.04, 0.35, DarkSteel);
        }
        Material = Mat.Plain;
        for (var k = 0; k < 16; k++)
        {
            var az = k * Math.PI / 8.0;
            var at = new DVec3(Math.Cos(az), 0.0, Math.Sin(az)) * 4.3;
            Strut(at + DVec3.UnitY * f, at + DVec3.UnitY * (f + 1.6), 0.04, Steel, segs: 4);
            var next = new DVec3(Math.Cos(az + Math.PI / 8.0), 0.0, Math.Sin(az + Math.PI / 8.0)) * 4.3;
            Strut(at + DVec3.UnitY * (f + 1.5), next + DVec3.UnitY * (f + 1.5), 0.02, Steel, segs: 4);
        }
        foreach (var az in new[] { Math.PI * 1.5, Math.PI * 0.5 })
        {
            var outward = new DVec3(Math.Cos(az), 0.0, Math.Sin(az));
            Box(outward * 4.35 + DVec3.UnitY * (f + 1.0), Facing(outward), new DVec3(0.7, 0.7, 0.03), Yellow);
            Box(outward * 4.37 + DVec3.UnitY * (f + 1.0), Facing(outward), new DVec3(0.3, 0.3, 0.03), Black);
        }
    }
}
