using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Chemin de fer : gare (repère du VAB, +Y en haut), locomotive et wagons (repère du hangar :
/// +Y vers l'avant, +Z vers le haut ; essieux mobiles qui tournent avec la vitesse), tronçons de voie.
/// </summary>
public sealed partial class PartModel
{
    /// <summary>Écartement des rails (m) : les roues des wagons et les rails de la voie s'y alignent.</summary>
    public const double Gauge = 1.5;

    private static readonly uint Rail = Color(0.6, 0.6, 0.62, Finish.Metal);

    /// <summary>
    /// Gare d'après ses options (gare du jeu ou dessinée par le joueur ; repère du VAB, +Y en
    /// haut, quai le long de X, voie côté +Z) : dalle et bordure, butoirs, lampadaires, panneaux,
    /// abri (auvent ou halle en arc), bâtiment (guichet ou bâtiment voyageurs à horloge), stockage
    /// à l'arrière (silos à minerai, entrepôt à matériaux, citernes d'ergols).
    /// </summary>
    /// <summary>
    /// Rotonde du dépôt au-dessus de la voie (côté +Z du quai) : mur du fond, pignons ouverts en
    /// grandes portes, toit en sheds vitrés, pont roulant jaune, fosse de visite éclairée, enseigne.
    /// </summary>
    private void DepotShed(Part p)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var top = sy * 0.5;
        var ground = -sy * 0.5;
        var (z0, z1) = (-sz * 0.5, sz * 0.5 + 5.5); // du fond du quai au-delà de la voie
        const double height = 7.0;
        var brick = Color(0.55, 0.3, 0.22, Finish.Matte);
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
        Box(new DVec3(0.0, ground + height - 0.9, z1 + 0.45), Axes, new DVec3(6.0, 1.0, 0.1), Color(0.12, 0.25, 0.45));
        Box(new DVec3(0.0, ground + height - 0.9, z1 + 0.51), Axes, new DVec3(5.2, 0.12, 0.02), WhitePaint);
    }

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

        Material = Mat.Plain;
        Box(DVec3.Zero, Axes, new DVec3(sx, sy, sz), Color(0.55, 0.54, 0.5, Finish.Matte));
        Box(new DVec3(0.0, top + 0.004, sz * 0.5 - 0.2), Axes, new DVec3(sx * 0.98, 0.008, 0.2), Yellow); // bord du quai
        Material = Mat.Panels;
        Box(new DVec3(0.0, top - 0.03, -0.1), Axes, new DVec3(sx * 0.97, 0.06, sz * 0.86), Color(0.45, 0.46, 0.48, Finish.Matte));

        // Butoirs, lampadaires le long de la bordure, panneaux de gare aux deux bouts.
        foreach (var x in new[] { -1.0, 1.0 })
        {
            Box(new DVec3(x * (sx * 0.5 - 0.2), top + 0.4, sz * 0.5 - 0.7), Axes, new DVec3(0.3, 0.8, 1.0), Color(0.8, 0.15, 0.1));
            Box(new DVec3(x * (sx * 0.5 - 0.2), top + 0.85, sz * 0.5 - 0.7), Axes, new DVec3(0.32, 0.1, 1.02), WhitePaint);
            Material = Mat.Brushed;
            foreach (var px in new[] { -0.6, 0.6 })
                Strut(new DVec3(x * sx * 0.42 + px, top, -sz * 0.35), new DVec3(x * sx * 0.42 + px, top + 2.6, -sz * 0.35), 0.04, DarkSteel);
            Material = Mat.Plain;
            Box(new DVec3(x * sx * 0.42, top + 2.4, -sz * 0.35), Axes, new DVec3(1.6, 0.45, 0.06), Color(0.15, 0.3, 0.6));
            Box(new DVec3(x * sx * 0.42, top + 2.4, -sz * 0.35 + 0.035), Axes, new DVec3(1.3, 0.07, 0.01), WhitePaint);
            Box(new DVec3(x * sx * 0.42, top + 2.4, -sz * 0.35 - 0.035), Axes, new DVec3(1.3, 0.07, 0.01), WhitePaint);
        }
        var lamp = Color(1.0, 0.95, 0.8, Finish.Emissive);
        var lamps = Math.Max(2, (int)(sx / 8.0));
        for (var k = 0; k < lamps; k++)
        {
            var x = -sx * 0.42 + sx * 0.84 * k / (lamps - 1);
            Material = Mat.Brushed;
            Strut(new DVec3(x, top, sz * 0.5 - 0.5), new DVec3(x, top + 3.4, sz * 0.5 - 0.5), 0.045, DarkSteel);
            Box(new DVec3(x, top + 3.4, sz * 0.5 - 0.65), Axes, new DVec3(0.25, 0.08, 0.4), DarkSteel);
            Material = Mat.Plain;
            Box(new DVec3(x, top + 3.35, sz * 0.5 - 0.65), Axes, new DVec3(0.2, 0.01, 0.32), lamp);
        }

        // Abri.
        if (shelter == 1)
        {
            Material = Mat.Brushed;
            var posts = Math.Max(2, (int)(sx * 0.6 / 4.0) + 1);
            for (var k = 0; k < posts; k++)
            {
                var x = -sx * 0.3 + sx * 0.6 * k / (posts - 1);
                Strut(new DVec3(x, top, -sz * 0.2), new DVec3(x, top + 2.75, -sz * 0.2), 0.07, DarkSteel);
            }
            Material = Mat.Panels;
            var roof = DQuat.FromAxisAngle(DVec3.UnitX, 0.12);
            Box(new DVec3(0.0, top + 2.85, -sz * 0.05), (DVec3.UnitX, roof.Rotate(DVec3.UnitY), roof.Rotate(DVec3.UnitZ)),
                new DVec3(sx * 0.66, 0.08, sz * 0.75), body);
            foreach (var x in new[] { -sx * 0.15, sx * 0.15 })
                Box(new DVec3(x, top + 0.25, -sz * 0.32), Axes, new DVec3(2.0, 0.06, 0.45), Color(0.6, 0.4, 0.25));
        }
        else if (shelter == 2)
        {
            // Halle : voûte en demi-cylindre le long du quai, fermes métalliques, piliers.
            var r = sz * 0.62;
            var axis = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
            var center = new DVec3(0.0, top + 3.2, 0.0);
            Material = Mat.Panels;
            Lathe([(r, -sx * 0.48), (r, sx * 0.48)], body, segs: 24, rotation: axis, offset: center, start: Math.PI * 0.5, sweep: Math.PI);
            Lathe([(r * 0.99, -sx * 0.48), (r * 0.99, sx * 0.48)], Color(0.35, 0.35, 0.37), segs: 24, rotation: axis, offset: center,
                start: Math.PI * 0.5, sweep: Math.PI, inward: true);
            Material = Mat.Brushed;
            var ribs = Math.Max(2, (int)(sx / 5.0));
            for (var k = 0; k <= ribs; k++)
            {
                var x = -sx * 0.48 + sx * 0.96 * k / ribs;
                Lathe([(r * 1.02, x - 0.1), (r * 1.02, x + 0.1)], DarkSteel, segs: 24, rotation: axis, offset: center,
                    start: Math.PI * 0.5, sweep: Math.PI);
                foreach (var z in new[] { -r, r })
                    Strut(new DVec3(x, top, z * 0.98), new DVec3(x, center.Y, z * 0.98), 0.1, DarkSteel, segs: 8);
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
            var tower = at + new DVec3(length * 0.5 - 1.6, 2.0, 0.0);
            Material = Mat.Panels;
            Box(tower, Axes, new DVec3(2.6, height + 4.0, 2.6), body);
            Material = Mat.Plain;
            Box(tower + new DVec3(0.0, (height + 4.0) * 0.5 + 0.6, 0.0), Axes, new DVec3(3.0, 1.2, 3.0), DarkSteel);
            foreach (var z in new[] { -1.0, 1.0 })
            {
                var face = tower + new DVec3(0.0, height * 0.5 + 1.0, z * 1.31);
                var toward = DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ * z);
                Lathe([(0.9, 0.0), (0.9, 0.02)], WhitePaint, segs: 24, caps: true, rotation: toward, offset: face);
                Box(face + new DVec3(0.0, 0.3, z * 0.03), Axes, new DVec3(0.06, 0.6, 0.02), Black);   // grande aiguille
                Box(face + new DVec3(0.2, 0.0, z * 0.03), Axes, new DVec3(0.4, 0.06, 0.02), Black);   // petite aiguille
            }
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

    /// <summary>
    /// Locomotive : châssis et bogies, capot à grilles, cabine avant vitrée, phares, bande,
    /// mains courantes, attelages.
    /// </summary>
    private void Locomotive(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var deck = RailCar(p);
        var height = sz * 0.5 - deck;
        Material = Mat.Panels;
        // Capot (arrière) et cabine (avant, plus haute).
        Box(new DVec3(0.0, -sy * 0.12, deck + height * 0.4), Axes, new DVec3(sx * 0.8, sy * 0.66, height * 0.8), body);
        RoundedBox(new DVec3(0.0, sy * 0.33, deck + height * 0.5), Axes, new DVec3(sx * 0.95, sy * 0.3, height), 0.15, body);
        Material = Mat.Brushed;
        for (var k = 0; k < 6; k++)
            foreach (var x in new[] { -1.0, 1.0 })
                Box(new DVec3(x * sx * 0.401, -sy * 0.38 + k * sy * 0.09, deck + height * 0.45), Axes, new DVec3(0.01, sy * 0.06, height * 0.45), DarkSteel);
        Material = Mat.Plain;
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * sx * 0.476, sy * 0.33, deck + height * 0.2), Axes, new DVec3(0.01, sy * 0.3, 0.12), WhitePaint);

        // Vitrage de la cabine.
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        var tint = Color(0.16, 0.2, 0.26, Finish.Glass);
        glass.Box(new DVec3(0.0, sy * 0.481, deck + height * 0.72), Axes, new DVec3(sx * 0.8, 0.01, height * 0.32), tint);
        foreach (var x in new[] { -1.0, 1.0 })
            glass.Box(new DVec3(x * sx * 0.476, sy * 0.36, deck + height * 0.72), Axes, new DVec3(0.01, sy * 0.18, height * 0.3), tint);

        // Phares et feux, antenne, mains courantes.
        var white = Color(1.0, 0.97, 0.88, Finish.Emissive);
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * sx * 0.3, sy * 0.481, deck + height * 0.3), Axes, new DVec3(0.22, 0.02, 0.14), white);
        Box(new DVec3(0.0, sy * 0.481, deck + height * 0.95), Axes, new DVec3(0.25, 0.02, 0.1), white);
        foreach (var x in new[] { -1.0, 1.0 })
            Box(new DVec3(x * sx * 0.35, -sy * 0.451, deck + height * 0.3), Axes, new DVec3(0.14, 0.02, 0.1), Color(1.0, 0.12, 0.08, Finish.Emissive));
        Material = Mat.Brushed;
        Strut(new DVec3(sx * 0.2, sy * 0.3, deck + height), new DVec3(sx * 0.2, sy * 0.3, deck + height + 0.6), 0.012, Steel);
        foreach (var x in new[] { -1.0, 1.0 })
            Strut(new DVec3(x * sx * 0.44, -sy * 0.42, deck + 0.4), new DVec3(x * sx * 0.44, sy * 0.15, deck + 0.4), 0.02, Yellow);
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
            // Voiture : caisse arrondie, rangée de fenêtres éclairées, portes, soufflets.
            Material = Mat.Panels;
            RoundedBox(new DVec3(0.0, 0.0, deck + height * 0.5), Axes, new DVec3(sx * 0.95, sy * 0.96, height), 0.2, body);
            Material = Mat.Plain;
            var light = Color(1.0, 0.85, 0.55, Finish.Emissive);
            foreach (var x in new[] { -1.0, 1.0 })
            {
                for (var k = 0; k < 6; k++)
                    Box(new DVec3(x * sx * 0.476, -sy * 0.32 + k * sy * 0.128, deck + height * 0.62), Axes, new DVec3(0.01, sy * 0.08, height * 0.28), light);
                foreach (var y in new[] { -0.44, 0.44 })
                    Box(new DVec3(x * sx * 0.476, y * sy, deck + height * 0.45), Axes, new DVec3(0.012, sy * 0.06, height * 0.75), DarkSteel);
                Box(new DVec3(x * sx * 0.477, 0.0, deck + height * 0.25), Axes, new DVec3(0.01, sy * 0.9, 0.1), Color(0.92, 0.45, 0.12));
            }
            foreach (var y in new[] { -1.0, 1.0 })
                Box(new DVec3(0.0, y * sy * 0.49, deck + height * 0.45), Axes, new DVec3(sx * 0.5, 0.06, height * 0.8), Black);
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

    private static readonly Dictionary<(string Part, int Level), PartModel> Cargos = [];

    /// <summary>
    /// Chargement visible d'un wagon (repère de la pièce) au niveau <paramref name="level"/> (1 … 8) :
    /// trois tas de minerai qui montent dans la trémie, ou des plaques empilées puis une caisse sur
    /// le wagon plat. Rien pour les citernes et les voitures.
    /// </summary>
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
    /// Bas commun aux voitures de chemin de fer : châssis, tampons et attelages, deux bogies à
    /// deux essieux (pièces mobiles qui tournent avec la vitesse). Renvoie la hauteur du plancher.
    /// </summary>
    private double RailCar(Part p)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var bottom = -sz * 0.5;
        const double wheel = 0.42;
        var deck = bottom + wheel * 2.0 + 0.25;
        Material = Mat.Brushed;
        Box(new DVec3(0.0, 0.0, deck - 0.12), Axes, new DVec3(sx * 0.9, sy * 0.98, 0.24), DarkSteel);
        foreach (var y in new[] { -1.0, 1.0 })
        {
            foreach (var x in new[] { -0.32, 0.32 })
                Strut(new DVec3(x * sx, y * sy * 0.49, deck - 0.12), new DVec3(x * sx, y * (sy * 0.49 + 0.15), deck - 0.12), 0.09, Steel, segs: 12);
            Box(new DVec3(0.0, y * (sy * 0.49 + 0.1), deck - 0.2), Axes, new DVec3(0.25, 0.2, 0.15), Black);
        }
        foreach (var y in new[] { -0.32, 0.32 })
        {
            var bogie = new DVec3(0.0, y * sy, bottom + wheel);
            Box(bogie + DVec3.UnitZ * 0.05, Axes, new DVec3(Gauge + 0.35, 2.6, 0.25), DarkSteel);
            foreach (var x in new[] { -1.0, 1.0 })
                Box(bogie + new DVec3(x * (Gauge * 0.5 + 0.15), 0.0, 0.0), Axes, new DVec3(0.08, 2.4, 0.35), Color(0.3, 0.3, 0.32, Finish.Metal));
            foreach (var a in new[] { -0.8, 0.8 })
            {
                var axle = bogie + DVec3.UnitY * a;
                AddMoving(axle, DVec3.UnitX, 1.0 / wheel, 0.0, DVec3.Zero, m =>
                {
                    var side = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
                    m.Lathe([(0.06, -Gauge * 0.5), (0.06, Gauge * 0.5)], Steel, segs: 10, rotation: side, offset: axle);
                    foreach (var x in new[] { -1.0, 1.0 })
                    {
                        var at = axle + DVec3.UnitX * (x * Gauge * 0.5);
                        m.Lathe([(wheel * 1.08, -0.04), (wheel * 1.08, 0.0), (wheel, 0.02), (wheel, 0.1)], Color(0.35, 0.35, 0.37, Finish.Metal),
                            segs: 20, caps: true, rotation: side, offset: at - DVec3.UnitX * (x * 0.05));
                        m.Box(at + new DVec3(x * 0.06, 0.0, wheel * 0.6), Axes, new DVec3(0.02, 0.08, 0.18), Yellow); // repère : la roue tourne
                    }
                });
            }
        }
        return deck;
    }

    /// <summary>
    /// Tronçon de voie (repère local, relatif à son premier point) : ballast, traverses tous les
    /// 0,65 m, deux rails. <paramref name="points"/> : dessus des rails le long de l'axe ;
    /// <paramref name="ups"/> : verticales locales.
    /// </summary>
    /// <summary>
    /// Tronçon de voie : ballast, traverses et rails le long des points (dessus des rails). <paramref name="clearance"/> :
    /// vide sous le ballast à chaque point (voie nivelée) : remblai jusqu'à <see cref="Game.BridgeClearance"/>, pont au-delà
    /// (tablier à garde-corps, piles tous les 20 m jusqu'au sol).
    /// </summary>
    public static PartModel TrackChunk(IReadOnlyList<DVec3> points, IReadOnlyList<DVec3> ups, IReadOnlyList<double>? clearance = null,
        double startRun = 0.0, bool electrified = false)
    {
        var nextMast = Math.Ceiling(startRun / 50.0) * 50.0 - startRun;
        var mastColor = Color(0.35, 0.37, 0.4, Finish.Paint);
        var m = new PartModel { Material = Mat.Plain };
        var ballast = Color(0.42, 0.4, 0.38, Finish.Matte);
        var sleeper = Color(0.38, 0.36, 0.34, Finish.Matte);
        var concrete = Color(0.6, 0.59, 0.56, Finish.Matte);
        var run = 0.0;
        var next = 0.0;
        // Piles aux abscisses multiples de 20 m (depuis le bout A de la voie : les tronçons se raccordent).
        var nextPier = Math.Ceiling(startRun / 20.0) * 20.0 - startRun;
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
                // Pont : tablier sous le ballast, garde-corps, piles jusqu'au sol (enfoncées de 1 m).
                m.Box(bottom - up * 0.6, axes, new DVec3(4.4, length + 0.02, 1.2), concrete);
                foreach (var x in new[] { -2.1, 2.1 })
                    m.Box(bottom + side * x + up * 0.45, axes, new DVec3(0.2, length + 0.02, 0.9), concrete);
                while (nextPier <= run + length)
                {
                    var f = (nextPier - run) / length;
                    var c = clearance![i] * (1.0 - f) + clearance[i + 1] * f;
                    var foot = a + along * (nextPier - run) - up * Game.RailTop;
                    m.Box(foot - up * (1.2 + (c - 1.2 + 1.0) * 0.5), axes, new DVec3(2.2, 1.4, c - 1.2 + 1.0), concrete);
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
            m.Box((a + b) * 0.5 - up * (Game.RailTop - 0.12), axes, new DVec3(3.4, length + 0.02, 0.24), ballast);
            if (electrified)
            {
                // Caténaire : fil de contact à 5,5 m, poteaux à console tous les 50 m.
                m.Material = Mat.Brushed;
                m.Box((a + b) * 0.5 + up * 5.5, axes, new DVec3(0.03, length + 0.02, 0.03), Rail);
                m.Box((a + b) * 0.5 + up * 6.6, axes, new DVec3(0.02, length + 0.02, 0.02), Rail);
                m.Material = Mat.Plain;
                while (nextMast <= run + length)
                {
                    var foot = a + along * (nextMast - run);
                    m.Box(foot + side * 2.9 + up * 3.1, axes, new DVec3(0.25, 0.25, 7.6), mastColor);
                    m.Box(foot + side * 1.45 + up * 6.7, axes, new DVec3(3.0, 0.12, 0.12), mastColor);
                    m.Box(foot + up * 6.05, axes, new DVec3(0.04, 0.04, 1.1), mastColor);
                    nextMast += 50.0;
                }
            }
            while (next <= run + length)
            {
                var at = a + along * (next - run);
                m.Box(at - up * (Game.RailTop - 0.3), axes, new DVec3(2.6, 0.24, 0.14), sleeper);
                next += 0.65;
            }
            m.Material = Mat.Brushed;
            foreach (var x in new[] { -0.5, 0.5 })
            {
                var offset = side * (x * Gauge) - up * 0.05;
                m.Box((a + b) * 0.5 + offset, axes, new DVec3(0.07, length + 0.01, 0.1), Rail);
            }
            run += length;
        }
        return m;
    }

    private static PartModel? _signalRed, _signalGreen, _pointMachine, _signalArm, _switchBlades;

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

    /// <summary>Lames d'aiguille (repère : talon à l'origine, +Z vers la voie réglée, +Y en haut) : deux rails de 7 m.</summary>
    public static PartModel SwitchBlades()
    {
        if (_switchBlades is not null)
            return _switchBlades;
        var m = new PartModel { Material = Mat.Brushed };
        foreach (var x in new[] { -0.5, 0.5 })
            m.Box(new DVec3(x * (Gauge - 0.12), 0.0, 3.5), Axes, new DVec3(0.06, 0.09, 7.0), Rail);
        m.Box(new DVec3(0.0, -0.02, 0.6), Axes, new DVec3(Gauge + 0.4, 0.05, 0.08), Steel); // tringle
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

    /// <summary>Moteur d'aiguille (boîtier jaune, tringle, voyant) posé à côté d'un aiguillage.</summary>
    public static PartModel PointMachine()
    {
        if (_pointMachine is not null)
            return _pointMachine;
        var m = new PartModel { Material = Mat.Panels };
        m.Box(new DVec3(0.0, 0.3, 0.0), Axes, new DVec3(0.6, 0.5, 1.0), Yellow);
        m.Material = Mat.Brushed;
        m.Box(new DVec3(-0.8, 0.12, 0.0), Axes, new DVec3(1.2, 0.06, 0.08), Steel);
        m.Box(new DVec3(0.0, 0.6, 0.0), Axes, new DVec3(0.12, 0.08, 0.12), Color(1.0, 0.75, 0.1, Finish.Emissive));
        return _pointMachine = m;
    }
}
