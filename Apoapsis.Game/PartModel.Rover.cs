using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Pièces de rover (repère du hangar : +Y vers l'avant, +Z vers le haut) : châssis,
/// cabine pressurisée, ordinateur de bord, RTG, benne et plateau de fret.
/// </summary>
public sealed partial class PartModel
{
    /// <summary>
    /// Châssis de rover : cadre en tubes carrés (deux longerons, traverses), tôle de ventre, plancher en
    /// plaques composites blanches antidérapantes, rails d'arrimage sur les bords, batteries carénées à la
    /// couleur du rover sur les flancs (ouïes, voyants), pare-chocs à rampes de phares et feux, capteur lidar
    /// à l'avant, attelage à l'arrière.
    /// </summary>
    private void Chassis(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var frame = Color(0.24, 0.25, 0.28, Finish.Metal);
        var deckWhite = Color(0.86, 0.87, 0.86, Finish.Paint);
        var top = sz * 0.5;

        // Cadre : longerons, traverses, tôle de ventre.
        Material = Mat.Brushed;
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * sx * 0.3, 0.0, -sz * 0.05), Axes, new DVec3(0.16, sy * 0.98, sz * 0.6), frame);
        var cross = Math.Max(3, (int)(sy / 0.9));
        for (var i = 0; i <= cross; i++)
            Box(new DVec3(0.0, -sy * 0.47 + sy * 0.94 * i / cross, -sz * 0.05), Axes, new DVec3(sx * 0.6, 0.1, sz * 0.42), frame);
        Box(new DVec3(0.0, 0.0, -sz * 0.42), Axes, new DVec3(sx * 0.66, sy * 0.92, 0.04), DarkSteel);

        // Plancher : plaques séparées par des joints, nervures antidérapantes.
        Material = Mat.Plain;
        var plates = Math.Max(2, (int)Math.Round(sy / 1.3));
        for (var i = 0; i < plates; i++)
        {
            var y0 = -sy * 0.48 + sy * 0.96 * i / plates;
            var y1 = -sy * 0.48 + sy * 0.96 * (i + 1) / plates;
            Box(new DVec3(0.0, (y0 + y1) * 0.5, top - 0.04), Axes, new DVec3(sx * 0.9, y1 - y0 - 0.03, 0.08), deckWhite);
            for (var k = 1; k < 6; k++)
                Box(new DVec3(-sx * 0.38 + sx * 0.76 * k / 6.0, (y0 + y1) * 0.5, top + 0.002), Axes, new DVec3(0.02, y1 - y0 - 0.2, 0.006),
                    Color(0.7, 0.71, 0.72, Finish.Matte));
        }

        // Rails d'arrimage et points d'ancrage.
        Material = Mat.Brushed;
        foreach (var x in new[] { -1.0, 1.0 })
        {
            Box(new DVec3(x * sx * 0.465, 0.0, top + 0.03), Axes, new DVec3(0.05, sy * 0.94, 0.05), Steel);
            for (var k = 0; k < 5; k++)
                Box(new DVec3(x * sx * 0.465, -sy * 0.4 + sy * 0.8 * k / 4.0, top + 0.07), Axes, new DVec3(0.07, 0.07, 0.04), Yellow);
        }

        // Batteries carénées sur les flancs, sous le plancher : capot à la couleur du rover, ouïes, voyant.
        Material = Mat.Plain;
        var pods = sy > 4.0 ? 2 : 1;
        for (var k = 0; k < pods; k++)
        {
            var y = pods == 1 ? 0.0 : (k == 0 ? -sy * 0.22 : sy * 0.22);
            foreach (var x in new[] { -1.0, 1.0 })
            {
                var c = new DVec3(x * sx * 0.43, y, -sz * 0.08);
                RoundedBox(c, Axes, new DVec3(sx * 0.13, sy * 0.3, sz * 0.62), 0.05, body);
                for (var v = 0; v < 5; v++)
                    Box(c + new DVec3(x * sx * 0.066, -sy * 0.1 + sy * 0.05 * v, sz * 0.08), Axes, new DVec3(0.01, 0.03, sz * 0.3), Black);
                Box(c + new DVec3(x * sx * 0.066, sy * 0.12, -sz * 0.18), Axes, new DVec3(0.01, 0.05, 0.03), Color(0.2, 1.0, 0.4, Finish.Emissive));
            }
        }

        // Pare-chocs avant (phares, feux de gabarit, lidar) et arrière (feux rouges, attelage).
        foreach (var end in new[] { -1.0, 1.0 })
        {
            var face = end * sy * 0.495;
            Material = Mat.Plain;
            RoundedBox(new DVec3(0.0, face, -sz * 0.02), Axes, new DVec3(sx * 0.96, 0.12, sz * 0.5), 0.05, Color(0.18, 0.19, 0.21, Finish.Matte));
            var light = end > 0 ? Color(1.0, 0.98, 0.92, Finish.Emissive) : Color(1.0, 0.12, 0.08, Finish.Emissive);
            foreach (var x in new[] { -1.0, 1.0 })
            {
                Box(new DVec3(x * sx * 0.32, face + end * 0.065, sz * 0.08), Axes, new DVec3(sx * 0.22, 0.01, 0.06), light);
                Box(new DVec3(x * sx * 0.47, face + end * 0.065, sz * 0.08), Axes, new DVec3(0.06, 0.01, 0.06), Color(1.0, 0.6, 0.1, Finish.Emissive));
            }
            if (end > 0)
            {
                // Lidar : socle et dôme sombre au milieu du pare-chocs.
                Lathe([(0.11, 0.0), (0.11, 0.05)], DarkSteel, segs: 16, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ),
                    offset: new DVec3(0.0, face + 0.02, sz * 0.23));
                Lathe([(0.09, 0.0), (0.09, 0.08), (0.05, 0.12), (0.0, 0.13)], Color(0.08, 0.1, 0.14, Finish.Glass), segs: 16, caps: true,
                    rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ), offset: new DVec3(0.0, face + 0.02, sz * 0.28));
            }
            else
            {
                Material = Mat.Brushed;
                Strut(new DVec3(0.0, face, -sz * 0.1), new DVec3(0.0, face - 0.25, -sz * 0.1), 0.04, DarkSteel);
                Sphere(new DVec3(0.0, face - 0.28, -sz * 0.1), 0.05, Steel);
            }
        }
    }

    /// <summary>
    /// Cabine pressurisée (type véhicule d'exploration habité) : coque blanche profilée, grand vitrage
    /// enveloppant à l'avant incliné vers le sol (le pilote voit ses roues), montant central, hublots ronds
    /// sur les flancs, écoutille latérale et marchepied, bande à la couleur du rover, phares sous le
    /// vitrage, deux sas à scaphandre à l'arrière, toit équipé (rampe de feux, parabole, antenne,
    /// radiateur, mains courantes).
    /// </summary>
    private void RoverCabin(Part p, uint body)
    {
        var accent = Color(0.92, 0.45, 0.12, Finish.Paint); // bande orange, comme les châssis
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var shell = Color(0.92, 0.92, 0.9, Finish.Matte);
        var tint = Color(0.12, 0.16, 0.22, Finish.Glass);
        var frameDark = Color(0.2, 0.21, 0.23, Finish.Matte);
        var hw = sx * 0.48;
        uint Paint(double y, double z)
        {
            if (y > sy * 0.06 && z > -sz * 0.14)
                return tint;
            return shell;
        }
        Material = Mat.Plain;
        Loft([
            (-sy * 0.5 + 0.02, hw, -sz * 0.5, sz * 0.5, 0.35),
            (sy * 0.06, hw, -sz * 0.5, sz * 0.5, 0.4),
            (sy * 0.26, hw * 0.98, -sz * 0.5, sz * 0.4, 0.45),
            (sy * 0.38, hw * 0.95, -sz * 0.5 + 0.02, sz * 0.15, 0.42),
            (sy * 0.46, hw * 0.9, -sz * 0.5 + 0.05, -sz * 0.1, 0.32),
            (sy * 0.5, hw * 0.82, -sz * 0.5 + 0.1, -sz * 0.22, 0.2),
        ], Paint);
        // Montant central du vitrage, du toit au bas du pare-brise.
        Material = Mat.Brushed;
        Strut(new DVec3(0.0, sy * 0.08, sz * 0.5 + 0.005), new DVec3(0.0, sy * 0.27, sz * 0.4 + 0.005), 0.025, frameDark);
        Strut(new DVec3(0.0, sy * 0.27, sz * 0.4 + 0.005), new DVec3(0.0, sy * 0.39, sz * 0.15 + 0.005), 0.025, frameDark);
        Strut(new DVec3(0.0, sy * 0.39, sz * 0.15 + 0.005), new DVec3(0.0, sy * 0.47, -sz * 0.12), 0.025, frameDark);
        // Bande à la couleur du rover le long des flancs (jusqu'au début du nez), et sur l'arrière.
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * (hw + 0.004), (-sy * 0.48 + sy * 0.3) * 0.5, -sz * 0.32), Axes, new DVec3(0.01, sy * 0.78, 0.09), accent);
        Box(new DVec3(0.0, -sy * 0.5 + 0.015, -sz * 0.32), Axes, new DVec3(sx * 0.8, 0.01, 0.09), accent);
        // Soubassement sombre.
        Material = Mat.Plain;
        Box(new DVec3(0.0, -sy * 0.03, -sz * 0.48), Axes, new DVec3(sx * 0.9, sy * 0.85, 0.06), DarkSteel);

        // Hublots ronds sur les flancs, écoutille à gauche avec poignée et marchepied.
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        foreach (var x in new[] { -1.0, 1.0 })
        {
            var side = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX * x);
            var at = new DVec3(x * (hw + 0.005), -sy * 0.2, sz * 0.12);
            Lathe([(0.2, 0.0), (0.2, 0.03)], frameDark, segs: 24, caps: true, rotation: side, offset: at);
            glass.Lathe([(0.16, 0.03), (0.16, 0.035)], tint, segs: 24, caps: true, rotation: side, offset: at);
        }
        var hatch = new DVec3(-(hw + 0.006), -sy * 0.2 + 0.05, -sz * 0.08);
        foreach (var (dy, dz, ly, lz) in new[] { (0.0, 0.42, 0.75, 0.03), (0.0, -0.42, 0.75, 0.03), (0.36, 0.0, 0.03, 0.87), (-0.36, 0.0, 0.03, 0.87) })
            Box(hatch + new DVec3(0.0, dy, dz), Axes, new DVec3(0.012, ly, lz), frameDark);
        Box(hatch + new DVec3(-0.02, 0.25, 0.0), Axes, new DVec3(0.03, 0.04, 0.18), Steel);
        Box(new DVec3(-(hw + 0.12), -sy * 0.2 + 0.05, -sz * 0.47), Axes, new DVec3(0.25, 0.6, 0.04), DarkSteel);

        // Phares sous le vitrage.
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * hw * 0.55, sy * 0.5 - 0.02, -sz * 0.33), Axes, new DVec3(0.3, 0.03, 0.08), Color(1.0, 0.97, 0.88, Finish.Emissive));

        // Suitports à l'arrière : collerette, dos du scaphandre, poignée.
        Material = Mat.Brushed;
        var back = DQuat.FromTo(DVec3.UnitY, -DVec3.UnitY);
        foreach (var x in new[] { -0.3, 0.3 })
        {
            var at = new DVec3(x * sx, -sy * 0.49, -sz * 0.02);
            Lathe([(0.32, 0.0), (0.34, 0.02), (0.34, 0.07), (0.28, 0.08)], DarkSteel, segs: 24, caps: true, rotation: back, offset: at);
            RoundedBox(at + new DVec3(0.0, -0.12, 0.0), Axes, new DVec3(0.44, 0.1, 0.52), 0.06, Color(0.92, 0.92, 0.9));
            Box(at + new DVec3(0.0, -0.18, 0.16), Axes, new DVec3(0.16, 0.03, 0.04), Steel);
        }

        // Toit : rampe de feux, parabole sur mât, antenne fouet, radiateur, mains courantes.
        var top = sz * 0.5;
        Material = Mat.Plain;
        Box(new DVec3(0.0, sy * 0.04, top + 0.04), Axes, new DVec3(sx * 0.6, 0.12, 0.08), DarkSteel);
        for (var k = 0; k < 4; k++)
            Box(new DVec3(-sx * 0.22 + sx * 0.147 * k, sy * 0.04 + 0.061, top + 0.04), Axes, new DVec3(0.12, 0.01, 0.05), Color(1.0, 0.97, 0.88, Finish.Emissive));
        Material = Mat.Brushed;
        Strut(new DVec3(sx * 0.3, -sy * 0.35, top), new DVec3(sx * 0.3, -sy * 0.35, top + 0.9), 0.012, Steel);
        var dish = new DVec3(-sx * 0.25, -sy * 0.3, top + 0.4);
        Strut(new DVec3(dish.X, dish.Y, top), dish, 0.03, Steel);
        Lathe([(0.0, 0.0), (0.2, 0.04), (0.3, 0.12)], shell, segs: 20, rotation: DQuat.FromTo(DVec3.UnitY, new DVec3(0.0, 0.5, 1.0).Normalized()), offset: dish);
        Material = Mat.Plain;
        Box(new DVec3(sx * 0.05, -sy * 0.1, top + 0.03), Axes, new DVec3(sx * 0.4, sy * 0.3, 0.03), Color(0.85, 0.86, 0.88, Finish.Metal));
        Material = Mat.Brushed;
        foreach (var x in new[] { -1.0, 1.0 })
        {
            Strut(new DVec3(x * hw * 0.85, -sy * 0.42, top + 0.12), new DVec3(x * hw * 0.85, sy * 0.0, top + 0.12), 0.015, Yellow);
            foreach (var y in new[] { -sy * 0.42, sy * 0.0 })
                Strut(new DVec3(x * hw * 0.85, y, top - 0.02), new DVec3(x * hw * 0.85, y, top + 0.12), 0.015, Yellow);
        }
    }

    /// <summary>
    /// Projecteur (radial, +X vers l'extérieur, faisceau vers +Y) : platine contre la surface, étrier, boîtier
    /// à ailettes et glace lumineuse, visière.
    /// </summary>
    private void Floodlight(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Brushed;
        Box(new DVec3(-sx * 0.45, 0.0, 0.0), Axes, new DVec3(0.03, sy * 0.6, sz * 0.6), DarkSteel);
        foreach (var z in new[] { -1.0, 1.0 })
            Box(new DVec3(-sx * 0.15, 0.0, z * sz * 0.42), Axes, new DVec3(sx * 0.6, 0.05, 0.03), DarkSteel);
        Material = Mat.Plain;
        var c = new DVec3(sx * 0.05, 0.0, 0.0);
        RoundedBox(c, Axes, new DVec3(sx * 0.7, sy * 0.55, sz * 0.75), 0.04, Color(0.2, 0.21, 0.23, Finish.Matte));
        for (var k = 0; k < 4; k++)
            Box(c + new DVec3(-sx * 0.2 + k * sx * 0.14, -sy * 0.3, 0.0), Axes, new DVec3(0.02, 0.06, sz * 0.7), DarkSteel);
        Box(c + new DVec3(0.0, sy * 0.28, 0.0), Axes, new DVec3(sx * 0.6, 0.01, sz * 0.64), Color(1.0, 0.98, 0.9, Finish.Emissive));
        Box(c + new DVec3(0.0, sy * 0.33, sz * 0.36), Axes, new DVec3(sx * 0.7, 0.12, 0.02), DarkSteel);
    }

    /// <summary>Ordinateur de bord de rover : caisson à ailettes, mât de caméras, voyants.</summary>
    private void ControlBox(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Plain;
        RoundedBox(new DVec3(0.0, 0.0, -sz * 0.05), Axes, new DVec3(sx * 0.9, sy * 0.9, sz * 0.8), 0.04, body);
        Material = Mat.Brushed;
        for (var k = 0; k < 7; k++)
            Box(new DVec3(-sx * 0.36 + sx * 0.12 * k, 0.0, sz * 0.38), Axes, new DVec3(0.025, sy * 0.8, sz * 0.12), DarkSteel);
        var mast = new DVec3(sx * 0.3, sy * 0.3, sz * 0.4);
        Strut(mast, mast + DVec3.UnitZ * 0.6, 0.025, Steel);
        Box(mast + DVec3.UnitZ * 0.65, Axes, new DVec3(0.22, 0.1, 0.1), DarkSteel);
        foreach (var x in new[] { -0.05, 0.05 })
            Lathe([(0.025, 0.0), (0.025, 0.02)], Color(0.1, 0.15, 0.3, Finish.Glass), segs: 10, caps: true,
                rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitY), offset: mast + new DVec3(x, 0.05, 0.65));
        Box(new DVec3(-sx * 0.3, sy * 0.451, 0.0), Axes, new DVec3(0.05, 0.01, 0.05), Color(0.2, 1.0, 0.3, Finish.Emissive));
        Box(new DVec3(-sx * 0.2, sy * 0.451, 0.0), Axes, new DVec3(0.05, 0.01, 0.05), Color(1.0, 0.7, 0.1, Finish.Emissive));
    }

    /// <summary>
    /// Générateur RTG (radial, +X vers l'extérieur) : cœur cylindrique et ailettes de
    /// refroidissement autour, bride et bras de fixation, étiquette jaune.
    /// </summary>
    private void Rtg(Part p, uint body)
    {
        var (sx, sy) = (p.SizeX, p.SizeY);
        var axis = new DVec3(sx * 0.1, 0.0, 0.0);
        var core = sx * 0.22;
        Material = Mat.Brushed;
        Box(new DVec3(-sx * 0.47, 0.0, 0.0), Axes, new DVec3(0.04, sy * 0.4, sx * 0.4), DarkSteel);
        foreach (var y in new[] { -0.2, 0.2 })
            Strut(new DVec3(-sx * 0.45, y * sy, 0.0), axis + new DVec3(-core, y * sy, 0.0), 0.03, Steel);
        Lathe([(core * 0.9, -sy * 0.5), (core, -sy * 0.46), (core, sy * 0.46), (core * 0.9, sy * 0.5)], body, segs: 20, caps: true, offset: axis);
        for (var k = 0; k < 8; k++)
        {
            var a = k * Math.PI / 4.0 + Math.PI / 8.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var fin = sx * 0.42 - core;
            Box(axis + dir * (core + fin * 0.5), (DVec3.UnitY, dir.Cross(DVec3.UnitY), dir), new DVec3(sy * 0.84, 0.025, fin), body);
        }
        foreach (var y in new[] { -1.0, 1.0 })
            Lathe([(core * 1.15, y * sy * 0.44), (core * 1.15, y * sy * 0.5)], DarkSteel, segs: 20, caps: true, offset: axis);
        Material = Mat.Plain;
        Box(axis + new DVec3(0.0, sy * 0.25, core + 0.005), Axes, new DVec3(core * 0.8, 0.12, 0.01), Yellow);
    }

    /// <summary>Benne : fond, ridelles, hayon, tas de minerai.</summary>
    private void Bucket(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var wall = 0.05;
        Material = Mat.Brushed;
        Box(new DVec3(0.0, 0.0, -sz * 0.45), Axes, new DVec3(sx, sy, sz * 0.1), DarkSteel);
        Material = Mat.Plain;
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * (sx - wall) * 0.5, 0.0, 0.0), Axes, new DVec3(wall, sy, sz), body);
        foreach (var y in new[] { -1.0, 1.0 })
            Box(new DVec3(0.0, y * (sy - wall) * 0.5, -sz * (y < 0 ? 0.1 : 0.0)), Axes, new DVec3(sx, wall, sz * (y < 0 ? 0.8 : 1.0)), body);
        Material = Mat.Brushed;
        for (var k = 0; k < 4; k++)
            foreach (var x in new[] { -1.0, 1.0 })
                Box(new DVec3(x * (sx * 0.5 + 0.01), -sy * 0.38 + sy * 0.25 * k, 0.0), Axes, new DVec3(0.03, 0.05, sz), DarkSteel);
        Material = Mat.Plain;
        var heap = DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ);
        var ore = Color(0.45, 0.4, 0.36, Finish.Matte);
        foreach (var y in new[] { -0.28, 0.0, 0.28 })
            Lathe([(sx * 0.42, 0.0), (sx * 0.3, sz * 0.25), (sx * 0.12, sz * 0.42), (0.0, sz * 0.46)], ore, segs: 12, smooth: true,
                rotation: heap, offset: new DVec3(0.0, y * sy, -sz * 0.4));
    }

    /// <summary>Plateau de fret : plancher, ridelles à claire-voie, caisses et poutrelles.</summary>
    private void Flatbed(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Plain;
        Box(new DVec3(0.0, 0.0, -sz * 0.42), Axes, new DVec3(sx, sy, sz * 0.16), body);
        Material = Mat.Brushed;
        var posts = 5;
        foreach (var x in new[] { -1.0, 1.0 })
        {
            for (var k = 0; k < posts; k++)
                Box(new DVec3(x * sx * 0.48, -sy * 0.46 + sy * 0.92 * k / (posts - 1), 0.0), Axes, new DVec3(0.05, 0.05, sz * 0.7), DarkSteel);
            Box(new DVec3(x * sx * 0.48, 0.0, sz * 0.3), Axes, new DVec3(0.04, sy * 0.95, 0.05), Yellow);
        }
        Material = Mat.Plain;
        var floor = -sz * 0.34;
        var crates = new[] { (-0.25, -0.28, 0.6, Color(0.25, 0.45, 0.7)), (0.25, -0.28, 0.5, Color(0.85, 0.5, 0.15)), (-0.25, 0.05, 0.45, Color(0.85, 0.5, 0.15)) };
        foreach (var (x, y, size, color) in crates)
            Box(new DVec3(x * sx, y * sy, floor + size * 0.5), Axes, new DVec3(size * 0.95 * sx / 1.2, size, size), color);
        for (var i = 0; i < 4; i++)
            IBeam(new DVec3(0.0, sy * 0.3 + (i % 2 - 0.5) * 0.18, floor + 0.07 + 0.15 * (i / 2)), (DVec3.UnitX, DVec3.UnitZ, -DVec3.UnitY), sx * 0.85, 0.14, Steel);
    }

    /// <summary>
    /// Grue (repère du rover) : embase, tourelle et contrepoids, flèche en treillis vers
    /// l'arrière et le haut, vérin de relevage, poulie de tête, câble et moufle au crochet.
    /// </summary>
    private void Crane(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var hook = p.Module<CraneModule>()?.Hook ?? new DVec3(0.0, -3.0, 2.9);
        Material = Mat.Brushed;
        Box(new DVec3(0.0, 0.0, -sz * 0.4), Axes, new DVec3(sx, sy, sz * 0.2), DarkSteel);
        Lathe([(sx * 0.45, -sz * 0.3), (sx * 0.45, -sz * 0.15)], DarkSteel, segs: 24, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ));
        Material = Mat.Plain;
        RoundedBox(new DVec3(0.0, 0.05, sz * 0.12), Axes, new DVec3(sx * 0.8, sy * 0.8, sz * 0.5), 0.06, body);
        Box(new DVec3(0.0, sy * 0.42, sz * 0.12), Axes, new DVec3(sx * 0.7, sy * 0.25, sz * 0.45), DarkSteel); // contrepoids
        Material = Mat.Plain;
        for (var k = 0; k < 4; k++)
            Box(new DVec3(-sx * 0.27 + sx * 0.18 * k, sy * 0.55, sz * 0.12), Axes, new DVec3(sx * 0.09, 0.01, sz * 0.4), k % 2 == 0 ? Yellow : Black);

        // Flèche : deux membrures et leur treillis, du pivot à la tête.
        Material = Mat.Brushed;
        var pivot = new DVec3(0.0, -sy * 0.2, sz * 0.4);
        var tip = new DVec3(hook.X, hook.Y, hook.Z + 1.1);
        var along = (tip - pivot).Normalized();
        var side = new DVec3(0.14, 0.0, 0.0);
        var lift = along.Cross(DVec3.UnitX).Normalized() * 0.12;
        DVec3[] chords = [pivot + side, pivot - side, pivot + lift * 1.5];
        foreach (var c in chords)
            Strut(c, c + (tip - pivot), 0.035, body, segs: 6);
        var length = (tip - pivot).Length();
        var bays = (int)(length / 0.45);
        for (var b = 0; b < bays; b++)
        {
            var (t0, t1) = (length * b / bays, length * (b + 1) / bays);
            for (var k = 0; k < 3; k++)
                Strut(chords[k] + along * t0, chords[(k + 1) % 3] + along * t1, 0.015, body, segs: 5);
        }
        Strut(new DVec3(0.0, sy * 0.05, sz * 0.2), pivot + along * (length * 0.45) + lift, 0.06, Steel, segs: 10); // vérin
        Strut(new DVec3(0.0, sy * 0.05, sz * 0.2), pivot + along * (length * 0.25) + lift, 0.08, DarkSteel, segs: 10);
        Lathe([(0.2, -0.06), (0.2, 0.06)], DarkSteel, segs: 16, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitX), offset: tip);

        // Câble, moufle et crochet.
        Strut(tip, hook + DVec3.UnitZ * 0.2, 0.012, Black, segs: 5);
        Box(hook + DVec3.UnitZ * 0.12, Axes, new DVec3(0.22, 0.12, 0.2), Yellow);
        Strut(hook + DVec3.UnitZ * 0.02, hook - DVec3.UnitZ * 0.12, 0.025, Steel, segs: 6);
        Box(hook - DVec3.UnitZ * 0.14, Axes, new DVec3(0.12, 0.03, 0.05), Steel);
    }
}
