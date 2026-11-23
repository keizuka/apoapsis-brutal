using Apoapsis.Agc;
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
/// <summary>Action d'un interrupteur 3D de la planche Apollo.</summary>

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
        : this(part, config, null)
    {
    }

    /// <param name="console3d">Planche Apollo dessinée en 3D (interrupteurs cliquables) :
    /// null = réglage APOAPSIS_PLANCHE (désactivée par défaut, le scan de la MDC suffit).</param>
    public CockpitInterior(Part part, CockpitModule config, bool? console3d, string? deckPath = null)
    {
        Part = part;
        Config = config;
        _console3d = console3d;
        _deckPath = deckPath;
        Build();
    }

    public Part Part { get; }

    /// <summary>Fichier de planche réellement lu (null : copie compilée).</summary>
    public string? DeckFile { get; private set; }

    /// <summary>Date de dernière écriture du fichier au moment de la construction.</summary>
    public DateTime DeckStamp { get; private set; }

    public CockpitModule Config { get; }

    /// <summary>Œil et base du regard au repos (repère de la pièce) : X droite, Y tête, Z arrière.</summary>
    public DVec3 Eye { get; private set; }
    public (DVec3 X, DVec3 Y, DVec3 Z) Look { get; private set; }

    /// <summary>
    /// Navette : œil au poste arrière (bras robotique, A8U, et hublots arrière W9/W10 sur la soute) au lieu du siège
    /// du commandant. Repère de la pièce (Y vers l'avant, Z vers le haut).
    /// </summary>
    public bool AftStation { get; set; }
    public static readonly DVec3 AftEye = new(-0.9, 1.75, 2.5), AftLook = new(-0.2, -1.0, -0.08);

    /// <summary>Planche : centre et axes (X droite, Y haut, Z vers le pilote), repère de la pièce.</summary>
    public DVec3 PanelCenter { get; private set; }

    /// <summary>Échelle physique de la planche (la toile garde sa définition) : 1, ou moins dans un petit poste.</summary>
    public double PanelScale { get; private set; } = 1.0;
    public (DVec3 X, DVec3 Y, DVec3 Z) PanelAxes { get; private set; }

    private DVec3 _consoleCenter;

    /// <summary>Poste modélisé : poignée sombre (le rouge vif reste aux postes construits).</summary>
    private bool _modeledThrottle;
    private (DVec3 X, DVec3 Y, DVec3 Z) _consoleAxes;

    /// <summary>Poste Apollo : la planche est construite en 3D, sans toile ImGui.</summary>
    private bool _apolloConsole;

    /// <summary>La planche 3D a-t-elle été construite (APOAPSIS_SANS_PLANCHE=1 la saute).</summary>
    private bool _consoleBuilt;

    private readonly bool? _console3d;

    /// <summary>La planche a-t-elle une toile ImGui (écrans MFD) à dessiner ?</summary>
    public bool HasCanvas => !_apolloConsole && !_modelInstruments;

    /// <summary>Afficheur de l'AGC à recopier sur le DSKY 3D (null : afficheurs éteints).</summary>
    public Dsky? DskyState { get; set; }

    /// <summary>Interrupteurs 3D de la planche Apollo (positions, action, libellé).</summary>
    private sealed record CockpitSwitch(double U, double V, string Action, double Param, string Arg, string Label);
    private readonly List<CockpitSwitch> _switches = [];
    private readonly List<CockpitControl> _screens = [];
    private readonly string? _deckPath;
    private readonly Dictionary<int, bool> _switchLocal = [];

    /// <summary>Index de l'interrupteur survolé (surbrillance), −1 sinon.</summary>
    public int SwitchHot { get; set; } = -1;

    /// <summary>Pilote automatique engagé (dessin du levier AP).</summary>
    public bool AutopilotOn { get; set; }

    // ------------------------------------------------------------------ construction

    /// <summary>
    /// Nom du poste modélisé que porterait cette cabine ("" : aucune). Les pièces
    /// nomment leur fichier (« deck » / « interior ») ; les anciens styles le
    /// déduisent de leur genre.
    /// </summary>
    public static string ModelDeckName(CockpitModule module) =>
        module.Interior is { Length: > 0 } interior ? interior
        : module.Deck is { Length: > 0 } deck ? deck
        : module.Style == "navette" ? "navette/poste"
        : "";

    /// <summary>Le poste affiché vient-il du modèle 3D (et non de l'habitacle construit ici) ?</summary>
    public bool ModeledDeck { get; private set; }

    /// <summary>Le poste a un intérieur modélisé présent sur le disque.</summary>
    public static bool HasModeledDeck(CockpitModule module) =>
        ModelDeckName(module) is { Length: > 0 } name
        && Models.ModelLibrary.PathOf(name + ".json") is not null
        && Models.ModelLibrary.PathOf(name + ".glb") is not null;

    private void Build()
    {
        if (Config.Deck.Length > 0 && BuildModeledDeck(Config.Deck))
        {
            ModeledDeck = true;
            AddCrewmates();
            _staticVertexCount = _vertices.Count;
            _staticIndexCount = _indices.Count;
            return;
        }
        if (Config.Style is "navette" or "avion" or "train")
        {
            if (Config.Style == "navette")
                BuildShuttleDeck();
            else if (Config.Style == "train")
                BuildTrainCab();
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
        // Pièce perso au poste aménagé (éditeur de poste) : sa planche se pose sur le panneau.
        if (CockpitDeck.IsPlayerDeck(c.Deck) && LoadDeck() is { } playerDeck && (playerDeck.Controls.Count > 0 || playerDeck.Shapes.Count > 0))
            BuildGenericConsole(playerDeck, backing: playerDeck.Backing,
                width: playerDeck.BackingWidth > 0.0 ? playerDeck.BackingWidth : PanelWidth,
                height: playerDeck.BackingHeight > 0.0 ? playerDeck.BackingHeight : PanelHeight);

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
        {
            ModeledDeck = true;
            return;
        }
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
        // La cabine est celle de la pièce (module "interior"), même si la planche
        // éditée est un autre fichier : changer de planche ne change plus l'intérieur.
        if (Config.Interior is { Length: > 0 } interior)
            name = interior;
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
        // Place de droite (poste biplace) : œil du pilote des ancres (sinon en miroir), regard
        // en miroir.
        if (Config is { Style: "biplace", RightSeat: true })
        {
            Eye = anchors?["eye_pilot"] is not null ? V("eye_pilot") : new DVec3(-Eye.X, Eye.Y, Eye.Z);
            d = new DVec3(-d.X, d.Y, d.Z);
        }
        var z0 = -d;
        var x0 = V("up").Cross(z0).Normalized();
        Look = (x0, z0.Cross(x0), z0);

        PanelCenter = V("panel_center");
        PanelAxes = (V("panel_x"), V("panel_y"), V("panel_z"));
        PanelScale = (double?)anchors?["panel_scale"] ?? 1.0;
        // « panel »: false dans les ancres : le modèle apporte sa propre console
        // (intérieur MDC) et l'on ne pose aucune planche par-dessus.
        var panel = (bool?)anchors?["panel"] ?? true;
        // Le poste Apollo a sa planche en vraie 3D (outils ci-dessous), sans toile.
        // APOAPSIS_SANS_PLANCHE=1 : garder le panneau du modèle (captures de référence).
        if (name == "apollo/poste")
        {
            _apolloConsole = true;
            // console3d: true (éditeur, tests) ou APOAPSIS_PLANCHE_DECOR=1 : la
            // planche de référence en 3D, par-dessus l'intérieur modélisé.
            if (panel || _console3d == true || Environment.GetEnvironmentVariable("APOAPSIS_PLANCHE_DECOR") == "1")
            {
                // Par defaut, la planche du scan (vraie MDC numérisée) suffit : la planche
                // procédurale la recouvrait d'un pastiche. APOAPSIS_PLANCHE=1 la remet.
                // La planche du JSON remplace le panneau d'origine dès qu'elle a du contenu :
                // les modifications de l'éditeur se voient donc en jeu. APOAPSIS_PLANCHE_DECOR=1
                // remet le poste décoratif (cadrans, disjoncteurs) pour référence.
                var deckForApollo = LoadDeck();
                if (_console3d == true || Environment.GetEnvironmentVariable("APOAPSIS_PLANCHE_DECOR") == "1")
                {
                    // Poste décoratif (cadrans, disjoncteurs, DSKY) : référence et tests.
                    BuildApolloConsole();
                }
                else if (deckForApollo is { } apolloDeck && (apolloDeck.Controls.Count > 0 || apolloDeck.Shapes.Count > 0))
                {
                    // Le fond de planche est un choix du fichier : une planche dessinée à la
                    // main n'en veut pas (elle couvrirait tout), celle d'Apollo l'active.
                    BuildGenericConsole(apolloDeck,
                        backing: apolloDeck.Backing,
                        width: apolloDeck.BackingWidth > 0.0 ? apolloDeck.BackingWidth : PanelWidth * PanelScale,
                        height: apolloDeck.BackingHeight > 0.0 ? apolloDeck.BackingHeight : 0.80,
                        folded: true);
                }
            }
        }
        else if (panel && Environment.GetEnvironmentVariable("APOAPSIS_SANS_PLANCHE") != "1")
        {
            PanelFace();
            // Planche pilotée par les données sur les autres capsules : la face du panneau
            // du modèle reçoit les formes et les contrôles du fichier de la pièce.
            if (LoadDeck() is { } other && (other.Controls.Count > 0 || other.Shapes.Count > 0))
                BuildGenericConsole(other);
        }
        _consoleCenter = V("throttle_center");
        _consoleAxes = (V("throttle_x"), V("throttle_y"), V("throttle_z"));
        ThrottleTravel = (double?)anchors?["throttle_travel"] ?? ThrottleTravel;
        _modeledThrottle = true;

        // Instruments vivants du poste Apollo : touches et voyants du DSKY, billes FDAI,
        // repérés par les noms de nœuds du fichier exporté (avant de copier le maillage,
        // pour pouvoir écarter les chiffres figés du DSKY).
        if (name == "apollo/poste")
        {
            AnchorApolloInstruments(model);
            DressApolloHatch(model);
        }
        else if (name == "apollo/lm_poste")
        {
            // Poste du LM (projet lm_cockpit) : DSKY du panneau 4, billes FDAI des panneaux
            // 1 et 2 (mêmes noms que dans le CM), commandes des panneaux 1 à 4.
            AnchorApolloInstruments(model, "P4");
            AnchorModelSwitches(model, "apollo_lm");
        }
        else if (name == "capsules/friendship7")
        {
            AnchorModelSwitches(model, "mercury_ma6");
            AnchorModelGauges(model);
        }
        else if (name == "capsules/gemini12")
        {
            // Poste de Gemini 12 (projet gemini_cockpit) : commandes, aiguilles, compteurs,
            // billes FDAI des panneaux du commandant et du pilote.
            AnchorModelSwitches(model, GeminiSwitchActions.Table);
            AnchorModelGauges(model);
            AnchorFdaiBalls(model.Nodes, ["CDR.FDAI.Ball", "PLT.FDAI.Ball"]);
            AnchorLamps(model);
        }
        else if (name == "navette/poste")
        {
            AnchorModelSwitches(model, "navette_ov104");
            AnchorMdus(model);
            AnchorTalkbacks(model);
            AnchorLamps(model);
        }
        AddDeckMesh(model.Mesh);
        foreach (var extra in names.Skip(1))
            if (Models.ModelLibrary.File(extra + ".glb") is { } more)
                AddDeckMesh(more.Mesh);
        // Cadres de hublots procéduraux : seulement sur l'ancien scan (le modèle MDC
        // a ses hublots et ses joints). « windows »: false dans les ancres les coupe.
        if (name == "apollo/poste" && (bool?)anchors?["windows"] != false)
            DressApolloWindows();
        LoadSwitchState();
        return true;
    }

    /// <summary>
    /// Accroche les instruments vivants sur le poste modélisé : le fichier nomme chaque
    /// touche et chaque voyant du DSKY (P2.DSKY.Key_…, P2.DSKY.Lamp_…), ainsi que les
    /// billes FDAI. Sans ces nœuds, le poste reste purement décoratif.
    /// </summary>
    private void AnchorApolloInstruments(Models.ImportedModel model, string dskyPanel = "P2")
    {
        var nodes = model.Nodes;
        // Noms des nœuds du DSKY : panneau 2 de la MDC (CM), panneau 4 du LM.
        var dsky = dskyPanel + ".DSKY.";
        if (!nodes.TryGetValue(dsky + "Key_5", out var key5))
            return;
        var ax = key5.AxisX;
        var ay = key5.AxisY;
        var az = key5.AxisZ;
        _dskyAxes = (ax, ay, az);

        (string Node, DskyKey Key)[] keys =
        [
            (dsky + "Key_0", DskyKey.D0), (dsky + "Key_1", DskyKey.D1),
            (dsky + "Key_2", DskyKey.D2), (dsky + "Key_3", DskyKey.D3),
            (dsky + "Key_4", DskyKey.D4), (dsky + "Key_5", DskyKey.D5),
            (dsky + "Key_6", DskyKey.D6), (dsky + "Key_7", DskyKey.D7),
            (dsky + "Key_8", DskyKey.D8), (dsky + "Key_9", DskyKey.D9),
            (dsky + "Key_VERB", DskyKey.Verb), (dsky + "Key_NOUN", DskyKey.Noun),
            (dsky + "Key_PLUS", DskyKey.Plus), (dsky + "Key_MINUS", DskyKey.Minus),
            (dsky + "Key_CLR", DskyKey.Clear), (dsky + "Key_ENTR", DskyKey.Enter),
            (dsky + "Key_KEY_REL", DskyKey.KeyRel), (dsky + "Key_PRO", DskyKey.Pro),
            (dsky + "Key_RSET", DskyKey.Reset),
        ];
        foreach (var (node, key) in keys)
            if (nodes.TryGetValue(node, out var n))
                _modelDskyKeys.Add((key, n.Position + az * 0.006, 0.012));

        // Chiffres du modèle : la plaque porte une lecture figée. On l'écarte du maillage
        // et l'on redessine les segments au même endroit, directement sur la cabine.
        if (nodes.TryGetValue(dskyPanel + ".Labels.ElDigits", out var el) && el.VertexCount > 0)
            _hiddenModelVertices.Add((el.FirstVertex, el.VertexCount));
        _dskyKeyOrigin = key5.Position;
        _dskyCenter = key5.Position + az * 0.006;

        // Voyants : une lentille par nœud (toutes peintes éteintes dans le modèle), allumée
        // selon l'état de l'AGC par l'éclairage dessiné par-dessus.
        foreach (var (nodeName, n) in nodes)
        {
            if (!nodeName.StartsWith(dsky + "Lamp_", StringComparison.Ordinal) || n.Size.LengthSquared() < 1e-12)
                continue;
            _modelDskyLamps.Add((nodeName[(dsky + "Lamp_").Length..], n.Position + az * 0.003,
                Math.Abs(n.Size.Dot(ax)), Math.Abs(n.Size.Dot(ay))));
        }

        // Billes FDAI (pilote et commandant).
        AnchorFdaiBalls(nodes, ["P1.FDAI1.Ball", "P2.FDAI2.Ball"]);

        AnchorModelSwitches(model, "apollo_mdc");

        _modelInstruments = _modelDskyKeys.Count > 0;
    }

    /// <summary>Table de commandes du poste modélisé (Data/switches/&lt;table&gt;.json), vide sans commandes.</summary>
    public string SwitchTableId { get; private set; } = "";

    /// <summary>
    /// Leviers, caches, boutons, poignées en T et glissières du poste modélisé : la table
    /// (tools/apollo/interrupteurs.py) donne leurs positions ; le fichier les nomme
    /// &lt;commande&gt;.Lever / .Cover / .Button / .Handle / .Slider, levier en haut, glissière
    /// dans sa position de départ.
    /// </summary>
    private static readonly SwitchSpec KeySpec = new(1, "", "", false, true, "button");

    /// <summary>
    /// Écrans MEDS de la navette (&lt;panneau&gt;.&lt;MDU&gt;.Screen, UV 0..1 sur la face) : chacun
    /// reçoit une tuile carrée de la toile, où Apoapsis.Editor/ShuttleMedsUi dessine son format.
    /// </summary>
    private void AnchorMdus(Models.ImportedModel model)
    {
        var screens = model.Nodes.Where(kv => kv.Key.EndsWith(".Screen", StringComparison.Ordinal) && kv.Value.VertexCount > 0)
            .OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        for (var i = 0; i < screens.Count && i < 15; i++)
            _mdus.Add(new Mdu(screens[i].Key[..^".Screen".Length], screens[i].Value.FirstVertex, screens[i].Value.VertexCount, i));
        _mduOffsetPending = _mdus.Count > 0;
    }

    /// <summary>
    /// Voyants à drapeau (talkbacks) suivis par le jeu : train (F6/F8 GEAR_NOSE, _LEFT, _RIGHT)
    /// et portes de soute (R13L). Le drapeau gris du modèle est recouvert chaque frame.
    /// </summary>
    private void AnchorTalkbacks(Models.ImportedModel model)
    {
        foreach (var (nodeName, n) in model.Nodes)
        {
            if (!nodeName.EndsWith(".Flag", StringComparison.Ordinal) || n.VertexCount == 0)
                continue;
            var name = nodeName[..^5];
            if (!(name.EndsWith(".GEAR_NOSE", StringComparison.Ordinal) || name.EndsWith(".GEAR_LEFT", StringComparison.Ordinal)
                  || name.EndsWith(".GEAR_RIGHT", StringComparison.Ordinal) || name == "R13L.PL_BAY_DOOR_TB"))
                continue;
            var depth = Math.Abs(n.Size.Dot(n.AxisZ));
            _talkbacks.Add((name, (n.Min + n.Max) * 0.5 + n.AxisZ * (depth * 0.5 + 0.0008), n.AxisX, n.AxisY, n.AxisZ,
                Math.Abs(n.Size.Dot(n.AxisX))));
        }
    }

    private readonly List<(string Name, DVec3 Center, DVec3 Ax, DVec3 Ay, DVec3 Az, double Size)> _talkbacks = [];

    /// <summary>
    /// Lentilles des annonciateurs (&lt;panneau&gt;.&lt;nom&gt;.Lens, 110 sur la navette) : le verre
    /// du modèle reste éteint, le jeu peint la pastille allumée par-dessus, à 0,9 mm du verre.
    /// </summary>
    private readonly List<(string Name, DVec3 Center, DVec3 Ax, DVec3 Ay, double W, double H)> _lamps = [];

    private void AnchorLamps(Models.ImportedModel model)
    {
        foreach (var (nodeName, n) in model.Nodes)
        {
            if (!nodeName.EndsWith(".Lens", StringComparison.Ordinal) || n.VertexCount == 0)
                continue;
            var ax = n.AxisX.LengthSquared() > 1e-18 ? n.AxisX.Normalized() : DVec3.UnitX;
            var ay = n.AxisY.LengthSquared() > 1e-18 ? n.AxisY.Normalized() : DVec3.UnitY;
            var az = n.AxisZ.LengthSquared() > 1e-18 ? n.AxisZ.Normalized() : ax.Cross(ay);
            var w = Math.Abs(n.Size.Dot(ax));
            var h = Math.Abs(n.Size.Dot(ay));
            if (w <= 1e-4 || h <= 1e-4)
                continue;
            var depth = Math.Abs(n.Size.Dot(az));
            _lamps.Add((nodeName[..^5], (n.Min + n.Max) * 0.5 + az * (depth * 0.5 + 0.0009), ax, ay, w, h));
        }
    }

    /// <summary>
    /// Pastilles allumées : vert pour ce qui tourne (pilotes de vol, valves de pile,
    /// réservoirs d'eau, GPC), ambre pour la veille, rouge clignotant pour l'alarme.
    /// </summary>
    private void DrawLamps(Vessel v, bool powered)
    {
        if (_lamps.Count == 0)
            return;
        var t = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        var blink = t % 1.4 < 0.82;
        var hot = false;
        foreach (var part in v.Parts)
            if (part.MaxTemp > 0.0 && part.Temperature / part.MaxTemp > 0.92)
                hot = true;
        var alarm = hot || (v.BayDoors > 0.001 && v.BayDoors < 0.999);
        var off = Rgb(0.06, 0.06, 0.062);
        var green = Rgb(0.10, 0.62, 0.22);
        var amber = Rgb(0.42, 0.33, 0.09);
        var gemini = SwitchTableId == GeminiSwitchActions.Table;
        foreach (var (name, center, ax, ay, w, h) in _lamps)
        {
            uint color;
            // Gemini : seuls les voyants de l'OBC et de l'IVI sont suivis, les autres
            // gardent le verre du modèle.
            if (gemini)
            {
                if (!powered || GeminiSwitchActions.ObcLamp(name, Obc, RadarLock) is not { } lit)
                    continue;
                // pastille allumée puis son libellé gravé (F, A, L, R, U, D, COMP, MALF)
                FlatQuad(center, ax, ay, w * 0.8, h * 0.8, lit);
                var label = name[(name.IndexOf('.') + 1)..] switch
                {
                    "IVI_FWD" => "F", "IVI_AFT" => "A", "IVI_L" => "L", "IVI_R" => "R", "IVI_UP" => "U", "IVI_DN" => "D",
                    "COMP_LT" => "COMP", "MALF_LT" => "MALF", "RADAR_LOCK_ON" => "LOCK", _ => "",
                };
                FlatText(center + ax.Cross(ay).Normalized() * 0.0003, ax, ay, Math.Min(h * 0.45, w * 0.9 / Math.Max(label.Length, 1)),
                    label, Rgb(0.05, 0.05, 0.05));
                continue;
            }
            else if (!powered)
                color = off;
            else if (name.StartsWith("F7.CW", StringComparison.Ordinal))
                color = alarm && blink ? Rgb(1.0, 0.72, 0.10) : off;
            // GPC : la ligne « en marche » des cinq calculateurs (le 5e en secours).
            else if (name.StartsWith("O1.GPC_STATUS", StringComparison.Ordinal))
                color = name[^2] != '1' ? off : name[^1] == '5' ? amber : green;
            else if (name.StartsWith("L1.SMOKE_DETECTION", StringComparison.Ordinal))
                color = hot && blink ? Rgb(1.0, 0.18, 0.10) : Rgb(0.12, 0.05, 0.05);
            else if (name.StartsWith("F3.", StringComparison.Ordinal))
                color = off;
            else if (name.StartsWith("A8U.RMS", StringComparison.Ordinal) || name.StartsWith("A2.LOS_RATES", StringComparison.Ordinal))
                color = off;
            else if (name.StartsWith("R1.FC", StringComparison.Ordinal) || name.StartsWith("C3.FC_REACT_VLV_LAMP", StringComparison.Ordinal)
                     || name.StartsWith("L1.H2O_TK", StringComparison.Ordinal))
                color = green;
            else
                color = amber;
            FlatQuad(center, ax, ay, w * 0.64, h * 0.64, color);
        }
    }

    /// <summary>
    /// Talkbacks : « UP »/« DN » (train), « CL »/« OP » (soute) sur fond gris, bandes noires et
    /// blanches pendant la course ou sans courant, comme à bord.
    /// </summary>
    private void DrawTalkbacks(Vessel v, bool powered)
    {
        var gray = MeshVertex.Rgba(0.62f, 0.62f, 0.60f);
        var black = MeshVertex.Rgba(0.03f, 0.03f, 0.03f);
        var white = MeshVertex.Rgba(0.92f, 0.92f, 0.90f);
        foreach (var (name, center, ax, ay, az, size) in _talkbacks)
        {
            string? text;
            if (name == "R13L.PL_BAY_DOOR_TB")
                text = v.BayDoors >= 0.999 ? "OP" : v.BayDoors <= 0.001 ? "CL" : null;
            else
                text = v.GearExtension >= 0.99 ? "DN" : v.GearExtension <= 0.01 ? "UP" : null;
            if (!powered)
                text = null;
            if (text is null)
            {
                FlatQuad(center, ax, ay, size, size, black);
                var d = (ax + ay).Normalized();
                var e = (ax - ay).Normalized();
                var a = size * 0.5 * Math.Sqrt(2.0);
                var w = size * 0.13;
                for (var k = -3; k <= 3; k++)
                {
                    var o = k * size * 0.22;
                    var len = 2.0 * (a - Math.Abs(o)) - w;
                    if (len > w)
                        FlatQuad(center + e * o + az * 0.0003, d, e, len, w, white);
                }
                continue;
            }
            FlatQuad(center, ax, ay, size, size, gray);
            FlatText(center + az * 0.0003, ax, ay, size * 0.42, text, black);
        }
    }

    /// <summary>Texte en police 5×7 centré en <paramref name="center"/>, dans le plan (ax, ay).</summary>
    private void FlatText(DVec3 center, DVec3 ax, DVec3 ay, double height, string text, uint color)
    {
        var px = height / 7.0;
        var advance = px * 6.0;
        var x0 = -(text.Length * advance - px) * 0.5;
        for (var i = 0; i < text.Length; i++)
        {
            if (!Font5x7.TryGetValue(char.ToUpperInvariant(text[i]), out var rows))
                continue;
            for (var row = 0; row < 7; row++)
                for (var col = 0; col < 5; col++)
                    if (rows[row][col] == '#')
                        FlatQuad(center + ax * (x0 + i * advance + (col + 0.5) * px) + ay * ((3 - row) * px),
                            ax, ay, px * 0.92, px * 0.92, color);
        }
    }

    /// <summary>Écran MEDS : nom (F7.CRT1), sommets de sa face dans le maillage du poste, tuile de la toile.</summary>
    public sealed record Mdu(string Name, int First, int Count, int Tile);

    private readonly List<Mdu> _mdus = [];
    private bool _mduOffsetPending;

    public IReadOnlyList<Mdu> Mdus => _mdus;

    public bool HasMdus => _mdus.Count > 0;

    /// <summary>Pages des écrans et claviers DPS (navette).</summary>
    public ShuttleMeds Meds { get; } = new();

    /// <summary>Tuile carrée de la toile pour l'écran MEDS <paramref name="index"/> (5 par rangée).</summary>
    public static (int X, int Y, int W, int H) MduTile(int index)
    {
        const int size = 340, pad = 16;
        return (pad + index % 5 * (size + pad), pad + index / 5 * (size + pad), size, size);
    }

    private void AnchorModelSwitches(Models.ImportedModel model, string tableId)
    {
        var nodes = model.Nodes;
        var table = SwitchTable.LoadEmbedded(tableId);
        foreach (var (nodeName, n) in nodes)
        {
            var dot = nodeName.LastIndexOf('.');
            if (dot < 0 || n.VertexCount == 0)
                continue;
            // Touches des écrans MEDS et des claviers DPS de la navette : poussoirs hors table,
            // nommés par le nœud entier (F7.CRT1.Key3, C2.KEYBOARD_CDR.Key_PRO, F6.CDR1.Power).
            // Clavier de l'MDIU de Gemini : PLT.MDIU_KEYS.Key_1 … Key_9.
            if (tableId == "navette_ov104" && (nodeName.Contains(".Key", StringComparison.Ordinal) || nodeName.EndsWith(".Power", StringComparison.Ordinal))
                || tableId == GeminiSwitchActions.Table && nodeName.Contains(".Key_", StringComparison.Ordinal))
            {
                _modelSwitches.Add(new ModelSwitch
                {
                    Name = nodeName, Kind = "button", Spec = KeySpec,
                    Pivot = n.Position, AxisX = n.AxisX, AxisY = n.AxisY, AxisZ = n.AxisZ,
                    Center = (n.Min + n.Max) * 0.5, Radius = Math.Max(n.Size.Length() * 0.4, 0.006),
                    First = n.FirstVertex, Count = n.VertexCount,
                });
                continue;
            }
            var kind = nodeName[(dot + 1)..] switch
            {
                "Lever" => "lever", "Cover" => "cover", "Button" => "button",
                "Handle" => "handle", "Slider" => "slide", "Knob" => "rotary", _ => "",
            };
            if (kind.Length == 0 || !table.TryGetValue(nodeName[..dot], out var spec))
                continue;
            if (kind == "button" && !spec.Button || kind is "handle" or "slide" or "rotary" && spec.Kind != kind)
                continue;
            _modelSwitches.Add(new ModelSwitch
            {
                Name = nodeName[..dot], Kind = kind, Spec = spec,
                Pivot = n.Position, AxisX = n.AxisX, AxisY = n.AxisY, AxisZ = n.AxisZ,
                Center = (n.Min + n.Max) * 0.5,
                Radius = kind == "lever" ? 0.008 : Math.Max(n.Size.Length() * 0.4, 0.006),
                First = n.FirstVertex, Count = n.VertexCount,
                // Leviers sous cache : en bas (OFF) derrière leur cache fermé ; leviers à rappel
                // au milieu ; glissière et sélecteur à leur cran de départ.
                State = kind switch
                {
                    "lever" => spec.Guard ? -1 : spec.Center ? 0 : 1,
                    "slide" or "rotary" => spec.Initial,
                    _ => 0,
                },
            });
        }
        _switchOffsetPending = _modelSwitches.Count > 0;
        if (_modelSwitches.Count > 0)
            SwitchTableId = tableId;
    }

    /// <summary>
    /// Instruments du poste de Friendship 7 : aiguilles des cadrans (&lt;cadran&gt;.Needle,
    /// .Needle2), de l'indicateur d'attitude (.NeedleRoll/Pitch/Yaw), de l'horloge
    /// (.HandHour/Min/Sec) et globe de navigation (.Globe).
    /// </summary>
    /// <summary>Billes FDAI nommées du modèle : maillages tournés avec l'attitude.</summary>
    private void AnchorFdaiBalls(IReadOnlyDictionary<string, Models.ModelNode> nodes, string[] names)
    {
        foreach (var ballName in names)
        {
            if (!nodes.TryGetValue(ballName, out var ball))
                continue;
            _modelFdais.Add((ball.Position, ball.AxisX, ball.AxisY, ball.AxisZ,
                Math.Max(Math.Max(ball.Size.X, ball.Size.Y), ball.Size.Z) * 0.5));
            // La bille est un maillage a part : on tourne ses sommets avec l'attitude.
            if (ball.VertexCount > 0)
                _pendingBalls.Add((ball.FirstVertex, ball.VertexCount, ball.Position,
                    ball.AxisX, ball.AxisY, ball.AxisZ));
        }
    }

    private void AnchorModelGauges(Models.ImportedModel model)
    {
        string[] kinds = ["Needle", "Needle2", "NeedleRoll", "NeedlePitch", "NeedleYaw", "HandHour", "HandMin", "HandSec", "Globe", "Stick"];
        foreach (var (nodeName, n) in model.Nodes)
        {
            var dot = nodeName.LastIndexOf('.');
            if (dot < 0 || n.VertexCount == 0 || nodeName.StartsWith("MAIN.Static.", StringComparison.Ordinal)
                || !kinds.Contains(nodeName[(dot + 1)..]))
                continue;
            _modelGauges.Add(new ModelGauge
            {
                Name = nodeName, Pivot = n.Position, AxisX = n.AxisX, AxisY = n.AxisY, AxisZ = n.AxisZ,
                First = n.FirstVertex, Count = n.VertexCount,
            });
        }
        _switchOffsetPending |= _modelGauges.Count > 0;

        // Compteurs de l'horloge : le texte figé du modèle est écarté, les chiffres sont
        // redessinés sur la face de chaque compteur (<compteur>.Face).
        if (model.Nodes.TryGetValue("MAIN.Labels.Digits", out var digits) && digits.VertexCount > 0)
            _hiddenModelVertices.Add((digits.FirstVertex, digits.VertexCount));
        foreach (var (nodeName, n) in model.Nodes)
            if (nodeName.EndsWith(".Face", StringComparison.Ordinal) && n.VertexCount > 0)
                _counterFaces.Add((nodeName[..^5], n.Position + n.AxisZ * 0.0028, n.AxisX, n.AxisY, n.AxisZ,
                    Math.Abs(n.Size.Dot(n.AxisX)), Math.Abs(n.Size.Dot(n.AxisY))));
    }

    /// <summary>Chiffres à 7 segments (« 00:00:00 ») centrés en <paramref name="center"/>.</summary>
    private void DrawSevenSegments(DVec3 center, DVec3 ax, DVec3 ay, DVec3 az, string text, double h, uint color)
    {
        var w = h * 0.6;
        var t = h * 0.11;
        var gap = h * 0.25;
        var total = 0.0;
        foreach (var c in text)
            total += c == ':' ? gap : w + h * 0.18;
        var x = -total / 2;
        void Bar(double bx, double by, double bw, double bh) =>
            FlatQuad(center + ax * (bx + bw / 2) + ay * (by + bh / 2) + az * 0.0005, ax, ay, bw, bh, color);
        foreach (var c in text)
        {
            if (c == ':')
            {
                Bar(x + gap / 2 - t / 2, h * 0.15, t, t);
                Bar(x + gap / 2 - t / 2, -h * 0.25, t, t);
                x += gap;
                continue;
            }
            var mask = c switch
            {
                '0' => 0b0111111, '1' => 0b0000110, '2' => 0b1011011, '3' => 0b1001111, '4' => 0b1100110,
                '5' => 0b1101101, '6' => 0b1111101, '7' => 0b0000111, '8' => 0b1111111, '9' => 0b1101111, _ => 0,
            };
            double y0 = -h / 2, y1 = h / 2;
            if ((mask & 1) != 0) Bar(x + t, y1 - t, w - 2 * t, t);
            if ((mask & 2) != 0) Bar(x + w - t, 0, t, h / 2);
            if ((mask & 4) != 0) Bar(x + w - t, y0, t, h / 2);
            if ((mask & 8) != 0) Bar(x + t, y0, w - 2 * t, t);
            if ((mask & 16) != 0) Bar(x, y0, t, h / 2);
            if ((mask & 32) != 0) Bar(x, 0, t, h / 2);
            if ((mask & 64) != 0) Bar(x + t, -t / 2, w - 2 * t, t);
            x += w + h * 0.18;
        }
    }

    /// <summary>Compteurs de l'horloge de Friendship 7 : temps depuis le lancement, heure de
    /// rétrofusée réglée, temps restant avant la rétrofusée.</summary>
    private void DrawCounters(bool powered)
    {
        static string Hms(double s)
        {
            var t = (long)Math.Max(0.0, Math.Floor(s));
            return $"{t / 3600 % 100:00}:{t / 60 % 60:00}:{t % 60:00}";
        }
        var green = MeshVertex.Rgba(0.85f, 0.95f, 0.85f);
        foreach (var (name, center, ax, ay, az, w, h) in _counterFaces)
        {
            if (!powered)
                continue;
            var text = name switch
            {
                "MAIN.TIME_FROM_LAUNCH" => Hms(MissionElapsed),
                "MAIN.TIME_TO_RETRO" => Hms(MercuryRetroTime - MissionElapsed),
                "MAIN.RETRO_TIME" => Hms(MercuryRetroTime),
                "CENTER.ELAPSED" => Hms(MissionElapsed).Replace(":", ""),
                "CDR.TIMER" => $"{(long)(MissionElapsed / 60) % 60:00}{(long)MissionElapsed % 60:00}",
                "CDR.IVI_FWD_AFT" or "CDR.IVI_L_R" or "CDR.IVI_UP_DN" => Obc?.IviText(name[8..]) ?? "000",
                "PLT.MDIU_ADDRESS" => Obc?.Mdiu.Address ?? "",
                "PLT.MDIU_MESSAGE" => Obc?.Mdiu.Message ?? "",
                _ => "",
            };
            // chiffres dans le bas de la face (le titre gravé occupe le haut)
            var digitH = Math.Min(h * 0.42, w / 6.5);
            DrawSevenSegments(center - ay * (h * 0.12), ax, ay, az, text, digitH, green);
        }
    }

    /// <summary>Cadrans de Friendship 7 : (min, max, angle min, angle max en degrés, horaire depuis le haut).</summary>
    private static readonly Dictionary<string, (double Min, double Max, double A0, double A1)> MercuryDials = new()
    {
        ["ACCELEROMETER"] = (-9, 21, -150, 150), ["RATE_OF_DESCENT"] = (0, 50, -135, 135),
        ["ALTIMETER"] = (0, 100, -150, 150), ["CABIN_PRESSURE"] = (0, 15, -135, 135),
        ["CABIN_AIR_TEMP"] = (0, 250, -135, 135), ["DC_VOLTS"] = (0, 30, -135, 135),
        ["DC_AMPS"] = (0, 50, -135, 135), ["AC_VOLTS"] = (0, 150, -135, 135),
    };

    /// <summary>
    /// Angle (rad, horaire depuis le haut, vu de l'équipage) d'une aiguille de Friendship 7
    /// d'après l'état du vaisseau. Cadrans doubles : aiguille 1 sur l'arc gauche, 2 sur le droit.
    /// Valeurs d'environnement non simulées par le jeu : nominales (ESTIMÉES).
    /// </summary>
    private double MercuryNeedle(string gauge, bool second, Vessel v, bool powered)
    {
        if (SwitchTableId == GeminiSwitchActions.Table)
            return GeminiNeedle(gauge, second, v);
        double Map(double x, double min, double max, double a0, double a1) =>
            (a0 + (a1 - a0) * Math.Clamp((x - min) / (max - min), 0.0, 1.0)) * Math.PI / 180.0;
        var up = v.Position.LengthSquared() > 1.0 ? v.Position.Normalized() : DVec3.UnitY;
        var vz = v.Velocity.Dot(up);
        var body = v.Attitude.RotateInverse(v.AngularVelocity) * (180.0 / Math.PI);
        var twinLeft = (-150.0, -30.0);
        var twinRight = (150.0, 30.0);
        double Twin(double x, double min, double max) =>
            second ? Map(x, min, max, twinRight.Item1, twinRight.Item2) : Map(x, min, max, twinLeft.Item1, twinLeft.Item2);
        var value = gauge switch
        {
            "ACCELEROMETER" => v.ProperAcceleration.Length() / 9.80665,
            "RATE_OF_DESCENT" => Math.Max(-vz, 0.0) * 3.2808 / 10.0,          // dizaines de ft/s (ESTIMÉ)
            "ALTIMETER" => v.AltitudeM * 3.2808 / 1000.0,                      // milliers de pieds
            "CABIN_PRESSURE" => Math.Max(5.1, 14.7 * Math.Min(v.PressureAtm, 1.0)),
            "CABIN_AIR_TEMP" => 85.0,
            "DC_VOLTS" => powered ? 26.0 : 0.0,
            "DC_AMPS" => powered ? 22.0 : 0.0,
            "AC_VOLTS" => powered ? 115.0 : 0.0,
            _ => double.NaN,
        };
        if (MercuryDials.TryGetValue(gauge, out var d))
            return Map(value, d.Min, d.Max, d.A0, d.A1);
        return gauge switch
        {
            "RATE_INDICATOR" => Twin(second ? body.Z : body.X, -10, 10),         // tangage / lacet (°/s)
            "SUIT_ENVIRONMENT" => second ? Twin(5.0, 0, 10) : Twin(70.0, 40, 100),
            "COOLANT_QUANTITY" => Twin(second ? 75.0 : 80.0, 0, 100),
            "OXYGEN" => Twin(second ? 100.0 : 95.0, 0, 100),
            "STEAM_VENT_TEMP" => Twin(second ? 55.0 : 60.0, 0, 100),
            _ => 0.0,
        };
    }

    /// <summary>
    /// Angle (rad, horaire depuis le haut) d'une aiguille de Gemini 12. Échelles : celles des
    /// cadrans du projet gemini_cockpit (lib/textures.py, lib/gemini_components.py).
    /// Altimètre : aiguille 1 = milliers de pieds, 2 = dizaines de milliers ; horloges :
    /// heures (cadran 24 h) et minutes ; radar : distance (graduations quasi logarithmiques)
    /// et vitesse radiale ±200 ft/s.
    /// </summary>
    private double GeminiNeedle(string gauge, bool second, Vessel v)
    {
        double Map(double x, double min, double max, double a0, double a1) =>
            (a0 + (a1 - a0) * Math.Clamp((x - min) / (max - min), 0.0, 1.0)) * Math.PI / 180.0;
        var up = v.Position.LengthSquared() > 1.0 ? v.Position.Normalized() : DVec3.UnitY;
        var altFt = v.AltitudeM * 3.2808;
        switch (gauge)
        {
            case "ACCELEROMETER":
                return Map(v.ProperAcceleration.Length() / 9.80665, -6, 16, -150, 150);
            case "DESCENT":
                return Map(Math.Max(-v.Velocity.Dot(up), 0.0) * 3.2808, 0, 100, -150, 150);
            case "ALTIMETER":
                return second ? Map(altFt / 10000.0 % 10.0, 0, 10, 0, 360) : Map(altFt / 1000.0 % 10.0, 0, 10, 0, 360);
            case "CLOCK" or "CLOCK_PLT":
            {
                var day = MissionElapsed % 86400.0;
                return second ? Map(day / 60.0 % 60.0, 0, 60, 0, 360) : Map(day / 3600.0, 0, 24, 0, 360);
            }
            case "RANGE_RATE":
            {
                if (TargetVessel is not { } t || t.RefBody != v.RefBody)
                    return second ? 0.0 : Map(0, 0, 1, -135, 135);
                var rel = t.Position - v.Position;
                var nmi = rel.Length() / 1852.0;
                if (second)
                    return Map((t.Velocity - v.Velocity).Dot(rel.Normalized()) * 3.2808, -200, 200, -60, 60);
                double[] marks = [0, 0.5, 1, 2, 5, 10, 20, 50, 100, 200, 300];
                var k = 0;
                while (k < marks.Length - 2 && nmi > marks[k + 1])
                    k++;
                var f = k + Math.Clamp((nmi - marks[k]) / (marks[k + 1] - marks[k]), 0.0, 1.0);
                return Map(f, 0, marks.Length - 1, -135, 135);
            }
            default:
                return 0.0;
        }
    }

    /// <summary>Voyant de séquence de Friendship 7 allumé (vert : étape faite), ou null.</summary>
    private static uint? MercuryLamp(string name, Vessel v)
    {
        bool Has(string id) => v.Parts.Any(p => p.Id == id);
        var chute = v.Parts.Select(p => p.Module<ParachuteModule>()).FirstOrDefault(m => m is not null);
        var retroOn = v.Parts.FirstOrDefault(p => p.Id == "mercury_retro")?.Module<EngineModule>() is { Active: true };
        var done = name switch
        {
            "LEFT.JETT_TOWER" => !Has("mercury_tour"),
            "LEFT.SEP_CAPSULE" => !Has("mercury_adaptateur"),
            "LEFT.RETRO_SEQ" or "LEFT.RETRO_ATT" => v.SasOn && v.SasMode == SasMode.Retrograde,
            "LEFT.FIRE_RETRO" => retroOn,
            "LEFT.JETT_RETRO" => !Has("mercury_retro") && !Has("mercury_tour"),
            "LEFT.DROGUE" => chute is { State: ParachuteState.Drogue or ParachuteState.Deployed },
            "LEFT.MAIN" => chute is { State: ParachuteState.Deployed },
            _ => false,
        };
        return done ? MeshVertex.Rgba(0.25f, 0.95f, 0.35f) : null;
    }

    /// <summary>Afficheur et voyants du DSKY modélisé, redessinés chaque frame.</summary>
    private void DrawModeledDsky()
    {
        if (!InstrumentsPowered)
            return;
        DrawModeledDskyDigits();

        var (ax, ay, az) = _dskyAxes;
        var d = DskyState;
        var amber = MeshVertex.Rgba(1.0f, 0.72f, 0.2f);
        var green = MeshVertex.Rgba(0.3f, 1.0f, 0.45f);
        foreach (var (lamp, center, w, h) in _modelDskyLamps)
        {
            var (on, col) = lamp switch
            {
                "UPLINK_ACTY" => (d?.UplinkActy ?? false, green),
                "TRACKER" => (d?.Tracker ?? false, green),
                "TEMP" => (d?.Temp ?? false, amber),
                "NO_ATT" => (d?.NoAtt ?? false, amber),
                "GIMBAL_LOCK" => (d?.GimbalLock ?? false, amber),
                "STBY" => (d?.Stby ?? false, amber),
                "PROG" => (d?.ProgAlarm ?? false, amber),
                "KEY_REL" => (d?.KeyRel ?? false, amber),
                "RESTART" => (d?.Restart ?? false, amber),
                "OPR_ERR" => (d?.OprErr ?? false, amber),
                _ => (false, amber),
            };
            if (!on)
                continue;
            // La lentille s'éclaire derrière son inscription : la lumière est posée devant
            // la plaque, l'inscription est redessinée par-dessus pour rester lisible.
            FlatQuad(center + az * 0.0015, ax, ay, w * 0.9, h * 0.8, col);
            var lines = lamp switch
            {
                "UPLINK_ACTY" => ["UPLINK", "ACTY"],
                "GIMBAL_LOCK" => ["GIMBAL", "LOCK"],
                _ => new[] { lamp.Replace('_', ' ') },
            };
            const double textH = 0.085 * 0.0254;
            var ink = MeshVertex.Rgba(0.08f, 0.07f, 0.05f);
            for (var i = 0; i < lines.Length; i++)
                FlatText(center + az * 0.0018 + ay * ((lines.Length - 1) * 0.5 - i) * textH * 1.35,
                    ax, ay, textH, lines[i], ink);
        }
    }

    /// <summary>
    /// Segments du DSKY dessinés à la place des chiffres figés du modèle (mêmes rangées,
    /// mêmes cellules) : l'afficheur vit dans la cabine, sans écran rapporté.
    /// Positions relevées sur la plaque ElDigits du poste MDC, dans le repère de la touche 5.
    /// </summary>
    private void DrawModeledDskyDigits()
    {
        var (ax, ay, az) = _dskyAxes;
        var o = _dskyKeyOrigin;
        var on = MeshVertex.Rgba(0.36f, 1.0f, 0.52f);
        const double t = 0.0012;

        // Segments éteints non dessinés : sur l'afficheur électroluminescent ils se
        // confondent avec le fond, et leur gris foncé se lisait comme une écriture
        // posée sur la plaque.
        void Bar(double x, double y, double w, double h, bool lit)
        {
            if (lit)
                FlatQuad(o + ax * (x + w * 0.5) + ay * (y + h * 0.5) + az * 0.0016, ax, ay, w, h, on);
        }

        void Digit(double x, double y, char c)
        {
            const double w = 0.009, h = 0.0125;
            var mask = c switch
            {
                '0' => 0b0111111, '1' => 0b0000110, '2' => 0b1011011, '3' => 0b1001111,
                '4' => 0b1100110, '5' => 0b1101101, '6' => 0b1111101, '7' => 0b0000111,
                '8' => 0b1111111, '9' => 0b1101111, _ => 0,
            };
            Bar(x + t, y + h - t, w - 2 * t, t, (mask & 1) != 0);
            Bar(x + w - t, y + h * 0.5, t, h * 0.5, (mask & 2) != 0);
            Bar(x + w - t, y, t, h * 0.5, (mask & 4) != 0);
            Bar(x + t, y, w - 2 * t, t, (mask & 8) != 0);
            Bar(x, y, t, h * 0.5, (mask & 16) != 0);
            Bar(x, y + h * 0.5, t, h * 0.5, (mask & 32) != 0);
            Bar(x + t, y + h * 0.5 - t * 0.5, w - 2 * t, t, (mask & 64) != 0);
        }

        void Pair(double x, double y, string text)
        {
            for (var i = 0; i < text.Length; i++)
                Digit(x + i * 0.0105, y, text[i]);
        }

        void Register(double y, string text)
        {
            if (text.Length > 0 && text[0] is '+' or '-')
            {
                Bar(0.0215, y + 0.0059, 0.006, t, true);
                if (text[0] == '+')
                    Bar(0.0242, y + 0.0032, t, 0.0064, true);
            }
            var cx = 0.0305;
            foreach (var c in text)
            {
                if (c is '+' or '-')
                    continue;
                Digit(cx, y, c);
                cx += 0.0102;
            }
        }

        var d = DskyState;
        Pair(0.066, 0.1275, d?.Prog ?? "  ");
        Pair(0.0158, 0.0995, d?.Verb ?? "  ");
        Pair(0.064, 0.0995, d?.Noun ?? "  ");
        Register(0.0830, d?.Register(0) ?? "      ");
        Register(0.0618, d?.Register(1) ?? "      ");
        Register(0.0406, d?.Register(2) ?? "      ");
    }

    private void AddDeckMesh(PartModel mesh)
    {
        var first = _vertices.Count;
        foreach (var (ballFirst, ballCount, center, ballAx, ballAy, ballAz) in _pendingBalls)
            _modelFdaiBalls.Add((first + ballFirst, ballCount, center, ballAx, ballAy, ballAz));
        if (_switchOffsetPending)
        {
            foreach (var sw in _modelSwitches)
                sw.First += first;
            foreach (var g in _modelGauges)
                g.First += first;
            _switchOffsetPending = false;
        }
        PadLayers();
        // Faces des écrans MEDS : leurs UV désignent leur tuile de la toile (couche −1).
        int[]? tileOf = null;
        if (_mduOffsetPending)
        {
            tileOf = new int[mesh.Positions.Count];
            Array.Fill(tileOf, -1);
            for (var m = 0; m < _mdus.Count; m++)
            {
                var mdu = _mdus[m];
                for (var k = mdu.First; k < mdu.First + mdu.Count && k < tileOf.Length; k++)
                    tileOf[k] = mdu.Tile;
                _mdus[m] = mdu with { First = mdu.First + first };
            }
            _mduOffsetPending = false;
        }
        for (var i = 0; i < mesh.Positions.Count; i++)
        {
            var (u, v, layer) = mesh.Tex[i];
            if (tileOf is not null && tileOf[i] >= 0)
            {
                var (tx, ty, tw, th) = MduTile(tileOf[i]);
                (u, v, layer) = ((tx + Math.Clamp(u, 0f, 1f) * tw) / SceneView.CanvasWidth,
                    (ty + Math.Clamp(v, 0f, 1f) * th) / SceneView.CanvasHeight, -1f);
            }
            else if (layer < 0f)
                (u, v) = (-1f, -1f); // sans texture : couleur seule (des UV ≥ 0 désigneraient la toile)
            _vertices.Add((mesh.Positions[i], mesh.Normals[i], u, v, mesh.Colors[i]));
            _layers.Add(layer);
        }
        // Vitres (fini « verre », alpha 0,55) : à part, dessinées en dernier avec mélange.
        static bool Glass(uint rgba) => (rgba >> 24) is >= 128 and < 153; // fini verre (0,55), pas émissif (0)
        bool Hidden(int index)
        {
            foreach (var (first, count) in _hiddenModelVertices)
                if (index >= first && index < first + count)
                    return true;
            return false;
        }
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            if (Glass(mesh.Colors[a]) && Glass(mesh.Colors[b]) && Glass(mesh.Colors[c]))
                _glassTriangles.Add((mesh.Positions[a], mesh.Positions[b], mesh.Positions[c]));
            else if (!Hidden(a) && !Hidden(b) && !Hidden(c) && !_hiddenModelTriangles.Contains(i))
                _indices.AddRange([first + a, first + b, first + c]);
        }
        _hiddenModelTriangles.Clear(); // propres au premier maillage (celui du poste)
    }

    private void PadLayers()
    {
        while (_layers.Count < _vertices.Count)
            _layers.Add(-1f);
    }


    /// <summary>
    /// Écoutille du CM : le scan n'a que son encadrement (ouverture de 78 x 69 cm) et, derrière,
    /// la coque conique ajoutée pleine (ApexCover.ShellCompletion), dont on voyait le revers
    /// sombre comme un grand hublot bouché. On pose la face intérieure de l'écoutille, avec son
    /// hublot central (40 cm, comme sur la coque : tools/apollo/coque_scan.py) et son fourreau, et l'on perce la coque derrière le hublot.
    /// Repère du fichier poste.glb, relevé sur le cadre (metal_window_part_mat) : centre de
    /// l'ouverture, axes du plan et normale vers la cabine ; la coque est à 16 cm derrière.
    /// </summary>
    private void DressApolloHatch(Models.ImportedModel model)
    {
        var center = new DVec3(0.003, -0.0406, -1.1768);
        var ex = new DVec3(-0.99945, -0.01621, 0.02898).Normalized();
        var ey = new DVec3(0.0, -0.87271, -0.48824).Normalized();
        var inward = new DVec3(0.03321, -0.48797, 0.87223).Normalized();
        const double hatchX = 0.425, hatchY = 0.375, hatchR = 0.07;   // un peu sous le cadre
        const double windowHalf = 0.20, windowR = 0.05;
        const double panelDepth = -0.04, hullDepth = -0.175;

        // Coque percée : triangles de « Hull » derrière le hublot (le trou plus grand que le
        // hublot reste caché par la face de l'écoutille).
        if (model.Nodes.TryGetValue("Hull", out var hull) && hull.VertexCount > 0)
        {
            var mesh = model.Mesh;
            var (lo, hi) = (hull.FirstVertex, hull.FirstVertex + hull.VertexCount);
            for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                if (a < lo || a >= hi || b < lo || b >= hi || c < lo || c >= hi)
                    continue;
                var pts = new[] { mesh.Positions[a], mesh.Positions[b], mesh.Positions[c] };
                var depth = pts.Average(p => (p - center).Dot(inward));
                if (depth is > -0.05 or < -0.40)
                    continue;
                var flat = pts.Select(p => ((p - center).Dot(ex), (p - center).Dot(ey))).ToArray();
                if (TriangleOverlapsSquare(flat, windowHalf + 0.01))
                    _hiddenModelTriangles.Add(i);
            }
        }

        DVec3 P((double X, double Y) q, double depth) => center + ex * q.X + ey * q.Y + inward * depth;
        void Face(DVec3 a, DVec3 b, DVec3 c, DVec3 d, uint color)
        {
            if ((b - a).Cross(c - a).Dot(inward) < 0.0)
                Quad(d, c, b, a, color);
            else
                Quad(a, b, c, d, color);
        }

        // Face intérieure : couronne entre le contour de l'écoutille et celui du hublot.
        var outer = RoundedRect(hatchX, hatchY, hatchR, 6);
        var window = RoundedRect(windowHalf, windowHalf, windowR, 6);
        var panel = Rgb(0.60, 0.60, 0.58);
        for (var i = 0; i < outer.Count; i++)
        {
            var j = (i + 1) % outer.Count;
            Face(P(outer[i], panelDepth), P(outer[j], panelDepth), P(window[j], panelDepth), P(window[i], panelDepth), panel);
        }
        // Joint noir au bord du hublot, fourreau sombre jusqu'à la vitre.
        var seal = RoundedRect(windowHalf + 0.012, windowHalf + 0.012, windowR + 0.012, 6);
        var sleeve = Rgb(0.10, 0.10, 0.11);
        for (var i = 0; i < window.Count; i++)
        {
            var j = (i + 1) % window.Count;
            Face(P(seal[i], panelDepth + 0.002), P(seal[j], panelDepth + 0.002), P(window[j], panelDepth + 0.002), P(window[i], panelDepth + 0.002), Rgb(0.04, 0.04, 0.045));
            Face(P(window[i], panelDepth), P(window[j], panelDepth), P(window[j], hullDepth), P(window[i], hullDepth), sleeve);
        }
        // Vitre au fond du fourreau.
        _glass.Add((P((-windowHalf, -windowHalf), hullDepth + 0.01), P((windowHalf, -windowHalf), hullDepth + 0.01),
            P((windowHalf, windowHalf), hullDepth + 0.01), P((-windowHalf, windowHalf), hullDepth + 0.01)));
    }

    /// <summary>Rectangle arrondi centré (demi-largeur, demi-hauteur, rayon), <paramref name="steps"/> points par coin.</summary>
    private static List<(double X, double Y)> RoundedRect(double hx, double hy, double r, int steps)
    {
        var pts = new List<(double X, double Y)>();
        (double X, double Y, double A)[] corners = [(hx - r, hy - r, 0.0), (-hx + r, hy - r, 90.0), (-hx + r, -hy + r, 180.0), (hx - r, -hy + r, 270.0)];
        foreach (var (cx, cy, a0) in corners)
            for (var k = 0; k <= steps; k++)
            {
                var a = (a0 + 90.0 * k / steps) * Math.PI / 180.0;
                pts.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
            }
        return pts;
    }

    /// <summary>Le triangle (plan) chevauche-t-il le carré centré de demi-côté <paramref name="half"/> (axes séparateurs) ?</summary>
    private static bool TriangleOverlapsSquare((double X, double Y)[] t, double half)
    {
        if (t.Max(p => p.X) < -half || t.Min(p => p.X) > half || t.Max(p => p.Y) < -half || t.Min(p => p.Y) > half)
            return false;
        for (var i = 0; i < 3; i++)
        {
            var (a, b) = (t[i], t[(i + 1) % 3]);
            var (nx, ny) = (b.Y - a.Y, a.X - b.X);
            var tri = t.Select(p => p.X * nx + p.Y * ny).ToArray();
            var box = half * (Math.Abs(nx) + Math.Abs(ny));
            if (tri.Max() < -box || tri.Min() > box)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Hublots du scan Apollo : le musée a laissé les vitres nues, avec un joint
    /// d'étanchéité modelé en vrac. On pose sur chaque vitre un joint caoutchouc
    /// propre et un cadre métallique boulonné, en suivant le contour du verre.
    /// APOAPSIS_HUBLOTS=0 rend le scan d'origine (captures de comparaison).
    /// </summary>
    private void DressApolloWindows()
    {
        if (Environment.GetEnvironmentVariable("APOAPSIS_HUBLOTS") == "0" || _glassTriangles.Count == 0)
            return;

        var count = _glassTriangles.Count;
        var parent = new int[count];
        for (var i = 0; i < count; i++)
            parent[i] = i;
        int Root(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        void Join(int a, int b)
        {
            a = Root(a); b = Root(b);
            if (a != b) parent[b] = a;
        }

        // Un même panneau de verre partage ses sommets : on recolle d'abord les
        // triangles, puis on réunit les deux panneaux (interne/externe) d'un hublot.
        var weld = new Dictionary<(long X, long Y, long Z), int>();
        for (var i = 0; i < count; i++)
        {
            var (a, b, c) = _glassTriangles[i];
            foreach (var p in new[] { a, b, c })
            {
                var key = ((long)Math.Round(p.X * 2000.0), (long)Math.Round(p.Y * 2000.0), (long)Math.Round(p.Z * 2000.0));
                if (weld.TryGetValue(key, out var other))
                    Join(i, other);
                else
                    weld[key] = i;
            }
        }

        var paneTris = new Dictionary<int, List<int>>();
        for (var i = 0; i < count; i++)
        {
            var root = Root(i);
            if (!paneTris.TryGetValue(root, out var list))
                paneTris[root] = list = [];
            list.Add(i);
        }

        var panes = new List<(DVec3 Center, DVec3 Normal, double Area, List<int> Tris)>();
        foreach (var tris in paneTris.Values)
        {
            if (tris.Count < 2)
                continue;
            var center = DVec3.Zero;
            var normal = DVec3.Zero;
            var area = 0.0;
            foreach (var t in tris)
            {
                var (a, b, c) = _glassTriangles[t];
                var cross = (b - a).Cross(c - a);
                var weight = cross.Length();
                if (weight < 1e-12)
                    continue;
                center += (a + b + c) * (weight / 3.0);
                normal += cross.Normalized() * weight;
                area += weight;
            }
            if (area < 1e-6)
                continue;
            panes.Add((center * (1.0 / area), normal.LengthSquared() > 1e-18 ? normal.Normalized() : DVec3.UnitY, area, tris));
        }

        // Deux panneaux d'un hublot sont à ~6 cm ; deux hublots à plus de 0,4 m.
        var pending = new List<int>(Enumerable.Range(0, panes.Count));
        var windows = new List<List<int>>();
        while (pending.Count > 0)
        {
            var window = new List<int> { pending[0] };
            pending.RemoveAt(0);
            for (var k = 0; k < window.Count; k++)
                for (var j = pending.Count - 1; j >= 0; j--)
                    if ((panes[window[k]].Center - panes[pending[j]].Center).LengthSquared() < 0.09 * 0.09)
                    {
                        window.Add(pending[j]);
                        pending.RemoveAt(j);
                    }
            windows.Add(window);
        }

        foreach (var window in windows)
        {
            if (window.Sum(i => panes[i].Tris.Count) < 6)
                continue;
            // Cadre posé sur le panneau le plus proche de l'œil (le verre interne).
            var inner = window[0];
            foreach (var i in window)
                if ((panes[i].Center - Eye).LengthSquared() < (panes[inner].Center - Eye).LengthSquared())
                    inner = i;
            var center = panes[inner].Center;
            var normal = panes[inner].Normal;
            if (normal.Dot(Eye - center) < 0.0)
                normal = -normal;
            var u = normal.AnyPerpendicular().Normalized();
            var v = normal.Cross(u);
            // Contour du seul panneau interne : projeter aussi l'externe (souvent
            // légèrement désaxé) donnerait un cadre de travers.
            var tris = panes[inner].Tris;

            var flat = new List<(double X, double Y)>();
            foreach (var t in tris)
            {
                var (a, b, c) = _glassTriangles[t];
                foreach (var p in new[] { a, b, c })
                    flat.Add(((p - center).Dot(u), (p - center).Dot(v)));
            }
            var hull = ConvexHull(flat);
            if (hull.Count < 3)
                continue;
            if (SignedArea(hull) < 0.0)
                hull.Reverse();
            if (Environment.GetEnvironmentVariable("APOAPSIS_HUBLOTS_DEBUG") == "1")
            {
                var minX = hull.Min(q => q.X); var maxX = hull.Max(q => q.X);
                var minY = hull.Min(q => q.Y); var maxY = hull.Max(q => q.Y);
                Console.WriteLine($"[apoapsis] hublot c={center.X:F2},{center.Y:F2},{center.Z:F2} n={normal.X:F2},{normal.Y:F2},{normal.Z:F2} pts={hull.Count} taille={maxX - minX:F3}x{maxY - minY:F3}");
            }

            DVec3 Point(List<(double X, double Y)> poly, int i, double height) =>
                center + u * poly[i].X + v * poly[i].Y + normal * height;

            void Band(List<(double X, double Y)> from, double h0, List<(double X, double Y)> to, double h1, uint color)
            {
                for (var i = 0; i < from.Count; i++)
                {
                    var j = (i + 1) % from.Count;
                    Quad(Point(from, i, h0), Point(to, i, h1), Point(to, j, h1), Point(from, j, h0), color);
                }
            }

            // Profil du cadre, du verre vers la cloison : joint noir, lèvre,
            // plat boulonné, chanfrein, jupe qui rentre dans la paroi.
            var seal = Rgb(0.045, 0.045, 0.05);
            var metal = Rgb(0.34, 0.34, 0.35);
            var shadow = Rgb(0.12, 0.12, 0.13);
            // Le verre du scan est enfoncé d'une dizaine de centimètres dans la
            // cloison : le cadre se pose au nu du joint d'origine, avec un fourreau
            // qui redescend jusqu'aux vitres (APOAPSIS_HUBLOTS_LIFT pour ajuster).
            var lift = double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_HUBLOTS_LIFT"),
                System.Globalization.CultureInfo.InvariantCulture, out var liftValue) ? liftValue : 0.06;
            var o4 = OffsetPolygon(hull, 0.004);
            var o14 = OffsetPolygon(hull, 0.014);
            var o40 = OffsetPolygon(hull, 0.040);
            var o48 = OffsetPolygon(hull, 0.048);
            // Le joint orange du scan déborde à l'intérieur du contour du verre : un
            // collier noir de 1,8 cm, presque au nu, le couvre sans masquer la vue.
            var lip = OffsetPolygon(hull, -0.018);
            Band(lip, -0.012, lip, 0.006, seal);
            Band(lip, 0.006, o4, lift + 0.004, metal);
            Band(o4, lift + 0.004, o14, lift + 0.017, metal);
            Band(o14, lift + 0.017, o40, lift + 0.020, metal);
            Band(o40, lift + 0.020, o48, lift + 0.005, metal);
            Band(o48, lift + 0.005, o48, -0.015, shadow);

            // Vis à tête hexagonale tous les 8 cm sur le plat du cadre.
            var bolts = OffsetPolygon(hull, 0.027);
            var perimeter = 0.0;
            for (var i = 0; i < bolts.Count; i++)
            {
                var j = (i + 1) % bolts.Count;
                perimeter += Math.Sqrt(Math.Pow(bolts[j].X - bolts[i].X, 2) + Math.Pow(bolts[j].Y - bolts[i].Y, 2));
            }
            var faces = Math.Clamp((int)Math.Round(perimeter / 0.08), 6, 16);
            for (var k = 0; k < faces; k++)
            {
                var s = (k + 0.5) * perimeter / faces;
                var i = 0;
                while (i < bolts.Count - 1)
                {
                    var j = i + 1;
                    var len = Math.Sqrt(Math.Pow(bolts[j].X - bolts[i].X, 2) + Math.Pow(bolts[j].Y - bolts[i].Y, 2));
                    if (s <= len)
                        break;
                    s -= len;
                    i++;
                }
                var next = (i + 1) % bolts.Count;
                var seg = Math.Sqrt(Math.Pow(bolts[next].X - bolts[i].X, 2) + Math.Pow(bolts[next].Y - bolts[i].Y, 2));
                var t = seg > 1e-9 ? s / seg : 0.0;
                var bx = bolts[i].X + (bolts[next].X - bolts[i].X) * t;
                var by = bolts[i].Y + (bolts[next].Y - bolts[i].Y) * t;
                Bolt(center + u * bx + v * by + normal * (lift + 0.020), normal, 0.006, 0.006, Rgb(0.78, 0.77, 0.74));
            }
        }
    }

    /// <summary>Vis à tête hexagonale posée sur la normale <paramref name="normal"/>.</summary>
    private void Bolt(DVec3 center, DVec3 normal, double radius, double height, uint color)
    {
        var u = normal.AnyPerpendicular().Normalized();
        var v = normal.Cross(u);
        const int sides = 6;
        var start = _vertices.Count;
        var top = center + normal * height;
        _vertices.Add((top, normal, -1f, -1f, color));
        for (var i = 0; i < sides; i++)
        {
            var (s, c) = Math.SinCos(2.0 * Math.PI * i / sides);
            _vertices.Add((center + (u * c + v * s) * radius + normal * height, normal, -1f, -1f, color));
        }
        for (var i = 0; i < sides; i++)
            _indices.AddRange([start, start + 1 + i, start + 1 + (i + 1) % sides]);
        for (var i = 0; i < sides; i++)
        {
            var j = (i + 1) % sides;
            var (s0, c0) = Math.SinCos(2.0 * Math.PI * i / sides);
            var (s1, c1) = Math.SinCos(2.0 * Math.PI * j / sides);
            var p0 = center + (u * c0 + v * s0) * radius;
            var p1 = center + (u * c1 + v * s1) * radius;
            Quad(p0 - normal * 0.001, p1 - normal * 0.001, p1 + normal * height, p0 + normal * height, color);
        }
    }

    /// <summary>Enveloppe convexe d'un nuage 2D (chaîne monotone), ordre direct.</summary>
    private static List<(double X, double Y)> ConvexHull(List<(double X, double Y)> points)
    {
        var pts = points
            .Select(p => (X: Math.Round(p.X, 4), Y: Math.Round(p.Y, 4)))
            .Distinct()
            .OrderBy(p => p.X).ThenBy(p => p.Y)
            .ToList();
        double Turn((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var hull = new List<(double X, double Y)>(pts.Count * 2);
        foreach (var p in pts)
        {
            while (hull.Count >= 2 && Turn(hull[^2], hull[^1], p) <= 1e-12)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }
        var lower = hull.Count + 1;
        for (var i = pts.Count - 2; i >= 0; i--)
        {
            var p = pts[i];
            while (hull.Count >= lower && Turn(hull[^2], hull[^1], p) <= 1e-12)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }
        if (hull.Count > 1)
            hull.RemoveAt(hull.Count - 1);
        return hull;
    }

    private static double SignedArea(List<(double X, double Y)> poly)
    {
        var area = 0.0;
        for (var i = 0; i < poly.Count; i++)
        {
            var j = (i + 1) % poly.Count;
            area += poly[i].X * poly[j].Y - poly[j].X * poly[i].Y;
        }
        return area * 0.5;
    }

    /// <summary>Polygone convexe décalé vers l'extérieur de <paramref name="distance"/> (onglets).</summary>
    private static List<(double X, double Y)> OffsetPolygon(List<(double X, double Y)> poly, double distance)
    {
        var result = new List<(double X, double Y)>(poly.Count);
        for (var i = 0; i < poly.Count; i++)
        {
            var prev = poly[(i - 1 + poly.Count) % poly.Count];
            var here = poly[i];
            var next = poly[(i + 1) % poly.Count];
            var ax = here.X - prev.X; var ay = here.Y - prev.Y;
            var bx = next.X - here.X; var by = next.Y - here.Y;
            var la = Math.Sqrt(ax * ax + ay * ay);
            var lb = Math.Sqrt(bx * bx + by * by);
            if (la < 1e-9 || lb < 1e-9)
            {
                result.Add(here);
                continue;
            }
            var n1x = ay / la; var n1y = -ax / la;
            var n2x = by / lb; var n2y = -bx / lb;
            var mx = n1x + n2x; var my = n1y + n2y;
            var lm = Math.Sqrt(mx * mx + my * my);
            if (lm < 1e-9)
            {
                result.Add(here);
                continue;
            }
            mx /= lm; my /= lm;
            var scale = distance / Math.Max(mx * n1x + my * n1y, 0.35);
            result.Add((here.X + mx * scale, here.Y + my * scale));
        }
        return result;
    }

    // ------------------------------------------------------------- Apollo (module de commande)

    /// <summary>Police 5 × 7 pour les étiquettes peintes sur la planche (pixels dessinés en volume).</summary>
    internal static readonly Dictionary<char, string[]> Font5x7 = new()
    {
        [' '] = [".....", ".....", ".....", ".....", ".....", ".....", "....."],
        ['A'] = [".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"],
        ['B'] = ["####.", "#...#", "#...#", "####.", "#...#", "#...#", "####."],
        ['C'] = [".###.", "#...#", "#....", "#....", "#....", "#...#", ".###."],
        ['D'] = ["####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####."],
        ['E'] = ["#####", "#....", "#....", "####.", "#....", "#....", "#####"],
        ['F'] = ["#####", "#....", "#....", "####.", "#....", "#....", "#...."],
        ['G'] = [".###.", "#...#", "#....", "#.###", "#...#", "#...#", ".###."],
        ['H'] = ["#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#"],
        ['I'] = [".###.", "..#..", "..#..", "..#..", "..#..", "..#..", ".###."],
        ['J'] = ["....#", "....#", "....#", "....#", "#...#", "#...#", ".###."],
        ['K'] = ["#...#", "#..#.", "#.#..", "##...", "#.#..", "#..#.", "#...#"],
        ['L'] = ["#....", "#....", "#....", "#....", "#....", "#....", "#####"],
        ['M'] = ["#...#", "##.##", "#.#.#", "#...#", "#...#", "#...#", "#...#"],
        ['N'] = ["#...#", "##..#", "#.#.#", "#..##", "#...#", "#...#", "#...#"],
        ['O'] = [".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
        ['P'] = ["####.", "#...#", "#...#", "####.", "#....", "#....", "#...."],
        ['Q'] = [".###.", "#...#", "#...#", "#...#", "#.#.#", "#..#.", ".##.#"],
        ['R'] = ["####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#"],
        ['S'] = [".###.", "#...#", "#....", ".###.", "....#", "#...#", ".###."],
        ['T'] = ["#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#.."],
        ['U'] = ["#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###."],
        ['V'] = ["#...#", "#...#", "#...#", "#...#", "#...#", ".#.#.", "..#.."],
        ['W'] = ["#...#", "#...#", "#...#", "#...#", "#.#.#", "##.##", "#...#"],
        ['X'] = ["#...#", "#...#", ".#.#.", "..#..", ".#.#.", "#...#", "#...#"],
        ['Y'] = ["#...#", "#...#", ".#.#.", "..#..", "..#..", "..#..", "..#.."],
        ['Z'] = ["#####", "....#", "...#.", "..#..", ".#...", "#....", "#####"],
        ['0'] = [".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###."],
        ['1'] = ["..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###."],
        ['2'] = [".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####"],
        ['3'] = ["#####", "...#.", "..#..", "...#.", "....#", "#...#", ".###."],
        ['4'] = ["...#.", "..##.", "#.#..", "#.#..", "#####", "..#..", "..#.."],
        ['5'] = ["#####", "#....", "####.", "....#", "....#", "#...#", ".###."],
        ['6'] = [".###.", "#...#", "#....", "####.", "#...#", "#...#", ".###."],
        ['7'] = ["#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..."],
        ['8'] = [".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###."],
        ['9'] = [".###.", "#...#", "#...#", ".####", "....#", "#...#", ".###."],
        ['-'] = [".....", ".....", ".....", "#####", ".....", ".....", "....."],
        ['.'] = [".....", ".....", ".....", ".....", ".....", ".##..", ".##.."],
        ['/'] = ["....#", "....#", "...#.", "..#..", ".#...", "#....", "#...."],
    };

    private const double DskyScale = 0.88;
    /// <summary>Échelle du dessin du DSKY (celle du poste procédural, ou du DSKY du poste modélisé).</summary>
    private double _dskyScaleDraw = DskyScale;
    private DVec3 _dskyCenter;
    private DVec3 _dskyDisplay;
    private (DVec3 X, DVec3 Y, DVec3 Z) _dskyAxes;
    private DVec3 _dskyUnit;
    private DVec3 _timerCenter;
    private DVec3 _emsMapCenter;
    private readonly List<(double U, double V)> _emsTrail = [];
    private readonly List<(double U, double V, double R)> _fdais = [];
    private enum GaugeKind { Fuel, Rcs, G, Q, Tank0, Tank1, Tank2, Tank3, Active }
    private readonly List<(double U, double V, double R, GaugeKind Kind)> _dials = [];
    private readonly List<(double U, double V, double W, double H, GaugeKind Kind)> _bars = [];
    private double _dskyKeyPitchX = 0.0212;
    private double _dskyKeyPitchY = 0.0152;

    // Instruments du poste modélisé (Apollo MDC) : touches et voyants du DSKY repérés
    // par le nom des nœuds du fichier ; les billes FDAI suivent l'attitude du vaisseau.
    private bool _modelInstruments;
    private readonly List<(DskyKey Key, DVec3 Center, double Radius)> _modelDskyKeys = [];
    private readonly List<(string Lamp, DVec3 Center, double W, double H)> _modelDskyLamps = [];
    private readonly List<(DVec3 Center, DVec3 Ax, DVec3 Ay, DVec3 Az, double Radius)> _modelFdais = [];
    /// <summary>
    /// Commande du poste modélisé : levier (état 1 haut, 0 milieu, −1 bas), cache (1 ouvert)
    /// ou bouton (1 enfoncé). Ses sommets (plage du nœud du fichier) tournent autour du pivot.
    /// </summary>
    public sealed class ModelSwitch
    {
        public required string Name { get; init; }
        public required string Kind { get; init; }
        public required SwitchSpec Spec { get; init; }
        public DVec3 Pivot, AxisX, AxisY, AxisZ, Center;
        public double Radius;
        public int First, Count;
        public int State;
        public long PressedUntil;
    }

    /// <summary>Inclinaison d'un levier par cran (rad), celle du générateur de la console.</summary>
    private const double LeverStep = 0.45;

    private readonly List<ModelSwitch> _modelSwitches = [];

    /// <summary>Instrument mobile du poste modélisé (aiguille, aiguille d'horloge, globe).</summary>
    private sealed class ModelGauge
    {
        public required string Name { get; init; }
        public DVec3 Pivot, AxisX, AxisY, AxisZ;
        public int First, Count;
    }

    private readonly List<ModelGauge> _modelGauges = [];

    /// <summary>Compteurs numériques du poste (face, axes, taille), redessinés chaque frame.</summary>
    private readonly List<(string Name, DVec3 Center, DVec3 Ax, DVec3 Ay, DVec3 Az, double W, double H)> _counterFaces = [];

    /// <summary>Temps écoulé depuis le lancement (s), fourni par le jeu (horloge de bord).</summary>
    public double MissionElapsed { get; set; }

    /// <summary>Ordinateur de bord de Gemini (compteurs de l'IVI et de l'MDIU, voyants).</summary>
    public GeminiObc? Obc { get; set; }

    /// <summary>Radar de rendez-vous de Gemini accroché sur la cible (voyant LOCK ON).</summary>
    public bool RadarLock { get; set; }

    /// <summary>Cible du vaisseau (radar de rendez-vous de Gemini : distance et vitesse radiale).</summary>
    public Vessel? TargetVessel { get; set; }

    /// <summary>Heure de rétrofusée réglée sur l'horloge de Friendship 7 (MA-6 : 4 h 33 après le lancement, ESTIMÉ).</summary>
    public const double MercuryRetroTime = 4 * 3600 + 33 * 60;
    private uint?[] _switchLit = [];
    private bool _switchOffsetPending;
    private int[] _moverOf = [];

    /// <summary>Commandes du poste modélisé (leviers, caches, boutons).</summary>
    public IReadOnlyList<ModelSwitch> ModelSwitches => _modelSwitches;

    /// <summary>Commande survolée (surbrillance), −1 sinon.</summary>
    public int ModelSwitchHot { get; set; } = -1;

    /// <summary>Instruments alimentés (bus alternatifs) : sinon le DSKY s'éteint et les billes FDAI se figent.</summary>
    public bool InstrumentsPowered { get; set; } = true;

    private DQuat[] _frozenBalls = [];

    private readonly List<(int First, int Count, DVec3 Center, DVec3 Ax, DVec3 Ay, DVec3 Az)> _pendingBalls = [];
    private readonly List<(int First, int Count, DVec3 Center, DVec3 Ax, DVec3 Ay, DVec3 Az)> _modelFdaiBalls = [];

    // Cache des sommets envoyés au renderer : repère de la pièce autour de l'œil.
    private DVec3 _cacheEye;
    private int _cacheCount = -1;
    private bool _cacheReady;
    private DVec3 _dskyKeyOrigin;
    private readonly List<(int First, int Count)> _hiddenModelVertices = [];

    /// <summary>Triangles du maillage du poste écartés (position dans la liste d'indices).</summary>
    private readonly HashSet<int> _hiddenModelTriangles = [];

    /// <summary>Repère courbe de la planche (trois sections) : point et axes locaux.</summary>
    private Func<double, double, double, DVec3>? _panelSectionPoint;
    private Func<double, (DVec3 X, DVec3 Y, DVec3 Z)>? _panelSectionAxes;

    /// <summary>Touches du DSKY, disposition réelle du module de commande (3 × 7).</summary>
    private static readonly DskyKey?[,] DskyLayout =
    {
        { DskyKey.Verb, DskyKey.Plus, DskyKey.D7, DskyKey.D8, DskyKey.D9, DskyKey.Clear, DskyKey.Enter },
        { DskyKey.Noun, DskyKey.Minus, DskyKey.D4, DskyKey.D5, DskyKey.D6, DskyKey.Pro, DskyKey.Reset },
        { null, DskyKey.D0, DskyKey.D1, DskyKey.D2, DskyKey.D3, DskyKey.KeyRel, null },
    };

    /// <summary>Libellés peints sur les touches du DSKY (disposition réelle).</summary>
    private static readonly string?[,] DskyKeyLabels =
    {
        { "VERB", "+", "7", "8", "9", "CLR", "ENT" },
        { "NOUN", "-", "4", "5", "6", "PRO", "RST" },
        { "", "0", "1", "2", "3", "KEY REL", "" },
    };

    /// <summary>
    /// Planche du module de commande Apollo, en vraie 3D : le Main Display Console
    /// se casse en trois sections inclinées vers l'équipage (comme le vrai), d'après
    /// l'Apollo Operations Handbook (Block II) et le scan Smithsonian déjà présent
    /// dans le poste — deux boules FDAI, DSKY sous celle de gauche, rangées
    /// d'interrupteurs à capots rouges, disjoncteurs, barres-graphiques, sélecteurs
    /// rotatifs et minuterie de mission. Remplace la toile ImGui.
    /// </summary>
    private void BuildApolloConsole()
    {
        _consoleBuilt = true;
        // Planche lue une fois : le dessin procédural sait quels éléments elle fournit.
        var deck = LoadDeck();
        var (px, py, pz) = PanelAxes;
        // La planche couvre tout le champ de la vue intérieure (1,44 × 0,86 m à 0,54 m
        // de l'œil), 2 cm devant le scan. Les sections latérales se replient de 25°
        // vers l'équipage autour des plis à ±0,32 m.
        // Écart entre la planche et l'ancre du scan. Le scan a des protrusions
        // (interrupteurs, cadres) : APOAPSIS_PLANCHE_FRONT permet de la reculer
        // devant eux pour que la planche éditable les couvre.
        var Front = double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_PLANCHE_FRONT"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var frontOverride)
            ? frontOverride : 0.020;
        const double W = 1.44, H = 0.86;
        const double Fold = 0.32;
        var (sinA, cosA) = Math.SinCos(25.0 * Math.PI / 180.0);
        var hingeL = PanelCenter - px * Fold;
        var hingeR = PanelCenter + px * Fold;
        var leftX = -px * cosA + pz * sinA; // vers l'extérieur gauche
        var leftZ = px * sinA + pz * cosA;  // normale de la section gauche
        var rightX = px * cosA + pz * sinA; // vers l'extérieur droit
        var rightZ = -px * sinA + pz * cosA;

        DVec3 P(double u, double v, double w) =>
            u < -Fold ? hingeL + py * v + leftX * (-u - Fold) + leftZ * w
            : u > Fold ? hingeR + py * v + rightX * (u - Fold) + rightZ * w
            : PanelCenter + px * u + py * v + pz * w;
        (DVec3 X, DVec3 Y, DVec3 Z) A(double u) =>
            u < -Fold ? (leftX, py, leftZ) : u > Fold ? (rightX, py, rightZ) : (px, py, pz);
        _panelSectionPoint = P;
        _panelSectionAxes = A;

        var metal = Rgb(0.44, 0.45, 0.43);
        var metalDark = Rgb(0.26, 0.27, 0.27);
        var ink = Rgb(0.06, 0.06, 0.07);
        var red = Rgb(0.62, 0.10, 0.07);
        var label = Rgb(0.80, 0.81, 0.77);
        var lit = MeshVertex.Rgba(0.25f, 1.0f, 0.4f, 0f);

        void Plate(double u, double v, double w, double su, double sv, double sw, uint c) =>
            Box(P(u, v, w), A(u), new DVec3(su, sv, sw), c);
        void Knob(double u, double v, double r)
        {
            var axes = A(u);
            Disc3(P(u, v, Front + 0.012), axes.Z, r, Rgb(0.26, 0.27, 0.27));
            Disc3(P(u, v, Front + 0.016), axes.Z, r * 0.75, Rgb(0.13, 0.13, 0.14));
            Box(P(u, v + r * 0.35, Front + 0.020), axes, new DVec3(0.004, r * 0.85, 0.002), Rgb(0.85, 0.85, 0.80));
        }
        void Dial(double u, double v, double r, GaugeKind kind)
        {
            var axes = A(u);
            Disc3(P(u, v, Front + 0.012), axes.Z, r, Rgb(0.26, 0.27, 0.27));
            Disc3(P(u, v, Front + 0.015), axes.Z, r * 0.78, Rgb(0.80, 0.79, 0.72));
            _dials.Add((u, v, r, kind));
        }
        void Bars(double u0, double v, int count, double pitch, double width, double height, params GaugeKind[] kinds)
        {
            for (var i = 0; i < count; i++)
            {
                var u = u0 + i * pitch;
                Plate(u, v, Front + 0.010, width, height, 0.006, Rgb(0.06, 0.06, 0.07));
                Plate(u, v, Front + 0.014, width * 0.7, height * 0.88, 0.002, Rgb(0.10, 0.11, 0.10));
                Plate(u - width * 0.24, v, Front + 0.016, 0.002, height * 0.80, 0.001, Rgb(0.85, 0.85, 0.80));
                _bars.Add((u, v, width, height, kinds.Length > i ? kinds[i] : GaugeKind.Fuel));
            }
        }


        // Fond, cadre biseauté, bandeau supérieur et plis (trois sections).
        Plate(0.0, 0.0, Front, W, H, 0.014, metal);
        foreach (var (uc, uw) in new[] { (0.0, Fold * 2.0 + 0.02), (-Fold - 0.20, 0.42), (Fold + 0.20, 0.42) })
        {
            Plate(uc, H * 0.5 - 0.007, Front + 0.004, uw, 0.014, 0.012, metalDark);
            Plate(uc, -H * 0.5 + 0.007, Front + 0.004, uw, 0.014, 0.012, metalDark);
            Plate(uc, 0.398, Front + 0.008, uw - 0.02, 0.036, 0.004, metalDark);
            Plate(uc, 0.398, Front + 0.011, (uw - 0.02) * 0.42, 0.012, 0.002, Rgb(0.85, 0.85, 0.80));
        }
        Plate(-W * 0.5 + 0.007, 0.0, Front + 0.004, 0.014, H, 0.012, metalDark);
        Plate(W * 0.5 - 0.007, 0.0, Front + 0.004, 0.014, H, 0.012, metalDark);
        foreach (var u in new[] { -0.315, 0.16, 0.315 })
            Plate(u, 0.0, Front + 0.008, 0.006, 0.80, 0.004, metalDark);
        // Sous-panneaux : teintes légèrement différentes pour casser la surface.
        Plate(-0.245, 0.10, Front + 0.005, 0.24, 0.52, 0.002, Rgb(0.40, 0.41, 0.39));
        Plate(0.0, 0.10, Front + 0.005, 0.30, 0.44, 0.002, Rgb(0.41, 0.42, 0.40));
        Plate(0.275, 0.10, Front + 0.005, 0.21, 0.52, 0.002, Rgb(0.40, 0.41, 0.39));
        foreach (var (uc, uw) in new[] { (0.0, Fold * 2.0), (-Fold - 0.20, 0.40), (Fold + 0.20, 0.40) })
            Plate(uc, -0.31, Front + 0.005, uw, 0.19, 0.002, Rgb(0.41, 0.42, 0.40));
        Plate(-0.52, 0.08, Front + 0.005, 0.30, 0.60, 0.002, Rgb(0.40, 0.41, 0.39));
        Plate(0.52, 0.08, Front + 0.005, 0.30, 0.60, 0.002, Rgb(0.40, 0.41, 0.39));

        foreach (var u in new[] { -0.705, -0.55, -0.39, -0.30, 0.16, 0.39, 0.55, 0.705 })
            foreach (var v in new[] { -0.415, -0.20, 0.05, 0.30, 0.415 })
                Screw(u, v);

        // Boules FDAI : celle de gauche au-dessus du DSKY, l'autre à droite.
        // Seul le bezel est statique : la bille suit l'assiette à chaque frame.
        var deckHasFdai = deck?.Controls.Any(c => c.Kind == "fdai") == true;
        if (!deckHasFdai)
        {
            FdaiBezel(-0.225, 0.200, 0.060);
            FdaiBezel(0.225, 0.200, 0.050);
            _fdais.Add((-0.225, 0.200, 0.060));
            _fdais.Add((0.225, 0.200, 0.050));
        }

        // DSKY sous la boule de gauche : afficheur, voyants et clavier réels.
        if (deck?.Controls.Any(c => c.Kind == "dsky") != true)
        {
            BuildDsky(Front);
            PanelText(-0.205, -0.098, 0.0050, "DSKY", label);
        }

        // Panneau 1 (gauche) : rangées de veille, disjoncteurs, petits cadrans.
        Breakers(-0.275, -0.265, Front, 3, 0.042);
        Breakers(-0.275, -0.325, Front, 3, 0.042);
        SwitchGrid(P(-0.372, -0.205, Front + 0.012), A(-0.372).X, py, A(-0.372).Z, 1, 1, 0.038);
        Dial(-0.348, -0.090, 0.020, GaugeKind.G);
        Breakers(-0.358, -0.265, Front, 1, 0.030);
        Breakers(-0.358, -0.325, Front, 1, 0.030);

        // Panneau 2 (centre) : minuterie, alarmes, barres SPS, sélecteurs, veille.
        Plate(0.010, 0.335, Front + 0.010, 0.110, 0.032, 0.006, ink);
        _timerCenter = P(0.010, 0.335, Front + 0.014);
        Plate(-0.150, 0.335, Front + 0.012, 0.050, 0.026, 0.006, red);
        Plate(-0.150, 0.335, Front + 0.016, 0.038, 0.014, 0.002, Rgb(0.85, 0.85, 0.80));
        Plate(-0.235, 0.335, Front + 0.012, 0.046, 0.026, 0.006, metalDark);
        PanelText(-0.150, 0.353, 0.0050, "ABORT", label);
        PanelText(0.010, 0.353, 0.0050, "MISSION TIMER", label);
        Bars(-0.110, 0.115, 2, 0.034, 0.027, 0.092, GaugeKind.Fuel, GaugeKind.Fuel);
        Dial(0.010, 0.120, 0.019, GaugeKind.Active);
        Dial(0.055, 0.120, 0.019, GaugeKind.Q);
        Dial(0.100, 0.120, 0.019, GaugeKind.Fuel);
        PanelText(-0.060, 0.175, 0.0065, "GUID", label);
        Knob(0.030, 0.020, 0.024);
        Knob(0.030, -0.050, 0.024);
        // Placard des taux au-dessus de chaque boule (RATE / MIN / MAX).
        foreach (var (fu, fv, fr) in new[] { (-0.225, 0.200, 0.060), (0.225, 0.200, 0.050) })
        {
            var pv = fv + fr + 0.040;
            Plate(fu, pv, Front + 0.011, 0.088, 0.019, 0.005, Rgb(0.06, 0.06, 0.07));
            PanelText(fu, pv + 0.0045, 0.0042, "RATE MIN MAX", label);
            PanelText(fu, pv - 0.0030, 0.0042, "2/S 1/S 5/S", label);
        }

        // Écran EMS à carte défilante (en haut à gauche, comme sur le vrai panneau).
        const double mapU = -0.245, mapV = 0.338;
        Plate(mapU, mapV, Front + 0.010, 0.105, 0.050, 0.006, Rgb(0.72, 0.71, 0.62));
        _emsMapCenter = P(mapU, mapV, Front + 0.014);
        var grid = Rgb(0.20, 0.28, 0.20);
        for (var i = 0; i <= 4; i++)
            FlatQuad(P(mapU - 0.048 + i * 0.024, mapV + 0.011, 0.034),
                A(mapU).X, A(mapU).Y, 0.0009, 0.024, grid);
        for (var i = 0; i < 4; i++)
            FlatQuad(P(mapU, mapV - 0.001 + i * 0.0080, 0.034),
                A(mapU).X, A(mapU).Y, 0.098, 0.0009, grid);
        PanelText(mapU, mapV + 0.021, 0.0032, "EMS", label);
        SwitchGrid(P(-0.270, 0.255, Front + 0.012), A(-0.270).X, py, A(-0.270).Z, 5, 1, 0.045);
        PanelText(-0.180, 0.275, 0.0065, "ATT", label);
        SwitchGrid(P(0.020, 0.215, Front + 0.012), A(0.020).X, py, A(0.020).Z, 3, 1, 0.045);
        SwitchGrid(P(-0.270, -0.170, Front + 0.012), A(-0.270).X, py, A(-0.270).Z, 5, 1, 0.045);
        SwitchGrid(P(-0.230, -0.245, Front + 0.012), A(-0.230).X, py, A(-0.230).Z, 5, 1, 0.040);
        PanelText(-0.140, -0.226, 0.0065, "ELEC", label);
        Breakers(-0.210, -0.310, Front, 4, 0.042);
        Breakers(-0.210, -0.375, Front, 4, 0.042);

        // Panneau 3 (droite) : barres-graphiques, veille, disjoncteurs.
        Bars(0.205, -0.010, 4, 0.032, 0.026, 0.115, GaugeKind.Tank0, GaugeKind.Tank1, GaugeKind.Tank2, GaugeKind.Tank3);
        SwitchGrid(P(0.185, -0.140, Front + 0.012), A(0.185).X, py, A(0.185).Z, 4, 1, 0.045);
        PanelText(0.250, -0.120, 0.0065, "OXID", label);
        SwitchGrid(P(0.185, -0.205, Front + 0.012), A(0.185).X, py, A(0.185).Z, 4, 1, 0.045);
        Breakers(0.205, -0.290, Front, 4, 0.038);
        Breakers(0.205, -0.350, Front, 4, 0.038);

        // Extensions latérales (panneaux électriques et communications) : lignes de
        // disjoncteurs, veille et petits cadrans, pour couvrir tout le champ.
        foreach (var side in new[] { -1.0, 1.0 })
        {
            var u0 = side * 0.555;
            for (var i = 0; i < 7; i++)
                Breakers(u0 - side * 0.10, 0.355 - i * 0.095, Front, 2, 0.045);
            SwitchGrid(P(u0 - side * 0.15, 0.26, Front + 0.012), A(u0 - side * 0.15).X, py, A(u0 - side * 0.15).Z, 3, 1, 0.050);
            PanelText(u0, 0.285, 0.0065, "COMM", label);
            SwitchGrid(P(u0 - side * 0.15, -0.06, Front + 0.012), A(u0 - side * 0.15).X, py, A(u0 - side * 0.15).Z, 3, 1, 0.050);
            PanelText(u0, -0.035, 0.0065, "ELEC", label);
            Dial(u0, -0.180, 0.028, GaugeKind.Fuel);
            Dial(u0 - side * 0.07, -0.180, 0.020, GaugeKind.Rcs);
            SwitchGrid(P(u0 - side * 0.15, -0.275, Front + 0.012), A(u0 - side * 0.15).X, py, A(u0 - side * 0.15).Z, 3, 1, 0.050);
        }

        // Rangée basse pleine largeur (EDSEQ / section basse de la planche).
        SwitchGrid(P(-0.310, -0.405, Front + 0.012), A(-0.310).X, py, A(-0.310).Z, 12, 1, 0.056);
        PanelText(-0.060, -0.386, 0.0065, "EDS", label);

        // Contrôles de la planche : positions, libellés et actions viennent du JSON
        // (Data/cockpit/<planche>.json). Le dessin et les zones cliquables restent ici.
        DrawDeckControls(deck, Front);
    }

    /// <summary>Planche posée sur la face du panneau du modèle (capsules hors Apollo).</summary>
    private void BuildGenericConsole(CockpitDeck deck, bool backing = false, double width = 0.0, double height = 0.0, bool folded = false)
    {
        _consoleBuilt = true;
        var (px, py, pz) = PanelAxes;
        // Contrôles posés devant la face du panneau. Sans fond, le modèle garde ses
        // instruments ; avec fond (édition Apollo), la plaque couvre le panneau d'origine.
        const double Front = 0.012;
        // Planche pliée en trois sections (comme le panneau Apollo) : les flancs se
        // replient de 25° vers l'équipage, ce qui laisse voir les hublots.
        var fold = folded ? Math.Max(deck.Fold, 0.0) : 0.0;
        var (sinA, cosA) = Math.SinCos(Math.Clamp(deck.FoldAngle, 0.0, 75.0) * Math.PI / 180.0);
        var hingeL = PanelCenter - px * fold;
        var hingeR = PanelCenter + px * fold;
        var leftX = -px * cosA + pz * sinA;
        var leftZ = px * sinA + pz * cosA;
        var rightX = px * cosA + pz * sinA;
        var rightZ = -px * sinA + pz * cosA;
        DVec3 P(double u, double v, double wi) =>
            fold > 0.0 && u < -fold ? hingeL + py * v + leftX * (-u - fold) + leftZ * wi
            : fold > 0.0 && u > fold ? hingeR + py * v + rightX * (u - fold) + rightZ * wi
            : PanelCenter + px * u + py * v + pz * wi;
        (DVec3 X, DVec3 Y, DVec3 Z) A(double u) =>
            fold > 0.0 && u < -fold ? (leftX, py, leftZ)
            : fold > 0.0 && u > fold ? (rightX, py, rightZ)
            : (px, py, pz);
        _panelSectionPoint = P;
        _panelSectionAxes = A;
        if (backing)
        {
            var h = height > 0.0 ? height : PanelHeight * PanelScale;
            // Sérigraphie : trois bandes (plus claires vers le haut, comme sous une
            // lampe de cabine), un filet gravé et quatre vis.
            // Deux flancs de largeur égale pour tenir dans la largeur totale demandée.
            var totalW = width > 0.0 ? width : PanelWidth * PanelScale;
            var (centreW, sideW) = fold > 0.0
                ? (fold * 2.0, Math.Max((totalW - fold * 2.0) * 0.5, 0.12))
                : (totalW, 0.0);
            void Band(double u, double w, double v, double bandH, uint tone) =>
                Box(P(u, v, Front), A(u), new DVec3(w, bandH, 0.006), tone);
            var toneLow = Rgb(0.33, 0.34, 0.32);
            var toneMid = Rgb(0.39, 0.40, 0.38);
            var toneHigh = Rgb(0.45, 0.46, 0.43);
            var bandH = h / 3.0;
            var columnOffset = fold + sideW * 0.5;
            var columns = fold > 0.0
                ? new[] { (0.0, centreW), (-columnOffset, sideW), (columnOffset, sideW) }
                : new[] { (0.0, centreW) };
            foreach (var (u, w) in columns)
            {
                Band(u, w, -h / 3.0, bandH, toneLow);
                Band(u, w, 0.0, bandH, toneMid);
                Band(u, w, h / 3.0, bandH, toneHigh);
                // Filet gravé autour de la section.
                Box(P(u, h * 0.5 - 0.006, Front + 0.004), A(u), new DVec3(w - 0.012, 0.004, 0.002), Rgb(0.24, 0.25, 0.24));
                Box(P(u, -h * 0.5 + 0.006, Front + 0.004), A(u), new DVec3(w - 0.012, 0.004, 0.002), Rgb(0.24, 0.25, 0.24));
                // Vis aux quatre coins.
                foreach (var (su, sv) in new[] { (-0.5, 0.5), (0.5, 0.5), (-0.5, -0.5), (0.5, -0.5) })
                {
                    var uu = u + su * (w - 0.03);
                    var vv = sv * (h - 0.03);
                    Box(P(uu, vv, Front + 0.006), A(uu), new DVec3(0.010, 0.010, 0.004), Rgb(0.30, 0.31, 0.30));
                    Box(P(uu, vv, Front + 0.009), A(uu), new DVec3(0.006, 0.002, 0.002), Rgb(0.55, 0.56, 0.53));
                }
            }
        }
        DrawDeckControls(deck, Front);
    }

    /// <summary>
    /// Pose les formes et les contrôles d'une planche sur la section de planche courante
    /// (<see cref="_panelSectionPoint"/>) : utilisée par le poste Apollo comme par les
    /// autres capsules, la géométrie venant de la section, pas du corps de la méthode.
    /// </summary>
    private void DrawDeckControls(CockpitDeck? deck, double front)
    {
        if (deck is null || _panelSectionPoint is not { } p || _panelSectionAxes is not { } a)
        {
            Console.WriteLine("[apoapsis] planche absente : aucun interrupteur cliquable");
            return;
        }

        {
            // Formes du fond (contours, plaques, traits) : dessinées sous les contrôles.
            foreach (var shape in deck.Shapes)
            {
                var color = shape.Color switch
                {
                    "dark" => Rgb(0.12, 0.13, 0.13),
                    "red" => Rgb(0.45, 0.09, 0.07),
                    "white" => Rgb(0.80, 0.80, 0.76),
                    "black" => Rgb(0.04, 0.04, 0.05),
                    _ => Rgb(0.42, 0.43, 0.41),
                };
                var depth = shape.Kind switch { "line" => 0.0015, "hole" => 0.002, _ => 0.003 };
                var sa = a(shape.U);
                if (shape.Rotation != 0.0)
                {
                    // Quart de tour dans le plan de la planche (autour de la normale).
                    var rad = shape.Rotation * Math.PI / 180.0;
                    var (cs, sn) = (Math.Cos(rad), Math.Sin(rad));
                    sa = (sa.X * cs + sa.Y * sn, -sa.X * sn + sa.Y * cs, sa.Z);
                }
                Box(p(shape.U, shape.V, front + 0.012), sa,
                    new DVec3(shape.Width, shape.Height, depth), color);
            }
            foreach (var control in deck.Controls)
            {
                switch (control.Kind)
                {
                    case "screen":
                        ScreenBezel(control.U, control.V, control.Width, control.Height, front);
                        _screens.Add(control);
                        continue;
                    case "dsky":
                        BuildDsky(front, control.U, control.V);
                        continue;
                    case "fdai":
                    {
                        var r = control.Param > 0.0 ? control.Param : 0.055;
                        FdaiBezel(control.U, control.V, r);
                        _fdais.Add((control.U, control.V, r));
                        continue;
                    }
                    case "knob":
                    {
                        var axes = a(control.U);
                        var r = control.Param > 0.0 ? control.Param : 0.024;
                        Disc3(p(control.U, control.V, front + 0.012), axes.Z, r, Rgb(0.26, 0.27, 0.27));
                        Disc3(p(control.U, control.V, front + 0.016), axes.Z, r * 0.75, Rgb(0.13, 0.13, 0.14));
                        Box(p(control.U, control.V + r * 0.35, front + 0.020), axes, new DVec3(0.004, r * 0.85, 0.002), Rgb(0.85, 0.85, 0.80));
                        continue;
                    }
                    case "toggle":
                        break;
                    default:
                        continue;
                }
                Box(p(control.U, control.V, front + 0.011), a(control.U),
                    new DVec3(0.022, 0.022, 0.008), Rgb(0.20, 0.21, 0.22));
                // Gardes imprimées sur les interrupteurs d'action (les veilles restent nues).
                if (control.Action != "none")
                    AddGuard(control.U, control.V, front, control.Rotation);
                if (control.Action is "abort" or "stage")
                    Box(p(control.U, control.V + 0.014, front + 0.014), a(control.U),
                        new DVec3(0.026, 0.006, 0.004), Rgb(0.62, 0.10, 0.07));
                _switches.Add(new CockpitSwitch(control.U, control.V, control.Action, control.Param, control.Arg, control.Label));
                PanelText(control.U, control.V - 0.019, 0.0042, control.Label, Rgb(0.80, 0.81, 0.77));
            }
        }
    }

    /// <summary>Planche de la pièce : fichier du dépôt (APOAPSIS_POSTE, sinon id du module)
    /// ou copie compilée. Retient le fichier et sa date pour la relecture à chaud.</summary>
    private CockpitDeck? LoadDeck()
    {
        var id = Config.Deck is { Length: > 0 } declared ? declared : "apollo/poste";
        var path = _deckPath ?? Environment.GetEnvironmentVariable("APOAPSIS_POSTE") ?? CockpitDeck.FindSourceFile(id);
        var deck = (path is { Length: > 0 } ? CockpitDeck.LoadFromFile(path) : null)
            ?? CockpitDeck.LoadEmbedded(id);
        Console.WriteLine(path is { Length: > 0 } && System.IO.File.Exists(path)
            ? $"[apoapsis] planche {id} : {path}"
            : $"[apoapsis] planche {id} : copie embarquée (aucun fichier trouvé)");
        if (path is { Length: > 0 } && System.IO.File.Exists(path))
        {
            DeckFile = path;
            DeckStamp = System.IO.File.GetLastWriteTimeUtc(path);
        }
        return deck;
    }

    private PartModel? _guardModel;

    /// <summary>Garde métallique imprimée (Thingiverse) posée sur un interrupteur.</summary>
    private void AddGuard(double u, double v, double front, double degrees = 0.0)
    {
        _guardModel ??= Models.ModelLibrary.File("apollo/switch_guard.glb")?.Mesh;
        if (_guardModel is not { } model)
        {
            Console.WriteLine("[apoapsis] garde apollo/switch_guard introuvable");
            return;
        }
        var p = _panelSectionPoint!;
        var axes = _panelSectionAxes!(u);
        var center = p(u, v, front + 0.003);
        var color = PartModel.Color(0.62, 0.63, 0.64, Finish.Paint);
        const double scale = 0.9;
        var start = _vertices.Count;
        for (var i = 0; i < model.Positions.Count; i++)
        {
            var pos = model.Positions[i];
            var nrm = i < model.Normals.Count ? model.Normals[i] : DVec3.UnitZ;
            // Demi-tour autour de Y : x → −x, z → −z, la boucle passe devant la planche.
            // Quart de tour autour de la normale : l'arceau passe dans l'axe du levier (Y).
            var (x, y) = (pos.Y * scale, -pos.X * scale);
            var (nx, ny) = (nrm.Y, -nrm.X);
            if (degrees != 0.0)
            {
                var a = degrees * Math.PI / 180.0;
                var (c, s) = (Math.Cos(a), Math.Sin(a));
                (x, y) = (x * c - y * s, x * s + y * c);
                (nx, ny) = (nx * c - ny * s, nx * s + ny * c);
            }
            var world = center + axes.X * x + axes.Y * y + axes.Z * (-pos.Z * scale);
            var normal = (axes.X * nx + axes.Y * ny + axes.Z * (-nrm.Z)).Normalized();
            _vertices.Add((world, normal, -1f, -1f, color));
        }
        foreach (var index in model.Indices)
            _indices.Add(start + index);
    }

    /// <summary>Cadre et verre d'un écran de planche (statique ; le contenu est redessiné chaque frame).</summary>
    private void ScreenBezel(double u, double v, double width, double height, double front)
    {
        var p = _panelSectionPoint!;
        var axes = _panelSectionAxes!(u);
        var w = width > 0.0 ? width : 0.10;
        var h = height > 0.0 ? height : 0.075;
        Box(p(u, v, front + 0.006), axes, new DVec3(w + 0.014, h + 0.014, 0.006), Rgb(0.11, 0.12, 0.12));
        Box(p(u, v, front + 0.010), axes, new DVec3(w, h, 0.002), Rgb(0.02, 0.05, 0.03));
        // Le contenu est dessiné dans la toile ; ce quad l'échantillonne (non éclairé).
        var (tx, ty, tw, th) = ScreenTile(_screens.Count);
        FlatQuadUv(p(u, v, front + 0.012), axes.X, axes.Y, w * 0.98, h * 0.94,
            (float)tx / SceneView.CanvasWidth, (float)ty / SceneView.CanvasHeight,
            (float)(tx + tw) / SceneView.CanvasWidth, (float)(ty + th) / SceneView.CanvasHeight,
            MeshVertex.Rgba(1f, 1f, 1f, 1f));
    }

    /// <summary>Contenu vivant des écrans de planche : quelques lignes de télémesure.</summary>
    private void DrawScreens(Vessel v)
    {
        if (_screens.Count == 0)
            return;
        var green = MeshVertex.Rgba(0.35f, 1.0f, 0.55f, 1f);
        var dim = MeshVertex.Rgba(0.16f, 0.52f, 0.28f, 1f);
        var tanks = v.Parts.SelectMany(p => p.Modules).OfType<TankModule>().ToList();
        var fuel = tanks.Sum(t => t.Capacity) > 0.0 ? tanks.Sum(t => t.Amount) / tanks.Sum(t => t.Capacity) : 0.0;
        var alt = v.AltitudeM / 1000.0;
        var speed = v.Velocity.Length();
        foreach (var screen in _screens)
        {
            var h = screen.Height > 0.0 ? screen.Height : 0.075;
            string[] lines = screen.Arg.ToUpperInvariant() switch
            {
                "VOL" => [$"ALT {alt,7:0.0} KM", $"VIT {speed,7:0.0} M/S", $"GAZ {v.Throttle * 100.0,6:0} %"],
                "SYS" => [$"CARB {fuel * 100.0,6:0} %", $"RCS {(v.RcsOn ? "ON" : "OFF")}", $"SAS {(v.SasOn ? "ON" : "OFF")}"],
                _ => [$"ALT {alt,7:0.0} KM", $"VIT {speed,7:0.0} M/S", $"GAZ {v.Throttle * 100.0,6:0} %"],
            };
            for (var i = 0; i < lines.Length; i++)
                PanelText(screen.U, screen.V + h * 0.5 - h * 0.22 - i * h * 0.22, h * 0.085, lines[i], i == 0 ? green : dim, 0.0335);
        }
    }

    private void Screw(double u, double v)
    {
        var p = _panelSectionPoint!;
        var axes = _panelSectionAxes!(u);
        Disc3(p(u, v, 0.030), axes.Z, 0.006, Rgb(0.55, 0.55, 0.53));
        Box(p(u, v, 0.032), axes, new DVec3(0.008, 0.0015, 0.001), Rgb(0.25, 0.25, 0.26));
    }

    /// <summary>Bezel de la boule FDAI et avion fixe ; la bille est redessinée chaque frame.</summary>
    private void FdaiBezel(double u, double v, double r)
    {
        var p = _panelSectionPoint!;
        var axes = _panelSectionAxes!(u);
        const double front = 0.020;
        Disc3(p(u, v, front + 0.008), axes.Z, r + 0.008, Rgb(0.08, 0.08, 0.09));
        Disc3(p(u, v, front + 0.011), axes.Z, r + 0.003, Rgb(0.14, 0.14, 0.15));
        Disc3(p(u, v, front + 0.012), axes.Z, r, Rgb(0.16, 0.17, 0.18)); // fond : le sol
        // Avion fixe (ailes + point) au centre, devant la bille.
        Box(p(u, v, front + 0.020), axes, new DVec3(0.044, 0.002, 0.002), MeshVertex.Rgba(0.95f, 0.68f, 0.15f));
        Box(p(u, v + 0.004, front + 0.020), axes, new DVec3(0.004, 0.010, 0.002), MeshVertex.Rgba(0.95f, 0.68f, 0.15f));
        // Carte de cap circulaire autour de la bille (fond sombre) et index fixe au sommet.
        Disc3(p(u, v, front + 0.005), axes.Z, r + 0.028, Rgb(0.05, 0.05, 0.06));
        Disc3(p(u, v, front + 0.006), axes.Z, r + 0.009, Rgb(0.10, 0.10, 0.11));
        Box(p(u, v + r + 0.024, front + 0.014), axes, new DVec3(0.006, 0.008, 0.002),
            MeshVertex.Rgba(0.95f, 0.70f, 0.20f));
        // Pistes des trois aiguilles de vitesse angulaire : tangage (gauche),
        // lacet (droite), roulis (bas).
        var track = Rgb(0.10, 0.10, 0.11);
        Box(p(u - r - 0.013, v, front + 0.012), axes, new DVec3(0.006, 0.034, 0.004), track);
        Box(p(u + r + 0.013, v, front + 0.012), axes, new DVec3(0.006, 0.034, 0.004), track);
        Box(p(u, v - r - 0.013, front + 0.012), axes, new DVec3(0.034, 0.006, 0.004), track);
    }

    /// <summary>Demi-disque de la planche (moitié haute ou basse de la bille FDAI).</summary>
    private void PanelHalfDisc(double u, double v, double w, double r, bool upper, uint color)
    {
        var axes = _panelSectionAxes!(u);
        var center = _panelSectionPoint!(u, v, w);
        var hub = _vertices.Count;
        _vertices.Add((center, axes.Z, -1f, -1f, color));
        var a0 = upper ? 0.0 : Math.PI;
        var a1 = upper ? Math.PI : 2.0 * Math.PI;
        const int n = 18;
        for (var i = 0; i <= n; i++)
        {
            var (s, c) = Math.SinCos(a0 + (a1 - a0) * i / n);
            _vertices.Add((center + axes.X * (c * r) + axes.Y * (s * r), axes.Z, -1f, -1f, color));
        }
        for (var i = 0; i < n; i++)
            _indices.AddRange([hub, hub + 1 + i, hub + 2 + i]);
    }

    /// <summary>Rangée de disjoncteurs : fût noir, collerette rouge, bouton clair.</summary>
    private void Breakers(double u0, double v, double front, int count, double step)
    {
        var p = _panelSectionPoint!;
        for (var i = 0; i < count; i++)
        {
            var u = u0 + i * step;
            var axes = _panelSectionAxes!(u);
            Disc3(p(u, v, front + 0.012), axes.Z, 0.008, Rgb(0.07, 0.07, 0.08));
            Disc3(p(u, v, front + 0.015), axes.Z, 0.005, Rgb(0.55, 0.16, 0.12));
            Box(p(u, v, front + 0.017), axes, new DVec3(0.009, 0.009, 0.002), Rgb(0.10, 0.10, 0.11));
        }
    }

    /// <summary>DSKY 3D : voyants, afficheurs (chiffres dessinés à part) et clavier réel 3 × 7.</summary>
    private void BuildDsky(double front, double du = -0.205, double dv = 0.012)
    {
        var s = _dskyScaleDraw;
        var p = _panelSectionPoint!;
        _dskyAxes = _panelSectionAxes!(du);
        var axes = _dskyAxes;
        DVec3 Q(double x, double y, double w) => p(du + x * s, dv + y * s, w);
        void DBox(double x, double y, double w, double sx, double sy, double sz, uint c) =>
            Box(Q(x, y, w), axes, new DVec3(sx * s, sy * s, sz), c);

        // Boîtier, face, blocs voyants et afficheur.
        DBox(0.0, 0.0, front + 0.006, 0.172, 0.212, 0.012, Rgb(0.15, 0.16, 0.17));
        DBox(0.0, 0.0, front + 0.014, 0.162, 0.202, 0.004, Rgb(0.30, 0.31, 0.31));
        DBox(-0.052, 0.055, front + 0.018, 0.062, 0.092, 0.002, Rgb(0.10, 0.10, 0.11));
        DBox(0.030, 0.055, front + 0.018, 0.100, 0.092, 0.002, Rgb(0.035, 0.045, 0.040));
        // Libellés PROG / VERB / NOUN / R1-R3.
        var lbl = Rgb(0.78, 0.79, 0.74);
        PanelText(du + 0.020 * s, dv + 0.090 * s, 0.0028, "PROG", lbl, 0.0435);
        PanelText(du - 0.012 * s, dv + 0.066 * s, 0.0028, "VERB", lbl, 0.0435);
        PanelText(du + 0.036 * s, dv + 0.066 * s, 0.0028, "NOUN", lbl, 0.0435);
        PanelText(du - 0.012 * s, dv + 0.042 * s, 0.0026, "R1", lbl, 0.0435);
        PanelText(du - 0.012 * s, dv + 0.018 * s, 0.0026, "R2", lbl, 0.0435);
        PanelText(du - 0.012 * s, dv - 0.006 * s, 0.0026, "R3", lbl, 0.0435);

        // Voyants et COMP ACTY : redessinés chaque frame depuis l'état du DSKY.
        _dskyUnit = Q(0.0, 0.0, front + 0.020);

        // Étiquettes des rangées d'afficheurs.
        DBox(0.045, 0.098, front + 0.0195, 0.020, 0.004, 0.001, Rgb(0.42, 0.44, 0.42));
        DBox(0.005, 0.072, front + 0.0195, 0.018, 0.003, 0.001, Rgb(0.42, 0.44, 0.42));
        DBox(0.050, 0.072, front + 0.0195, 0.018, 0.003, 0.001, Rgb(0.42, 0.44, 0.42));

        // Clavier : 7 colonnes × 3 rangées, touches noires à liseré clair.
        _dskyCenter = Q(0.0, -0.052, front + 0.026);
        _dskyDisplay = Q(0.0, 0.0, front + 0.020);
        _dskyKeyPitchX = 0.0212 * s;
        _dskyKeyPitchY = 0.0152 * s;
        for (var row = 0; row < 3; row++)
            for (var col = 0; col < 7; col++)
            {
                if (DskyLayout[row, col] is null)
                    continue;
                var x = (col - 3) * 0.0212;
                var y = (1 - row) * 0.0152;
                DBox(x, y, front + 0.024, 0.019, 0.013, 0.006, Rgb(0.16, 0.16, 0.17));
                var keyText = DskyKeyLabels[row, col] ?? "";
                if (keyText.Length > 0)
                {
                    var kh = keyText.Length > 4 ? 0.0021 : 0.0026;
                    PanelText(du + x * s, dv + (y + 0.002) * s, kh, keyText,
                        Rgb(0.85, 0.86, 0.82), 0.0495);
                }
            }
    }

    /// <summary>Leviers des interrupteurs : position selon l'état, surbrillance au survol.</summary>
    private void DrawSwitches(Vessel v)
    {
        var p = _panelSectionPoint!;
        for (var i = 0; i < _switches.Count; i++)
        {
            var sw = _switches[i];
            var axes = _panelSectionAxes!(sw.U);
            var on = sw.Action switch
            {
                "sas" => v.SasOn,
                "rcs" => v.RcsOn,
                "gear" => v.GearDown,
                "brakes" => v.Brakes,
                "ap" => AutopilotOn,
                "none" => _switchLocal.TryGetValue(i, out var local) && local,
                _ => false,
            };
            var hot = SwitchHot == i;
            var color = hot ? MeshVertex.Rgba(1.0f, 0.55f, 0.2f, 1f) : MeshVertex.Rgba(0.78f, 0.79f, 0.80f, 1f);
            var (sn, cs) = Math.SinCos(on ? 0.50 : -0.50);
            var dir = axes.Y * cs + axes.Z * sn;
            var third = axes.X.Cross(dir);
            third = third.LengthSquared() > 1e-12 ? third.Normalized() : axes.Y;
            Box(p(sw.U, sw.V, 0.040) + dir * 0.005, (axes.X, dir, third), new DVec3(0.005, 0.013, 0.005), color);
        }
    }

    /// <summary>Voyants du DSKY (UPLINK, TEMP, NO ATT…) et COMP ACTY, d'après l'AGC.</summary>
    private void DrawDskyLamps()
    {
        var d = DskyState;
        var (ax, ay, az) = _dskyAxes;
        var s = _dskyScaleDraw;
        var amber = MeshVertex.Rgba(0.95f, 0.82f, 0.22f, 0f);
        var green = MeshVertex.Rgba(0.25f, 1.0f, 0.45f, 0f);
        var off = Rgb(0.10, 0.12, 0.11);
        (bool On, uint Col)[] lamps =
        [
            (d?.UplinkActy ?? false, green), (d?.Temp ?? false, amber),
            (d?.NoAtt ?? false, amber), (d?.GimbalLock ?? false, amber),
            (d?.Stby ?? false, amber), (d?.ProgAlarm ?? false, amber),
            (d?.KeyRel ?? false, amber), (d?.Restart ?? false, amber),
            (d?.OprErr ?? false, amber), (d?.Tracker ?? false, green),
        ];
        for (var i = 0; i < lamps.Length; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var x = (-0.076 + col * 0.040 + 0.014) * s;
            var y = (0.088 - row * 0.016) * s;
            Box(_dskyUnit + ax * x + ay * y + az * 0.0012, _dskyAxes,
                new DVec3(0.026 * s, 0.010 * s, 0.0012), lamps[i].On ? lamps[i].Col : off);
        }
        Box(_dskyUnit + ax * (-0.010 * s) + ay * (0.086 * s) + az * 0.0012, _dskyAxes,
            new DVec3(0.009 * s, 0.009 * s, 0.0012), (d?.CompActy ?? false) ? green : off);
    }

    /// <summary>Cap, assiette et roulis (degrés), comme la boule de navigation.</summary>
    /// <summary>
    /// Attitude vue de l'équipage (radians) : cap et tangage du nez de la pièce sur l'horizon
    /// local, roulis positif quand l'équipage penche à droite. Nez = +Y de la pièce, tête =
    /// « up » des ancres du poste (−Z pour le CM Apollo), pas le +Z générique du vaisseau.
    /// </summary>
    public (double Heading, double Pitch, double Roll) CrewAttitude(Vessel v)
    {
        var up = v.Position.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() > 1e-12 ? east.Normalized() : -DVec3.UnitZ;
        var north = up.Cross(east);
        var frame = v.Attitude * Part.Rotation;
        var nose = frame.Rotate(DVec3.UnitY);
        var head = frame.Rotate(Config.Up);
        head = (head - nose * head.Dot(nose)).Normalized();
        var right = nose.Cross(head);
        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0));
        var reference = Math.Abs(nose.Dot(up)) > 0.995 ? -head * Math.Sign(nose.Dot(up)) : nose;
        var heading = Math.Atan2(reference.Dot(east), reference.Dot(north));
        var pu = up - nose * up.Dot(nose);
        var roll = pu.LengthSquared() > 1e-9 ? Math.Atan2(-pu.Dot(right), pu.Dot(head)) : 0.0;
        return (heading, pitch, roll);
    }

    private static (double Heading, double Pitch, double Roll) AttitudeAngles(Vessel v)
    {
        var up = v.Position.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() > 1e-12 ? east.Normalized() : -DVec3.UnitZ;
        var north = up.Cross(east);
        var nose = v.Attitude.Rotate(DVec3.UnitY);
        var top = v.Attitude.Rotate(DVec3.UnitZ);
        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0));
        var reference = Math.Abs(nose.Dot(up)) > 0.995 ? -top * Math.Sign(nose.Dot(up)) : nose;
        var heading = Math.Atan2(reference.Dot(east), reference.Dot(north));
        var pu = up - nose * up.Dot(nose);
        var roll = pu.LengthSquared() > 1e-9
            ? Math.Atan2(pu.Dot(v.Attitude.Rotate(DVec3.UnitX)), pu.Dot(top))
            : 0.0;
        const double deg = 180.0 / Math.PI;
        return (heading * deg, pitch * deg, roll * deg);
    }

    /// <summary>Billes FDAI : ciel/sol, échelle de tangage et repère de roulis.</summary>
    private void DrawFdai(Vessel v)
    {
        var (heading, pitch, roll) = AttitudeAngles(v);
        var body = v.Attitude.RotateInverse(v.AngularVelocity);
        var pitchRate = Math.Clamp(body.X / 0.20, -1.0, 1.0);
        var rollRate = Math.Clamp(body.Y / 0.20, -1.0, 1.0);
        var yawRate = Math.Clamp(body.Z / 0.20, -1.0, 1.0);
        var (sinP, _) = Math.SinCos(pitch * Math.PI / 180.0);
        var (sinR, cosR) = Math.SinCos(roll * Math.PI / 180.0);
        var p = _panelSectionPoint!;
        var skyCol = MeshVertex.Rgba(0.66f, 0.67f, 0.62f);
        var horCol = MeshVertex.Rgba(0.92f, 0.93f, 0.90f);
        var lineCol = MeshVertex.Rgba(0.42f, 0.44f, 0.42f);
        var markCol = MeshVertex.Rgba(0.90f, 0.65f, 0.20f);
        foreach (var (u, vv, r) in _fdais)
        {
            var (ax, ay, az) = _panelSectionAxes!(u);
            var c = p(u, vv, 0.020 + 0.014);
            var sky = ax * sinR + ay * cosR;
            var tan = ax * cosR - ay * sinR;
            var d = -r * sinP;
            var alpha = Math.Acos(Math.Clamp(d / r, -1.0, 1.0));
            var theta = Math.Atan2(sky.Dot(ay), sky.Dot(ax));
            var m = c + sky * d;
            // Segment circulaire du ciel (le reste de la bille reste sombre).
            var first = _vertices.Count;
            _vertices.Add((m, az, -1f, -1f, skyCol));
            const int n = 24;
            for (var i = 0; i <= n; i++)
            {
                var a = theta - alpha + 2.0 * alpha * i / n;
                var (s, co) = Math.SinCos(a);
                _vertices.Add((c + ax * (co * r) + ay * (s * r), az, -1f, -1f, skyCol));
            }
            for (var i = 0; i < n; i++)
                _indices.AddRange([first, first + 1 + i, first + 2 + i]);

            // Lignes de tangage tous les 10°, horizon plus clair.
            for (var k = -4; k <= 4; k++)
            {
                var dd = -r * Math.Sin((pitch + k * 10.0) * Math.PI / 180.0);
                if (Math.Abs(dd) >= r - 0.001)
                    continue;
                var half = Math.Sqrt(r * r - dd * dd);
                if (k == 0)
                {
                    Box(c + sky * dd + az * 0.002, (tan, sky, az), new DVec3(half * 1.7, 0.0018, 0.001), horCol);
                    continue;
                }
                // Échelle en pointillés, comme la bille réelle.
                var span = half * 0.80;
                const int dashes = 7;
                for (var di = 0; di < dashes; di++)
                {
                    var t = -span + 2.0 * span * di / (dashes - 1);
                    FlatQuad(c + sky * dd + tan * t + az * 0.002, tan, sky, 0.0035, 0.0011, lineCol);
                }
            }
            // Repère de roulis sur le pourtour.
            Box(c + sky * (r + 0.005) + az * 0.003, (tan, sky, az), new DVec3(0.010, 0.003, 0.002), markCol);

            // Aiguilles de vitesse angulaire, autour du bezel.
            Box(p(u - r - 0.013, vv + pitchRate * 0.011, 0.038), (ax, ay, az), new DVec3(0.005, 0.007, 0.002), markCol);
            Box(p(u + r + 0.013, vv + yawRate * 0.011, 0.038), (ax, ay, az), new DVec3(0.005, 0.007, 0.002), markCol);
            Box(p(u + rollRate * 0.011, vv - r - 0.013, 0.038), (ax, ay, az), new DVec3(0.007, 0.005, 0.002), markCol);

            // Carte de cap circulaire : graduations tous les 5°, dizaines de degrés
            // tous les 30°, qui tournent avec le cap sous l'index fixe du sommet.
            var cardOn = MeshVertex.Rgba(0.85f, 0.86f, 0.80f, 0f);
            var cardOff = MeshVertex.Rgba(0.10f, 0.10f, 0.11f, 0f);
            var numberOn = MeshVertex.Rgba(0.80f, 0.81f, 0.76f, 0f);
            for (var deg = 0; deg < 360; deg += 5)
            {
                var a = (deg - heading) * Math.PI / 180.0;
                var (sa, ca) = Math.SinCos(a);
                var dir = ay * ca + ax * sa;
                var cardTan = ax * ca - ay * sa;
                var major = deg % 30 == 0;
                var len = major ? 0.0060 : 0.0030;
                FlatQuad(c + dir * (r + 0.012 + len * 0.5) + az * 0.004, dir, cardTan, len, 0.0012,
                    major ? cardOn : cardOff);
                if (!major)
                    continue;
                var digits = $"{deg / 10:00}";
                const double dw = 0.0042, dh = 0.0060, dg = 0.0014;
                var pos = c + dir * (r + 0.023) + az * 0.004;
                var start = pos - ax * ((2.0 * dw + dg) * 0.5) - ay * (dh * 0.5);
                for (var i = 0; i < 2; i++)
                    AddDigit(start + ax * (i * (dw + dg)), ax, ay, az, dw, dh, digits[i], numberOn, cardOff);
            }
        }
    }

    /// <summary>Aiguilles vivantes : ergols, RCS, accélération et pression dynamique.</summary>
    private void DrawGauges(Vessel v)
    {
        // Un cadran par réservoir, du haut du vaisseau vers le bas (SM, S-IVB, S-II, S-IC).
        var tankParts = v.Parts.Where(p => p.Module<TankModule>() is not null)
            .OrderByDescending(p => p.Position.Y).ToList();
        double TankFraction(int i) => i < tankParts.Count && tankParts[i].Module<TankModule>() is { Capacity: > 0 } t
            ? t.Amount / t.Capacity : 0.0;
        double SegmentFraction()
        {
            var segment = v.ActiveEngines.Select(e => e.Part.Segment).DefaultIfEmpty(-1).First();
            if (segment < 0)
                return TankFraction(0);
            var amount = 0.0;
            var capacity = 0.0;
            foreach (var part in tankParts.Where(p => p.Segment == segment))
                if (part.Module<TankModule>() is { } tk)
                {
                    amount += tk.Amount;
                    capacity += tk.Capacity;
                }
            return capacity > 0.0 ? amount / capacity : 0.0;
        }
        var allTanks = v.Parts.SelectMany(p => p.Modules).OfType<TankModule>().ToList();
        var fuel = allTanks.Sum(t => t.Capacity) > 0.0 ? allTanks.Sum(t => t.Amount) / allTanks.Sum(t => t.Capacity) : 0.0;
        var rcsMods = v.Parts.SelectMany(p => p.Modules).OfType<RcsModule>().ToList();
        var rcs = rcsMods.Sum(r => r.Capacity) > 0.0 ? rcsMods.Sum(r => r.Amount) / rcsMods.Sum(r => r.Capacity) : 0.0;
        var g = v.ProperAcceleration.Length() / 9.80665;
        var q = v.DynamicPressure / 1000.0;
        double Value(GaugeKind kind) => kind switch
        {
            GaugeKind.Fuel => fuel,
            GaugeKind.Rcs => rcs,
            GaugeKind.G => g / 8.0,
            GaugeKind.Q => q / 60.0,
            GaugeKind.Tank0 => TankFraction(0),
            GaugeKind.Tank1 => TankFraction(1),
            GaugeKind.Tank2 => TankFraction(2),
            GaugeKind.Tank3 => TankFraction(3),
            _ => SegmentFraction(),
        };
        var p = _panelSectionPoint!;
        var red = MeshVertex.Rgba(0.78f, 0.13f, 0.09f);
        foreach (var (u, vv, w, h, kind) in _bars)
        {
            var (ax, ay, az) = _panelSectionAxes!(u);
            var f = Math.Clamp(Value(kind), 0.0, 1.0);
            var y = vv - h * 0.5 + h * (0.06 + 0.88 * f);
            Box(p(u, y, 0.036), (ax, ay, az), new DVec3(w * 0.50, 0.003, 0.002), red);
        }
        foreach (var (u, vv, r, kind) in _dials)
        {
            var (ax, ay, az) = _panelSectionAxes!(u);
            var f = Math.Clamp(Value(kind), 0.0, 1.0);
            var angle = (-135.0 + 270.0 * f) * Math.PI / 180.0;
            var (s, c) = Math.SinCos(angle);
            var dir = ax * s + ay * c;
            var perp = ax * c - ay * s;
            Box(p(u, vv, 0.037) + dir * (r * 0.35), (dir, perp, az), new DVec3(r * 0.7, 0.0015, 0.001), red);
        }
    }

    /// <summary>Écran EMS : carte défilante (vitesse × altitude) et relevés numériques.</summary>
    private void DrawEms(Vessel v)
    {
        var (ax, ay, az) = _panelSectionAxes!(-0.245);
        var on = MeshVertex.Rgba(0.25f, 1.0f, 0.40f, 0f);
        var off = MeshVertex.Rgba(0.02f, 0.06f, 0.03f, 0f);
        var speed = v.Velocity.Length();
        var alt = v.AltitudeM / 1000.0;

        // Trace : altitude en abscisse, vitesse en ordonnée.
        var u = -0.245 + (Math.Clamp(alt / 400.0, 0.0, 1.0) - 0.5) * 0.088;
        var vv = 0.338 + 0.011 + (Math.Clamp(speed / 8000.0, 0.0, 1.0) - 0.5) * 0.022;
        if (_emsTrail.Count > 0 && (Math.Abs(_emsTrail[^1].U - u) > 0.03 || Math.Abs(_emsTrail[^1].V - vv) > 0.03))
            _emsTrail.Clear();
        _emsTrail.Add((u, vv));
        if (_emsTrail.Count > 28)
            _emsTrail.RemoveAt(0);
        var p = _panelSectionPoint!;
        var map = p(-0.245, 0.338, 0.036);
        foreach (var (tu, tv) in _emsTrail)
            FlatQuad(map + ax * (tu + 0.245) + ay * (tv - 0.338),
                ax, ay, 0.0020, 0.0020, on);
        FlatQuad(map + ax * (u + 0.245) + ay * (vv - 0.338), ax, ay, 0.0040, 0.0040, on);

        // Relevés : vitesse (5 chiffres) puis altitude (5 chiffres).
        var s1 = $"{(int)Math.Clamp(speed, 0.0, 99999.0):00000}";
        var s2 = $"{(int)Math.Clamp(alt, 0.0, 99999.0):00000}";
        const double w = 0.0060, h = 0.0062, gap = 0.0028;
        for (var i = 0; i < 5; i++)
        {
            var x = -0.245 - 0.0225 + i * (w + gap);
            AddDigit(p(x, 0.326, 0.036), ax, ay, az, w, h, s1[i], on, off);
            AddDigit(p(x, 0.316, 0.036), ax, ay, az, w, h, s2[i], on, off);
        }
    }

    /// <summary>Minuterie de mission : heures, minutes, secondes (temps universel).</summary>
    private void DrawMissionTimer(Vessel v)
    {
        var (ax, ay, az) = _panelSectionAxes!(0.010);
        var on = MeshVertex.Rgba(0.25f, 1.0f, 0.40f, 0f);
        var off = MeshVertex.Rgba(0.02f, 0.06f, 0.03f, 0f);
        var t = (long)Math.Max(v.Ut, 0.0);
        var text = $"{t / 3600 % 100:00}{t / 60 % 60:00}{t % 60:00}";
        const double w = 0.0085, h = 0.015, gap = 0.0052;
        const double x0 = -0.041;
        for (var i = 0; i < text.Length; i++)
            AddDigit(_timerCenter + ax * (x0 + i * (w + gap)) + ay * (-h * 0.5) + az * 0.001,
                ax, ay, az, w, h, text[i], on, off);
    }

    /// <summary>Étiquette peinte : chaque pixel de la police 5 × 7 est une petite boîte.</summary>
    private void PanelText(double u, double v, double height, string text, uint color, double w = 0.029)
    {
        var p = _panelSectionPoint!;
        var axes = _panelSectionAxes!(u);
        var px = height / 7.0;
        var advance = px * 6.0;
        var width = text.Length * advance - px;
        var x0 = u - width * 0.5;
        for (var i = 0; i < text.Length; i++)
        {
            if (!Font5x7.TryGetValue(char.ToUpperInvariant(text[i]), out var rows))
                continue;
            for (var row = 0; row < 7; row++)
            {
                var line = rows[row];
                for (var col = 0; col < 5; col++)
                    if (line[col] == '#')
                        FlatQuad(p(x0 + i * advance + (col + 0.5) * px, v + (3 - row) * px, w),
                            axes.X, axes.Y, px * 0.92, px * 0.92, color);
            }
        }
    }

    /// <summary>Quadrilatère plat (4 sommets au lieu de 24 pour une boîte) : pixels d'étiquettes et segments.</summary>
    /// <summary>Tuile de la toile réservée à l'écran <paramref name="index"/> (pixels).</summary>
    public static (int X, int Y, int W, int H) ScreenTile(int index)
    {
        const int w = 420, h = 300, pad = 16;
        var columns = 4;
        var col = index % columns;
        var row = index / columns;
        return (pad + col * (w + pad), pad + row * (h + pad), w, h);
    }

    /// <summary>Quad texturé par la toile : u/v désignent un rectangle de la toile de la planche.</summary>
    private void FlatQuadUv(DVec3 center, DVec3 ax, DVec3 ay, double sx, double sy,
        float u0, float v0, float u1, float v1, uint color)
    {
        var hx = ax * (sx * 0.5);
        var hy = ay * (sy * 0.5);
        var n = ax.Cross(ay);
        n = n.LengthSquared() > 1e-18 ? n.Normalized() : ax;
        var start = _vertices.Count;
        _vertices.Add((center - hx - hy, n, u0, v1, color));
        _vertices.Add((center + hx - hy, n, u1, v1, color));
        _vertices.Add((center + hx + hy, n, u1, v0, color));
        _vertices.Add((center - hx + hy, n, u0, v0, color));
        _indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
    }

    private void FlatQuad(DVec3 center, DVec3 ax, DVec3 ay, double sx, double sy, uint color)
    {
        var hx = ax * (sx * 0.5);
        var hy = ay * (sy * 0.5);
        var n = ax.Cross(ay);
        n = n.LengthSquared() > 1e-18 ? n.Normalized() : ax;
        var start = _vertices.Count;
        _vertices.Add((center - hx - hy, n, -1f, -1f, color));
        _vertices.Add((center + hx - hy, n, -1f, -1f, color));
        _vertices.Add((center + hx + hy, n, -1f, -1f, color));
        _vertices.Add((center - hx + hy, n, -1f, -1f, color));
        _indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
    }

    /// <summary>Un chiffre à sept segments dans un repère donné (origine = coin bas-gauche).</summary>
    private void AddDigit(DVec3 origin, DVec3 ax, DVec3 ay, DVec3 az, double w, double h, char c, uint on, uint off)
    {
        var mask = c switch
        {
            '0' => 0b0111111, '1' => 0b0000110, '2' => 0b1011011, '3' => 0b1001111,
            '4' => 0b1100110, '5' => 0b1101101, '6' => 0b1111101, '7' => 0b0000111,
            '8' => 0b1111111, '9' => 0b1101111, _ => 0,
        };
        const double t = 0.0014;
        void Bar(double x, double y, double sx, double sy, bool lit) =>
            FlatQuad(origin + ax * (x + sx * 0.5) + ay * (y + sy * 0.5) + az * 0.001,
                ax, ay, sx, sy, lit ? on : off);
        Bar(t, h - t, w - 2 * t, t, (mask & 1) != 0);
        Bar(w - t, h * 0.5, t, h * 0.5, (mask & 2) != 0);
        Bar(w - t, 0.0, t, h * 0.5, (mask & 4) != 0);
        Bar(t, 0.0, w - 2 * t, t, (mask & 8) != 0);
        Bar(0.0, 0.0, t, h * 0.5, (mask & 16) != 0);
        Bar(0.0, h * 0.5, t, h * 0.5, (mask & 32) != 0);
        Bar(t, h * 0.5 - t * 0.5, w - 2 * t, t, (mask & 64) != 0);
    }

    /// <summary>Chiffres du DSKY, redessinés chaque frame sur l'afficheur 3D (7 segments).</summary>
    private void DrawDskyDigits()
    {
        var (ax, ay, az) = _dskyAxes;
        var on = MeshVertex.Rgba(0.35f, 1.0f, 0.5f, 0f);
        var off = MeshVertex.Rgba(0.015f, 0.045f, 0.025f, 0f);
        const double t = 0.0021; // épaisseur d'un segment
        const double w = 0.011, h = 0.017;
        var s = _dskyScaleDraw;
        var display = _dskyDisplay;

        void Bar(double x, double y, double sx, double sy, bool lit) =>
            FlatQuad(display + ax * ((x + sx * 0.5) * s) + ay * ((y + sy * 0.5) * s) + az * 0.002,
                ax, ay, sx * s, sy * s, lit ? on : off);

        void Digit(double x, double y, char c)
        {
            var mask = c switch
            {
                '0' => 0b0111111, '1' => 0b0000110, '2' => 0b1011011, '3' => 0b1001111,
                '4' => 0b1100110, '5' => 0b1101101, '6' => 0b1111101, '7' => 0b0000111,
                '8' => 0b1111111, '9' => 0b1101111, _ => 0,
            };
            Bar(x + t, y + h - t, w - 2 * t, t, (mask & 1) != 0);          // a
            Bar(x + w - t, y + h * 0.5, t, h * 0.5, (mask & 2) != 0);      // b
            Bar(x + w - t, y, t, h * 0.5, (mask & 4) != 0);                // c
            Bar(x + t, y, w - 2 * t, t, (mask & 8) != 0);                  // d
            Bar(x, y, t, h * 0.5, (mask & 16) != 0);                       // e
            Bar(x, y + h * 0.5, t, h * 0.5, (mask & 32) != 0);             // f
            Bar(x + t, y + h * 0.5 - t * 0.5, w - 2 * t, t, (mask & 64) != 0); // g
        }

        void Sign(double x, double y, char c)
        {
            Bar(x, y + h * 0.5 - 0.0008, 0.006, 0.0016, c is '+' or '-');
            if (c == '+')
                Bar(x + 0.0022, y + h * 0.5 - 0.0034, 0.0016, 0.0068, true);
        }

        void Pair(double x, double y, string text)
        {
            for (var i = 0; i < text.Length; i++)
                Digit(x + i * 0.0135, y, text[i]);
        }

        void Register(double x, double y, string text)
        {
            var cx = x;
            for (var i = 0; i < text.Length; i++)
            {
                if (i == 0 && (text[i] == '+' || text[i] == '-'))
                {
                    Sign(cx, y, text[i]);
                    cx += 0.0080;
                    continue;
                }
                Digit(cx, y, text[i]);
                cx += 0.0135;
            }
        }

        var d = DskyState;
        if (d is null)
        {
            // AGC absent : segments éteints, l'afficheur reste lisible comme du matériel.
            for (var i = 0; i < 2; i++)
            {
                Digit(0.040 + i * 0.0135, 0.082, ' ');
                Digit(0.002 + i * 0.0135, 0.058, ' ');
                Digit(0.047 + i * 0.0135, 0.058, ' ');
            }
            foreach (var y in new[] { 0.034, 0.010, -0.014 })
                Register(0.000, y, "      ");
            return;
        }

        Pair(0.040, 0.082, d.Prog);
        Pair(0.002, 0.058, d.Verb);
        Pair(0.047, 0.058, d.Noun);
        Register(0.000, 0.034, d.Register(0));
        Register(0.000, 0.010, d.Register(1));
        Register(0.000, -0.014, d.Register(2));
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
        if (CockpitDeck.IsPlayerDeck(c.Deck) && LoadDeck() is { } playerDeck && (playerDeck.Controls.Count > 0 || playerDeck.Shapes.Count > 0))
            BuildGenericConsole(playerDeck);   // cockpit perso aménagé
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

    /// <summary>
    /// Cabine de conduite de la locomotive (repère de la pièce : X droite, Y avant, Z haut), calée sur
    /// la caisse du modèle (PartModel.Locomotive) : plancher, parois et plafond clairs, pare-brise
    /// incliné en deux vitres, vitres de portes et custodes, pupitre en travers avec les écrans (la
    /// toile) devant le conducteur, manipulateur de traction à gauche, robinet de frein à droite,
    /// tachymètre et manomètres, interrupteurs côté aide, deux sièges, pare-soleil, porte vers le
    /// compartiment machines, extincteur, radio, plafonnier.
    /// </summary>
    private void BuildTrainCab()
    {
        var c = Config;
        Eye = c.Eye;
        var d = c.Look.Normalized();
        var z0 = -d;
        var x0 = c.Up.Cross(z0).Normalized();
        Look = (x0, z0.Cross(x0), z0);

        // Cotes de la caisse (comme le modèle extérieur).
        var (sx, sy, sz) = (Part.SizeX, Part.SizeY, Part.SizeZ);
        var deck = -sz * 0.5 + 0.42 * 2.0 + 0.25;
        var hw = sx * 0.48 - 0.06;          // face intérieure des parois
        var roof = sz * 0.5 - 0.3 - 0.08;   // plafond
        var front = sy * 0.5 - 0.1;
        var cab = front - 1.85;
        var sill = deck + 1.2;
        var head = roof - 0.2;
        double Shield(double z) => front + 0.02 - 0.4 * (z - sill) / (head - sill);

        var wall = Rgb(0.74, 0.75, 0.72);
        var trim = Rgb(0.32, 0.33, 0.35);
        var floorColor = Rgb(0.2, 0.21, 0.22);
        var desk = Rgb(0.24, 0.25, 0.27);
        var deskTop = Rgb(0.13, 0.14, 0.15);
        var cloth = Rgb(0.2, 0.32, 0.55);

        // Plancher (tôle striée), plafond, cloison arrière et sa porte vitrée.
        BoxAt(0.0, (cab + front) * 0.5, deck + 0.08, hw * 2.0, front - cab, 0.02, floorColor);
        for (var k = 0; k < 12; k++)
            BoxAt(0.0, cab + 0.1 + k * (front - cab - 0.2) / 11.0, deck + 0.095, hw * 2.0 - 0.1, 0.02, 0.005, trim);
        BoxAt(0.0, (cab + Shield(head)) * 0.5, roof, hw * 2.0, Shield(head) - cab, 0.02, wall);
        foreach (var s in new[] { -1.0, 1.0 })
            BoxAt(s * (hw * 0.5 + 0.25), cab, (deck + roof) * 0.5, hw - 0.5, 0.03, roof - deck, wall);
        BoxAt(0.0, cab, roof - 0.15, 0.5, 0.03, 0.3, wall);
        BoxAt(0.0, cab + 0.01, deck + 0.95, 0.5, 0.02, 1.7, trim);                 // porte du compartiment machines
        BoxAt(0.0, cab + 0.025, deck + 1.45, 0.3, 0.01, 0.35, Rgb(0.08, 0.09, 0.1));   // son hublot (sombre : machines)
        BoxAt(0.18, cab + 0.04, deck + 0.95, 0.04, 0.04, 0.15, Rgb(0.6, 0.6, 0.62));  // poignée

        // Parois latérales : sous les vitres, au-dessus, montants ; vitres de porte et de custode.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            var x = s * hw;
            BoxAt(x, (cab + front) * 0.5, (deck + sill) * 0.5, 0.03, front - cab, sill - deck, wall);
            BoxAt(x, (cab + Shield(head)) * 0.5, (head + roof) * 0.5, 0.03, Shield(head) - cab, roof - head, wall);
            BoxAt(x, cab + 0.08, (sill + head) * 0.5, 0.04, 0.16, head - sill, trim);
            BoxAt(x, cab + 1.05, (sill + head) * 0.5, 0.04, 0.12, head - sill, trim);
            Quad(new DVec3(x, Shield(head) - 0.1, head), new DVec3(x, Shield(head), head), new DVec3(x, Shield(sill), sill),
                new DVec3(x, Shield(sill) - 0.12, sill), trim);
            Quad(new DVec3(x, Shield(sill) - 0.12, sill), new DVec3(x, Shield(sill), sill), new DVec3(x, Shield(head), head),
                new DVec3(x, Shield(head) - 0.1, head), trim);
            var o = s * (hw + 0.03);
            _glass.Add((new DVec3(o, cab + 0.16, sill), new DVec3(o, cab + 0.99, sill), new DVec3(o, cab + 0.99, head), new DVec3(o, cab + 0.16, head)));
            _glass.Add((new DVec3(o, cab + 1.11, sill), new DVec3(o, Shield(sill) - 0.12, sill), new DVec3(o, Shield(head) - 0.1, head),
                new DVec3(o, cab + 1.11, head)));
            BoxAt(x - s * 0.03, cab + 0.6, sill - 0.02, 0.06, 0.8, 0.03, trim);         // appui de vitre
            BoxAt(x - s * 0.04, cab + 0.35, deck + 1.0, 0.03, 0.03, 0.5, Rgb(0.85, 0.7, 0.15)); // main montoire
        }

        // Pare-brise : deux vitres, montant central, traverses ; fronton et pare-soleil.
        foreach (var s in new[] { -1.0, 1.0 })
            _glass.Add((new DVec3(s * 0.04, Shield(sill), sill), new DVec3(s * hw, Shield(sill), sill),
                new DVec3(s * hw, Shield(head), head), new DVec3(s * 0.04, Shield(head), head)));
        Strip3(new DVec3(0.0, Shield(sill), sill), new DVec3(0.0, Shield(head), head), 0.07, trim);
        Strip3(new DVec3(-hw, Shield(sill) - 0.02, sill), new DVec3(hw, Shield(sill) - 0.02, sill), 0.06, trim);
        Strip3(new DVec3(-hw, Shield(head) - 0.02, head), new DVec3(hw, Shield(head) - 0.02, head), 0.06, trim);
        Quad(new DVec3(-hw, Shield(head), head), new DVec3(hw, Shield(head), head), new DVec3(hw, Shield(head), roof), new DVec3(-hw, Shield(head), roof), wall);
        Quad(new DVec3(-hw, Shield(head), roof), new DVec3(hw, Shield(head), roof), new DVec3(hw, Shield(head), head), new DVec3(-hw, Shield(head), head), wall);
        foreach (var s in new[] { -1.0, 1.0 })
            BoxAt(s * hw * 0.5, Shield(head) - 0.12, head - 0.08, hw * 0.8, 0.22, 0.01, Rgb(0.12, 0.13, 0.1));
        BoxAt(0.0, front + 0.02, (deck + sill) * 0.5, hw * 2.0, 0.03, sill - deck, wall);   // nez sous le pare-brise

        // Pupitre en travers : coffre, plateau, visière des écrans, repose-pieds, pédale de veille.
        var deskBack = front - 0.75;
        BoxAt(0.0, (deskBack + front) * 0.5, deck + 0.55, hw * 2.0, front - deskBack, 0.9, desk);
        BoxAt(0.0, (deskBack + front) * 0.5 - 0.03, deck + 1.02, hw * 2.0, front - deskBack + 0.06, 0.04, deskTop);
        BoxAt(Eye.X, deskBack - 0.01, deck + 0.45, 0.6, 0.02, 0.5, Rgb(0.08, 0.08, 0.09));   // logement des genoux
        BoxAt(Eye.X, deskBack + 0.1, deck + 0.18, 0.5, 0.25, 0.04, trim);                   // repose-pieds
        BoxAt(Eye.X + 0.15, deskBack - 0.05, deck + 0.12, 0.18, 0.22, 0.04, Rgb(0.6, 0.15, 0.1)); // pédale de veille

        // Écrans du conducteur (la toile) sur la visière inclinée.
        PanelScale = 0.4;
        PanelCenter = new DVec3(Eye.X, front - 0.38, deck + 1.1);
        var pz = new DVec3(0.0, -0.55, 1.0).Normalized();
        var py = (DVec3.UnitZ - pz * DVec3.UnitZ.Dot(pz)).Normalized();
        PanelAxes = (py.Cross(pz), py, pz);
        Box(PanelCenter - pz * 0.03, PanelAxes, new DVec3(PanelWidth * PanelScale + 0.08, PanelHeight * PanelScale + 0.06, 0.05), deskTop);
        PanelFace();
        if (CockpitDeck.IsPlayerDeck(c.Deck) && LoadDeck() is { } playerDeck && (playerDeck.Controls.Count > 0 || playerDeck.Shapes.Count > 0))
            BuildGenericConsole(playerDeck);

        // Instruments à aiguille côté aide : tachymètre et deux manomètres de frein, voyants.
        var dials = new DVec3(-Eye.X, front - 0.38, deck + 1.1);
        Box(dials - pz * 0.03, PanelAxes, new DVec3(0.62, 0.3, 0.05), deskTop);
        foreach (var (dx, r) in new[] { (-0.18, 0.11), (0.03, 0.07), (0.19, 0.07) })
        {
            var center = dials + PanelAxes.X * dx + pz * 0.005;
            Disc3(center, pz, r, Rgb(0.92, 0.92, 0.88));
            Disc3(center + pz * 0.002, pz, r * 0.12, Rgb(0.1, 0.1, 0.1));
            Strip3(center + pz * 0.004, center + pz * 0.004 + (PanelAxes.X * 0.6 + PanelAxes.Y * 0.8).Normalized() * r * 0.8, 0.006, Rgb(0.85, 0.15, 0.1));
        }
        for (var k = 0; k < 5; k++)
            Disc3(dials + PanelAxes.X * (-0.24 + k * 0.12) - PanelAxes.Y * 0.12 + pz * 0.005, pz, 0.015,
                k == 0 ? MeshVertex.Rgba(0.2f, 1f, 0.3f, 0f) : k == 3 ? MeshVertex.Rgba(1f, 0.6f, 0.1f, 0f) : Rgb(0.25, 0.25, 0.25));
        SwitchGrid(new DVec3(-Eye.X - 0.3, front - 0.62, deck + 1.045), DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ, 7, 3, 0.08);

        // Manipulateur de traction à gauche du conducteur (la poignée suit la commande), robinet de frein à droite.
        _consoleCenter = new DVec3(Eye.X - 0.36, deskBack + 0.22, deck + 1.06);
        var cz = (Eye - _consoleCenter).Normalized();
        var cy = (DVec3.UnitY - cz * DVec3.UnitY.Dot(cz)).Normalized();
        _consoleAxes = (cy.Cross(cz), cy, cz);
        Box(_consoleCenter, _consoleAxes, new DVec3(0.1, 0.3, 0.04), deskTop);
        var brake = new DVec3(Eye.X + 0.36, deskBack + 0.3, deck + 1.04);
        BoxAt(brake.X, brake.Y, brake.Z + 0.02, 0.1, 0.1, 0.04, trim);
        Strip3(brake + new DVec3(0.0, 0.0, 0.04), brake + new DVec3(-0.04, 0.1, 0.07), 0.018, Rgb(0.15, 0.15, 0.16));
        BoxAt(brake.X - 0.04, brake.Y + 0.11, brake.Z + 0.075, 0.035, 0.035, 0.03, Rgb(0.75, 0.12, 0.08));
        BoxAt(Eye.X + 0.24, deskBack + 0.42, deck + 1.05, 0.025, 0.025, 0.02, Rgb(0.9, 0.75, 0.1));   // avertisseur
        BoxAt(Eye.X - 0.26, deskBack + 0.42, deck + 1.055, 0.03, 0.03, 0.03, Rgb(0.8, 0.1, 0.08));    // arrêt d'urgence

        // Sièges : pied, assise, dossier, appui-tête, accoudoirs.
        foreach (var s in new[] { -1.0, 1.0 })
        {
            var seat = new DVec3(s * Math.Abs(Eye.X), Eye.Y - 0.05, deck + 0.55);
            BoxAt(seat.X, seat.Y, deck + 0.3, 0.1, 0.1, 0.42, trim);
            BoxAt(seat.X, seat.Y, deck + 0.5, 0.36, 0.36, 0.05, trim);
            BoxAt(seat.X, seat.Y, seat.Z, 0.5, 0.48, 0.1, cloth);
            BoxAt(seat.X, seat.Y - 0.27, seat.Z + 0.38, 0.5, 0.1, 0.72, cloth);
            BoxAt(seat.X, seat.Y - 0.29, seat.Z + 0.82, 0.3, 0.1, 0.18, Rgb(0.15, 0.24, 0.42));
            foreach (var a in new[] { -1.0, 1.0 })
                BoxAt(seat.X + a * 0.28, seat.Y - 0.02, seat.Z + 0.22, 0.05, 0.36, 0.04, trim);
        }

        // Extincteur, radio, plafonnier.
        BoxAt(hw - 0.15, cab + 0.12, deck + 0.4, 0.14, 0.14, 0.5, Rgb(0.8, 0.08, 0.06));
        BoxAt(-hw + 0.08, cab + 0.6, deck + 1.35, 0.08, 0.25, 0.18, Rgb(0.12, 0.12, 0.13));
        BoxAt(-hw + 0.13, cab + 0.6, deck + 1.32, 0.04, 0.06, 0.12, Rgb(0.2, 0.2, 0.22));
        Box(new DVec3(0.0, (cab + front) * 0.5 - 0.2, roof - 0.02), (DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ), new DVec3(0.6, 0.25, 0.02),
            MeshVertex.Rgba(1f, 0.92f, 0.78f, 0f));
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

    /// <summary>
    /// Équipiers assis aux autres places (le pilote, c'est la caméra) : la figure
    /// d'astronaute, au plus deux pour rester dans le budget de sommets du poste.
    /// </summary>
    private void AddCrewmates()
    {
        // Poste Apollo : cabine vide par défaut — un équipier assis à 0,6 m de
        // l'œil bouche les hublots latéraux. APOAPSIS_EQUIPAGE=1 les remet ;
        // =0 vide la cabine partout (captures de mise au point).
        var equipage = Environment.GetEnvironmentVariable("APOAPSIS_EQUIPAGE");
        if (equipage == "0" || (equipage is null && Config.Deck.StartsWith("apollo/", StringComparison.Ordinal)))
            return;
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
            PadLayers();
            var first = _vertices.Count;
            for (var k = 0; k < figure.Positions.Count; k++)
            {
                // Textures de la combinaison (sinon la figure est un bloc gris uni).
                var (u, v, layer) = figure.Tex[k];
                _vertices.Add((hips + rot.Rotate(figure.Positions[k]), rot.Rotate(figure.Normals[k]), u, v, figure.Colors[k] | 0xFF000000u));
                _layers.Add(layer);
            }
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
        if (AftStation && Config.Style == "navette")
        {
            // Debout au poste arrière, face à A8U et aux hublots qui donnent sur la soute.
            var d = AftLook.Normalized();
            z = -d;
            x = DVec3.UnitZ.Cross(z).Normalized();
            y = z.Cross(x);
            var turn = DQuat.FromAxisAngle(y, yaw) * DQuat.FromAxisAngle(x, pitch);
            position = origin + q.Rotate(AftEye);
            forward = q.Rotate(turn.Rotate(-z)).Normalized();
            up = q.Rotate(turn.Rotate(y)).Normalized();
            return;
        }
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

        // Instruments vivants : DSKY, voyants, boules FDAI et minuterie.
        if (_consoleBuilt)
        {
            DrawDskyDigits();
            DrawDskyLamps();
            DrawFdai(vessel);
            DrawGauges(vessel);
            DrawEms(vessel);
            DrawMissionTimer(vessel);
            DrawSwitches(vessel);
            DrawScreens(vessel);
        }
        // Poste modélisé : l'afficheur et les voyants du DSKY sont redessinés par-dessus
        // la lecture figée du modèle, et suivent l'AGC.
        if (_modelInstruments)
            DrawModeledDsky();
        if (_counterFaces.Count > 0)
            DrawCounters(InstrumentsPowered && Electric.Powered(vessel));
        DrawHighlight();
        var poweredNow = InstrumentsPowered && Electric.Powered(vessel);
        if (_lamps.Count > 0)
            DrawLamps(vessel, poweredNow);
        if (_talkbacks.Count > 0)
            DrawTalkbacks(vessel, poweredNow);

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
        var n = Math.Min(_vertices.Count, SceneView.MaxCockpitVertices);
        // Œil dans le repère de la pièce : les sommets relatifs à l'œil ne bougent plus
        // quand le vaisseau tourne (la caméra tourne avec lui), seulement si la tête
        // se déplace dans la cabine.
        var eye = q.Conjugate().Rotate(camPos - origin);
        // Pièces mobiles du poste modélisé : billes FDAI (attitude) et commandes (état).
        // Chaque sommet connaît sa pièce (index calculé une fois) : pas de recherche par sommet.
        var movers = new List<(DVec3 Center, DQuat Turn, DVec3 Shift)>();
        if (_modelFdaiBalls.Count > 0)
        {
            // Repère de la bille (celui du panneau, exporté en glTF Y-haut) : X à droite,
            // Y vers le haut du panneau, Z hors du panneau vers l'équipage ; la ligne de visée
            // est donc −Z. Texture : longitude depuis +Z (face à l'équipage) vers +X, latitude
            // selon Y. Comme une navball : lacet autour de la verticale, puis tangage autour de
            // l'horizontale, puis roulis autour de la ligne de visée (axes fixes).
            // Sans courant, la bille reste où elle était.
            var (heading, pitch, roll) = CrewAttitude(vessel);
            if (_frozenBalls.Length != _modelFdaiBalls.Count)
                _frozenBalls = [.. _modelFdaiBalls.Select(_ => DQuat.Identity)];
            for (var b = 0; b < _modelFdaiBalls.Count; b++)
            {
                var (_, _, center, ballAx, ballAy, ballAz) = _modelFdaiBalls[b];
                if (InstrumentsPowered)
                    _frozenBalls[b] = DQuat.FromAxisAngle(-ballAz, -roll) * DQuat.FromAxisAngle(ballAx, pitch)
                        * DQuat.FromAxisAngle(ballAy, -heading);
                movers.Add((center, _frozenBalls[b], DVec3.Zero));
            }
        }
        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
        if (_switchLit.Length != _modelSwitches.Count)
            _switchLit = new uint?[_modelSwitches.Count];
        var mercury = SwitchTableId == "mercury_ma6";
        var gemini = SwitchTableId == GeminiSwitchActions.Table;
        for (var j = 0; j < _modelSwitches.Count; j++)
        {
            var sw = _modelSwitches[j];
            if (sw.Kind == "button" && sw.State == 1 && now > sw.PressedUntil)
                sw.State = 0;
            movers.Add(SwitchPose(sw));
            _switchLit[j] = sw.Kind != "button" ? null
                : mercury ? MercuryLamp(sw.Name, vessel)
                : gemini ? GeminiSwitchActions.Lamp(sw.Name, vessel) : null;
        }
        // Instruments : aiguilles autour de la ligne de visée (−Z du nœud) depuis leur pose
        // exportée, aiguilles d'horloge, globe tourné vers le point survolé.
        var instrumentsOn = InstrumentsPowered && Electric.Powered(vessel);
        foreach (var g in _modelGauges)
        {
            var dot = g.Name.LastIndexOf('.');
            var kind = g.Name[(dot + 1)..];
            var gauge = g.Name.IndexOf('.') < dot ? g.Name[(g.Name.IndexOf('.') + 1)..dot] : "";
            var sight = -g.AxisZ;
            DQuat turn;
            switch (kind)
            {
                case "Needle" or "Needle2":
                    var rest = kind == "Needle" ? 0.3 : -0.3;
                    turn = DQuat.FromAxisAngle(sight, MercuryNeedle(gauge, kind == "Needle2", vessel, instrumentsOn) - rest);
                    break;
                // Gemini : aiguilles de l'OBC selon FDI SOURCE et FDI MODE du panneau, déviations
                // −1..1 « fly-to » (tangage + = aiguille vers le haut, lacet + = à droite,
                // roulis + = pointe à droite).
                case "NeedleRoll" or "NeedlePitch" or "NeedleYaw" when gemini && Obc is { } obc:
                {
                    var panel = g.Name[..g.Name.IndexOf('.')];
                    var (roll, pitch, yaw) = obc.Needles(vessel, TargetVessel, SwitchState(panel + ".FDI_SOURCE"),
                        SwitchState(panel + ".FDI_MODE"));
                    var deflection = kind switch { "NeedleRoll" => -roll, "NeedlePitch" => pitch, _ => yaw };
                    turn = DQuat.FromAxisAngle(sight, instrumentsOn ? deflection * 0.45 : 0.0);
                    break;
                }
                case "NeedleRoll" or "NeedlePitch" or "NeedleYaw":
                {
                    var (heading, pitch, roll) = CrewAttitude(vessel);
                    var a = kind switch
                    {
                        "NeedleRoll" => Math.Clamp(roll, -1.6, 1.6),
                        "NeedlePitch" => Math.Clamp(pitch, -1.4, 1.4),
                        _ => Math.Clamp(Math.IEEERemainder(heading - Math.PI / 2, 2 * Math.PI), -1.2, 1.2),
                    };
                    turn = DQuat.FromAxisAngle(sight, instrumentsOn ? a : 0.0);
                    break;
                }
                case "HandHour" or "HandMin" or "HandSec":
                {
                    var t = vessel.Ut;
                    var (rest2, angle) = kind switch
                    {
                        "HandHour" => (1.0, t / 43200.0 * 2 * Math.PI),
                        "HandMin" => (2.4, t / 3600.0 * 2 * Math.PI),
                        _ => (4.0, Math.Floor(t) / 60.0 * 2 * Math.PI),
                    };
                    turn = DQuat.FromAxisAngle(sight, angle - rest2);
                    break;
                }
                case "Stick":
                {
                    // Manche 3 axes : tangage (avant/arrière, autour de X), roulis (gauche/droite,
                    // autour de l'axe avant-arrière Z), lacet (rotation du manche autour de son fût Y).
                    var c = vessel.UserControl;
                    const double tilt = 0.30, twist = 0.40;
                    turn = DQuat.FromAxisAngle(g.AxisX, -c.X * tilt) * DQuat.FromAxisAngle(g.AxisZ, c.Y * tilt)
                        * DQuat.FromAxisAngle(g.AxisY, -c.Z * twist);
                    break;
                }
                default:                                            // globe
                {
                    var frame = BodyFrame.At(vessel.RefBody, vessel.Ut).ToBody(vessel.Position);
                    var d = frame.LengthSquared() > 1.0 ? frame.Normalized() : DVec3.UnitX;
                    var lon = Math.Atan2(-d.Z, d.X);
                    var lat = Math.Asin(Math.Clamp(d.Y, -1.0, 1.0));
                    // Sphère du globe : u = 0,5 + θ/2π (mesuré sous Blender) et texture Blue Marble
                    // u = (L + 180)/360, donc la longitude L est à l'angle θ = L autour du pôle (Y du
                    // nœud) ; face à l'équipage : θ = −90°.
                    turn = DQuat.FromAxisAngle(g.AxisX, lat) * DQuat.FromAxisAngle(g.AxisY, -Math.PI / 2 - lon);
                    break;
                }
            }
            movers.Add((g.Pivot, turn, DVec3.Zero));
        }
        if (_moverOf.Length != _vertices.Count)
        {
            _moverOf = new int[_vertices.Count];
            Array.Fill(_moverOf, -1);
            for (var b = 0; b < _modelFdaiBalls.Count; b++)
                for (var k = _modelFdaiBalls[b].First; k < _modelFdaiBalls[b].First + _modelFdaiBalls[b].Count && k < _moverOf.Length; k++)
                    _moverOf[k] = b;
            for (var j = 0; j < _modelSwitches.Count; j++)
                for (var k = _modelSwitches[j].First; k < _modelSwitches[j].First + _modelSwitches[j].Count && k < _moverOf.Length; k++)
                    _moverOf[k] = _modelFdaiBalls.Count + j;
            for (var j = 0; j < _modelGauges.Count; j++)
                for (var k = _modelGauges[j].First; k < _modelGauges[j].First + _modelGauges[j].Count && k < _moverOf.Length; k++)
                    _moverOf[k] = _modelFdaiBalls.Count + _modelSwitches.Count + j;
        }
        var hotMover = ModelSwitchHot >= 0 ? _modelFdaiBalls.Count + ModelSwitchHot : -1;
        var hotColor = MeshVertex.Rgba(1.0f, 0.55f, 0.2f);

        void Put(int i)
        {
            var (p, normal, u, v, color) = _vertices[i];
            if (_moverOf[i] is var mover and >= 0)
            {
                var (center, turn, shift) = movers[mover];
                p = center + turn.Rotate(p - center) + shift;
                normal = turn.Rotate(normal);
                if (mover == hotMover)
                    color = hotColor;
                else if (mover - _modelFdaiBalls.Count is var si && si >= 0 && si < _switchLit.Length && _switchLit[si] is { } lit)
                    color = lit;
            }
            var w = p - eye;
            scene.CockpitVertices[i] = new CockpitVertex
            {
                X = (float)w.X, Y = (float)w.Y, Z = (float)w.Z,
                Nx = (float)normal.X, Ny = (float)normal.Y, Nz = (float)normal.Z,
                U = u, V = v,
                Color = color,
                Layer = i < _layers.Count ? _layers[i] : -1f,
            };
        }

        var full = !_cacheReady || _cacheCount != n || (_cacheEye - eye).LengthSquared() > 1e-10;
        if (full)
        {
            for (var i = 0; i < n; i++)
                Put(i);
            _cacheEye = eye;
            _cacheCount = n;
            _cacheReady = true;
        }
        else
        {
            // Partie dynamique (manette, DSKY, voyants) puis pièces mobiles du modèle.
            for (var i = Math.Min(_staticVertexCount, n); i < n; i++)
                Put(i);
            void Range(int first, int count)
            {
                for (var k = Math.Max(first, 0); k < first + count && k < n; k++)
                    Put(k);
            }
            foreach (var (first, count, _, _, _, _) in _modelFdaiBalls)
                Range(first, count);
            foreach (var sw in _modelSwitches)
                Range(sw.First, sw.Count);
            foreach (var g in _modelGauges)
                Range(g.First, g.Count);
        }

        scene.CockpitVertexCount = n;
        scene.CockpitSpinW = (float)q.W;
        scene.CockpitSpinX = (float)q.X;
        scene.CockpitSpinY = (float)q.Y;
        scene.CockpitSpinZ = (float)q.Z;
        scene.CockpitLocal = true;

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

    /// <summary>Interrupteur 3D visé par un rayon (−1 hors planche).</summary>
    public int SwitchAt(Vessel vessel, DVec3 vesselAbs, DVec3 rayOrigin, DVec3 rayDirection)
    {
        if (!_consoleBuilt)
            return -1;
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        for (var i = 0; i < _switches.Count; i++)
        {
            var sw = _switches[i];
            var center = origin + q.Rotate(_panelSectionPoint!(sw.U, sw.V, 0.033));
            var t = (center - rayOrigin).Dot(rayDirection);
            if (t <= 0.0)
                continue;
            if ((rayOrigin + rayDirection * t - center).Length() < 0.020)
                return i;
        }
        return -1;
    }

    /// <summary>Pose d'une commande : pivot, rotation et décalage depuis la pose du modèle.</summary>
    private static (DVec3 Center, DQuat Turn, DVec3 Shift) SwitchPose(ModelSwitch sw) => sw.Kind switch
    {
        // Modèle exporté levier en haut (état 1) : on tourne de l'écart autour de son axe X.
        // (Levier à rappel au centre : exporté au milieu, état 0.)
        "lever" => (sw.Pivot, DQuat.FromAxisAngle(sw.AxisX, -LeverStep * (sw.State - (sw.Spec.Center ? 0 : 1))), DVec3.Zero),
        // Sélecteur rotatif : exporté pointé vers le haut, tourné à l'angle de son cran (sens
        // horaire vu de l'équipage, autour de la ligne de visée −Z comme les aiguilles).
        "rotary" => (sw.Pivot, DQuat.FromAxisAngle(-sw.AxisZ, RotaryAngle(sw)), DVec3.Zero),
        // Cache : charnière en haut, il se relève vers l'équipage.
        "cover" => (sw.Pivot, DQuat.FromAxisAngle(sw.AxisX, sw.State == 1 ? CoverOpen : 0.0), DVec3.Zero),
        // Poignée en T : tirée vers l'équipage (+Z du nœud, hors du panneau).
        "handle" => (sw.Pivot, DQuat.Identity, sw.State == 1 ? sw.AxisZ * 0.022 : DVec3.Zero),
        // Glissière : un cran = Travel le long de X, depuis la position de départ du modèle.
        "slide" => (sw.Pivot, DQuat.Identity, sw.AxisX * ((sw.State - sw.Spec.Initial) * sw.Spec.Travel)),
        // Bouton : enfoncé dans le panneau (−Z du nœud).
        _ => (sw.Pivot, DQuat.Identity, sw.State == 1 ? -sw.AxisZ * 0.002 : DVec3.Zero),
    };

    /// <summary>Angle du cran d'un sélecteur rotatif (rad, horaire depuis le haut) : celui de
    /// la table, sinon 40° par cran (cadran « selector ») autour du haut.</summary>
    private static double RotaryAngle(ModelSwitch sw) =>
        (sw.Spec.Angles is { } a && sw.State >= 0 && sw.State < a.Count ? a[sw.State]
            : 40.0 * (sw.State - (sw.Spec.Positions - 1) / 2.0)) * Math.PI / 180.0;

    /// <summary>Ouverture d'un cache (rad autour de son axe X).</summary>
    private const double CoverOpen = -1.75;

    /// <summary>Commande visée par un rayon (la plus proche le long du rayon) et moitié visée
    /// (haute ou basse, pour monter ou descendre un levier à trois positions).</summary>
    public (int Index, bool Upper)? ModelSwitchAt(Vessel vessel, DVec3 vesselAbs, DVec3 rayOrigin, DVec3 rayDirection)
    {
        if (_modelSwitches.Count == 0)
            return null;
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var localOrigin = q.RotateInverse(rayOrigin - origin);
        var localDir = q.RotateInverse(rayDirection);
        (int Index, bool Upper)? best = null;
        var bestT = double.MaxValue;
        for (var i = 0; i < _modelSwitches.Count; i++)
        {
            var sw = _modelSwitches[i];
            var (center, turn, shift) = SwitchPose(sw);
            var c = center + turn.Rotate(sw.Center - center) + shift;
            var t = (c - localOrigin).Dot(localDir);
            if (t <= 0.0 || t >= bestT || (localOrigin + localDir * t - c).Length() > sw.Radius)
                continue;
            // Haut du panneau : axe Y du levier (glTF Y-haut) ramené de son inclinaison de
            // la pose du modèle (état 1, levier en haut).
            var up = sw.Spec.Center ? sw.AxisY : DQuat.FromAxisAngle(sw.AxisX, LeverStep).Rotate(sw.AxisY);
            bestT = t;
            var hitOff = localOrigin + localDir * t - c;
            // glissière : moitié droite (+X) = un cran vers la droite ; sélecteur : un cran horaire
            best = (i, sw.Kind is "slide" or "rotary" ? hitOff.Dot(sw.AxisX) > 0.0 : (localOrigin + localDir * t - sw.Pivot).Dot(up) > 0.0);
        }
        return best;
    }

    /// <summary>
    /// Actionne une commande : levier à deux positions basculé, à trois positions monté ou
    /// descendu d'un cran selon la moitié visée ; cache ouvert ou fermé (en se fermant, il
    /// remet son levier sur OFF) ; bouton enfoncé un instant. Rend les commandes changées
    /// (nom, état ; un cache est nommé « &lt;nom&gt;.Cover »).
    /// </summary>
    public List<(string Name, int State)> PressModelSwitch(int index, bool upper)
    {
        var changed = new List<(string, int)>();
        if (index < 0 || index >= _modelSwitches.Count)
            return changed;
        var sw = _modelSwitches[index];
        switch (sw.Kind)
        {
            case "lever":
                sw.State = sw.Spec.Positions >= 3
                    ? Math.Clamp(sw.State + (upper ? 1 : -1), -1, 1)
                    : sw.State == 1 ? -1 : 1;
                break;
            case "handle":
                sw.State = sw.State == 1 ? 0 : 1;          // tirée / repoussée
                break;
            case "slide" or "rotary":
                sw.State = Math.Clamp(sw.State + (upper ? 1 : -1), 0, Math.Max(sw.Spec.Positions - 1, 0));
                break;
            case "cover":
                sw.State = sw.State == 1 ? 0 : 1;
                if (sw.State == 0 && _modelSwitches.FirstOrDefault(o => o.Kind == "lever" && o.Name == sw.Name) is { State: not -1 } guarded)
                {
                    guarded.State = -1;
                    changed.Add((guarded.Name, -1));
                }
                break;
            default:
                sw.State = 1;
                sw.PressedUntil = global::System.Diagnostics.Stopwatch.GetTimestamp() + global::System.Diagnostics.Stopwatch.Frequency / 4;
                break;
        }
        changed.Insert(0, (sw.Name + (sw.Kind == "cover" ? ".Cover" : ""), sw.State));
        SaveSwitchState();
        return changed;
    }

    /// <summary>État du levier (ou du bouton) <paramref name="name"/>, 0 s'il n'existe pas.</summary>
    public int SwitchState(string name) =>
        _modelSwitches.FirstOrDefault(s => s.Name == name && s.Kind != "cover")?.State ?? 0;

    /// <summary>État du cache de la commande <paramref name="name"/> (1 ouvert, 0 fermé).</summary>
    public int CoverState(string name) => _modelSwitches.FirstOrDefault(s => s.Name == name && s.Kind == "cover")?.State ?? 0;

    /// <summary>Procédure : commande (et cache) ou touche DSKY à mettre en évidence.</summary>
    public string? HighlightSwitch { get; set; }
    public bool HighlightCover { get; set; }
    public DskyKey? HighlightKey { get; set; }

    /// <summary>Cadre lumineux pulsé autour de la commande ou de la touche désignée par la procédure.</summary>
    private void DrawHighlight()
    {
        DVec3 center, ax, ay, az;
        double r;
        if (HighlightSwitch is { } name && _modelSwitches.FirstOrDefault(s => s.Name == name && (s.Kind == "cover") == HighlightCover) is { } sw)
            (center, ax, ay, az, r) = (sw.Center, sw.AxisX, sw.AxisY, sw.AxisZ, Math.Max(sw.Radius * 1.8, 0.014));
        else if (HighlightKey is { } key && _modelDskyKeys.FirstOrDefault(k => k.Key == key) is { Radius: > 0 } dk)
            (center, ax, ay, az, r) = (dk.Center, _dskyAxes.X, _dskyAxes.Y, _dskyAxes.Z, dk.Radius * 1.3);
        else
            return;
        var pulse = 0.55 + 0.45 * Math.Sin(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency * 8.0);
        var color = MeshVertex.Rgba(1f, (float)(0.75 * pulse + 0.2), 0.1f, 0f);
        var c = center + az * 0.008;
        var t = r * 0.12;
        FlatQuad(c + ay * r, ax, ay, 2 * r + t, t, color);
        FlatQuad(c - ay * r, ax, ay, 2 * r + t, t, color);
        FlatQuad(c + ax * r, ax, ay, t, 2 * r, color);
        FlatQuad(c - ax * r, ax, ay, t, 2 * r, color);
    }

    /// <summary>Le poste a une commande de ce nom (levier, bouton, poignée, glissière).</summary>
    public bool HasSwitch(string name) => _modelSwitches.Any(s => s.Name == name && s.Kind != "cover");

    /// <summary>Place un levier sans action (l'état du vaisseau a changé ailleurs : clavier, AGC).</summary>
    public void SetSwitchState(string name, int state)
    {
        if (_modelSwitches.FirstOrDefault(s => s.Name == name && s.Kind is "lever" or "rotary") is { } sw)
            sw.State = sw.Kind == "rotary" ? Math.Clamp(state, 0, sw.Spec.Positions - 1) : Math.Clamp(state, -1, 1);
    }

    /// <summary>Le poste modélisé porte des instruments vivants (DSKY, billes FDAI).</summary>
    public bool HasModeledInstruments => _modelInstruments;

    /// <summary>Touches du DSKY du poste modélisé, centres en repère racine (tests, survol).</summary>
    public IReadOnlyList<(DskyKey Key, DVec3 Center)> ModeledDskyKeys(Vessel vessel, DVec3 vesselAbs)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        return _modelDskyKeys.Select(k => (k.Key, origin + q.Rotate(k.Center))).ToList();
    }

    /// <summary>La planche a-t-elle des écrans (toile de planche utilisée) ?</summary>
    public bool HasScreens => _screens.Count > 0;

    /// <summary>Écrans de la planche, dans l'ordre des tuiles de la toile.</summary>
    public IReadOnlyList<CockpitControl> Screens => _screens;

    /// <summary>Nombre d'interrupteurs de la planche.</summary>
    public int SwitchCount => _switches.Count;

    /// <summary>Centre monde d'un interrupteur (repère racine), pour les tests et le survol.</summary>
    public DVec3 SwitchWorldCenter(Vessel vessel, DVec3 vesselAbs, int index)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var sw = _switches[index];
        return origin + q.Rotate(_panelSectionPoint!(sw.U, sw.V, 0.040));
    }

    /// <summary>Action d'un interrupteur (<c>none</c> = simple bascule visuelle).</summary>
    public string ActionAt(int index) =>
        index >= 0 && index < _switches.Count ? _switches[index].Action : "none";

    /// <summary>Paramètre numérique de l'action (page de MFD, par exemple).</summary>
    public double ParamAt(int index) =>
        index >= 0 && index < _switches.Count ? _switches[index].Param : 0.0;

    /// <summary>Argument texte de l'action (page, cible…).</summary>
    public string ArgAt(int index) =>
        index >= 0 && index < _switches.Count ? _switches[index].Arg : string.Empty;

    /// <summary>Bascule un interrupteur sans action de jeu (état local, purement visuel).</summary>
    public void PressSwitch(int index)
    {
        if (index < 0 || index >= _switches.Count || _switches[index].Action != "none")
            return;
        _switchLocal[index] = !(_switchLocal.TryGetValue(index, out var on) && on);
        SaveSwitchState();
    }

    /// <summary>Fichier d'état des interrupteurs locaux de cette pièce (positions gardées
    /// d'une partie à l'autre).</summary>
    public static string SwitchStatePath(string partId) =>
        Path.Combine(DataPaths.UserData, "apoapsis", "cockpit", partId + ".json");

    /// <summary>Indices des interrupteurs locaux basculés (état sauvegardable).</summary>
    public IReadOnlyList<int> PressedSwitches =>
        _switchLocal.Where(pair => pair.Value).Select(pair => pair.Key).OrderBy(i => i).ToList();

    /// <summary>Applique un état d'interrupteurs locaux (chargement d'une partie).</summary>
    public void SetPressedSwitches(IEnumerable<int> indices)
    {
        _switchLocal.Clear();
        foreach (var index in indices)
            if (index >= 0 && index < _switches.Count)
                _switchLocal[index] = true;
    }

    private void LoadSwitchState()
    {
        try
        {
            var path = SwitchStatePath(Part.Id);
            if (!File.Exists(path))
                return;
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path));
            if (node?["basculees"] is not System.Text.Json.Nodes.JsonArray list)
                list = [];
            foreach (var item in list)
                if (item is not null && (int?)item is { } index && index >= 0 && index < _switches.Count)
                    _switchLocal[index] = true;
            if (node?["modele"] is System.Text.Json.Nodes.JsonObject states)
                foreach (var sw in _modelSwitches)
                    if (sw.Kind != "button" && !sw.Spec.Center && (int?)states[sw.Name + "." + sw.Kind] is { } state)
                        sw.State = state;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[apoapsis] état des interrupteurs illisible : {ex.Message}");
        }
    }

    private void SaveSwitchState()
    {
        try
        {
            var path = SwitchStatePath(Part.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var list = new System.Text.Json.Nodes.JsonArray();
            foreach (var (index, on) in _switchLocal)
                if (on)
                    list.Add(index);
            var states = new System.Text.Json.Nodes.JsonObject();
            foreach (var sw in _modelSwitches)
                if (sw.Kind != "button")
                    states[sw.Name + "." + sw.Kind] = sw.State;
            var root = new System.Text.Json.Nodes.JsonObject { ["basculees"] = list, ["modele"] = states };
            File.WriteAllText(path, root.ToJsonString() + "\n");
        }
        catch (IOException ex)
        {
            Console.WriteLine($"[apoapsis] état des interrupteurs non enregistré : {ex.Message}");
        }
    }

    /// <summary>Centre du clavier DSKY (repère de la pièce).</summary>
    public DVec3 DskyKeypadCenter => _dskyCenter;

    /// <summary>Touche du DSKY 3D visée par un rayon (null hors du clavier).</summary>
    public DskyKey? DskyKeyAt(Vessel vessel, DVec3 vesselAbs, DVec3 rayOrigin, DVec3 rayDirection)
    {
        if (!_apolloConsole && !_modelInstruments)
            return null;
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        // Poste modélisé : chaque touche est une pastille repérée par son nœud.
        if (_modelInstruments)
        {
            DskyKey? best = null;
            var nearest = double.MaxValue;
            foreach (var (key, anchor, radius) in _modelDskyKeys)
            {
                var c = origin + q.Rotate(anchor);
                var depth = (c - rayOrigin).Dot(rayDirection);
                if (depth <= 0.0 || depth > 2.0 || depth >= nearest)
                    continue;
                if ((rayOrigin + rayDirection * depth - c).Length() < radius)
                    (best, nearest) = (key, depth);
            }
            return best;
        }
        var (ax, ay, az) = _dskyAxes;
        var nx = q.Rotate(ax);
        var ny = q.Rotate(ay);
        var nz = q.Rotate(az);
        var center = origin + q.Rotate(_dskyCenter);

        var denom = rayDirection.Dot(nz);
        if (Math.Abs(denom) < 1e-9)
            return null;
        var t = (center - rayOrigin).Dot(nz) / denom;
        if (t <= 0.0 || t > 2.0)
            return null;

        var hit = rayOrigin + rayDirection * t - center;
        var x = hit.Dot(nx);
        var y = hit.Dot(ny);
        var col = (int)Math.Round(x / _dskyKeyPitchX) + 3;
        var row = 1 - (int)Math.Round(y / _dskyKeyPitchY);
        if (row is < 0 or > 2 || col is < 0 or > 6)
            return null;
        var cx = (col - 3) * _dskyKeyPitchX;
        var cy = (1 - row) * _dskyKeyPitchY;
        if (Math.Abs(x - cx) > 0.0095 * _dskyScaleDraw || Math.Abs(y - cy) > 0.0065 * _dskyScaleDraw)
            return null;
        return DskyLayout[row, col];
    }
}
