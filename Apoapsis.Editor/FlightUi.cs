using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// HUD de la vue vol : bandeau orbital, indicateur d'attitude (boule de navigation
/// simplifiée), poussée, étage, ergols, Δv restant et TWR.
/// </summary>
public static class FlightUi
{
    private const double G0 = 9.80665;

    // Affichages purs : NoInputs laisse passer la souris (molette, glisser) vers la caméra.
    private static readonly ImGuiWindowFlags Overlay =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoInputs;

    /// <summary>Réticule de visée (vue cockpit) : direction du nez à l'écran, posée chaque frame.</summary>
    public static float2? Boresight;

    /// <summary>Pièces chaudes à l'écran : position, température / limite, ablateur restant (−1 : pas de bouclier).</summary>
    public static readonly List<(float2 Screen, double Ratio, double Ablator)> HeatGauges = [];

    /// <summary>Centre spatial à pied : repères projetés à l'écran (nom, distance horizontale) et cap de
    /// la caméra (°, 0 = nord), posés chaque frame par le programme.</summary>
    public static readonly List<(float2 Screen, string Name, double Distance)> CenterMarks = [];

    /// <summary>Cible de surface à l'écran : point au sol, haut de sa balise, libellé, distance (m).</summary>
    public static (float2? Ground, float2? Beacon, string Label, double Distance)? TargetMark;
    public static double CenterHeading;

    private static double _statsAt = double.NaN;
    private static int _statsStage = -2;
    private static double _dvLeft;
    private static int _stageCount;

    private static string Dist(double meters) => Math.Abs(meters) switch
    {
        < 10e3 => $"{meters:0} m",
        < 1e6 => $"{meters / 1e3:0.0} km",
        < 1e9 => $"{meters / 1e6:0.00} Mm",
        _ => $"{meters / 1e9:0.###} Gm",
    };

    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(seconds, 0.0));
        return t.TotalDays >= 1.0 ? $"{(int)t.TotalDays} j {t:hh\\:mm}" : t.TotalHours >= 1.0 ? $"{t:h\\:mm\\:ss}" : $"{t:m\\:ss}";
    }

    /// <summary>Après un crash : revenir au lancement, à l'atelier, ou à la sauvegarde rapide.</summary>
    private static void CrashPanel(Apoapsis.Game.Game game)
    {
        if (!game.Vessel.Crashed || game.Session is not null || game.IsEva)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y * 0.32f), ImGuiCond.Always, new float2(0.5f, 0.5f));
        if (ImGui.Begin("##crash"u8, ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.AlwaysAutoResize))
        {
            Safe.TextColored(new float4(1f, 0.4f, 0.3f, 1f), $"{game.Vessel.Name} s'est écrasé ({game.Vessel.ImpactSpeed:0} m/s)");
            if (game.LaunchState is not null)
            {
                if (ImGui.Button("Revenir au lancement"u8))
                    game.RevertToLaunch();
                ImGui.SameLine();
                if (ImGui.Button("Revenir à l'atelier"u8) && game.RevertToEditor())
                    EditorUi.ReloadVab(game);
            }
            if (File.Exists(Apoapsis.Game.Game.QuickSavePath))
            {
                if (game.LaunchState is not null)
                    ImGui.SameLine();
                if (ImGui.Button("Sauvegarde rapide (F9)"u8))
                    game.Load(Apoapsis.Game.Game.QuickSavePath);
            }
        }
        ImGui.End();
    }

    public static void Build(Apoapsis.Game.Game game, FlightCamera camera)
    {
        var v = game.Vessel;
        var display = ImGui.GetIO().DisplaySize;
        if (HudSettings.Marks)
        {
            DrawHeatGauges();
            DrawTargetMark();
            if (game.CenterOnFoot() is null)
                DrawCenterMarks(); // noms des gares proches
        }
        CrashPanel(game);
        BuildDeckInfo(game, display);
        if (!HudSettings.Hud)
            return; // HUD masqué (réglages F1)

        // En cockpit, la planche montre tout : un bandeau compact suffit (comme le jeu Godot).
        if (camera.Cockpit && game.Cockpit is not null)
        {
            BuildCockpitStrip(game, display);
            DrawBoresight(display);
            return;
        }

        // À pied au centre spatial : pas d'orbite ni de boule, de quoi se repérer.
        if (game.CenterOnFoot() is { } here)
        {
            BuildCenterPanel(game, here.Center, here.Local);
            if (HudSettings.Marks)
                DrawCenterMarks();
            DrawCompass(here.Center, here.Local, display);
            DrawCenterMap(here.Center, here.Local, here.Forward, display);
            return;
        }

        BuildOrbitPanel(v, game);
        BuildSystemsPanel(game, v);
        BuildAttitude(v, game.LiveTarget, display);
        BuildApproach(game, display);
        BuildRefuel(game, display);
    }

    /// <summary>Plein de kérosène, à l'arrêt sur une piste : bouton, puis la jauge pendant le pompage.</summary>
    private static void BuildRefuel(Apoapsis.Game.Game game, float2 display)
    {
        if (game.Refueling is null && !game.CanRefuel)
            return;
        var scale = ImGui.GetStyle().FontScaleMain;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y - 230f * scale), ImGuiCond.Always, new float2(0.5f, 1f));
        if (!ImGui.Begin("##plein"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }
        var missing = game.KeroseneMissing;
        var cost = game.Career ? $", {missing * Apoapsis.Game.Game.KerosenePrice:N0} cr." : "";
        if (game.Refueling is not null)
        {
            Safe.TextColored(new float4(0.55f, 1f, 0.6f, 1f), $"Plein de kérosène en cours : encore {missing:0} kg");
            if (ImGui.Button("Arrêter le plein"u8))
                game.ToggleRefuel();
        }
        else if (ImGui.Button($"Faire le plein de kérosène ({missing:0} kg{cost})"))
        {
            if (game.ToggleRefuel() is { Length: > 0 } why)
                game.Log(why);
        }
        ImGui.End();
    }

    /// <summary>
    /// Guide d'approche (avion en vol dans l'axe d'une piste), comme un indicateur ILS : aiguille verticale d'alignement
    /// (pleine échelle ±2,5°, un point par 0,5°) et horizontale de pente (±0,7°), qui deviennent plus sensibles près de
    /// la piste ; voyants des balises extérieure (bleu), médiane (ambre) et intérieure (blanc) au survol ; DME.
    /// </summary>
    private static void BuildApproach(Apoapsis.Game.Game game, float2 display)
    {
        if (game.Approach() is not { } a)
            return;
        var scale = ImGui.GetStyle().FontScaleMain;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y - 230f * scale), ImGuiCond.Always, new float2(0.5f, 1f));
        if (!ImGui.Begin("##approche"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }
        Safe.TextColored(new float4(0.55f, 1f, 0.6f, 1f), $"ILS {a.Runway}   DME {a.Dme / 1852.0:0.0} NM ({a.Dme / 1000.0:0.0} km)   hauteur {a.Height:0} m");
        var side = Math.Abs(a.Localizer) < 0.1 ? "dans l'axe" : a.Lateral > 0 ? $"{a.Lateral:0} m à droite" : $"{-a.Lateral:0} m à gauche";
        var slope = Math.Abs(a.GlideError) < 0.1 ? "sur la pente" : a.GlideError > 0.0 ? "trop haut" : "trop bas";
        ImGui.Text($"Pente {a.Glide:0.0}° ({slope}, 3° visé)   {side}");

        var dl = ImGui.GetWindowDrawList();
        var size = 120f * scale;
        var origin = ImGui.GetCursorScreenPos() + new float2(ImGui.GetContentRegionAvail().X * 0.5f - size * 0.5f, 4f);
        var center = origin + new float2(size * 0.5f, size * 0.5f);
        var radius = size * 0.5f;
        var face = new ImColor8(20, 24, 28, 220);
        var grey = new ImColor8(200, 205, 210, 220);
        dl.AddCircleFilled(center, radius, face, 48);
        dl.AddCircle(center, radius, grey, 48, 1.5f);
        // Points d'échelle : 4 de chaque côté (alignement 0,5° par point, pente 0,175°).
        var dot = radius * 0.8f / 4f;
        for (var i = -4; i <= 4; i++)
        {
            if (i == 0)
                continue;
            dl.AddCircle(center + new float2(i * dot, 0f), 2.5f * scale, grey, 10);
            dl.AddCircle(center + new float2(0f, i * dot), 2.5f * scale, grey, 10);
        }
        dl.AddCircle(center, dot * 0.5f, grey, 24);
        // Aiguilles : à droite de l'axe, l'axe est à gauche (aiguille à gauche) ; trop haut, la pente est en dessous.
        var on = Math.Abs(a.Localizer) < 0.25 && Math.Abs(a.GlideError) < 0.1;
        var needle = on ? new ImColor8(110, 255, 140, 255) : new ImColor8(255, 255, 255, 255);
        var lx = (float)Math.Clamp(-a.Localizer / 0.5, -4.6, 4.6) * dot;
        var gy = (float)Math.Clamp(a.GlideError / 0.175, -4.6, 4.6) * dot;
        var reach = radius * 0.85f;
        dl.AddLine(center + new float2(lx, -reach), center + new float2(lx, reach), needle, 3f * scale);
        dl.AddLine(center + new float2(-reach, gy), center + new float2(reach, gy), needle, 3f * scale);
        // Voyants des balises, clignotants au survol.
        var blink = (int)(ImGui.GetTime() * 3.0) % 2 == 0;
        var lamps = new (string Name, ImColor8 Color)[] { ("OM", new(70, 130, 255, 255)), ("MM", new(255, 180, 40, 255)), ("IM", new(245, 245, 245, 255)) };
        for (var i = 0; i < lamps.Length; i++)
        {
            var at = origin + new float2(size + 14f * scale, 10f * scale + i * 22f * scale);
            var lit = a.Marker == lamps[i].Name && blink;
            dl.AddCircleFilled(at, 7f * scale, lit ? lamps[i].Color : new ImColor8(50, 55, 60, 255), 16);
            dl.AddText(at + new float2(10f * scale, -7f * scale), grey, lamps[i].Name);
        }
        ImGui.Dummy(new float2(size + 50f * scale, size + 8f));
        ImGui.End();
    }

    // ---------------------------------------------------------------- centre spatial à pied

    private static readonly ImColor8 MarkColor = new(255, 214, 110, 255);
    private static readonly ImColor8 Shadow = new(0, 0, 0, 200);

    /// <summary>Cap (°, 0 = nord, 90 = est) d'un vecteur du repère du centre (X est, Z sud).</summary>
    private static double Bearing(DVec3 d) => (Math.Atan2(d.X, -d.Z) * 180.0 / Math.PI + 360.0) % 360.0;

    private static float TextWidth(string text, float size) => ImGui.CalcTextSize(text).X * size / ImGui.GetFontSize();

    private static void Outlined(ImDrawListPtr dl, float size, float2 at, ImColor8 color, string text)
    {
        dl.AddText(ImGui.GetFont(), size, at + new float2(1f, 1f), Shadow, text);
        dl.AddText(ImGui.GetFont(), size, at, color, text);
    }

    /// <summary>Panneau du centre : où l'on est, les touches, le hall à portée.</summary>
    private static void BuildCenterPanel(Apoapsis.Game.Game game, Apoapsis.Game.SpaceCenter center, DVec3 local)
    {
        ImGui.SetNextWindowPos(new float2(12f, 120f), ImGuiCond.Always);
        if (!ImGui.Begin("##centre_pied"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }
        static string K(Command c) => Controls.Name(Controls.KeyOf(c));
        Safe.TextColored(new float4(1f, 0.84f, 0.43f, 1f), center.Name == center.Id ? "Centre spatial" : center.Name);
        var level = local.Y > 2.5 ? $", niveau {Math.Round(local.Y / 4.5):0}" : "";
        ImGui.Text($"Vous êtes : {Apoapsis.Game.Game.ZoneOf(center, local)}{level}");
        var color = new float4(0.6f, 0.9f, 1f, 1f);
        Safe.TextColored(color, $"Marche  {K(Command.PitchUp)}/{K(Command.PitchDown)} avancer   {K(Command.YawLeft)}/{K(Command.YawRight)} tourner");
        Safe.TextColored(color, $"        {K(Command.RollLeft)}/{K(Command.RollRight)} de côté   {K(Command.Stage)} sauter   {K(Command.ThrottleUp)} courir");
        if (game.CentreDeskInFront() is { } desk)
            Safe.TextColored(new float4(1f, 0.82f, 0.35f, 1f), $"H : s'asseoir au poste {desk.Role} ({desk.Title})");
        else if (game.NearbyLift() is var lift and >= 0)
            Safe.TextColored(new float4(0.55f, 1f, 0.6f, 1f), $"Ascenseur ({Apoapsis.Game.Game.LiftStops[lift].Name}) : H pour monter d'un étage");
        else if (game.NearbyEntry() is { } entry)
            Safe.TextColored(new float4(0.55f, 1f, 0.6f, 1f), $"H : entrer dans le {Program.SceneLabel(entry.Scene)}");
        else
            Safe.TextDisabled("Les noms marqués (H) s'ouvrent avec H, sur place"u8);
        ImGui.End();

        // Ascenseur : boutons des étages (fenêtre à part, cliquable).
        if (game.NearbyLift() is var here and >= 0)
        {
            var display = ImGui.GetIO().DisplaySize;
            ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y * 0.7f), ImGuiCond.Always, new float2(0.5f, 0f));
            if (ImGui.Begin("Ascenseur##asc"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoMove))
            {
                var stops = Apoapsis.Game.Game.LiftStops;
                for (var i = 0; i < stops.Length; i++)
                {
                    if (i > 0)
                        ImGui.SameLine();
                    if (i == here)
                        Safe.TextDisabled($"[{stops[i].Name}]");
                    else if (ImGui.Button($"{stops[i].Name}##asc{i}"))
                        game.TakeLift(i);
                }
            }
            ImGui.End();
        }
    }

    /// <summary>
    /// Cible de surface : losange au sol, balise verticale, libellé et distance ; hors champ,
    /// une flèche au bord de l'écran dans sa direction.
    /// </summary>
    private static void DrawTargetMark()
    {
        if (TargetMark is not { } mark || (mark.Ground ?? mark.Beacon) is not { } at)
            return;
        var dl = ImGui.GetBackgroundDrawList();
        var display = ImGui.GetIO().DisplaySize;
        var red = new ImColor8(255, 90, 70, 255);
        var distance = mark.Distance >= 10_000.0 ? $"{mark.Distance / 1000.0:0} km"
            : mark.Distance >= 1000.0 ? $"{mark.Distance / 1000.0:0.0} km" : $"{mark.Distance:0} m";
        const float margin = 40f;
        var inside = at.X > margin && at.X < display.X - margin && at.Y > margin && at.Y < display.Y - margin;
        if (!inside)
        {
            // Au bord, sur la droite qui va du centre de l'écran vers la cible.
            var center = display * 0.5f;
            var d = at - center;
            var scale = Math.Min((center.X - margin) / Math.Max(Math.Abs(d.X), 1e-3f), (center.Y - margin) / Math.Max(Math.Abs(d.Y), 1e-3f));
            var edge = center + d * scale;
            var dir = d / MathF.Max(MathF.Sqrt(d.X * d.X + d.Y * d.Y), 1e-3f);
            var side = new float2(-dir.Y, dir.X);
            dl.AddTriangleFilled(edge + dir * 14f, edge - dir * 6f + side * 9f, edge - dir * 6f - side * 9f, red);
            var label = $"Cible {distance}";
            var lw = TextWidth(label, 15f);
            var lp = new float2(Math.Clamp(edge.X - dir.X * 30f - lw * 0.5f, 8f, display.X - lw - 8f), Math.Clamp(edge.Y - dir.Y * 30f - 8f, 8f, display.Y - 24f));
            dl.AddRectFilled(lp - new float2(5f, 2f), lp + new float2(lw + 5f, 17f), new ImColor8(10, 16, 24, 170), 4f);
            Outlined(dl, 15f, lp, red, label);
            return;
        }
        if (mark.Ground is { } g && mark.Beacon is { } b)
            dl.AddLine(g, b, new ImColor8(255, 90, 70, 150), 2f);
        dl.AddQuad(at + new float2(0f, -7f), at + new float2(7f, 0f), at + new float2(0f, 7f), at + new float2(-7f, 0f), red, 2f);
        var top = mark.Beacon ?? at;
        var text = $"{mark.Label}  {distance}";
        var w = TextWidth(text, 15f);
        var p = top - new float2(w * 0.5f, 24f);
        dl.AddRectFilled(p - new float2(5f, 2f), p + new float2(w + 5f, 17f), new ImColor8(10, 16, 24, 170), 4f);
        Outlined(dl, 15f, p, red, text);
    }

    /// <summary>Noms des lieux au-dessus d'eux, avec la distance.</summary>
    private static void DrawCenterMarks()
    {
        var dl = ImGui.GetBackgroundDrawList();
        var taken = new List<(float X0, float X1, float Y)>();
        foreach (var (anchor, name, distance) in CenterMarks.OrderBy(m => m.Distance))
        {
            if (distance < 8.0)
                continue; // on y est
            var display = ImGui.GetIO().DisplaySize;
            var text = $"{name}  {distance:0} m";
            var size = distance < 80.0 ? 17f : 15f;
            var w = TextWidth(text, size);
            var p = new float2(Math.Clamp(anchor.X, w * 0.5f + 8f, display.X - w * 0.5f - 8f), Math.Max(anchor.Y, 150f));
            var at = p - new float2(w * 0.5f, size + 10f);
            // Étiquettes voisines décalées vers le bas plutôt que superposées (les plus proches restent en place).
            for (var k = 0; k < 6 && taken.Any(t => at.X < t.X1 && at.X + w > t.X0 && Math.Abs(t.Y - at.Y) < size + 4f); k++)
                at.Y += size + 6f;
            taken.Add((at.X - 5f, at.X + w + 5f, at.Y));
            dl.AddRectFilled(at - new float2(5f, 2f), at + new float2(w + 5f, size + 2f), new ImColor8(10, 16, 24, 170), 4f);
            Outlined(dl, size, at, MarkColor, text);
            dl.AddLine(p - new float2(0f, 8f), p, MarkColor, 1.5f);
            dl.AddCircleFilled(p, 3f, MarkColor);
        }
    }

    /// <summary>Boussole en bandeau (120° de champ) : points cardinaux et lieux du centre.</summary>
    private static void DrawCompass(Apoapsis.Game.SpaceCenter center, DVec3 local, float2 display)
    {
        var dl = ImGui.GetForegroundDrawList();
        var width = Math.Min(560f, display.X - 40f);
        var c = new float2(display.X * 0.5f, 76f);
        const double field = 120.0;
        float X(double bearing)
        {
            var d = (bearing - CenterHeading + 540.0) % 360.0 - 180.0;
            return c.X + (float)(d / field) * width;
        }
        dl.AddRectFilled(c - new float2(width * 0.5f + 6f, 14f), c + new float2(width * 0.5f + 6f, 40f), new ImColor8(10, 16, 24, 170), 4f);
        string[] names = ["N", "NE", "E", "SE", "S", "SO", "O", "NO"];
        for (var b = 0; b < 360; b += 15)
        {
            var x = X(b);
            if (Math.Abs(x - c.X) > width * 0.5f)
                continue;
            var major = b % 45 == 0;
            dl.AddLine(new float2(x, c.Y - 12f), new float2(x, c.Y - (major ? 2f : 7f)), new ImColor8(200, 210, 220, 200), 1f);
            if (major)
            {
                var n = names[b / 45];
                Outlined(dl, 14f, new float2(x - TextWidth(n, 14f) * 0.5f, c.Y), b == 0 ? new ImColor8(255, 110, 90, 255) : new ImColor8(220, 230, 240, 255), n);
            }
        }
        dl.AddTriangleFilled(new float2(c.X, c.Y - 4f), new float2(c.X - 6f, c.Y - 14f), new float2(c.X + 6f, c.Y - 14f), new ImColor8(255, 255, 255, 230));
        // Lieux : flèche au bord quand ils sont hors du champ.
        // Lieux : un point chacun ; nom court sous les points, sans chevauchement (le plus près du cap d'abord).
        var placed = new List<(float X0, float X1)>();
        foreach (var (_, _, label, x) in Apoapsis.Game.Game.Landmarks
                     .Where(l => l.Far && center.Anchors.ContainsKey(l.Anchor))
                     .Select(l => (l.Anchor, l.Name, l.Short, X: X(Bearing(center.Anchors[l.Anchor].Position - local))))
                     .Where(l => Math.Abs(l.X - c.X) <= width * 0.5f)
                     .OrderBy(l => Math.Abs(l.X - c.X)))
        {
            dl.AddCircleFilled(new float2(x, c.Y + 20f), 3f, MarkColor);
            var w = TextWidth(label, 12f);
            if (placed.Any(t => x - w * 0.5f < t.X1 && x + w * 0.5f > t.X0))
                continue;
            placed.Add((x - w * 0.5f - 4f, x + w * 0.5f + 4f));
            Outlined(dl, 12f, new float2(x - w * 0.5f, c.Y + 24f), MarkColor, label);
        }
    }

    /// <summary>Plan du centre, nord en haut, autour de l'astronaute (rayon 300 m).</summary>
    private static void DrawCenterMap(Apoapsis.Game.SpaceCenter center, DVec3 local, DVec3 forward, float2 display)
    {
        var dl = ImGui.GetForegroundDrawList();
        const float size = 230f;
        const double radius = 300.0;
        var o = new float2(display.X - size - 16f, display.Y - size - 16f);
        var mid = o + new float2(size * 0.5f, size * 0.5f);
        var k = size * 0.5f / (float)radius;
        float2 P(double x, double z) => mid + new float2((float)(x - local.X) * k, (float)(z - local.Z) * k);
        dl.AddRectFilled(o, o + new float2(size, size), new ImColor8(14, 30, 22, 205), 6f);
        dl.PushClipRect(o, o + new float2(size, size), true);
        if (center.Runway is { } rw)
            dl.AddLine(P(rw.A.X, rw.A.Z), P(rw.B.X, rw.B.Z), new ImColor8(70, 70, 75, 255), (float)(rw.Width * k));
        if (center.Pad is { } pad)
            dl.AddCircleFilled(P(pad.Position.X, pad.Position.Z), Math.Max(4f, (float)(pad.Radius * k)), new ImColor8(120, 110, 95, 255), 24);
        foreach (var (name, min, max) in center.Footprints)
        {
            if (name is "sol" or "abords" or "liens" or "pas_de_tir")
                continue;
            var inside = local.X > min.X && local.X < max.X && local.Z > min.Z && local.Z < max.Z;
            dl.AddRectFilled(P(min.X, min.Z), P(max.X, max.Z), inside ? new ImColor8(110, 140, 175, 255) : new ImColor8(85, 100, 120, 255));
            dl.AddRect(P(min.X, min.Z), P(max.X, max.Z), new ImColor8(170, 185, 200, 255));
        }
        foreach (var (anchor, _, label, far) in Apoapsis.Game.Game.Landmarks)
        {
            if (!far || !center.Anchors.TryGetValue(anchor, out var a))
                continue;
            var p = P(a.Position.X, a.Position.Z);
            dl.AddCircleFilled(p, 3f, MarkColor);
            Outlined(dl, 12f, p + new float2(5f, -7f), MarkColor, label);
        }
        dl.PopClipRect();
        // Astronaute : flèche vers son cap.
        var h = Bearing(forward) * Math.PI / 180.0;
        var f = new float2((float)Math.Sin(h), (float)-Math.Cos(h));
        var r = new float2(-f.Y, f.X);
        dl.AddTriangleFilled(mid + f * 9f, mid - f * 6f + r * 6f, mid - f * 6f - r * 6f, new ImColor8(90, 240, 120, 255));
        dl.AddRect(o, o + new float2(size, size), new ImColor8(200, 210, 220, 180), 6f);
        Outlined(dl, 13f, o + new float2(6f, 4f), new ImColor8(255, 110, 90, 255), "N");
        Outlined(dl, 12f, o + new float2(size - 52f, size - 18f), new ImColor8(200, 210, 220, 220), "300 m");
    }

    /// <summary>
    /// Jauges des pièces chaudes, comme KSP : barre de température (vert → rouge à la
    /// limite de destruction) et, pour un bouclier, ablateur restant en bleu.
    /// </summary>
    private static void DrawHeatGauges()
    {
        var dl = ImGui.GetForegroundDrawList();
        foreach (var (p, ratio, ablator) in HeatGauges)
        {
            var origin = p + new float2(14f, -10f);
            var size = new float2(46f, 6f);
            var r = (float)Math.Clamp(ratio, 0.0, 1.0);
            dl.AddRectFilled(origin, origin + size, new ImColor8(20, 20, 20, 170));
            var color = r < 0.6f ? new ImColor8(90, 220, 90, 230) : r < 0.85f ? new ImColor8(255, 170, 40, 230) : new ImColor8(255, 60, 40, 255);
            dl.AddRectFilled(origin, origin + new float2(size.X * r, size.Y), color);
            dl.AddRect(origin, origin + size, new ImColor8(230, 230, 230, 160));
            if (ablator >= 0.0)
            {
                var o2 = origin + new float2(0f, size.Y + 2f);
                dl.AddRectFilled(o2, o2 + size, new ImColor8(20, 20, 20, 170));
                dl.AddRectFilled(o2, o2 + new float2(size.X * (float)Math.Clamp(ablator, 0.0, 1.0), size.Y), new ImColor8(80, 160, 255, 230));
                dl.AddRect(o2, o2 + size, new ImColor8(230, 230, 230, 160));
            }
        }
    }

    /// <summary>Réticule de visée : cercle et croix là où pointe le nez (amarrage, alignement).</summary>
    private static void DrawBoresight(float2 display)
    {
        if (Boresight is not { } p || p.X < 0f || p.Y < 0f || p.X > display.X || p.Y > display.Y)
            return;
        var dl = ImGui.GetForegroundDrawList();
        var col = new ImColor8(120, 255, 150, 200);
        dl.AddCircle(p, 14f, col, 32, 1.5f);
        dl.AddLine(p + new float2(-26f, 0f), p + new float2(-8f, 0f), col, 1.5f);
        dl.AddLine(p + new float2(8f, 0f), p + new float2(26f, 0f), col, 1.5f);
        dl.AddLine(p + new float2(0f, -26f), p + new float2(0f, -8f), col, 1.5f);
        dl.AddLine(p + new float2(0f, 8f), p + new float2(0f, 26f), col, 1.5f);
        dl.AddCircleFilled(p, 1.6f, col);
    }

    /// <summary>F10 : pièce, planche et fichier réellement chargés (diagnostic).</summary>
    public static bool ShowDeckInfo;

    private static void BuildDeckInfo(Apoapsis.Game.Game game, float2 display)
    {
        if (!ShowDeckInfo || game.Cockpit is not { } cockpit)
            return;
        ImGui.SetNextWindowPos(new float2(display.X - 12f, 40f), ImGuiCond.Always, new float2(1f, 0f));
        if (!ImGui.Begin("##planche"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }
        ImGui.Text("pièce : " + cockpit.Part.Id);
        ImGui.Text("planche : " + cockpit.Config.Deck);
        var file = cockpit.DeckFile;
        var exists = file is { Length: > 0 } && File.Exists(file);
        ImGui.Text((exists ? "fichier : " : "!! copie embarquée : ") + (file ?? "aucun fichier"));
        ImGui.End();
    }

    /// <summary>Bandeau de vol en vue intérieure : altitude, vitesse, gaz, g.</summary>
    private static void BuildCockpitStrip(Apoapsis.Game.Game game, float2 display)
    {
        var v = game.Vessel;
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var radar = game.RadarAltitude;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y - 12f), ImGuiCond.Always, new float2(0.5f, 1f));
        if (ImGui.Begin("##bandeau"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.Text($"ALT {Dist(v.AltitudeM)}   {(radar < 50_000.0 ? $"SOL {Dist(radar)}   " : "")}VIT {v.Velocity.Length():0} m/s (sol {surface.Length():0})   GAZ {v.Throttle * 100.0:0} %   {v.ProperAcceleration.Length() / 9.80665:0.0} g   [C] sortir  [clic droit] regarder");
        }
        ImGui.End();
    }

    // ---------------------------------------------------------------- orbital

    private static void BuildOrbitPanel(Vessel v, Apoapsis.Game.Game game)
    {
        // Sous la barre du haut (elle masquait la première ligne).
        ImGui.SetNextWindowPos(new float2(12f, 60f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(300f, 0f), ImGuiCond.Always);
        if (ImGui.Begin("##orbit"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.Text($"{v.RefBody.Name}   {Dist(v.AltitudeM)}");
            ImGui.Text($"Vitesse   {v.Velocity.Length():0.0} m/s");

            // Électricité : charge des batteries, bilan (production − consommation).
            if (Electric.Capacity(v) > 0.0)
            {
                var charge = Electric.Stored(v) / Electric.Capacity(v);
                var net = v.Parts.Select(p => p.Module<SolarModule>()).OfType<SolarModule>().Sum(s => s.Output) - Electric.Demand(v);
                Safe.TextColored(charge < 0.1 ? new float4(1f, 0.35f, 0.3f, 1f) : new float4(0.75f, 0.85f, 1f, 1f),
                    $"Énergie   {charge * 100.0:0} %  ({net:+0;-0} W)");
            }

            // Support de vie : jours de réserves de l'équipage (O2, eau, vivres, cartouches de CO2).
            if (v.IsCrewed && !game.IsEva)
            {
                var days = LifeSupport.DaysLeft(v);
                var lack = v.NoOxygenTime + v.NoWaterTime + v.NoFoodTime > 0.0;
                Safe.TextColored(lack || days < 1.0 ? new float4(1f, 0.35f, 0.3f, 1f) : days < 3.0 ? new float4(1f, 0.75f, 0.3f, 1f) : new float4(0.75f, 0.9f, 0.8f, 1f),
                    double.IsInfinity(days) ? "Vie       -"
                        : $"Vie       {LifeSupport.Crew(v)} pers., {days:0.0} j{(LifeSupport.Recycling(v) ? " (recyclage)" : "")}{(lack ? "  RÉSERVES ÉPUISÉES" : "")}");
            }

            // Réseau : force du signal et premier relais ; sonde coupée du sol = commandes bloquées.
            var link = game.Network.ConnectionOf(v);
            if (game.IsPassenger)
                Safe.TextColored(new float4(0.5f, 0.85f, 1f, 1f), $"Passager    {v.Owner ?? "?"} pilote (Tab : changer de vaisseau)");
            else if (game.IsEva && v.Parts[0].Module<SuitModule>() is { } suit)
                Safe.TextColored(suit.Oxygen < 1800.0 ? new float4(1f, 0.4f, 0.3f, 1f) : new float4(0.6f, 0.9f, 1f, 1f),
                    $"Scaphandre  O2 {TimeSpan.FromSeconds(suit.Oxygen):h\\hmm}   échantillons {v.Samples.Count}   (P drapeau, K échantillon, H bord)");
            // À pied : touches de marche, nommées selon la disposition du clavier (ZQSD en AZERTY).
            if (game.OnFoot)
            {
                static string K(Command c) => Controls.Name(Controls.KeyOf(c));
                var color = new float4(0.6f, 0.9f, 1f, 1f);
                Safe.TextColored(color, $"Marche      {K(Command.PitchUp)}/{K(Command.PitchDown)} avancer   {K(Command.YawLeft)}/{K(Command.YawRight)} tourner");
                Safe.TextColored(color, $"            {K(Command.RollLeft)}/{K(Command.RollRight)} de côté   {K(Command.Stage)} sauter   {K(Command.ThrottleUp)} courir");
            }
            // Centre spatial : un hall à portée s'ouvre avec H.
            if (game.FlareCountdown() is { } flare)
            {
                var dose = game.Doses.GetValueOrDefault(v.Id);
                Safe.TextColored(new float4(1f, 0.35f, 0.2f, 1f), flare > 0.0
                    ? $"ÉRUPTION SOLAIRE dans {flare:0} min : à bord, sous un dôme ou dans un couloir"
                    : game.IsEva && !game.InPressurized
                        ? $"ÉRUPTION SOLAIRE : à découvert ! dose {dose:0} mSv"
                        : $"ÉRUPTION SOLAIRE : à l'abri{(dose > 0.0 ? $" (dose reçue {dose:0} mSv)" : "")}");
            }
            if (game.IsEva && game.Stamina < 0.999)
            {
                ImGui.ProgressBar((float)game.Stamina, new float2(160f, 0f), game.Sliding ? "glisse !"u8 : "souffle"u8);
            }
            if (game.IsEva && game.CentreDeskInFront() is { } desk)
                Safe.TextColored(new float4(1f, 0.82f, 0.35f, 1f), $"H : s'asseoir au poste {desk.Role} ({desk.Title})");
            else if (game.IsEva && game.BoardableShip() is null && game.NearbyElevator() is { } ride)
                Safe.TextColored(new float4(0.55f, 1f, 0.6f, 1f), $"H : monter en cabine jusqu'à {ride.Station.Name}");
            else if (game.IsEva && game.BoardableShip() is { } ship)
                Safe.TextColored(new float4(0.55f, 1f, 0.6f, 1f), Apoapsis.Game.Game.Locomotive(ship) is not null || ship.Parts.Any(p => p.Module<WheelModule>() is not null)
                    ? $"H : monter dans {ship.Name} et conduire"
                    : $"H : monter à bord de {ship.Name}");
            else if (game.IsEva && game.NearbyEntry() is { } entry)
                Safe.TextColored(new float4(0.55f, 1f, 0.6f, 1f), $"H : entrer dans le {Program.SceneLabel(entry.Scene)}");
            else if (v.RadioBlackout)
                Safe.TextColored(new float4(1f, 0.55f, 0.25f, 1f), "Signal    coupé : plasma de rentrée"u8);
            else if (link.Connected)
            {
                var s = (float)link.Strength;
                Safe.TextColored(new float4(1f - s * 0.6f, 0.45f + 0.55f * s, 0.4f, 1f),
                    $"Signal    {link.Strength * 100.0:0} %  via {string.Join(" > ", link.Path)}");
            }
            else if (v.IsCrewed)
                Safe.TextColored(new float4(0.9f, 0.75f, 0.3f, 1f), "Signal    aucun (équipage à bord)"u8);
            else
                Safe.TextColored(new float4(1f, 0.3f, 0.25f, 1f), "PAS DE SIGNAL : sonde hors de contrôle"u8);

            // Près du sol : altitude radar, vitesses par rapport au sol qui tourne.
            var radar = game.RadarAltitude;
            if (radar < 50_000.0)
            {
                var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
                var vertical = surface.Dot(v.Position.Normalized());
                ImGui.Text($"Sol       {Dist(radar)}");
                ImGui.Text($"V. sol    {surface.Length():0.0} m/s   V. vert. {vertical:+0.0;-0.0} m/s");
            }

            // Dans l'air : pression, Mach, pression dynamique, échauffement.
            if (v.Density > 0.0)
            {
                var air = v.RefBody.Atmosphere!;
                ImGui.Text($"Air       {air.PressureAt(v.AltitudeM) / 1000.0:0.###} kPa   Mach {v.Mach:0.00}");
                ImGui.Text($"Q         {v.DynamicPressure / 1000.0:0.0} kPa   Traînée {v.DragForce / 1000.0:0.0} kN");
                if (v.WindVelocity.LengthSquared() > 0.04)
                {
                    var (from, speed) = Wind.Describe(v.WindVelocity, v.Position);
                    ImGui.Text($"Vent      {speed * 3.6:0} km/h du {from:000}°");
                }
            }
            if (v.HottestRatio > 0.5)
            {
                var hot = (float)Math.Clamp((v.HottestRatio - 0.5) * 2.0, 0.0, 1.0);
                Safe.TextColored(new float4(1f, 1f - 0.6f * hot, 0.3f, 1f), $"Échauffement {v.HottestRatio * 100.0:0} % de la limite");
            }

            // Impact prévu (roue libre, air et relief compris).
            if (!v.Landed && !v.Crashed && game.Prediction.Current?.Impact is { } impact)
            {
                var dtImpact = impact.Ut - game.System.Ut;
                Safe.TextColored(impact.Speed > 12.0 ? new float4(1f, 0.45f, 0.35f, 1f) : new float4(1f, 0.85f, 0.4f, 1f),
                    $"Impact    {Duration(dtImpact)}   {impact.Speed:0} m/s");
                ImGui.Text($"          {Math.Abs(impact.Latitude):0.00}°{(impact.Latitude >= 0 ? "N" : "S")} {Math.Abs(impact.Longitude):0.00}°{(impact.Longitude >= 0 ? "E" : "O")}");
            }

            // Cible choisie sur la carte des gisements (F3) : distance au sol et cap.
            if (game.TargetBearing() is { } aim && game.SurfaceTarget is { } target)
                Safe.TextColored(new float4(1f, 0.55f, 0.45f, 1f), $"Cible     {Dist(aim.Distance)}  cap {aim.Bearing:000}°  ({target.Label})");

            if (v.Crashed)
                Safe.TextColored(new float4(1f, 0.35f, 0.3f, 1f), $"ÉCRASÉ à {v.ImpactSpeed:0} m/s - Maj+B : atelier");
            else if (v.Landed)
                Safe.TextColored(new float4(0.4f, 1f, 0.5f, 1f), "POSÉ"u8);

            var apo = v.Apoapsis() - v.RefBody.Radius;
            var peri = v.Periapsis() - v.RefBody.Radius;
            ImGui.Text($"Apoapse   {Dist(apo)}");
            ImGui.Text($"Périapse  {Dist(peri)}");
            ImGui.Text($"Période   {v.Period() / 60.0:0.00} min");

            var o = v.OsculatingOrbit;
            ImGui.Text($"Excentricité {o.E:0.0000}   Inc. {o.Inclination() * 180.0 / Math.PI:0.00}°");
            ImGui.Separator();
            ImGui.Text($"UT  {SolarSystem.UtcDate(game.System.Ut):yyyy-MM-dd HH:mm:ss} UTC");
        }
        ImGui.End();
    }

    // ----------------------------------------------------------------- systems

    private static void BuildSystemsPanel(Apoapsis.Game.Game game, Vessel v)
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(new float2(12f, io.DisplaySize.Y - 218f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(340f, 206f), ImGuiCond.Always);
        if (ImGui.Begin("##systems"u8, Overlay))
        {
            var stage = v.CurrentStage;
            ImGui.Text($"ÉTAGE {Math.Max(stage + 1, 0)} / {Math.Max(v.MaxStage + 1, 0)}");
            ImGui.SameLine();
            ImGui.Text($"   Masse {v.Mass / 1000.0:0.0} t");

            ImGui.ProgressBar((float)v.Throttle, new float2(280f, 16f), $"Poussée {v.Throttle * 100.0:0} %");
            ImGui.Text($"TWR {Twr(v):0.00}   Poussée {v.AvailableThrust() / 1000.0:0} kN");
            if (ImGui.IsItemHovered())
                Safe.SetTooltip("TWR : poussée rapportée au poids local. Au-dessus de 1, le vaisseau décolle."u8);
            ImGui.Text($"Ergols {v.RemainingFuel / 1000.0:0.0} t   Monergol {v.RemainingMonopropellant:0} kg");
            ImGui.Text($"Delta-v restant {RemainingDv(game, v) / 1000.0:0.00} km/s ({_stageCount} étage(s))");
            if (ImGui.IsItemHovered())
                Safe.SetTooltip("Somme des Delta-v de tous les étages restants (équation de Tsiolkovski)."u8);

            ImGui.Separator();
            ImGui.Text($"SAS {(v.SasOn ? "ON" : "off")} [{SasLabel(v.SasMode)}]   RCS {(v.RcsOn ? "ON" : "off")}");
            if (ImGui.IsItemHovered())
                Safe.SetTooltip("SAS : stabilisation de l'attitude (T, modes 1-9). RCS : petites poussées latérales, utiles pour s'orienter sans moteur principal (X)."u8);
            if (v.Wheels.Any())
            {
                ImGui.Text($"Train {(v.GearDown ? "sorti" : "rentré")} (G)   ");
                ImGui.SameLine();
                if (v.Brakes)
                    Safe.TextColored(new float4(1f, 0.55f, 0.2f, 1f), "FREINS"u8);
                else
                    Safe.TextDisabled("freins : B"u8);
            }
            ImGui.Text($"Warp x{game.System.WarpRate():0}   {(game.View == Apoapsis.Game.ViewMode.Flight ? "VOL" : "CARTE")}");
        }
        ImGui.End();
    }

    private static string SasLabel(SasMode mode) => mode switch
    {
        SasMode.Prograde => "prograde",
        SasMode.Retrograde => "rétrograde",
        SasMode.RadialOut => "radial+",
        SasMode.RadialIn => "radial-",
        SasMode.NormalPlus => "normal+",
        SasMode.NormalMinus => "normal-",
        SasMode.Maneuver => "noeud",
        _ => "stabilité",
    };

    private static double Twr(Vessel v)
    {
        var t = v.AvailableThrust();
        return v.Mass > 0.0 ? t / (v.Mass * G0) : 0.0;
    }

    /// <summary>Δv des étages encore attachés (recalculé quatre fois par seconde).</summary>
    private static double RemainingDv(Apoapsis.Game.Game game, Vessel v)
    {
        var ut = game.System.Ut;
        if (v.CurrentStage == _statsStage && Math.Abs(ut - _statsAt) < 0.25)
            return _dvLeft;

        var (stages, _, _) = StageStats.Compute(v.Parts);
        var sum = 0.0;
        var count = 0;
        foreach (var s in stages)
        {
            if (s.Stage > v.CurrentStage)
                continue;
            sum += s.DvVac;
            count++;
        }

        _statsAt = ut;
        _statsStage = v.CurrentStage;
        _dvLeft = sum;
        _stageCount = count;
        return sum;
    }

    // ----------------------------------------------------------------- attitude

    private static void BuildAttitude(Vessel v, Vessel? target, float2 display)
    {
        const float size = 300f;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f - size * 0.5f - 40f, display.Y - size - 14f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(size + 80f, size), ImGuiCond.Always);
        if (!ImGui.Begin("##navball"u8, Overlay))
        {
            ImGui.End();
            return;
        }

        var origin = ImGui.GetCursorScreenPos() + new float2(40f, 0f);
        DrawAttitude(v, target, origin, size);

        // Cap, assiette, roulis et mode de vitesse en clair sous la boule.
        var (heading, pitch, roll) = Navball.Angles(v);
        var (_, surface) = Navball.DisplayVelocity(v);
        var rollText = Math.Abs(pitch) < 85.0 ? $"{roll:+000;-000}" : "---";
        ImGui.SetCursorScreenPos(new float2(origin.X - 20f, origin.Y + size - 30f));
        ImGui.Text($"CAP {heading:000.0}  ASS {pitch:+00.0;-00.0}  RLS {rollText}  {(surface ? "SURF" : "ORB")}");

        ImGui.End();
    }

    internal static void DrawAttitude(Vessel v, Vessel? target, float2 origin, float size)
    {
        var dl = ImGui.GetWindowDrawList();
        // Boule un peu en retrait du bord : la rose des vents l'entoure.
        var c = new float2(origin.X + size * 0.5f, origin.Y + size * 0.5f - 14f);
        Navball.Draw(dl, v, target, c, size * 0.355f);
    }
}
