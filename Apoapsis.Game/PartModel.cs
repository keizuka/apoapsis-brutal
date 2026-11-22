using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>Finition d'une surface (codée dans l'alpha de la couleur, lue par mesh.frag).</summary>
public enum Finish { Paint, Metal, Matte, Glass, Emissive, Cutout }

/// <summary>
/// Modèle 3D détaillé d'une pièce, construit une fois par type de pièce dans son
/// repère (mètres, axe +Y = nez, centre de la pièce à l'origine) puis mis en cache :
/// tuyères en cloche (intérieur sombre) et grappes de moteurs, chambres et
/// turbopompes, anneaux de jonction des réservoirs, segments de propulseurs à
/// poudre, ogives en loi de puissance, capsules à hublots et tunnel, ports
/// d'amarrage à pétales, ailes trapézoïdales à profil, réacteurs avec soufflante,
/// blocs RCS, pieds, conteneurs de parachute, panneaux solaires.
/// </summary>
public sealed partial class PartModel
{
    /// <summary>Sortie d'une tuyère : centre (repère de la pièce) et rayon, pour placer la flamme.</summary>
    public readonly record struct Nozzle(DVec3 Exit, double Radius);

    public readonly List<DVec3> Positions = [];
    public readonly List<DVec3> Normals = [];
    public readonly List<uint> Colors = [];
    public readonly List<int> Indices = [];
    public readonly List<uint> Materials = [];

    /// <summary>Coordonnées de texture et couche des modèles importés (couche −1 : pas de texture).</summary>
    public readonly List<(float U, float V, float Layer)> Tex = [];

    /// <summary>Vitrage transparent (verrière), dessiné après tous les opaques.</summary>
    public PartModel? Glass;
    /// <summary>Gouverne arrière séparée et son axe de charnière, générées avec l'aile.</summary>
    public PartModel? ControlSurface;
    public DVec3 ControlHinge;
    public readonly List<Nozzle> Nozzles = [];

    /// <summary>
    /// Pièce mobile d'un module (animée selon son activité, voir <see cref="PartAnimation"/>) :
    /// maillage relatif à son pivot, axe de rotation, vitesse de rotation continue (rad/s),
    /// ou balancement (amplitude en rad, période <see cref="Period"/> s), glissement à pleine activité.
    /// </summary>
    public sealed record Moving(PartModel Model, DVec3 Pivot, DVec3 Axis, double Spin, double Sweep, DVec3 Slide, double Period = 6.0);

    public readonly List<Moving> Movings = [];

    /// <summary>Matériaux procéduraux de mesh.frag.</summary>
    public static class Mat
    {
        public const uint Plain = 0, Panels = 1, Foam = 2, Orbiter = 3, Brushed = 5, Ablator = 6, Solar = 7, Nozzle = 8, Tire = 9, Canopy = 10, Smoke = 11, Airframe = 12, AirframeWing = 13;

        /// <summary>Bit posé à la recopie : face tournée vers le ventre du vaisseau (tuiles d'orbiteur).</summary>
        public const uint BellyBit = 0x100;
    }

    /// <summary>Matériau des sommets ajoutés ensuite.</summary>
    public uint Material;

    /// <summary>Copie figée en tableaux float (positions et normales xyz à la suite) pour la recopie par frame.</summary>
    public sealed record FrozenModel(float[] Positions, float[] Normals, uint[] Colors, int[] Indices, uint[] Materials, float[] Tex);

    private FrozenModel? _frozen;
    private int _frozenCount = -1;

    public FrozenModel Frozen()
    {
        if (_frozen is not null && _frozenCount == Positions.Count)
            return _frozen;
        var n = Positions.Count;
        var pos = new float[n * 3];
        var nrm = new float[n * 3];
        for (var i = 0; i < n; i++)
        {
            (pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]) = ((float)Positions[i].X, (float)Positions[i].Y, (float)Positions[i].Z);
            (nrm[i * 3], nrm[i * 3 + 1], nrm[i * 3 + 2]) = ((float)Normals[i].X, (float)Normals[i].Y, (float)Normals[i].Z);
        }
        var tex = new float[n * 3];
        for (var i = 0; i < n; i++)
            (tex[i * 3], tex[i * 3 + 1], tex[i * 3 + 2]) = Tex[i];
        _frozen = new FrozenModel(pos, nrm, [.. Colors], [.. Indices], [.. Materials], tex);
        _frozenCount = n;
        return _frozen;
    }

    private static readonly Dictionary<string, PartModel> Cache = [];
    private static readonly object CacheLock = new();

    /// <summary>Modèle de la pièce (mis en cache par identifiant de pièce).</summary>
    public static PartModel For(Part part)
    {
        var key = part.Id.Length > 0 ? part.Id : $"{part.Shape}:{part.Height}:{part.Radius}:{part.RadiusTop}:{part.SizeX}:{part.SizeY}:{part.SizeZ}";
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var model))
                return model;
            model = Build(part);
            Cache[key] = model;
            return model;
        }
    }

    public static uint Color(double r, double g, double b, Finish finish = Finish.Paint) =>
        MeshVertex.Rgba((float)r, (float)g, (float)b, finish switch
        {
            Finish.Paint => 1f,
            Finish.Metal => 0.85f,
            Finish.Matte => 0.66f,
            Finish.Glass => 0.55f,
            Finish.Cutout => 0.70f, // mat, découpé par l'alpha de sa texture (cheveux)
            _ => 0f,
        });

    // ------------------------------------------------------------------ par type

    /// <summary>
    /// Rover lunaire (LRV d'Apollo 15 à 17) : châssis en tubes d'aluminium à trois sections, plancher strié,
    /// garde-boue dorés cintrés au-dessus des roues, deux sièges tubulaires à sangles avec accoudoirs et
    /// ceintures, console à cadrans et poignée de commande en T entre les sièges, batteries sous capot
    /// blanc à l'avant, antenne grand gain « parapluie » grillagée, antenne hélicoïdale, caméra de
    /// télévision sur son mât, porte-outils et sacs d'échantillons à l'arrière. Repère : Y vers l'avant,
    /// Z vers le haut ; roues aux coins (±1 m, ±1,15 m), moyeux 30 cm sous leur attache.
    /// </summary>
    private void Rover(Part p)
    {
        var alu = Color(0.74, 0.74, 0.76, Finish.Metal);
        var dark = Color(0.16, 0.16, 0.18, Finish.Matte);
        var webbing = Color(0.42, 0.55, 0.68, Finish.Matte);
        var gold = Color(0.85, 0.68, 0.32, Finish.Metal);
        var white = Color(0.93, 0.93, 0.91, Finish.Matte);
        var axes = (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ);
        void Tube(DVec3 a, DVec3 b, double r, uint c) => Strut(a, b, r, c, segs: 8);

        // Châssis : deux longerons tubulaires, traverses, plancher strié de la section centrale.
        Material = Mat.Brushed;
        foreach (var x in new[] { -0.62, 0.62 })
            Tube(new DVec3(x, -1.5, 0.0), new DVec3(x, 1.5, 0.0), 0.025, alu);
        foreach (var y in new[] { -1.5, -1.15, -0.75, 0.0, 0.75, 1.15, 1.5 })
            Tube(new DVec3(-0.62, y, 0.0), new DVec3(0.62, y, 0.0), 0.02, alu);
        Box(new DVec3(0.0, 0.0, -0.02), axes, new DVec3(1.2, 1.45, 0.02), alu);
        for (var k = 0; k < 12; k++)
            Box(new DVec3(-0.55 + k * 0.1, 0.0, 0.0), axes, new DVec3(0.015, 1.4, 0.012), Color(0.6, 0.6, 0.62, Finish.Metal));
        // Bras porte-roues jusqu'aux attaches.
        foreach (var x in new[] { -1.0, 1.0 })
            foreach (var y in new[] { -1.15, 1.15 })
            {
                Tube(new DVec3(x * 0.62, y - 0.15, 0.0), new DVec3(x * 1.0, y, 0.1), 0.02, alu);
                Tube(new DVec3(x * 0.62, y + 0.15, 0.0), new DVec3(x * 1.0, y, 0.1), 0.02, alu);
            }

        // Garde-boue : demi-cylindres dorés au-dessus des roues, rabats d'extension relevés.
        Material = Mat.Plain;
        foreach (var x in new[] { -1.0, 1.0 })
            foreach (var y in new[] { -1.15, 1.15 })
            {
                var hub = new DVec3(x, y, -0.2);
                Lathe([(0.5, -0.17), (0.5, 0.17)], gold, segs: 16, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitX), offset: hub,
                    start: Math.PI * 0.12, sweep: Math.PI * 0.76);
                Box(hub + new DVec3(0.0, y > 0 ? 0.47 : -0.47, 0.22), axes, new DVec3(0.34, 0.12, 0.015), gold);
            }

        // Sièges : cadre tubulaire, assise et dossier en sangles, accoudoir extérieur, ceinture.
        foreach (var x in new[] { -0.33, 0.33 })
        {
            Material = Mat.Brushed;
            Tube(new DVec3(x - 0.22, -0.5, 0.02), new DVec3(x - 0.22, -0.05, 0.22), 0.015, alu);
            Tube(new DVec3(x + 0.22, -0.5, 0.02), new DVec3(x + 0.22, -0.05, 0.22), 0.015, alu);
            Tube(new DVec3(x - 0.22, -0.52, 0.02), new DVec3(x - 0.22, -0.6, 0.6), 0.015, alu);
            Tube(new DVec3(x + 0.22, -0.52, 0.02), new DVec3(x + 0.22, -0.6, 0.6), 0.015, alu);
            Material = Mat.Plain;
            for (var k = 0; k < 4; k++)
            {
                Box(new DVec3(x, -0.45 + k * 0.1, 0.06 + k * 0.04), axes, new DVec3(0.42, 0.07, 0.01), webbing);
                Box(new DVec3(x, -0.565 - k * 0.012, 0.15 + k * 0.12), axes, new DVec3(0.42, 0.01, 0.08), webbing);
            }
            var outside = x > 0 ? 0.25 : -0.25;
            Material = Mat.Brushed;
            Tube(new DVec3(x + outside, -0.45, 0.32), new DVec3(x + outside, -0.15, 0.3), 0.015, alu);
            Tube(new DVec3(x + outside, -0.15, 0.3), new DVec3(x + outside, -0.15, 0.2), 0.015, alu);
            Material = Mat.Plain;
            Box(new DVec3(x, -0.2, 0.28), axes, new DVec3(0.42, 0.04, 0.012), Color(0.85, 0.82, 0.75, Finish.Matte)); // ceinture
        }

        // Console de commande et poignée en T entre les sièges.
        Material = Mat.Brushed;
        Tube(new DVec3(0.0, 0.35, 0.0), new DVec3(0.0, 0.42, 0.72), 0.025, alu);
        Material = Mat.Plain;
        Box(new DVec3(0.0, 0.45, 0.85), axes, new DVec3(0.46, 0.1, 0.3), dark);
        foreach (var (cx, cz) in new[] { (-0.12, 0.92), (0.0, 0.92), (0.12, 0.92), (-0.12, 0.8), (0.12, 0.8) })
            Lathe([(0.035, 0.0), (0.035, 0.01)], white, segs: 12, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, -DVec3.UnitY),
                offset: new DVec3(cx, 0.395, cz));
        Box(new DVec3(0.0, 0.396, 0.71), axes, new DVec3(0.3, 0.005, 0.03), Color(1.0, 0.75, 0.2, Finish.Emissive));
        Material = Mat.Brushed;
        Tube(new DVec3(0.0, 0.05, 0.05), new DVec3(0.0, 0.05, 0.32), 0.02, dark);
        Tube(new DVec3(-0.06, 0.05, 0.33), new DVec3(0.06, 0.05, 0.33), 0.022, dark);

        // Batteries sous capot blanc (radiateurs miroirs) à l'avant.
        Material = Mat.Plain;
        Box(new DVec3(0.0, 1.25, 0.12), axes, new DVec3(1.0, 0.45, 0.22), white);
        foreach (var x in new[] { -0.25, 0.25 })
            Box(new DVec3(x, 1.25, 0.235), axes, new DVec3(0.4, 0.35, 0.01), Color(0.85, 0.87, 0.9, Finish.Metal));

        // Antenne grand gain parapluie (rayons et grillage) sur mât, à l'avant droit.
        Material = Mat.Brushed;
        Tube(new DVec3(0.38, 1.0, 0.0), new DVec3(0.38, 1.0, 1.45), 0.02, alu);
        var dish = new DVec3(0.38, 1.0, 1.45);
        var aim = DQuat.FromTo(DVec3.UnitY, new DVec3(0.0, 0.5, 1.0).Normalized());
        Lathe([(0.0, 0.16), (0.2, 0.12), (0.48, 0.0)], Color(0.95, 0.95, 0.92, Finish.Matte), segs: 24, offset: dish, rotation: aim);
        for (var k = 0; k < 10; k++)
        {
            var a = k * Math.PI * 0.2;
            Tube(dish + aim.Rotate(new DVec3(0.0, 0.16, 0.0)), dish + aim.Rotate(new DVec3(Math.Cos(a) * 0.49, -0.005, Math.Sin(a) * 0.49)), 0.006, alu);
        }
        // Antenne hélicoïdale basse fréquence, à gauche.
        Tube(new DVec3(-0.45, 0.9, 0.0), new DVec3(-0.45, 0.9, 0.9), 0.015, alu);
        Lathe([(0.05, 0.9), (0.05, 1.25), (0.0, 1.3)], white, segs: 12, caps: true, offset: new DVec3(-0.45, 0.9, 0.0),
            rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitZ));
        // Caméra de télévision et son mât.
        Tube(new DVec3(-0.38, 1.05, 0.0), new DVec3(-0.38, 1.05, 0.95), 0.02, alu);
        Material = Mat.Plain;
        Box(new DVec3(-0.38, 1.12, 1.05), axes, new DVec3(0.16, 0.3, 0.16), white);
        Lathe([(0.04, 0.0), (0.05, 0.12)], dark, segs: 12, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitY),
            offset: new DVec3(-0.38, 1.27, 1.05));

        // Porte-outils à l'arrière : pelle, râteau, marteau, sacs d'échantillons.
        Box(new DVec3(0.0, -1.32, 0.18), axes, new DVec3(1.0, 0.3, 0.32), alu);
        Material = Mat.Brushed;
        foreach (var x in new[] { -0.35, -0.15, 0.1 })
            Tube(new DVec3(x, -1.45, 0.05), new DVec3(x + 0.05, -1.5, 0.95), 0.012, alu);
        Material = Mat.Plain;
        Box(new DVec3(0.3, -1.42, 0.42), axes, new DVec3(0.25, 0.12, 0.2), Color(0.9, 0.88, 0.8, Finish.Matte));
        Box(new DVec3(-0.32, -1.5, 0.95), axes, new DVec3(0.14, 0.05, 0.05), dark);
    }

    /// <summary>Toile de drapeau (plan XY, deux faces) : 13 bandes rouges et blanches, canton bleu.</summary>
    private void FlagCloth(Part p)
    {
        double w = p.SizeX, h = p.SizeY;
        var red = Color(0.75, 0.1, 0.12, Finish.Matte);
        var white = Color(0.95, 0.95, 0.95, Finish.Matte);
        var blue = Color(0.1, 0.15, 0.45, Finish.Matte);
        void Quad(double x0, double y0, double x1, double y1, uint c)
        {
            foreach (var side in new[] { 1.0, -1.0 })
            {
                var n = new DVec3(0.0, 0.0, side);
                var z = side * 0.003;
                var a = AddVertex(new DVec3(x0, y0, z), n, c, 0f, 0f, -1f, Mat.Plain);
                var b = AddVertex(new DVec3(x1, y0, z), n, c, 0f, 0f, -1f, Mat.Plain);
                var cc = AddVertex(new DVec3(x1, y1, z), n, c, 0f, 0f, -1f, Mat.Plain);
                var d = AddVertex(new DVec3(x0, y1, z), n, c, 0f, 0f, -1f, Mat.Plain);
                if (side > 0)
                {
                    AddTriangle(a, b, cc);
                    AddTriangle(a, cc, d);
                }
                else
                {
                    AddTriangle(a, cc, b);
                    AddTriangle(a, d, cc);
                }
            }
        }
        var stripe = h / 13.0;
        for (var i = 0; i < 13; i++)
        {
            var y0 = h * 0.5 - (i + 1) * stripe;
            // Bandes du haut : à droite du canton seulement.
            var x0 = i < 7 ? -w * 0.5 + w * 0.4 : -w * 0.5;
            Quad(x0, y0, w * 0.5, y0 + stripe, i % 2 == 0 ? red : white);
        }
        Quad(-w * 0.5, h * 0.5 - 7 * stripe, -w * 0.5 + w * 0.4, h * 0.5, blue);
    }

    public static PartModel Build(Part p)
    {
        var m = new PartModel();
        var metal = p.Metallic >= 0.5;
        var body = Color(p.Cr, p.Cg, p.Cb, metal ? Finish.Metal : Finish.Paint);
        var accent = p.Ar >= 0f
            ? Color(p.Ar, p.Ag, p.Ab)
            : Color(p.Cr * 0.45, p.Cg * 0.45, p.Cb * 0.45, Finish.Matte);
        var h = p.Height * 0.5;
        m.Material = p.Pattern switch
        {
            "foam" => Mat.Foam,
            "orbiter" => Mat.Orbiter,
            "avion" => Mat.Airframe,
            _ => metal ? Mat.Brushed : Mat.Panels,
        };

        if (p.Pattern == "lrv")
        {
            m.Material = Mat.Brushed;
            m.Rover(p);
            return m;
        }

        if (p.Pattern == "drapeau")
        {
            m.Material = Mat.Plain;
            m.FlagCloth(p);
            return m;
        }

        if (m.Colony(p, body, accent))
            return m;

        if (p.Shape == "wing" || (p.Shape == "box" && p.Module<AeroSurfaceModule>() is not null))
        {
            m.Wing(p, body, accent);
            return m;
        }

        if (p.Shape == "box")
        {
            if (p.Module<AntennaModule>() is { } antenna)
                m.Antenna(p, antenna, body);
            else if (p.Module<ParachuteModule>() is not null)
                m.ChuteCanister(p, body);
            else if (p.Module<RcsModule>() is not null)
                m.RcsBlock(p, body);
            else if (p.Leg)
                m.LandingLeg(p, body);
            else if (p.Module<WheelModule>() is { } wheelModule)
            {
                if (wheelModule.Motor > 0.0)
                {
                    // Roue de rover : platine de fixation boulonnée contre le châssis (la suspension est dessinée à part).
                    m.Material = Mat.Brushed;
                    var plate = Color(0.28, 0.29, 0.32, Finish.Metal);
                    m.RoundedBox(new DVec3(-p.SizeX * 0.3, 0.0, 0.0), Axes, new DVec3(p.SizeX * 0.25, p.SizeY * 0.9, p.SizeZ * 0.9), 0.02, plate);
                    foreach (var y in new[] { -0.3, 0.3 })
                        foreach (var z in new[] { -0.3, 0.3 })
                            m.Lathe([(0.02, 0.0), (0.02, 0.02)], Steel, segs: 8, caps: true, rotation: DQuat.FromTo(DVec3.UnitY, DVec3.UnitX),
                                offset: new DVec3(-p.SizeX * 0.17, y * p.SizeY, z * p.SizeZ));
                }
                else
                {
                    var gearSize = new DVec3(p.SizeX, p.SizeY, p.SizeZ) * 0.6;
                    m.RoundedBox(DVec3.Zero, Axes, gearSize, Math.Min(gearSize.X, Math.Min(gearSize.Y, gearSize.Z)) * 0.24, body);
                }
            }
            else if (p.Module("intake") is not null)
                m.RadialIntake(p, body);
            else if (p.SizeZ < 0.12 * Math.Min(p.SizeX, p.SizeY))
                m.Panel(p, body);
            else
                m.Box(DVec3.Zero, Axes, new DVec3(p.SizeX, p.SizeY, p.SizeZ), body);
            return m;
        }

        // Moteur du joueur (éditeur de moteurs) : plaque de poussée et ses chambres.
        if (p.Custom && p.Plate > 0.0 && p.Nozzles.Count > 0 && p.Module<EngineModule>() is not null)
        {
            m.CustomEngine(p, body);
            return m;
        }
        // Pièce du joueur (éditeur de pièces) : son profil, sa section, sa verrière.
        if (p.Custom && p.RadialProfile.Count >= 2)
        {
            m.CustomShape(p, body);
            return m;
        }

        var engine = p.Module<EngineModule>();
        if (engine is { AirBreathing: true })
            m.JetEngine(p, body);
        else if (engine is not null && p.Module<TankModule>() is not null)
            m.SolidBooster(p, body, accent);
        else if (engine is not null)
            m.LiquidEngine(p, body);
        else if (p.Module<HeatshieldModule>() is not null)
            m.Heatshield(p);
        else if (p.Pattern == "drogue")
            m.DockingDrogue(p, body);
        else if (p.Pattern == "cm_cover")
            m.CmParachuteCover(p, body);
        else if (p.Module<DockingPortModule>() is not null)
            m.DockingPort(p, body);
        else if (p.Module<FairingModule>() is not null)
            m.FairingBase(p, body, accent);
        else if (p.Module<DecouplerModule>() is not null)
            m.Decoupler(p, body, accent);
        else if (p.Module<CockpitModule>() is { } cockpit && cockpit.Look.Normalized().Y > 0.7)
            m.PlaneCockpit(p, cockpit, body);
        else if (p.Module<CockpitModule>() is { } capsule && p.RadiusTop < p.Radius * 0.8)
            m.Capsule(p, capsule, body, accent);
        else if (p.RadialProfile.Count >= 2)
            m.CustomRadial(p, body);
        else if (p.Profile == "ogive")
            m.Ogive(p, body);
        else if (p.Module("intake") is not null)
            m.Intake(p, body);
        else if (p.Module<TankModule>() is not null)
            m.Tank(p, body, accent);
        else
            m.Lathe([(p.Radius * 0.97, -h), (p.Radius, -h + Bevel(p)), (p.RadiusTop, h - Bevel(p)), (p.RadiusTop * 0.97, h)], body, caps: true);
        return m;
    }

    public static readonly (DVec3 X, DVec3 Y, DVec3 Z) Axes = (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ);

    private static double Bevel(Part p) => Math.Min(0.06, p.Height * 0.08);

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private void Tank(Part p, uint body, uint accent)
    {
        var h = p.Height * 0.5;
        var band = Math.Min(0.18, p.Height * 0.05);
        if (p.Pattern == "avion")
        {
            // Tronçon de fuselage : peau lisse (panneaux et rivets au shader), trappes,
            // antennes et feu anticollision ; pas de cerclages de fusée.
            Lathe([(p.Radius, -h), (p.RadiusTop, h)], body, caps: true, segs: 40, smooth: true);
            AirframeDetails(p);
            return;
        }
        if (p.RadialProfile.Count >= 2)
            CustomRadial(p, body);
        else
            Lathe([(p.Radius * 0.97, -h), (p.Radius, -h + 0.03), (p.RadiusTop, h - 0.03), (p.RadiusTop * 0.97, h)], body, caps: true);
        RocketTankDetails(p, h, band);

        // Anneaux de jonction en haut et en bas, et cerclages intermédiaires.
        var ring = Color(0.42, 0.43, 0.45, Finish.Metal);
        Band(-h + band * 0.5 + 0.03, band, p.Radius * 1.012, ring);
        Band(h - band * 0.5 - 0.03, band, p.RadiusTop * 1.012, ring);
        var spacing = Math.Max(2.5, p.Radius * 2.5);
        var count = (int)Math.Floor(p.Height / spacing);
        for (var i = 1; i < count; i++)
        {
            var y = -h + p.Height * i / count;
            var r = Lerp(p.Radius, p.RadiusTop, (y + h) / p.Height);
            Band(y, band * 0.5, r * 1.006, accent);
        }

        // Conduite d'ergols le long du flanc (les grands réservoirs).
        if (p.Height > 4.0 && p.Radius > 0.9)
        {
            var r = p.Radius * 1.03 + 0.08;
            Lathe([(0.09, -h + band), (0.09, h - band)], Color(0.6, 0.6, 0.62, Finish.Metal), segs: 10,
                offset: new DVec3(r, 0.0, 0.0));
        }
    }

    /// <summary>Oublie le modèle d'une pièce (pièce perso réenregistrée : il sera refait).</summary>
    public static void Forget(string id)
    {
        lock (CacheLock)
        {
            Cache.Remove(id);
            GroundCache.Remove(id);
        }
    }

    /// <summary>
    /// Pièce perso : révolution de son profil, section aplatie en hauteur (+Z, le dos d'un
    /// cockpit d'avion) et verrière en demi-ellipsoïde posée sur le dos.
    /// </summary>
    private void CustomShape(Part p, uint body)
    {
        var start = Positions.Count;
        CustomRadial(p, body);
        var f = p.Flatten;
        if (f < 0.999)
            for (var i = start; i < Positions.Count; i++)
            {
                var (q, n) = (Positions[i], Normals[i]);
                Positions[i] = new DVec3(q.X, q.Y, q.Z * f);
                Normals[i] = new DVec3(n.X, n.Y, n.Z / f).Normalized();
            }
        CustomFittings(p, f);
        if (p.Canopy.Length <= 0.0)
            return;

        double RadiusAt(double y)
        {
            var t = y / p.Height;
            var pr = p.RadialProfile;
            if (t <= pr[0].Height)
                return pr[0].Radius * p.Radius;
            for (var i = 1; i < pr.Count; i++)
                if (t <= pr[i].Height)
                {
                    var k = pr[i].Height - pr[i - 1].Height > 1e-9 ? (t - pr[i - 1].Height) / (pr[i].Height - pr[i - 1].Height) : 1.0;
                    return Lerp(pr[i - 1].Radius, pr[i].Radius, k) * p.Radius;
                }
            return pr[^1].Radius * p.Radius;
        }
        var (cy, length, height) = p.Canopy;
        var half = Math.Min(RadiusAt(cy) * 0.62, 0.9);
        var glass = Color(0.16, 0.2, 0.26, Finish.Glass);
        var keep = Material;
        Material = Mat.Plain;
        var bubble = Glass ??= new PartModel { Material = Mat.Canopy };
        const int nu = 16, nv = 12;
        DVec3 Point(int i, int j)
        {
            var t = -1.0 + 2.0 * i / nu;                    // −1 arrière … +1 avant
            var a = Math.PI * j / nv;
            var s = Math.Sqrt(Math.Max(0.0, 1.0 - t * t));
            var y = cy + t * length * 0.5;
            var rail = RadiusAt(y) * f * 0.55;
            var top = RadiusAt(cy) * f + height;
            return new DVec3(Math.Cos(a) * half * s, y, rail + Math.Sin(a) * (top - rail) * s);
        }
        for (var i = 0; i < nu; i++)
            for (var j = 0; j < nv; j++)
            {
                var (a, b, c, d) = (Point(i, j), Point(i + 1, j), Point(i + 1, j + 1), Point(i, j + 1));
                var n = (b - a).Cross(d - a);
                if (n.LengthSquared() < 1e-12)
                    n = (c - a).Cross(d - b);
                n = n.Normalized();
                if (n.Z < 0.0 && Math.Abs(n.Z) > Math.Abs(n.X))
                    n = -n;
                var k = bubble.Positions.Count;
                bubble.Vertex(a, n, glass); bubble.Vertex(b, n, glass); bubble.Vertex(c, n, glass); bubble.Vertex(d, n, glass);
                bubble.Quad(k, k + 1, k + 2, k + 3);
            }
        Material = keep;
    }

    /// <summary>
    /// Équipements visibles d'une pièce perso : bouclier ablatif sous le fond, blocs RCS à
    /// 45° sur le flanc, couvercle du parachute au sommet.
    /// </summary>
    private void CustomFittings(Part p, double flatten)
    {
        var h = p.Height * 0.5;
        var pr = p.RadialProfile;
        var keep = Material;
        if (p.Module<HeatshieldModule>() is { } shield)
        {
            var r = pr[0].Radius * p.Radius;
            var thick = Math.Clamp(shield.Capacity / Math.Max(Math.PI * r * r * 1500.0, 1e-6), 0.01, 0.1);
            Material = Mat.Ablator;
            Lathe([(r * 0.98, -h - thick), (r * 1.01, -h - thick * 0.4), (r * 1.01, -h + 0.01)], Color(0.32, 0.24, 0.16, Finish.Matte),
                segs: 48, caps: true);
        }
        if (p.Module<RcsModule>() is { Thrust: > 0.0 })
        {
            // Aux trois quarts de la hauteur, sur le profil.
            var t = 0.25;
            var k = 1;
            while (k < pr.Count - 1 && pr[k].Height < t)
                k++;
            var (a, b) = (pr[k - 1], pr[k]);
            var u = b.Height - a.Height > 1e-9 ? (t - a.Height) / (b.Height - a.Height) : 0.0;
            var r = Lerp(a.Radius, b.Radius, Math.Clamp(u, 0.0, 1.0)) * p.Radius;
            var size = Math.Clamp(p.Radius * 0.12, 0.08, 0.3);
            Material = Mat.Brushed;
            for (var i = 0; i < 4; i++)
            {
                var ang = Math.PI / 4.0 + i * Math.PI / 2.0;
                var dir = new DVec3(Math.Cos(ang), 0.0, Math.Sin(ang) * flatten).Normalized();
                var at = new DVec3(Math.Cos(ang) * r, t * p.Height, Math.Sin(ang) * r * flatten) + dir * size * 0.25;
                Box(at, (DVec3.UnitY.Cross(dir), DVec3.UnitY, dir), new DVec3(size, size, size * 0.5), Color(0.55, 0.56, 0.58, Finish.Metal));
            }
        }
        if (p.Module<ParachuteModule>() is not null && pr[^1].Radius * p.Radius > 0.12)
        {
            var r = pr[^1].Radius * p.Radius * 0.8;
            Material = Mat.Plain;
            Lathe([(r, h), (r, h + 0.06), (r * 0.6, h + 0.12)], Color(0.85, 0.5, 0.15, Finish.Matte), segs: 32, caps: true);
        }
        Material = keep;
    }

    /// <summary>
    /// Moteur perso : plaque de poussée en haut, puis sous elle, pour chaque tuyère de
    /// <see cref="Part.Nozzles"/>, une chambre, son col et sa cloche jusqu'à la sortie (bas de la pièce).
    /// </summary>
    private void CustomEngine(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var plate = Math.Min(p.Plate, p.Height * 0.5);
        var metalDark = Color(0.24, 0.24, 0.26, Finish.Metal);
        Lathe([(p.Radius * 0.98, h), (p.Radius, h - 0.03), (p.Radius, h - plate + 0.03), (p.Radius * 0.96, h - plate)], body, caps: true, segs: 48);
        var length = p.Height - plate;
        var keep = Material;
        foreach (var (exitPos, exit) in p.Nozzles)
        {
            var offset = new DVec3(exitPos.X, 0.0, exitPos.Z);
            var top = h - plate;
            var chamberR = Math.Max(exit * 0.32, 0.05);
            var throat = top - length * 0.3;
            Material = Mat.Brushed;
            Lathe([(chamberR * 0.8, top), (chamberR, top - length * 0.05), (chamberR, throat + length * 0.06), (chamberR * 0.55, throat)],
                metalDark, segs: 18, offset: offset);
            Material = keep;
            Bell(offset, throat, -h, chamberR * 0.55, exit, body, p.Nozzles.Count > 6 ? 16 : 24);
        }
        Material = keep;
    }

    /// <summary>Révolution d'un profil normalisé déclaré dans le JSON de la pièce.</summary>
    private void CustomRadial(Part p, uint color)
    {
        var profile = p.RadialProfile
            .Select(q => (Math.Max(0.0, q.Radius) * p.Radius, q.Height * p.Height))
            .ToList();
        Lathe(profile, color, caps: true, segs: 48, smooth: true);
    }

    /// <summary>
    /// Équipements d'un tronçon de fuselage d'avion : trappes de visite (plaques un peu
    /// plus sombres), antenne lame sur le dos, feu anticollision rouge sous le ventre,
    /// prises statiques.
    /// </summary>
    private void AirframeDetails(Part p)
    {
        var h = p.Height * 0.5;
        var r = Math.Max(p.Radius, p.RadiusTop);
        var keep = Material;
        Material = Mat.Plain;
        var hatch = Color(0.62, 0.64, 0.67, Finish.Paint);
        var dark = Color(0.2, 0.2, 0.22, Finish.Metal);
        // Trappes de visite sur les flancs (repère : Y axe, dos = +Z).
        foreach (var side in new[] { -1.0, 1.0 })
            for (var y = -h + 0.6; y < h - 0.5; y += 1.4)
            {
                var a = side * 0.95;
                var n = new DVec3(Math.Sin(a), 0.0, Math.Cos(a));
                Box(n * (r + 0.004) + DVec3.UnitY * y, (DVec3.UnitY.Cross(n), DVec3.UnitY, n), new DVec3(0.32, 0.42, 0.01), hatch);
            }
        // Antenne lame sur le dos, feu anticollision sous le ventre.
        if (p.Height > 1.5)
        {
            Box(new DVec3(0.0, h * 0.3, r + 0.1), Axes, new DVec3(0.015, 0.22, 0.2), dark);
            Box(new DVec3(0.0, -h * 0.2, -r - 0.03), Axes, new DVec3(0.07, 0.12, 0.05), Color(1.0, 0.1, 0.05, Finish.Emissive));
        }
        Material = keep;
    }

    /// <summary>
    /// Équipements extérieurs d'un réservoir de fusée : gaine de câbles (raceway) sur toute
    /// la hauteur avec ses colliers, conduite d'ergols, raidisseurs verticaux près des
    /// jonctions, prises de remplissage et de mise à l'air.
    /// </summary>
    private void RocketTankDetails(Part p, double h, double band)
    {
        var r = Math.Max(p.Radius, p.RadiusTop);
        if (r < 0.4 || p.Height < 1.0)
            return;
        var keep = Material;
        Material = Mat.Brushed;
        var tray = Color(0.7, 0.7, 0.72, Finish.Metal);
        var dark = Color(0.25, 0.25, 0.27, Finish.Metal);
        // Gaine de câbles à 30°, colliers tous les 0,8 m.
        var a = Math.PI / 6.0;
        var n = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
        var t = DVec3.UnitY.Cross(n);
        var w = Math.Clamp(r * 0.12, 0.06, 0.25);
        Box(n * (r + w * 0.3), (t, DVec3.UnitY, n), new DVec3(w, p.Height - band * 2.0, w * 0.6), tray);
        for (var y = -h + band + 0.4; y < h - band - 0.2; y += 0.8)
            Box(n * (r + w * 0.3) + DVec3.UnitY * y, (t, DVec3.UnitY, n), new DVec3(w * 1.25, 0.04, w * 0.75), dark);
        // Raidisseurs près des jonctions (courtes nervures verticales).
        for (var i = 0; i < 24; i++)
        {
            var b = 2.0 * Math.PI * i / 24.0;
            var m = new DVec3(Math.Cos(b), 0.0, Math.Sin(b));
            foreach (var y in new[] { -h + band + 0.25, h - band - 0.25 })
                Box(m * (r + 0.01) + DVec3.UnitY * y, (DVec3.UnitY.Cross(m), DVec3.UnitY, m), new DVec3(0.03, 0.45, 0.02), dark);
        }
        // Prises de remplissage et de mise à l'air (bas et haut, côté opposé à la gaine).
        var o = -n;
        Lathe([(w * 0.6, -0.04), (w * 0.6, 0.04)], dark, segs: 10, caps: true, offset: o * (r + 0.03) + DVec3.UnitY * (-h + band + 0.5),
            rotation: DQuat.FromTo(DVec3.UnitY, o));
        Lathe([(w * 0.45, -0.04), (w * 0.45, 0.04)], dark, segs: 10, caps: true, offset: o * (r + 0.03) + DVec3.UnitY * (h - band - 0.5),
            rotation: DQuat.FromTo(DVec3.UnitY, o));
        Material = keep;
    }

    private void SolidBooster(Part p, uint body, uint accent)
    {
        var h = p.Height * 0.5;
        var nozzleH = Math.Min(p.Height * 0.1, p.Radius * 1.4);
        var bottom = -h + nozzleH;
        Lathe([(p.Radius * 0.9, bottom), (p.Radius, bottom + 0.1), (p.RadiusTop, h - 0.04), (p.RadiusTop * 0.97, h)], body, caps: true);

        // Joints de segments et jupe arrière.
        for (var i = 1; i < 4; i++)
            Band(Lerp(bottom, h, i / 4.0), Math.Min(0.25, p.Height * 0.02), p.Radius * 1.01, accent);
        Lathe([(p.Radius * 1.08, bottom), (p.Radius * 1.02, bottom + nozzleH * 0.7)], accent, caps: false);

        Bell(DVec3.Zero, bottom, -h, p.Radius * 0.42, p.Radius * 0.78, Color(0.2, 0.19, 0.18, Finish.Matte), 28);
    }

    private void LiquidEngine(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var metalDark = Color(0.24, 0.24, 0.26, Finish.Metal);
        var pipe = Color(0.72, 0.6, 0.38, Finish.Metal); // cuivre des conduites

        // Structure de poussée : plaque puis cône vers les chambres.
        var plate = Math.Min(0.12, p.Height * 0.06);
        Lathe([(p.RadiusTop * 0.98, h), (p.RadiusTop, h - plate)], body, caps: true);
        var mountBottom = h - p.Height * 0.16;

        // Grappe : nombre lu dans la description (« grappe de 5 »), sinon selon la taille.
        var count = 1;
        var words = p.Description.ToLowerInvariant();
        var at = words.IndexOf("grappe de ", StringComparison.Ordinal);
        if (at >= 0 && int.TryParse(new string(words[(at + 10)..].TakeWhile(char.IsDigit).ToArray()), out var n) && n is > 1 and <= 9)
            count = n;
        else if (p.Radius >= 1.5)
            count = 5;

        var offsets = new List<(DVec3 Offset, double Exit)>();
        if (count == 1)
            offsets.Add((DVec3.Zero, p.Radius * 0.94));
        else
        {
            var ring = count - 1;
            var exit = Math.Min(p.Radius * 0.36, p.Radius * Math.Sin(Math.PI / ring) * 0.55);
            offsets.Add((DVec3.Zero, exit));
            for (var i = 0; i < ring; i++)
            {
                var a = 2.0 * Math.PI * i / ring + Math.PI / 4.0;
                offsets.Add((new DVec3(Math.Cos(a), 0.0, Math.Sin(a)) * (p.Radius - exit * 1.05), exit));
            }
        }

        Lathe([(p.RadiusTop, h - plate), (Math.Max(p.Radius * 0.35, offsets.Max(o => o.Offset.Length() + o.Exit * 0.3)), mountBottom)],
            metalDark, caps: true, segs: 24);

        foreach (var (offset, exit) in offsets)
        {
            var chamberTop = mountBottom;
            var throat = mountBottom - p.Height * 0.16;
            var chamberR = exit * 0.3;
            Lathe([(chamberR * 0.7, chamberTop), (chamberR, chamberTop - p.Height * 0.03), (chamberR, throat + p.Height * 0.04), (chamberR * 0.55, throat)],
                body, segs: 18, offset: offset);

            // Turbopompe et conduites le long de la chambre.
            var side = offset.LengthSquared() > 1e-6 ? offset.Normalized() : DVec3.UnitX;
            var pump = offset + side * (chamberR * 1.9);
            Lathe([(chamberR * 0.55, chamberTop - p.Height * 0.02), (chamberR * 0.55, throat + p.Height * 0.05)], metalDark, segs: 12, caps: true, offset: pump);
            Lathe([(chamberR * 0.18, chamberTop), (chamberR * 0.18, throat - p.Height * 0.03)], pipe, segs: 8,
                offset: offset + side.Cross(DVec3.UnitY).Normalized() * (chamberR * 1.2));

            Bell(offset, throat, -h, chamberR * 0.55, exit, body, count == 1 ? 32 : 22);

            // Vérins de cardan : deux tiges de la structure de poussée au col.
            var keep = Material;
            Material = Mat.Brushed;
            var tangent = side.Cross(DVec3.UnitY).Normalized();
            foreach (var dir in new[] { side, tangent })
            {
                var from = offset + dir * (chamberR * 2.2) + DVec3.UnitY * (mountBottom - 0.02);
                var to = offset + dir * (chamberR * 0.9) + DVec3.UnitY * (throat + p.Height * 0.02);
                var mid = (from + to) * 0.5;
                var axis = (from - to).Normalized();
                Lathe([(chamberR * 0.12, -(from - to).Length() * 0.5), (chamberR * 0.12, (from - to).Length() * 0.5)],
                    Color(0.62, 0.63, 0.66, Finish.Metal), segs: 8, caps: true, offset: mid, rotation: DQuat.FromTo(DVec3.UnitY, axis));
            }
            Material = keep;
        }
    }

    /// <summary>Cloche de tuyère : profil parabolique, extérieur métal, intérieur sombre, lèvre claire.</summary>
    private void Bell(DVec3 offset, double yThroat, double yExit, double rThroat, double rExit, uint outer, int segs)
    {
        const int slices = 8;
        // Profil en cloche : croissance rapide près du col, puis presque droite.
        var profile = new List<(double R, double Y)>();
        for (var i = 0; i <= slices; i++)
        {
            var t = (double)i / slices;
            profile.Add((rThroat + (rExit - rThroat) * (1.0 - Math.Pow(1.0 - t, 2.2)), Lerp(yThroat, yExit, t)));
        }

        var keep = Material;
        Material = Mat.Nozzle;
        Lathe(profile, outer, segs: segs, offset: offset);
        Material = Mat.Plain;
        var inside = profile.Select(q => (q.R * 0.97, q.Y)).ToList();
        Lathe(inside, Color(0.06, 0.05, 0.05, Finish.Matte), segs: segs, offset: offset, inward: true);
        // Raidisseurs de la cloche et lèvre de sortie.
        Material = Mat.Brushed;
        foreach (var t in new[] { 0.3, 0.6 })
        {
            var i = (int)(t * (profile.Count - 1));
            Band(profile[i].Y, 0.035 * Math.Max(rExit, 0.3), profile[i].R * 1.015, Color(0.5, 0.5, 0.53, Finish.Metal), offset, segs);
        }
        Band(yExit + 0.02, 0.04, rExit * 1.01, Color(0.55, 0.55, 0.58, Finish.Metal), offset, segs);
        Material = keep;
        Nozzles.Add(new Nozzle(offset + new DVec3(0.0, yExit, 0.0), rExit));
    }

    private void JetEngine(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var rIn = p.RadiusTop;
        var rOut = p.Radius;
        // Nacelle : lèvre d'entrée arrondie, corps, tuyère convergente.
        Lathe([
            (rIn * 0.86, h), (rIn * 0.98, h - 0.04), (rIn, h - p.Height * 0.1),
            (Lerp(rIn, rOut, 0.5), 0.0), (rOut, -h + p.Height * 0.2), (rOut * 0.82, -h),
        ], body, segs: 32);
        // Intérieur de l'entrée, soufflante et cône central.
        Lathe([(rIn * 0.86, h), (rIn * 0.84, h - p.Height * 0.12)], Color(0.1, 0.1, 0.11, Finish.Matte), segs: 32, inward: true);
        Disc(h - p.Height * 0.12, 0.0, rIn * 0.85, up: true, Color(0.2, 0.2, 0.22, Finish.Metal));
        Lathe([(rIn * 0.28, h - p.Height * 0.12), (rIn * 0.2, h - p.Height * 0.06), (0.0, h - p.Height * 0.02)],
            Color(0.75, 0.76, 0.78, Finish.Metal), segs: 20);
        for (var i = 0; i < 18; i++)
        {
            var a = 2.0 * Math.PI * i / 18.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var tangent = DVec3.UnitY.Cross(dir);
            var bladeY = (DVec3.UnitY + tangent * 0.6).Normalized();
            Box(dir * (rIn * 0.55) + DVec3.UnitY * (h - p.Height * 0.13), (dir, bladeY, bladeY.Cross(dir)),
                new DVec3(rIn * 0.56, 0.02, p.Height * 0.04), Color(0.45, 0.46, 0.5, Finish.Metal));
        }
        // Tuyère à volets (métal bleui par la chaleur) et anneau de post-combustion.
        var keepJet = Material;
        Material = Mat.Nozzle;
        var petals = Color(0.36, 0.33, 0.36, Finish.Metal);
        for (var i = 0; i < 16; i++)
        {
            var a = 2.0 * Math.PI * (i + 0.5) / 16.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var tangent = DVec3.UnitY.Cross(dir);
            var tilt = (DVec3.UnitY * 0.25 - dir * 0.05).Normalized();
            Box(dir * (rOut * 0.8) + DVec3.UnitY * (-h - p.Height * 0.04), (tangent, DVec3.UnitY, dir), new DVec3(rOut * 0.32, p.Height * 0.1, 0.015), petals);
        }
        Material = keepJet;
        Lathe([(rOut * 0.78, -h + p.Height * 0.06), (rOut * 0.72, -h + 0.02)], Color(0.5, 0.3, 0.18, Finish.Metal), segs: 32, inward: true);
        // Sortie : fond sombre et cône d'échappement.
        Disc(-h + 0.05, 0.0, rOut * 0.8, up: false, Color(0.08, 0.07, 0.07, Finish.Matte));
        Lathe([(rOut * 0.35, -h + 0.05), (0.02, -h - p.Height * 0.08)], Color(0.3, 0.28, 0.27, Finish.Metal), segs: 16);
        Nozzles.Add(new Nozzle(new DVec3(0.0, -h, 0.0), rOut * 0.8));
    }

    private void Intake(Part p, uint body)
    {
        var h = p.Height * 0.5;
        Lathe([(p.Radius, -h), (p.RadiusTop * 1.02, h - 0.06), (p.RadiusTop * 0.9, h)], body, segs: 32);
        Lathe([(p.RadiusTop * 0.9, h), (p.RadiusTop * 0.85, h - p.Height * 0.3)], Color(0.08, 0.08, 0.09, Finish.Matte), segs: 32, inward: true);
        Disc(h - p.Height * 0.3, 0.0, p.RadiusTop * 0.86, up: true, Color(0.12, 0.12, 0.13, Finish.Matte));
        Lathe([(p.RadiusTop * 0.45, h - p.Height * 0.3), (0.0, h + p.Height * 0.05)], Color(0.6, 0.6, 0.63, Finish.Metal), segs: 20);
    }

    /// <summary>
    /// Verrière d'avion (posée sur la cabine du poste IVA « avion ») : bulle de verre
    /// teinté en demi-ellipsoïde au-dessus des rails, arceaux et rails métalliques.
    /// </summary>
    private void Canopy(Part p, CockpitModule cockpit, Func<double, double> radiusAt)
    {
        var eye = cockpit.Eye;
        var seats = Math.Max(cockpit.Seats, 1);
        var half = seats == 1 ? 0.44 : Math.Abs(eye.X) + 0.48;
        var rail = eye.Z - 0.22;
        var (y0, y1) = (eye.Y - 0.55, eye.Y + 1.05);
        var top = eye.Z + 0.34;
        var cy = (y0 + y1) * 0.5;
        var ry = (y1 - y0) * 0.5;
        var glass = Color(0.16, 0.2, 0.26, Finish.Glass);
        var frame = Color(0.18, 0.18, 0.2, Finish.Metal);
        var keep = Material;
        Material = Mat.Plain;
        // La bulle va dans un maillage à part, dessiné dans la passe transparente.
        var bubble = Glass ??= new PartModel { Material = Mat.Canopy };
        // Demi-ellipsoïde : 16 tranches le long de l'axe, 12 pas d'un rail à l'autre.
        const int nu = 16, nv = 12;
        DVec3 Point(int i, int j)
        {
            var t = -1.0 + 2.0 * i / nu;                    // −1 arrière … +1 avant
            var a = Math.PI * j / nv;                       // 0 … π d'un rail à l'autre
            var s = Math.Sqrt(Math.Max(0.0, 1.0 - t * t * (t > 0 ? 1.0 : 0.85)));
            return new DVec3(Math.Cos(a) * half * s, cy + t * ry, rail + Math.Sin(a) * (top - rail) * s);
        }
        for (var i = 0; i < nu; i++)
            for (var j = 0; j < nv; j++)
            {
                var (a, b, c, d) = (Point(i, j), Point(i + 1, j), Point(i + 1, j + 1), Point(i, j + 1));
                var n = (b - a).Cross(d - a);
                if (n.LengthSquared() < 1e-12)
                    n = (c - a).Cross(d - b);
                n = n.Normalized();
                if (n.Z < 0.0 && Math.Abs(n.Z) > Math.Abs(n.X))
                    n = -n;
                var start = bubble.Positions.Count;
                bubble.Vertex(a, n, glass); bubble.Vertex(b, n, glass); bubble.Vertex(c, n, glass); bubble.Vertex(d, n, glass);
                bubble.Quad(start, start + 1, start + 2, start + 3);
            }
        // Arceaux (pare-brise et arceau principal) et rails.
        foreach (var t in new[] { 0.42, -0.25 })
        {
            var i = (int)Math.Round((t + 1.0) * 0.5 * nu);
            for (var j = 0; j < nv; j++)
            {
                var (a, b) = (Point(i, j), Point(i, j + 1));
                var mid = (a + b) * 0.5;
                var along = (b - a).Normalized();
                Box(mid + mid.Normalized() * 0.0 + new DVec3(0, 0, 0.005), (along, DVec3.UnitY, along.Cross(DVec3.UnitY)), new DVec3((b - a).Length() + 0.01, 0.05, 0.03), frame);
            }
        }
        foreach (var s in new[] { -1.0, 1.0 })
            Box(new DVec3(s * half, cy, rail), Axes, new DVec3(0.04, ry * 2.0, 0.04), frame);
        Material = keep;
    }

    /// <summary>
    /// Entrée d'air latérale (pièce radiale, +X vers l'extérieur, avant = +Y) : carénage
    /// effilé vers l'arrière, bouche rectangulaire à lèvres métalliques, conduit sombre en
    /// profondeur avec sa rampe inclinée, séparateur de couche limite sur entretoises.
    /// </summary>
    private void RadialIntake(Part p, uint body)
    {
        var (sx, sy, sz) = (p.SizeX, p.SizeY, p.SizeZ);
        var y0 = sy * 0.3;                         // plan de la bouche
        var t = Math.Min(sx, sz) * 0.09;           // épaisseur des lèvres
        // Carénage : corps puis queue effilée.
        RoundedBox(new DVec3(0.0, y0 - sy * 0.35, 0.0), Axes, new DVec3(sx, sy * 0.7, sz), Math.Min(sx, sz) * 0.14, body);
        RoundedBox(new DVec3(-sx * 0.12, -sy * 0.42, 0.0), Axes, new DVec3(sx * 0.76, sy * 0.16, sz * 0.8), Math.Min(sx, sz) * 0.1, body);
        var keep = Material;
        Material = Mat.Brushed;
        var lip = Color(0.66, 0.67, 0.7, Finish.Metal);
        RoundedBox(new DVec3(0.0, y0, sz * 0.5 - t * 0.5), Axes, new DVec3(sx + 0.01, 0.05, t), t * 0.3, lip);
        RoundedBox(new DVec3(0.0, y0, -sz * 0.5 + t * 0.5), Axes, new DVec3(sx + 0.01, 0.05, t), t * 0.3, lip);
        RoundedBox(new DVec3(sx * 0.5 - t * 0.5, y0, 0.0), Axes, new DVec3(t, 0.05, sz), t * 0.3, lip);
        RoundedBox(new DVec3(-sx * 0.5 + t * 0.5, y0, 0.0), Axes, new DVec3(t, 0.05, sz), t * 0.3, lip);
        // Lèvre elliptique visible dans la bouche : un panneau sombre arrondi donne
        // une vraie profondeur à l'entrée au lieu d'une ouverture carrée traversante.
        RoundedPanel(new DVec3(0.0, y0 + 0.012, 0.0), sx - 2.0 * t, sz - 2.0 * t,
            Math.Min(sx, sz) * 0.12, Color(0.035, 0.04, 0.05, Finish.Matte));
        // Séparateur de couche limite (côté fuselage) et ses entretoises.
        Box(new DVec3(-sx * 0.5 - 0.06, y0 - sy * 0.12, 0.0), Axes, new DVec3(0.015, sy * 0.45, sz * 1.08), lip);
        foreach (var z in new[] { -sz * 0.3, sz * 0.3 })
            Box(new DVec3(-sx * 0.5 - 0.03, y0 - sy * 0.15, z), Axes, new DVec3(0.06, 0.03, 0.03), lip);
        Material = Mat.Plain;
        var duct = Color(0.05, 0.05, 0.06, Finish.Matte);
        var depth = Math.Min(sy * 0.45, 0.6);
        // Conduit : parois intérieures sombres, fond noir, rampe inclinée sous le plafond.
        Box(new DVec3(0.0, y0 - depth * 0.5, sz * 0.5 - t - 0.005), Axes, new DVec3(sx - 2.0 * t, depth, 0.01), duct);
        Box(new DVec3(0.0, y0 - depth * 0.5, -sz * 0.5 + t + 0.005), Axes, new DVec3(sx - 2.0 * t, depth, 0.01), duct);
        Box(new DVec3(sx * 0.5 - t - 0.005, y0 - depth * 0.5, 0.0), Axes, new DVec3(0.01, depth, sz - 2.0 * t), duct);
        Box(new DVec3(-sx * 0.5 + t + 0.005, y0 - depth * 0.5, 0.0), Axes, new DVec3(0.01, depth, sz - 2.0 * t), duct);
        Box(new DVec3(0.0, y0 - depth, 0.0), Axes, new DVec3(sx - 2.0 * t, 0.01, sz - 2.0 * t), Color(0.02, 0.02, 0.02, Finish.Matte));
        var rampTilt = DQuat.FromAxisAngle(DVec3.UnitX, -0.35);
        Box(new DVec3(0.0, y0 - depth * 0.35, sz * 0.25), (rampTilt.Rotate(DVec3.UnitX), rampTilt.Rotate(DVec3.UnitY), rampTilt.Rotate(DVec3.UnitZ)),
            new DVec3(sx - 2.0 * t - 0.02, depth * 0.6, 0.01), Color(0.25, 0.25, 0.27, Finish.Metal));
        Material = keep;
    }

    private void Ogive(Part p, uint body)
    {
        var h = p.Height * 0.5;
        const int rings = 28;
        var profile = new List<(double R, double Y)>();
        for (var i = rings; i >= 0; i--)
        {
            var t = (double)i / rings; // 1 = base, 0 = pointe
            profile.Add((Lerp(p.RadiusTop, p.Radius, Math.Pow(t, 0.62)), h - t * p.Height));
        }
        Lathe(profile, body, caps: true, segs: 48, smooth: true);
    }

    /// <summary>
    /// Nez d'avion : fuseau effilé jusqu'à la pointe, verrière posée exactement sur les
    /// hublots de l'intérieur IVA, antenne et tube de Pitot.
    /// </summary>
    private void PlaneCockpit(Part p, CockpitModule cockpit, uint body)
    {
        var h = p.Height * 0.5;
        double RadiusAt(double y)
        {
            var t = Math.Clamp((y + h) / p.Height, 0.0, 1.0);
            return p.RadiusTop + (p.Radius - p.RadiusTop) * Math.Sqrt(Math.Max(0.0, 1.0 - Math.Pow(t, 2.4)));
        }
        var profile = new List<(double R, double Y)>();
        for (var i = 0; i <= 14; i++)
        {
            var y = -h + p.Height * i / 14.0;
            profile.Add((RadiusAt(y), y));
        }
        Lathe(profile, body, segs: 40, smooth: true, caps: true);

        if (cockpit.Style == "avion")
            Canopy(p, cockpit, RadiusAt);
        else
            CockpitWindows(p, cockpit, RadiusAt, bulge: 1.06);

        // Pointe : tube de Pitot ; antenne sur le dos.
        var keep = Material;
        Material = Mat.Brushed;
        Lathe([(0.025, h), (0.012, h + p.Height * 0.18)], Color(0.7, 0.7, 0.72, Finish.Metal), segs: 8);
        Box(new DVec3(0.0, -h + p.Height * 0.25, RadiusAt(-h + p.Height * 0.25) + 0.1), Axes, new DVec3(0.02, 0.25, 0.2),
            Color(0.25, 0.25, 0.27, Finish.Metal));
        Material = keep;
    }

    /// <summary>
    /// Hublots extérieurs posés sur les hublots de l'habitacle (mêmes angles et anneaux
    /// que CockpitInterior) : vitre bombée et cadre métallique.
    /// </summary>
    private void CockpitWindows(Part p, CockpitModule cockpit, Func<double, double> radiusAt, double bulge = 1.01)
    {
        var h = p.Height * 0.5;
        var y0 = -h + 0.15;
        var y1 = h - 0.05;
        var glass = Color(0.06, 0.09, 0.13, Finish.Glass);
        var frame = Color(0.3, 0.31, 0.33, Finish.Metal);
        var keep = Material;
        foreach (var (angle, halfWidth, ringLow, ringHigh) in cockpit.Windows)
        {
            var lo = y0 + (y1 - y0) * ringLow / 20.0;
            var hi = y0 + (y1 - y0) * ringHigh / 20.0;
            var start = (angle - halfWidth - 90.0) * Math.PI / 180.0;
            var sweep = 2.0 * halfWidth * Math.PI / 180.0;
            var segs = Math.Max(4, (int)(halfWidth / 4.0));

            // Vitre bombée : plus saillante au milieu de sa hauteur.
            var pane = new List<(double R, double Y)>();
            for (var i = 0; i <= 6; i++)
            {
                var y = lo + (hi - lo) * i / 6.0;
                var swell = 1.0 + (bulge - 1.0) * Math.Sin(Math.PI * i / 6.0);
                pane.Add((radiusAt(y) * 1.006 * swell, y));
            }
            Material = Mat.Plain;
            Lathe(pane, glass, segs: segs, smooth: true, start: start, sweep: sweep);

            // Cadre : montants latéraux et traverses haute et basse.
            Material = Mat.Brushed;
            var edge = pane.Select(q => (q.R * 1.01, q.Y)).ToList();
            Lathe(edge, frame, segs: 1, start: start - 0.02, sweep: 0.04);
            Lathe(edge, frame, segs: 1, start: start + sweep - 0.02, sweep: 0.04);
            foreach (var y in new[] { lo, hi })
                Lathe([(radiusAt(y) * 1.012, y - 0.025), (radiusAt(y) * 1.012, y + 0.025)], frame, segs: segs, start: start, sweep: sweep);
        }
        Material = keep;
    }

    private void Capsule(Part p, CockpitModule cockpit, uint body, uint accent)
    {
        var h = p.Height * 0.5;
        // Flancs légèrement bombés, épaulement, tunnel d'amarrage au sommet.
        var shoulder = h - p.Height * 0.12;
        var profile = new List<(double R, double Y)>();
        for (var i = 0; i <= 6; i++)
        {
            var t = i / 6.0;
            var r = Lerp(p.Radius, p.RadiusTop * 1.15, t) + Math.Sin(t * Math.PI) * p.Radius * 0.025;
            profile.Add((r, Lerp(-h + 0.05, shoulder, t)));
        }
        Lathe([(p.Radius * 0.96, -h), (p.Radius, -h + 0.05)], accent, segs: 40);
        Lathe(profile, body, segs: 40, smooth: true);
        Lathe([(p.RadiusTop * 1.15, shoulder), (p.RadiusTop, shoulder + 0.03), (p.RadiusTop, h - 0.04), (p.RadiusTop * 0.9, h)],
            Color(0.6, 0.61, 0.63, Finish.Metal), segs: 32, caps: true);

        // Hublots aux places de ceux de l'habitacle, écoutille à l'arrière.
        double RadiusAt(double y)
        {
            var t = Math.Clamp((y - (-h + 0.05)) / (shoulder - (-h + 0.05)), 0.0, 1.0);
            return Lerp(p.Radius, p.RadiusTop * 1.15, t) + Math.Sin(t * Math.PI) * p.Radius * 0.025;
        }
        CockpitWindows(p, cockpit, RadiusAt);
        Window(p, 180.0, Lerp(-h, shoulder, 0.5), 0.55, 0.7, Color(p.Cr * 0.75, p.Cg * 0.75, p.Cb * 0.75, Finish.Matte));

        // Blocs RCS sur le pourtour.
        for (var i = 0; i < 4; i++)
        {
            var a = Math.PI / 4.0 + i * Math.PI / 2.0;
            var y = Lerp(-h, shoulder, 0.82);
            var r = Lerp(p.Radius, p.RadiusTop * 1.15, 0.82) + 0.02;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            Box(dir * r + DVec3.UnitY * y, (DVec3.UnitY.Cross(dir), DVec3.UnitY, dir), new DVec3(0.16, 0.16, 0.06), accent);
        }
    }

    /// <summary>Hublot plat posé sur la coque, à l'azimut donné (0 = avant, −Z).</summary>
    private void Window(Part p, double azimuthDeg, double y, double width, double height, uint color)
    {
        var a = azimuthDeg * Math.PI / 180.0;
        var outward = new DVec3(Math.Sin(a), 0.0, -Math.Cos(a));
        var t = (y + p.Height * 0.5) / p.Height;
        var r = Lerp(p.Radius, p.RadiusTop, t);
        var slope = (p.Radius - p.RadiusTop) / p.Height;
        var normal = (outward + DVec3.UnitY * slope).Normalized();
        var up = (DVec3.UnitY - normal * normal.Y).Normalized();
        var right = up.Cross(normal);
        Box(outward * (r + 0.01) + DVec3.UnitY * y, (right, up, normal), new DVec3(width, height, 0.03), color);
    }

    private void Heatshield(Part p)
    {
        Material = Mat.Ablator;
        var h = p.Height * 0.5;
        var ablator = Color(p.Cr, p.Cg, p.Cb, Finish.Matte);
        Lathe([(p.RadiusTop * 0.98, h), (p.Radius, h - p.Height * 0.4), (p.Radius * 0.92, -h + p.Height * 0.15)], ablator, segs: 40);
        var dome = new List<(double R, double Y)>();
        for (var i = 0; i <= 6; i++)
        {
            var t = i / 6.0;
            dome.Add((p.Radius * 0.92 * Math.Cos(t * Math.PI / 2.0), -h + p.Height * 0.15 - p.Height * 0.15 * Math.Sin(t * Math.PI / 2.0)));
        }
        Lathe(dome, ablator, segs: 40, smooth: true);
        Disc(h, 0.0, p.RadiusTop * 0.98, up: true, Color(0.4, 0.4, 0.42, Finish.Metal));
    }

    private void DockingPort(Part p, uint body)
    {
        var h = p.Height * 0.5;
        Lathe([(p.Radius, -h), (p.Radius, -h + p.Height * 0.4), (p.RadiusTop, -h + p.Height * 0.5)], body, caps: true, segs: 32);
        // Anneau de capture et trois pétales de guidage.
        Band(-h + p.Height * 0.72, p.Height * 0.18, p.RadiusTop * 1.02, Color(0.82, 0.82, 0.84, Finish.Metal));
        Disc(-h + p.Height * 0.81, p.RadiusTop * 0.55, p.RadiusTop * 1.02, up: true, Color(0.25, 0.25, 0.27, Finish.Matte));
        for (var i = 0; i < 3; i++)
        {
            var a = 2.0 * Math.PI * i / 3.0;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var tilt = (DVec3.UnitY - dir * 0.35).Normalized();
            Box(dir * (p.RadiusTop * 0.8) + DVec3.UnitY * (h - p.Height * 0.05), (DVec3.UnitY.Cross(dir), tilt, tilt.Cross(DVec3.UnitY.Cross(dir))),
                new DVec3(p.RadiusTop * 0.55, p.Height * 0.45, 0.03), Color(0.7, 0.7, 0.72, Finish.Metal));
        }
    }

    /// <summary>
    /// Drogue d'amarrage Apollo (module lunaire) : entonnoir creusé dans le tunnel,
    /// lèvre métallique et trois verrous de capture pour la sonde du module de commande.
    /// La face d'accostage reste au sommet de la pièce (+Y).
    /// </summary>
    private void DockingDrogue(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var gorge = h - 0.18;
        var metal = Color(0.66, 0.67, 0.70, Finish.Metal);
        var dark = Color(0.12, 0.12, 0.14, Finish.Matte);
        // Tunnel peint comme la coque : jupe évasée au toit, fût, chanfrein.
        Lathe([(p.Radius * 1.20, -h), (p.Radius * 1.08, -h + 0.11), (p.Radius, -h + 0.22),
               (p.Radius, h - 0.08), (p.RadiusTop, h)], body, caps: false, segs: 48);
        Band(-h + 0.10, 0.05, p.Radius * 1.06, metal, segs: 48);
        // Anneau plat de la lèvre, du bord vers l'entonnoir.
        Disc(h + 0.002, p.RadiusTop * 0.66, p.RadiusTop * 0.99, up: true, metal, segs: 40);
        // Entonnoir : paroi inclinée vers la gorge, puis fond.
        Lathe([(p.RadiusTop * 0.66, h), (p.RadiusTop * 0.30, gorge)], dark, segs: 40, inward: true);
        Disc(gorge, 0.001, p.RadiusTop * 0.31, up: true, dark, segs: 40);
        // Trois verrous de capture sur la lèvre.
        for (var i = 0; i < 3; i++)
        {
            var a = 2.0 * Math.PI * i / 3.0 + 0.4;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var tangent = DVec3.UnitY.Cross(dir);
            Box(dir * (p.RadiusTop * 0.82) + DVec3.UnitY * (h - 0.05),
                (tangent, DVec3.UnitY, dir),
                new DVec3(p.RadiusTop * 0.30, 0.10, p.RadiusTop * 0.16), metal);
        }
    }

    /// <summary>Couverture du compartiment parachute : anneau conique blanc autour du
    /// tunnel du module de commande, qui ferme l'ouverture du modèle numérisé.</summary>
    private void CmParachuteCover(Part p, uint body)
    {
        var h = p.Height * 0.5;
        var metal = Color(0.70, 0.71, 0.72, Finish.Metal);
        Lathe([(p.Radius, -h), (p.Radius * 0.94, 0.0), (p.RadiusTop, h)], body, caps: false, segs: 48);
        Band(-h + 0.012, 0.024, p.Radius * 1.005, metal, segs: 48);
        Disc(h, p.RadiusTop * 0.998, p.RadiusTop, up: true, body, segs: 48);
        // Quatre attaches à la base de la jupe.
        for (var i = 0; i < 4; i++)
        {
            var a = 2.0 * Math.PI * i / 4.0 + 0.3;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            var tangent = DVec3.UnitY.Cross(dir);
            Box(dir * (p.Radius * 0.98) + DVec3.UnitY * (-h + 0.05),
                (tangent, DVec3.UnitY, dir),
                new DVec3(0.06, 0.05, 0.02), metal);
        }
    }

    private void FairingBase(Part p, uint body, uint accent)
    {
        var h = p.Height * 0.5;
        Lathe([(p.Radius, -h), (p.Radius, h - 0.05), (p.RadiusTop * 0.97, h)], accent, caps: true, segs: 40);
        Band(h - p.Height * 0.35, p.Height * 0.3, p.Radius * 1.012, body, segs: 40);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FairingModule, Tuple<int, PartModel>> Shells = new();

    /// <summary>
    /// Coque de coiffe : surface de révolution du profil (peinture claire), intérieur
    /// gris et deux lignes de séparation. Entière (cache par révision du profil) ou
    /// ouverte sur un secteur (<paramref name="start"/>, <paramref name="sweep"/>).
    /// </summary>
    public static PartModel Fairing(FairingModule f, Part part, double start = 0.0, double sweep = 2.0 * Math.PI)
    {
        var whole = sweep >= 2.0 * Math.PI - 1e-6 && f.Half == 0;
        if (whole && Shells.TryGetValue(f, out var cached) && cached.Item1 == f.Revision)
            return cached.Item2;

        var m = new PartModel();
        if (f.Profile.Count >= 2)
        {
            if (f.Half != 0)
                (start, sweep) = (f.Half > 0 ? -Math.PI / 2.0 : Math.PI / 2.0, Math.PI);
            var paint = Color(part.Cr, part.Cg, part.Cb);
        var segs = Math.Max(12, (int)(64 * sweep / (2.0 * Math.PI)));
            m.Lathe(f.Profile, paint, segs: segs, smooth: true, offset: f.Origin, start: start, sweep: sweep);
            var inside = f.Profile.Select(q => (q.R * 0.985, q.Y)).ToList();
            m.Lathe(inside, Color(0.55, 0.56, 0.58, Finish.Matte), segs: segs, smooth: true, offset: f.Origin, inward: true,
                start: start, sweep: sweep);

            // Lignes de séparation (plan XY de la base) : deux fines bandes sombres.
            var seam = f.Profile.Select(q => (q.R * 1.004, q.Y)).ToList();
            foreach (var at in new[] { Math.PI / 2.0, -Math.PI / 2.0 })
            {
                var rel = ((at - start) % (2.0 * Math.PI) + 2.0 * Math.PI) % (2.0 * Math.PI);
                if (rel <= sweep + 1e-6)
                    m.Lathe(seam, Color(0.15, 0.15, 0.17, Finish.Matte), segs: 1, smooth: true, offset: f.Origin,
                        start: at - 0.012, sweep: 0.024);
            }
        }
        if (whole)
            Shells.AddOrUpdate(f, Tuple.Create(f.Revision, m));
        return m;
    }

    private void Decoupler(Part p, uint body, uint accent)
    {
        var h = p.Height * 0.5;
        Lathe([(p.Radius, -h), (p.Radius, h - p.Height * 0.15), (p.RadiusTop * 0.96, h)], body, caps: true, segs: 32);
        Band(0.0, p.Height * 0.25, p.Radius * 1.01, Color(0.85, 0.75, 0.2)); // bande de séparation pyrotechnique
        // Raidisseurs verticaux (lisses) entre les cornières.
        var ribs = Math.Clamp((int)(p.Radius * 16.0), 12, 48);
        for (var i = 0; i < ribs; i++)
        {
            var a = 2.0 * Math.PI * i / ribs;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            Box(dir * (p.Radius * 1.004) + DVec3.UnitY * (p.Height * 0.25), (DVec3.UnitY.Cross(dir), DVec3.UnitY, dir),
                new DVec3(0.025, p.Height * 0.3, 0.02), body);
        }
        var n = Math.Clamp((int)(p.Radius * 8.0), 6, 24);
        for (var i = 0; i < n; i++)
        {
            var a = 2.0 * Math.PI * (i + 0.5) / n;
            var dir = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
            Box(dir * (p.Radius * 1.02) + DVec3.UnitY * (-h + p.Height * 0.2), (DVec3.UnitY.Cross(dir), DVec3.UnitY, dir),
                new DVec3(0.06, p.Height * 0.2, 0.04), accent);
        }
    }

    private void Wing(Part p, uint body, uint accent)
    {
        var span = p.SizeX;
        var root = p.SizeY;
        var tip = p.TipChord > 0.0 ? p.TipChord : (p.Shape == "wing" ? root : root);
        var sweep = p.Sweep;
        var thick = p.SizeZ;
        var tipThick = thick * Math.Clamp(tip / Math.Max(root, 0.01), 0.3, 1.0);
        var orbiter = p.Pattern == "orbiter";
        if (p.Pattern == "avion")
            Material = Mat.AirframeWing;
        var top = orbiter && p.Ar >= 0f ? Color(p.Ar, p.Ag, p.Ab) : body;
        var bottom = orbiter ? Color(p.Cr, p.Cg, p.Cb, Finish.Matte) : body;

        // Profil d'aile symétrique (NACA 00xx) du bord d'attaque au bord de fuite.
        const int n = 24;
        var control = p.Shape == "wing" ? p.Module<AeroSurfaceModule>() : null;
        var hasFlap = control is { IsControl: true };
        var x0 = -span * 0.5;
        var x1 = span * 0.5;
        var lead0 = root * 0.5;
        var lead1 = root * 0.5 - sweep;
        const double hingeFraction = 0.72;
        var hingeParameter = Math.Acos(1.0 - 2.0 * hingeFraction) / Math.PI;
        var hingeIndex = Math.Clamp((int)Math.Round(n * hingeParameter), 2, n - 2);
        var actualHingeParameter = hingeParameter;
        var hingeChord = Lerp(root, tip, 0.5);
        var hingeLead = Lerp(lead0, lead1, 0.5);
        var hinge = new DVec3(0.0, hingeLead - actualHingeParameter * hingeChord, 0.0);
        var flapModel = hasFlap ? new PartModel { Material = Material } : null;

        double Parameter(int i)
        {
            if (!hasFlap)
                return (double)i / n;
            if (i <= hingeIndex)
                return hingeParameter * i / hingeIndex;
            return hingeParameter + (1.0 - hingeParameter) * (i - hingeIndex) / (n - hingeIndex);
        }

        DVec3 Section(double x, double chord, double lead, double t, int i, int sideSign)
        {
            var u = Parameter(i);                            // 0 = attaque, 1 = fuite
            var c = 0.5 - 0.5 * Math.Cos(u * Math.PI);       // resserré aux bords
            var yt = 5.0 * (t / Math.Max(chord, 1e-6)) * (0.2969 * Math.Sqrt(c) - 0.126 * c - 0.3516 * c * c + 0.2843 * c * c * c - 0.1036 * c * c * c * c);
            return new DVec3(x, lead - c * chord, sideSign * yt * chord);
        }

        void Skin(PartModel destination, int from, int to, bool moving, int sideSign)
        {
            var start = destination.Positions.Count;
            var shift = moving ? hinge : DVec3.Zero;
            for (var i = from; i <= to; i++)
            {
                var a = Section(x0, root, lead0, thick, i, sideSign);
                var b = Section(x1, tip, lead1, tipThick, i, sideSign);
                var a2 = Section(x0, root, lead0, thick, Math.Min(i + 1, n), sideSign) - Section(x0, root, lead0, thick, Math.Max(i - 1, 0), sideSign);
                var normal = (b - a).Cross(a2).Normalized() * (sideSign > 0 ? 1.0 : -1.0);
                if (normal.Z * sideSign < 0.0)
                    normal = -normal;
                destination.Vertex(a - shift, normal, sideSign > 0 ? top : bottom);
                destination.Vertex(b - shift, normal, sideSign > 0 ? top : bottom);
                if (destination.Material == Mat.AirframeWing)
                {
                    // Corde (0 = attaque, 1 = fuite) pour le shader : bord d'attaque, longerons, gouverne.
                    var chordFraction = (float)(0.5 - 0.5 * Math.Cos(Parameter(i) * Math.PI));
                    destination.Tex[^2] = (chordFraction, 0f, -1f);
                    destination.Tex[^1] = (chordFraction, 1f, -1f);
                }
            }
            for (var i = from; i < to; i++)
            {
                var k = start + (i - from) * 2;
                destination.Quad(k, k + 2, k + 3, k + 1);
            }
        }

        foreach (var sideSign in new[] { 1, -1 })
        {
            if (hasFlap)
            {
                Skin(this, 0, hingeIndex, false, sideSign);
                Skin(flapModel!, hingeIndex, n, true, sideSign);
            }
            else
                Skin(this, 0, n, false, sideSign);
        }
        // Flancs d'emplanture et de saumon.
        void WingEnd(PartModel destination, int from, int to, bool moving, double x, double chord, double lead, double t, double sign)
        {
            var start = destination.Positions.Count;
            var shift = moving ? hinge : DVec3.Zero;
            for (var i = from; i <= to; i++)
            {
                destination.Vertex(Section(x, chord, lead, t, i, 1) - shift, DVec3.UnitX * sign, accent);
                destination.Vertex(Section(x, chord, lead, t, i, -1) - shift, DVec3.UnitX * sign, accent);
            }
            for (var i = from; i < to; i++)
            {
                var k = start + (i - from) * 2;
                destination.Quad(k, k + 2, k + 3, k + 1);
            }
        }
        foreach (var (x, chord, lead, t, sign) in new[] { (x0, root, lead0, thick, -1.0), (x1, tip, lead1, tipThick, 1.0) })
        {
            if (hasFlap)
            {
                WingEnd(this, 0, hingeIndex, false, x, chord, lead, t, sign);
                WingEnd(flapModel!, hingeIndex, n, true, x, chord, lead, t, sign);
            }
            else
                WingEnd(this, 0, n, false, x, chord, lead, t, sign);
        }

        if (hasFlap)
        {
            ControlHinge = hinge;
            ControlSurface = flapModel;
            // Charnières et petites plaques de renfort sur la partie fixe.
            var keep = Material;
            Material = Mat.Brushed;
            var metal = Color(0.54, 0.56, 0.6, Finish.Metal);
            for (var i = 0; i < 4; i++)
            {
                var x = Lerp(x0, x1, (i + 0.5) / 4.0);
                var frac = (x - x0) / Math.Max(span, 1e-6);
                var yy = Lerp(lead0, lead1, frac) - hingeParameter * Lerp(root, tip, frac);
                Box(new DVec3(x, yy, 0.0), Axes, new DVec3(span * 0.055, thick * 0.12, thick * 0.88), metal);
            }
            Material = keep;
        }

        // Feux de navigation en bout d'aile (avions) : un petit plot émissif.
        if (p.Shape == "wing" && !orbiter && span > 3.0)
            Box(new DVec3(x1 + 0.04, lead1 - tip * 0.3, 0.0), Axes, new DVec3(0.08, 0.15, 0.08), Color(1.0, 0.95, 0.85, Finish.Emissive));
    }

    /// <summary>
    /// Antennes (pièces radiales, +X vers l'extérieur) : fouet sur son embase, relais à
    /// disques empilés, ou parabole sur mât avec sa source au foyer.
    /// </summary>
    private void Antenna(Part p, AntennaModule antenna, uint body)
    {
        var outward = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
        var keep = Material;
        Material = Mat.Brushed;
        var metal = Color(0.72, 0.73, 0.76, Finish.Metal);
        Box(new DVec3(0.05, 0.0, 0.0), Axes, new DVec3(0.1, 0.18, 0.18), Color(0.3, 0.31, 0.33, Finish.Metal));
        if (antenna.Power < 1e10)
        {
            var length = p.SizeY;
            Lathe([(0.02, 0.0), (0.008, length)], metal, segs: 8, rotation: outward, offset: new DVec3(0.1, 0.0, 0.0));
            if (antenna.Relay)
                for (var i = 1; i <= 3; i++)
                    Lathe([(0.09, 0.0), (0.09, 0.015)], Color(0.85, 0.85, 0.88, Finish.Metal), segs: 12, caps: true, rotation: outward,
                        offset: new DVec3(0.1 + length * i / 4.0, 0.0, 0.0));
            else
                Lathe([(0.035, 0.0), (0.0, 0.06)], Color(0.15, 0.15, 0.16, Finish.Matte), segs: 8, rotation: outward,
                    offset: new DVec3(0.1 + length, 0.0, 0.0));
        }
        else
        {
            // Mât, puis paraboloïde ouvert vers l'extérieur (y = r²/4f) et source au foyer.
            var radius = Math.Max(p.SizeX, p.SizeZ) * 0.5;
            var mast = p.SizeY * 0.6;
            Lathe([(0.05, 0.0), (0.05, mast)], metal, segs: 8, rotation: outward, offset: new DVec3(0.1, 0.0, 0.0));
            var focal = radius * 0.45;
            var dish = new List<(double R, double Y)>();
            for (var i = 0; i <= 8; i++)
            {
                var r = radius * i / 8.0;
                dish.Add((r, r * r / (4.0 * focal)));
            }
            var at = new DVec3(0.1 + mast, 0.0, 0.0);
            Material = Mat.Plain;
            Lathe(dish, Color(0.92, 0.92, 0.9, Finish.Paint), segs: 28, smooth: true, rotation: outward, offset: at);
            Lathe(dish, Color(0.6, 0.6, 0.62, Finish.Paint), segs: 28, smooth: true, rotation: outward, offset: at, inward: true);
            Material = Mat.Brushed;
            Lathe([(0.02, 0.0), (0.02, focal)], metal, segs: 6, rotation: outward, offset: at);
            Lathe([(0.06, focal), (0.03, focal + 0.08)], Color(0.2, 0.2, 0.22, Finish.Metal), segs: 10, caps: true, rotation: outward, offset: at);
        }
        Material = keep;
    }

    private void ChuteCanister(Part p, uint body)
    {
        var r = Math.Min(p.SizeX, p.SizeZ) * 0.5;
        var h = p.SizeY * 0.5;
        Lathe([(r * 0.95, -h), (r, -h + 0.05), (r, h * 0.4)], Color(0.82, 0.82, 0.8, Finish.Paint), caps: true, segs: 20);
        var dome = new List<(double R, double Y)>();
        for (var i = 0; i <= 5; i++)
        {
            var t = i / 5.0;
            dome.Add((r * Math.Cos(t * Math.PI / 2.0), h * 0.4 + (h * 0.6) * Math.Sin(t * Math.PI / 2.0)));
        }
        Lathe(dome, body, segs: 20, smooth: true);
    }

    private void RcsBlock(Part p, uint body)
    {
        Box(DVec3.Zero, Axes, new DVec3(p.SizeX * 0.7, p.SizeY * 0.7, p.SizeZ * 0.8), body);
        var nozzle = Color(0.2, 0.2, 0.22, Finish.Metal);
        foreach (var dir in new[] { DVec3.UnitX, -DVec3.UnitX, DVec3.UnitY, -DVec3.UnitY })
        {
            var extent = Math.Abs(dir.X) > 0 ? p.SizeX * 0.35 : p.SizeY * 0.35;
            var q = DQuat.FromTo(DVec3.UnitY, dir);
            Lathe([(0.025, 0.0), (0.06, 0.09)], nozzle, segs: 10, offset: dir * extent, rotation: q);
        }
    }

    private void LandingLeg(Part p, uint body)
    {
        var h = p.SizeY * 0.5;
        var r = Math.Min(p.SizeX, p.SizeZ) * 0.25;
        Lathe([(r * 1.12, h), (r * 1.38, h - 0.08), (r * 1.38, h * 0.2), (r * 1.15, h * 0.12)], body, segs: 36, caps: true); // fourreau profilé
        Lathe([(r * 0.78, h * 0.2), (r * 0.95, h * 0.12), (r * 0.82, -h + 0.12), (r * 0.72, -h + 0.08)], Color(0.75, 0.76, 0.78, Finish.Metal), segs: 36); // piston poli
        Lathe([(r * 0.62, -h + 0.12), (r * 0.88, -h + 0.04), (r * 1.8, -h + 0.01), (r * 2.55, -h + 0.02), (r * 2.9, -h + 0.08), (r * 2.65, -h + 0.13)], Color(0.35, 0.36, 0.38, Finish.Metal), segs: 36, caps: true); // patin arrondi
    }

    private void Panel(Part p, uint body)
    {
        // Panneau : cellules sombres dans un cadre métallique.
        var frame = Color(0.7, 0.7, 0.72, Finish.Metal);
        Material = Mat.Solar;
        Box(DVec3.Zero, Axes, new DVec3(p.SizeX, p.SizeY, p.SizeZ * 0.6), body);
        Material = Mat.Brushed;
        foreach (var (c, s) in new[]
                 {
                     (new DVec3(0, p.SizeY * 0.5, 0), new DVec3(p.SizeX, 0.05, p.SizeZ)),
                     (new DVec3(0, -p.SizeY * 0.5, 0), new DVec3(p.SizeX, 0.05, p.SizeZ)),
                     (new DVec3(p.SizeX * 0.5, 0, 0), new DVec3(0.05, p.SizeY, p.SizeZ)),
                     (new DVec3(-p.SizeX * 0.5, 0, 0), new DVec3(0.05, p.SizeY, p.SizeZ)),
                 })
            Box(c, Axes, s, frame);
        var cells = Math.Max(2, (int)(p.SizeX / 1.0));
        for (var i = 1; i < cells; i++)
            Box(new DVec3(-p.SizeX * 0.5 + p.SizeX * i / cells, 0, 0), Axes, new DVec3(0.03, p.SizeY, p.SizeZ * 0.8), frame);
    }

    // ------------------------------------------------------------------ primitives

    /// <summary>
    /// Surface de révolution d'axe Y (profil (rayon, y) dans l'ordre). Arêtes vives
    /// entre segments du profil, sauf <paramref name="smooth"/> (normales moyennées).
    /// <paramref name="inward"/> : normales vers l'axe (intérieur d'une tuyère).
    /// </summary>
    public void Lathe(IReadOnlyList<(double R, double Y)> profile, uint color, int segs = 48, bool caps = false,
        DVec3 offset = default, DQuat? rotation = null, bool inward = false, bool smooth = false,
        double start = 0.0, double sweep = 2.0 * Math.PI)
    {
        var q = rotation ?? DQuat.Identity;
        DVec3 Normal2D(int i)
        {
            var a = profile[Math.Max(i, 0)];
            var b = profile[Math.Min(i + 1, profile.Count - 1)];
            var (dr, dy) = (b.R - a.R, b.Y - a.Y);
            var nr = dy;
            var ny = -dr;
            if (nr < 0.0 || (Math.Abs(nr) < 1e-9 && ny * (b.Y - a.Y) > 0))
                (nr, ny) = (-nr, -ny);
            var l = Math.Sqrt(nr * nr + ny * ny);
            return l < 1e-12 ? new DVec3(1, 0, 0) : new DVec3(nr / l, ny / l, 0.0);
        }

        for (var s = 0; s + 1 < profile.Count; s++)
        {
            var n0 = Normal2D(s);
            var na = smooth && s > 0 ? (Normal2D(s - 1) + n0).Normalized() : n0;
            var nb = smooth && s + 2 < profile.Count ? (Normal2D(s + 1) + n0).Normalized() : n0;
            var ringStart = Positions.Count;
            for (var k = 0; k <= segs; k++)
            {
                var a = start + sweep * k / segs;
                var (sin, cos) = Math.SinCos(a);
                foreach (var (pt, nn) in new[] { (profile[s], na), (profile[s + 1], nb) })
                {
                    var pos = new DVec3(cos * pt.R, pt.Y, sin * pt.R);
                    var normal = new DVec3(cos * nn.X, nn.Y, sin * nn.X);
                    if (inward)
                        normal = -normal;
                    Vertex(offset + q.Rotate(pos), q.Rotate(normal), color);
                }
            }
            for (var k = 0; k < segs; k++)
            {
                var i = ringStart + k * 2;
                Quad(i, i + 2, i + 3, i + 1);
            }
        }

        if (!caps)
            return;
        var first = profile[0];
        var last = profile[^1];
        var down = first.Y < last.Y;
        CapDisc(first.Y, first.R, !down, color, segs, offset, q);
        CapDisc(last.Y, last.R, down, color, segs, offset, q);
    }

    private void CapDisc(double y, double r, bool up, uint color, int segs, DVec3 offset, DQuat q)
    {
        if (r < 1e-3)
            return;
        var normal = q.Rotate(up ? DVec3.UnitY : -DVec3.UnitY);
        var hub = Positions.Count;
        Vertex(offset + q.Rotate(new DVec3(0.0, y, 0.0)), normal, color);
        for (var k = 0; k <= segs; k++)
        {
            var (s, c) = Math.SinCos(2.0 * Math.PI * k / segs);
            Vertex(offset + q.Rotate(new DVec3(c * r, y, s * r)), normal, color);
        }
        for (var k = 0; k < segs; k++)
            Tri(hub, hub + 1 + k, hub + 2 + k);
    }

    public void Disc(double y, double rInner, double rOuter, bool up, uint color, int segs = 32)
    {
        var normal = up ? DVec3.UnitY : -DVec3.UnitY;
        var start = Positions.Count;
        for (var k = 0; k <= segs; k++)
        {
            var (s, c) = Math.SinCos(2.0 * Math.PI * k / segs);
            Vertex(new DVec3(c * rInner, y, s * rInner), normal, color);
            Vertex(new DVec3(c * rOuter, y, s * rOuter), normal, color);
        }
        for (var k = 0; k < segs; k++)
        {
            var i = start + k * 2;
            Quad(i, i + 2, i + 3, i + 1);
        }
    }

    /// <summary>Anneau saillant (bande cylindrique fermée) centré en y.</summary>
    public void Band(double y, double height, double radius, uint color, DVec3 offset = default, int segs = 32) =>
        Lathe([(radius * 0.985, y - height * 0.5), (radius, y - height * 0.3), (radius, y + height * 0.3), (radius * 0.985, y + height * 0.5)],
            color, segs: segs, offset: offset);

    /// <summary>Boîte à coins arrondis, maillée pour garder un reflet continu sur les arêtes.</summary>
    public void RoundedBox(DVec3 center, (DVec3 X, DVec3 Y, DVec3 Z) axes, DVec3 size, double radius, uint color, int steps = 6)
    {
        var half = size * 0.5;
        radius = Math.Clamp(radius, 1e-4, Math.Min(half.X, Math.Min(half.Y, half.Z)) * 0.48);
        var faces = new[]
        {
            (N: DVec3.UnitX, U: DVec3.UnitY, V: DVec3.UnitZ, HU: half.Y, HV: half.Z, HN: half.X),
            (N: -DVec3.UnitX, U: DVec3.UnitZ, V: DVec3.UnitY, HU: half.Z, HV: half.Y, HN: half.X),
            (N: DVec3.UnitY, U: DVec3.UnitZ, V: DVec3.UnitX, HU: half.Z, HV: half.X, HN: half.Y),
            (N: -DVec3.UnitY, U: DVec3.UnitX, V: DVec3.UnitZ, HU: half.X, HV: half.Z, HN: half.Y),
            (N: DVec3.UnitZ, U: DVec3.UnitX, V: DVec3.UnitY, HU: half.X, HV: half.Y, HN: half.Z),
            (N: -DVec3.UnitZ, U: DVec3.UnitY, V: DVec3.UnitX, HU: half.Y, HV: half.X, HN: half.Z),
        };
        foreach (var face in faces)
        {
            var first = Positions.Count;
            for (var j = 0; j <= steps; j++)
                for (var i = 0; i <= steps; i++)
                {
                    var u = (2.0 * i / steps - 1.0) * face.HU;
                    var v = (2.0 * j / steps - 1.0) * face.HV;
                    var point = face.N * face.HN + face.U * u + face.V * v;
                    var inner = new DVec3(
                        Math.Clamp(point.X, -half.X + radius, half.X - radius),
                        Math.Clamp(point.Y, -half.Y + radius, half.Y - radius),
                        Math.Clamp(point.Z, -half.Z + radius, half.Z - radius));
                    var delta = point - inner;
                    var normal = delta.LengthSquared() < 1e-12 ? face.N : delta.Normalized();
                    var rounded = inner + normal * radius;
                    var world = center + axes.X * rounded.X + axes.Y * rounded.Y + axes.Z * rounded.Z;
                    var worldNormal = (axes.X * normal.X + axes.Y * normal.Y + axes.Z * normal.Z).Normalized();
                    Vertex(world, worldNormal, color);
                }
            for (var j = 0; j < steps; j++)
                for (var i = 0; i < steps; i++)
                {
                    var a = first + j * (steps + 1) + i;
                    Quad(a, a + 1, a + steps + 2, a + steps + 1);
                }
        }
    }

    /// <summary>Face intérieure d'entrée d'air à contour arrondi.</summary>
    private void RoundedPanel(DVec3 center, double width, double height, double radius, uint color, int cornerSteps = 8)
    {
        var hx = width * 0.5;
        var hz = height * 0.5;
        radius = Math.Clamp(radius, 1e-4, Math.Min(hx, hz) * 0.48);
        var corners = new[] { (X: hx - radius, Z: hz - radius, Start: 0.0),
            (X: -hx + radius, Z: hz - radius, Start: Math.PI * 0.5),
            (X: -hx + radius, Z: -hz + radius, Start: Math.PI),
            (X: hx - radius, Z: -hz + radius, Start: Math.PI * 1.5) };
        var outline = new List<DVec3>();
        foreach (var c in corners)
            for (var i = 0; i <= cornerSteps; i++)
            {
                var a = c.Start + Math.PI * 0.5 * i / cornerSteps;
                outline.Add(center + new DVec3(c.X + radius * Math.Cos(a), 0.0, c.Z + radius * Math.Sin(a)));
            }
        var hub = Positions.Count;
        Vertex(center, DVec3.UnitY, color);
        foreach (var point in outline)
            Vertex(point, DVec3.UnitY, color);
        for (var i = 0; i < outline.Count; i++)
            Tri(hub, hub + 1 + (i + 1) % outline.Count, hub + 1 + i);
    }

    public void Box(DVec3 center, (DVec3 X, DVec3 Y, DVec3 Z) axes, DVec3 size, uint color)
    {
        var (ax, ay, az) = axes;
        var hx = ax * (size.X * 0.5);
        var hy = ay * (size.Y * 0.5);
        var hz = az * (size.Z * 0.5);
        foreach (var (n, u, v) in new[] { (hx, hy, hz), (-hx, hz, hy), (hy, hz, hx), (-hy, hx, hz), (hz, hx, hy), (-hz, hy, hx) })
        {
            var normal = n.Normalized();
            var c = center + n;
            var start = Positions.Count;
            Vertex(c - u - v, normal, color);
            Vertex(c + u - v, normal, color);
            Vertex(c + u + v, normal, color);
            Vertex(c - u + v, normal, color);
            Quad(start, start + 1, start + 2, start + 3);
        }
    }

    private void Vertex(DVec3 p, DVec3 n, uint c)
    {
        Positions.Add(p);
        Normals.Add(n);
        Colors.Add(c);
        Materials.Add(Material);
        Tex.Add((0f, 0f, -1f));
    }

    /// <summary>Sommet importé (glTF) : position, normale, couleur, coordonnées et couche de texture.</summary>
    public int AddVertex(DVec3 p, DVec3 n, uint color, float u, float v, float layer, uint material = Mat.Plain)
    {
        Positions.Add(p);
        Normals.Add(n);
        Colors.Add(color);
        Materials.Add(material);
        Tex.Add((u, v, layer));
        return Positions.Count - 1;
    }

    public void AddTriangle(int a, int b, int c) => Tri(a, b, c);

    private void Tri(int a, int b, int c) => Indices.AddRange([a, b, c]);

    private void Quad(int a, int b, int c, int d)
    {
        Tri(a, b, c);
        Tri(a, c, d);
    }
}
