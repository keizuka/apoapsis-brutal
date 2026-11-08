using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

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
    public static bool Blocked(double x, double z)
    {
        const double r = 0.3;
        if (x < -HalfX + r || x > HalfX - r || z > Front - 1.0 || z < Back + r)
            return true;
        foreach (var d in Desks)
            if (Math.Abs(x - d.Center.X) < DeskWidth * 0.5 + r - 0.05 && Math.Abs(z - d.Center.Z) < DeskDepth * 0.5 + r)
                return true;
        return false;
    }

    /// <summary>Pupitre devant lequel se tient le marcheur (à moins de 1,6 m, regard vers lui), ou null.</summary>
    public static MissionDesk? DeskInFront(DVec3 eye, DVec3 forward)
    {
        MissionDesk? best = null;
        var bestScore = double.MaxValue;
        foreach (var d in Desks)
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

    private readonly SceneView _scene = new()
    {
        Bodies = new SceneBody[SceneView.MaxBodies],
        Lines = new LineVertex[SceneView.MaxLineVertices],
        MeshVertices = new MeshVertex[SceneView.MaxMeshVertices],
        MeshIndices = new uint[SceneView.MaxMeshIndices],
        CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices],
        CockpitIndices = new uint[SceneView.MaxCockpitIndices],
    };

    private readonly PartModel _room = BuildRoom();
    private readonly PartModel _person = BuildPerson();

    /// <summary>Contrôleur debout (chemise blanche, cravate, pantalon sombre), origine aux pieds, face à +Z.</summary>
    private static PartModel BuildPerson()
    {
        var m = new PartModel();
        var trousers = PartModel.Color(0.12, 0.13, 0.17, Finish.Matte);
        var shirt = PartModel.Color(0.92, 0.92, 0.9, Finish.Matte);
        var skin = PartModel.Color(0.78, 0.6, 0.48, Finish.Matte);
        foreach (var sx in new[] { -0.1, 0.1 })
            m.Box(new DVec3(sx, 0.45, 0.0), PartModel.Axes, new DVec3(0.14, 0.9, 0.18), trousers);
        m.Box(new DVec3(0.0, 1.2, 0.0), PartModel.Axes, new DVec3(0.42, 0.62, 0.24), shirt);
        m.Box(new DVec3(0.0, 1.2, 0.125), PartModel.Axes, new DVec3(0.06, 0.5, 0.01), PartModel.Color(0.15, 0.2, 0.45, Finish.Matte));
        foreach (var sx in new[] { -0.26, 0.26 })
            m.Box(new DVec3(sx, 1.15, 0.0), PartModel.Axes, new DVec3(0.1, 0.6, 0.12), shirt);
        m.Box(new DVec3(0.0, 1.66, 0.0), PartModel.Axes, new DVec3(0.2, 0.24, 0.22), skin);
        m.Box(new DVec3(0.0, 1.8, -0.01), PartModel.Axes, new DVec3(0.21, 0.06, 0.23), PartModel.Color(0.2, 0.14, 0.1, Finish.Matte));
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
        IReadOnlyList<(DVec3 Position, double Yaw)> walkers)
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
        foreach (var (position, yaw) in walkers)
            VesselMesh.AddModel(s, _person, position - camPos, DQuat.FromAxisAngle(DVec3.UnitY, yaw));

        Screens(game, s, camPos);
        VesselMesh.FlushGlass(s);
        return s;
    }

    // ------------------------------------------------------------------ écrans

    private static void Line(SceneView s, DVec3 camPos, DVec3 a, DVec3 b, uint color)
    {
        if (s.LineVertexCount + 2 > SceneView.MaxLineVertices)
            return;
        var p = (a - camPos) / 1000.0;
        var q = (b - camPos) / 1000.0;
        s.Lines[s.LineVertexCount++] = new LineVertex { X = (float)p.X, Y = (float)p.Y, Z = (float)p.Z, Color = color };
        s.Lines[s.LineVertexCount++] = new LineVertex { X = (float)q.X, Y = (float)q.Y, Z = (float)q.Z, Color = color };
    }

    private void Screens(Game game, SceneView s, DVec3 camPos)
    {
        var v = game.Control.Tracked(game);
        var body = v.RefBody;
        var z = Front - 0.32;
        var grid = LineVertex.Rgb(30, 70, 60);
        var land = LineVertex.Rgb(60, 150, 90);
        var track = LineVertex.Rgb(255, 210, 60);
        var white = LineVertex.Rgb(230, 230, 230);
        var cyan = LineVertex.Rgb(90, 220, 255);
        var magenta = LineVertex.Rgb(255, 110, 230);

        // Carte du monde (projection équirectangulaire) : quadrillage, terres, stations, trace.
        var (mx0, mx1, my0, my1) = MapScreen;
        DVec3 Map(double lat, double lon) => new(mx0 + (lon + 180.0) / 360.0 * (mx1 - mx0), my0 + (lat + 90.0) / 180.0 * (my1 - my0), z);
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
        var here = Map(LatLon(ut).Lat, LatLon(ut).Lon);
        for (var k = 0; k < 8; k++)
        {
            var a = k * Math.PI / 4.0;
            Line(s, camPos, here, here + new DVec3(Math.Cos(a) * 0.14, Math.Sin(a) * 0.14, 0), white);
        }

        // Écran gauche : orbite dans son plan, après les nœuds prévus.
        var (lx0, lx1, ly0, ly1) = LeftScreen;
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
        DVec3 Plot(DVec3 r) => center + new DVec3(r.Dot(px) * k2, r.Dot(py) * k2, 0.0);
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
        var (rx0, rx1, ry0, ry1) = RightScreen;
        var met = game.MissionStart < 0.0 ? 0.0 : game.System.Ut - game.MissionStart;
        var t = TimeSpan.FromSeconds(Math.Max(met, 0.0));
        SevenSegments(s, camPos, new DVec3(rx0 + 0.3, ry1 - 1.1, z), $"{(int)t.TotalHours % 1000:000}:{t.Minutes:00}:{t.Seconds:00}", 0.6, track);
        SevenSegments(s, camPos, new DVec3(rx0 + 0.3, ry0 + 0.5, z), $"{Math.Clamp(v.AltitudeM / 1000.0, 0.0, 99999.0):00000}", 0.6, cyan);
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
                Line(s, camPos, origin + new DVec3(x + 0.05, h * 0.3, 0), origin + new DVec3(x + 0.05, h * 0.34, 0), color);
                Line(s, camPos, origin + new DVec3(x + 0.05, h * 0.66, 0), origin + new DVec3(x + 0.05, h * 0.7, 0), color);
                x += w * 0.5;
                continue;
            }
            var m = c switch
            {
                '0' => 0b1111110, '1' => 0b0110000, '2' => 0b1101101, '3' => 0b1111001, '4' => 0b0110011,
                '5' => 0b1011011, '6' => 0b1011111, '7' => 0b1110000, '8' => 0b1111111, '9' => 0b1111011, _ => 0,
            };
            DVec3 P(double px, double py) => origin + new DVec3(x + px * w, py * h, 0);
            (DVec3, DVec3)[] seg = [(P(0, 1), P(1, 1)), (P(1, 1), P(1, 0.5)), (P(1, 0.5), P(1, 0)), (P(0, 0), P(1, 0)),
                (P(0, 0), P(0, 0.5)), (P(0, 0.5), P(0, 1)), (P(0, 0.5), P(1, 0.5))];
            for (var i = 0; i < 7; i++)
                if ((m & (1 << (6 - i))) != 0)
                    Line(s, camPos, seg[i].Item1, seg[i].Item2, color);
            x += w * 1.45;
        }
    }

    // ------------------------------------------------------------------ salle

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
        m.Box(new DVec3(0.0, Height * 0.5, Back - 0.25), PartModel.Axes, new DVec3(2.0 * HalfX, Height, 0.5), wall);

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

        // Pupitres : caisson gris, pupitre incliné, trois écrans, siège derrière.
        foreach (var d in Desks)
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

        // Mur des écrans : cadres sombres (le contenu est tracé en lignes chaque frame).
        foreach (var (x0, x1, y0, y1) in new[] { LeftScreen, MapScreen, RightScreen })
            m.Box(new DVec3((x0 + x1) * 0.5, (y0 + y1) * 0.5, Front - 0.2), PartModel.Axes,
                new DVec3(x1 - x0 + 0.3, y1 - y0 + 0.3, 0.2), PartModel.Color(0.02, 0.04, 0.05, Finish.Matte));

        // Baie vitrée de la salle des visiteurs au fond, rampes du plafond.
        m.Box(new DVec3(0.0, 4.6, Back + 0.05), PartModel.Axes, new DVec3(14.0, 1.8, 0.05), PartModel.Color(0.1, 0.14, 0.18, Finish.Glass));
        for (var x = -7.5; x <= 7.6; x += 5.0)
            for (var zz = -6.0; zz <= 8.1; zz += 3.5)
                m.Box(new DVec3(x, Height - 0.05, zz), PartModel.Axes, new DVec3(1.6, 0.05, 0.4), light);
        return m;
    }
}
