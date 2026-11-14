using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Pièces de rover (repère du hangar : +Y vers l'avant, +Z vers le haut) : châssis,
/// cabine pressurisée, ordinateur de bord, RTG, benne et plateau de fret.
/// </summary>
public sealed partial class PartModel
{
    /// <summary>
    /// Châssis : deux longerons, traverses, plancher strié, supports de roue sur les flancs,
    /// pare-chocs, feux avant blancs et arrière rouges, attelage.
    /// </summary>
    private void Chassis(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Brushed;
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * sx * 0.36, 0.0, -sz * 0.1), Axes, new DVec3(sx * 0.12, sy * 0.96, sz * 0.7), body);
        var cross = Math.Max(2, (int)(sy / 0.8));
        for (var i = 0; i <= cross; i++)
            Box(new DVec3(0.0, -sy * 0.45 + sy * 0.9 * i / cross, -sz * 0.1), Axes, new DVec3(sx * 0.72, 0.1, sz * 0.45), DarkSteel);
        Material = Mat.Panels;
        Box(new DVec3(0.0, 0.0, sz * 0.38), Axes, new DVec3(sx * 0.9, sy * 0.9, sz * 0.24), Color(0.42, 0.43, 0.45, Finish.Metal));

        // Supports de roue (suspension) : un par paire de roues prévue.
        Material = Mat.Brushed;
        var axles = sy > 4.0 ? new[] { -0.35, 0.0, 0.35 } : new[] { -0.36, 0.36 };
        foreach (var a in axles)
            foreach (var x in new[] { -1.0, 1.0 })
            {
                Box(new DVec3(x * sx * 0.46, a * sy, 0.0), Axes, new DVec3(sx * 0.08, 0.35, sz * 0.8), DarkSteel);
                Strut(new DVec3(x * sx * 0.42, a * sy - 0.15, sz * 0.3), new DVec3(x * sx * 0.5, a * sy + 0.1, -sz * 0.35), 0.035, Steel);
            }

        // Pare-chocs, feux, attelage.
        Material = Mat.Plain;
        foreach (var end in new[] { -1.0, 1.0 })
        {
            Box(new DVec3(0.0, end * sy * 0.49, 0.0), Axes, new DVec3(sx * 0.95, 0.06, sz * 0.5), Black);
            for (var k = 0; k < 6; k++)
                Box(new DVec3(-sx * 0.4 + sx * 0.16 * k, end * (sy * 0.49 + 0.035), 0.0), Axes, new DVec3(sx * 0.08, 0.01, sz * 0.5), Yellow);
            var light = end > 0 ? Color(1.0, 0.97, 0.88, Finish.Emissive) : Color(1.0, 0.12, 0.08, Finish.Emissive);
            foreach (var x in new[] { -1.0, 1.0 })
                Box(new DVec3(x * sx * 0.4, end * (sy * 0.49 + 0.045), sz * 0.15), Axes, new DVec3(0.14, 0.02, 0.08), light);
        }
        Material = Mat.Brushed;
        Strut(new DVec3(0.0, -sy * 0.49, -sz * 0.05), new DVec3(0.0, -sy * 0.49 - 0.25, -sz * 0.05), 0.04, DarkSteel);
        Sphere(new DVec3(0.0, -sy * 0.49 - 0.28, -sz * 0.05), 0.05, Steel);
    }

    /// <summary>
    /// Cabine pressurisée : coque arrondie, pare-brise et vitres latérales (passe
    /// transparente), deux suitports à l'arrière, rampe de feux, antenne, radiateur,
    /// phares, bande orange.
    /// </summary>
    private void RoverCabin(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Panels;
        RoundedBox(new DVec3(0.0, -sy * 0.03, 0.0), Axes, new DVec3(sx * 0.96, sy * 0.92, sz * 0.92), 0.32, body, steps: 8);
        Material = Mat.Plain;
        Box(new DVec3(0.0, -sy * 0.03, -sz * 0.47), Axes, new DVec3(sx * 0.9, sy * 0.85, 0.06), DarkSteel);
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * sx * 0.481, -sy * 0.03, -sz * 0.18), Axes, new DVec3(0.01, sy * 0.8, 0.1), Color(0.92, 0.45, 0.12));

        // Vitrage : pare-brise incliné et vitres latérales, cadres sombres.
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        var tint = Color(0.16, 0.2, 0.26, Finish.Glass);
        var tilt = DQuat.FromAxisAngle(DVec3.UnitX, -0.45);
        var (wu, wv, wn) = (tilt.Rotate(DVec3.UnitX), tilt.Rotate(DVec3.UnitZ), tilt.Rotate(DVec3.UnitY));
        var front = new DVec3(0.0, sy * 0.43, sz * 0.12);
        Box(front, (wu, wv, wn), new DVec3(sx * 0.82, sz * 0.5, 0.06), DarkSteel);
        glass.Box(front + wn * 0.035, (wu, wv, wn), new DVec3(sx * 0.76, sz * 0.44, 0.01), tint);
        foreach (var x in new[] { -1.0, 1.0 })
        {
            var side = new DVec3(x * sx * 0.48, sy * 0.12, sz * 0.15);
            Box(side, Axes, new DVec3(0.04, sy * 0.38, sz * 0.32), DarkSteel);
            glass.Box(side + DVec3.UnitX * (x * 0.025), Axes, new DVec3(0.01, sy * 0.34, sz * 0.28), tint);
        }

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

        // Toit : rampe de feux, antenne, radiateur. Phares sous le pare-brise.
        var top = sz * 0.46;
        Box(new DVec3(0.0, sy * 0.25, top + 0.04), Axes, new DVec3(sx * 0.6, 0.12, 0.08), DarkSteel);
        for (var k = 0; k < 4; k++)
            Box(new DVec3(-sx * 0.22 + sx * 0.147 * k, sy * 0.25 + 0.061, top + 0.04), Axes, new DVec3(0.12, 0.01, 0.05), Color(1.0, 0.97, 0.88, Finish.Emissive));
        Strut(new DVec3(sx * 0.3, -sy * 0.2, top), new DVec3(sx * 0.3, -sy * 0.2, top + 0.9), 0.012, Steel);
        Material = Mat.Panels;
        Box(new DVec3(-sx * 0.12, -sy * 0.18, top + 0.06), Axes, new DVec3(sx * 0.5, sy * 0.4, 0.04), WhitePaint);
        Material = Mat.Plain;
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * sx * 0.33, sy * 0.45, -sz * 0.22), Axes, new DVec3(0.22, 0.03, 0.12), Color(1.0, 0.97, 0.88, Finish.Emissive));
    }

    /// <summary>Ordinateur de bord de rover : caisson à ailettes, mât de caméras, voyants.</summary>
    private void ControlBox(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Panels;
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
        Material = Mat.Panels;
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
        Material = Mat.Panels;
        Box(new DVec3(0.0, 0.0, -sz * 0.42), Axes, new DVec3(sx, sy, sz * 0.16), body);
        Material = Mat.Brushed;
        var posts = 5;
        foreach (var x in new[] { -1.0, 1.0 })
        {
            for (var k = 0; k < posts; k++)
                Box(new DVec3(x * sx * 0.48, -sy * 0.46 + sy * 0.92 * k / (posts - 1), 0.0), Axes, new DVec3(0.05, 0.05, sz * 0.7), DarkSteel);
            Box(new DVec3(x * sx * 0.48, 0.0, sz * 0.3), Axes, new DVec3(0.04, sy * 0.95, 0.05), Yellow);
        }
        Material = Mat.Panels;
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
        Material = Mat.Panels;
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
