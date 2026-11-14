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

    /// <summary>Gare : quai sur dalle, abri sur poteaux, panneau, butoirs, lampadaires.</summary>
    private void Station(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var top = sy * 0.5;
        Material = Mat.Plain;
        Box(new DVec3(0.0, 0.0, 0.0), Axes, new DVec3(sx, sy, sz), Color(0.55, 0.54, 0.5, Finish.Matte));
        Box(new DVec3(0.0, top + 0.004, sz * 0.45), Axes, new DVec3(sx * 0.98, 0.008, 0.2), Yellow); // bord du quai
        Material = Mat.Panels;
        Box(new DVec3(0.0, top - 0.03, 0.0), Axes, new DVec3(sx * 0.96, 0.06, sz * 0.86), Color(0.45, 0.46, 0.48, Finish.Matte));

        // Abri : poteaux, toit incliné, banc.
        Material = Mat.Brushed;
        foreach (var x in new[] { -0.35, 0.0, 0.35 })
            Strut(new DVec3(x * sx, top, -sz * 0.3), new DVec3(x * sx, top + 2.6, -sz * 0.3), 0.06, DarkSteel);
        Material = Mat.Panels;
        var roof = DQuat.FromAxisAngle(DVec3.UnitX, 0.12);
        Box(new DVec3(0.0, top + 2.7, -sz * 0.1), (DVec3.UnitX, roof.Rotate(DVec3.UnitY), roof.Rotate(DVec3.UnitZ)), new DVec3(sx * 0.8, 0.08, sz * 0.7), body);
        Box(new DVec3(0.0, top + 0.25, -sz * 0.36), Axes, new DVec3(sx * 0.4, 0.06, 0.4), Color(0.6, 0.4, 0.25));

        // Panneau de gare et lampadaires.
        Material = Mat.Plain;
        Box(new DVec3(0.0, top + 2.2, -sz * 0.3 + 0.05), Axes, new DVec3(1.6, 0.4, 0.04), Color(0.15, 0.3, 0.6));
        Box(new DVec3(0.0, top + 2.2, -sz * 0.3 + 0.075), Axes, new DVec3(1.4, 0.06, 0.01), WhitePaint);
        var lamp = Color(1.0, 0.95, 0.8, Finish.Emissive);
        foreach (var x in new[] { -0.45, 0.45 })
        {
            Strut(new DVec3(x * sx, top, sz * 0.3), new DVec3(x * sx, top + 3.2, sz * 0.3), 0.04, DarkSteel);
            Box(new DVec3(x * sx, top + 3.2, sz * 0.3), Axes, new DVec3(0.3, 0.08, 0.2), DarkSteel);
            Box(new DVec3(x * sx, top + 3.15, sz * 0.3), Axes, new DVec3(0.24, 0.01, 0.14), lamp);
        }
        // Butoirs rouges aux deux bouts.
        foreach (var x in new[] { -1.0, 1.0 })
        {
            Box(new DVec3(x * sx * 0.47, top + 0.4, sz * 0.25), Axes, new DVec3(0.3, 0.8, 1.2), Color(0.8, 0.15, 0.1));
            Box(new DVec3(x * sx * 0.47, top + 0.85, sz * 0.25), Axes, new DVec3(0.32, 0.1, 1.22), WhitePaint);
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
            Material = Mat.Plain;
            var heap = DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ);
            foreach (var y in new[] { -0.28, 0.0, 0.28 })
                Lathe([(sx * 0.42, 0.0), (sx * 0.3, height * 0.4), (sx * 0.12, height * 0.75), (0.0, height * 0.85)], Color(0.45, 0.4, 0.36, Finish.Matte),
                    segs: 12, smooth: true, rotation: heap, offset: new DVec3(0.0, y * sy, deck + 0.1));
            return;
        }
        // Wagon plat : plancher, ranchers, piles de plaques et caisses.
        Material = Mat.Brushed;
        Box(new DVec3(0.0, 0.0, deck + 0.06), Axes, new DVec3(sx * 0.95, sy * 0.96, 0.12), body);
        for (var k = 0; k < 5; k++)
            foreach (var x in new[] { -1.0, 1.0 })
                Strut(new DVec3(x * sx * 0.46, -sy * 0.4 + k * sy * 0.2, deck + 0.1), new DVec3(x * sx * 0.46, -sy * 0.4 + k * sy * 0.2, deck + height * 0.7), 0.03, DarkSteel);
        Material = Mat.Panels;
        for (var i = 0; i < 6; i++)
            Box(new DVec3(0.0, -sy * 0.2, deck + 0.15 + i * 0.09), Axes, new DVec3(sx * 0.8, sy * 0.4, 0.08), i % 2 == 0 ? Color(0.55, 0.62, 0.7, Finish.Metal) : Color(0.45, 0.52, 0.6, Finish.Metal));
        Box(new DVec3(0.0, sy * 0.25, deck + 0.12 + height * 0.25), Axes, new DVec3(sx * 0.7, sy * 0.3, height * 0.5), Color(0.85, 0.5, 0.15));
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
    public static PartModel TrackChunk(IReadOnlyList<DVec3> points, IReadOnlyList<DVec3> ups)
    {
        var m = new PartModel { Material = Mat.Plain };
        var ballast = Color(0.42, 0.4, 0.38, Finish.Matte);
        var sleeper = Color(0.38, 0.36, 0.34, Finish.Matte);
        var run = 0.0;
        var next = 0.0;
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
            m.Box((a + b) * 0.5 - up * (Game.RailTop - 0.12), axes, new DVec3(3.4, length + 0.02, 0.24), ballast);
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
}
