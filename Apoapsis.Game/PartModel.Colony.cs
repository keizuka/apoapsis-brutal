using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Pièces de colonie (motif « pattern » du JSON) : module d'habitation, chantier,
/// serre, fonderie, raffinerie, usine eau / oxygène, conteneurs, foreuse, soutes,
/// berceau orbital et aire de lancement ; poutres en treillis ; pièces de rover
/// (PartModel.Rover.cs).
/// </summary>
public sealed partial class PartModel
{
    private static readonly uint Yellow = Color(0.95, 0.75, 0.1);
    private static readonly uint Black = Color(0.08, 0.08, 0.09, Finish.Matte);
    private static readonly uint Steel = Color(0.46, 0.47, 0.5, Finish.Metal);
    private static readonly uint DarkSteel = Color(0.22, 0.23, 0.25, Finish.Metal);
    private static readonly uint Copper = Color(0.72, 0.45, 0.25, Finish.Metal);
    private static readonly uint WhitePaint = Color(0.88, 0.88, 0.86);

    /// <summary>Modèle d'une pièce de colonie ou de rover selon son motif ; faux si le motif n'en est pas un.</summary>
    private bool Colony(Part p, uint body, uint accent)
    {
        var keep = Material;
        switch (p.Pattern)
        {
            case "habitat": Habitat(p, body); break;
            case "chantier": Shipyard(p, body); break;
            case "serre": Greenhouse(p); break;
            case "fonderie": Foundry(p, body); break;
            case "raffinerie": Refinery(p, body); break;
            case "usine_vie": LifeFactory(p, body); break;
            case "conteneur": Container(p, body, accent); break;
            case "foreuse": Drill(p, body); break;
            case "soute": CargoPod(p, body, accent); break;
            case "berceau": Cradle(p, body); break;
            case "aire": LaunchSlab(p); break;
            case "treillis": Truss(p, body); break;
            case "fusion": FusionReactor(p, body); break;
            case "catapulte": MassDriver(p, body); break;
            case "capsules": ReentryRack(p, body); break;
            case "accumulateur": Accumulator(p, body); break;
            case "pile": FuelCell(p, body); break;
            case "electronique": ElectronicsPlant(p, body); break;
            case "atmospherique": AtmosphereProcessor(p, body); break;
            case "dome": Dome(p); break;
            case "abri": Shelter(p); break;
            case "ascenseur": ElevatorAnchor(p); break;
            case "atelier": Workshop(p, body); break;
            case "chassis": Chassis(p, body); break;
            case "cabine_rover": RoverCabin(p, body); break;
            case "boitier": ControlBox(p, body); break;
            case "rtg": Rtg(p, body); break;
            case "projecteur": Floodlight(p, body); break;
            case "benne": Bucket(p, body); break;
            case "plateau": Flatbed(p, body); break;
            case "grue": Crane(p, body); break;
            case "gare": Station(p, body); break;
            case "depot": Station(p, body); DepotShed(p); break;
            case "locomotive": MaglevMotrice(p, body); break; // motrice régionale : même ligne maglev, nez court
            case "wagon": Wagon(p, body); break;
            case "maglev_motrice": MaglevMotrice(p, body); break;
            case "maglev_voiture": Wagon(p, body); break;
            default: return false;
        }
        Material = keep;
        return true;
    }

    // ------------------------------------------------------------------ pièces

    /// <summary>
    /// Module d'habitation : coque pressurisée à épaules arrondies et tunnels d'accostage,
    /// hublots éclairés de l'intérieur, sas avec mains courantes, bande orange, radiateurs
    /// et antenne.
    /// </summary>
    private void Habitat(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var hull = r * 0.96;
        var tunnel = r * 0.62;

        Material = Mat.Brushed;
        Lathe([(tunnel, -h), (tunnel, -h + 0.12)], Steel, caps: true);
        Lathe([(tunnel, h - 0.12), (tunnel, h)], Steel, caps: true);
        Band(-h + 0.06, 0.1, tunnel * 1.06, DarkSteel);
        Band(h - 0.06, 0.1, tunnel * 1.06, DarkSteel);

        Material = Mat.Panels;
        var shoulder = new List<(double R, double Y)>();
        for (var i = 0; i <= 6; i++)
        {
            var a = i / 6.0 * Math.PI * 0.5;
            shoulder.Add((tunnel + (hull - tunnel) * Math.Sin(a), -h + 0.12 + 0.4 * (1.0 - Math.Cos(a))));
        }
        Lathe(shoulder, body, smooth: true);
        Lathe([(hull, -h + 0.52), (hull, h - 0.52)], body);
        Lathe([.. shoulder.Select(s => (s.R, -s.Y)).Reverse()], body, smooth: true);

        // Cerclages, bande orange de la colonie.
        Material = Mat.Brushed;
        Band(-h + 0.56, 0.05, hull * 1.008, Steel);
        Band(h - 0.56, 0.05, hull * 1.008, Steel);
        Material = Mat.Plain;
        Band(-0.62, 0.16, hull * 1.004, Color(0.92, 0.45, 0.12));

        // Hublots éclairés de l'intérieur, sas à l'avant (−Z) avec ses mains courantes.
        var light = Color(1.0, 0.82, 0.5, Finish.Emissive);
        foreach (var az in new[] { 60.0, 120.0, 180.0, 240.0, 300.0 })
            HullWindow(hull, az, 0.35, 0.26, 0.42, light);
        HullPlate(hull, 0.0, -0.05, 0.9, 1.35, 0.04, DarkSteel);
        HullPlate(hull + 0.04, 0.0, -0.05, 0.76, 1.2, 0.03, WhitePaint);
        HullPlate(hull + 0.07, 0.0, 0.3, 0.2, 0.2, 0.02, light);
        HullPlate(hull + 0.07, 0.0, -0.3, 0.3, 0.06, 0.04, DarkSteel);
        HullPlate(hull + 0.07, 26.0, 0.68, 0.06, 0.06, 0.04, Color(0.2, 1.0, 0.3, Finish.Emissive));
        foreach (var side in new[] { -1.0, 1.0 })
        {
            var a = side * 30.0 * Math.PI / 180.0;
            var outward = new DVec3(Math.Sin(a), 0.0, -Math.Cos(a));
            var (y0, y1) = (-0.75, 0.55);
            Strut(outward * (hull + 0.12) + DVec3.UnitY * y0, outward * (hull + 0.12) + DVec3.UnitY * y1, 0.022, Yellow);
            foreach (var y in new[] { y0 + 0.08, y1 - 0.08 })
                Strut(outward * hull + DVec3.UnitY * y, outward * (hull + 0.12) + DVec3.UnitY * y, 0.018, Yellow);
        }

        // Radiateurs sur les flancs, antenne fouet sur l'épaule.
        Material = Mat.Panels;
        foreach (var x in new[] { -1.0, 1.0 })
        {
            Box(new DVec3(x * (hull + 0.32), 0.15, 0.0), Axes, new DVec3(0.5, 1.5, 0.04), WhitePaint);
            Material = Mat.Brushed;
            Strut(new DVec3(x * hull, 0.6, 0.0), new DVec3(x * (hull + 0.1), 0.6, 0.0), 0.03, Steel);
            Strut(new DVec3(x * hull, -0.3, 0.0), new DVec3(x * (hull + 0.1), -0.3, 0.0), 0.03, Steel);
            Material = Mat.Panels;
        }
        Material = Mat.Brushed;
        var foot = new DVec3(-0.5, h - 0.2, 0.55);
        Strut(foot, foot + DVec3.UnitY * 0.7, 0.012, Steel);
        Box(foot, Axes, new DVec3(0.1, 0.06, 0.1), DarkSteel);
    }

    /// <summary>
    /// Chantier : deux plateaux bordés de bandes de danger, poutres en treillis jaunes,
    /// fût central, bras robotisé au poste de soudure, projecteurs et caisses d'outillage.
    /// </summary>
    private void Shipyard(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var deck = 0.14;
        var core = r * 0.42;

        Material = Mat.Brushed;
        Lathe([(core, -h), (core, h)], DarkSteel, segs: 8, caps: true);
        Lathe([(core, -h), (r, -h), (r, -h + deck), (core, -h + deck)], Steel);
        Lathe([(core, h - deck), (r, h - deck), (r, h), (core, h)], Steel);
        Material = Mat.Plain;
        HazardBand(-h + deck * 0.5, deck * 0.8, r * 1.004, 16);
        HazardBand(h - deck * 0.5, deck * 0.8, r * 1.004, 16);

        // Treillis : 8 montants, ceinture à mi-hauteur, croisillons sauf dans la baie de travail.
        Material = Mat.Brushed;
        var (bottom, top) = (-h + deck, h - deck);
        DVec3 Post(int k, double y)
        {
            var a = (k + 0.5) * Math.PI / 4.0;
            return new DVec3(Math.Cos(a) * r * 0.9, y, Math.Sin(a) * r * 0.9);
        }
        for (var k = 0; k < 8; k++)
        {
            Strut(Post(k, bottom), Post(k, top), 0.045, body, segs: 6);
            Strut(Post(k, 0.0), Post(k + 1, 0.0), 0.03, body, segs: 6);
            if (k is 5 or 6)
                continue; // baie de travail, côté −Z : ouverte
            Strut(Post(k, bottom), Post(k + 1, 0.0), 0.025, body, segs: 6);
            Strut(Post(k, 0.0), Post(k + 1, top), 0.025, body, segs: 6);
        }

        // Bras robotisé : épaule sur le fût, coude, poignet, outil de soudure allumé.
        var white = Color(0.9, 0.9, 0.88);
        var shoulder = new DVec3(0.0, bottom + 0.25, -core - 0.05);
        var elbow = new DVec3(0.35, 0.3, -0.6);
        var wrist = new DVec3(0.05, 0.45, -0.95);
        // Le bras balaie la baie de travail (rotation autour de l'épaule) quand le chantier sert.
        var tip = wrist + new DVec3(-0.05, -0.12, -0.1);
        AddMoving(shoulder, DVec3.UnitY, 0.0, 0.6, DVec3.Zero, m =>
        {
            m.Sphere(shoulder, 0.11, DarkSteel);
            m.Strut(shoulder, elbow, 0.06, white);
            m.Sphere(elbow, 0.08, DarkSteel);
            m.Strut(elbow, wrist, 0.05, white);
            m.Sphere(wrist, 0.06, DarkSteel);
            m.Strut(wrist, tip, 0.025, Steel);
            m.Sphere(tip, 0.035, Color(0.7, 0.85, 1.0, Finish.Emissive));
        }, period: 7.0);
        Box(shoulder + new DVec3(0, -0.15, 0), Axes, new DVec3(0.3, 0.12, 0.3), DarkSteel);

        // Projecteurs sous le plateau du haut, caisses d'outillage sur le plateau du bas.
        var lamp = Color(1.0, 0.95, 0.8, Finish.Emissive);
        foreach (var k in new[] { 0, 2, 4, 6 })
        {
            var at = Post(k, top - 0.08) * 0.94;
            Box(new DVec3(at.X, top - 0.06, at.Z), Axes, new DVec3(0.14, 0.08, 0.14), DarkSteel);
            Box(new DVec3(at.X, top - 0.105, at.Z), Axes, new DVec3(0.1, 0.01, 0.1), lamp);
        }
        Material = Mat.Panels;
        foreach (var (a, size) in new[] { (40.0, 0.32), (75.0, 0.26), (140.0, 0.36), (200.0, 0.28) })
        {
            var rad = a * Math.PI / 180.0;
            var c = new DVec3(Math.Cos(rad) * r * 0.68, bottom + size * 0.5, Math.Sin(rad) * r * 0.68);
            Box(c, (new DVec3(-Math.Sin(rad), 0, Math.Cos(rad)), DVec3.UnitY, new DVec3(Math.Cos(rad), 0, Math.Sin(rad))),
                new DVec3(size * 1.4, size, size), a < 100.0 ? Color(0.25, 0.4, 0.6) : Color(0.75, 0.3, 0.15));
        }
    }

    /// <summary>
    /// Serre : socle et couronne métalliques, paroi vitrée sur montants, trois étagères
    /// circulaires de plantes sous des rampes de lampes de culture roses.
    /// </summary>
    private void Greenhouse(Part p)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var ring = 0.32;

        Material = Mat.Brushed;
        Lathe([(r * 0.97, -h), (r, -h + 0.03), (r, -h + ring), (r * 0.95, -h + ring + 0.03)], Steel, caps: true);
        Lathe([(r * 0.95, h - ring - 0.03), (r, h - ring), (r, h - 0.03), (r * 0.97, h)], Steel, caps: true);
        Band(-h + ring * 0.5, 0.08, r * 1.01, DarkSteel);
        Band(h - ring * 0.5, 0.08, r * 1.01, DarkSteel);

        // Vitrage (passe transparente) et montants.
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        glass.Lathe([(r * 0.965, -h + ring), (r * 0.965, h - ring)], Color(0.32, 0.42, 0.42, Finish.Glass), segs: 48);
        for (var k = 0; k < 12; k++)
        {
            var a = k * Math.PI / 6.0;
            var at = new DVec3(Math.Cos(a), 0.0, Math.Sin(a)) * (r * 0.975);
            Box(at, (new DVec3(-Math.Sin(a), 0, Math.Cos(a)), DVec3.UnitY, new DVec3(Math.Cos(a), 0, Math.Sin(a))),
                new DVec3(0.06, p.Height - 2.0 * ring, 0.05), WhitePaint);
        }
        Band(0.0, 0.05, r * 0.98, WhitePaint);

        // Fût central (eau et nutriments), étagères, plantes, lampes de culture.
        var (floor, ceiling) = (-h + ring, h - ring);
        Lathe([(0.22, floor), (0.22, ceiling)], WhitePaint, segs: 16);
        foreach (var x in new[] { -1.0, 1.0 })
            Strut(new DVec3(x * 0.26, floor, 0.0), new DVec3(x * 0.26, ceiling, 0.0), 0.03, Color(0.3, 0.55, 0.85, Finish.Metal));
        var span = ceiling - floor;
        var tiers = new[] { floor + span * 0.08, floor + span * 0.4, floor + span * 0.72 };
        var grow = Color(1.0, 0.35, 0.8, Finish.Emissive);
        var greens = new[] { Color(0.25, 0.6, 0.2, Finish.Matte), Color(0.35, 0.68, 0.25, Finish.Matte), Color(0.2, 0.5, 0.25, Finish.Matte) };
        var outer = r * 0.82;
        Material = Mat.Plain;
        // Carrousel : étagères et plantes tournent lentement sous les lampes quand la serre produit.
        AddMoving(DVec3.Zero, DVec3.UnitY, 0.15, 0.0, DVec3.Zero, m =>
        {
            for (var t = 0; t < tiers.Length; t++)
            {
                var y = tiers[t];
                m.Lathe([(0.24, y), (outer, y), (outer, y + 0.08), (0.24, y + 0.08)], WhitePaint);
                foreach (var (rad, count) in new[] { (outer * 0.48, 10), (outer * 0.85, 18) })
                    for (var k = 0; k < count; k++)
                    {
                        var a = (k + 0.5 * t) * 2.0 * Math.PI / count;
                        var size = 0.11 + 0.03 * ((k * 7 + t * 3) % 4);
                        var y0 = y + 0.08;
                        m.Lathe([(size * 0.6, y0), (size, y0 + size * 0.6), (size * 0.75, y0 + size * 1.3), (0.0, y0 + size * 1.6)],
                            greens[(k + t) % 3], segs: 7, smooth: true, offset: new DVec3(Math.Cos(a) * rad, 0.0, Math.Sin(a) * rad));
                    }
            }
        });
        for (var t = 0; t < tiers.Length; t++)
        {
            var lampY = (t + 1 < tiers.Length ? tiers[t + 1] : ceiling) - 0.02;
            Disc(lampY, outer * 0.35, outer * 0.95, up: false, grow, segs: 36);
        }
    }

    /// <summary>
    /// Fonderie : four en bas (tôle noircie, fentes rougeoyantes), corps de l'usine,
    /// trémie de chargement sur le flanc, cheminée, radiateur et lingots à la sortie.
    /// </summary>
    private void Foundry(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var core = r * 0.72;
        EndCollars(p, 0.2);

        Material = Mat.Panels;
        Lathe([(core, -h + 0.2), (core, h - 0.2)], body);

        // Four : tambour sombre nervuré, fentes de coulée qui rougeoient.
        Material = Mat.Brushed;
        var soot = Color(0.28, 0.26, 0.25, Finish.Metal);
        var (f0, f1) = (-h + 0.2, 0.05);
        // Four rotatif : le tambour tourne lentement quand la fonderie produit.
        AddMoving(DVec3.Zero, DVec3.UnitY, 0.6, 0.0, DVec3.Zero, m =>
        {
            m.Lathe([(core, f0), (r * 0.9, f0 + 0.08), (r * 0.9, f1 - 0.08), (core, f1)], soot);
            for (var k = 0; k < 12; k++)
            {
                var a = k * Math.PI / 6.0;
                var outward = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
                m.Box(outward * (r * 0.91) + DVec3.UnitY * ((f0 + f1) * 0.5), (new DVec3(-Math.Sin(a), 0, Math.Cos(a)), DVec3.UnitY, outward),
                    new DVec3(0.05, f1 - f0 - 0.2, 0.04), DarkSteel);
            }
            var glow = Color(1.0, 0.42, 0.08, Finish.Emissive);
            foreach (var az in new[] { 15.0, 135.0, 255.0 })
                m.HullPlate(r * 0.9, az, (f0 + f1) * 0.5, 0.09, 0.55, 0.03, glow);
        });

        // Trémie de chargement (+X) sur ses jambes, goulotte vers le corps.
        var hopper = new DVec3(core + 0.25, 0.0, 0.0);
        Lathe([(0.1, 0.55), (0.36, 1.05), (0.36, 1.15)], Color(0.6, 0.5, 0.35, Finish.Metal), segs: 16, caps: true, offset: hopper);
        Strut(hopper + new DVec3(0, 0.55, 0), new DVec3(core - 0.05, 0.3, 0.0), 0.07, soot);
        Strut(hopper + new DVec3(0.25, 0.85, 0.2), new DVec3(core, 1.0, 0.25), 0.025, Steel);
        Strut(hopper + new DVec3(0.25, 0.85, -0.2), new DVec3(core, 1.0, -0.25), 0.025, Steel);

        // Cheminée bleuie par la chaleur, radiateur au dos, lingots à la sortie.
        var vent = new DVec3(Math.Cos(Math.PI * 1.25), 0.0, Math.Sin(Math.PI * 1.25)) * (core + 0.1);
        Strut(vent + DVec3.UnitY * f1, vent + DVec3.UnitY * (h - 0.25), 0.07, Color(0.35, 0.38, 0.5, Finish.Metal), segs: 10);
        Material = Mat.Panels;
        Box(new DVec3(-core - 0.3, 0.75, 0.0), Axes, new DVec3(0.5, 1.1, 0.04), WhitePaint);
        Material = Mat.Brushed;
        Strut(new DVec3(-core, 0.75, 0.0), new DVec3(-core - 0.06, 0.75, 0.0), 0.04, Steel);
        var chute = new DVec3(0.0, f0 + 0.15, core + 0.2);
        Box(chute, Axes, new DVec3(0.4, 0.06, 0.4), DarkSteel);
        for (var i = 0; i < 3; i++)
            Box(chute + new DVec3(-0.1 + 0.1 * i, 0.06, 0.0), Axes, new DVec3(0.08, 0.06, 0.3), Color(0.62, 0.66, 0.72, Finish.Metal));
    }

    /// <summary>
    /// Raffinerie ISRU : cadre ouvert entre deux plateaux, sphères d'oxygène et de
    /// méthane, empilement d'électrolyse, réacteur de Sabatier à serpentin, conduites
    /// et radiateurs.
    /// </summary>
    private void Refinery(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.16);
        FramePosts(p, 4, 0.16, body);

        Material = Mat.Plain;
        var lox = new DVec3(-0.38, 0.38, 0.18);
        var ch4 = new DVec3(0.38, -0.4, -0.15);
        Sphere(lox, 0.42, WhitePaint);
        Sphere(ch4, 0.4, Color(0.62, 0.7, 0.78));
        Band(lox.Y, 0.05, 0.425, Color(0.2, 0.45, 0.85), offset: new DVec3(lox.X, 0, lox.Z));
        Band(ch4.Y, 0.05, 0.405, Color(0.95, 0.6, 0.15), offset: new DVec3(ch4.X, 0, ch4.Z));
        Material = Mat.Brushed;
        Strut(lox, new DVec3(lox.X, h - 0.16, lox.Z), 0.05, Steel);
        Strut(ch4, new DVec3(ch4.X, -h + 0.16, ch4.Z), 0.05, Steel);

        // Électrolyseur : cellules alternées.
        var stack = new DVec3(0.4, 0.5, -0.25);
        for (var i = 0; i < 9; i++)
            Box(stack + DVec3.UnitY * (-0.32 + 0.08 * i), Axes, new DVec3(0.34, 0.06, 0.34),
                i % 2 == 0 ? Color(0.7, 0.2, 0.15, Finish.Matte) : Steel);
        Box(stack + DVec3.UnitY * 0.42, Axes, new DVec3(0.38, 0.06, 0.38), DarkSteel);
        Fan(stack + DVec3.UnitY * 0.49, 0.15, 14.0);

        // Réacteur de Sabatier et son serpentin de cuivre.
        var reactor = new DVec3(-0.42, -0.5, -0.2);
        Lathe([(0.16, -0.38), (0.18, -0.34), (0.18, 0.34), (0.16, 0.38)], Steel, segs: 16, caps: true, offset: reactor);
        for (var i = 0; i < 6; i++)
            Band(-0.25 + 0.1 * i, 0.03, 0.19, Copper, offset: reactor);

        // Conduites : électrolyseur → O2 et → réacteur, réacteur → CH4.
        Strut(stack + new DVec3(-0.17, 0.2, 0.0), lox + new DVec3(0.3, 0.0, -0.2), 0.03, Copper);
        Strut(stack + new DVec3(-0.1, -0.3, 0.05), reactor + new DVec3(0.15, 0.3, 0.0), 0.03, Copper);
        Strut(reactor + new DVec3(0.15, -0.2, 0.05), ch4 + new DVec3(-0.35, 0.0, 0.0), 0.03, Copper);

        Material = Mat.Panels;
        foreach (var z in new[] { -1.0, 1.0 })
            Box(new DVec3(0.0, 0.0, z * (r + 0.12)), Axes, new DVec3(0.7, h * 1.4, 0.04), WhitePaint);
        Material = Mat.Brushed;
        foreach (var z in new[] { -1.0, 1.0 })
            foreach (var y in new[] { -0.5, 0.5 })
                Strut(new DVec3(0.0, y, z * r * 0.9), new DVec3(0.0, y, z * (r + 0.12)), 0.025, Steel);
    }

    /// <summary>
    /// Usine eau et oxygène : fût de fonte de la glace (résistances), deux réservoirs
    /// d'eau bleus et un d'oxygène blanc à bande verte, empilement d'électrolyse,
    /// conduites bleues.
    /// </summary>
    private void LifeFactory(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.16);

        Material = Mat.Panels;
        Lathe([(0.34, -h + 0.16), (0.34, h - 0.16)], body, segs: 24);
        Material = Mat.Brushed;
        for (var i = 0; i < 5; i++)
            Band(-h + 0.4 + 0.09 * i, 0.04, 0.36, Color(0.85, 0.4, 0.15, Finish.Metal));

        var water = Color(0.22, 0.42, 0.75);
        var bottles = new[] { (30.0, water), (150.0, water), (270.0, WhitePaint) };
        var length = p.Height - 0.5;
        foreach (var (az, color) in bottles)
        {
            var a = az * Math.PI / 180.0;
            var at = new DVec3(Math.Cos(a), 0.0, Math.Sin(a)) * (r * 0.62);
            Material = Mat.Plain;
            Capsule(at, 0.26, length, color);
            if (color == WhitePaint)
                Band(0.3, 0.12, 0.265, Color(0.2, 0.6, 0.3), offset: at);
            Material = Mat.Brushed;
            foreach (var y in new[] { -0.6, 0.6 })
                Strut(at + DVec3.UnitY * y, at * (0.34 / (r * 0.62)) + DVec3.UnitY * y, 0.035, Color(0.3, 0.55, 0.85, Finish.Metal));
        }

        // Électrolyseur entre les deux réservoirs d'eau.
        var stack = new DVec3(0.0, 0.25, r * 0.62);
        for (var i = 0; i < 7; i++)
            Box(stack + DVec3.UnitY * (-0.3 + 0.09 * i), Axes, new DVec3(0.3, 0.07, 0.24),
                i % 2 == 0 ? Color(0.75, 0.75, 0.78, Finish.Metal) : Color(0.2, 0.4, 0.75, Finish.Matte));
        Box(stack + DVec3.UnitY * 0.36, Axes, new DVec3(0.34, 0.05, 0.28), DarkSteel);
        Fan(stack + DVec3.UnitY * 0.43, 0.13, 14.0);
        HullPlate(0.34, 180.0, 0.6, 0.08, 0.08, 0.03, Color(0.2, 1.0, 0.3, Finish.Emissive));
    }

    /// <summary>
    /// Conteneur : cadre à huit montants entre deux plateaux. Minerai brut : cuve en tôle
    /// ondulée et trappe ; matériaux : piles de plaques et de poutrelles sanglées.
    /// </summary>
    private void Container(Part p, uint body, uint accent)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.14);
        FramePosts(p, 8, 0.14, Steel);
        var (bottom, top) = (-h + 0.14, h - 0.14);

        if (p.Module<StorageModule>() is { Kind: "materiaux" })
        {
            Material = Mat.Brushed;
            var side = r * 1.12;
            var y = bottom;
            var sheets = new[] { Color(0.55, 0.62, 0.7, Finish.Metal), Color(0.45, 0.52, 0.6, Finish.Metal) };
            for (var i = 0; i < 8; i++, y += 0.07)
                Box(new DVec3(0, y + 0.035, 0), Axes, new DVec3(side, 0.06, side), sheets[i % 2]);
            for (var layer = 0; layer < 2; layer++, y += 0.16)
                for (var i = 0; i < 5; i++)
                {
                    var off = -side * 0.4 + side * 0.2 * i;
                    var c = new DVec3(layer == 0 ? off : 0.0, y + 0.08, layer == 0 ? 0.0 : off);
                    var axes = layer == 0 ? Axes : (DVec3.UnitZ, DVec3.UnitY, -DVec3.UnitX);
                    IBeam(c, axes, side, 0.15, Color(0.85, 0.42, 0.15));
                }
            for (var i = 0; y < top - 0.1; i++, y += 0.07)
                Box(new DVec3(0, y + 0.035, 0), Axes, new DVec3(side * 0.95, 0.06, side * 0.95), sheets[i % 2]);
            // Sangles.
            foreach (var x in new[] { -0.25, 0.25 })
                foreach (var z in new[] { -1.0, 1.0 })
                {
                    Box(new DVec3(x, (bottom + y) * 0.5, z * side * 0.5), Axes, new DVec3(0.06, y - bottom, 0.015), Black);
                    Box(new DVec3(z * side * 0.5, (bottom + y) * 0.5, x), Axes, new DVec3(0.015, y - bottom, 0.06), Black);
                }
        }
        else
        {
            // Cuve en tôle ondulée, trappe de remplissage, goulotte de vidange.
            Material = Mat.Brushed;
            var drum = new List<(double R, double Y)>();
            var n = (int)((top - bottom) / 0.05);
            for (var i = 0; i <= n; i++)
                drum.Add((r * (i % 2 == 0 ? 0.8 : 0.83), bottom + (top - bottom) * i / n));
            Lathe(drum, body, smooth: true);
            HullPlate(r * 0.83, 0.0, 0.35, 0.5, 0.5, 0.04, DarkSteel);
            HullPlate(r * 0.83 + 0.04, 0.0, 0.35, 0.36, 0.36, 0.02, accent);
            HullPlate(r * 0.83, 180.0, bottom + 0.3, 0.3, 0.3, 0.12, DarkSteel);
        }

        Material = Mat.Plain;
        HullPlate(r * 0.93, 90.0, 0.0, 0.22, 0.6, 0.02, Yellow);
    }

    /// <summary>
    /// Foreuse (radiale, +X vers l'extérieur) : platine de fixation et bras, mât en treillis
    /// à trois rails, moteur de forage, tarière hélicoïdale et trépan à dents.
    /// </summary>
    private void Drill(Part p, uint body)
    {
        var hx = p.SizeX * 0.5;
        var hy = p.SizeY * 0.5;
        Material = Mat.Brushed;
        Box(new DVec3(-hx + 0.03, 0.3, 0.0), Axes, new DVec3(0.06, 1.3, 0.6), DarkSteel);

        // Mât : trois rails, entretoises et diagonales.
        var (m0, m1) = (-hy + 0.55, hy - 0.05);
        var rails = new[] { new DVec3(-0.05, 0, -0.2), new DVec3(-0.05, 0, 0.2), new DVec3(0.3, 0, 0.0) };
        foreach (var rail in rails)
            Strut(rail + DVec3.UnitY * m0, rail + DVec3.UnitY * m1, 0.03, body, segs: 6);
        var bays = 5;
        for (var i = 0; i < bays; i++)
        {
            var (y0, y1) = (m0 + (m1 - m0) * i / bays, m0 + (m1 - m0) * (i + 1) / bays);
            for (var k = 0; k < 3; k++)
            {
                var (a, b) = (rails[k], rails[(k + 1) % 3]);
                Strut(a + DVec3.UnitY * y1, b + DVec3.UnitY * y1, 0.015, body, segs: 5);
                Strut(a + DVec3.UnitY * y0, b + DVec3.UnitY * y1, 0.012, body, segs: 5);
            }
        }
        foreach (var y in new[] { 0.8, -0.2 })
            foreach (var z in new[] { -0.2, 0.2 })
                Strut(new DVec3(-hx + 0.06, y, z * 1.2), new DVec3(-0.05, y, z), 0.025, Steel);
        Box(new DVec3(0.1, m1 + 0.03, 0.0), Axes, new DVec3(0.5, 0.06, 0.5), DarkSteel);

        // Moteur de forage sur son chariot : il descend de 35 cm quand la foreuse travaille ;
        // la tige du vérin reste fixée en tête de mât et rentre dans le moteur.
        var axis = new DVec3(0.12, 0.0, 0.0);
        var motor = axis + DVec3.UnitY * 0.55;
        var descent = new DVec3(0.0, -0.35, 0.0);
        Strut(new DVec3(axis.X, motor.Y, 0.0), new DVec3(axis.X, m1, 0.0), 0.04, Steel);
        AddMoving(motor, DVec3.UnitY, 0.0, 0.0, descent, m =>
        {
            m.RoundedBox(motor, Axes, new DVec3(0.34, 0.42, 0.34), 0.05, Color(0.9, 0.6, 0.12));
            m.Box(motor + DVec3.UnitY * 0.23, Axes, new DVec3(0.28, 0.05, 0.28), DarkSteel);
            m.Box(motor + new DVec3(0.172, 0.12, 0.0), Axes, new DVec3(0.01, 0.05, 0.05), Color(0.2, 1.0, 0.3, Finish.Emissive));
            m.Strut(motor + new DVec3(0.0, 0.25, 0.0), motor + new DVec3(0.0, 0.5, 0.0), 0.06, DarkSteel);
        });

        // Tarière (tourne et descend avec le moteur) : arbre, spires (cônes empilés), trépan et ses dents.
        var (s0, s1) = (-hy + 0.2, motor.Y - 0.21);
        AddMoving(axis, DVec3.UnitY, 9.0, 0.0, descent, m =>
        {
            m.Strut(axis + DVec3.UnitY * s0, axis + DVec3.UnitY * s1, 0.045, Steel, segs: 10);
            for (var y = s0 + 0.05; y < s1 - 0.25; y += 0.12)
                m.Lathe([(0.045, y), (0.15, y + 0.05), (0.13, y + 0.07), (0.045, y + 0.11)], Color(0.5, 0.5, 0.52, Finish.Matte), segs: 14, offset: axis);
            m.Lathe([(0.15, s0 + 0.04), (0.16, s0), (0.06, -hy + 0.02), (0.0, -hy)], DarkSteel, segs: 14, offset: axis);
            for (var k = 0; k < 4; k++)
            {
                var a = k * Math.PI * 0.5;
                m.Box(axis + new DVec3(Math.Cos(a) * 0.12, s0 - 0.04, Math.Sin(a) * 0.12), Axes, new DVec3(0.05, 0.08, 0.05), Color(0.75, 0.75, 0.8, Finish.Metal));
            }
            // Repère peint sur l'arbre : la rotation se voit même de loin.
            m.Box(axis + new DVec3(0.047, (s0 + s1) * 0.5 + 0.3, 0.0), Axes, new DVec3(0.01, 0.25, 0.03), Yellow);
        });
        Lathe([(0.12, m0 - 0.06), (0.12, m0 + 0.06)], DarkSteel, segs: 14, caps: true, offset: axis);
    }

    /// <summary>
    /// Soute radiale (+X vers l'extérieur) : caisson arrondi, nervures, porte avec
    /// verrous, bande de couleur et prise de transfert au sommet.
    /// </summary>
    private void CargoPod(Part p, uint body, uint accent)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Panels;
        var pod = new DVec3(sx * 0.07, 0.0, 0.0);
        RoundedBox(pod, Axes, new DVec3(sx * 0.86, sy * 0.95, sz * 0.94), 0.12, body);
        Material = Mat.Brushed;
        Box(new DVec3(-sx * 0.5 + 0.03, 0.0, 0.0), Axes, new DVec3(0.06, sy * 0.6, sz * 0.5), DarkSteel);
        foreach (var y in new[] { -0.8, -0.3, 0.3, 0.8 })
            RoundedBox(pod + DVec3.UnitY * (y * sy * 0.5), Axes, new DVec3(sx * 0.88, 0.06, sz * 0.96), 0.03, DarkSteel);

        // Porte : cadre, poignée, verrous jaunes.
        var face = pod.X + sx * 0.43;
        var (dh, dw) = (sy * 0.45, sz * 0.6);
        foreach (var (c, s) in new[]
                 {
                     (new DVec3(face, dh * 0.5, 0.0), new DVec3(0.03, 0.04, dw)),
                     (new DVec3(face, -dh * 0.5, 0.0), new DVec3(0.03, 0.04, dw)),
                     (new DVec3(face, 0.0, dw * 0.5), new DVec3(0.03, dh, 0.04)),
                     (new DVec3(face, 0.0, -dw * 0.5), new DVec3(0.03, dh, 0.04)),
                 })
            Box(c, Axes, s, DarkSteel);
        Box(new DVec3(face + 0.02, 0.0, dw * 0.3), Axes, new DVec3(0.04, 0.22, 0.04), Steel);
        foreach (var y in new[] { -dh * 0.35, dh * 0.35 })
            Box(new DVec3(face + 0.01, y, -dw * 0.5 - 0.04), Axes, new DVec3(0.04, 0.08, 0.06), Yellow);
        Material = Mat.Plain;
        Box(new DVec3(face, sy * 0.33, 0.0), Axes, new DVec3(0.02, 0.12, sz * 0.8), accent);
        Material = Mat.Brushed;
        Lathe([(0.09, sy * 0.47), (0.09, sy * 0.52), (0.06, sy * 0.52)], Steel, segs: 14, caps: true, offset: new DVec3(pod.X, 0, 0));
    }

    /// <summary>
    /// Berceau orbital : moyeu, couronne reliée par quatre rayons, bras de serrage jaunes
    /// qui tiennent le vaisseau en construction, feux verts et rouges.
    /// </summary>
    private void Cradle(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var (ri, y0, y1) = (r * 0.8, -h + 0.15, h - 0.3);

        Material = Mat.Brushed;
        Lathe([(r * 0.42, -h), (r * 0.42, h)], DarkSteel, segs: 24, caps: true);
        Band(h - 0.05, 0.1, r * 0.5, Steel);
        Lathe([(ri, y0), (r, y0), (r, y1), (ri, y1)], body);
        Lathe([(ri, y0), (ri, y1)], body, inward: true);
        Material = Mat.Plain;
        HazardBand(y1 - 0.06, 0.1, r * 1.004, 20);
        Material = Mat.Brushed;
        for (var k = 0; k < 4; k++)
        {
            var a = k * Math.PI * 0.5;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            Box(dir * ((r * 0.42 + ri) * 0.5) + DVec3.UnitY * ((y0 + y1) * 0.5), (new DVec3(-dir.Z, 0, dir.X), DVec3.UnitY, dir),
                new DVec3(0.16, (y1 - y0) * 0.7, ri - r * 0.42 + 0.02), body);

            // Bras de serrage : montant sur la couronne, patin vers l'axe.
            var b = (k + 0.5) * Math.PI * 0.5;
            var out_ = new DVec3(Math.Cos(b), 0.0, Math.Sin(b));
            var foot = out_ * (r * 0.9) + DVec3.UnitY * y1;
            var head = out_ * (r * 0.9) + DVec3.UnitY * (h - 0.02);
            Strut(foot, head, 0.05, Yellow, segs: 8);
            Strut(head, head - out_ * 0.22, 0.04, Yellow, segs: 8);
            Box(head - out_ * 0.24, (new DVec3(-out_.Z, 0, out_.X), DVec3.UnitY, out_), new DVec3(0.16, 0.08, 0.04), Black);
        }
        for (var k = 0; k < 8; k++)
        {
            var a = k * Math.PI * 0.25 + Math.PI / 8.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            Box(dir * (r + 0.01) + DVec3.UnitY * ((y0 + y1) * 0.5 - 0.05), (new DVec3(-dir.Z, 0, dir.X), DVec3.UnitY, dir),
                new DVec3(0.07, 0.07, 0.03), k % 2 == 0 ? Color(0.2, 1.0, 0.3, Finish.Emissive) : Color(1.0, 0.15, 0.1, Finish.Emissive));
        }
    }

    /// <summary>
    /// Aire de lancement : dalle sur vérins, platelage d'acier, grille pare-flammes au
    /// centre avec son cercle jaune, bordure rayée, balises lumineuses et borne de
    /// remplissage dans un coin.
    /// </summary>
    private void LaunchSlab(Part p)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var hy = sy * 0.5;
        var top = hy;

        Material = Mat.Plain;
        Box(new DVec3(0.0, 0.0, 0.0), Axes, new DVec3(sx * 0.98, sy * 0.72, sz * 0.98), Color(0.55, 0.54, 0.5, Finish.Matte));
        Box(new DVec3(0.0, top - 0.04, 0.0), Axes, new DVec3(sx * 0.96, 0.08, sz * 0.96), Color(0.38, 0.39, 0.4, Finish.Matte));

        // Vérins sous la dalle.
        Material = Mat.Brushed;
        foreach (var x in new[] { -1.0, 0.0, 1.0 })
            foreach (var z in new[] { -1.0, 0.0, 1.0 })
            {
                if (x == 0.0 && z == 0.0)
                    continue;
                var at = new DVec3(x * sx * 0.42, 0.0, z * sz * 0.42);
                Lathe([(0.32, -hy), (0.32, -hy + 0.03), (0.14, -hy + 0.08), (0.14, -sy * 0.36)], DarkSteel, segs: 16, caps: true, offset: at);
            }

        // Grille pare-flammes et cercle jaune.
        var plate = Math.Min(sx, sz) * 0.3;
        Box(new DVec3(0.0, top + 0.004, 0.0), Axes, new DVec3(plate, 0.008, plate), Color(0.12, 0.12, 0.13, Finish.Matte));
        for (var i = 0; i <= 8; i++)
        {
            var o = -plate * 0.5 + plate * i / 8.0;
            Box(new DVec3(o, top + 0.012, 0.0), Axes, new DVec3(0.03, 0.012, plate), Steel);
            Box(new DVec3(0.0, top + 0.012, o), Axes, new DVec3(plate, 0.012, 0.03), Steel);
        }
        Material = Mat.Plain;
        Disc(top + 0.006, plate * 0.78, plate * 0.86, up: true, Yellow, segs: 48);

        // Bordure rayée jaune et noire, balises sur les bords.
        var edge = sx * 0.96 * 0.5 - 0.1;
        var n = 16;
        for (var i = 0; i < n; i++)
        {
            var o = -edge + (2.0 * edge) * (i + 0.5) / n;
            var c = i % 2 == 0 ? Yellow : Black;
            var len = 2.0 * edge / n;
            Box(new DVec3(o, top + 0.004, edge), Axes, new DVec3(len, 0.008, 0.16), c);
            Box(new DVec3(o, top + 0.004, -edge), Axes, new DVec3(len, 0.008, 0.16), c);
            Box(new DVec3(edge, top + 0.004, o), Axes, new DVec3(0.16, 0.008, len), c);
            Box(new DVec3(-edge, top + 0.004, o), Axes, new DVec3(0.16, 0.008, len), c);
        }
        var beacon = Color(0.3, 0.6, 1.0, Finish.Emissive);
        foreach (var x in new[] { -1.0, 0.0, 1.0 })
            foreach (var z in new[] { -1.0, 0.0, 1.0 })
                if (x != 0.0 || z != 0.0)
                    Box(new DVec3(x * (edge + 0.13), top + 0.03, z * (edge + 0.13)), Axes, new DVec3(0.1, 0.06, 0.1),
                        x != 0.0 && z != 0.0 ? Color(0.2, 1.0, 0.3, Finish.Emissive) : beacon);

        // Borne de remplissage et son tuyau dans un coin.
        Material = Mat.Panels;
        var post = new DVec3(edge - 0.45, top, edge - 0.45);
        Box(post + DVec3.UnitY * 0.35, Axes, new DVec3(0.35, 0.7, 0.3), Color(0.85, 0.85, 0.82));
        Material = Mat.Plain;
        Box(post + new DVec3(0.0, 0.55, -0.152), Axes, new DVec3(0.25, 0.08, 0.01), Yellow);
        Material = Mat.Brushed;
        Strut(post + new DVec3(-0.18, 0.4, 0.0), post + new DVec3(-0.6, 0.03, -0.3), 0.04, Black);
    }

    /// <summary>
    /// Réacteur à fusion : tokamak (tore) sur son socle, bobines toroïdales en D autour, colonne
    /// centrale (solénoïde), hublots qui laissent voir le plasma violet, conduites cryogéniques.
    /// </summary>
    private void FusionReactor(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.15);
        Material = Mat.Brushed;
        var (major, minor) = (r * 0.58, r * 0.3);
        var torus = new List<(double R, double Y)>();
        for (var k = 0; k <= 24; k++)
        {
            var a = k * 2.0 * Math.PI / 24.0;
            torus.Add((major + minor * Math.Cos(a), minor * 1.25 * Math.Sin(a)));
        }
        Lathe(torus, body, segs: 40, smooth: true);
        Lathe([(r * 0.18, -h + 0.15), (r * 0.18, h - 0.15)], DarkSteel, segs: 16);
        for (var k = 0; k < 12; k++)
        {
            var a = k * Math.PI / 6.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var side = new DVec3(-dir.Z, 0.0, dir.X);
            var axes = (side, DVec3.UnitY, dir);
            Box(dir * (major + minor + 0.08) , axes, new DVec3(0.12, minor * 2.8, 0.1), Copper);
            Box(dir * (major + minor * 0.2) + DVec3.UnitY * (minor * 1.45), axes, new DVec3(0.12, 0.1, minor * 1.8), Copper);
            Box(dir * (major + minor * 0.2) - DVec3.UnitY * (minor * 1.45), axes, new DVec3(0.12, 0.1, minor * 1.8), Copper);
        }
        Material = Mat.Plain;
        var plasma = Color(0.75, 0.35, 1.0, Finish.Emissive);
        foreach (var az in new[] { 30.0, 150.0, 270.0 })
            HullPlate(major + minor, az, 0.0, 0.18, 0.18, 0.02, plasma);
        Material = Mat.Brushed;
        Strut(new DVec3(major + minor, 0.3, 0.0), new DVec3(r * 0.95, h - 0.15, 0.0), 0.05, Steel);
        Strut(new DVec3(-major - minor, -0.3, 0.0), new DVec3(-r * 0.95, -h + 0.15, 0.0), 0.05, Steel);
    }

    /// <summary>
    /// Catapulte électromagnétique : dalle, rampe inclinée sur pylônes (le long de +Z), bobines
    /// d'accélération, capsule de fret au départ, poste de commande et antenne de guidage.
    /// </summary>
    private void MassDriver(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var ground = -sy * 0.5;
        Material = Mat.Plain;
        Box(new DVec3(0.0, ground + 0.15, 0.0), Axes, new DVec3(sx, 0.3, sz), Color(0.5, 0.5, 0.48, Finish.Matte));
        var start = new DVec3(0.0, ground + 1.0, -sz * 0.45);
        var end = new DVec3(0.0, ground + 9.0, sz * 0.5);
        var along = (end - start).Normalized();
        Material = Mat.Brushed;
        foreach (var x in new[] { -0.45, 0.45 })
            Strut(start + DVec3.UnitX * x, end + DVec3.UnitX * x, 0.09, Steel, segs: 8);
        var pylons = 6;
        for (var k = 0; k <= pylons; k++)
        {
            var at = start + (end - start) * ((double)k / pylons);
            foreach (var x in new[] { -0.6, 0.6 })
                Strut(new DVec3(x, ground + 0.3, at.Z), at + DVec3.UnitX * x, 0.1, DarkSteel, segs: 6);
        }
        // Bobines d'accélération le long du rail.
        var coil = DQuat.FromTo(DVec3.UnitY, along);
        for (var k = 1; k < 18; k++)
            Lathe([(0.75, -0.12), (0.75, 0.12)], k % 3 == 0 ? Copper : body, segs: 20, rotation: coil, offset: start + (end - start) * (k / 18.0) + DVec3.UnitY * 0.1);
        // Capsule de fret au départ, couchée sur le rail.
        Material = Mat.Plain;
        Lathe([(0.0, -0.8), (0.25, -0.7), (0.35, -0.4), (0.35, 0.4), (0.2, 0.75), (0.0, 0.85)], Color(0.9, 0.9, 0.88),
            segs: 16, smooth: true, rotation: coil, offset: start + along * 1.5 + DVec3.UnitY * 0.45);
        Material = Mat.Panels;
        Box(new DVec3(sx * 0.35, ground + 1.3, -sz * 0.42), Axes, new DVec3(1.2, 2.0, 2.2), body);
        Material = Mat.Plain;
        Box(new DVec3(sx * 0.35 - 0.61, ground + 1.7, -sz * 0.42), Axes, new DVec3(0.02, 0.5, 1.2), Color(0.5, 0.9, 1.0, Finish.Emissive));
        Material = Mat.Brushed;
        Strut(new DVec3(sx * 0.35, ground + 2.3, -sz * 0.42), new DVec3(sx * 0.35, ground + 4.0, -sz * 0.42), 0.03, Steel);
    }

    /// <summary>Râtelier de capsules de rentrée (radial, +X vers l'extérieur) : cadre, quatre capsules à bouclier, rail d'éjection.</summary>
    private void ReentryRack(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        Material = Mat.Brushed;
        Box(new DVec3(-sx * 0.45, 0.0, 0.0), Axes, new DVec3(0.08, sy, sz), DarkSteel);
        foreach (var y in new[] { -0.45, 0.45 })
            Box(new DVec3(0.0, y * sy, 0.0), Axes, new DVec3(sx, 0.06, sz), Steel);
        var outward = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
        for (var k = 0; k < 4; k++)
        {
            var at = new DVec3(0.0, -sy * 0.3 + (k / 2) * sy * 0.6, (k % 2 - 0.5) * sz * 0.5);
            Material = Mat.Plain;
            Lathe([(0.0, -0.05), (0.26, 0.0), (0.24, 0.12), (0.1, 0.4), (0.0, 0.45)], WhitePaint, segs: 16, smooth: true, rotation: outward, offset: at - DVec3.UnitX * 0.15);
            Lathe([(0.27, -0.06), (0.27, 0.0)], Color(0.35, 0.22, 0.15, Finish.Matte), segs: 16, caps: true, rotation: outward, offset: at - DVec3.UnitX * 0.15);
        }
        Material = Mat.Plain;
        Box(new DVec3(sx * 0.4, sy * 0.45, 0.0), Axes, new DVec3(0.1, 0.05, sz * 0.8), Yellow);
    }

    /// <summary>Accumulateur : armoires de batteries entre deux plateaux, voyants de charge, câbles.</summary>
    private void Accumulator(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.15);
        FramePosts(p, 6, 0.15, Steel);
        Material = Mat.Panels;
        for (var k = 0; k < 6; k++)
        {
            var a = k * Math.PI / 3.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var axes = (new DVec3(-dir.Z, 0.0, dir.X), DVec3.UnitY, dir);
            Box(dir * (r * 0.55), axes, new DVec3(r * 0.85, p.Height - 0.5, 0.3), body);
            Material = Mat.Plain;
            for (var j = 0; j < 4; j++)
                Box(dir * (r * 0.55 + 0.16) + DVec3.UnitY * (-h + 0.6 + j * 0.4), axes, new DVec3(0.08, 0.04, 0.01),
                    j < 3 ? Color(0.2, 1.0, 0.3, Finish.Emissive) : Color(0.15, 0.2, 0.15, Finish.Matte));
            Material = Mat.Panels;
        }
        Material = Mat.Brushed;
        Lathe([(0.12, -h + 0.15), (0.12, h - 0.15)], Copper, segs: 12);
    }

    /// <summary>Pile à combustible : empilement de cellules, réservoirs d'hydrogène et d'oxygène, conduites.</summary>
    private void FuelCell(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.15);
        Material = Mat.Plain;
        for (var i = 0; i < 12; i++)
            Box(DVec3.UnitY * (-h + 0.35 + i * 0.1), Axes, new DVec3(0.7, 0.07, 0.7), i % 2 == 0 ? Color(0.25, 0.45, 0.8, Finish.Matte) : Steel);
        foreach (var (az, c) in new[] { (60.0, WhitePaint), (240.0, Color(0.2, 0.6, 0.3)) })
        {
            var a = az * Math.PI / 180.0;
            var at = new DVec3(Math.Cos(a), 0.0, Math.Sin(a)) * (r * 0.68);
            Capsule(at, 0.22, p.Height - 0.5, c);
            Material = Mat.Brushed;
            Strut(at + DVec3.UnitY * 0.3, DVec3.UnitY * 0.3 + at * 0.45, 0.03, Copper);
            Material = Mat.Plain;
        }
    }

    /// <summary>Usine électronique : salle propre blanche, bande bleue, fenêtres cyan, ventilateurs de toit.</summary>
    private void ElectronicsPlant(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.15);
        Material = Mat.Panels;
        Lathe([(r * 0.85, -h + 0.15), (r * 0.85, h - 0.15)], body, segs: 8);
        Material = Mat.Plain;
        Band(-0.3, 0.2, r * 0.86, Color(0.2, 0.4, 0.8));
        var glow = Color(0.5, 0.9, 1.0, Finish.Emissive);
        foreach (var az in new[] { 0.0, 90.0, 180.0, 270.0 })
            HullPlate(r * 0.86, az + 22.5, 0.35, 0.35, 0.25, 0.02, glow);
        foreach (var x in new[] { -0.35, 0.35 })
            Fan(new DVec3(x, h - 0.12, 0.3), 0.18, 10.0);
    }

    /// <summary>
    /// Abri anti-radiations (pièce : centre à mi-hauteur) : butte de régolithe sur le module enterré,
    /// sas d'entrée en tranchée au nord, porte jaune et voyant, sacs de sable.
    /// </summary>
    private void Shelter(Part p)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var regolith = Color(0.5, 0.47, 0.43, Finish.Matte);
        Material = Mat.Plain;
        Lathe([(r, -h), (r * 0.85, -h + p.Height * 0.45), (r * 0.5, -h + p.Height * 0.85), (0.0, h)], regolith, segs: 24, smooth: true, caps: true);
        // Sas en tranchée : tube, porte, voyant, sacs.
        Material = Mat.Panels;
        Strut(new DVec3(0.0, -h + 1.0, -r * 0.5), new DVec3(0.0, -h + 1.0, -r - 1.2), 1.0, Color(0.8, 0.8, 0.78), segs: 16);
        Material = Mat.Plain;
        Box(new DVec3(0.0, -h + 0.95, -r - 1.22), Axes, new DVec3(0.9, 1.7, 0.05), Yellow);
        Box(new DVec3(0.0, -h + 2.0, -r - 1.25), Axes, new DVec3(0.15, 0.1, 0.05), Color(0.3, 1.0, 0.4, Finish.Emissive));
        for (var k = 0; k < 6; k++)
            Box(new DVec3((k % 3 - 1) * 0.7 + (k / 3) * 0.35, -h + 0.15 + (k / 3) * 0.3, -r - 1.6), Axes, new DVec3(0.6, 0.28, 0.4), Color(0.6, 0.55, 0.45, Finish.Matte));
    }

    /// <summary>
    /// Dôme d'habitat (pièce : centre à mi-hauteur, sol à −h) : couronne d'acier, verrière en
    /// demi-sphère à résille (méridiens et parallèles), dalle, allées, pelouse et arbres, pavillons
    /// à fenêtres allumées, sas vers l'extérieur.
    /// </summary>
    private void Dome(Part p)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var floor = -h;
        Material = Mat.Brushed;
        Lathe([(r * 0.98, floor), (r * 1.02, floor), (r * 1.02, floor + 0.6), (r * 0.98, floor + 0.6)], Steel, segs: 48, caps: true);
        // Verrière : demi-sphère posée sur la couronne (passe transparente) et sa résille.
        var glass = Glass ??= new PartModel { Material = Mat.Canopy };
        var profile = Enumerable.Range(0, 13).Select(k => k * Math.PI / 24.0)
            .Select(a => (r * Math.Cos(a), floor + 0.6 + r * Math.Sin(a) * (p.Height - 0.6) / r)).ToList();
        profile.Add((0.0, floor + p.Height));
        glass.Lathe(profile, Color(0.4, 0.5, 0.55, Finish.Glass), segs: 48);
        for (var k = 0; k < 16; k++)
        {
            var az = k * Math.PI / 8.0;
            var radial = new DVec3(Math.Cos(az), 0.0, Math.Sin(az));
            for (var i = 0; i + 1 < profile.Count; i++)
                Strut(radial * profile[i].Item1 + DVec3.UnitY * profile[i].Item2, radial * profile[i + 1].Item1 + DVec3.UnitY * profile[i + 1].Item2,
                    0.05, WhitePaint, segs: 5);
        }
        foreach (var i in new[] { 3, 6, 9 })
            Lathe([(profile[i].Item1 + 0.04, profile[i].Item2 - 0.04), (profile[i].Item1 + 0.04, profile[i].Item2 + 0.04)], WhitePaint, segs: 48);

        // Dalle, pelouse, allées en croix.
        Material = Mat.Plain;
        Lathe([(r * 0.98, floor + 0.05), (r * 0.98, floor + 0.15)], Color(0.55, 0.53, 0.5, Finish.Matte), segs: 48, caps: true);
        Lathe([(r * 0.7, floor + 0.16), (r * 0.7, floor + 0.2)], Color(0.3, 0.55, 0.25, Finish.Matte), segs: 40, caps: true);
        foreach (var axes in new[] { (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), (DVec3.UnitZ, DVec3.UnitY, -DVec3.UnitX) })
            Box(new DVec3(0.0, floor + 0.21, 0.0), axes, new DVec3(r * 1.9, 0.02, 1.4), Color(0.75, 0.72, 0.66, Finish.Matte));
        // Arbres.
        var trunk = Color(0.4, 0.28, 0.18, Finish.Matte);
        var leaves = new[] { Color(0.2, 0.5, 0.2, Finish.Matte), Color(0.28, 0.58, 0.22, Finish.Matte) };
        for (var k = 0; k < 8; k++)
        {
            var az = (k + 0.5) * Math.PI / 4.0;
            var at = new DVec3(Math.Cos(az), 0.0, Math.Sin(az)) * (r * (k % 2 == 0 ? 0.45 : 0.3));
            Strut(at + DVec3.UnitY * floor, at + DVec3.UnitY * (floor + 2.2), 0.12, trunk, segs: 6);
            Sphere(at + DVec3.UnitY * (floor + 2.8), 1.0 + 0.2 * (k % 3), leaves[k % 2], 10);
        }
        // Pavillons (logements) au bord, fenêtres allumées.
        var lit = Color(1.0, 0.85, 0.55, Finish.Emissive);
        for (var k = 0; k < 4; k++)
        {
            var az = k * Math.PI / 2.0 + Math.PI / 4.0;
            var radial = new DVec3(Math.Cos(az), 0.0, Math.Sin(az));
            var tangent = new DVec3(-Math.Sin(az), 0.0, Math.Cos(az));
            var at = radial * (r * 0.8) + DVec3.UnitY * (floor + 1.4);
            Box(at, (tangent, DVec3.UnitY, radial), new DVec3(4.0, 2.6, 2.4), Color(0.88, 0.86, 0.8));
            Box(at + DVec3.UnitY * 1.4, (tangent, DVec3.UnitY, radial), new DVec3(4.3, 0.2, 2.7), Color(0.5, 0.3, 0.25));
            foreach (var x in new[] { -1.1, 0.0, 1.1 })
                Box(at + tangent * x - radial * 1.21 + DVec3.UnitY * 0.3, (tangent, DVec3.UnitY, radial), new DVec3(0.6, 0.7, 0.03), lit);
        }
        // Sas vers l'extérieur (est).
        Material = Mat.Panels;
        Strut(new DVec3(r * 0.95, floor + 1.4, 0.0), new DVec3(r + 2.0, floor + 1.4, 0.0), 1.4, Color(0.86, 0.85, 0.82), segs: 16);
        Material = Mat.Plain;
        Box(new DVec3(r + 2.02, floor + 1.2, 0.0), Axes, new DVec3(0.05, 2.0, 1.2), Yellow);
    }

    /// <summary>Ancrage d'ascenseur orbital : socle octogonal, tour à quatre pieds, poulie et treuils, sas de chargement.</summary>
    private void ElevatorAnchor(Part p)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var ground = -sy * 0.5;
        Material = Mat.Plain;
        Lathe([(sx * 0.5, ground), (sx * 0.5, ground + 0.6), (sx * 0.42, ground + 0.9)], Color(0.55, 0.54, 0.5, Finish.Matte), segs: 8, caps: true);
        Material = Mat.Brushed;
        foreach (var (x, z) in new[] { (-1.0, -1.0), (1.0, -1.0), (-1.0, 1.0), (1.0, 1.0) })
            Strut(new DVec3(x * sx * 0.3, ground + 0.9, z * sz * 0.3), new DVec3(x * 0.6, -ground - 0.4, z * 0.6), 0.18, Steel, segs: 8);
        Lathe([(1.0, -ground - 0.6), (1.0, -ground)], DarkSteel, segs: 24, caps: true);
        foreach (var x in new[] { -2.5, 2.5 })
            Lathe([(0.8, -0.6), (0.8, 0.6)], Yellow, segs: 16, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ), offset: new DVec3(x, ground + 1.6, 0.0));
        Material = Mat.Panels;
        Box(new DVec3(0.0, ground + 2.0, sz * 0.38), Axes, new DVec3(4.0, 2.2, 2.0), Color(0.82, 0.82, 0.8));
        Material = Mat.Plain;
        Box(new DVec3(0.0, ground + 1.7, sz * 0.38 + 1.01), Axes, new DVec3(2.4, 1.6, 0.03), Color(0.35, 0.37, 0.4));
        Box(new DVec3(0.0, -ground + 0.1, 0.0), Axes, new DVec3(0.4, 0.2, 0.4), Color(1.0, 0.25, 0.15, Finish.Emissive));
    }

    /// <summary>Processeur atmosphérique : cuve de compression, prise d'air à grille et ventilateur, sphère de Sabatier, évents.</summary>
    private void AtmosphereProcessor(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.15);
        Material = Mat.Panels;
        Lathe([(r * 0.8, -h + 0.15), (r * 0.8, h * 0.3)], body, segs: 12);
        Material = Mat.Plain;
        Band(-0.5, 0.15, r * 0.81, Color(0.85, 0.45, 0.15));
        // Prise d'air : grille et ventilateur au sommet.
        Lathe([(r * 0.55, h * 0.3), (r * 0.55, h - 0.2)], DarkSteel, segs: 16, caps: true);
        Fan(new DVec3(0.0, h - 0.15, 0.0), r * 0.45, 0.0);
        // Réacteur de Sabatier (sphère) et évents.
        Material = Mat.Brushed;
        Lathe([(0.0, -0.35), (0.25, -0.25), (0.35, 0.0), (0.25, 0.25), (0.0, 0.35)], Steel, segs: 16, smooth: true,
            offset: new DVec3(r * 0.85, -h * 0.3, 0.0));
        foreach (var z in new[] { -0.3, 0.3 })
            Strut(new DVec3(-r * 0.7, h * 0.2, z), new DVec3(-r * 0.7, h + 0.4, z), 0.05, Steel);
        Material = Mat.Plain;
        HullPlate(r * 0.81, 90.0, -0.1, 0.4, 0.3, 0.02, Color(0.3, 1.0, 0.5, Finish.Emissive));
    }

    /// <summary>Atelier de pièces : hangar, porte roulante, palan sur rail, caisses de pièces.</summary>
    private void Workshop(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        EndCollars(p, 0.15);
        Material = Mat.Panels;
        Lathe([(r * 0.82, -h + 0.15), (r * 0.82, h - 0.15)], body, segs: 6);
        Material = Mat.Plain;
        HullPlate(r * 0.82, 0.0, -0.25, 0.9, 1.2, 0.02, Color(0.4, 0.42, 0.45));
        for (var k = 0; k < 6; k++)
            HullPlate(r * 0.82 + 0.02, 0.0, -0.8 + k * 0.2, 0.9, 0.03, 0.01, DarkSteel);
        Material = Mat.Brushed;
        Strut(new DVec3(-r * 0.6, h - 0.3, -r * 0.9), new DVec3(r * 0.6, h - 0.3, -r * 0.9), 0.04, Yellow);
        Box(new DVec3(0.2, h - 0.4, -r * 0.9), Axes, new DVec3(0.15, 0.15, 0.15), DarkSteel);
        Strut(new DVec3(0.2, h - 0.45, -r * 0.9), new DVec3(0.2, -0.2, -r * 0.9), 0.01, Black);
        foreach (var (x, c) in new[] { (-0.3, Color(0.85, 0.5, 0.15)), (0.15, Color(0.25, 0.45, 0.7)) })
            Box(new DVec3(x, -h + 0.35, -r * 0.95), Axes, new DVec3(0.3, 0.3, 0.3), c);
    }

    /// <summary>
    /// Poutre en treillis (boîte, axe long = sa plus grande dimension) : quatre longerons,
    /// cadres aux nœuds, diagonales alternées sur chaque face, plaques d'about.
    /// </summary>
    private void Truss(Part p, uint body)
    {
        var size = new[] { p.SizeX, p.SizeY, p.SizeZ };
        var axes = new[] { DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ };
        var l = size[0] >= size[1] && size[0] >= size[2] ? 0 : size[1] >= size[2] ? 1 : 2;
        var (i, j) = ((l + 1) % 3, (l + 2) % 3);
        var (along, u, v) = (axes[l], axes[i], axes[j]);
        var half = size[l] * 0.5;
        var (hu, hv) = (size[i] * 0.42, size[j] * 0.42);
        var corners = new[] { u * hu + v * hv, u * -hu + v * hv, u * -hu + v * -hv, u * hu + v * -hv };
        var bar = Math.Min(size[i], size[j]) * 0.05;
        var bays = Math.Max(1, (int)Math.Round(size[l] / (Math.Min(size[i], size[j]) * 1.2)));

        Material = Mat.Brushed;
        foreach (var c in corners)
            Strut(c - along * half, c + along * half, bar, body, segs: 6);
        for (var b = 0; b <= bays; b++)
        {
            var x = -half + size[l] * b / bays;
            for (var k = 0; k < 4; k++)
            {
                var (c0, c1) = (corners[k], corners[(k + 1) % 4]);
                Strut(c0 + along * x, c1 + along * x, bar * 0.7, body, segs: 5);
                if (b == bays)
                    continue;
                var next = x + size[l] / bays;
                var flip = (b + k) % 2 == 0;
                Strut((flip ? c0 : c1) + along * x, (flip ? c1 : c0) + along * next, bar * 0.55, body, segs: 5);
            }
        }
        foreach (var end in new[] { -1.0, 1.0 })
        {
            var plate = new DVec3(Math.Abs(along.X) > 0 ? 0.03 : size[0] * 0.9, Math.Abs(along.Y) > 0 ? 0.03 : size[1] * 0.9, Math.Abs(along.Z) > 0 ? 0.03 : size[2] * 0.9);
            Box(along * (end * (half - 0.015)), Axes, plate, DarkSteel);
        }
    }

    // ------------------------------------------------------------------ éléments

    /// <summary>
    /// Pièce mobile : construite dans le repère de la pièce par <paramref name="build"/>, puis
    /// recentrée sur son pivot (voir <see cref="Moving"/>).
    /// </summary>
    private void AddMoving(DVec3 pivot, DVec3 axis, double spin, double sweep, DVec3 slide, Action<PartModel> build, double period = 6.0)
    {
        var piece = new PartModel { Material = Material };
        build(piece);
        for (var i = 0; i < piece.Positions.Count; i++)
            piece.Positions[i] -= pivot;
        Movings.Add(new Moving(piece, pivot, axis, spin, sweep, slide, period));
    }

    /// <summary>Ventilateur : moyeu et pales (pièce mobile qui tourne vite) dans sa virole fixe.</summary>
    private void Fan(DVec3 center, double radius, double spin)
    {
        Lathe([(radius * 1.08, -0.03), (radius * 1.08, 0.04)], DarkSteel, segs: 20, offset: center);
        Lathe([(radius * 1.08, -0.03), (radius * 1.08, 0.04)], DarkSteel, segs: 20, offset: center, inward: true);
        AddMoving(center, DVec3.UnitY, spin, 0.0, DVec3.Zero, m =>
        {
            m.Lathe([(radius * 0.22, -0.02), (radius * 0.22, 0.03), (0.0, 0.05)], Steel, segs: 12, caps: true, offset: center);
            for (var k = 0; k < 5; k++)
            {
                var a = k * 2.0 * Math.PI / 5.0;
                var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
                var tilt = DQuat.FromAxisAngle(dir, 0.35);
                var (u, w) = (tilt.Rotate(dir.Cross(DVec3.UnitY)), tilt.Rotate(DVec3.UnitY));
                m.Box(center + dir * (radius * 0.6), (dir, w, u), new DVec3(radius * 0.75, 0.01, radius * 0.28), Color(0.8, 0.8, 0.82, Finish.Metal));
            }
        });
    }

    /// <summary>Plateaux pleins en haut et en bas (épaisseur donnée), bordés d'un anneau métallique.</summary>
    private void EndCollars(Part p, double thickness)
    {
        var h = p.Height * 0.5;
        var r = p.Radius;
        var plate = Color(0.4, 0.41, 0.43, Finish.Matte);
        Material = Mat.Plain;
        Lathe([(r * 0.97, -h), (r, -h + 0.02), (r, -h + thickness), (r * 0.9, -h + thickness)], plate, caps: true);
        Lathe([(r * 0.9, h - thickness), (r, h - thickness), (r, h - 0.02), (r * 0.97, h)], plate, caps: true);
        Material = Mat.Brushed;
        Band(-h + thickness * 0.5, thickness * 0.4, r * 1.01, DarkSteel);
        Band(h - thickness * 0.5, thickness * 0.4, r * 1.01, DarkSteel);
    }

    /// <summary>Montants verticaux entre les plateaux, au bord de la pièce.</summary>
    private void FramePosts(Part p, int count, double collar, uint color)
    {
        var h = p.Height * 0.5;
        Material = Mat.Brushed;
        for (var k = 0; k < count; k++)
        {
            var a = (k + 0.5) * 2.0 * Math.PI / count;
            var at = new DVec3(Math.Cos(a), 0.0, Math.Sin(a)) * (p.Radius * 0.93);
            Box(at, (new DVec3(-Math.Sin(a), 0, Math.Cos(a)), DVec3.UnitY, new DVec3(Math.Cos(a), 0, Math.Sin(a))),
                new DVec3(0.08, p.Height - 2.0 * collar, 0.08), color);
        }
    }

    /// <summary>Cylindre plein d'un point à l'autre (poutre, tuyau, main courante).</summary>
    private void Strut(DVec3 a, DVec3 b, double radius, uint color, int segs = 8)
    {
        var d = b - a;
        var length = d.Length();
        if (length < 1e-6)
            return;
        Lathe([(radius, 0.0), (radius, length)], color, segs: segs, caps: true, offset: a, rotation: DQuat.FromTo(DVec3.UnitY, d / length));
    }

    private void Sphere(DVec3 center, double radius, uint color, int segs = 20)
    {
        var profile = new List<(double R, double Y)>();
        for (var i = 0; i <= 10; i++)
        {
            var a = -Math.PI * 0.5 + Math.PI * i / 10.0;
            profile.Add((radius * Math.Cos(a), radius * Math.Sin(a)));
        }
        Lathe(profile, color, segs: segs, smooth: true, offset: center);
    }

    /// <summary>Bouteille verticale à fonds hémisphériques, de longueur totale donnée.</summary>
    private void Capsule(DVec3 center, double radius, double length, uint color)
    {
        var half = length * 0.5 - radius;
        var profile = new List<(double R, double Y)>();
        for (var i = 0; i <= 6; i++)
        {
            var a = -Math.PI * 0.5 + Math.PI * 0.5 * i / 6.0;
            profile.Add((radius * Math.Cos(a), -half + radius * Math.Sin(a)));
        }
        for (var i = 0; i <= 6; i++)
        {
            var a = Math.PI * 0.5 * i / 6.0;
            profile.Add((radius * Math.Cos(a), half + radius * Math.Sin(a)));
        }
        Lathe(profile, color, segs: 20, smooth: true, offset: center);
    }

    /// <summary>Poutrelle en I couchée selon l'axe X du repère donné.</summary>
    private void IBeam(DVec3 center, (DVec3 X, DVec3 Y, DVec3 Z) axes, double length, double height, uint color)
    {
        var flange = height * 0.18;
        Box(center + axes.Y * (height * 0.5 - flange * 0.5), axes, new DVec3(length, flange, height * 0.9), color);
        Box(center - axes.Y * (height * 0.5 - flange * 0.5), axes, new DVec3(length, flange, height * 0.9), color);
        Box(center, axes, new DVec3(length, height, flange * 0.7), color);
    }

    /// <summary>Bande alternée jaune et noire (danger) autour de l'axe.</summary>
    private void HazardBand(double y, double height, double radius, int stripes)
    {
        for (var k = 0; k < stripes * 2; k++)
            Lathe([(radius, y - height * 0.5), (radius, y + height * 0.5)], k % 2 == 0 ? Yellow : Black, segs: 2,
                start: Math.PI * k / stripes, sweep: Math.PI / stripes);
    }

    /// <summary>Plaque posée sur une coque cylindrique (azimut 0 = −Z), comme <see cref="Window"/>.</summary>
    private void HullPlate(double radius, double azimuthDeg, double y, double width, double height, double depth, uint color)
    {
        var a = azimuthDeg * Math.PI / 180.0;
        var normal = new DVec3(Math.Sin(a), 0.0, -Math.Cos(a));
        var right = DVec3.UnitY.Cross(normal);
        Box(normal * (radius + depth * 0.5) + DVec3.UnitY * y, (right, DVec3.UnitY, normal), new DVec3(width, height, depth), color);
    }

    /// <summary>Hublot éclairé dans son cadre, sur une coque cylindrique.</summary>
    private void HullWindow(double radius, double azimuthDeg, double y, double width, double height, uint light)
    {
        HullPlate(radius, azimuthDeg, y, width + 0.08, height + 0.08, 0.035, DarkSteel);
        HullPlate(radius + 0.035, azimuthDeg, y, width, height, 0.01, light);
    }
}
