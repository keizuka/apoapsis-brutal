using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Écrans multifonctions (MFD) du cockpit, port des pages Godot
/// (<c>core/cockpit/mfd</c>) en ImGui : deux écrans, chacun avec ses onglets
/// VOL, ORB, SYS, PIL, AMR, MAN, TRF. Le dessin suit la charte d'origine —
/// vert phosphore sur fond noir, ambre pour les alertes, cyan pour les consignes.
/// </summary>
public static class MfdUi
{
    /// <summary>Nombre d'écrans affichés : 0, 1 ou 2 (F2 fait le tour ; le cockpit en ouvre un).</summary>
    public static int Screens;

    public static bool Open
    {
        get => Screens > 0;
        set => Screens = value ? Math.Max(Screens, 1) : 0;
    }

    private const float Width = 480f;
    private const float Height = 380f;

    private static readonly ImColor8 Green = new(89, 255, 140, 255);
    private static readonly ImColor8 Amber = new(255, 184, 64, 255);
    private static readonly ImColor8 Cyan = new(102, 217, 255, 255);
    private static readonly ImColor8 Dim = new(89, 115, 107, 255);
    private static readonly ImColor8 Red = new(255, 77, 64, 255);
    private static readonly ImColor8 Background = new(4, 8, 8, 255);
    private static readonly ImColor8 Frame = new(30, 90, 55, 255);

    private static readonly string[] Pages = ["VOL", "ORB", "SYS", "PIL", "AMR", "MAN", "TRF"];
    // Écrans 0-1 : fenêtres flottantes ; 2-4 : planche du cockpit (SYS, VOL, PIL comme le jeu Godot).
    // 5 : écran central haut de la planche de la navette (ORB).
    private static readonly int[] Page = [0, 1, 2, 0, 3, 1];

    // État propre aux pages.
    private static bool _stageArmed;
    private static double _manStep = 10.0;
    private static int _trfSource;
    private static int _trfDestination = 1;

    /// <summary>Ouvre un écran sur une page (0 = VOL … 6 = TRF), pour une action de planche.</summary>
    public static void ShowPage(int index)
    {
        Page[0] = Math.Clamp(index, 0, Pages.Length - 1);
        Screens = Math.Max(Screens, 1);
    }

    public static void Toggle() => Screens = (Screens + 1) % 3;

    /// <summary><c>APOAPSIS_MFD=VOL,ORB</c> : écrans ouverts au lancement sur ces pages (mise au point).</summary>
    static MfdUi()
    {
        var value = Environment.GetEnvironmentVariable("APOAPSIS_MFD");
        if (string.IsNullOrWhiteSpace(value))
            return;
        var names = value.Split(',', StringSplitOptions.TrimEntries);
        Screens = Math.Min(names.Length, 2);
        for (var i = 0; i < Math.Min(names.Length, 2); i++)
            Page[i] = Math.Max(Array.IndexOf(Pages, names[i].ToUpperInvariant()), 0);
    }

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open || game.View != ViewMode.Flight)
            return;

        var display = ImGui.GetIO().DisplaySize;
        for (var screen = 0; screen < Screens; screen++)
        {
            // Côte à côte à droite si la fenêtre est assez large, sinon en cascade.
            var sideBySide = display.X >= 2f * (Width + 24f) + 340f;
            var x = sideBySide
                ? display.X - (2 - screen) * (Width + 24f)
                : display.X - (Width + 24f) - (1 - screen) * 160f;
            var y = sideBySide ? 64f : 64f + screen * 90f;
            ImGui.SetNextWindowPos(new float2(Math.Max(x, 12f), y), ImGuiCond.FirstUseEver);
            // Taille de l'interface (Options → Affichage) : l'écran suit, texte et tracés compris.
            var scale = ImGui.GetStyle().FontScaleMain;
            ImGui.SetNextWindowSize(new float2(Width * scale + 16f, Height * scale + 64f * scale), scale != _lastScale ? ImGuiCond.Always : ImGuiCond.FirstUseEver);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, new ImColor8(10, 14, 13, 245));
            var title = screen == 0 ? "MFD 1"u8 : "MFD 2"u8;
            if (ImGui.Begin(title, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse))
            {
                // Écran sorti de la fenêtre (position mémorisée, fenêtre réduite) : on le ramène.
                var pos = ImGui.GetWindowPos();
                if (pos.X < -40f || pos.Y < 0f || pos.X > display.X - 80f || pos.Y > display.Y - 80f)
                    ImGui.SetWindowPos(new float2(Math.Max(x, 12f), y));

                Tabs(screen, scale);
                Screen(game, screen, scale);
            }
            ImGui.End();
            ImGui.PopStyleColor();
        }
        _lastScale = ImGui.GetStyle().FontScaleMain;
    }

    private static float _lastScale = 1f;

    // ------------------------------------------------------------------ cadre

    private static void Tabs(int screen, float scale = 1f)
    {
        for (var i = 0; i < Pages.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            var active = Page[screen] == i;
            ImGui.PushStyleColor(ImGuiCol.Button, active ? new ImColor8(40, 110, 70, 255) : new ImColor8(8, 26, 20, 255));
            ImGui.PushStyleColor(ImGuiCol.Text, active ? new ImColor8(220, 255, 230, 255) : Green);
            if (ImGui.Button($"{Pages[i]}##{screen}", new float2(60f * scale, 0f)))
                Page[screen] = i;
            ImGui.PopStyleColor(2);
        }
    }

    /// <summary>
    /// Dessine l'écran <paramref name="screen"/> (onglets puis page) au point
    /// <paramref name="origin"/> de la fenêtre courante : sert à la planche du cockpit.
    /// </summary>
    public static void DrawPanelScreen(Apoapsis.Game.Game game, int screen, float2 origin)
    {
        ImGui.SetCursorScreenPos(origin);
        Tabs(screen);
        ImGui.SetCursorScreenPos(origin + new float2(0f, 36f));
        Screen(game, screen);
    }

    /// <summary>Hauteur d'un écran avec ses onglets (pixels).</summary>
    public const float PanelScreenHeight = Height + 36f;

    /// <summary>Écran à l'échelle <paramref name="scale"/> (1 sur la planche du cockpit, la taille d'interface en fenêtre).</summary>
    private static void Screen(Apoapsis.Game.Game game, int screen, float scale = 1f)
    {
        var origin = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(origin, origin + new float2(Width, Height) * scale, Background, 6f);
        dl.AddRect(origin, origin + new float2(Width, Height) * scale, Frame, 6f, ImDrawFlags.None, 2f);

        var page = new PageContext(game, dl, origin, screen, scale);
        switch (Page[screen])
        {
            case 0: Flight(page); break;
            case 1: OrbitPage(page); break;
            case 2: Systems(page); break;
            case 3: Pilot(page); break;
            case 4: Docking(page); break;
            case 5: Maneuver(page); break;
            case 6: TransferPage(page); break;
        }

        ImGui.SetCursorScreenPos(origin + new float2(0f, (Height + 4f) * scale));
        ImGui.Dummy(new float2(Width * scale, 1f));
    }

    /// <summary>
    /// Contexte de dessin d'une page : jeu, draw list, coin haut-gauche de l'écran, échelle. Les pages dessinent en
    /// coordonnées de page (480 × 380) ; l'échelle les porte à la taille d'interface.
    /// </summary>
    private readonly record struct PageContext(Apoapsis.Game.Game Game, ImDrawListPtr Dl, float2 Origin, int Screen, float Scale = 1f)
    {
        public Vessel Vessel => Game.Vessel;

        /// <summary>Point de la page à l'écran.</summary>
        public float2 At(float x, float y) => Origin + new float2(x, y) * Scale;

        public void Text(float x, float y, string text, float size = 17f, ImColor8? color = null) =>
            Dl.AddText(ImGui.GetFont(), size * Scale, At(x, y - size * 0.8f), color ?? Green, text);

        public void Line(float x0, float y0, float x1, float y1, ImColor8 color, float width = 1.5f) =>
            Dl.AddLine(At(x0, y0), At(x1, y1), color, width * Scale);

        public void Rect(float x, float y, float w, float h, ImColor8 color, bool filled = true)
        {
            if (filled)
                Dl.AddRectFilled(At(x, y), At(x + w, y + h), color);
            else
                Dl.AddRect(At(x, y), At(x + w, y + h), color, 0f, ImDrawFlags.None, 1.5f * Scale);
        }

        /// <summary>Bouton d'écran (tactile), en coordonnées de page.</summary>
        public bool Button(string label, float x, float y, float w, float h, bool enabled = true)
        {
            ImGui.SetCursorScreenPos(At(x, y));
            ImGui.PushStyleColor(ImGuiCol.Button, enabled ? new ImColor8(8, 26, 20, 255) : new ImColor8(8, 13, 13, 255));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new ImColor8(16, 52, 36, 255));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, new ImColor8(51, 128, 77, 255));
            ImGui.PushStyleColor(ImGuiCol.Text, enabled ? Green : Dim);
            ImGui.PushStyleColor(ImGuiCol.Border, Frame);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1.5f);
            var clicked = ImGui.Button($"{label}##{Screen}", new float2(w, h) * Scale) && enabled;
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(5);
            return clicked;
        }
    }

    // ------------------------------------------------------------------ VOL

    /// <summary>Grandeurs de vol et rubans de vitesse (sol) et d'altitude.</summary>
    private static void Flight(PageContext p)
    {
        var v = p.Vessel;
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var up = v.Position.Normalized();
        var (pitch, heading) = Attitude(v);
        var g = v.ProperAcceleration.Length() / 9.80665;
        var thrust = v.ActiveEngines.Sum(e => e.CurrentThrust);
        var weight = v.Mass * v.RefBody.Mu / v.Position.LengthSquared();

        Tape(p, 8f, 24f, 88f, Height - 44f, surface.Length(), 50.0, "0", "VIT m/s");
        Tape(p, Width - 104f, 24f, 96f, Height - 44f, v.AltitudeM / 1000.0, 1.0, "0.0", "ALT km");

        var rows = new (string Label, string Value, ImColor8 Color)[]
        {
            ("V/S", $"{surface.Dot(up):+0.0;-0.0} m/s", Green),
            ("MACH", $"{v.Mach:0.00}", Green),
            ("Q", $"{v.DynamicPressure / 1000.0:0.0} kPa", v.DynamicPressure > 30e3 ? Amber : Green),
            ("G", $"{g:0.00}", g > 4.0 ? Red : Green),
            ("RADAR", Dist(p.Game.RadarAltitude), Green),
            ("TANGAGE", $"{pitch:+0.0;-0.0}°", Cyan),
            ("CAP", $"{heading:000}°", Cyan),
            ("POUSSÉE", $"{v.Throttle * 100.0:0} %  {thrust / 1000.0:0} kN", Amber),
            ("TWR", weight > 0.0 ? $"{thrust / weight:0.00}" : "-", Green),
            ("MET", p.Game.MissionStart < 0.0 ? "T-" : $"T+{Duration(p.Game.System.Ut - p.Game.MissionStart)}", Dim),
        };

        var y = 52f;
        foreach (var (label, value, color) in rows)
        {
            p.Text(112f, y, label, 14f, Dim);
            p.Text(196f, y, value, 18f, color);
            y += 32f;
        }
    }

    private static void Tape(PageContext p, float x, float y, float w, float h, double value, double step, string format, string title)
    {
        p.Rect(x, y, w, h, new ImColor8(5, 15, 13, 255));
        p.Rect(x, y, w, h, new ImColor8(45, 128, 70, 255), filled: false);
        var mid = y + h * 0.5f;
        const float pxPer = 28f;
        var baseValue = Math.Floor(value / step) * step;
        for (var i = -6; i <= 6; i++)
        {
            var tick = baseValue + i * step;
            var ty = mid - (float)((tick - value) / step) * pxPer;
            if (ty < y + 6f || ty > y + h - 6f)
                continue;
            p.Line(x, ty, x + 10f, ty, Dim, 2f);
            p.Text(x + 14f, ty + 5f, tick.ToString(format), 13f, Dim);
        }
        p.Rect(x, mid - 14f, w, 28f, new ImColor8(0, 0, 0, 255));
        p.Rect(x, mid - 14f, w, 28f, Green, filled: false);
        p.Text(x + 6f, mid + 7f, value.ToString(format), 17f, Green);
        p.Text(x + 2f, y - 4f, title, 12f, Dim);
    }

    /// <summary>Assiette (°) au-dessus de l'horizon local et cap (° depuis le nord).</summary>
    private static (double Pitch, double Heading) Attitude(Vessel v)
    {
        var up = v.Position.Normalized();
        var north = DVec3.UnitY - up * up.Y;
        north = north.LengthSquared() > 1e-9 ? north.Normalized() : up.AnyPerpendicular();
        var east = north.Cross(up);
        var nose = v.Nose;
        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0)) * 180.0 / Math.PI;
        var heading = (Math.Atan2(nose.Dot(east), nose.Dot(north)) * 180.0 / Math.PI + 360.0) % 360.0;
        return (pitch, heading);
    }

    // ------------------------------------------------------------------ ORB

    /// <summary>Éléments d'orbite et schéma de l'orbite dans son plan.</summary>
    private static void OrbitPage(PageContext p)
    {
        var v = p.Vessel;
        var o = v.OsculatingOrbit;
        var body = v.RefBody;
        var ut = p.Game.System.Ut;
        var closed = o.E < 1.0;

        var lines = new (string, string)[]
        {
            ("AP", closed ? Dist(o.Apoapsis() - body.Radius) : "inf"),
            ("PE", Dist(o.Periapsis() - body.Radius)),
            ("T-AP", closed ? Duration(o.NextTimeAtTrue(Math.PI, ut) - ut) : "-"),
            ("T-PE", Duration(o.NextTimeAtTrue(0.0, ut) - ut)),
            ("INC", $"{o.Inclination() * 180.0 / Math.PI:0.00}°"),
            ("EXC", $"{o.E:0.0000}"),
            ("PÉRIODE", closed ? Duration(o.Period()) : "-"),
            ("CORPS", body.Name),
        };
        var y = 36f;
        foreach (var (label, value) in lines)
        {
            p.Text(14f, y, label, 13f, Dim);
            p.Text(86f, y, value, 16f, Green);
            y += 28f;
        }

        // Schéma : orbite dans sa base périfocale (périapse vers la droite).
        var cx = Width * 0.68f;
        var cy = Height * 0.52f;
        var span = Math.Max(closed ? o.Apoapsis() : o.Periapsis() * 3.0, body.Radius * 1.2);
        var k = Math.Min(Width * 0.3, Height * 0.4) / span; // unités de page par mètre
        var kpx = k * p.Scale; // pixels par mètre (tracés directs)
        var center = p.At(cx, cy);

        if (body.Atmosphere is { } air)
            p.Dl.AddCircleFilled(center, (float)((body.Radius + air.Height) * kpx), new ImColor8(26, 64, 102, 128), 64);
        p.Dl.AddCircleFilled(center, (float)(body.Radius * kpx), new ImColor8(26, 77, 51, 255), 64);
        p.Dl.AddCircle(center, (float)(body.Radius * kpx), new ImColor8(45, 128, 70, 255), 64, 2f);

        var points = new List<float2>();
        var nuMax = closed ? Math.PI : o.MaxTrueAnomaly() - 0.05;
        for (var i = 0; i <= 128; i++)
        {
            var nu = -nuMax + 2.0 * nuMax * i / 128.0;
            var r = o.RadiusAt(nu);
            if (r > span * 2.5)
                continue;
            points.Add(center + new float2((float)(Math.Cos(nu) * r * kpx), (float)(-Math.Sin(nu) * r * kpx)));
        }
        if (points.Count > 1)
            p.Dl.AddPolyline(points.ToArray(), Cyan, closed ? ImDrawFlags.Closed : ImDrawFlags.None, 2f);

        var nu0 = o.TrueAnomalyAt(ut);
        var r0 = o.RadiusAt(nu0);
        p.Dl.AddCircleFilled(center + new float2((float)(Math.Cos(nu0) * r0 * kpx), (float)(-Math.Sin(nu0) * r0 * kpx)), 5f * p.Scale, Amber, 16);

        // Accélération du temps jusqu'à une apside (pas dans l'atmosphère ni au sol).
        var warping = p.Game.WarpTarget is not null;
        if (p.Button("WARP AP", 14f, Height - 44f, 100f, 34f, closed && !warping))
            p.Game.WarpTo(o.NextTimeAtTrue(Math.PI, ut) - 30.0, "apoapse");
        if (p.Button("WARP PE", 122f, Height - 44f, 100f, 34f, !warping))
            p.Game.WarpTo(o.NextTimeAtTrue(0.0, ut) - 30.0, "périapse");
        if (warping && p.Button("STOP", 230f, Height - 44f, 70f, 34f))
            p.Game.CancelWarp();
        p.Text(cx + (float)(o.Periapsis() * k) + 4f, cy + 4f, "Pe", 13f, Amber);
        if (closed)
            p.Text(cx - (float)(o.Apoapsis() * k) - 22f, cy + 4f, "Ap", 13f, Amber);
    }

    // ------------------------------------------------------------------ SYS

    /// <summary>Étage, ergols par groupe, moteurs ; armement puis activation de l'étage suivant.</summary>
    private static void Systems(PageContext p)
    {
        var v = p.Vessel;
        p.Text(14f, 36f, $"ÉTAGE {Math.Max(v.CurrentStage, 0)}", 22f, Amber);
        p.Text(14f, 60f, $"Masse {v.Mass / 1000.0:0.0} t", 14f, Dim);

        if (p.Button(_stageArmed ? "DÉSARMER" : "ARMER", Width - 150f, 18f, 136f, 36f))
            _stageArmed = !_stageArmed;
        if (p.Button("ÉTAGE >", Width - 150f, 60f, 136f, 36f, _stageArmed))
        {
            p.Game.Stage();
            _stageArmed = false;
        }

        var active = v.ActiveEngines.Select(e => e.Part.Segment).ToHashSet();
        var y = 108f;
        foreach (var segment in v.Parts.Where(q => q.Module<TankModule>() is not null).Select(q => q.Segment).Distinct().Order())
        {
            var (amount, capacity) = v.PropellantIn(segment);
            var fill = capacity > 0.0 ? (float)(amount / capacity) : 0f;
            var on = active.Contains(segment);
            p.Text(14f, y + 15f, $"T{segment}", 14f, on ? Green : Dim);
            var barW = Width - 150f;
            p.Rect(50f, y, barW, 18f, new ImColor8(8, 18, 15, 255));
            p.Rect(50f, y, barW * fill, 18f, on ? (fill > 0.15f ? Green : Red) : Dim);
            p.Rect(50f, y, barW, 18f, new ImColor8(45, 128, 70, 255), filled: false);
            p.Text(barW + 58f, y + 15f, $"{amount / 1000.0:0.0} t", 14f, Green);
            y += 26f;
        }

        y += 8f;
        foreach (var part in v.Parts)
        {
            if (part.Module<EngineModule>() is not { } engine)
                continue;
            var name = part.Name.Length > 18 ? part.Name[..18] : part.Name;
            p.Text(14f, y + 12f, $"{name,-18} {engine.Status()}", 13f, engine.Active ? Amber : Dim);
            y += 20f;
            if (y > Height - 16f)
                break;
        }
    }

    // ------------------------------------------------------------------ PIL

    private static readonly (SasMode Mode, string Label)[] SasModes =
    [
        (SasMode.Stability, "STABILITÉ"), (SasMode.Prograde, "PROGRADE"), (SasMode.Retrograde, "RÉTROGRADE"),
        (SasMode.RadialOut, "RADIAL +"), (SasMode.RadialIn, "RADIAL -"), (SasMode.NormalPlus, "NORMAL +"),
        (SasMode.NormalMinus, "NORMAL -"), (SasMode.Maneuver, "NOEUD"),
    ];

    /// <summary>SAS et modes de maintien d'attitude.</summary>
    private static void Pilot(PageContext p)
    {
        var v = p.Vessel;
        if (p.Button(v.SasOn ? "SAS : ACTIF" : "SAS : COUPÉ", 14f, 14f, Width - 28f, 44f))
            v.ToggleSas();

        var bw = (Width - 42f) / 2f;
        for (var i = 0; i < SasModes.Length; i++)
        {
            var (mode, label) = SasModes[i];
            var x = 14f + (i % 2) * (bw + 14f);
            var y = 72f + (i / 2) * 52f;
            var on = v.SasOn && v.SasMode == mode;
            if (on)
                p.Rect(x - 3f, y - 3f, bw + 6f, 48f, Amber, filled: false);
            if (p.Button(label, x, y, bw, 42f, mode != SasMode.Maneuver || p.Game.Maneuvers.Current is not null))
                v.SetSas(mode);
        }

        p.Text(14f, Height - 18f, $"RCS {(v.RcsOn ? "OUI" : "NON")}   (R)", 14f, v.RcsOn ? Green : Dim);
    }

    // ------------------------------------------------------------------ AMR

    /// <summary>
    /// Aide à l'amarrage, vue depuis notre port (x droite, z haut) : croix = écart
    /// latéral du port cible, losange = désalignement des axes. Sans paire de ports
    /// libres, la page vise la cible elle-même (direction et distance).
    /// </summary>
    private static void Docking(PageContext p)
    {
        var game = p.Game;
        var v = p.Vessel;
        var target = game.LiveTarget;
        p.Text(14f, 26f, $"CIBLE  {target?.Name ?? "aucune"}", 16f, Cyan);

        var cx = Width * 0.36f;
        var cy = Height * 0.46f;
        var radius = Math.Min(Width * 0.3f, Height * 0.3f);
        var center = p.At(cx, cy);
        var ring = new ImColor8(45, 128, 70, 255);
        var faint = new ImColor8(30, 90, 55, 255);
        p.Dl.AddCircle(center, radius * p.Scale, ring, 64, 2f * p.Scale);
        p.Dl.AddCircle(center, radius * 0.5f * p.Scale, faint, 48, 1.5f * p.Scale);
        p.Line(cx - radius, cy, cx + radius, cy, faint);
        p.Line(cx, cy - radius, cx, cy + radius, faint);

        // Boutons : cible, RCS, station (bac à sable) ou visée, désamarrage.
        var docked = v.Ports.Any(port => port.DockedTo is not null);
        var w = (Width - 50f) / 4f;
        var by = Height - 50f;
        if (p.Button("CIBLE >", 10f, by, w, 40f))
            game.CycleTarget();
        if (p.Button(v.RcsOn ? "RCS OUI" : "RCS NON", 20f + w, by, w, 40f))
            v.RcsOn = !v.RcsOn;
        if (game.Others.Count == 0)
        {
            // Gemini : la cible est l'Agena (TDA tourné vers le vaisseau), comme de Gemini 8 à 12.
            var gemini = v.Parts.Any(part => part.Id == "gemini_capsule");
            if (p.Button(gemini ? "AGENA" : "STATION", 30f + 2f * w, by, w, 40f))
            {
                if (gemini)
                    game.SpawnStation("agena_cible", 60.0);
                else
                    game.SpawnStation();
            }
        }
        else if (p.Button("VISER", 30f + 2f * w, by, w, 40f, target is not null))
        {
            v.SetSas(SasMode.Maneuver);
            v.ManeuverTarget = game.AbsoluteOf(target!) - game.VesselPosition();
        }
        if (p.Button("DESAMARRER", 40f + 3f * w, by, w, 40f, docked))
            game.UndockActive();

        if (target is null)
        {
            p.Text(cx - radius, cy + radius + 22f, docked ? "amarré" : "aucune cible : CIBLE > ou STATION", 13f, Dim);
            return;
        }

        var rel = game.AbsoluteOf(target) - game.VesselPosition();
        var relVel = game.AbsoluteVelocityOf(target) - game.VesselVelocity();
        p.Text(14f, 48f, $"DIST {Dist(rel.Length())}   V.REL {relVel.Length():0.00} m/s", 15f, Green);

        if (Apoapsis.Game.Docking.Approach(v, target) is not { } info)
        {
            p.Text(cx - radius, cy + radius + 22f, "pas de port libre des deux côtés", 13f, Dim);
            return;
        }

        // Croix : écart latéral du port cible (±2 m au bord, ±0,5 m sous 5 m).
        var span = info.Distance > 5.0 ? 2.0 : 0.5;
        var off = info.Offset;
        var dx = (float)(off.X / span) * radius;
        var dy = (float)(-off.Z / span) * radius;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len > radius)
            (dx, dy) = (dx * radius / len, dy * radius / len);
        var lateral = Math.Sqrt(off.X * off.X + off.Z * off.Z);
        var crossColor = lateral < 0.15 ? Green : Amber;
        p.Line(cx + dx - 14f, cy + dy, cx + dx + 14f, cy + dy, crossColor, 3f);
        p.Line(cx + dx, cy + dy - 14f, cx + dx, cy + dy + 14f, crossColor, 3f);

        // Losange : désalignement des axes (±15° au bord).
        var ax = cx + (float)(info.AxisError.X / 0.26) * radius;
        var ay = cy - (float)(info.AxisError.Z / 0.26) * radius;
        var diamond = info.AngleDeg < 5.0 ? Cyan : Amber;
        p.Line(ax, ay - 10f, ax + 10f, ay, diamond, 2.5f);
        p.Line(ax + 10f, ay, ax, ay + 10f, diamond, 2.5f);
        p.Line(ax, ay + 10f, ax - 10f, ay, diamond, 2.5f);
        p.Line(ax - 10f, ay, ax, ay - 10f, diamond, 2.5f);
        p.Text(cx - radius, cy + radius + 22f, $"échelle ±{span:0.0} m", 12f, Dim);

        var rows = new (string, string, ImColor8)[]
        {
            ("DIST PORT", $"{info.Distance:0.00} m", Green),
            ("APPROCHE", $"{info.Closing:0.00} m/s", info.Closing > 1.0 ? Red : info.Closing < 0.0 ? Amber : Green),
            ("ÉCART X", $"{off.X:+0.00;-0.00} m", crossColor),
            ("ÉCART Z", $"{off.Z:+0.00;-0.00} m", crossColor),
            ("V LAT X", $"{-info.RelativeVelocity.X:+0.00;-0.00}", Green),
            ("V LAT Z", $"{-info.RelativeVelocity.Z:+0.00;-0.00}", Green),
            ("ANGLE", $"{info.AngleDeg:0.0}°", info.AngleDeg < 5.0 ? Cyan : Amber),
        };
        var x = Width * 0.7f;
        var y = 70f;
        foreach (var (label, value, c) in rows)
        {
            p.Text(x, y, label, 12f, Dim);
            p.Text(x, y + 19f, value, 15f, c);
            y += 39f;
        }
    }

    // ------------------------------------------------------------------ MAN

    /// <summary>Nœuds de manœuvre : création, réglage, exécution automatique.</summary>
    private static void Maneuver(PageContext p)
    {
        var game = p.Game;
        var v = p.Vessel;
        var planner = game.Maneuvers;
        var node = planner.Current;
        var body = v.RefBody;
        var orbit = v.OsculatingOrbit;

        if (node is null)
        {
            p.Text(14f, 32f, "AUCUN NOEUD", 20f, Dim);
            p.Text(14f, 58f, "+AP / +PE, ou CIRC pour circulariser", 13f, Dim);
        }
        else
        {
            var after = ManeuverPlanner.OrbitAfter(orbit, node);
            var burn = ManeuverPlanner.BurnTime(v, node.Total);
            p.Text(14f, 28f, $"NOEUD {planner.Selected + 1}/{planner.Nodes.Count}   dV {node.Total:0.0} m/s", 18f, Cyan);
            p.Text(14f, 52f, $"PRO {node.Dv.X:+0.0;-0.0}  NRM {node.Dv.Y:+0.0;-0.0}  RAD {node.Dv.Z:+0.0;-0.0}", 15f, Green);
            p.Text(14f, 74f, $"DANS {Duration(node.Ut - game.System.Ut)}   POUSSÉE {(double.IsFinite(burn) ? Duration(burn) : "—")}", 15f, Green);
            p.Text(14f, 96f, $"APRÈS : AP {(after.E < 1.0 ? Dist(after.Apoapsis() - body.Radius) : "∞")}  PE {Dist(after.Periapsis() - body.Radius)}", 15f, Amber);
            p.Text(14f, 118f, planner.Executing ? $"RESTANT {planner.Remaining.Length():0.0} m/s (AUTO)" : "", 15f, Amber);
        }
        p.Text(14f, 142f, $"PAS DE RÉGLAGE : {_manStep} m/s", 13f, Dim);

        var w = (Width - 50f) / 4f;
        var y = 154f;
        if (p.Button("+ AP", 10f, y, w, 34f, orbit.E < 1.0))
            planner.AddAtApsis(v, apoapsis: true);
        if (p.Button("+ PE", 20f + w, y, w, 34f))
            planner.AddAtApsis(v, apoapsis: false);
        if (p.Button("CIRC AP", 30f + 2f * w, y, w, 34f, orbit.E < 1.0))
            planner.Circularize(v, apoapsis: true);
        if (p.Button("CIRC PE", 40f + 3f * w, y, w, 34f))
            planner.Circularize(v, apoapsis: false);

        y += 44f;
        var axes = new (string Label, DVec3 Axis)[] { ("PRO", DVec3.UnitX), ("NRM", DVec3.UnitY), ("RAD", DVec3.UnitZ) };
        var bw = (Width - 110f) / 4f;
        for (var i = 0; i < axes.Length; i++)
        {
            var (label, axis) = axes[i];
            var row = y + i * 40f;
            p.Text(14f, row + 24f, label, 15f, Green);
            if (p.Button($"-##{label}", 70f, row, bw, 32f, node is not null))
                planner.Adjust(axis * -_manStep);
            if (p.Button($"+##{label}", 80f + bw, row, bw, 32f, node is not null))
                planner.Adjust(axis * _manStep);
        }
        var rx = 92f + 2f * bw;
        var rw = Width - rx - 10f;
        if (p.Button("×10 / ×1 / ×0,1", rx, y, rw, 32f))
            _manStep = _manStep == 10.0 ? 1.0 : _manStep == 1.0 ? 0.1 : 10.0;
        if (p.Button("SUIVANT", rx, y + 40f, rw / 2f - 4f, 32f, planner.Nodes.Count > 1))
            planner.SelectNext();
        if (p.Button("SUPPR", rx + rw / 2f + 4f, y + 40f, rw / 2f - 4f, 32f, node is not null))
            planner.Remove();
        // Heure du nœud : le long de l'orbite, par pas de 6 s par m/s de pas (60 s, 6 s, 0,6 s).
        if (p.Button("T -", rx, y + 120f, rw / 2f - 4f, 32f, node is not null) && node is not null)
            node.Ut = Math.Max(node.Ut - _manStep * 6.0, game.System.Ut + 1.0);
        if (p.Button("T +", rx + rw / 2f + 4f, y + 120f, rw / 2f - 4f, 32f, node is not null) && node is not null)
            node.Ut += _manStep * 6.0;
        if (p.Button(planner.Executing ? "EN COURS..." : "EXÉCUTER", rx, y + 80f, rw, 32f, node is not null && !planner.Executing))
            planner.Execute(v);

        // Warp jusqu'au nœud : 30 s avant le début de la combustion (à mi-durée).
        if (node is not null && p.Button(game.WarpTarget is null ? "WARP NOEUD" : "STOP WARP", 14f, Height - 40f, 160f, 32f))
        {
            if (game.WarpTarget is null)
            {
                var burn = ManeuverPlanner.BurnTime(v, node.Total);
                game.WarpTo(node.Ut - (double.IsFinite(burn) ? burn * 0.5 : 0.0) - 30.0, "noeud de manoeuvre");
            }
            else
                game.CancelWarp();
        }
    }

    // ------------------------------------------------------------------ TRF

    /// <summary>Transferts d'ergols et de monergol entre groupes de réservoirs.</summary>
    private static void TransferPage(PageContext p)
    {
        var game = p.Game;
        var v = p.Vessel;
        var groups = ResourceTransfer.Groups(v);
        p.Text(14f, 28f, "TRANSFERTS", 20f, Cyan);

        if (groups.Count < 2)
        {
            p.Text(14f, 58f, "Un seul groupe de réservoirs", 14f, Dim);
            return;
        }

        _trfSource %= groups.Count;
        _trfDestination %= groups.Count;
        var y = 56f;
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            var (fuel, fuelCap) = ResourceTransfer.Level(v, g, ResourceKind.Fuel);
            var (mono, monoCap) = ResourceTransfer.Level(v, g, ResourceKind.Mono);
            var tag = (i == _trfSource ? "S " : "  ") + (i == _trfDestination ? "D " : "  ");
            p.Text(14f, y, $"{tag}GROUPE T{g}", 15f, tag.Trim().Length > 0 ? Amber : Green);
            p.Text(30f, y + 20f, $"ERG {fuel / 1000.0,6:0.0} / {fuelCap / 1000.0,5:0} t   MONO {mono,4:0} / {monoCap,3:0} kg", 13f, Green);
            y += 46f;
            if (y > Height - 150f)
                break;
        }

        foreach (var transfer in game.Transfers)
        {
            p.Text(14f, y, $"-> {(transfer.Kind == ResourceKind.Fuel ? "ERGOLS" : "MONERGOL")} T{transfer.Source} -> T{transfer.Destination} : {transfer.Moved:0} kg", 14f, Amber);
            y += 20f;
        }

        var w = (Width - 50f) / 3f;
        var by = Height - 100f;
        if (p.Button("SOURCE >", 10f, by, w, 40f))
            _trfSource = (_trfSource + 1) % groups.Count;
        if (p.Button("DEST >", 20f + w, by, w, 40f))
            _trfDestination = (_trfDestination + 1) % groups.Count;
        if (p.Button("ARRÊT", 30f + 2f * w, by, w, 40f, game.Transfers.Count > 0))
            game.Transfers.Clear();

        var same = _trfSource == _trfDestination;
        if (p.Button("ERGOLS ->", 10f, by + 48f, (Width - 30f) / 2f, 40f, !same))
            game.StartTransfer(ResourceKind.Fuel, groups[_trfSource], groups[_trfDestination]);
        if (p.Button("MONERGOL ->", 20f + (Width - 30f) / 2f, by + 48f, (Width - 30f) / 2f, 40f, !same))
            game.StartTransfer(ResourceKind.Mono, groups[_trfSource], groups[_trfDestination]);
    }

    // ------------------------------------------------------------------ formats

    private static string Dist(double meters) => Math.Abs(meters) switch
    {
        double.PositiveInfinity => "-",
        < 10_000.0 => $"{meters:0} m",
        < 10_000_000.0 => $"{meters / 1000.0:0.0} km",
        _ => $"{meters / 1e6:0.0} Mm",
    };

    private static string Duration(double seconds)
    {
        if (!double.IsFinite(seconds))
            return "-";
        var sign = seconds < 0.0 ? "-" : "";
        var t = TimeSpan.FromSeconds(Math.Abs(seconds));
        return t.TotalDays >= 1.0 ? $"{sign}{(int)t.TotalDays}j {t:hh\\:mm}" : $"{sign}{t:hh\\:mm\\:ss}";
    }
}
