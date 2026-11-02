using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Intérieur 3D d'un poste de pilotage (IVA), port de <c>cockpit_builder.gd</c> :
/// coque conique intérieure percée de hublots (avec embrasures), plancher,
/// plafond percé, couchettes, planche de bord — dont la face reçoit la toile
/// ImGui des instruments — et console avec la manette des gaz.
///
/// Repère de la pièce : Y = axe, avant = −Z. Le maillage est construit une fois
/// en mètres dans ce repère, puis ramené chaque frame relatif à la caméra.
/// </summary>
public sealed class CockpitInterior
{
    private const int Segments = 72; // 5° par segment
    private const int Rings = 20;
    private const double Wall = 0.1;

    /// <summary>Taille de la planche de bord (m) : la toile fait 1 600 px/m.</summary>
    public const double PanelWidth = 1.12;
    public const double PanelHeight = 0.74;

    /// <summary>Coin haut-gauche de la toile dans son propre contexte ImGui.</summary>
    public static readonly (float X, float Y) CanvasOrigin = (0f, 0f);

    private readonly List<(DVec3 P, DVec3 N, float U, float V, uint C)> _vertices = [];
    private readonly List<int> _indices = [];
    private int _staticVertexCount;
    private int _staticIndexCount;
    private readonly List<(DVec3 A, DVec3 B, DVec3 C, DVec3 D)> _glass = [];

    /// <summary>Couche de texture des modèles par sommet (−1 : couleur seule) ; peut être plus courte que <see cref="_vertices"/>.</summary>
    private readonly List<float> _layers = [];

    /// <summary>Vitres triangulaires du poste modélisé (dessinées avec les autres vitres).</summary>
    private readonly List<(DVec3 A, DVec3 B, DVec3 C)> _glassTriangles = [];

    /// <summary>Le curseur survole la poignée de la manette (surbrillance).</summary>
    public bool ThrottleHot { get; set; }

    public CockpitInterior(Part part, CockpitModule config)
    {
        Part = part;
        Config = config;
        Build();
    }

    public Part Part { get; }

    public CockpitModule Config { get; }

    /// <summary>Œil et base du regard au repos (repère de la pièce) : X droite, Y tête, Z arrière.</summary>
    public DVec3 Eye { get; private set; }
    public (DVec3 X, DVec3 Y, DVec3 Z) Look { get; private set; }

    /// <summary>Planche : centre et axes (X droite, Y haut, Z vers le pilote), repère de la pièce.</summary>
    public DVec3 PanelCenter { get; private set; }

    /// <summary>Échelle physique de la planche (la toile garde sa définition) : 1, ou moins dans un petit poste.</summary>
    public double PanelScale { get; private set; } = 1.0;
    public (DVec3 X, DVec3 Y, DVec3 Z) PanelAxes { get; private set; }

    private DVec3 _consoleCenter;

    /// <summary>Poste modélisé : poignée sombre (le rouge vif reste aux postes construits).</summary>
    private bool _modeledThrottle;
    private (DVec3 X, DVec3 Y, DVec3 Z) _consoleAxes;

    // ------------------------------------------------------------------ construction

    private void Build()
    {
        if (Config.Deck.Length > 0 && BuildModeledDeck(Config.Deck))
        {
            AddCrewmates();
            _staticVertexCount = _vertices.Count;
            _staticIndexCount = _indices.Count;
            return;
        }
        if (Config.Style is "navette" or "lm" or "avion")
        {
            if (Config.Style == "navette")
                BuildShuttleDeck();
            else if (Config.Style == "lm")
                BuildLmCabin();
            else
                BuildAircraftCockpit();
            AddCrewmates();
            _staticVertexCount = _vertices.Count;
            _staticIndexCount = _indices.Count;
            return;
        }
        var c = Config;
        // Petit habitacle importé (capsule Mercury, Gemini…) : l'œil par défaut tomberait
        // hors de la coque et la planche ne tiendrait pas. On construit alors une cabine
        // de taille standard (comme KSP, dont l'IVA est indépendant du modèle externe) ;
        // la coque de la pièce est masquée en vue intérieure.
        var tiny = Part.Height < 2.4 || Part.Radius < 1.0;
        var h = tiny ? 2.6 : Part.Height;
        var rb = tiny ? 1.15 : Part.Radius;
        var rt = tiny ? 0.8 : Part.RadiusTop;
        if (!c.EyeSet)
            c.Eye = new DVec3(0.0, -h / 2.0 + 0.85, 0.24 * rb);
        var y0 = -h / 2.0 + 0.15;
        var y1 = h / 2.0 - 0.05;
        double RAt(double y) => rb + (rt - rb) * ((y + h / 2.0) / h) - Wall;

        var shell = Rgb(0.62, 0.6, 0.55);
        var frame = Rgb(0.12, 0.12, 0.13);
        Shell(RAt, y0, y1, shell, frame);
        Disc(y0, RAt(y0), 0.0, up: true, Rgb(0.3, 0.3, 0.32));
        Disc(y1, RAt(y1), c.TopWindow, up: false, shell);

        // Œil et repère du regard (Godot : Basis.looking_at(D, U) → −Z = regard).
        Eye = c.Eye;
        var d = c.Look.Normalized();
        var z = -d;
        var x = c.Up.Cross(z).Normalized();
        var yv = z.Cross(x);
        Look = (x, yv, z);

        for (var i = 0; i < c.Seats; i++)
            Seat(Eye + x * ((i - (c.Seats - 1) / 2.0) * 0.62));

        // Planche de bord, 0,72 m devant l'œil, face au pilote.
        PanelCenter = Eye + d * 0.72;
        var pz = -d;
        var py = (c.Up - pz * c.Up.Dot(pz)).Normalized();
        PanelAxes = (py.Cross(pz), py, pz);
        Box(PanelCenter - pz * 0.025, PanelAxes, new DVec3(PanelWidth, PanelHeight, 0.05), Rgb(0.2, 0.21, 0.23));
        PanelFace();

        // Console de droite (manette des gaz).
        _consoleCenter = Eye + x * 0.36 - yv * 0.12 + z * 0.18;
        var cz = (Eye + yv * 0.1 - _consoleCenter).Normalized();
        var cy = (d - cz * d.Dot(cz)).Normalized();
        _consoleAxes = (cy.Cross(cz), cy, cz);
        Box(_consoleCenter, _consoleAxes, new DVec3(0.16, 0.3, 0.04), Rgb(0.18, 0.19, 0.2));

        // Lampes de cabine (vitres émissives).
        var lamp = MeshVertex.Rgba(1f, 0.9f, 0.72f, 0f);
        Box(Eye + yv * 0.5 + z * 0.1, Look, new DVec3(0.12, 0.03, 0.12), lamp);
        Box(PanelCenter + yv * 0.42 - d * 0.05, Look, new DVec3(0.3, 0.03, 0.06), lamp);
        AddCrewmates();

        _staticVertexCount = _vertices.Count;
        _staticIndexCount = _indices.Count;
    }

    // ------------------------------------------------------------- navette

    /// <summary>
    /// Poste de pilotage de l'orbiteur (repère de la pièce : X droite, Y avant, Z haut) :
    /// cabine de 2,7 m de large, quatre hublots avant et deux latéraux sous l'auvent, deux
    /// hublots de plafond, deux hublots arrière sur la soute ; tableau avant à écrans
    /// (la toile) encadré des panneaux F2 et F8, panneau de plafond et consoles
    /// latérales couverts d'interrupteurs, console centrale à claviers, deux sièges et
    /// leurs manches, manette de poussée à gauche du commandant.
    /// </summary>
    private void BuildShuttleDeck()
    {
        if (BuildModeledDeck("navette/poste"))
            return;
        var c = Config;
        Eye = c.Eye;
        var d = c.Look.Normalized();
        var z0 = -d;
        var x0 = c.Up.Cross(z0).Normalized();
        Look = (x0, z0.Cross(x0), z0);

        var wall = Rgb(0.6, 0.62, 0.64);
        var panel = Rgb(0.4, 0.43, 0.46);
        var dark = Rgb(0.1, 0.1, 0.11);
        var frame = Rgb(0.18, 0.18, 0.2);
        var floorZ = Eye.Z - 0.85;
        const double half = 1.35, ceiling = 2.72, aft = 0.25, front = 2.45;
        var win = (Low: Eye.Z + 0.12, High: Eye.Z + 0.62);

        // Plancher, murs, plafond — percés des hublots (bandes autour des ouvertures).
        BoxAt(0.0, (aft + front) * 0.5, floorZ - 0.02, half * 2.0, front - aft, 0.04, Rgb(0.3, 0.31, 0.33));
        // Mur arrière : deux hublots sur la soute.
        BoxAt(0.0, aft, (floorZ + win.Low + 0.25) * 0.5, half * 2.0, 0.04, win.Low + 0.25 - floorZ, wall);
        BoxAt(0.0, aft, (win.High + 0.1 + ceiling) * 0.5, half * 2.0, 0.04, ceiling - win.High - 0.1, wall);
        foreach (var x in new[] { -half + 0.4, 0.0, half - 0.4 })
            BoxAt(x, aft, (win.Low + win.High + 0.35) * 0.5, x == 0.0 ? 0.5 : 0.8, 0.04, win.High - win.Low - 0.15, wall);
        // Murs latéraux, avec un hublot chacun à l'avant.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            BoxAt(s * half, (aft + front - 0.35) * 0.5, (floorZ + ceiling) * 0.5, 0.04, front - 0.35 - aft, ceiling - floorZ, wall, side: true);
            BoxAt(s * (half - 0.1), front - 0.2, (floorZ + win.Low) * 0.5, 0.04, 0.45, win.Low - floorZ, wall, side: true);
            BoxAt(s * (half - 0.1), front - 0.2, (win.High + ceiling) * 0.5, 0.04, 0.45, ceiling - win.High, wall, side: true);
        }
        // Plafond : deux hublots au-dessus des pilotes.
        BoxAt(0.0, (aft + 0.95) * 0.5, ceiling, half * 2.0, 0.95 - aft, 0.04, wall);
        BoxAt(0.0, (1.55 + front) * 0.5, ceiling, half * 2.0, front - 1.55, 0.04, wall);
        foreach (var x in new[] { -half + 0.25, 0.0, half - 0.25 })
            BoxAt(x, 1.25, ceiling, x == 0.0 ? 0.3 : 0.5, 0.6, 0.04, wall);

        // Pare-brise : bande des quatre hublots avant, montants sombres ; auvent noir dessous.
        BoxAt(0.0, front, (win.High + ceiling) * 0.5, half * 2.0, 0.04, ceiling - win.High, wall);
        foreach (var x in new[] { -1.2, -0.6, 0.0, 0.6, 1.2 })
            BoxAt(x, front, (win.Low + win.High) * 0.5, 0.09, 0.05, win.High - win.Low, frame);
        BoxAt(0.0, front, (win.Low - 0.05) * 0.5 + floorZ * 0.5, half * 2.0, 0.04, win.Low - floorZ, panel);
        BoxAt(0.0, front - 0.18, win.Low - 0.03, half * 2.0 - 0.1, 0.36, 0.06, Rgb(0.06, 0.06, 0.07)); // auvent

        // Tableau avant : la toile au centre, inclinée vers le commandant et le pilote.
        PanelCenter = new DVec3(0.0, front - 0.3, Eye.Z - 0.35);
        var pz = (new DVec3(0.0, -1.0, 0.45)).Normalized();
        var py = (DVec3.UnitZ - pz * DVec3.UnitZ.Dot(pz)).Normalized();
        PanelAxes = (py.Cross(pz), py, pz);
        Box(PanelCenter - pz * 0.025, PanelAxes, new DVec3(PanelWidth + 0.08, PanelHeight + 0.08, 0.05), dark);
        PanelFace();

        // Panneaux F2 (commandant) et F8 (pilote) : cadrans ronds, voyants et interrupteurs.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            var center = new DVec3(s * 0.95, front - 0.28, Eye.Z - 0.32);
            var axes = (DVec3.UnitX, py, pz);
            Box(center - pz * 0.03, axes, new DVec3(0.7, 0.62, 0.05), panel);
            for (var i = 0; i < 3; i++)
            {
                var gauge = center + DVec3.UnitX * ((i - 1) * 0.2) + py * 0.16 + pz * 0.005;
                Disc3(gauge, pz, 0.075, Rgb(0.05, 0.05, 0.05));
                Disc3(gauge + pz * 0.004, pz, 0.06, Rgb(0.12, 0.14, 0.13));
            }
            SwitchGrid(center - py * 0.12 - DVec3.UnitX * 0.28, DVec3.UnitX, -py, pz, 8, 3, 0.075);
            for (var i = 0; i < 6; i++)
                Box(center + DVec3.UnitX * ((i - 2.5) * 0.1) + py * 0.27 + pz * 0.004, axes, new DVec3(0.08, 0.035, 0.008),
                    MeshVertex.Rgba(i % 3 == 0 ? 0.9f : 0.35f, i % 3 == 0 ? 0.6f : 0.15f, 0.08f, 0f));
        }

        // Panneau de plafond (O1–O17) : grille d'interrupteurs tournés vers le bas.
        var overhead = new DVec3(0.0, 1.95, ceiling - 0.08);
        Box(overhead, Look, new DVec3(2.2, 0.06, 0.8), panel);
        BoxAt(0.0, 1.95, ceiling - 0.11, 2.2, 0.8, 0.02, panel);
        SwitchGrid(overhead + new DVec3(-1.02, -0.36, -0.04), DVec3.UnitX, DVec3.UnitY, -DVec3.UnitZ, 32, 11, 0.066);
        // Bandes d'étiquettes blanches entre les rangées, cloisons noires entre les panneaux.
        for (var r = 0; r < 11; r++)
            BoxAt(0.0, overhead.Y - 0.36 + r * 0.066 + 0.03, overhead.Z - 0.041, 2.1, 0.008, 0.002, Rgb(0.85, 0.86, 0.84));
        foreach (var x in new[] { -0.7, -0.35, 0.0, 0.35, 0.7 })
            BoxAt(x, overhead.Y, overhead.Z - 0.045, 0.012, 0.78, 0.01, Rgb(0.08, 0.08, 0.09));

        // Consoles latérales (L1/R1) et console centrale à deux claviers.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            BoxAt(s * 1.15, 1.45, Eye.Z - 0.55, 0.36, 1.1, 0.5, panel);
            SwitchGrid(new DVec3(s * 1.15 - 0.14, 1.0, Eye.Z - 0.29), DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ, 4, 11, 0.09);
        }
        BoxAt(0.0, 1.55, Eye.Z - 0.62, 0.5, 0.9, 0.46, panel);
        foreach (var s in new[] { -1.0, 1.0 })
            for (var row = 0; row < 5; row++)
                for (var col = 0; col < 4; col++)
                    BoxAt(s * 0.12 + (col - 1.5) * 0.045, 1.3 + row * 0.05, Eye.Z - 0.38, 0.035, 0.035, 0.015, Rgb(0.82, 0.82, 0.8));

        // Sièges et manches (RHC).
        foreach (var s in new[] { -1.0, 1.0 })
        {
            var seatEye = new DVec3(s * Math.Abs(Eye.X), Eye.Y, Eye.Z);
            Seat(seatEye);
            var stick = seatEye + new DVec3(0.0, 0.42, -0.62);
            BoxAt(stick.X, stick.Y, stick.Z, 0.12, 0.12, 0.05, dark);
            BoxAt(stick.X, stick.Y + 0.02, stick.Z + 0.12, 0.035, 0.035, 0.2, frame);
            BoxAt(stick.X, stick.Y + 0.03, stick.Z + 0.24, 0.05, 0.07, 0.07, Rgb(0.15, 0.15, 0.16));
        }

        // Manette de poussée (SBTC) à gauche du commandant : la poignée suit la poussée.
        _consoleCenter = new DVec3(-1.03, 1.62, Eye.Z - 0.28);
        var cz = (Eye + new DVec3(0.0, 0.0, 0.1) - _consoleCenter).Normalized();
        var cy = (DVec3.UnitY - cz * DVec3.UnitY.Dot(cz)).Normalized();
        _consoleAxes = (cy.Cross(cz), cy, cz);
        Box(_consoleCenter, _consoleAxes, new DVec3(0.14, 0.3, 0.04), dark);

        // Éclairage de cabine (projecteurs du plafond).
        var lamp = MeshVertex.Rgba(1f, 0.92f, 0.78f, 0f);
        BoxAt(-0.9, 0.7, ceiling - 0.03, 0.3, 0.08, 0.02, lamp);
        BoxAt(0.9, 0.7, ceiling - 0.03, 0.3, 0.08, 0.02, lamp);
    }

    /// <summary>
    /// Poste modélisé (tools/navette/poste.py, tools/capsules, intérieurs Bluedog) :
    /// maillage texturé <c>nom.glb</c> dans le repère de la pièce, et <c>nom.json</c> pour
    /// l'œil, la toile des écrans et la manette. Faux si les fichiers manquent (on garde
    /// alors le poste construit ici).
    /// </summary>
    private bool BuildModeledDeck(string deck)
    {
        // « a;b » : plusieurs modèles réunis (l'intérieur Bluedog et nos panneaux), les
        // repères sont ceux du premier.
        var names = deck.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var name = names[0];
        if (Models.ModelLibrary.File(name + ".glb") is not { } model || Models.ModelLibrary.PathOf(name + ".json") is not { } anchorsPath)
            return false;
        System.Text.Json.Nodes.JsonNode? anchors;
        try
        {
            anchors = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(anchorsPath));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[apoapsis] repères du poste illisibles ({anchorsPath}) : {ex.Message}");
            return false;
        }
        DVec3 V(string key) => anchors?[key] is System.Text.Json.Nodes.JsonArray a && a.Count >= 3
            ? new DVec3((double)a[0]!, (double)a[1]!, (double)a[2]!) : DVec3.Zero;

        Eye = V("eye");
        var d = V("look").Normalized();
        var z0 = -d;
        var x0 = V("up").Cross(z0).Normalized();
        Look = (x0, z0.Cross(x0), z0);

        PanelCenter = V("panel_center");
        PanelAxes = (V("panel_x"), V("panel_y"), V("panel_z"));
        PanelScale = (double?)anchors?["panel_scale"] ?? 1.0;
        PanelFace();
        _consoleCenter = V("throttle_center");
        _consoleAxes = (V("throttle_x"), V("throttle_y"), V("throttle_z"));
        ThrottleTravel = (double?)anchors?["throttle_travel"] ?? ThrottleTravel;
        _modeledThrottle = true;

        AddDeckMesh(model.Mesh);
        foreach (var extra in names.Skip(1))
            if (Models.ModelLibrary.File(extra + ".glb") is { } more)
                AddDeckMesh(more.Mesh);
        return true;
    }

    private void AddDeckMesh(PartModel mesh)
    {
        var first = _vertices.Count;
        PadLayers();
        for (var i = 0; i < mesh.Positions.Count; i++)
        {
            var (u, v, layer) = mesh.Tex[i];
            if (layer < 0f)
                (u, v) = (-1f, -1f); // sans texture : couleur seule (des UV ≥ 0 désigneraient la toile)
            _vertices.Add((mesh.Positions[i], mesh.Normals[i], u, v, mesh.Colors[i]));
            _layers.Add(layer);
        }
        // Vitres (fini « verre », alpha 0,55) : à part, dessinées en dernier avec mélange.
        static bool Glass(uint rgba) => (rgba >> 24) is >= 128 and < 153; // fini verre (0,55), pas émissif (0)
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            if (Glass(mesh.Colors[a]) && Glass(mesh.Colors[b]) && Glass(mesh.Colors[c]))
                _glassTriangles.Add((mesh.Positions[a], mesh.Positions[b], mesh.Positions[c]));
            else
                _indices.AddRange([first + a, first + b, first + c]);
        }
    }

    private void PadLayers()
    {
        while (_layers.Count < _vertices.Count)
            _layers.Add(-1f);
    }

    // ------------------------------------------------------------- avion

    /// <summary>
    /// Poste de pilotage d'avion (repère de la pièce : X droite, Y avant, Z haut) : baquet,
    /// siège éjectable (ou deux sièges côte à côte), verrière à arceaux sur ses rails,
    /// tableau incliné sous la casquette (la toile, réduite), viseur tête haute,
    /// consoles latérales couvertes d'interrupteurs, manche central, manette des gaz à
    /// gauche, palonnier. Tout se cale sur l'œil du pilote.
    /// </summary>
    private void BuildAircraftCockpit()
    {
        var c = Config;
        Eye = c.Eye;
        var d = c.Look.Normalized();
        var z0 = -d;
        var x0 = c.Up.Cross(z0).Normalized();
        Look = (x0, z0.Cross(x0), z0);

        var shell = Rgb(0.34, 0.36, 0.37);
        var dark = Rgb(0.09, 0.09, 0.1);
        var panelGrey = Rgb(0.22, 0.23, 0.24);
        var seats = Math.Max(c.Seats, 1);
        // Positions des pilotes : un au centre, ou deux côte à côte (l'œil est celui du commandant).
        var pilots = seats == 1 ? new[] { Eye } : new[] { Eye, new DVec3(-Eye.X, Eye.Y, Eye.Z) };
        var half = seats == 1 ? 0.46 : Math.Abs(Eye.X) + 0.5;
        var floor = Eye.Z - 0.95;
        var rail = Eye.Z - 0.22;
        var front = Eye.Y + 1.05;
        var back = Eye.Y - 0.55;

        // Baquet : plancher, flancs jusqu'aux rails de verrière, cloison arrière.
        BoxAt(0.0, (front + back) * 0.5, floor, half * 2.0, front - back, 0.04, dark);
        foreach (var s in new[] { -1.0, 1.0 })
            BoxAt(s * half, (front + back) * 0.5, (floor + rail) * 0.5, 0.03, front - back, rail - floor, shell);
        BoxAt(0.0, back, (floor + rail + 0.25) * 0.5, half * 2.0, 0.03, rail + 0.25 - floor, shell);

        // Verrière : rails, arceau avant (pare-brise) et arceau principal, montants du pare-brise.
        var canopyTop = Eye.Z + 0.32;
        foreach (var s in new[] { -1.0, 1.0 })
            BoxAt(s * (half - 0.01), (front + back) * 0.5, rail, 0.05, front - back, 0.04, dark);
        Arch(Eye.Y + 0.62, half, rail, canopyTop - 0.05, 0.045, dark);
        Arch(Eye.Y - 0.15, half, rail, canopyTop, 0.04, dark);
        Arch(back + 0.02, half, rail, canopyTop - 0.12, 0.05, dark);
        foreach (var s in new[] { -1.0, 1.0 })
            Strip3(new DVec3(s * half * 0.8, Eye.Y + 0.62, rail + 0.12), new DVec3(s * half * 0.35, front, rail - 0.02), 0.035, dark);

        // Tableau sous la casquette : la toile réduite, inclinée vers le pilote.
        PanelScale = seats == 1 ? 0.62 : 0.9;
        PanelCenter = new DVec3(0.0, Eye.Y + 0.6, Eye.Z - 0.3);
        var pz = new DVec3(0.0, -1.0, 0.45).Normalized();
        var py = (DVec3.UnitZ - pz * DVec3.UnitZ.Dot(pz)).Normalized();
        PanelAxes = (py.Cross(pz), py, pz);
        Box(PanelCenter - pz * 0.03, PanelAxes, new DVec3(PanelWidth * PanelScale + 0.1, PanelHeight * PanelScale + 0.08, 0.05), panelGrey);
        PanelFace();
        // Casquette au-dessus du tableau, et viseur tête haute (vitre inclinée) sur le dessus.
        var hood = PanelCenter + py * (PanelHeight * PanelScale * 0.5 + 0.05) - pz * 0.08;
        Box(hood, (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(PanelWidth * PanelScale + 0.12, 0.22, 0.03), dark);
        foreach (var p in pilots)
        {
            var hud = new DVec3(p.X, hood.Y - 0.02, hood.Z + 0.1);
            Box(hud - DVec3.UnitZ * 0.08, (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.1, 0.06, 0.05), dark);
            var g = (DVec3.UnitX * 0.08, new DVec3(0.0, 0.35, 1.0).Normalized() * 0.07);
            _glass.Add((hud - g.Item1 - g.Item2, hud + g.Item1 - g.Item2, hud + g.Item1 + g.Item2, hud - g.Item1 + g.Item2)); // vitre du viseur
        }

        // Consoles latérales à interrupteurs.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            var cx = s * (half - 0.11);
            BoxAt(cx, Eye.Y + 0.1, Eye.Z - 0.6, 0.2, 0.9, 0.04, panelGrey);
            BoxAt(cx, Eye.Y + 0.1, (floor + Eye.Z - 0.62) * 0.5, 0.2, 0.9, Eye.Z - 0.62 - floor, shell);
            SwitchGrid(new DVec3(cx - 0.07, Eye.Y - 0.2, Eye.Z - 0.58), DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ, 3, 9, 0.07);
        }

        // Sièges éjectables, manches, palonniers.
        foreach (var p in pilots)
        {
            BoxAt(p.X, p.Y - 0.05, Eye.Z - 0.78, 0.44, 0.46, 0.09, Rgb(0.2, 0.22, 0.18));           // assise
            BoxAt(p.X, p.Y - 0.3, Eye.Z - 0.35, 0.44, 0.08, 0.8, Rgb(0.2, 0.22, 0.18));             // dossier
            BoxAt(p.X, p.Y - 0.32, Eye.Z + 0.12, 0.26, 0.09, 0.22, Rgb(0.15, 0.16, 0.13));          // appui-tête
            BoxAt(p.X, p.Y - 0.25, Eye.Z + 0.25, 0.16, 0.03, 0.05, Rgb(0.9, 0.75, 0.1));           // poignée d'éjection
            var stick = new DVec3(p.X, p.Y + 0.38, Eye.Z - 0.72);
            BoxAt(stick.X, stick.Y, stick.Z, 0.11, 0.11, 0.05, dark);
            BoxAt(stick.X, stick.Y, stick.Z + 0.15, 0.03, 0.03, 0.28, Rgb(0.3, 0.3, 0.32));
            BoxAt(stick.X, stick.Y, stick.Z + 0.31, 0.045, 0.06, 0.09, dark);
            foreach (var s in new[] { -0.13, 0.13 })
                BoxAt(p.X + s, p.Y + 0.95, floor + 0.12, 0.09, 0.04, 0.2, Rgb(0.25, 0.25, 0.27));     // pédales
        }

        // Manette des gaz sur la console gauche du commandant : la poignée suit la poussée.
        _consoleCenter = new DVec3(Eye.X - 0.32, Eye.Y + 0.1, Eye.Z - 0.5);
        var cz = (Eye - _consoleCenter).Normalized();
        var cy = (DVec3.UnitY - cz * DVec3.UnitY.Dot(cz)).Normalized();
        _consoleAxes = (cy.Cross(cz), cy, cz);
        Box(_consoleCenter, _consoleAxes, new DVec3(0.07, 0.26, 0.03), dark);

        // Éclairage d'ambiance (rampe sous la casquette).
        Box(hood - DVec3.UnitZ * 0.03 - DVec3.UnitY * 0.08, (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(PanelWidth * PanelScale, 0.02, 0.01),
            MeshVertex.Rgba(1f, 0.85f, 0.6f, 0f));
    }

    /// <summary>Arceau de verrière en demi-ellipse (plan XZ à <paramref name="y"/>), en 12 segments.</summary>
    private void Arch(double y, double halfWidth, double zBase, double zTop, double width, uint color)
    {
        DVec3 At(double a) => new(Math.Cos(a) * halfWidth, y, zBase + Math.Sin(a) * (zTop - zBase));
        for (var i = 0; i < 12; i++)
            Strip3(At(Math.PI * i / 12), At(Math.PI * (i + 1) / 12), width, color);
    }

    /// <summary>Baguette (boîte fine) entre deux points.</summary>
    private void Strip3(DVec3 a, DVec3 b, double width, uint color)
    {
        var axis = (b - a).Normalized();
        var u = axis.AnyPerpendicular().Normalized();
        Box((a + b) * 0.5, (u, axis, axis.Cross(u)), new DVec3(width, (b - a).Length() + width * 0.5, width), color);
    }

    // ------------------------------------------------------------- module lunaire

    /// <summary>
    /// Cabine de l'étage de remontée du LM (repère de la pièce : Y haut, avant = −Z) :
    /// équipage debout, retenu par des câbles ; deux hublots triangulaires à l'avant,
    /// hublot d'amarrage au plafond au-dessus du commandant ; panneaux 1 (commandant) et
    /// 2 (pilote) avec leurs « boules » FDAI et indicateurs croisés autour de la toile,
    /// DSKY dessous ; manche ACA à droite et manette TTCA (poussée) à gauche de chacun ;
    /// capot du moteur de remontée au plancher, au fond de la cabine.
    /// </summary>
    private void BuildLmCabin()
    {
        var c = Config;
        Eye = c.Eye;
        var d = c.Look.Normalized();
        var z0 = -d;
        var x0 = c.Up.Cross(z0).Normalized();
        Look = (x0, z0.Cross(x0), z0);

        var wall = Rgb(0.6, 0.62, 0.6);
        var panel = Rgb(0.32, 0.34, 0.35);
        var dark = Rgb(0.08, 0.08, 0.09);
        const double half = 1.15, floor = -1.0, ceiling = 1.0, front = -0.95, back = 0.65;

        // Mur avant percé de deux hublots triangulaires : côté vertical à l'extérieur
        // (|x| = 0,95), bord haut à y = 0,95, hypoténuse du coin haut intérieur (0,25 ; 0,95)
        // au coin bas extérieur (0,95 ; 0,1). Le mur = bandes haute et basse, montants
        // extérieurs et trapèze central entre les deux hypoténuses ; cadres sombres.
        const double wLow = 0.1, wHigh = 0.95, wIn = 0.25, wOut = 0.95;
        DVec3 F(double x, double y) => new(x, y, front);
        Quad(F(-half, floor), F(half, floor), F(half, wLow), F(-half, wLow), wall);
        Quad(F(-half, wHigh), F(half, wHigh), F(half, ceiling), F(-half, ceiling), wall);
        Quad(F(-wOut, wLow), F(wOut, wLow), F(wIn, wHigh), F(-wIn, wHigh), wall);
        foreach (var sgn in new[] { -1.0, 1.0 })
        {
            var (o, e) = (sgn * wOut, sgn * half);
            Quad(F(Math.Min(o, e), wLow), F(Math.Max(o, e), wLow), F(Math.Max(o, e), wHigh), F(Math.Min(o, e), wHigh), wall);
            // Cadre : trois baguettes sombres autour du triangle.
            var frame = 0.035;
            var inner = new DVec3(sgn * wIn, wHigh, front + 0.01);
            var outerTop = new DVec3(sgn * wOut, wHigh, front + 0.01);
            var outerBottom = new DVec3(sgn * wOut, wLow, front + 0.01);
            Strip(inner, outerTop, frame, dark);
            Strip(outerTop, outerBottom, frame, dark);
            Strip(outerBottom, inner, frame, dark);
        }
        // Plafond percé du hublot d'amarrage (au-dessus du commandant) et du tunnel.
        const double cell = 0.05;
        for (var x = -half; x < half - 1e-9; x += cell)
            for (var z = front; z < back - 1e-9; z += cell)
            {
                var (hx, hz) = (x + cell * 0.5, z + cell * 0.5);
                if (Math.Abs(hx + 0.45) < 0.15 && Math.Abs(hz + 0.6) < 0.15)
                    continue; // hublot d'amarrage
                if (hx * hx + (hz - 0.05) * (hz - 0.05) < 0.4 * 0.4)
                    continue; // tunnel vers le port d'amarrage
                Quad(new DVec3(x, ceiling, z + cell), new DVec3(x + cell, ceiling, z + cell), new DVec3(x + cell, ceiling, z), new DVec3(x, ceiling, z), wall);
            }
        BoxAt(0.0, floor - 0.02, (front + back) * 0.5, half * 2.0, 0.04, back - front, Rgb(0.28, 0.29, 0.3), side: false);
        foreach (var s in new[] { -1.0, 1.0 })
            Box(new DVec3(s * half, (floor + ceiling) * 0.5, (front + back) * 0.5), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.04, ceiling - floor, back - front), wall);
        Box(new DVec3(0.0, (floor + ceiling) * 0.5, back), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(half * 2.0, ceiling - floor, 0.04), wall);
        Box(new DVec3(0.0, floor + 0.25, back - 0.45), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.95, 0.5, 0.9), Rgb(0.7, 0.7, 0.68)); // capot du moteur

        // Toile des instruments au centre, inclinée vers les deux astronautes.
        PanelCenter = new DVec3(0.0, -0.12, front + 0.12);
        var pz = new DVec3(0.0, 0.45, 1.0).Normalized();
        var py = (DVec3.UnitY - pz * DVec3.UnitY.Dot(pz)).Normalized();
        PanelAxes = (py.Cross(pz), py, pz);
        Box(PanelCenter - pz * 0.025, PanelAxes, new DVec3(PanelWidth + 0.06, PanelHeight + 0.06, 0.05), dark);
        PanelFace();

        // Panneaux 1 et 2 : FDAI (boule noire et blanche), indicateurs croisés, interrupteurs.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            var center = new DVec3(s * 0.88, 0.0, front + 0.05);
            var axes = (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ);
            Box(center, axes, new DVec3(0.42, 0.75, 0.04), panel);
            var fdai = center + DVec3.UnitY * 0.17 + DVec3.UnitZ * 0.025;
            Disc3(fdai, DVec3.UnitZ, 0.11, dark);
            Disc3(fdai + DVec3.UnitZ * 0.004, DVec3.UnitZ, 0.085, Rgb(0.85, 0.85, 0.82));
            Box(fdai + DVec3.UnitZ * 0.008 - DVec3.UnitY * 0.02, axes, new DVec3(0.17, 0.085, 0.002), Rgb(0.1, 0.1, 0.1)); // moitié sombre
            Disc3(center - DVec3.UnitY * 0.05 + DVec3.UnitZ * 0.025, DVec3.UnitZ, 0.06, dark);                             // indicateur croisé
            SwitchGrid(center + new DVec3(-0.17, -0.18, 0.02), DVec3.UnitX, -DVec3.UnitY, DVec3.UnitZ, 6, 4, 0.065);
        }

        // DSKY sous la toile : afficheur vert et clavier.
        var dsky = new DVec3(0.0, -0.66, front + 0.2);
        var dskyAxes = (DVec3.UnitX, new DVec3(0.0, 0.7, -0.7).Normalized(), new DVec3(0.0, 0.7, 0.7).Normalized());
        Box(dsky, dskyAxes, new DVec3(0.24, 0.26, 0.05), Rgb(0.2, 0.21, 0.22));
        Box(dsky + dskyAxes.Item3 * 0.026 + dskyAxes.Item2 * 0.06, dskyAxes, new DVec3(0.16, 0.09, 0.002), MeshVertex.Rgba(0.2f, 0.95f, 0.35f, 0f));
        for (var row = 0; row < 3; row++)
            for (var col = 0; col < 7; col++)
                Box(dsky + dskyAxes.Item3 * 0.028 + dskyAxes.Item1 * ((col - 3) * 0.03) + dskyAxes.Item2 * (-0.03 - row * 0.03), dskyAxes,
                    new DVec3(0.024, 0.024, 0.01), Rgb(0.8, 0.8, 0.78));

        // Manches : ACA à droite, TTCA à gauche de chaque astronaute ; câbles de retenue.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            var crew = new DVec3(s * Math.Abs(Eye.X), Eye.Y, Eye.Z);
            var aca = crew + new DVec3(0.3, -0.62, -0.25);
            Box(aca, (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.035, 0.18, 0.035), dark);
            Box(aca + DVec3.UnitY * 0.1, (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.06, 0.06, 0.08), Rgb(0.15, 0.15, 0.16));
            Box(crew + new DVec3(0.0, -1.0, 0.0), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.5, 0.02, 0.4), Rgb(0.4, 0.35, 0.25)); // plaque des pieds
            foreach (var side in new[] { -0.2, 0.2 })
                Box(crew + new DVec3(side, -0.55, 0.15), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.01, 0.9, 0.01), Rgb(0.75, 0.75, 0.72));
        }
        // TTCA du commandant : la poignée qui suit la poussée.
        var commander = new DVec3(-Math.Abs(Eye.X), Eye.Y, Eye.Z);
        _consoleCenter = commander + new DVec3(-0.3, -0.6, -0.25);
        var cz = (Eye + new DVec3(0.0, 0.0, 0.1) - _consoleCenter).Normalized();
        var cy = (-DVec3.UnitZ - cz * -DVec3.UnitZ.Dot(cz)).Normalized();
        _consoleAxes = (cy.Cross(cz), cy, cz);
        Box(_consoleCenter, _consoleAxes, new DVec3(0.12, 0.26, 0.04), dark);

        // Éclairage de cabine (projecteurs de plafond).
        var lamp = MeshVertex.Rgba(1f, 0.92f, 0.78f, 0f);
        Box(new DVec3(0.5, ceiling - 0.03, -0.3), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.25, 0.02, 0.08), lamp);
        Box(new DVec3(-0.1, ceiling - 0.03, 0.4), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.25, 0.02, 0.08), lamp);
    }

    /// <summary>Baguette de <paramref name="width"/> m entre deux points, face au pilote (+Z).</summary>
    private void Strip(DVec3 a, DVec3 b, double width, uint color)
    {
        var along = (b - a).Normalized();
        var side = DVec3.UnitZ.Cross(along) * (width * 0.5);
        Quad(a - side, b - side, b + side, a + side, color);
    }

    /// <summary>
    /// Équipiers assis aux autres places (le pilote, c'est la caméra) : la figure
    /// d'astronaute, au plus deux pour rester dans le budget de sommets du poste.
    /// </summary>
    private void AddCrewmates()
    {
        var (eyes, frame) = CrewFigure.Seats(Config);
        var figure = CrewFigure.Seated();
        var count = Math.Min(Math.Min(Part.Crew, eyes.Count), 3);
        var pilot = CrewFigure.PilotSeat(Config);
        for (var i = 0; i < count; i++)
        {
            if (i == pilot)
                continue; // le pilote, c'est nous
            if (_vertices.Count + figure.Positions.Count > SceneView.MaxCockpitVertices - 4000)
                break;
            var (hips, rot) = CrewFigure.Place(eyes[i], frame);
            var first = _vertices.Count;
            for (var k = 0; k < figure.Positions.Count; k++)
                _vertices.Add((hips + rot.Rotate(figure.Positions[k]), rot.Rotate(figure.Normals[k]), -1f, -1f, figure.Colors[k] | 0xFF000000u));
            foreach (var index in figure.Indices)
                _indices.Add(first + index);
        }
    }

    /// <summary>Boîte alignée sur les axes de la pièce ; <paramref name="side"/> : mur latéral (épaisseur selon X).</summary>
    private void BoxAt(double x, double y, double z, double sx, double sy, double sz, uint color, bool side = false) =>
        Box(new DVec3(x, y, z), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(sx, sy, sz), color);

    /// <summary>Disque plat (cadran) de normale <paramref name="n"/>.</summary>
    private void Disc3(DVec3 center, DVec3 n, double r, uint color)
    {
        var u = n.AnyPerpendicular().Normalized();
        var v = n.Cross(u);
        var hub = _vertices.Count;
        _vertices.Add((center, n, -1f, -1f, color));
        for (var i = 0; i <= 16; i++)
        {
            var (s, c) = Math.SinCos(2.0 * Math.PI * i / 16);
            _vertices.Add((center + (u * c + v * s) * r, n, -1f, -1f, color));
        }
        for (var i = 0; i < 16; i++)
            _indices.AddRange([hub, hub + 1 + i, hub + 2 + i]);
    }

    /// <summary>
    /// Grille d'interrupteurs à bascule : leviers métalliques sortant selon <paramref name="normal"/>,
    /// un sur quatre protégé par un cache rouge, des disjoncteurs noirs en fin de ligne.
    /// </summary>
    private void SwitchGrid(DVec3 origin, DVec3 u, DVec3 v, DVec3 normal, int cols, int rows, double step)
    {
        var lever = Rgb(0.78, 0.79, 0.8);
        var guard = Rgb(0.7, 0.12, 0.08);
        var breaker = Rgb(0.05, 0.05, 0.06);
        var w = normal.Cross(u).Normalized();
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < cols; c++)
            {
                var p = origin + u * (c * step) + v * (r * step);
                var kind = (r * 7 + c * 3) % 9;
                if (kind == 0)
                    Box(p + normal * 0.01, (u, w, normal), new DVec3(0.022, 0.022, 0.02), breaker);
                else
                {
                    Box(p + normal * 0.004, (u, w, normal), new DVec3(0.018, 0.018, 0.008), Rgb(0.2, 0.2, 0.21));
                    Box(p + normal * 0.016 + v * 0.004, (u, w, normal), new DVec3(0.006, 0.006, 0.026), lever);
                    if (kind == 4)
                        Box(p + normal * 0.014, (u, w, normal), new DVec3(0.032, 0.04, 0.004), guard);
                }
            }
    }

    /// <summary>Coque intérieure : faces vers l'axe, hublots troués avec embrasure.</summary>
    private void Shell(Func<double, double> rAt, double y0, double y1, uint color, uint frame)
    {
        bool IsWindow(int i, int j)
        {
            if (i < 0 || i >= Rings)
                return false;
            var a = ((360.0 * (j + 0.5) / Segments + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
            foreach (var w in Config.Windows)
                if (Math.Abs(a - w.Angle) <= w.HalfWidth && i >= w.RingLow && i < w.RingHigh)
                    return true;
            return false;
        }

        DVec3 Pt(int i, int j, double outward = 0.0)
        {
            var y = y0 + (y1 - y0) * i / Rings;
            var a = 2.0 * Math.PI * j / Segments;
            var r = rAt(y) + outward;
            return new DVec3(Math.Sin(a) * r, y, -Math.Cos(a) * r); // 0 = avant (−Z)
        }

        for (var i = 0; i < Rings; i++)
        {
            for (var j = 0; j < Segments; j++)
            {
                var a = Pt(i, j);
                var b = Pt(i, j + 1);
                var c2 = Pt(i + 1, j + 1);
                var d = Pt(i + 1, j);
                if (IsWindow(i, j))
                {
                    // Vitre au ras extérieur de l'embrasure.
                    _glass.Add((Pt(i, j, Wall), Pt(i + 1, j, Wall), Pt(i + 1, j + 1, Wall), Pt(i, j + 1, Wall)));
                    // Embrasure : relie le bord intérieur à l'extérieur là où le voisin est plein.
                    if (!IsWindow(i - 1, j)) Quad(a, b, Pt(i, j + 1, Wall), Pt(i, j, Wall), frame);
                    if (!IsWindow(i + 1, j)) Quad(d, Pt(i + 1, j, Wall), Pt(i + 1, j + 1, Wall), c2, frame);
                    if (!IsWindow(i, j - 1)) Quad(a, Pt(i, j, Wall), Pt(i + 1, j, Wall), d, frame);
                    if (!IsWindow(i, j + 1)) Quad(b, c2, Pt(i + 1, j + 1, Wall), Pt(i, j + 1, Wall), frame);
                    continue;
                }
                Quad(a, d, c2, b, color);
            }
        }
    }

    /// <summary>Disque horizontal (trou central facultatif).</summary>
    private void Disc(double y, double r, double hole, bool up, uint color)
    {
        for (var j = 0; j < Segments; j++)
        {
            var a0 = 2.0 * Math.PI * j / Segments;
            var a1 = 2.0 * Math.PI * (j + 1) / Segments;
            var o0 = new DVec3(Math.Sin(a0) * r, y, -Math.Cos(a0) * r);
            var o1 = new DVec3(Math.Sin(a1) * r, y, -Math.Cos(a1) * r);
            var i0 = new DVec3(Math.Sin(a0) * hole, y, -Math.Cos(a0) * hole);
            var i1 = new DVec3(Math.Sin(a1) * hole, y, -Math.Cos(a1) * hole);
            if (up)
                Quad(i0, i1, o1, o0, color);
            else
                Quad(i0, o0, o1, i1, color);
        }
    }

    /// <summary>Couchette inclinée : le pilote est allongé, regard selon −Z du repère Look.</summary>
    private void Seat(DVec3 eye)
    {
        var (x, y, z) = Look;
        var cloth = Rgb(0.32, 0.36, 0.42);
        var metal = Rgb(0.5, 0.5, 0.52);
        Box(eye + y * -0.45 + z * 0.2, Look, new DVec3(0.52, 1.0, 0.07), cloth);   // dossier
        Box(eye + y * 0.12 + z * 0.2, Look, new DVec3(0.3, 0.25, 0.1), cloth);     // appui-tête

        // Jambes relevées : boîte tournée de −0,9 rad autour de X.
        var (s, c) = Math.SinCos(-0.9);
        var legs = (x, y * c + z * s, -y * s + z * c);
        Box(eye + y * -1.0 + z * -0.05, legs, new DVec3(0.5, 0.06, 0.5), cloth);
        foreach (var side in new[] { -0.27, 0.27 })
            Box(eye + x * side + y * -0.4 + z * 0.26, Look, new DVec3(0.03, 1.3, 0.04), metal);
    }

    /// <summary>Face de la planche : quadrilatère texturé par la toile (UV 0..1, v vers le bas).</summary>
    private void PanelFace()
    {
        var (x, y, z) = PanelAxes;
        var c = PanelCenter + z * 0.002;
        var hx = x * (PanelWidth * PanelScale * 0.5);
        var hy = y * (PanelHeight * PanelScale * 0.5);
        var start = _vertices.Count;
        var white = MeshVertex.Rgba(1f, 1f, 1f);
        _vertices.Add((c - hx + hy, z, 0f, 0f, white));
        _vertices.Add((c + hx + hy, z, 1f, 0f, white));
        _vertices.Add((c + hx - hy, z, 1f, 1f, white));
        _vertices.Add((c - hx - hy, z, 0f, 1f, white));
        _indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
    }

    private void Box(DVec3 center, (DVec3 X, DVec3 Y, DVec3 Z) axes, DVec3 size, uint color)
    {
        var (ax, ay, az) = axes;
        var h = size * 0.5;
        DVec3 P(double sx, double sy, double sz) => center + ax * (sx * h.X) + ay * (sy * h.Y) + az * (sz * h.Z);
        Quad(P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), color);       // +Z
        Quad(P(1, -1, -1), P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1), color);   // −Z
        Quad(P(1, -1, 1), P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), color);       // +X
        Quad(P(-1, -1, -1), P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1), color);   // −X
        Quad(P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), P(-1, 1, -1), color);       // +Y
        Quad(P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1), color);   // −Y
    }

    /// <summary>Quadrilatère ; <paramref name="flag"/> −2 marque une vitre (transparente).</summary>
    private void Quad(DVec3 a, DVec3 b, DVec3 c, DVec3 d, uint color, float flag = -1f)
    {
        var n = (b - a).Cross(c - a);
        n = n.LengthSquared() > 1e-18 ? n.Normalized() : DVec3.UnitY;
        var start = _vertices.Count;
        _vertices.Add((a, n, flag, flag, color));
        _vertices.Add((b, n, flag, flag, color));
        _vertices.Add((c, n, flag, flag, color));
        _vertices.Add((d, n, flag, flag, color));
        _indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
    }

    private static uint Rgb(double r, double g, double b) => MeshVertex.Rgba((float)r, (float)g, (float)b);

    // ------------------------------------------------------------------ par frame

    /// <summary>Pièce → repère racine (position et rotation).</summary>
    private (DVec3 Origin, DQuat Rotation) PartToWorld(Vessel vessel, DVec3 vesselAbs) =>
        (vesselAbs + vessel.Attitude.Rotate(Part.Position - vessel.CenterOfMassLocal), vessel.Attitude * Part.Rotation);

    /// <summary>
    /// Caméra à l'œil du pilote, tête tournée de <paramref name="yaw"/> (gauche/droite)
    /// et <paramref name="pitch"/> (haut/bas) autour du regard au repos.
    /// </summary>
    public void CameraBasis(Vessel vessel, DVec3 vesselAbs, double yaw, double pitch,
        out DVec3 position, out DVec3 forward, out DVec3 up)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var (x, y, z) = Look;
        var head = DQuat.FromAxisAngle(y, yaw) * DQuat.FromAxisAngle(x, pitch);
        position = origin + q.Rotate(Eye);
        forward = q.Rotate(head.Rotate(-z)).Normalized();
        up = q.Rotate(head.Rotate(y)).Normalized();
    }

    /// <summary>Ajoute l'intérieur à la scène (mètres relatifs à la caméra) ; manette selon la poussée.</summary>
    public void Fill(SceneView scene, Vessel vessel, DVec3 vesselAbs, DVec3 camPos)
    {
        // Partie dynamique : la poignée de la manette suit la poussée.
        _vertices.RemoveRange(_staticVertexCount, _vertices.Count - _staticVertexCount);
        _indices.RemoveRange(_staticIndexCount, _indices.Count - _staticIndexCount);
        if (_layers.Count > _staticVertexCount)
            _layers.RemoveRange(_staticVertexCount, _layers.Count - _staticVertexCount);
        var (cx, cy, cz) = _consoleAxes;
        var travel = (vessel.Throttle - 0.5) * ThrottleTravel;
        if (_modeledThrottle)
        {
            // Levier sombre sur sa fente, pommeau orange au survol.
            Box(_consoleCenter + cy * travel + cz * 0.02, _consoleAxes, new DVec3(0.012, 0.012, 0.04), Rgb(0.55, 0.56, 0.58));
            Box(_consoleCenter + cy * travel + cz * 0.045, _consoleAxes, new DVec3(0.035, 0.025, 0.025),
                ThrottleHot ? Rgb(1.0, 0.55, 0.2) : Rgb(0.14, 0.14, 0.15));
            Box(_consoleCenter + cz * 0.002, _consoleAxes, new DVec3(0.012, ThrottleTravel + 0.02, 0.004), Rgb(0.03, 0.03, 0.03));
        }
        else
        {
            Box(_consoleCenter + cy * travel + cz * 0.05, _consoleAxes, new DVec3(0.07, 0.035, 0.09),
                ThrottleHot ? Rgb(1.0, 0.45, 0.3) : Rgb(0.75, 0.2, 0.15));
            Box(_consoleCenter + cz * 0.022, _consoleAxes, new DVec3(0.02, 0.26, 0.004), Rgb(0.05, 0.05, 0.05));
        }

        // Vitres en dernier : le renderer les dessine à part, avec mélange.
        var glassStart = _indices.Count;
        foreach (var (a, b, c2, d) in _glass)
            Quad(a, b, c2, d, MeshVertex.Rgba(1f, 1f, 1f), flag: -2f);
        foreach (var (a, b, c2) in _glassTriangles)
        {
            var normal = (b - a).Cross(c2 - a);
            normal = normal.LengthSquared() > 1e-18 ? normal.Normalized() : DVec3.UnitY;
            var start = _vertices.Count;
            var white = MeshVertex.Rgba(1f, 1f, 1f);
            _vertices.Add((a, normal, -2f, -2f, white));
            _vertices.Add((b, normal, -2f, -2f, white));
            _vertices.Add((c2, normal, -2f, -2f, white));
            _indices.AddRange([start, start + 1, start + 2]);
        }

        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var rel = origin - camPos;
        var n = Math.Min(_vertices.Count, SceneView.MaxCockpitVertices);
        for (var i = 0; i < n; i++)
        {
            var (p, normal, u, v, color) = _vertices[i];
            var w = rel + q.Rotate(p);
            var nw = q.Rotate(normal);
            scene.CockpitVertices[i] = new CockpitVertex
            {
                X = (float)w.X, Y = (float)w.Y, Z = (float)w.Z,
                Nx = (float)nw.X, Ny = (float)nw.Y, Nz = (float)nw.Z,
                U = u, V = v,
                Color = color,
                Layer = i < _layers.Count ? _layers[i] : -1f,
            };
        }
        scene.CockpitVertexCount = n;

        var m = 0;
        foreach (var index in _indices)
        {
            if (m >= SceneView.MaxCockpitIndices)
                break;
            if (index < n)
                scene.CockpitIndices[m++] = (uint)index;
        }
        scene.CockpitIndexCount = m - m % 3;
        scene.CockpitGlassStart = Math.Min(glassStart, scene.CockpitIndexCount);
        scene.CanvasOrigin = CanvasOrigin;
    }

    /// <summary>Course de la poignée des gaz (m) de 0 à 100 % (réglable par poste modélisé).</summary>
    public double ThrottleTravel { get; private set; } = 0.24;

    /// <summary>
    /// Position des gaz (0..1, non bornée) sous un rayon, dans le plan de la poignée,
    /// et si le rayon touche la poignée elle-même ; null s'il manque la console.
    /// </summary>
    public (double Throttle, bool OnHandle)? ThrottleAt(Vessel vessel, DVec3 vesselAbs, DVec3 rayOrigin, DVec3 rayDirection)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var (ax, ay, az) = _consoleAxes;
        var nx = q.Rotate(ax);
        var ny = q.Rotate(ay);
        var nz = q.Rotate(az);
        var center = origin + q.Rotate(_consoleCenter + az * 0.05);

        var denom = rayDirection.Dot(nz);
        if (Math.Abs(denom) < 1e-9)
            return null;
        var t = (center - rayOrigin).Dot(nz) / denom;
        if (t <= 0.0 || t > 2.0)
            return null;

        var hit = rayOrigin + rayDirection * t - center;
        var x = hit.Dot(nx);
        var y = hit.Dot(ny);
        var throttle = y / ThrottleTravel + 0.5;
        var handle = (vessel.Throttle - 0.5) * ThrottleTravel;
        var onHandle = Math.Abs(x) < 0.06 && Math.Abs(y - handle) < 0.04;
        return (throttle, onHandle);
    }

    /// <summary>
    /// Pixel de la toile visé par un rayon (origine et direction, repère racine),
    /// ou null s'il manque la planche.
    /// </summary>
    public (float X, float Y)? PanelPixel(Vessel vessel, DVec3 vesselAbs, DVec3 rayOrigin, DVec3 rayDirection)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var center = origin + q.Rotate(PanelCenter);
        var (ax, ay, az) = PanelAxes;
        var nx = q.Rotate(ax);
        var ny = q.Rotate(ay);
        var nz = q.Rotate(az);

        var denom = rayDirection.Dot(nz);
        if (Math.Abs(denom) < 1e-9)
            return null;
        var t = (center - rayOrigin).Dot(nz) / denom;
        if (t <= 0.0)
            return null;

        var hit = rayOrigin + rayDirection * t - center;
        var u = hit.Dot(nx) / (PanelWidth * PanelScale) + 0.5;
        var v = 0.5 - hit.Dot(ny) / (PanelHeight * PanelScale);
        if (u < 0.0 || u > 1.0 || v < 0.0 || v > 1.0)
            return null;
        return ((float)(u * SceneView.CanvasWidth), (float)(v * SceneView.CanvasHeight));
    }
}
