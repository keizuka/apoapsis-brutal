using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Réseau maglev : gare (repère du VAB, +Y en haut), motrices, voitures et wagons en lévitation (repère
/// du hangar : +Y vers l'avant, +Z vers le haut), tronçons de goulotte, aiguillages et signaux.
/// </summary>
public sealed partial class PartModel
{
    /// <summary>Écartement des rails (m) : les roues des wagons et les rails de la voie s'y alignent.</summary>
    public const double Gauge = 1.5;

    private static readonly uint Rail = Color(0.6, 0.6, 0.62, Finish.Metal);

    /// <summary>
    /// Hangar du dépôt maglev au-dessus de la voie (côté +Z du quai) : murs en bardage blanc, pignons
    /// ouverts en grandes portes, toit à lanterneaux vitrés, pont roulant jaune, fosse de visite éclairée,
    /// enseigne lumineuse et bandeaux cyan.
    /// </summary>
    private void DepotShed(Part p)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var top = sy * 0.5;
        var ground = -sy * 0.5;
        var (z0, z1) = (-sz * 0.5, sz * 0.5 + 5.5); // du fond du quai au-delà de la voie
        const double height = 7.0;
        var brick = Color(0.86, 0.87, 0.88, Finish.Paint); // bardage blanc du hangar maglev
        var steel = Color(0.3, 0.33, 0.36, Finish.Metal);
        Material = Mat.Panels;
        Box(new DVec3(0.0, ground + height * 0.5, z0 - 0.2), Axes, new DVec3(sx, height, 0.4), brick);          // mur du fond
        Box(new DVec3(0.0, ground + height * 0.5, z1 + 0.2), Axes, new DVec3(sx, height, 0.4), brick);          // mur côté champ
        foreach (var x in new[] { -1.0, 1.0 })
        {
            // Pignons : linteau au-dessus de la grande porte (5 m de passage pour la voie).
            Box(new DVec3(x * sx * 0.5, ground + height - 1.0, (z0 + z1) * 0.5), Axes, new DVec3(0.4, 2.0, z1 - z0), brick);
            Box(new DVec3(x * sx * 0.5, ground + (height - 2.0) * 0.5, (z0 + sz * 0.5) * 0.5), Axes, new DVec3(0.4, height - 2.0, sz * 0.5 - z0), brick);
            Box(new DVec3(x * (sx * 0.5 + 0.05), ground + height - 2.4, sz * 0.5 + 2.7), Axes, new DVec3(0.1, 0.5, 5.0), Yellow);
        }
        // Toit plat débordant et lanterneaux vitrés en travers, un par travée.
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        var bays = Math.Max(3, (int)(sx / 6.0));
        Box(new DVec3(0.0, ground + height + 0.15, (z0 + z1) * 0.5), Axes, new DVec3(sx + 0.8, 0.3, z1 - z0 + 1.0), Color(0.35, 0.36, 0.38, Finish.Matte));
        for (var k = 0; k < bays; k++)
        {
            var x = -sx * 0.5 + sx * (k + 0.5) / bays;
            Box(new DVec3(x, ground + height + 0.95, (z0 + z1) * 0.5), Axes, new DVec3(1.6, 0.1, z1 - z0 - 1.0), Color(0.3, 0.31, 0.33, Finish.Matte));
            foreach (var side in new[] { -0.75, 0.75 })
                glass.Box(new DVec3(x + side, ground + height + 0.62, (z0 + z1) * 0.5), Axes, new DVec3(0.05, 0.65, z1 - z0 - 1.0), Color(0.5, 0.6, 0.65, Finish.Glass));
        }
        // Pont roulant au-dessus de la voie.
        Material = Mat.Brushed;
        foreach (var z in new[] { sz * 0.5 + 0.6, z1 - 0.6 })
            Box(new DVec3(0.0, ground + height - 0.6, z), Axes, new DVec3(sx * 0.95, 0.3, 0.3), steel);
        Box(new DVec3(sx * 0.15, ground + height - 0.9, sz * 0.5 + 2.7), Axes, new DVec3(0.5, 0.5, z1 - sz * 0.5 - 1.0), Yellow);
        Box(new DVec3(sx * 0.15, ground + height - 1.4, sz * 0.5 + 2.7), Axes, new DVec3(0.8, 0.5, 0.8), steel);
        Strut(new DVec3(sx * 0.15, ground + height - 1.6, sz * 0.5 + 2.7), new DVec3(sx * 0.15, ground + 4.0, sz * 0.5 + 2.7), 0.02, DarkSteel, segs: 6);
        // Fosse de visite sous la voie : liseré lumineux.
        Material = Mat.Plain;
        foreach (var dz in new[] { -0.8, 0.8 })
            Box(new DVec3(0.0, ground + 0.03, sz * 0.5 + 2.7 + dz), Axes, new DVec3(sx * 0.8, 0.02, 0.08), Color(1.0, 0.9, 0.6, Finish.Emissive));
        // Lampes suspendues et enseigne « DÉPÔT ».
        for (var k = 0; k < bays; k++)
            Box(new DVec3(-sx * 0.5 + sx * (k + 0.5) / bays, ground + height - 0.2, (z0 + z1) * 0.5), Axes, new DVec3(0.8, 0.06, 0.3), Color(1.0, 0.95, 0.8, Finish.Emissive));
        Box(new DVec3(0.0, ground + height - 0.9, z1 + 0.45), Axes, new DVec3(6.0, 1.0, 0.1), Color(0.06, 0.08, 0.1, Finish.Glass));
        Box(new DVec3(0.0, ground + height - 0.9, z1 + 0.51), Axes, new DVec3(5.2, 0.12, 0.02), Color(0.25, 0.85, 1.0, Finish.Emissive));
        // Bandeaux lumineux le long des murs.
        foreach (var z in new[] { z0 - 0.42, z1 + 0.42 })
            Box(new DVec3(0.0, ground + height - 0.25, z), Axes, new DVec3(sx * 0.98, 0.06, 0.02), Color(0.25, 0.85, 1.0, Finish.Emissive));
    }

    /// <summary>
    /// Gare maglev d'après ses options (gare du jeu ou dessinée par le joueur ; repère du VAB, +Y en
    /// haut, quai le long de X, voie côté +Z) : dalle blanche à bordure lumineuse, façade de quai vitrée,
    /// colonnes lumineuses, écrans d'information, abri (verrière courbe ou halle en arc), bâtiment
    /// (guichet ou terminal à flèche lumineuse), stockage à l'arrière (silos à minerai, entrepôt à
    /// matériaux, citernes d'ergols).
    /// </summary>
    private void Station(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var top = sy * 0.5;
        var ground = -sy * 0.5;
        double Opt(string key, double fallback) => p.Options.TryGetValue(key, out var v) ? v : fallback;
        var shelter = (int)Opt("abri", 1);
        var building = (int)Opt("batiment", 0);
        var storage = (int)Opt("stockage", 0);
        var capacity = Opt("capacite", 20.0);

        // Quai maglev : dalle blanche, bande lumineuse en bordure, portes palières vitrées face aux portes des
        // rames, colonnes lumineuses, écrans d'information aux deux bouts.
        var white = Color(0.88, 0.89, 0.9, Finish.Paint);
        var cyan = Color(0.25, 0.85, 1.0, Finish.Emissive);
        var screen = Color(0.06, 0.08, 0.1, Finish.Glass);
        Material = Mat.Plain;
        Box(DVec3.Zero, Axes, new DVec3(sx, sy, sz), Color(0.8, 0.8, 0.79, Finish.Matte));
        Material = Mat.Panels;
        Box(new DVec3(0.0, top - 0.03, -0.1), Axes, new DVec3(sx * 0.97, 0.06, sz * 0.86), Color(0.7, 0.71, 0.72, Finish.Matte));
        Material = Mat.Plain;
        Box(new DVec3(0.0, top + 0.004, sz * 0.5 - 0.12), Axes, new DVec3(sx * 0.98, 0.008, 0.08), cyan); // bord du quai
        var glassScreens = Glass ??= new PartModel { Material = Mat.Canopy };
        var doors = Math.Max(2, (int)(sx / 3.75));
        for (var k = 0; k < doors; k++)
        {
            // Façade de quai : un panneau vitré entre deux montants blancs, linteau à bandeau cyan.
            var x0 = -sx * 0.48 + sx * 0.96 * k / doors;
            var x1 = -sx * 0.48 + sx * 0.96 * (k + 1) / doors;
            Box(new DVec3(x0, top + 1.1, sz * 0.5 - 0.3), Axes, new DVec3(0.12, 2.2, 0.12), white);
            glassScreens.Box(new DVec3((x0 + x1) * 0.5 - (x1 - x0) * 0.2, top + 0.95, sz * 0.5 - 0.3), Axes, new DVec3((x1 - x0) * 0.5, 1.7, 0.03),
                Color(0.55, 0.7, 0.78, Finish.Glass));
        }
        Box(new DVec3(sx * 0.48, top + 1.1, sz * 0.5 - 0.3), Axes, new DVec3(0.12, 2.2, 0.12), white);
        Box(new DVec3(0.0, top + 2.25, sz * 0.5 - 0.3), Axes, new DVec3(sx * 0.97, 0.12, 0.16), white);
        Box(new DVec3(0.0, top + 2.2, sz * 0.5 - 0.21), Axes, new DVec3(sx * 0.96, 0.03, 0.01), cyan);
        foreach (var x in new[] { -1.0, 1.0 })
        {
            // Écran d'information sur pied fin, deux faces.
            Strut(new DVec3(x * sx * 0.42, top, -sz * 0.35), new DVec3(x * sx * 0.42, top + 2.2, -sz * 0.35), 0.05, white);
            Box(new DVec3(x * sx * 0.42, top + 2.5, -sz * 0.35), Axes, new DVec3(1.7, 0.6, 0.1), white);
            foreach (var z in new[] { -0.055, 0.055 })
            {
                Box(new DVec3(x * sx * 0.42, top + 2.5, -sz * 0.35 + z), Axes, new DVec3(1.55, 0.48, 0.01), screen);
                Box(new DVec3(x * sx * 0.42 - 0.3, top + 2.6, -sz * 0.35 + z * 1.1), Axes, new DVec3(0.8, 0.06, 0.005), cyan);
                Box(new DVec3(x * sx * 0.42 - 0.4, top + 2.42, -sz * 0.35 + z * 1.1), Axes, new DVec3(0.6, 0.05, 0.005), Color(1.0, 0.8, 0.3, Finish.Emissive));
            }
        }
        var lamps = Math.Max(2, (int)(sx / 8.0));
        for (var k = 0; k < lamps; k++)
        {
            // Colonne lumineuse : fût blanc, lame de lumière sur sa face.
            var x = -sx * 0.42 + sx * 0.84 * k / (lamps - 1);
            Box(new DVec3(x, top + 1.8, -sz * 0.05), Axes, new DVec3(0.22, 3.6, 0.22), white);
            Box(new DVec3(x, top + 2.4, -sz * 0.05 + 0.115), Axes, new DVec3(0.06, 2.2, 0.01), Color(1.0, 0.97, 0.9, Finish.Emissive));
        }

        // Abri.
        if (shelter == 1)
        {
            // Verrière courbe : coque de verre en quart de cylindre sur colonnes blanches, rive lumineuse, bancs.
            var posts = Math.Max(2, (int)(sx * 0.7 / 4.0) + 1);
            for (var k = 0; k < posts; k++)
            {
                var x = -sx * 0.35 + sx * 0.7 * k / (posts - 1);
                Strut(new DVec3(x, top, -sz * 0.3), new DVec3(x, top + 3.1, -sz * 0.3), 0.08, white, segs: 12);
            }
            var r = sz * 0.75;
            var arcAxis = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
            var arcCenter = new DVec3(0.0, top + 3.1 - r * 0.2, -sz * 0.3);
            var canopy = Glass ??= new PartModel { Material = Mat.Canopy };
            canopy.Lathe([(r, -sx * 0.36), (r, sx * 0.36)], Color(0.6, 0.75, 0.85, Finish.Glass), segs: 20, rotation: arcAxis, offset: arcCenter,
                start: Math.PI * 0.32, sweep: Math.PI * 0.36);
            Material = Mat.Brushed;
            for (var k = 0; k < posts; k++)
            {
                var x = -sx * 0.35 + sx * 0.7 * k / (posts - 1);
                Lathe([(r * 1.01, x - 0.06), (r * 1.01, x + 0.06)], white, segs: 20, rotation: arcAxis, offset: arcCenter,
                    start: Math.PI * 0.32, sweep: Math.PI * 0.36);
            }
            Material = Mat.Plain;
            foreach (var x in new[] { -sx * 0.15, sx * 0.15 })
                Box(new DVec3(x, top + 0.25, -sz * 0.36), Axes, new DVec3(2.0, 0.06, 0.45), Color(0.3, 0.32, 0.36, Finish.Paint));
        }
        else if (shelter == 2)
        {
            // Halle : voûte en demi-cylindre le long du quai, fermes métalliques, piliers.
            var r = sz * 0.62;
            var axis = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
            var center = new DVec3(0.0, top + 3.2, 0.0);
            Material = Mat.Panels;
            Lathe([(r, -sx * 0.48), (r, sx * 0.48)], white, segs: 24, rotation: axis, offset: center, start: Math.PI * 0.5, sweep: Math.PI);
            Lathe([(r * 0.99, -sx * 0.48), (r * 0.99, sx * 0.48)], Color(0.35, 0.35, 0.37), segs: 24, rotation: axis, offset: center,
                start: Math.PI * 0.5, sweep: Math.PI, inward: true);
            Material = Mat.Brushed;
            var ribs = Math.Max(2, (int)(sx / 5.0));
            for (var k = 0; k <= ribs; k++)
            {
                var x = -sx * 0.48 + sx * 0.96 * k / ribs;
                Lathe([(r * 1.02, x - 0.1), (r * 1.02, x + 0.1)], white, segs: 24, rotation: axis, offset: center,
                    start: Math.PI * 0.5, sweep: Math.PI);
                foreach (var z in new[] { -r, r })
                    Strut(new DVec3(x, top, z * 0.98), new DVec3(x, center.Y, z * 0.98), 0.1, white, segs: 8);
            }
        }

        // Bâtiment.
        if (building == 1)
        {
            var depth = Math.Min(3.0, sz * 0.45);
            var at = new DVec3(-sx * 0.5 + 2.2, top + 1.4, -sz * 0.5 + depth * 0.5 + 0.2);
            Material = Mat.Panels;
            Box(at, Axes, new DVec3(3.0, 2.8, depth), body);
            Material = Mat.Plain;
            Box(at + new DVec3(0.0, 1.5, 0.0), Axes, new DVec3(3.4, 0.2, depth + 0.4), DarkSteel);
            Box(at + new DVec3(0.6, -0.4, depth * 0.5 + 0.01), Axes, new DVec3(0.9, 2.0, 0.02), Color(0.3, 0.22, 0.15));
            Box(at + new DVec3(-0.7, 0.3, depth * 0.5 + 0.01), Axes, new DVec3(1.0, 0.8, 0.02), Color(1.0, 0.85, 0.55, Finish.Emissive));
            Box(at + new DVec3(0.0, 1.15, depth * 0.5 + 0.02), Axes, new DVec3(2.0, 0.35, 0.02), Color(0.15, 0.3, 0.6));
        }
        else if (building == 2)
        {
            // Bâtiment voyageurs derrière le quai, rangée de fenêtres éclairées, marquise, tour de l'horloge.
            var length = Math.Max(10.0, sx * 0.6);
            var (depth, height) = (6.0, 5.5);
            var at = new DVec3(0.0, ground + height * 0.5, -sz * 0.5 - depth * 0.5);
            Material = Mat.Panels;
            Box(at, Axes, new DVec3(length, height, depth), body);
            Material = Mat.Plain;
            Box(at + new DVec3(0.0, height * 0.5 + 0.15, 0.0), Axes, new DVec3(length + 0.4, 0.3, depth + 0.4), DarkSteel);
            var light = Color(1.0, 0.85, 0.55, Finish.Emissive);
            var windows = (int)(length / 2.0);
            for (var k = 0; k < windows; k++)
            {
                var x = -length * 0.45 + length * 0.9 * k / Math.Max(windows - 1, 1);
                foreach (var y in new[] { -0.6, 1.4 })
                    Box(at + new DVec3(x, y, depth * 0.5 + 0.01), Axes, new DVec3(1.0, 1.2, 0.02), light);
            }
            Box(at + new DVec3(0.0, -height * 0.5 + 1.4, depth * 0.5 + 0.02), Axes, new DVec3(2.4, 2.8, 0.02), Color(0.3, 0.22, 0.15));
            Box(at + new DVec3(0.0, -height * 0.5 + 3.0, depth * 0.5 + 1.0), Axes, new DVec3(4.0, 0.15, 2.0), DarkSteel); // marquise
            // Flèche du terminal : mât blanc effilé, anneaux lumineux, horloge numérique.
            var tower = at + new DVec3(length * 0.5 - 1.6, 2.0, 0.0);
            Material = Mat.Plain;
            Lathe([(1.1, -height * 0.5 - 2.0), (0.8, height * 0.5), (0.15, height * 0.5 + 8.0), (0.0, height * 0.5 + 8.5)], white, segs: 20, caps: true,
                offset: tower);
            foreach (var y in new[] { 1.0, 3.0, 5.0 })
                Lathe([(0.82 - y * 0.08, height * 0.5 + y), (0.82 - y * 0.08, height * 0.5 + y + 0.12)], cyan, segs: 20, offset: tower);
            Box(tower + new DVec3(0.0, height * 0.5 - 0.6, 0.9), Axes, new DVec3(1.2, 0.45, 0.04), screen);
            Box(tower + new DVec3(0.0, height * 0.5 - 0.6, 0.93), Axes, new DVec3(0.8, 0.18, 0.005), cyan);
        }

        // Stockage à l'arrière (après le bâtiment s'il y en a un).
        var back = -sz * 0.5 - (building == 2 ? 6.0 : 0.0) - 1.0;
        if (storage == 1)
        {
            // Silos à minerai sur pieds, trémie en bas, goulotte vers le quai.
            var silos = Math.Clamp((int)Math.Round(capacity / 15.0), 1, 4);
            var height = 4.0 + capacity / silos / 4.0;
            for (var k = 0; k < silos; k++)
            {
                var c = new DVec3(-sx * 0.35 + sx * 0.7 * (k + 0.5) / silos, ground + 2.0, back - 1.8);
                Material = Mat.Panels;
                Lathe([(0.3, 0.0), (1.6, 1.2), (1.6, height), (1.2, height + 0.6), (0.0, height + 0.8)], body, segs: 24, caps: true, offset: c);
                Material = Mat.Brushed;
                foreach (var a in new[] { 0.25, 0.75, 1.25, 1.75 })
                {
                    var leg = new DVec3(Math.Cos(a * Math.PI) * 1.3, 0.0, Math.Sin(a * Math.PI) * 1.3);
                    Strut(new DVec3(c.X, ground, c.Z) + leg, c + leg + DVec3.UnitY * 1.2, 0.08, DarkSteel, segs: 6);
                }
                Strut(c, new DVec3(c.X, top + 1.2, sz * 0.2), 0.15, DarkSteel, segs: 8);
            }
        }
        else if (storage == 2)
        {
            // Entrepôt à matériaux : hangar, porte roulante, caisses et poutrelles devant.
            var length = Math.Min(sx * 0.8, 6.0 + capacity / 2.0);
            var at = new DVec3(0.0, ground + 2.5, back - 3.5);
            Material = Mat.Panels;
            Box(at, Axes, new DVec3(length, 5.0, 7.0), body);
            Lathe([(3.6, -length * 0.5), (3.6, length * 0.5)], body, segs: 16, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitX),
                offset: at + DVec3.UnitY * 2.5 - DVec3.UnitY * 0.0, start: Math.PI * 0.5, sweep: Math.PI, caps: true);
            Material = Mat.Plain;
            Box(at + new DVec3(0.0, -0.6, 3.51), Axes, new DVec3(Math.Min(4.0, length * 0.5), 3.8, 0.02), Color(0.4, 0.42, 0.45));
            for (var k = 0; k < 6; k++)
                Box(at + new DVec3(0.0, -2.4 + k * 0.6, 3.52), Axes, new DVec3(Math.Min(4.0, length * 0.5), 0.04, 0.01), DarkSteel);
            Box(at + new DVec3(-length * 0.3, -1.9, 4.6), Axes, new DVec3(1.2, 1.2, 1.2), Color(0.85, 0.5, 0.15));
            Box(at + new DVec3(-length * 0.3 + 1.4, -2.1, 4.6), Axes, new DVec3(1.0, 0.8, 1.0), Color(0.25, 0.45, 0.7));
        }
        else if (storage == 3)
        {
            // Citernes d'ergols couchées sur berceaux, bandes de danger, conduite vers le quai.
            var tanks = Math.Clamp((int)Math.Round(capacity / 20.0), 1, 3);
            var along = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
            for (var k = 0; k < tanks; k++)
            {
                var c = new DVec3(0.0, ground + 1.9, back - 1.6 - k * 3.2);
                var length = Math.Min(sx * 0.7, 10.0);
                Material = Mat.Plain;
                Lathe([(0.0, -length * 0.5 - 0.6), (1.0, -length * 0.5 - 0.3), (1.4, -length * 0.5), (1.4, length * 0.5),
                        (1.0, length * 0.5 + 0.3), (0.0, length * 0.5 + 0.6)], WhitePaint, segs: 24, smooth: true, rotation: along, offset: c);
                Lathe([(1.42, -0.15), (1.42, 0.15)], Color(0.95, 0.6, 0.15), segs: 24, rotation: along, offset: c);
                Material = Mat.Brushed;
                foreach (var x in new[] { -length * 0.3, length * 0.3 })
                    Box(new DVec3(x, ground + 0.4, c.Z), Axes, new DVec3(0.4, 0.8, 2.4), DarkSteel);
                Strut(c + new DVec3(length * 0.4, 0.8, 0.0), new DVec3(sx * 0.4, top + 0.6, sz * 0.2), 0.1, Copper, segs: 8);
            }
        }
    }

    /// <summary>Couleurs des trains : jupe et toit sombres, bande claire, nez jaune d'avertissement, intérieur.</summary>
    private static readonly uint TrainSkirt = Color(0.2, 0.21, 0.23, Finish.Matte);
    private static readonly uint TrainRoof = Color(0.32, 0.33, 0.35, Finish.Matte);
    private static readonly uint TrainStripe = Color(0.92, 0.92, 0.9);
    private static readonly uint TrainWarning = Color(0.98, 0.78, 0.1);
    private static readonly uint CabWall = Color(0.72, 0.73, 0.7, Finish.Matte);
    private static readonly uint CabFloor = Color(0.25, 0.26, 0.27, Finish.Matte);
    private static readonly uint SeatCloth = Color(0.2, 0.32, 0.55, Finish.Matte);

    /// <summary>Face plane à quatre coins (dans l'ordre, normale par la règle de la main droite), visible des deux côtés.</summary>
    private void Face(DVec3 a, DVec3 b, DVec3 c, DVec3 d, uint color)
    {
        var n = (b - a).Cross(d - a);
        n = n.LengthSquared() > 1e-12 ? n.Normalized() : (c - a).Cross(d - b).Normalized();
        foreach (var (normal, order) in new[] { (n, new[] { a, b, c, d }), (-n, new[] { d, c, b, a }) })
        {
            var start = Positions.Count;
            foreach (var v in order)
                Vertex(v, normal, color);
            Quad(start, start + 1, start + 2, start + 3);
        }
    }

    /// <summary>Vitre plane (dans le modèle des vitres) de coins <paramref name="a"/> … <paramref name="d"/>.</summary>
    private void Pane(DVec3 a, DVec3 b, DVec3 c, DVec3 d, uint tint)
    {
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        var center = (a + b + c + d) * 0.25;
        var ax = (b - a).Normalized();
        var ay = (d - a);
        ay = (ay - ax * ay.Dot(ax)).Normalized();
        glass.Box(center, (ax, ay, ax.Cross(ay)), new DVec3((b - a).Length(), (d - a).Length(), 0.015), tint);
    }

    /// <summary>Baguette (boîte fine de section carrée) entre deux points.</summary>
    private void Strip(DVec3 a, DVec3 b, double width, uint color)
    {
        var axis = (b - a).Normalized();
        var u = Math.Abs(axis.Dot(DVec3.UnitZ)) < 0.9 ? axis.Cross(DVec3.UnitZ).Normalized() : axis.Cross(DVec3.UnitX).Normalized();
        Box((a + b) * 0.5, (u, axis, u.Cross(axis)), new DVec3(width, (b - a).Length(), width), color);
    }

    /// <summary>Wagon selon son chargement : trémie à minerai, plat à matériaux, citerne, voiture de passagers.</summary>
    private void Wagon(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var deck = RailCar(p);
        var height = sz * 0.5 - deck;
        if (p.Module<TankModule>() is not null)
        {
            // Citerne : cylindre couché sur berceaux, cerclages, dôme de remplissage, passerelle.
            var r = Math.Min(sx * 0.45, height * 0.5);
            var c = new DVec3(0.0, 0.0, deck + r + 0.05);
            Material = Mat.Plain;
            Capsule(c, r, sy * 0.92, body); // bouteille d'axe Y : couchée dans le sens de la marche
            Material = Mat.Brushed;
            foreach (var y in new[] { -0.3, 0.0, 0.3 })
                Band(y * sy, 0.08, r * 1.01, DarkSteel, offset: c);
            Lathe([(0.3, 0.0), (0.3, 0.25), (0.2, 0.32)], DarkSteel, segs: 16, caps: true,
                rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ), offset: c + DVec3.UnitZ * (r - 0.05));
            foreach (var y in new[] { -0.35, 0.35 })
                Box(new DVec3(0.0, y * sy, deck + 0.15), Axes, new DVec3(sx * 0.6, 0.3, 0.3), DarkSteel);
            return;
        }
        if (p.CrewCapacity > 0)
        {
            Coach(p, body, deck);
            return;
        }
        var raw = p.Module<StorageModule>() is { Kind: "brut" };
        if (raw)
        {
            // Trémie : parois inclinées, raidisseurs, tas de minerai.
            Material = Mat.Panels;
            foreach (var x in new[] { -1.0, 1.0 })
                Box(new DVec3(x * sx * 0.46, 0.0, deck + height * 0.5), Axes, new DVec3(0.06, sy * 0.92, height), body);
            foreach (var y in new[] { -1.0, 1.0 })
                Box(new DVec3(0.0, y * sy * 0.45, deck + height * 0.5), Axes, new DVec3(sx * 0.92, 0.06, height), body);
            Box(new DVec3(0.0, 0.0, deck + 0.05), Axes, new DVec3(sx * 0.9, sy * 0.9, 0.1), DarkSteel);
            Material = Mat.Brushed;
            for (var k = 0; k < 7; k++)
                foreach (var x in new[] { -1.0, 1.0 })
                    Box(new DVec3(x * (sx * 0.46 + 0.04), -sy * 0.4 + k * sy * 0.133, deck + height * 0.5), Axes, new DVec3(0.03, 0.08, height), DarkSteel);
            return; // le minerai : voir Cargo, selon le remplissage
        }
        // Wagon plat : plancher, ranchers, piles de plaques et caisses.
        Material = Mat.Brushed;
        Box(new DVec3(0.0, 0.0, deck + 0.06), Axes, new DVec3(sx * 0.95, sy * 0.96, 0.12), body);
        for (var k = 0; k < 5; k++)
            foreach (var x in new[] { -1.0, 1.0 })
                Strut(new DVec3(x * sx * 0.46, -sy * 0.4 + k * sy * 0.2, deck + 0.1), new DVec3(x * sx * 0.46, -sy * 0.4 + k * sy * 0.2, deck + height * 0.7), 0.03, DarkSteel);
        // Plaques et caisses : voir Cargo, selon le remplissage.
    }

    /// <summary>
    /// Voiture de voyageurs creuse (repère du hangar) : caisse à baies vitrées entre trumeaux, portes
    /// coulissantes aux deux bouts, soufflets ; dedans, plancher, sièges par carrés de quatre de part
    /// et d'autre de l'allée, porte-bagages, plafonniers et cloisons d'extrémité vitrées.
    /// </summary>
    private void Coach(Part p, uint body, double deck)
    {
        // Liseré : bleu sur les voitures à grande vitesse, orange sur les voitures régionales.
        var accent = p.Pattern == "maglev_voiture" ? Color(0.12, 0.32, 0.72, Finish.Paint) : Color(0.92, 0.45, 0.12);
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var hw = sx * 0.48;
        var roof = sz * 0.5 - 0.2;
        var end = sy * 0.47;
        var sill = deck + 0.95;
        var head = roof - 0.45;
        var tint = Color(0.2, 0.24, 0.3, Finish.Glass);
        var bays = 5;
        var door = 0.9;                       // largeur des portes aux bouts
        var span = (end * 2.0 - door * 2.0 - 0.2) / bays;   // pas des baies
        var y0 = -end + door + 0.1;

        // Plancher, toit, bout de caisse, jupe.
        Material = Mat.Panels;
        Box(new DVec3(0.0, 0.0, deck + 0.04), Axes, new DVec3(hw * 2.0, end * 2.0, 0.08), CabFloor);
        RoundedBox(new DVec3(0.0, 0.0, roof + 0.05), Axes, new DVec3(hw * 2.0, end * 2.0, 0.22), 0.1, TrainRoof);
        Box(new DVec3(0.0, 0.0, deck + 0.12), Axes, new DVec3(hw * 2.0 + 0.02, end * 2.0, 0.24), TrainSkirt);
        foreach (var y in new[] { -1.0, 1.0 })
        {
            // Bout de caisse : porte d'intercirculation (vitrée), soufflet.
            foreach (var x in new[] { -1.0, 1.0 })
                Box(new DVec3(x * (hw * 0.5 + 0.2), y * end, (deck + roof) * 0.5), Axes, new DVec3(hw - 0.4, 0.06, roof - deck), body);
            Box(new DVec3(0.0, y * end, (head + roof) * 0.5 + 0.2), Axes, new DVec3(0.8, 0.06, roof - head - 0.4), body);
            Pane(new DVec3(-0.4, y * end, deck + 0.9), new DVec3(0.4, y * end, deck + 0.9), new DVec3(0.4, y * end, head + 0.2), new DVec3(-0.4, y * end, head + 0.2), tint);
            Box(new DVec3(0.0, y * (end + 0.1), (deck + roof) * 0.5), Axes, new DVec3(1.3, 0.2, roof - deck - 0.2), Black);
        }
        foreach (var x in new[] { -1.0, 1.0 })
        {
            var wx = x * (hw - 0.03);
            // Parois : sous les baies, au-dessus, trumeaux entre baies, portes coulissantes.
            Box(new DVec3(wx, 0.0, (deck + sill) * 0.5), Axes, new DVec3(0.06, end * 2.0, sill - deck), body);
            Box(new DVec3(wx, 0.0, (head + roof) * 0.5), Axes, new DVec3(0.06, end * 2.0, roof - head), body);
            for (var k = 0; k <= bays; k++)
                Box(new DVec3(wx, y0 + k * span, (sill + head) * 0.5), Axes, new DVec3(0.06, 0.18, head - sill), body);
            for (var k = 0; k < bays; k++)
            {
                var (a, b) = (y0 + k * span + 0.09, y0 + (k + 1) * span - 0.09);
                Pane(new DVec3(x * hw, a, sill), new DVec3(x * hw, b, sill), new DVec3(x * hw, b, head), new DVec3(x * hw, a, head), tint);
            }
            foreach (var y in new[] { -1.0, 1.0 })
            {
                var dc = y * (end - door * 0.5 - 0.05);
                Box(new DVec3(wx, dc, (sill + head) * 0.5), Axes, new DVec3(0.06, door + 0.1, head - sill), accent);
                Pane(new DVec3(x * (hw + 0.005), dc - 0.2, sill + 0.2), new DVec3(x * (hw + 0.005), dc + 0.2, sill + 0.2),
                    new DVec3(x * (hw + 0.005), dc + 0.2, head - 0.05), new DVec3(x * (hw + 0.005), dc - 0.2, head - 0.05), tint);
                Box(new DVec3(x * (hw + 0.01), dc, deck - 0.2), Axes, new DVec3(0.25, door, 0.04), DarkSteel); // marchepied
            }
            Box(new DVec3(x * (hw + 0.006), 0.0, deck + 0.7), Axes, new DVec3(0.01, end * 2.0 - 0.1, 0.1), accent);
            Box(new DVec3(x * (hw + 0.006), 0.0, head + 0.12), Axes, new DVec3(0.01, end * 2.0 - 0.1, 0.05), TrainStripe);
        }

        // Aménagement : carrés de quatre sièges de chaque côté de l'allée, porte-bagages, plafonniers.
        Material = Mat.Plain;
        var lamp = Color(1.0, 0.92, 0.75, Finish.Emissive);
        foreach (var side in new[] { -1.0, 1.0 })
        {
            var cx = side * (hw * 0.55);
            for (var k = 0; k < bays; k++)
            {
                var mid = y0 + (k + 0.5) * span;
                foreach (var face in new[] { -1.0, 1.0 })
                {
                    var sy0 = mid + face * span * 0.3;
                    Box(new DVec3(cx, sy0, deck + 0.48), Axes, new DVec3(hw * 0.8, 0.45, 0.12), SeatCloth);                      // assise
                    Box(new DVec3(cx, sy0 + face * 0.25, deck + 0.85), Axes, new DVec3(hw * 0.8, 0.1, 0.7), SeatCloth);         // dossier
                    Box(new DVec3(cx, sy0 + face * 0.25, deck + 1.22), Axes, new DVec3(hw * 0.8, 0.12, 0.06), WhitePaint);      // têtière
                    Box(new DVec3(cx, sy0, deck + 0.24), Axes, new DVec3(hw * 0.7, 0.4, 0.36), DarkSteel);
                }
                Box(new DVec3(side * (hw - 0.2), mid, deck + 0.75), Axes, new DVec3(0.3, 0.5, 0.04), Color(0.55, 0.42, 0.3)); // tablette
            }
            Box(new DVec3(side * (hw - 0.25), 0.0, head + 0.05), Axes, new DVec3(0.4, end * 2.0 - door * 2.0, 0.03), Steel);       // porte-bagages
        }
        for (var k = 0; k < bays; k++)
            Box(new DVec3(0.0, y0 + (k + 0.5) * span, roof - 0.08), Axes, new DVec3(0.25, span * 0.7, 0.02), lamp);
    }

    private static readonly Dictionary<(string Part, int Level), PartModel> Cargos = [];

    /// <summary>
    /// Chargement visible d'un wagon (repère de la pièce) au niveau <paramref name="level"/> (1 … 8) :
    /// trois tas de minerai qui montent dans la trémie, ou des plaques empilées puis une caisse sur
    /// le wagon plat. Rien pour les citernes et les voitures.
    /// </summary>
    private static readonly Dictionary<string, PartModel> DoorCache = [];

    /// <summary>
    /// Portes ouvertes d'une voiture de voyageurs (à quai) : baie sombre du plancher au linteau à chaque porte, vantail
    /// glissé le long de la caisse ; à dessiner par-dessus la voiture (même repère, voir <see cref="Coach"/>).
    /// </summary>
    public static PartModel OpenDoors(Part p)
    {
        var key = $"{p.Pattern}:{p.SizeX:0.00}:{p.SizeY:0.00}:{p.SizeZ:0.00}";
        lock (DoorCache)
        {
            if (DoorCache.TryGetValue(key, out var cached))
                return cached;
            var m = new PartModel { Material = Mat.Panels };
            var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
            var deck = -sz * 0.5 + 0.42 * 2.0 + 0.25;
            var hw = sx * 0.48;
            var head = sz * 0.5 - 0.2 - 0.45;
            var end = sy * 0.47;
            const double door = 0.9;
            var accent = p.Pattern == "maglev_voiture" ? Color(0.12, 0.32, 0.72, Finish.Paint) : Color(0.92, 0.45, 0.12);
            foreach (var x in new[] { -1.0, 1.0 })
                foreach (var y in new[] { -1.0, 1.0 })
                {
                    var dc = y * (end - door * 0.5 - 0.05);
                    m.Box(new DVec3(x * (hw + 0.02), dc, (deck + 0.05 + head) * 0.5), Axes, new DVec3(0.02, door, head - deck - 0.05), Black);
                    // Vantail glissé vers le milieu de la caisse, contre la paroi.
                    m.Box(new DVec3(x * (hw + 0.05), dc - y * (door * 0.95), (deck + 0.05 + head) * 0.5), Axes, new DVec3(0.04, door, head - deck - 0.05), accent);
                }
            DoorCache[key] = m;
            return m;
        }
    }

    public static PartModel Cargo(Part p, int level)
    {
        if (Cargos.TryGetValue((p.Id, level), out var cached))
            return cached;
        var m = new PartModel { Material = Mat.Plain };
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var deck = -sz * 0.5 + 0.42 * 2.0 + 0.25;
        var height = sz * 0.5 - deck;
        var fill = level / 8.0;
        if (p.Module<StorageModule>() is { Kind: "brut" })
        {
            var heap = DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ);
            var h = height * (0.15 + 0.7 * fill);
            foreach (var y in new[] { -0.28, 0.0, 0.28 })
                m.Lathe([(sx * 0.42, 0.0), (sx * 0.3, h * 0.47), (sx * 0.12, h * 0.88), (0.0, h)], Color(0.45, 0.4, 0.36, Finish.Matte),
                    segs: 12, smooth: true, rotation: heap, offset: new DVec3(0.0, y * sy, deck + 0.1));
        }
        else
        {
            m.Material = Mat.Panels;
            var plates = (int)Math.Ceiling(fill * 6.0);
            for (var i = 0; i < plates; i++)
                m.Box(new DVec3(0.0, -sy * 0.2, deck + 0.15 + i * 0.09), Axes, new DVec3(sx * 0.8, sy * 0.4, 0.08),
                    i % 2 == 0 ? Color(0.55, 0.62, 0.7, Finish.Metal) : Color(0.45, 0.52, 0.6, Finish.Metal));
            if (level >= 5)
                m.Box(new DVec3(0.0, sy * 0.25, deck + 0.12 + height * 0.25), Axes, new DVec3(sx * 0.7, sy * 0.3, height * 0.5), Color(0.85, 0.5, 0.15));
        }
        return Cargos[(p.Id, level)] = m;
    }

    /// <summary>
    /// Bas commun aux véhicules maglev : jupe continue qui descend dans la goulotte (pas de roues ni de
    /// bogies), modules de lévitation sombres sous la jupe, bandeau lumineux cyan le long des flancs,
    /// soufflets d'intercirculation et carénages d'attelage aux bouts. Renvoie la hauteur du plancher
    /// (inchangée : la cabine intérieure et les caisses s'y calent).
    /// </summary>
    private double RailCar(Part p)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var bottom = -sz * 0.5;
        const double wheel = 0.42;
        var deck = bottom + wheel * 2.0 + 0.25;
        // Motrice : sa cabine fait l'avant (pas de soufflet ni d'attelage devant) ; la MGV a sa propre caisse jusqu'en bas.
        var motor = p.Module<TrainModule>() is not null;
        var profiled = p.Pattern is "maglev_motrice" or "locomotive";
        Material = Mat.Plain;
        if (!profiled)
            RoundedBox(new DVec3(0.0, 0.0, (bottom + 0.1 + deck) * 0.5), Axes, new DVec3(sx * 0.94, sy * 0.97, deck - bottom - 0.1), 0.18, TrainSkirt);
        Material = Mat.Brushed;
        // Modules de lévitation et de guidage (aimants supraconducteurs) sous la jupe, par paires.
        var modules = Math.Max(2, (int)(sy / 2.4));
        for (var k = 0; k < modules; k++)
        {
            var y = -sy * 0.42 + sy * 0.84 * (k + 0.5) / modules;
            if (profiled && y > sy * 0.5 - 1.6)
                continue; // sous le nez effilé, ils dépasseraient
            foreach (var x in new[] { -1.0, 1.0 })
                Box(new DVec3(x * sx * 0.36, y, bottom + 0.08), Axes, new DVec3(0.32, sy * 0.84 / modules - 0.15, 0.14), DarkSteel);
        }
        Material = Mat.Plain;
        var led = Color(0.25, 0.85, 1.0, Finish.Emissive);
        var (ledFrom, ledTo) = (-sy * 0.45, profiled ? sy * 0.5 - 2.2 : sy * 0.45);
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * (sx * (profiled ? 0.48 : 0.47) + 0.005), (ledFrom + ledTo) * 0.5, bottom + 0.55), Axes, new DVec3(0.01, ledTo - ledFrom, 0.04), led);
        foreach (var y in motor ? new[] { -1.0 } : new[] { -1.0, 1.0 })
        {
            // Soufflet (lamelles sombres) et carénage d'attelage.
            for (var k = 0; k < 4; k++)
                Box(new DVec3(0.0, y * (sy * 0.5 + 0.02 + k * 0.05), deck + 1.1), Axes, new DVec3(1.3 - k * 0.04, 0.03, 2.1 - k * 0.04), Black);
            RoundedBox(new DVec3(0.0, y * (sy * 0.485 + 0.08), deck - 0.35), Axes, new DVec3(0.6, 0.2, 0.3), 0.06, DarkSteel);
        }
        return deck;
    }

    /// <summary>
    /// Forme lissée par sections (repère du hangar) : à chaque abscisse Y, une section en rectangle aux coins
    /// arrondis (demi-largeur, bas, haut, rayon des coins hauts) ; <paramref name="color"/> choisit la teinte
    /// d'un point (Y, Z) — vitrage, bandeaux. Bouchée aux deux bouts.
    /// </summary>
    private void Loft(IReadOnlyList<(double Y, double HalfWidth, double Bottom, double Top, double Round)> sections, Func<double, double, uint> color)
    {
        const int arc = 6;
        // Sections intermédiaires tous les 0,8 m au plus : de grandes faces font de l'acné d'ombre.
        var fine = new List<(double Y, double HalfWidth, double Bottom, double Top, double Round)>();
        for (var k = 0; k + 1 < sections.Count; k++)
        {
            var (a, b) = (sections[k], sections[k + 1]);
            var cuts = Math.Max(1, (int)Math.Ceiling((b.Y - a.Y) / 0.8));
            for (var c = 0; c < cuts; c++)
            {
                var f = (double)c / cuts;
                fine.Add((a.Y + (b.Y - a.Y) * f, a.HalfWidth + (b.HalfWidth - a.HalfWidth) * f, a.Bottom + (b.Bottom - a.Bottom) * f,
                    a.Top + (b.Top - a.Top) * f, a.Round + (b.Round - a.Round) * f));
            }
        }
        fine.Add(sections[^1]);
        sections = fine;
        List<(double X, double Z, double Nx, double Nz)> Ring((double Y, double HalfWidth, double Bottom, double Top, double Round) s)
        {
            var r = Math.Min(s.Round, Math.Min(s.HalfWidth, (s.Top - s.Bottom) * 0.5) * 0.98);
            var rb = Math.Min(0.08, r);
            var pts = new List<(double, double, double, double)>();
            void Corner(double cx, double cz, double radius, double a0)
            {
                for (var i = 0; i <= arc; i++)
                {
                    var a = a0 + Math.PI * 0.5 * i / arc;
                    pts.Add((cx + radius * Math.Cos(a), cz + radius * Math.Sin(a), Math.Cos(a), Math.Sin(a)));
                }
            }
            // Sens trigonométrique vu de l'avant (+Y) : bas droit, haut droit, haut gauche, bas gauche.
            Corner(s.HalfWidth - rb, s.Bottom + rb, rb, -Math.PI * 0.5);
            Corner(s.HalfWidth - r, s.Top - r, r, 0.0);
            Corner(-s.HalfWidth + r, s.Top - r, r, Math.PI * 0.5);
            Corner(-s.HalfWidth + rb, s.Bottom + rb, rb, Math.PI);
            // Côtés droits découpés tous les 8 cm : les couleurs (vitrage, bandes) changent net, sans dégradé.
            var dense = new List<(double, double, double, double)>();
            for (var i = 0; i < pts.Count; i++)
            {
                var (a, b) = (pts[i], pts[(i + 1) % pts.Count]);
                dense.Add(a);
                var d = Math.Sqrt((b.Item1 - a.Item1) * (b.Item1 - a.Item1) + (b.Item2 - a.Item2) * (b.Item2 - a.Item2));
                var cuts = (int)(d / 0.08);
                for (var c = 1; c <= cuts; c++)
                {
                    var f = (double)c / (cuts + 1);
                    dense.Add((a.Item1 + (b.Item1 - a.Item1) * f, a.Item2 + (b.Item2 - a.Item2) * f, a.Item3, a.Item4));
                }
            }
            return dense;
        }
        var rings = sections.Select(Ring).ToList();
        var n = rings[0].Count;
        var first = new int[sections.Count];
        for (var k = 0; k < sections.Count; k++)
        {
            // Pente du profil : la normale penche vers l'avant là où la section rétrécit.
            var (prev, next) = (sections[Math.Max(k - 1, 0)], sections[Math.Min(k + 1, sections.Count - 1)]);
            var dy = Math.Max(next.Y - prev.Y, 1e-6);
            var dTop = -(next.Top - prev.Top) / dy;
            var dSide = -(next.HalfWidth - prev.HalfWidth) / dy;
            first[k] = Positions.Count;
            foreach (var (x, z, nx, nz) in rings[k])
            {
                var normal = new DVec3(nx, Math.Max(nz, 0.0) * dTop + Math.Abs(nx) * dSide, nz).Normalized();
                Vertex(new DVec3(x, sections[k].Y, z), normal, color(sections[k].Y, z));
            }
        }
        for (var k = 0; k + 1 < sections.Count; k++)
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                Quad(first[k] + i, first[k + 1] + i, first[k + 1] + j, first[k] + j);
            }
        foreach (var (k, sign) in new[] { (0, -1.0), (sections.Count - 1, 1.0) })
        {
            var center = Positions.Count;
            var s0 = sections[k];
            Vertex(new DVec3(0.0, s0.Y, (s0.Bottom + s0.Top) * 0.5), new DVec3(0.0, sign, 0.0), color(s0.Y, s0.Top));
            var ring = Positions.Count;
            foreach (var (x, z, _, _) in rings[k])
                Vertex(new DVec3(x, s0.Y, z), new DVec3(0.0, sign, 0.0), color(s0.Y, z));
            for (var i = 0; i < n; i++)
            {
                var j = (i + 1) % n;
                if (sign > 0)
                    Tri(center, ring + j, ring + i);
                else
                    Tri(center, ring + i, ring + j);
            }
        }
    }

    /// <summary>
    /// Motrice maglev (repère du hangar) : caisse blanche lisse, nez profilé qui s'abaisse vers la goulotte
    /// (long pour la grande vitesse, plus court pour la régionale : 42 % de la longueur au plus),
    /// pare-brise teinté enveloppant, liseré à la couleur de la pièce et fenêtres en bandeau, phares en
    /// bandeau lumineux, feux arrière, jupe maglev.
    /// </summary>
    private void MaglevMotrice(Part p, uint accent)
    {
        var body = Color(0.94, 0.95, 0.97, Finish.Matte); // la finition « peinture » mouchetait les grandes faces
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var k = Math.Min(4.2, sy * 0.42) / 4.2; // échelle du nez
        var deck = RailCar(p);
        var bottom = -sz * 0.5 + 0.12;
        var roof = sz * 0.5 - 0.08;
        var hw = sx * 0.48;
        var nose = sy * 0.5;
        var glass = Color(0.08, 0.1, 0.14, Finish.Glass);
        uint Paint(double y, double z)
        {
            // Pare-brise enveloppant sur le dessus du nez, liseré sous la ceinture.
            if (y > nose - 3.2 * k && y < nose - 1.3 * k && z > deck + 1.0)
                return glass;
            if (z > deck + 0.55 && z < deck + 0.75)
                return accent;
            return body;
        }
        Material = Mat.Plain;
        // Nez court (régionale) : moins effilé, le haut tombe moins bas.
        var drop = 0.6 + 0.4 * k;
        Loft([
            (-sy * 0.5 + 0.05, hw, bottom, roof, 0.55),
            (nose - 4.2 * k, hw, bottom, roof, 0.55),
            (nose - 3.2 * k, hw * 0.99, bottom, roof - 0.12 * drop, 0.6),
            (nose - 2.4 * k, hw * 0.97, bottom, roof - 0.45 * drop, 0.65),
            (nose - 1.6 * k, hw * 0.93, bottom, roof - 0.95 * drop, 0.7),
            (nose - 1.0 * k, hw * 0.86, bottom, roof - 1.5 * drop, 0.7),
            (nose - 0.5 * k, hw * (0.72 + 0.1 * (1.0 - k)), bottom, roof - 2.1 * drop, 0.6),
            (nose - 0.15 * k, hw * (0.5 + 0.2 * (1.0 - k)), bottom + 0.05, roof - 2.6 * drop, 0.45),
            (nose, hw * (0.25 + 0.3 * (1.0 - k)), bottom + 0.15, roof - 2.95 * drop, 0.2),
        ], Paint);
        // (caisse lisse : matériau uni, pas de panneaux)
        Material = Mat.Plain;
        // Fenêtres en bandeau le long de la caisse, porte, phares et feux.
        foreach (var x in new[] { -1.0, 1.0 })
        {
            var windows = nose - 3.4 * k - 1.0 + sy * 0.5 - 0.5;
            if (windows > 0.5)
                Box(new DVec3(x * (hw + 0.004), -sy * 0.5 + 0.5 + windows * 0.5, deck + 1.45), Axes, new DVec3(0.01, windows, 0.55), glass);
            Box(new DVec3(x * (hw + 0.006), nose - 3.4 * k - 0.5, deck + 1.0), Axes, new DVec3(0.012, 0.9, 1.9), Color(0.75, 0.77, 0.8, Finish.Paint));
            Box(new DVec3(x * hw * 0.55, nose - 0.32, bottom + 0.75), Axes, new DVec3(0.45, 0.04, 0.06), Color(1.0, 0.98, 0.92, Finish.Emissive));
            Box(new DVec3(x * hw * 0.8, -sy * 0.5 + 0.02, deck + 1.9), Axes, new DVec3(0.35, 0.02, 0.08), Color(1.0, 0.12, 0.08, Finish.Emissive));
        }
        Box(new DVec3(0.0, nose - 0.02, bottom + 0.55), Axes, new DVec3(0.5, 0.03, 0.04), Color(0.25, 0.85, 1.0, Finish.Emissive));
        // Toit : carénage des équipements et antenne plate.
        Material = Mat.Panels;
        RoundedBox(new DVec3(0.0, -sy * 0.25, roof + 0.08), Axes, new DVec3(hw * 1.2, sy * 0.35, 0.16), 0.08, body);
        Box(new DVec3(0.0, nose - 4.6 * k, roof + 0.03), Axes, new DVec3(0.5, 0.25, 0.04), DarkSteel);
    }


    /// <summary>
    /// Tronçon de voie (repère local, relatif à son premier point) : ballast, traverses tous les
    /// 0,65 m, deux rails. <paramref name="points"/> : dessus des rails le long de l'axe ;
    /// <paramref name="ups"/> : verticales locales.
    /// </summary>
    /// <summary>
    /// Tronçon de voie maglev : goulotte en U de béton blanc le long des points (dessus de la voie, où roulent les
    /// rames en lévitation) — radier, deux parois basses garnies de bobines de guidage et de sustentation, bandeau
    /// lumineux en tête de paroi (cyan quand la poutre est alimentée, <paramref name="electrified"/>), joints de
    /// dilatation tous les 12 m. <paramref name="clearance"/> : vide sous le radier à chaque point (voie nivelée) :
    /// remblai jusqu'à <see cref="Game.BridgeClearance"/>, viaduc au-delà (tablier, piles tous les 20 m jusqu'au sol).
    /// </summary>
    public static PartModel TrackChunk(IReadOnlyList<DVec3> points, IReadOnlyList<DVec3> ups, IReadOnlyList<double>? clearance = null,
        double startRun = 0.0, bool electrified = false)
    {
        var nextJoint = Math.Ceiling(startRun / 12.0) * 12.0 - startRun;
        var m = new PartModel { Material = Mat.Plain };
        var ballast = Color(0.62, 0.62, 0.6, Finish.Matte);        // remblai en béton clair
        var trough = Color(0.86, 0.87, 0.88, Finish.Paint);        // goulotte blanche
        var coils = Color(0.16, 0.18, 0.22, Finish.Metal);         // bobines sur les faces intérieures
        var glow = electrified ? Color(0.25, 0.85, 1.0, Finish.Emissive) : Color(0.85, 0.9, 0.95, Finish.Emissive);
        var concrete = Color(0.78, 0.78, 0.77, Finish.Matte);
        var run = 0.0;
        // Piles aux abscisses multiples de 20 m (depuis le bout A de la voie : les tronçons se raccordent),
        // lampes de tunnel tous les 25 m.
        var nextPier = Math.Ceiling(startRun / 20.0) * 20.0 - startRun;
        var nextLamp = Math.Ceiling(startRun / TunnelLampSpacing) * TunnelLampSpacing - startRun;
        var lampColor = Color(1.0, 0.85, 0.55, Finish.Emissive);
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var (a, b) = (points[i], points[i + 1]);
            var up = ups[i];
            var length = (b - a).Length();
            if (length < 1e-6)
                continue;
            var along = (b - a) / length;
            var side = along.Cross(up).Normalized();
            up = side.Cross(along);
            var axes = (side, along, up);
            m.Material = Mat.Plain;
            var gap = clearance is null ? 0.0 : Math.Min(clearance[i], clearance[i + 1]);
            var deep = clearance is null ? 0.0 : Math.Max(clearance[i], clearance[i + 1]);
            var bottom = (a + b) * 0.5 - up * Game.RailTop; // base du ballast
            if (gap >= Game.BridgeClearance)
            {
                // Pont : tablier sous le ballast, garde-corps ; haut, le tablier s'appuie sur des arches
                // entre les piles (tympans d'autant plus hauts qu'on approche d'une pile).
                var deck = 1.2;
                if (gap >= ArchClearance)
                {
                    var u = ((startRun + run + length * 0.5) % 20.0) / 20.0;
                    deck = Math.Min(1.2 + ArchRise * (1.0 - Math.Sin(Math.PI * u)), gap - 1.0);
                }
                m.Box(bottom - up * (deck * 0.5), axes, new DVec3(4.4, length + 0.02, deck), concrete);
                while (nextPier <= run + length)
                {
                    var f = (nextPier - run) / length;
                    var c = clearance![i] * (1.0 - f) + clearance[i + 1] * f;
                    var foot = a + along * (nextPier - run) - up * Game.RailTop;
                    // Pile : plus massive et évasée quand le pont est haut, semelle au pied.
                    var (w, d) = (2.2 + 0.06 * c, 1.4 + 0.04 * c);
                    var h = c - 1.2 + 1.0;
                    m.Box(foot - up * (1.2 + h * 0.5), axes, new DVec3(w, d, h), concrete);
                    if (c > ArchClearance)
                    {
                        m.Box(foot - up * (c - 1.0), axes, new DVec3(w * 1.35, d * 1.35, 4.0), concrete);
                        m.Box(foot - up * (1.2 + 0.4), axes, new DVec3(w + 0.6, d + 0.6, 0.8), concrete); // chapiteau
                    }
                    nextPier += 20.0;
                }
            }
            else if (deep > 0.15)
            {
                // Remblai : plus large en bas, enfoncé de 30 cm.
                var h = deep + 0.3;
                m.Box(bottom - up * (h * 0.5), axes, new DVec3(3.6 + deep, length + 0.02, h), ballast);
            }
            while (gap < Game.BridgeClearance && nextPier <= run + length)
                nextPier += 20.0;
            if (clearance is not null)
            {
                // Tunnel : portail en béton là où la voie passe tout entière sous le sol, lampes dedans.
                var (d0, d1) = (-clearance[i], -clearance[i + 1]);
                if ((d0 < PortalDepth) != (d1 < PortalDepth))
                    m.TunnelPortal(a - up * Game.RailTop, axes, concrete);
                while (nextLamp <= run + length)
                {
                    if (Math.Min(d0, d1) > PortalDepth)
                    {
                        var foot = a + along * (nextLamp - run) - up * Game.RailTop;
                        m.Box(foot + side * 3.4 + up * 2.8, axes, new DVec3(0.12, 0.12, 5.6), DarkSteel);
                        m.Box(foot + side * 3.15 + up * 5.6, axes, new DVec3(0.6, 0.25, 0.12), DarkSteel);
                        m.Box(foot + side * 3.15 + up * 5.52, axes, new DVec3(0.5, 0.2, 0.04), lampColor);
                    }
                    nextLamp += TunnelLampSpacing;
                }
            }
            // Goulotte : radier sous la rame (6 cm d'entrefer), parois jusqu'à 60 cm au-dessus du dessus de voie.
            var mid = (a + b) * 0.5;
            var floor = Game.RailTop - 0.06;
            m.Material = Mat.Panels;
            m.Box(mid - up * (Game.RailTop + 0.06) * 0.5, axes, new DVec3(TroughInner * 2.0 + 0.1, length + 0.02, floor), trough);
            foreach (var x in new[] { -1.0, 1.0 })
            {
                var wall = Game.RailTop + TroughWall;
                m.Box(mid + side * (x * (TroughInner + 0.175)) + up * (TroughWall - wall * 0.5), axes, new DVec3(0.35, length + 0.02, wall), trough);
                m.Material = Mat.Brushed;
                m.Box(mid + side * (x * (TroughInner - 0.01)) + up * 0.24, axes, new DVec3(0.02, length + 0.01, 0.48), coils);
                m.Material = Mat.Plain;
                m.Box(mid + side * (x * (TroughInner + 0.04)) + up * (TroughWall + 0.01), axes, new DVec3(0.07, length + 0.01, 0.025), glow);
            }
            m.Material = Mat.Plain;
            // Joints de dilatation : fines rainures sombres en travers.
            while (nextJoint <= run + length)
            {
                var at = a + along * (nextJoint - run);
                foreach (var x in new[] { -1.0, 1.0 })
                    m.Box(at + side * (x * (TroughInner + 0.18)) + up * (TroughWall + 0.003), axes, new DVec3(0.37, 0.03, 0.01), coils);
                m.Box(at - up * 0.059, axes, new DVec3(TroughInner * 2.0, 0.03, 0.01), coils);
                nextJoint += 12.0;
            }
            run += length;
        }
        return m;
    }

    /// <summary>Demi-largeur intérieure de la goulotte maglev (m) et hauteur de ses parois au-dessus du dessus de voie (m).</summary>
    public const double TroughInner = 1.75, TroughWall = 0.6;

    /// <summary>Vide sous la voie (m) à partir duquel le pont passe en arches ; flèche des arches (m).</summary>
    public const double ArchClearance = 12.0, ArchRise = 7.0;

    /// <summary>Sol au-dessus de la base du ballast (m) où la voie entre en tunnel (le tube est tout entier sous le sol).</summary>
    public const double PortalDepth = 2.0 * Game.BoreRadius;

    /// <summary>Pas des lampes de tunnel (m).</summary>
    public const double TunnelLampSpacing = 25.0;

    /// <summary>
    /// Portail de tunnel (repère : X en travers, Y le long de la voie, Z en haut ; <paramref name="at"/> = base
    /// du ballast) : mur de tête de 18 m percé d'une ouverture de 7 m à angles arrondis, couronnement, plaque.
    /// </summary>
    private void TunnelPortal(DVec3 at, (DVec3 X, DVec3 Y, DVec3 Z) axes, uint concrete)
    {
        var (x, _, z) = axes;
        void Block(double x0, double x1, double z0, double z1) =>
            Box(at + x * ((x0 + x1) * 0.5) + z * ((z0 + z1) * 0.5), axes, new DVec3(x1 - x0, 0.8, z1 - z0), concrete);
        var top = PortalDepth + 0.6;   // le couronnement dépasse à peine du sol
        Block(-9.0, -3.5, -0.5, top);
        Block(3.5, 9.0, -0.5, top);
        Block(-3.5, 3.5, 7.0, top);
        foreach (var s in new[] { -1.0, 1.0 })
        {
            Block(s < 0 ? -3.5 : 2.6, s < 0 ? -2.6 : 3.5, 6.2, 7.0);
            Block(s < 0 ? -3.5 : 3.1, s < 0 ? -3.1 : 3.5, 5.6, 6.2);
        }
        Box(at + z * (top + 0.2), axes, new DVec3(19.0, 1.2, 0.4), Color(0.5, 0.49, 0.47, Finish.Matte));
        Box(at + z * 8.5, axes, new DVec3(3.0, 0.9, 0.6), Color(0.15, 0.25, 0.45));
    }

    private static PartModel? _signalRed, _signalGreen, _pointMachine, _signalArm, _switchBlades, _lightRed, _lightGreen;

    /// <summary>
    /// Signal lumineux des lignes électrifiées (repère du signal : Y en haut, +Z face aux trains) : mât,
    /// cible noire à liseré blanc, trois feux sous visière (rouge en haut, jaune, vert en bas), coffret au pied.
    /// </summary>
    public static PartModel LightSignal(bool green)
    {
        ref var cached = ref green ? ref _lightGreen : ref _lightRed;
        if (cached is not null)
            return cached;
        var m = new PartModel { Material = Mat.Brushed };
        m.Box(new DVec3(0.0, 0.1, 0.0), Axes, new DVec3(0.5, 0.2, 0.5), Color(0.45, 0.45, 0.45, Finish.Matte));
        m.Strut(DVec3.Zero, new DVec3(0.0, 4.2, 0.0), 0.08, Color(0.6, 0.62, 0.64, Finish.Metal), segs: 10);
        m.Box(new DVec3(0.25, 0.55, 0.0), Axes, new DVec3(0.4, 0.9, 0.3), Color(0.5, 0.52, 0.5, Finish.Paint)); // coffret
        m.Material = Mat.Plain;
        m.Box(new DVec3(0.0, 3.6, 0.0), Axes, new DVec3(0.62, 1.5, 0.05), WhitePaint);
        m.Box(new DVec3(0.0, 3.6, 0.04), Axes, new DVec3(0.5, 1.38, 0.06), Black);
        var off = Color(0.1, 0.09, 0.09, Finish.Matte);
        (double Y, uint On)[] lamps = [(4.05, Color(1.0, 0.12, 0.08, Finish.Emissive)), (3.6, Color(1.0, 0.75, 0.1, Finish.Emissive)),
            (3.15, Color(0.15, 1.0, 0.35, Finish.Emissive))];
        for (var k = 0; k < 3; k++)
        {
            var lit = green ? k == 2 : k == 0;
            m.Lathe([(0.14, 0.0), (0.14, 0.03)], lit ? lamps[k].On : off, segs: 16, caps: true,
                rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ), offset: new DVec3(0.0, lamps[k].Y, 0.07));
            m.Box(new DVec3(0.0, lamps[k].Y + 0.17, 0.2), Axes, new DVec3(0.34, 0.03, 0.26), Black); // visière
        }
        return cached = m;
    }

    /// <summary>Pivot du bras du sémaphore dans le repère du signal (sous la cible des feux).</summary>
    public static readonly DVec3 SignalArmPivot = new(0.0, 2.55, 0.12);

    /// <summary>Bras de sémaphore (repère : pivot à l'origine, bras le long de +X, face +Z) : rouge à bande blanche.</summary>
    public static PartModel SignalArm()
    {
        if (_signalArm is not null)
            return _signalArm;
        var m = new PartModel { Material = Mat.Plain };
        m.Box(new DVec3(0.6, 0.0, 0.0), Axes, new DVec3(1.1, 0.2, 0.04), Color(0.8, 0.1, 0.08, Finish.Paint));
        m.Box(new DVec3(0.85, 0.0, 0.025), Axes, new DVec3(0.12, 0.2, 0.01), WhitePaint);
        m.Lathe([(0.08, 0.0), (0.08, 0.08)], DarkSteel, segs: 12, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ),
            offset: new DVec3(0.0, 0.0, -0.06));
        return _signalArm = m;
    }

    /// <summary>
    /// Aiguillage maglev (repère : pivot à l'origine, +Z vers la voie réglée, +Y en haut) : tronçon de goulotte
    /// mobile de 7 m en acier qui pivote d'une voie à l'autre (radier strié, flancs à bobines, bandes jaunes et
    /// noires aux bouts), et son vérin.
    /// </summary>
    public static PartModel SwitchBlades()
    {
        if (_switchBlades is not null)
            return _switchBlades;
        var m = new PartModel { Material = Mat.Brushed };
        var steel = Color(0.55, 0.57, 0.6, Finish.Metal);
        m.Box(new DVec3(0.0, -0.09, 3.5), Axes, new DVec3(TroughInner * 2.0 - 0.1, 0.06, 7.0), steel);
        for (var k = 0; k < 14; k++)
            m.Box(new DVec3(0.0, -0.055, 0.25 + k * 0.5), Axes, new DVec3(TroughInner * 2.0 - 0.3, 0.01, 0.05), DarkSteel);
        foreach (var x in new[] { -1.0, 1.0 })
        {
            m.Box(new DVec3(x * (TroughInner - 0.12), 0.2, 3.5), Axes, new DVec3(0.12, 0.6, 7.0), Color(0.16, 0.18, 0.22, Finish.Metal));
            m.Box(new DVec3(x * (TroughInner - 0.12), 0.51, 3.5), Axes, new DVec3(0.14, 0.02, 7.0), Color(1.0, 0.75, 0.1, Finish.Emissive));
        }
        m.Material = Mat.Plain;
        for (var k = 0; k < 6; k++)
            foreach (var z in new[] { 0.06, 6.94 })
                m.Box(new DVec3(-TroughInner + 0.3 + k * (TroughInner * 2.0 - 0.6) / 5.0, -0.05, z), Axes, new DVec3(0.25, 0.012, 0.1), k % 2 == 0 ? Yellow : Black);
        m.Material = Mat.Brushed;
        m.Lathe([(0.09, 0.0), (0.09, 1.6)], Steel, segs: 12, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitX), offset: new DVec3(TroughInner, -0.15, 1.2)); // vérin
        return _switchBlades = m;
    }

    /// <summary>
    /// Signal de canton (repère local : +Y en haut, +Z face aux trains qui arrivent) : mât,
    /// cible noire à deux feux, celui du haut rouge, celui du bas vert ; seul l'un est allumé.
    /// </summary>
    public static PartModel Signal(bool green)
    {
        ref var cached = ref green ? ref _signalGreen : ref _signalRed;
        if (cached is not null)
            return cached;
        var m = new PartModel { Material = Mat.Brushed };
        m.Box(new DVec3(0.0, 0.1, 0.0), Axes, new DVec3(0.5, 0.2, 0.5), Color(0.45, 0.45, 0.45, Finish.Matte));
        m.Strut(DVec3.Zero, new DVec3(0.0, 3.6, 0.0), 0.06, DarkSteel, segs: 8);
        m.Material = Mat.Plain;
        m.Box(new DVec3(0.0, 3.4, 0.05), Axes, new DVec3(0.45, 0.9, 0.12), Black);
        m.Box(new DVec3(0.0, 3.4, 0.0), Axes, new DVec3(0.6, 1.05, 0.04), WhitePaint); // cible à liseré blanc
        var off = Color(0.12, 0.1, 0.1, Finish.Matte);
        m.Lathe([(0.13, 0.0), (0.13, 0.03)], green ? off : Color(1.0, 0.12, 0.08, Finish.Emissive), segs: 16, caps: true,
            rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ), offset: new DVec3(0.0, 3.62, 0.11));
        m.Lathe([(0.13, 0.0), (0.13, 0.03)], green ? Color(0.15, 1.0, 0.35, Finish.Emissive) : off, segs: 16, caps: true,
            rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ), offset: new DVec3(0.0, 3.18, 0.11));
        return cached = m;
    }

    /// <summary>Armoire de commande d'aiguillage (blanche, bandeau et voyant cyans) posée à côté d'un aiguillage.</summary>
    public static PartModel PointMachine()
    {
        if (_pointMachine is not null)
            return _pointMachine;
        var m = new PartModel { Material = Mat.Panels };
        m.RoundedBox(new DVec3(0.0, 0.75, 0.0), Axes, new DVec3(0.7, 1.5, 1.1), 0.08, WhitePaint);
        m.Material = Mat.Plain;
        m.Box(new DVec3(-0.36, 1.2, 0.0), Axes, new DVec3(0.02, 0.06, 0.9), Color(0.25, 0.85, 1.0, Finish.Emissive));
        m.Box(new DVec3(-0.36, 0.8, 0.25), Axes, new DVec3(0.02, 0.4, 0.3), Color(0.12, 0.14, 0.18, Finish.Glass));
        m.Box(new DVec3(0.0, 1.52, 0.0), Axes, new DVec3(0.12, 0.05, 0.12), Color(1.0, 0.75, 0.1, Finish.Emissive));
        return _pointMachine = m;
    }
}
