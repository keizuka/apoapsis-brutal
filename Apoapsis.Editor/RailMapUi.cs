using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Carte du réseau ferré (vue de dessus, nord en haut, fond en relief) : voies (rouges quand un signal
/// est fermé, larges pour la grande vitesse), gares, aiguillages et jalons, trains en direct avec leur
/// état, colonies, position du vaisseau actif. Outils : choisir et relier (une gare puis une autre :
/// aperçu du tracé automatique, ligne normale ou à grande vitesse), poser une gare ou un dépôt au point
/// cliqué (jusqu'à 300 km des gares et colonies), déplacer une gare ; molette pour zoomer, glisser pour
/// se déplacer.
/// </summary>
public static class RailMapUi
{
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_CARTE_RESEAU") == "1";

    private static double _zoom = 1.0;
    private static (double X, double Y) _pan;
    private static float _dragged;
    private static string? _station, _train;
    private static string _status = "";

    /// <summary>Outil de la carte : choisir / relier, poser une gare, poser un dépôt, déplacer la gare choisie.</summary>
    public enum Tool { Select, Station, Depot, Move, Part, Measure }

    /// <summary>Règle : premier et second point cliqués (repère du corps).</summary>
    private static DVec3? _measureA, _measureB;

    /// <summary>Pièce posée par l'outil « Pièce » (choisie dans l'onglet Construire de la fenêtre Surface).</summary>
    public static string PartId = "";
    public static Tool Mode = Tool.Select;

    /// <summary>Gare posée par l'outil « Gare » ; ligne à grande vitesse pour la prochaine liaison ; cap du quai (°, 0 = est ; NaN : vers la gare la plus proche).</summary>
    public static string StationKind = "gare_voyageurs";
    public static bool HighSpeed;
    private static double _heading = double.NaN;

    // Fond en relief : grille de hauteurs de la vue, recalculée quand la vue change.
    private const int ReliefCells = 72;
    private static (DVec3 Center, double Spread, double PanX, double PanY, string Body) _reliefKey;
    private static double[]? _relief;
    private static (double Min, double Max) _reliefRange;

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(780f, 660f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new float2(720f, 560f), new float2(4000f, 4000f)); // la barre d'outils tient
        if (!ImGui.Begin("Réseau ferré"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        Flow.Wrapped(() => Draw(game));
        ImGui.End();
    }

    /// <summary>Contenu de la fenêtre (aussi un onglet de la fenêtre Surface).</summary>
    internal static void Draw(Apoapsis.Game.Game game)
    {
        var body = game.Vessel.RefBody;
        var tracks = game.Tracks.Where(t => t.Body == body.Id).ToList();
        var stations = new[] { game.Vessel }.Concat(game.Others)
            .Where(v => v.RefBody == body && !v.IsDebris && v.Landed && Apoapsis.Game.Game.StationPart(v) is not null).ToList();
        var frameNow = Apoapsis.Game.BodyFrame.At(body, game.System.Ut);
        var colonies = game.Others.Where(v => v.RefBody == body && v.Landed && !v.IsDebris && Apoapsis.Game.Game.StationPart(v) is null
            && !game.OnTrack(v) && v.Parts.Count > 1).ToList();
        DVec3 StationAt(Vessel st) => game.PartOnBody(st, Apoapsis.Game.Game.StationPart(st)!.Value);
        var plan = game.PlannedLink is { } p && game.VesselById(p.From)?.RefBody == body ? p : null;
        Tools(game);

        // Plan tangent au centre du réseau (ou au vaisseau sans réseau) : x vers l'est, y vers le nord.
        var points = tracks.SelectMany(t => new[] { t.EndA, t.EndB }).Concat(stations.Select(StationAt))
            .Concat(plan?.Waypoints ?? []).ToList();
        if (points.Count == 0)
            points.Add(frameNow.ToBody(game.Vessel.Position));
        var center = points.Aggregate(DVec3.Zero, (a, b) => a + b) / points.Count;
        var up = center.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = up.Cross(east);
        (double X, double Y) Plane(DVec3 q) => ((q - center).Dot(east), (q - center).Dot(north));
        var spread = Math.Max(2_000.0, points.Max(q => Math.Max(Math.Abs(Plane(q).X), Math.Abs(Plane(q).Y))) * 1.15) / _zoom;

        var origin = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        size.Y = Math.Max(size.Y - 70f, 120f);
        var scale = Math.Min(size.X, size.Y) * 0.5f / (float)spread;
        var mid = origin + size * 0.5f;
        float2 Screen(DVec3 q)
        {
            var (x, y) = Plane(q);
            return mid + new float2((float)(x - _pan.X) * scale, -(float)(y - _pan.Y) * scale);
        }

        // Zone de la carte : clic, glisser (déplacement), molette (zoom).
        var clicked = ImGui.InvisibleButton("##carte"u8, size);
        var io = ImGui.GetIO();
        if (ImGui.IsItemActive())
        {
            _dragged += Math.Abs(io.MouseDelta.X) + Math.Abs(io.MouseDelta.Y);
            _pan = (_pan.X - io.MouseDelta.X / scale, _pan.Y + io.MouseDelta.Y / scale);
        }
        if (ImGui.IsItemHovered() && io.MouseWheel != 0f)
            _zoom = Math.Clamp(_zoom * Math.Pow(1.2, io.MouseWheel), 0.01, 200.0);
        var mouse = ImGui.GetMousePos();
        var click = clicked && _dragged < 4f;
        if (!ImGui.IsItemActive())
            _dragged = 0f;

        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        dl.AddRectFilled(origin, origin + size, new ImColor8(14, 18, 24, 255), 4f);

        // Point du sol sous un point de la carte (repère du corps), à la hauteur du relief.
        var field = game.GroundFor(body)?.Field;
        DVec3 GroundAt(double x, double y)
        {
            var dir = (center + east * x + north * y).Normalized();
            return dir * (field is null ? body.Radius : field.Radius + field.Height(dir));
        }
        (double X, double Y) MapPoint(float2 screen) =>
            (_pan.X + (screen.X - mid.X) / scale, _pan.Y - (screen.Y - mid.Y) / scale);
        if (field is not null)
            DrawRelief(dl, field, center, east, north, spread, origin, size, mid, scale);

        // Échelle : un trait d'une longueur ronde.
        var bar = Math.Pow(10.0, Math.Floor(Math.Log10(spread * 0.6)));
        var barStart = origin + new float2(12f, size.Y - 16f);
        dl.AddLine(barStart, barStart + new float2((float)bar * scale, 0f), new ImColor8(200, 200, 200, 255), 2f);
        dl.AddText(barStart + new float2(0f, -16f), new ImColor8(200, 200, 200, 255), bar >= 1000.0 ? $"{bar / 1000.0:0} km" : $"{bar:0} m");
        dl.AddText(origin + new float2(size.X - 22f, 6f), new ImColor8(255, 120, 100, 255), "N"u8);

        // Voies : traits suivant le tracé ; rouge si un signal d'entrée est fermé.
        foreach (var t in tracks)
        {
            var red = game.BlockedFrom(t, true) || game.BlockedFrom(t, false);
            var color = red ? new ImColor8(240, 90, 70, 255) : new ImColor8(150, 200, 150, 255);
            if (t.HighSpeed)
                Polyline(dl, t, Screen, new ImColor8(255, 255, 255, 90), 6f); // liseré : ligne à grande vitesse
            Polyline(dl, t, Screen, color, t.Offset != 0.0 || t.Platform > 0 ? 2f : 3f);
        }
        // Colonies (repères gris) : d'où partira la voie.
        foreach (var c in colonies)
        {
            var q = Screen(frameNow.ToBody(c.Position));
            dl.AddCircleFilled(q, 4f, new ImColor8(170, 170, 175, 255));
            dl.AddText(q + new float2(7f, -7f), new ImColor8(170, 170, 175, 255), c.Name);
        }
        // Tracé automatique prévu : bleu clair.
        foreach (var t in plan?.Route ?? [])
            Polyline(dl, t, Screen, new ImColor8(120, 190, 255, 200), 2f);

        // Aiguillages et jalons.
        foreach (var j in game.Junctions.Where(j => j.Body == body.Id))
        {
            var q = Screen(j.Position);
            if (j.Name.StartsWith("Jalon", StringComparison.Ordinal))
                dl.AddCircleFilled(q, 2f, new ImColor8(150, 150, 150, 255));
            else
                dl.AddQuadFilled(q + new float2(0f, -5f), q + new float2(5f, 0f), q + new float2(0f, 5f), q + new float2(-5f, 0f), new ImColor8(240, 200, 60, 255));
        }

        // Gares (carré bleu et nom ; anneau autour de la gare choisie).
        string? hover = null;
        Vessel? clickedStation = null;
        var labels = new List<float2>();
        foreach (var st in stations)
        {
            var q = Screen(StationAt(st));
            var depot = Apoapsis.Game.Game.IsDepot(st);
            dl.AddRectFilled(q - new float2(6f, 6f), q + new float2(6f, 6f), depot ? new ImColor8(160, 110, 220, 255) : new ImColor8(70, 130, 230, 255), 2f);
            // Noms des gares proches les uns sous les autres plutôt que superposés.
            var label = q + new float2(9f, -8f);
            while (labels.Any(l => Math.Abs(l.X - label.X) < 90f && Math.Abs(l.Y - label.Y) < 14f))
                label.Y += 14f;
            labels.Add(label);
            dl.AddText(label, new ImColor8(230, 235, 245, 255), st.Name);
            if (st.Id == _station)
                dl.AddCircle(q, 11f, new ImColor8(255, 230, 120, 255), 20, 2f);
            var d = mouse - q;
            if (d.X * d.X + d.Y * d.Y < 100f)
            {
                hover = $"{st.Name} ({(depot ? "dépôt" : "gare")}) : clic pour la choisir, puis clic sur une autre pour les relier";
                clickedStation = st;
            }
        }

        // Trains (rond orange), état au survol.
        Vessel? clickedTrain = null;
        foreach (var (id, state) in game.Trains)
        {
            if (game.VesselById(id) is not { } v || game.TrackById(state.Track) is not { } t || t.Body != body.Id)
                continue;
            var q = Screen(Apoapsis.Game.Game.ArcPoint(t, state.S));
            dl.AddCircleFilled(q, 6f, id == _train ? new ImColor8(255, 230, 120, 255) : new ImColor8(255, 150, 40, 255));
            dl.AddText(q + new float2(8f, 2f), new ImColor8(255, 200, 140, 255), v.Name);
            var d = mouse - q;
            if (d.X * d.X + d.Y * d.Y < 81f)
            {
                hover = $"{v.Name} : {state.State}";
                clickedTrain = v;
            }
        }

        // Vaisseau actif.
        var here = Screen(frameNow.ToBody(game.Vessel.Position));
        dl.AddCircle(here, 8f, new ImColor8(255, 255, 255, 255), 16, 2f);

        // Règle : deux clics ; distance au sol, dénivelé et cap affichés le long du trait.
        if (Mode == Tool.Measure)
        {
            if (ImGui.IsItemHovered())
            {
                var (mx, my) = MapPoint(mouse);
                var under = GroundAt(mx, my);
                if (click)
                {
                    if (_measureA is null || _measureB is not null)
                        (_measureA, _measureB) = (under, null);
                    else
                        _measureB = under;
                    click = false;
                }
                var end = _measureB ?? (_measureA is not null ? under : (DVec3?)null);
                if (_measureA is { } a && end is { } b)
                {
                    var arc = Math.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1.0, 1.0)) * body.Radius;
                    var (ea, na) = (Plane(a), Plane(b));
                    var cap = (Math.Atan2(na.X - ea.X, na.Y - ea.Y) * 180.0 / Math.PI + 360.0) % 360.0;
                    var (sa, sb) = (Screen(a), Screen(b));
                    dl.AddLine(sa, sb, new ImColor8(255, 240, 120, 255), 2f);
                    dl.AddCircleFilled(sa, 4f, new ImColor8(255, 240, 120, 255));
                    dl.AddCircleFilled(sb, 4f, new ImColor8(255, 240, 120, 255));
                    var label = $"{(arc >= 1000.0 ? $"{arc / 1000.0:0.00} km" : $"{arc:0} m")}, dénivelé {b.Length() - a.Length():+0;-0} m, cap {cap:0}°";
                    dl.AddText((sa + sb) * 0.5f + new float2(8f, -18f), new ImColor8(255, 240, 120, 255), label);
                    hover = $"Règle : {label}" + (_measureB is null ? " (clic pour fixer le second point)" : " (clic : nouvelle mesure)");
                }
                else
                    hover = "Règle : clique le premier point.";
            }
        }

        // Outils de pose : fantôme de la gare sous le curseur (dalle orientée), clic pour construire.
        var placing = Mode is Tool.Station or Tool.Depot || (Mode == Tool.Part && PartId.Length > 0) || (Mode == Tool.Move && _station is not null);
        if (placing && ImGui.IsItemHovered())
        {
            var (mx, my) = MapPoint(mouse);
            var ground = GroundAt(mx, my);
            var heading = Heading(game, ground, Mode == Tool.Move ? _station : null);
            var (ex, ny) = (Math.Cos(heading * Math.PI / 180.0), Math.Sin(heading * Math.PI / 180.0));
            var length = Math.Max(14f, 60f * scale);
            var axis = new float2((float)ex, -(float)ny) * (length * 0.5f);
            var across = new float2((float)ny, (float)ex) * Math.Max(4f, 6f * scale);
            var tint = Mode == Tool.Depot ? new ImColor8(160, 110, 220, 200) : new ImColor8(70, 130, 230, 200);
            dl.AddQuadFilled(mouse - axis - across, mouse + axis - across, mouse + axis + across, mouse - axis + across, tint);
            var why = game.OutOfMapReach(ground);
            var what = Mode switch
            {
                Tool.Depot => "Dépôt",
                Tool.Move => "Déplacer ici",
                Tool.Part => game.Catalog.Templates.GetValueOrDefault(PartId)?.Name ?? "Pièce",
                _ => "Gare",
            };
            hover = why.Length > 0 ? why : $"{what} : clic pour construire ici (cap {heading:0}°)";
            if (click)
            {
                _status = Place(game, ground, heading);
                click = false;
            }
        }
        dl.PopClipRect();

        if (click)
            Click(game, clickedStation, clickedTrain);
        ImGui.TextDisabled(hover ?? "Vert : voie libre ; rouge : signal fermé ; blanc large : grande vitesse ; jaune : aiguillage ; orange : train ; gris : colonie ; cercle : toi.");
        Selection(game);
    }

    private static void Polyline(ImDrawListPtr dl, Track t, Func<DVec3, float2> screen, ImColor8 color, float width)
    {
        var steps = Math.Clamp((int)(t.Length / 50.0), 2, 120);
        var previous = screen(Apoapsis.Game.Game.ArcPoint(t, 0.0));
        for (var k = 1; k <= steps; k++)
        {
            var next = screen(Apoapsis.Game.Game.ArcPoint(t, t.Length * k / steps));
            dl.AddLine(previous, next, color, width);
            previous = next;
        }
    }

    /// <summary>Clic sur la carte : une gare (la choisir, ou relier la gare choisie à elle), un train, ou rien (désélectionne).</summary>
    private static void Click(Apoapsis.Game.Game game, Vessel? station, Vessel? train)
    {
        _status = "";
        if (train is not null)
        {
            (_train, _station) = (train.Id, null);
            return;
        }
        if (station is null)
        {
            (_station, _train) = (null, null);
            return;
        }
        if (_station is { } first && first != station.Id && game.VesselById(first) is { } from)
        {
            // Deuxième gare : aperçu du tracé automatique entre les deux (ligne normale ou à grande vitesse).
            _status = ColonyUi.PlanLink(game, from, station, HighSpeed) ?? "";
            _station = null;
            return;
        }
        (_station, _train) = (station.Id, null);
    }

    /// <summary>Barre d'outils : choisir / relier, gare (type), dépôt, déplacer ; ligne à grande vitesse ; cap du quai.</summary>
    private static void Tools(Apoapsis.Game.Game game)
    {
        var tools = new List<(Tool, string)> { (Tool.Select, "Choisir / relier"), (Tool.Station, "Poser une gare"), (Tool.Depot, "Poser un dépôt"), (Tool.Move, "Déplacer"), (Tool.Measure, "Mesurer") };
        if (game.Catalog.Templates.GetValueOrDefault(PartId) is { } chosenPart)
            tools.Add((Tool.Part, $"Poser : {chosenPart.Name}"));
        var firstTool = true;
        foreach (var (tool, label) in tools)
        {
            if (!firstTool)
                Flow.Next(label, box: true);
            firstTool = false;
            if (ImGui.RadioButton(label, Mode == tool))
                Mode = tool;
        }
        Flow.Next("Grande vitesse"u8, box: true);
        ImGui.Checkbox("Grande vitesse"u8, ref HighSpeed);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Liaisons suivantes en ligne à grande vitesse (500 km/h, courbes larges, +50 % de matériaux) ;\nsinon ligne normale (120 km/h)."u8);
        if (Mode == Tool.Station)
        {
            ImGui.SetNextItemWidth(220f);
            var kinds = game.Catalog.All.Where(p => p.Module("rail_station") is not null && p.Module("depot") is null).OrderBy(p => p.SizeX).ToList();
            var current = kinds.FirstOrDefault(k => k.Id == StationKind)?.Name ?? StationKind;
            if (ImGui.BeginCombo("Type##typegare"u8, current))
            {
                foreach (var k in kinds)
                    if (ImGui.Selectable(k.Name, k.Id == StationKind))
                        StationKind = k.Id;
                ImGui.EndCombo();
            }
            ImGui.SameLine();
        }
        if (Mode is Tool.Station or Tool.Depot or Tool.Move or Tool.Part)
        {
            var auto = double.IsNaN(_heading);
            if (ImGui.Checkbox("Quai vers la gare la plus proche"u8, ref auto))
                _heading = auto ? double.NaN : 0.0;
            if (!auto)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(160f);
                var h = (float)_heading;
                if (ImGui.SliderFloat("Cap du quai (°)"u8, ref h, 0f, 180f, "%.0f"u8))
                    _heading = h;
            }
            if (Mode == Tool.Move && _station is null)
                ImGui.TextDisabled("Choisis d'abord la gare à déplacer (outil « Choisir »), puis clique où la mettre."u8);
        }
    }

    /// <summary>Cap du quai d'une gare posée en <paramref name="ground"/> : choisi, ou vers la gare la plus proche (0 = est).</summary>
    private static double Heading(Apoapsis.Game.Game game, DVec3 ground, string? except)
    {
        if (!double.IsNaN(_heading))
            return _heading;
        var body = game.Vessel.RefBody;
        var nearest = new[] { game.Vessel }.Concat(game.Others)
            .Where(v => v.RefBody == body && v.Landed && v.Id != except && Apoapsis.Game.Game.StationPart(v) is not null)
            .Select(v => game.PartOnBody(v, Apoapsis.Game.Game.StationPart(v)!.Value))
            .OrderBy(q => (q - ground).LengthSquared()).Cast<DVec3?>().FirstOrDefault();
        if (nearest is not { } toward)
            return 0.0;
        var up = ground.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = up.Cross(east);
        var d = toward - ground;
        var heading = Math.Atan2(d.Dot(north), d.Dot(east)) * 180.0 / Math.PI;
        return (heading % 180.0 + 180.0) % 180.0; // un quai n'a pas de sens
    }

    /// <summary>Clic de pose : construit la gare ou le dépôt (ou déplace la gare choisie) ; la nouvelle gare est choisie pour la relier.</summary>
    private static string Place(Apoapsis.Game.Game game, DVec3 ground, double heading)
    {
        SurfaceUi.Checkpoint(game);
        if (Mode == Tool.Move)
        {
            if (_station is not { } id || game.VesselById(id) is not { } moving)
                return "Choisis d'abord une gare.";
            var moved = game.MoveStation(moving, ground, heading, fromMap: true);
            if (moved.Length == 0)
                Mode = Tool.Select;
            return moved.Length == 0 ? $"{moving.Name} déplacée." : moved;
        }
        var partId = Mode == Tool.Depot ? "depot_ferroviaire_df1" : Mode == Tool.Part ? PartId : StationKind;
        if (game.Catalog.Templates.GetValueOrDefault(partId) is not { } part)
            return "Gare inconnue.";
        var count = game.Others.Count(o => Apoapsis.Game.Game.StationPart(o) is not null) + 1;
        var name = Mode == Tool.Depot ? $"Dépôt {count}" : $"Gare {count}";
        if (Mode == Tool.Part && part.Module("rail_station") is null)
        {
            // Pièce de colonie : posée, l'outil reste armé pour en poser d'autres.
            var placed = game.PlaceStructure(part, part.Name, ground, heading, fromMap: true);
            return placed.Length == 0 ? $"{part.Name} posé." : placed;
        }
        var why = game.PlaceStructure(part, name, ground, heading, fromMap: true);
        if (why.Length > 0)
            return why;
        var built = game.Others.Last();
        (_station, _train, Mode) = (built.Id, null, Tool.Select);
        return $"{built.Name} construite : clique sur une autre gare pour les relier{(HighSpeed ? " (grande vitesse)" : "")}.";
    }

    /// <summary>
    /// Fond en relief de la vue : grille de hauteurs (recalculée quand la vue change), teinte de la plus
    /// basse (bleu-gris) à la plus haute (sable), ombrage de pente éclairé du nord-ouest.
    /// </summary>
    private static void DrawRelief(ImDrawListPtr dl, Apoapsis.Game.TerrainField field, DVec3 center, DVec3 east, DVec3 north, double spread,
        float2 origin, float2 size, float2 mid, float scale)
    {
        var n = ReliefCells;
        var key = (center, spread, _pan.X, _pan.Y, field.GetHashCode().ToString());
        var (hx, hy) = (size.X * 0.5 / scale, size.Y * 0.5 / scale);
        var (cw, ch) = (2.0 * hx / n, 2.0 * hy / n);
        if (_relief is null || _reliefKey != key)
        {
            _reliefKey = key;
            _relief = new double[(n + 1) * (n + 1)];
            for (var j = 0; j <= n; j++)
                for (var i = 0; i <= n; i++)
                {
                    var (x, y) = (_pan.X - hx + i * cw, _pan.Y + hy - j * ch);
                    _relief[j * (n + 1) + i] = field.Height((center + east * x + north * y).Normalized());
                }
            _reliefRange = (_relief.Min(), Math.Max(_relief.Max(), _relief.Min() + 1.0));
        }
        var (lo, hi) = _reliefRange;
        var (sw, sh) = (size.X / n, size.Y / n);
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                var h = _relief[j * (n + 1) + i];
                var f = (h - lo) / (hi - lo);
                // Pente vers le sud-est (lumière du nord-ouest) : clair face à la lumière, sombre derrière.
                var slope = (_relief[j * (n + 1) + i] - _relief[(j + 1) * (n + 1) + i + 1]) / Math.Max(Math.Sqrt(cw * cw + ch * ch), 1.0);
                var light = Math.Clamp(0.75 + slope * 4.0, 0.35, 1.2);
                var (r, g, b) = (40.0 + 110.0 * f, 48.0 + 95.0 * f, 60.0 + 60.0 * f);
                var color = new ImColor8((byte)Math.Clamp(r * light, 0, 255), (byte)Math.Clamp(g * light, 0, 255), (byte)Math.Clamp(b * light, 0, 255), 255);
                var a = origin + new float2(i * sw, j * sh);
                dl.AddRectFilled(a, a + new float2(sw + 1f, sh + 1f), color);
            }
    }

    /// <summary>Sous la carte : la gare ou le train choisi et ses actions, le tracé prévu.</summary>
    private static void Selection(Apoapsis.Game.Game game)
    {
        if (game.PlannedLink is { } plan && game.VesselById(plan.From) is { } a && game.VesselById(plan.To) is { } b)
        {
            ImGui.Text($"{a.Name} - {b.Name}");
            ImGui.SameLine();
            if (ColonyUi.PlanControls(game, plan) is { } built)
                _status = built.Length == 0 ? $"Voie posée : {a.Name} - {b.Name}" : built;
        }
        if (_station is { } sid && game.VesselById(sid) is { } st)
        {
            ImGui.Text($"{st.Name} choisie : clique sur une autre gare pour les relier.");
        }
        if (_train is { } tid && game.VesselById(tid) is { } train && game.Trains.TryGetValue(tid, out var s))
        {
            ImGui.Text($"{train.Name} : {s.State}");
            if (train != game.Vessel && ImGui.SmallButton("Prendre les commandes"u8))
                game.SwitchTo(train);
            Flow.Next(s.Auto ? "Arrêter la navette"u8 : "Navette"u8);
            if (ImGui.SmallButton(s.Auto ? "Arrêter la navette"u8 : "Navette"u8))
                s.Auto = !s.Auto && s.Stops.Count > 0;
            Flow.Next("Au dépôt"u8);
            if (ImGui.SmallButton("Au dépôt"u8))
                _status = game.SendToDepot(train);
            Flow.Next("Gares et trains"u8);
            if (ImGui.SmallButton("Gares et trains"u8))
                SurfaceUi.Show(SurfaceUi.Tab.Trains);
        }
        if (_status.Length > 0)
            ImGui.TextColored(new float4(1f, 0.8f, 0.45f, 1f), _status);
    }
}
