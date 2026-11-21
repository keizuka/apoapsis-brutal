using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>Autre joueur dans la salle : nom, position (pieds), cap, poste où il est assis (null : debout).</summary>
public sealed record RoomWalker(string Name, DVec3 Position, double Yaw, string? Seat);

/// <summary>Pupitre de la salle de contrôle : poste (FIDO, CAPCOM…), centre au sol, rangée.</summary>
public sealed record MissionDesk(string Role, string Title, DVec3 Center, int Row);

/// <summary>
/// Salle de contrôle de mission, d'après la MOCR de Houston (bâtiment 30, Apollo) : quatre
/// rangées de pupitres en gradins face au mur des écrans — la « tranchée » (BOOSTER, RETRO,
/// FIDO, GUIDO), puis SURGEON, CAPCOM, EECOM, GNC, TELMU, CONTROL, puis INCO, O&amp;P, AFLIGHT,
/// FLIGHT, FAO, NETWORK, et la direction au fond. Au mur avant : carte du monde avec la
/// trace au sol du véhicule suivi et les stations, orbite à gauche, horloges à droite.
///
/// Repère : mètres, Y vers le haut, +Z vers les écrans, origine au sol de la tranchée.
/// Les dimensions sont ESTIMÉES (photos) : 20 m de large, 20 m de profondeur, 7,5 m sous plafond.
/// </summary>
public sealed class MissionControlScene
{
    public const double HalfX = 10.0, Front = 10.0, Back = -9.0, Height = 7.5;
    public const double DeskWidth = 2.6, DeskDepth = 0.9;

    /// <summary>Rangées : (centre Z des pupitres, hauteur du gradin).</summary>
    public static readonly (double Z, double Floor)[] Rows = [(6.2, 0.0), (3.2, 0.45), (0.2, 0.9), (-2.8, 1.35)];

    public static readonly MissionDesk[] Desks = BuildDesks();

    private static MissionDesk[] BuildDesks()
    {
        var list = new List<MissionDesk>();
        void Row(int row, params (string Role, string Title)[] desks)
        {
            var (z, floor) = Rows[row];
            var x0 = -(desks.Length - 1) * DeskWidth * 0.5;
            for (var i = 0; i < desks.Length; i++)
                list.Add(new MissionDesk(desks[i].Role, desks[i].Title, new DVec3(x0 + i * DeskWidth, floor, z), row));
        }
        Row(0, ("BOOSTER", "Propulsion du lanceur"), ("RETRO", "Retour et rentrée"), ("FIDO", "Dynamique de vol"), ("GUIDO", "Guidage"));
        Row(1, ("SURGEON", "Médecin de vol"), ("CAPCOM", "Communication avec l'équipage"), ("EECOM", "Systèmes électriques et vie"),
            ("GNC", "Navigation et pilotage"), ("TELMU", "Module lunaire"), ("CONTROL", "Contrôle du LM"));
        Row(2, ("INCO", "Instruments et communications"), ("O&P", "Opérations et procédures"), ("AFLIGHT", "Directeur adjoint"),
            ("FLIGHT", "Directeur de vol"), ("FAO", "Plan de vol"), ("NETWORK", "Réseau des stations"));
        Row(3, ("PAO", "Relations publiques"), ("MOD", "Direction des opérations"));
        return [.. list];
    }

    /// <summary>Hauteur du sol à la profondeur <paramref name="z"/> (marches de 45 cm entre les gradins).</summary>
    public static double FloorAt(double z)
    {
        // Chaque gradin commence 1,5 m derrière la ligne de ses pupitres ; marche franche.
        var floor = 0.0;
        for (var r = 1; r < Rows.Length; r++)
            if (z < Rows[r - 1].Z - 1.5)
                floor = Rows[r].Floor;
        return floor;
    }

    /// <summary>Déplacement (x, z) bloqué par les murs et les pupitres (rayon du marcheur 0,3 m).</summary>
    // Entrée : porte au fond de la salle (côté +X), couloir, hall avec la table de briefing.
    public const double DoorX0 = 6.6, DoorX1 = 8.6, CorridorEnd = -16.0, HallX0 = -4.0, HallEnd = -26.0;
    public const double TableX0 = -2.5, TableX1 = 3.5, TableZ0 = -22.2, TableZ1 = -19.8;

    /// <summary>Où l'on entre : dans le hall, face au couloir.</summary>
    public static readonly DVec3 Entrance = new(7.6, 0.0, -24.6);

    /// <summary>Zones où l'on peut se tenir (déjà réduites du rayon du marcheur) : salle, couloir, hall.</summary>
    private static readonly (double X0, double X1, double Z0, double Z1)[] Walkable =
    [
        (-HalfX + 0.3, HalfX - 0.3, Back + 0.3, Front - 1.0),
        (DoorX0 + 0.3, DoorX1 - 0.3, CorridorEnd - 0.4, Back + 0.5),
        (HallX0 + 0.3, HalfX - 0.3, HallEnd + 0.3, CorridorEnd - 0.3),
    ];

    public static bool Blocked(double x, double z)
    {
        const double r = 0.3;
        if (!Walkable.Any(w => x >= w.X0 && x <= w.X1 && z >= w.Z0 && z <= w.Z1))
            return true;
        if (x > TableX0 - r - 0.3 && x < TableX1 + r + 0.3 && z > TableZ0 - r && z < TableZ1 + r)
            return true;
        foreach (var d in Desks)
            if (Math.Abs(x - d.Center.X) < DeskWidth * 0.5 + r - 0.05 && Math.Abs(z - d.Center.Z) < DeskDepth * 0.5 + r)
                return true;
        return false;
    }

    /// <summary>Pupitre devant lequel se tient le marcheur (à moins de 1,6 m, regard vers lui), ou null.</summary>
    public static MissionDesk? DeskInFront(DVec3 eye, DVec3 forward) => DeskInFront(Desks, eye, forward);

    private static MissionDesk? DeskInFront(IEnumerable<MissionDesk> desks, DVec3 eye, DVec3 forward)
    {
        MissionDesk? best = null;
        var bestScore = double.MaxValue;
        foreach (var d in desks)
        {
            var top = d.Center + new DVec3(0.0, 1.0, 0.0);
            var to = top - eye;
            var flat = new DVec3(to.X, 0.0, to.Z);
            if (flat.Length() > 1.9 || to.Normalized().Dot(forward) < 0.6 || Math.Abs(to.Y) > 1.6)
                continue;
            if (flat.Length() < bestScore)
                (best, bestScore) = (d, flat.Length());
        }
        return best;
    }

    /// <summary>
    /// Disposition d'une salle : pupitres, écrans du mur avant (x0, x1, y0, y1), plan de leurs
    /// lignes (z), hauteur du bandeau d'alarme ; <see cref="Building"/> : salle d'origine avec son
    /// couloir et son hall (enseignes, écran de briefing).
    /// </summary>
    public sealed record Layout(MissionDesk[] Desks, (double X0, double X1, double Y0, double Y1) Left,
        (double X0, double X1, double Y0, double Y1) Map, (double X0, double X1, double Y0, double Y1) Right,
        double ScreenZ, double AlarmY, bool Building, DVec3? Briefing = null, DVec3 BriefingRight = default);

    /// <summary>Salle d'origine (MOCR) : quatre gradins de 45 cm, mur des écrans à 10 m.</summary>
    public static Layout Mocr => _mocr ??= new(Desks, LeftScreen, MapScreen, RightScreen, Front - 0.32, 6.95, true);
    private static Layout? _mocr; // à la demande : les écrans sont déclarés plus bas

    /// <summary>
    /// Même salle meublée dans le centre de contrôle du centre spatial (salle vitrée du toit) :
    /// gradins de 40 cm espacés de 3,2 m, écrans suspendus au-dessus de la baie ; repère de la
    /// salle posé par <see cref="RoomOrigin"/> (voir <see cref="ToCentre"/>).
    /// </summary>
    public static readonly Layout Centre = new(
        [.. Desks.Select(d => d with { Center = new DVec3(d.Center.X, 0.4 * d.Row, 6.0 - 3.2 * d.Row) })],
        (-9.2, -3.4, 4.2, 6.45), (-2.6, 2.6, 3.95, 6.55), (3.4, 9.2, 4.2, 6.45), 14.18, 6.62, false,
        Briefing: new DVec3(9.0, 3.0, -6.72), BriefingRight: DVec3.UnitX); // mur du fond, face à la salle

    /// <summary>Sol de la tranchée de la salle du centre de contrôle, repère du centre spatial (X est, Y haut, Z sud).</summary>
    public static readonly DVec3 RoomOrigin = new(0.0, 13.8, -15.6);

    /// <summary>Point de la salle (repère de la salle : +Z vers les écrans) → repère du centre (+Z au sud : les écrans sont au nord).</summary>
    public static DVec3 ToCentre(DVec3 room) => RoomOrigin + new DVec3(-room.X, room.Y, -room.Z);

    /// <summary>Point du centre → repère de la salle.</summary>
    public static DVec3 FromCentre(DVec3 centre)
    {
        var d = centre - RoomOrigin;
        return new DVec3(-d.X, d.Y, -d.Z);
    }

    /// <summary>Rotation salle → centre : demi-tour autour de la verticale.</summary>
    public static readonly DQuat RoomTurn = DQuat.FromAxisAngle(DVec3.UnitY, Math.PI);

    private readonly Layout _layout;

    public MissionControlScene(Layout? layout = null)
    {
        _layout = layout ?? Mocr;
        _room = _layout.Building ? BuildRoom() : BuildFurniture(_layout);
    }

    public IReadOnlyList<MissionDesk> LayoutDesks => _layout.Desks;

    /// <summary>Pupitre de cette salle devant lequel se tient le marcheur (repère de la salle), ou null.</summary>
    public MissionDesk? DeskFacing(DVec3 eye, DVec3 forward) => DeskInFront(_layout.Desks, eye, forward);

    /// <summary>
    /// Ameublement de la salle vitrée du centre de contrôle (modèle « mcc » du centre spatial) :
    /// ses rangées de pupitres et ses écrans génériques sont masqués et leurs obstacles retirés ;
    /// les pupitres du centre de mission les remplacent (caissons comme obstacles).
    /// </summary>
    public static void Furnish(SpaceCenter centre)
    {
        if (!centre.Anchors.ContainsKey("Hall.ControlRoom"))
            return;
        var boxes = new List<(DVec3 Min, DVec3 Max)>();
        foreach (var d in Centre.Desks)
        {
            var a = ToCentre(d.Center + new DVec3(-DeskWidth * 0.5, 0.0, -DeskDepth * 0.5));
            var b = ToCentre(d.Center + new DVec3(DeskWidth * 0.5, 1.45, DeskDepth * 0.5 + 0.2));
            boxes.Add((new DVec3(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)),
                new DVec3(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z))));
        }
        // Mobilier bas de la salle (sols de 13,8 à 15 m, sous 16 m) entre la porte du noyau et la baie.
        centre.Refurnish(["Bat.MCC.Console", "Bat.MCC.BigScreen"],
            (new DVec3(-21.5, 13.6, -29.8), new DVec3(21.5, 16.2, -10.4)), boxes);
    }

    /// <summary>Porte vitrée de la salle du centre de contrôle (repère de la salle) : milieu de l'ouverture du mur du fond.</summary>
    public static readonly DVec3 DoorCenter = new(2.6, 1.15, -6.95);

    /// <summary>Vantail de la porte vitrée (1,1 × 2,3 m) : cadre alu, vitre, poignée.</summary>
    private static readonly PartModel DoorPanel = BuildDoorPanel();

    private static PartModel BuildDoorPanel()
    {
        var m = new PartModel { Material = PartModel.Mat.Brushed };
        var alu = PartModel.Color(0.7, 0.72, 0.75, Finish.Metal);
        foreach (var y in new[] { -1.12, 1.12 })
            m.Box(new DVec3(0.0, y, 0.0), PartModel.Axes, new DVec3(1.1, 0.06, 0.06), alu);
        foreach (var x in new[] { -0.52, 0.52 })
            m.Box(new DVec3(x, 0.0, 0.0), PartModel.Axes, new DVec3(0.06, 2.3, 0.06), alu);
        m.Box(new DVec3(0.38, 0.0, 0.05), PartModel.Axes, new DVec3(0.03, 0.4, 0.03), alu);
        var glass = m.Glass ??= new PartModel { Material = PartModel.Mat.Canopy };
        glass.Box(DVec3.Zero, PartModel.Axes, new DVec3(0.98, 2.18, 0.02), PartModel.Color(0.55, 0.65, 0.7, Finish.Glass));
        return m;
    }

    /// <summary>Ouverture de la porte vitrée (0 fermée … 1 ouverte), tenue par le jeu.</summary>
    public double DoorOpen { get; set; }

    /// <summary>Rotation de rendu salle → monde (lignes, voyants) ; identité pour la scène autonome.</summary>
    private static DQuat _frame = DQuat.Identity;

    /// <summary>
    /// Ajoute pupitres, écrans et voyants à la scène de vol : <paramref name="camRoom"/> est la
    /// caméra dans le repère de la salle, <paramref name="frame"/> la rotation salle → scène.
    /// Les lignes ajoutées ici sont testées en profondeur (les murs du bâtiment les cachent).
    /// </summary>
    public void AppendTo(Game game, SceneView s, DVec3 camRoom, DQuat frame)
    {
        if (s.DepthLinesStart < 0)
            s.DepthLinesStart = s.LineVertexCount;
        _frame = frame;
        try
        {
            VesselMesh.AddModel(s, _room, frame.Rotate(-camRoom), frame);
            // Porte vitrée : deux vantaux qui s'écartent dans le mur.
            foreach (var side in new[] { -1.0, 1.0 })
            {
                var at = DoorCenter + new DVec3(side * (0.55 + DoorOpen * 1.0), 0.0, 0.0);
                VesselMesh.AddModel(s, DoorPanel, frame.Rotate(at - camRoom), frame);
            }
            // Collègues aux trois quarts des postes, et les joueurs assis (multijoueur) ; pas à ma place.
            // Ils vivent un peu : le buste tourne doucement (écrans voisins), et de temps en temps
            // l'un se lève quelques secondes à côté de son siège.
            var mine = game.CentreSeat?.Role;
            var players = game.Session?.RoomWalkers(game) ?? [];
            var clock = Environment.TickCount64 / 1000.0;
            // Alarme générale : le directeur de vol se lève, le poste concerné se lève aussi tant qu'elle
            // n'est pas acquittée, les autres se tournent vers FLIGHT.
            var (pose, flightDesk) = AlarmPoses(game);
            for (var i = 0; i < _layout.Desks.Length; i++)
            {
                var d = _layout.Desks[i];
                var player = players.Any(w => w.Seat == d.Role);
                if (d.Role == mine || (i % 4 == 3 && !player && d.Role != "FLIGHT"))
                    continue;
                var cycle = (clock + i * 17.0) / 50.0;
                var reaction = pose.GetValueOrDefault(d.Role);
                var standing = !player && (reaction == AlarmPose.Stand
                    || (reaction == AlarmPose.None && cycle - Math.Floor(cycle) < 0.12 && (int)Math.Floor(cycle) % 3 == i % 3));
                var yaw = 0.18 * Math.Sin(clock * 0.37 + i * 1.7) * Math.Sin(clock * 0.11 + i);
                if (reaction == AlarmPose.Focus)
                    yaw = 0.03 * Math.Sin(clock * 2.0 + i); // penché sur ses écrans
                else if (reaction == AlarmPose.Look && flightDesk is { } boss)
                    yaw = Math.Clamp(Math.Atan2(boss.Center.X - d.Center.X, Math.Max(boss.Center.Z - d.Center.Z, 0.5)) * 0.8, -0.7, 0.7);
                var turn = DQuat.FromAxisAngle(DVec3.UnitY, yaw);
                if (standing)
                    VesselMesh.AddModel(s, _person, frame.Rotate(SeatOf(d) + new DVec3(-0.55, 0.0, -0.3) - camRoom), (frame * turn).Normalized());
                else
                    VesselMesh.AddModel(s, _seated, frame.Rotate(SeatOf(d) - camRoom), (frame * turn).Normalized());
            }
            // Joueurs debout dans la salle d'origine (multijoueur) : reportés dans celle-ci (gradins de 40 cm).
            foreach (var w in players.Where(w => w.Seat is null && w.Position.Z > Back))
            {
                var at = new DVec3(w.Position.X, w.Position.Y * 0.4 / 0.45, w.Position.Z);
                VesselMesh.AddModel(s, _person, frame.Rotate(at - camRoom), (frame * DQuat.FromAxisAngle(DVec3.UnitY, w.Yaw)).Normalized());
            }
            Screens(game, s, camRoom);
        }
        finally
        {
            _frame = DQuat.Identity;
        }
    }

    /// <summary>Réaction d'un collègue à l'alarme générale.</summary>
    private enum AlarmPose { None, Stand, Focus, Look }

    /// <summary>Postes et réactions pendant une alarme : FLIGHT et le poste concerné debout, les autres tournés vers FLIGHT.</summary>
    private (Dictionary<string, AlarmPose> Poses, MissionDesk? Flight) AlarmPoses(Game game)
    {
        var poses = new Dictionary<string, AlarmPose>();
        var mc = game.Control;
        var flight = _layout.Desks.FirstOrDefault(d => d.Role == "FLIGHT");
        if (mc.Alarms.Count == 0)
            return (poses, flight);
        var master = mc.MasterAlarm;
        foreach (var d in _layout.Desks)
            poses[d.Role] = master ? AlarmPose.Look : AlarmPose.None;
        foreach (var a in mc.Alarms)
            poses[a.Role] = mc.IsAcknowledged(a) ? AlarmPose.Focus : AlarmPose.Stand;
        if (master)
            poses["FLIGHT"] = AlarmPose.Stand;
        return (poses, flight);
    }

    private readonly SceneView _scene = new()
    {
        Bodies = new SceneBody[SceneView.MaxBodies],
        Lines = new LineVertex[SceneView.MaxLineVertices],
        MeshVertices = new MeshVertex[SceneView.MaxMeshVertices],
        MeshIndices = new uint[SceneView.MaxMeshIndices],
        CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices],
        CockpitIndices = new uint[SceneView.MaxCockpitIndices],
        LinesDepthTested = true,
    };

    private readonly PartModel _room;
    // Collègues : la tenue de ville du visiteur (même modèle articulé), debout ou assise au
    // pupitre ; les bonshommes en boîtes ne restent qu'à défaut du modèle.
    private readonly PartModel _person = Characters.Baked(Game.Civilian, Characters.Stance.Standing, PersonCell) ?? BuildPerson();
    private readonly PartModel _seated = Characters.Baked(Game.Civilian, Characters.Stance.Desk, PersonCell) ?? BuildPerson(seated: true);

    /// <summary>Case de regroupement des sommets des collègues (m) : une vingtaine de personnes dans la salle.</summary>
    private const double PersonCell = 0.025;

    /// <summary>Siège du poste (le gauche des deux), au sol.</summary>
    public static DVec3 SeatOf(MissionDesk d) => d.Center + new DVec3(-0.7, 0.0, -0.95);

    /// <summary>Hauteur de la tête d'un joueur (étiquette de nom) : debout ou assis.</summary>
    public static DVec3 HeadOf(RoomWalker w) =>
        Desks.FirstOrDefault(d => d.Role == w.Seat) is { } desk ? SeatOf(desk) + new DVec3(0, 1.45, 0) : w.Position + new DVec3(0, 1.95, 0);

    /// <summary>Contrôleur en boîtes (sans le modèle de la tenue de ville), origine aux pieds, face à +Z.</summary>
    private static PartModel BuildPerson(bool seated = false)
    {
        var m = new PartModel();
        // Assis : tout le haut du corps descend de 0,4 m, cuisses à l'horizontale vers le pupitre.
        var lift = seated ? -0.4 : 0.0;
        var trousers = PartModel.Color(0.12, 0.13, 0.17, Finish.Matte);
        var shirt = PartModel.Color(0.92, 0.92, 0.9, Finish.Matte);
        var skin = PartModel.Color(0.78, 0.6, 0.48, Finish.Matte);
        foreach (var sx in new[] { -0.1, 0.1 })
            if (seated)
            {
                m.Box(new DVec3(sx, 0.55, 0.2), PartModel.Axes, new DVec3(0.14, 0.14, 0.45), trousers);
                m.Box(new DVec3(sx, 0.27, 0.42), PartModel.Axes, new DVec3(0.13, 0.5, 0.14), trousers);
            }
            else
                m.Box(new DVec3(sx, 0.45, 0.0), PartModel.Axes, new DVec3(0.14, 0.9, 0.18), trousers);
        m.Box(new DVec3(0.0, 1.2 + lift, 0.0), PartModel.Axes, new DVec3(0.42, 0.62, 0.24), shirt);
        m.Box(new DVec3(0.0, 1.2 + lift, 0.125), PartModel.Axes, new DVec3(0.06, 0.5, 0.01), PartModel.Color(0.15, 0.2, 0.45, Finish.Matte));
        foreach (var sx in new[] { -0.26, 0.26 })
            m.Box(new DVec3(sx, 1.15 + lift, 0.0), PartModel.Axes, new DVec3(0.1, 0.6, 0.12), shirt);
        m.Box(new DVec3(0.0, 1.66 + lift, 0.0), PartModel.Axes, new DVec3(0.2, 0.24, 0.22), skin);
        m.Box(new DVec3(0.0, 1.8 + lift, -0.01), PartModel.Axes, new DVec3(0.21, 0.06, 0.23), PartModel.Color(0.2, 0.14, 0.1, Finish.Matte));
        return m;
    }
    private int _modelRevision;
    private string _landBody = "";
    private List<(double Lat, double Lon)> _land = [];

    // Écrans du mur avant (x0, x1, y0, y1) : orbite, carte du monde, horloges.
    private static readonly (double X0, double X1, double Y0, double Y1) LeftScreen = (-9.4, -5.2, 2.4, 5.6);
    private static readonly (double X0, double X1, double Y0, double Y1) MapScreen = (-4.8, 4.8, 1.8, 6.6);
    private static readonly (double X0, double X1, double Y0, double Y1) RightScreen = (5.2, 9.4, 2.4, 5.6);

    public SceneView Build(Game game, DVec3 camPos, DVec3 forward, DVec3 up, float tanFov, float aspect, float pixelAngle,
        IReadOnlyList<RoomWalker> walkers)
    {
        var s = _scene;
        s.Reset();
        if (Models.ModelLibrary.Revision != _modelRevision)
        {
            _modelRevision = Models.ModelLibrary.Revision;
            s.ModelLayers = [.. Models.ModelLibrary.Images];
        }
        s.Fx = forward.X; s.Fy = forward.Y; s.Fz = forward.Z;
        s.Ux = up.X; s.Uy = up.Y; s.Uz = up.Z;
        s.TanFov = tanFov;
        s.Aspect = aspect;
        s.PixelAngle = pixelAngle;
        s.TerrainLayer = -1f;

        // Éclairage : plafond diffus (pas de soleil : salle aveugle), lumière tamisée comme à Houston.
        var sun = new DVec3(0.1, 1.0, -0.3).Normalized() * 1.5e8 - camPos * 1e-3;
        s.Bodies[0] = new SceneBody
        {
            Px = (float)sun.X, Py = (float)sun.Y, Pz = (float)sun.Z, Radius = 6.96e5f,
            Cr = 0.55f, Cg = 0.55f, Cb = 0.6f, IsStar = 1f, Layer = -1f, SpinCos = 1f, CloudLayer = -1f, NightLayer = -1f,
        };
        s.BodyCount = 1;
        s.SkyUp = System.Numerics.Vector3.UnitY;
        s.SkyAmbient = new System.Numerics.Vector3(0.30f, 0.31f, 0.34f);
        var lamp = (new DVec3(0.0, Height - 0.5, 0.0) - camPos) * 1e-3;
        s.PadLight = new System.Numerics.Vector3((float)lamp.X, (float)lamp.Y, (float)lamp.Z);
        s.PadLightPower = 0.6f;
        s.VesselRadius = 0f;

        VesselMesh.AddModel(s, _room, -camPos, DQuat.Identity);

        // Autres joueurs dans la salle : silhouettes debout.
        foreach (var w in walkers)
        {
            if (_layout.Desks.FirstOrDefault(d => d.Role == w.Seat) is { } desk)
                VesselMesh.AddModel(s, _seated, SeatOf(desk) - camPos, DQuat.Identity);
            else
                VesselMesh.AddModel(s, _person, w.Position - camPos, DQuat.FromAxisAngle(DVec3.UnitY, w.Yaw));
        }

        Screens(game, s, camPos);
        VesselMesh.FlushGlass(s);
        return s;
    }

    // ------------------------------------------------------------------ écrans

    private static void Line(SceneView s, DVec3 camPos, DVec3 a, DVec3 b, uint color)
    {
        if (s.LineVertexCount + 2 > SceneView.MaxLineVertices)
            return;
        var p = _frame.Rotate(a - camPos) / 1000.0;
        var q = _frame.Rotate(b - camPos) / 1000.0;
        s.Lines[s.LineVertexCount++] = new LineVertex { X = (float)p.X, Y = (float)p.Y, Z = (float)p.Z, Color = color };
        s.Lines[s.LineVertexCount++] = new LineVertex { X = (float)q.X, Y = (float)q.Y, Z = (float)q.Z, Color = color };
    }

    private void Screens(Game game, SceneView s, DVec3 camPos)
    {
        var v = game.Control.Tracked(game);
        var body = v.RefBody;
        var z = _layout.ScreenZ;
        var grid = LineVertex.Rgb(30, 70, 60);
        var land = LineVertex.Rgb(60, 150, 90);
        var track = LineVertex.Rgb(255, 210, 60);
        var white = LineVertex.Rgb(230, 230, 230);
        var cyan = LineVertex.Rgb(90, 220, 255);
        var magenta = LineVertex.Rgb(255, 110, 230);

        // Carte du monde (projection équirectangulaire) : quadrillage, terres, stations, trace.
        var (mx0, mx1, my0, my1) = _layout.Map;
        // Lu en regardant +Z : la droite du lecteur est −X (l'est est donc du côté de mx0).
        DVec3 Map(double lat, double lon) => new(mx1 - (lon + 180.0) / 360.0 * (mx1 - mx0), my0 + (lat + 90.0) / 180.0 * (my1 - my0), z);
        for (var lon = -180; lon <= 180; lon += 30)
            Line(s, camPos, Map(-90, lon), Map(90, lon), grid);
        for (var lat = -90; lat <= 90; lat += 30)
            Line(s, camPos, Map(lat, -180), Map(lat, 180), grid);
        if (_landBody != body.Id)
        {
            _landBody = body.Id;
            _land = [];
            if (game.GroundFor(body) is { } ground)
                for (var lat = -84.0; lat <= 84.0; lat += 3.0)
                    for (var lon = -178.5; lon <= 180.0; lon += 3.0)
                    {
                        var (la, lo) = (lat * Math.PI / 180.0, lon * Math.PI / 180.0);
                        var dir = new DVec3(Math.Cos(la) * Math.Cos(lo), Math.Sin(la), -Math.Cos(la) * Math.Sin(lo));
                        if (ground.Field.Height(dir) > 0.0)
                            _land.Add((lat, lon));
                    }
        }
        var dot = (mx1 - mx0) / 360.0 * 1.2;
        foreach (var (lat, lon) in _land)
        {
            var c = Map(lat, lon);
            Line(s, camPos, c - new DVec3(dot, 0, 0), c + new DVec3(dot, 0, 0), land);
        }
        foreach (var st in CommNetwork.Stations.Where(st => st.BodyId == body.Id))
        {
            var c = Map(st.LatDeg, st.LonDeg);
            Line(s, camPos, c - new DVec3(0.08, 0.08, 0), c + new DVec3(0.08, 0.08, 0), cyan);
            Line(s, camPos, c - new DVec3(0.08, -0.08, 0), c + new DVec3(0.08, -0.08, 0), cyan);
        }

        // Trace au sol : une orbite et demie à venir (les longitudes suivent la rotation du corps).
        var o = v.OsculatingOrbit;
        var ut = game.System.Ut;
        var span = o.E < 1.0 ? Math.Min(o.Period() * 1.5, 6.0 * 3600.0) : 3600.0;
        (double Lat, double Lon) LatLon(double t)
        {
            var d = BodyFrame.At(body, t).ToBody(o.PositionAt(t)).Normalized();
            return (Math.Asin(d.Y) * 180.0 / Math.PI, Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI);
        }
        var prev = LatLon(ut);
        for (var i = 1; i <= 240; i++)
        {
            var cur = LatLon(ut + span * i / 240.0);
            if (Math.Abs(cur.Lon - prev.Lon) < 180.0)
                Line(s, camPos, Map(prev.Lat, prev.Lon), Map(cur.Lat, cur.Lon), track);
            prev = cur;
        }
        // Après les manoeuvres prévues : trace de l'orbite finale (magenta) et repère de chaque allumage.
        var planned = game.Control.PlanFor(game, v);
        if (planned.Nodes.Count > 0)
        {
            var final = o;
            foreach (var node in planned.Nodes)
            {
                var d = BodyFrame.At(body, node.Ut).ToBody(final.PositionAt(node.Ut)).Normalized();
                var c = Map(Math.Asin(d.Y) * 180.0 / Math.PI, Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI);
                Line(s, camPos, c - new DVec3(0.12, 0, 0), c + new DVec3(0.12, 0, 0), magenta);
                Line(s, camPos, c - new DVec3(0, 0.12, 0), c + new DVec3(0, 0.12, 0), magenta);
                final = ManeuverPlanner.OrbitAfter(final, node);
            }
            var start = planned.Nodes[^1].Ut;
            var fspan = final.E < 1.0 ? Math.Min(final.Period(), 6.0 * 3600.0) : 3600.0;
            (double, double) After(double t)
            {
                var d = BodyFrame.At(body, t).ToBody(final.PositionAt(t)).Normalized();
                return (Math.Asin(d.Y) * 180.0 / Math.PI, Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI);
            }
            var p0 = After(start);
            for (var i = 1; i <= 160; i++)
            {
                var p1 = After(start + fspan * i / 160.0);
                if (Math.Abs(p1.Item2 - p0.Item2) < 180.0 && i % 2 == 0)
                    Line(s, camPos, Map(p0.Item1, p0.Item2), Map(p1.Item1, p1.Item2), magenta);
                p0 = p1;
            }
        }

        var here = Map(LatLon(ut).Lat, LatLon(ut).Lon);
        for (var k = 0; k < 8; k++)
        {
            var a = k * Math.PI / 4.0;
            Line(s, camPos, here, here + new DVec3(Math.Cos(a) * 0.14, Math.Sin(a) * 0.14, 0), white);
        }

        // Écran gauche : orbite dans son plan, après les nœuds prévus.
        var (lx0, lx1, ly0, ly1) = _layout.Left;
        var center = new DVec3((lx0 + lx1) * 0.5, (ly0 + ly1) * 0.5, z);
        var plan = game.Control.PlanFor(game, v);
        var orbits = new List<(Orbit Orbit, uint Color, double From)> { (o, cyan, ut) };
        foreach (var node in plan.Nodes)
            orbits.Add((ManeuverPlanner.OrbitAfter(orbits[^1].Orbit, node), magenta, node.Ut));
        var size = body.Radius * 1.2;
        foreach (var (orb, _, _) in orbits)
            size = Math.Max(size, orb.E < 1.0 ? orb.Apoapsis() : orb.Periapsis() * 3.0);
        var k2 = Math.Min(lx1 - lx0, ly1 - ly0) * 0.46 / size;
        var r0 = o.PositionAt(ut);
        var h = r0.Cross(o.VelocityAt(ut)).Normalized();
        var px = r0.Normalized();
        var py = h.Cross(px);
        DVec3 Plot(DVec3 r) => center + new DVec3(-r.Dot(px) * k2, r.Dot(py) * k2, 0.0);
        for (var i = 0; i < 48; i++)
        {
            var a0 = i * Math.PI / 24.0;
            var a1 = (i + 1) * Math.PI / 24.0;
            Line(s, camPos, center + new DVec3(Math.Cos(a0), Math.Sin(a0), 0) * (body.Radius * k2),
                center + new DVec3(Math.Cos(a1), Math.Sin(a1), 0) * (body.Radius * k2), land);
        }
        foreach (var (orb, color, from) in orbits)
        {
            var period = orb.E < 1.0 ? orb.Period() : 4.0 * 3600.0;
            var a = Plot(orb.PositionAt(from));
            for (var i = 1; i <= 120; i++)
            {
                var r = orb.PositionAt(from + period * i / 120.0);
                if (r.Length() > size * 2.5)
                    break;
                var b = Plot(r);
                Line(s, camPos, a, b, color);
                a = b;
            }
        }
        var vp = Plot(r0);
        Line(s, camPos, vp - new DVec3(0.08, 0, 0), vp + new DVec3(0.08, 0, 0), white);
        Line(s, camPos, vp - new DVec3(0, 0.08, 0), vp + new DVec3(0, 0.08, 0), white);

        // Écran droit : horloges à sept segments, temps de mission et altitude (km).
        var (rx0, rx1, ry0, ry1) = _layout.Right;
        var met = game.MissionStart < 0.0 ? 0.0 : game.System.Ut - game.MissionStart;
        var t = TimeSpan.FromSeconds(Math.Max(met, 0.0));
        // Trois horloges : temps de mission, compte à rebours du prochain allumage, altitude (km).
        SevenSegments(s, camPos, new DVec3(rx1 - 0.3, ry1 - 0.85, z), $"{(int)t.TotalHours % 1000:000}:{t.Minutes:00}:{t.Seconds:00}", 0.55, track);
        var next = planned.Nodes.FirstOrDefault(n => n.Ut > ut);
        var tig = TimeSpan.FromSeconds(next is null ? 0.0 : Math.Min(next.Ut - ut, 999.0 * 3600.0));
        SevenSegments(s, camPos, new DVec3(rx1 - 0.3, (ry0 + ry1) * 0.5 - 0.28, z),
            next is null ? "--:--:--" : $"{(int)tig.TotalHours:000}:{tig.Minutes:00}:{tig.Seconds:00}", 0.55, magenta);
        SevenSegments(s, camPos, new DVec3(rx1 - 0.3, ry0 + 0.3, z), $"{Math.Clamp(v.AltitudeM / 1000.0, 0.0, 99999.0):00000}", 0.55, cyan);

        DeskMonitors(game, s, camPos, v, o, LatLon);
        Signs(game, s, camPos, v, o, planned);
        AlarmLamps(game, s, camPos);
    }

    /// <summary>
    /// Moniteurs des pupitres : par poste, une mini-orbite ou des barres (ergols, batteries,
    /// gaz, température), la trace au sol ou l'altitude récente, et des lignes de « texte »
    /// dont la longueur suit les valeurs de télémétrie (elles changent avec elles).
    /// </summary>
    private void DeskMonitors(Game game, SceneView s, DVec3 camPos, Vessel v, Orbit o, Func<double, (double Lat, double Lon)> latLon)
    {
        var green = LineVertex.Rgb(80, 220, 120);
        var dim = LineVertex.Rgb(40, 110, 70);
        var amber = LineVertex.Rgb(240, 180, 60);
        var cyan = LineVertex.Rgb(90, 210, 240);
        var tilt = DQuat.FromAxisAngle(DVec3.UnitX, -0.35);
        // Droite du lecteur (assis, regard vers +Z) : −X.
        var (ax, ay, az) = (tilt.Rotate(-DVec3.UnitX), tilt.Rotate(DVec3.UnitY), tilt.Rotate(DVec3.UnitZ));
        var ut = game.System.Ut;
        var (t, live) = game.Control.Read(game, v);
        var history = game.Control.History(v.Id);
        var fuel = t is { FuelCapacity: > 0 } ? t.Fuel / t.FuelCapacity : 0.0;
        var values = t is null ? [0.0] : new[] { t.AltitudeM, t.Speed, t.Apoapsis, t.Periapsis, t.Pitch, t.Heading, t.Mass, t.Fuel };
        var r0 = o.PositionAt(ut);
        var h = r0.Cross(o.VelocityAt(ut)).Normalized();
        var (px, py) = (r0.Normalized(), h.Cross(r0.Normalized()));
        var size = Math.Max(o.E < 1.0 ? o.Apoapsis() : o.Periapsis() * 3.0, v.RefBody.Radius * 1.2);

        foreach (var d in _layout.Desks)
        {
            // Trop loin, ou vu de dos (les moniteurs regardent vers −Z, l'opérateur).
            if ((d.Center - camPos).Length() > 18.0 || camPos.Z > d.Center.Z + 0.1)
                continue;
            var planner = d.Role is "FIDO" or "RETRO" or "GUIDO" or "GNC" or "FAO" or "FLIGHT" or "AFLIGHT" or "MOD" or "CAPCOM";
            for (var i = -1; i <= 1; i++)
            {
                var sc = d.Center + new DVec3(i * 0.78, 1.17, 0.0) - az * 0.226;
                DVec3 P(double x, double y) => sc + ax * (x * 0.25) + ay * (y * 0.18);   // -1..1 sur la face
                void L(double x0, double y0, double x1, double y1, uint c) => Line(s, camPos, P(x0, y0), P(x1, y1), c);
                if (!live && i == 0)
                {
                    L(-0.6, 0.0, 0.6, 0.0, amber);   // LOS : un trait seul
                    continue;
                }
                // De près (3,5 m), l'écran central se lit : la télémétrie en clair.
                if (i == 0 && t is not null && (d.Center - camPos).Length() < 3.5)
                {
                    string[] rows =
                    [
                        $"ALT {t.AltitudeM / 1000.0:0.0} KM",
                        $"VIT {t.Speed:0} M/S",
                        $"AP {t.Apoapsis / 1000.0:0} PE {t.Periapsis / 1000.0:0}",
                        $"ERGOLS {fuel * 100.0:0} %",
                    ];
                    for (var k = 0; k < rows.Length; k++)
                        Text(s, camPos, sc + ay * (0.12 - k * 0.08), ax, ay, 0.04, rows[k], k == 3 && fuel < 0.1 ? amber : green);
                    continue;
                }
                switch (i)
                {
                    case -1 when planner:
                    {
                        // Mini-orbite dans son plan.
                        var k = 0.9 / size;
                        var prev = (0.0, 0.0);
                        for (var j = 0; j <= 48; j++)
                        {
                            var r = o.PositionAt(ut + (o.E < 1.0 ? o.Period() : 3600.0) * j / 48.0);
                            var cur = (r.Dot(px) * k, r.Dot(py) * k);
                            if (j > 0)
                                L(prev.Item1, prev.Item2, cur.Item1, cur.Item2, cyan);
                            prev = cur;
                        }
                        for (var j = 0; j < 16; j++)
                        {
                            var a0 = j * Math.PI / 8.0;
                            var a1 = (j + 1) * Math.PI / 8.0;
                            var rr = v.RefBody.Radius * k;
                            L(Math.Cos(a0) * rr, Math.Sin(a0) * rr, Math.Cos(a1) * rr, Math.Sin(a1) * rr, dim);
                        }
                        break;
                    }
                    case -1:
                    {
                        // Barres : ergols, batteries, gaz, température.
                        double[] bars = t is null ? [0, 0, 0, 0] : [fuel, t.Charge, t.Throttle, Math.Min(t.MaxTempRatio, 1.0)];
                        for (var b = 0; b < bars.Length; b++)
                        {
                            var x = -0.75 + b * 0.5;
                            L(x, -0.8, x, -0.8 + 1.6 * bars[b], b == 3 && bars[b] > 0.8 ? amber : green);
                            L(x + 0.05, -0.8, x + 0.05, -0.8 + 1.6 * bars[b], b == 3 && bars[b] > 0.8 ? amber : green);
                        }
                        break;
                    }
                    case 0 when planner:
                    {
                        // Trace au sol réduite.
                        var prev = latLon(ut);
                        for (var j = 1; j <= 40; j++)
                        {
                            var cur = latLon(ut + (o.E < 1.0 ? o.Period() : 3600.0) * j / 40.0);
                            if (Math.Abs(cur.Lon - prev.Lon) < 180.0)
                                L(prev.Lon / 180.0 * 0.9, prev.Lat / 90.0 * 0.8, cur.Lon / 180.0 * 0.9, cur.Lat / 90.0 * 0.8, amber);
                            prev = cur;
                        }
                        L(-0.9, 0.0, 0.9, 0.0, dim);
                        break;
                    }
                    case 0:
                    {
                        // Altitude récente.
                        if (history.Count > 1)
                        {
                            var lo = history.Min(p => p.Altitude);
                            var hi = Math.Max(history.Max(p => p.Altitude), lo + 1.0);
                            var n = Math.Min(history.Count, 60);
                            for (var j = history.Count - n + 1; j < history.Count; j++)
                            {
                                double X(int q) => -0.9 + 1.8 * (q - (history.Count - n)) / (n - 1.0);
                                double Y(int q) => -0.8 + 1.6 * (history[q].Altitude - lo) / (hi - lo);
                                L(X(j - 1), Y(j - 1), X(j), Y(j), green);
                            }
                        }
                        break;
                    }
                    default:
                    {
                        // Lignes de texte : longueur selon les chiffres des valeurs (poste et rangée décalent).
                        for (var row = 0; row < 8; row++)
                        {
                            var value = values[(row + d.Row + d.Role.Length) % values.Length];
                            var digits = (long)Math.Abs(double.IsFinite(value) ? value : 0.0);
                            var y = 0.8 - row * 0.2;
                            L(-0.9, y, -0.9 + 0.2 + (row * 7 + d.Role.Length) % 5 * 0.08, y, dim);
                            L(-0.3, y, -0.3 + 0.15 + digits % 10 * 0.1, y, row % 3 == 0 ? amber : green);
                        }
                        break;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Texte en police 5×7 tracé en lignes (un trait par pixel allumé), centré en
    /// <paramref name="center"/>, lu selon <paramref name="right"/> et <paramref name="up"/>.
    /// Accents retirés (la police n'a que A-Z, 0-9, « - . / »).
    /// </summary>
    private static void Text(SceneView s, DVec3 camPos, DVec3 center, DVec3 right, DVec3 up, double height, string text, uint color)
    {
        text = new string(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray()).ToUpperInvariant().Replace(':', '.');
        var px = height / 7.0;
        var advance = px * 6.0;
        var x0 = -(text.Length * advance - px) * 0.5;
        for (var i = 0; i < text.Length; i++)
        {
            if (!CockpitInterior.Font5x7.TryGetValue(text[i], out var rows))
                continue;
            for (var row = 0; row < 7; row++)
                for (var col = 0; col < 5; col++)
                    if (rows[row][col] == '#')
                    {
                        var c = center + right * (x0 + i * advance + (col + 0.5) * px) + up * ((3 - row) * px);
                        Line(s, camPos, c - right * (px * 0.42), c + right * (px * 0.42), color);
                        Line(s, camPos, c - up * (px * 0.3), c + up * (px * 0.3), color);
                    }
        }
    }

    /// <summary>Enseignes, plaques des pupitres et écran de briefing (plan de vol du véhicule suivi).</summary>
    private void Signs(Game game, SceneView s, DVec3 camPos, Vessel v, Orbit o, ManeuverPlanner plan)
    {
        var white = LineVertex.Rgb(235, 235, 225);
        var gold = LineVertex.Rgb(230, 190, 90);
        var green = LineVertex.Rgb(90, 230, 130);
        var floor = Rows[^1].Floor;
        // Lu en regardant vers +Z (vers les écrans) : la droite du lecteur est −X.
        var (towardZ, fromZ) = (-DVec3.UnitX, DVec3.UnitX);

        // Plaques des pupitres, au-dessus des moniteurs, vers les opérateurs.
        foreach (var d in _layout.Desks)
            if ((d.Center - camPos).Length() < 16.0)
                Text(s, camPos, d.Center + new DVec3(0.0, 1.62, 0.05), towardZ, DVec3.UnitY, 0.07, d.Role, gold);
        if (!_layout.Building)
        {
            // Dans le centre spatial : ni couloir ni hall, le plan de vol est au mur du fond.
            if (_layout.Briefing is { } board && (board - camPos).Length() < 30.0)
                FlightPlan(game, s, camPos, v, o, plan, board, _layout.BriefingRight, DVec3.UnitY);
            return;
        }

        // Hall : enseigne au-dessus du couloir (lue depuis l'entrée) ; au-dessus de la porte de la salle.
        var door = (DoorX0 + DoorX1) * 0.5;
        Text(s, camPos, new DVec3(door, floor + 3.45, CorridorEnd - 0.02), towardZ, DVec3.UnitY, 0.22, "MISSION CONTROL CENTER", white);
        Text(s, camPos, new DVec3(door, floor + 3.15, CorridorEnd - 0.02), towardZ, DVec3.UnitY, 0.12, "CENTRE DE CONTROLE DE MISSION", gold);
        Text(s, camPos, new DVec3(door, floor + 2.55, Back - 0.52), towardZ, DVec3.UnitY, 0.09, "MOCR - SALLE DE CONTROLE", white);
        Text(s, camPos, new DVec3(door, floor + 2.55, Back + 0.02), fromZ, DVec3.UnitY, 0.09, "SORTIE - HALL", white);
        Text(s, camPos, new DVec3((TableX0 + TableX1) * 0.5, floor + 3.2, HallEnd + 0.02), fromZ, DVec3.UnitY, 0.16, "SALLE DE BRIEFING", gold);

        // Écran de briefing (mur ouest, lu vers −X : la droite du lecteur est −Z).
        FlightPlan(game, s, camPos, v, o, plan, new DVec3(HallX0 + 0.12, floor + 2.1, (TableZ0 + TableZ1) * 0.5), -DVec3.UnitZ, DVec3.UnitY);
    }

    /// <summary>Plan de vol du véhicule suivi en lignes de texte, centré sur <paramref name="sc"/>.</summary>
    private static void FlightPlan(Game game, SceneView s, DVec3 camPos, Vessel v, Orbit o, ManeuverPlanner plan, DVec3 sc, DVec3 right, DVec3 up)
    {
        var gold = LineVertex.Rgb(230, 190, 90);
        var green = LineVertex.Rgb(90, 230, 130);
        var body = v.RefBody;
        var ut = game.System.Ut;
        var next = plan.Nodes.FirstOrDefault(n => n.Ut > ut);
        string[] lines =
        [
            "PLAN DE VOL",
            v.Name,
            $"{body.Name}  ALT {v.AltitudeM / 1000.0:0} KM",
            o.E < 1.0 ? $"AP {(o.Apoapsis() - body.Radius) / 1000:0} KM  PE {(o.Periapsis() - body.Radius) / 1000:0} KM" : $"PE {(o.Periapsis() - body.Radius) / 1000:0} KM  HYPERBOLE",
            $"INC {o.Inclination() * 180.0 / Math.PI:0.0} DEG",
            next is null ? "AUCUN ALLUMAGE PREVU" : $"ALLUMAGE DANS {Clock(next.Ut - ut)}  DV {next.Total:0} M/S",
            game.Control.Alarms.Count switch { 0 => "AUCUNE ALARME", 1 => "1 ALARME", var n => $"{n} ALARMES" },
        ];
        for (var i = 0; i < lines.Length; i++)
            Text(s, camPos, sc + up * (0.68 - i * 0.2), right, up, i == 0 ? 0.13 : 0.085, lines[i], i == 0 ? gold : green);
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(seconds, 0.0));
        return $"{(int)t.TotalHours:00}.{t.Minutes:00}.{t.Seconds:00}";
    }

    /// <summary>
    /// Voyants d'alarme : lampe clignotante sur le pupitre du poste concerné (rouge
    /// avertissement, ambre précaution, fixe une fois acquittée) ; alarme générale sur le
    /// pupitre FLIGHT et en bandeau au-dessus des écrans.
    /// </summary>
    private void AlarmLamps(Game game, SceneView s, DVec3 camPos)
    {
        var mc = game.Control;
        var blink = DateTime.Now.Millisecond < 500;
        static System.Numerics.Vector3 F(DVec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
        var (ax, ay, az) = (F(_frame.Rotate(DVec3.UnitX)), F(_frame.Rotate(DVec3.UnitY)), F(_frame.Rotate(DVec3.UnitZ)));
        foreach (var d in _layout.Desks)
        {
            var mine = mc.Alarms.Where(a => a.Role == d.Role || (d.Role == "FLIGHT" && !mc.IsAcknowledged(a))).ToList();
            if (mine.Count == 0)
                continue;
            var pending = mine.Any(a => !mc.IsAcknowledged(a));
            if (pending && !blink)
                continue;
            var red = mine.Any(a => a.Warning);
            var color = MeshVertex.Rgba(1f, red ? 0.12f : 0.6f, 0.05f, 0f);
            foreach (var dx in new[] { -1.15, 1.15 })
                VesselMesh.AddLight(s, _frame.Rotate(d.Center + new DVec3(dx, 1.62, 0.1) - camPos), ax, ay, az, 0.07, color);
        }
        if (mc.MasterAlarm && blink)
            for (var x = -4.5; x <= 4.51; x += 0.5)
                VesselMesh.AddLight(s, _frame.Rotate(new DVec3(x, _layout.AlarmY, _layout.ScreenZ - 0.03) - camPos), ax, ay, az, 0.18,
                    MeshVertex.Rgba(1f, 0.1f, 0.05f, 0f));
    }

    /// <summary>Chiffres à sept segments en lignes (origine : coin bas-gauche), hauteur <paramref name="h"/>.</summary>
    private static void SevenSegments(SceneView s, DVec3 camPos, DVec3 origin, string text, double h, uint color)
    {
        var w = h * 0.5;
        var x = 0.0;
        foreach (var c in text)
        {
            if (c == ':')
            {
                Line(s, camPos, origin + new DVec3(-(x + 0.05), h * 0.3, 0), origin + new DVec3(-(x + 0.05), h * 0.34, 0), color);
                Line(s, camPos, origin + new DVec3(-(x + 0.05), h * 0.66, 0), origin + new DVec3(-(x + 0.05), h * 0.7, 0), color);
                x += w * 0.5;
                continue;
            }
            var m = c switch
            {
                '0' => 0b1111110, '1' => 0b0110000, '2' => 0b1101101, '3' => 0b1111001, '4' => 0b0110011,
                '5' => 0b1011011, '6' => 0b1011111, '7' => 0b1110000, '8' => 0b1111111, '9' => 0b1111011, _ => 0,
            };
            DVec3 P(double px, double py) => origin + new DVec3(-(x + px * w), py * h, 0);   // lu vers −X
            (DVec3, DVec3)[] seg = [(P(0, 1), P(1, 1)), (P(1, 1), P(1, 0.5)), (P(1, 0.5), P(1, 0)), (P(0, 0), P(1, 0)),
                (P(0, 0), P(0, 0.5)), (P(0, 0.5), P(0, 1)), (P(0, 0.5), P(1, 0.5))];
            for (var i = 0; i < 7; i++)
                if ((m & (1 << (6 - i))) != 0)
                    Line(s, camPos, seg[i].Item1, seg[i].Item2, color);
            x += w * 1.45;
        }
    }

    // ------------------------------------------------------------------ salle

    /// <summary>Couloir et hall d'entrée (table de briefing, portes vitrées), au niveau du dernier gradin.</summary>
    private static void BuildEntrance(PartModel m, double floor, uint wall, uint carpet, uint ceiling, uint light)
    {
        const double h = 3.0;
        var tile = PartModel.Color(0.55, 0.53, 0.5, Finish.Matte);
        // Couloir.
        var zc = (Back + CorridorEnd) * 0.5;
        var len = Back - CorridorEnd;
        m.Box(new DVec3((DoorX0 + DoorX1) * 0.5, floor - 0.25, zc), PartModel.Axes, new DVec3(DoorX1 - DoorX0 + 1.0, 0.5, len), tile);
        m.Box(new DVec3((DoorX0 + DoorX1) * 0.5, floor + h + 0.25, zc), PartModel.Axes, new DVec3(DoorX1 - DoorX0 + 1.0, 0.5, len), ceiling);
        m.Box(new DVec3(DoorX0 - 0.25, floor + h * 0.5, zc), PartModel.Axes, new DVec3(0.5, h, len), wall);
        m.Box(new DVec3(DoorX1 + 0.25, floor + h * 0.5, zc), PartModel.Axes, new DVec3(0.5, h, len), wall);
        for (var z = Back - 1.5; z > CorridorEnd; z -= 3.0)
            m.Box(new DVec3((DoorX0 + DoorX1) * 0.5, floor + h - 0.03, z), PartModel.Axes, new DVec3(0.8, 0.04, 0.3), light);

        // Hall : sol, plafond, murs ; ouverture du couloir dans le mur nord.
        const double hh = 4.2;
        var hx = (HallX0 + HalfX) * 0.5;
        var hz = (CorridorEnd + HallEnd) * 0.5;
        var (w, d) = (HalfX - HallX0, CorridorEnd - HallEnd);
        m.Box(new DVec3(hx, floor - 0.25, hz), PartModel.Axes, new DVec3(w, 0.5, d), carpet);
        m.Box(new DVec3(hx, floor + hh + 0.25, hz), PartModel.Axes, new DVec3(w, 0.5, d), ceiling);
        m.Box(new DVec3(HallX0 - 0.25, floor + hh * 0.5, hz), PartModel.Axes, new DVec3(0.5, hh, d), wall);
        m.Box(new DVec3(HalfX + 0.25, floor + hh * 0.5, hz), PartModel.Axes, new DVec3(0.5, hh, d), wall);
        m.Box(new DVec3((HallX0 + DoorX0) * 0.5, floor + hh * 0.5, CorridorEnd + 0.25), PartModel.Axes, new DVec3(DoorX0 - HallX0, hh, 0.5), wall);
        m.Box(new DVec3((DoorX1 + HalfX) * 0.5, floor + hh * 0.5, CorridorEnd + 0.25), PartModel.Axes, new DVec3(HalfX - DoorX1, hh, 0.5), wall);
        m.Box(new DVec3((DoorX0 + DoorX1) * 0.5, floor + (h + hh) * 0.5, CorridorEnd + 0.25), PartModel.Axes, new DVec3(DoorX1 - DoorX0, hh - h, 0.5), wall);
        m.Box(new DVec3(hx, floor + hh * 0.5, HallEnd - 0.25), PartModel.Axes, new DVec3(w, hh, 0.5), wall);
        // Portes vitrées de l'entrée (décor) et paillasson.
        foreach (var dx in new[] { -0.6, 0.6 })
            m.Box(new DVec3(Entrance.X + dx, floor + 1.15, HallEnd + 0.05), PartModel.Axes, new DVec3(1.1, 2.3, 0.05), PartModel.Color(0.2, 0.3, 0.35, Finish.Glass));
        m.Box(new DVec3(Entrance.X, floor + 0.005, HallEnd + 1.0), PartModel.Axes, new DVec3(2.4, 0.01, 1.4), PartModel.Color(0.1, 0.1, 0.12, Finish.Matte));
        // Table de briefing, chaises, écran au mur ouest.
        var wood = PartModel.Color(0.35, 0.22, 0.12, Finish.Paint);
        var chair = PartModel.Color(0.2, 0.22, 0.3, Finish.Matte);
        m.Box(new DVec3((TableX0 + TableX1) * 0.5, floor + 0.74, (TableZ0 + TableZ1) * 0.5), PartModel.Axes,
            new DVec3(TableX1 - TableX0, 0.05, TableZ1 - TableZ0), wood);
        foreach (var lx in new[] { TableX0 + 0.3, TableX1 - 0.3 })
            foreach (var lz in new[] { TableZ0 + 0.3, TableZ1 - 0.3 })
                m.Box(new DVec3(lx, floor + 0.36, lz), PartModel.Axes, new DVec3(0.08, 0.72, 0.08), wood);
        for (var x = TableX0 + 0.6; x < TableX1 - 0.3; x += 1.2)
            foreach (var (z, back) in new[] { (TableZ0 - 0.45, -0.22), (TableZ1 + 0.45, 0.22) })
            {
                m.Box(new DVec3(x, floor + 0.47, z), PartModel.Axes, new DVec3(0.5, 0.06, 0.5), chair);
                m.Box(new DVec3(x, floor + 0.8, z + back), PartModel.Axes, new DVec3(0.5, 0.6, 0.06), chair);
                m.Box(new DVec3(x, floor + 0.22, z), PartModel.Axes, new DVec3(0.06, 0.44, 0.06), chair);
            }
        m.Box(new DVec3(HallX0 + 0.06, floor + 2.1, (TableZ0 + TableZ1) * 0.5), PartModel.Axes, new DVec3(0.08, 1.8, 3.2), PartModel.Color(0.02, 0.04, 0.05, Finish.Matte));
        for (var x = -2.0; x <= 8.1; x += 3.4)
            for (var z = -18.0; z >= -24.1; z -= 3.0)
                m.Box(new DVec3(x, floor + hh - 0.03, z), PartModel.Axes, new DVec3(1.2, 0.04, 0.4), light);
    }

    /// <summary>Pupitres : caisson gris, pupitre incliné, trois écrans, sièges derrière.</summary>
    private static void AddDesks(PartModel m, IEnumerable<MissionDesk> desks)
    {
        var consoleGray = PartModel.Color(0.55, 0.57, 0.58, Finish.Paint);
        var consoleDark = PartModel.Color(0.12, 0.13, 0.14, Finish.Paint);
        var screen = PartModel.Color(0.05, 0.12, 0.1, Finish.Emissive);
        var bezel = PartModel.Color(0.08, 0.08, 0.09, Finish.Matte);
        var chair = PartModel.Color(0.2, 0.22, 0.3, Finish.Matte);
        foreach (var d in desks)
        {
            var c = d.Center;
            m.Box(c + new DVec3(0.0, 0.38, 0.0), PartModel.Axes, new DVec3(DeskWidth - 0.1, 0.76, DeskDepth), consoleGray);
            m.Box(c + new DVec3(0.0, 0.775, -0.25), PartModel.Axes, new DVec3(DeskWidth - 0.1, 0.03, 0.4), consoleDark);   // tablette
            var tilt = DQuat.FromAxisAngle(DVec3.UnitX, -0.35);
            var rot = (tilt.Rotate(DVec3.UnitX), tilt.Rotate(DVec3.UnitY), tilt.Rotate(DVec3.UnitZ));
            m.Box(c + new DVec3(0.0, 1.12, 0.22), rot, new DVec3(DeskWidth - 0.1, 0.7, 0.4), consoleGray);
            for (var i = -1; i <= 1; i++)
            {
                var sc = c + new DVec3(i * 0.78, 1.17, 0.0) + rot.Item3 * -0.205;
                m.Box(sc, rot, new DVec3(0.62, 0.48, 0.02), bezel);
                m.Box(sc + rot.Item3 * -0.012, rot, new DVec3(0.54, 0.40, 0.005), screen);
            }
            // rangée de boutons lumineux sous les écrans
            for (var i = 0; i < 10; i++)
                m.Box(c + new DVec3(-1.0 + i * 0.22, 0.83, -0.32), PartModel.Axes, new DVec3(0.05, 0.02, 0.05),
                    PartModel.Color(i % 3 == 0 ? 0.9 : 0.2, i % 3 == 1 ? 0.8 : 0.3, 0.2, Finish.Emissive));
            // sièges
            foreach (var sx in new[] { -0.7, 0.7 })
            {
                var seat = c + new DVec3(sx, 0.0, -0.95);
                m.Box(seat + new DVec3(0, 0.25, 0), PartModel.Axes, new DVec3(0.08, 0.5, 0.08), consoleDark);
                m.Box(seat + new DVec3(0, 0.5, 0), PartModel.Axes, new DVec3(0.5, 0.08, 0.5), chair);
                m.Box(seat + new DVec3(0, 0.85, -0.24), PartModel.Axes, new DVec3(0.5, 0.6, 0.08), chair);
            }
        }
    }

    /// <summary>Cadres sombres des écrans du mur avant (le contenu est tracé en lignes chaque frame).</summary>
    private static void AddScreenFrames(PartModel m, Layout layout)
    {
        // Mur des écrans : cadres sombres (le contenu est tracé en lignes chaque frame).
        foreach (var (x0, x1, y0, y1) in new[] { layout.Left, layout.Map, layout.Right })
            m.Box(new DVec3((x0 + x1) * 0.5, (y0 + y1) * 0.5, layout.ScreenZ + 0.12), PartModel.Axes,
                new DVec3(x1 - x0 + 0.3, y1 - y0 + 0.3, 0.2), PartModel.Color(0.02, 0.04, 0.05, Finish.Matte));
    }

    /// <summary>Mobilier seul (pupitres, sièges, cadres des écrans) pour une salle déjà construite.</summary>
    private static PartModel BuildFurniture(Layout layout)
    {
        var m = new PartModel();
        AddDesks(m, layout.Desks);
        AddScreenFrames(m, layout);
        if (layout.Briefing is { } board)
        {
            var normal = layout.BriefingRight.Cross(DVec3.UnitY); // vers le lecteur
            // Cadre du plan de vol : de 0,6 m sous la dernière ligne à 0,3 m au-dessus du titre.
            m.Box(board - normal * 0.03 + new DVec3(0.0, 0.1, 0.0), (layout.BriefingRight, DVec3.UnitY, normal),
                new DVec3(3.4, 1.8, 0.05), PartModel.Color(0.03, 0.05, 0.06, Finish.Matte));
        }
        return m;
    }

    private static PartModel BuildRoom()
    {
        var m = new PartModel();
        var carpet = PartModel.Color(0.18, 0.2, 0.26, Finish.Matte);
        var wall = PartModel.Color(0.42, 0.40, 0.36, Finish.Matte);
        var ceiling = PartModel.Color(0.3, 0.3, 0.32, Finish.Matte);
        var consoleGray = PartModel.Color(0.55, 0.57, 0.58, Finish.Paint);
        var consoleDark = PartModel.Color(0.12, 0.13, 0.14, Finish.Paint);
        var screen = PartModel.Color(0.05, 0.12, 0.1, Finish.Emissive);
        var bezel = PartModel.Color(0.08, 0.08, 0.09, Finish.Matte);
        var chair = PartModel.Color(0.2, 0.22, 0.3, Finish.Matte);
        var light = PartModel.Color(0.95, 0.92, 0.85, Finish.Emissive);

        var halfZ = (Front - Back) * 0.5;
        var midZ = (Front + Back) * 0.5;
        // Sol de la tranchée, murs, plafond (faces intérieures vers la salle).
        m.Box(new DVec3(0.0, -0.25, midZ), PartModel.Axes, new DVec3(2.0 * HalfX, 0.5, 2.0 * halfZ), carpet);
        m.Box(new DVec3(0.0, Height + 0.25, midZ), PartModel.Axes, new DVec3(2.0 * HalfX, 0.5, 2.0 * halfZ), ceiling);
        m.Box(new DVec3(HalfX + 0.25, Height * 0.5, midZ), PartModel.Axes, new DVec3(0.5, Height, 2.0 * halfZ), wall);
        m.Box(new DVec3(-HalfX - 0.25, Height * 0.5, midZ), PartModel.Axes, new DVec3(0.5, Height, 2.0 * halfZ), wall);
        m.Box(new DVec3(0.0, Height * 0.5, Front + 0.25), PartModel.Axes, new DVec3(2.0 * HalfX, Height, 0.5), PartModel.Color(0.1, 0.1, 0.11, Finish.Matte));
        // Mur du fond percé de la porte du couloir (sol du dernier gradin, 2,3 m de passage).
        var back = Rows[^1].Floor;
        m.Box(new DVec3((-HalfX + DoorX0) * 0.5, Height * 0.5, Back - 0.25), PartModel.Axes, new DVec3(DoorX0 + HalfX, Height, 0.5), wall);
        m.Box(new DVec3((DoorX1 + HalfX) * 0.5, Height * 0.5, Back - 0.25), PartModel.Axes, new DVec3(HalfX - DoorX1, Height, 0.5), wall);
        m.Box(new DVec3((DoorX0 + DoorX1) * 0.5, (back + 2.3 + Height) * 0.5, Back - 0.25), PartModel.Axes,
            new DVec3(DoorX1 - DoorX0, Height - back - 2.3, 0.5), wall);
        BuildEntrance(m, back, wall, carpet, ceiling, light);

        // Gradins : un plateau par rangée, jusqu'au mur du fond.
        for (var r = 1; r < Rows.Length; r++)
        {
            var zFront = Rows[r - 1].Z - 1.5;
            var zBack = r + 1 < Rows.Length ? Rows[r].Z - 1.5 : Back;
            var floor = Rows[r].Floor;
            m.Box(new DVec3(0.0, floor * 0.5, (zFront + zBack) * 0.5), PartModel.Axes,
                new DVec3(2.0 * HalfX, floor, zFront - zBack), carpet);
            // nez de marche clair
            m.Box(new DVec3(0.0, floor - 0.01, zFront - 0.03), PartModel.Axes, new DVec3(2.0 * HalfX, 0.03, 0.06), PartModel.Color(0.6, 0.55, 0.3, Finish.Matte));
        }

        AddDesks(m, Desks);
        AddScreenFrames(m, Mocr);

        // Baie vitrée de la salle des visiteurs au fond (au-dessus de la porte), rampes du plafond.
        m.Box(new DVec3(-1.5, 4.8, Back + 0.05), PartModel.Axes, new DVec3(12.0, 1.6, 0.05), PartModel.Color(0.1, 0.14, 0.18, Finish.Glass));
        for (var x = -7.5; x <= 7.6; x += 5.0)
            for (var zz = -6.0; zz <= 8.1; zz += 3.5)
                m.Box(new DVec3(x, Height - 0.05, zz), PartModel.Axes, new DVec3(1.6, 0.05, 0.4), light);
        return m;
    }
}
