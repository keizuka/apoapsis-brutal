using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Toile de la planche de bord du cockpit IVA : une fenêtre plein cadre dans le
/// contexte ImGui de la toile (<c>Renderer.BeginCanvasFrame</c>), rendue dans une
/// texture plaquée sur la planche 3D. Disposition reprise du jeu Godot
/// (1 600 px/m) : trois MFD (SYS en haut, VOL à gauche, PIL à droite), boule de
/// navigation au centre, cadrans ERGOLS / G / Q, interrupteurs SAS et RCS,
/// bouton d'étage, six voyants.
/// </summary>
public static class CockpitPanelUi
{
    private const float PxPerMeter = 1600f;

    private static readonly ImColor8 Panel = new(42, 45, 50, 255);
    private static readonly ImColor8 Bezel = new(20, 22, 25, 255);
    private static readonly ImColor8 Ink = new(225, 228, 220, 255);
    private static readonly ImColor8 DimInk = new(130, 135, 130, 255);
    private static readonly ImColor8 RedInk = new(235, 70, 55, 255);

    public static void Build(Apoapsis.Game.Game game)
    {
        var (ox, oy) = CockpitInterior.CanvasOrigin;
        var origin = new float2(ox, oy);
        ImGui.SetNextWindowPos(origin, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(SceneView.CanvasWidth, SceneView.CanvasHeight), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings
                    | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBackground;
        if (ImGui.Begin("##planche"u8, flags))
        {
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(origin, origin + new float2(SceneView.CanvasWidth, SceneView.CanvasHeight), Panel);

            var v = game.Vessel;

            // Trois écrans multifonctions (onglets + page), cadres en relief.
            Screen(game, dl, 2, At(0.0, 0.235) - new float2(240f, MfdUi.PanelScreenHeight * 0.5f));
            Screen(game, dl, 3, At(-0.355, 0.0) - new float2(240f, MfdUi.PanelScreenHeight * 0.5f));
            Screen(game, dl, 4, At(0.355, 0.0) - new float2(240f, MfdUi.PanelScreenHeight * 0.5f));

            // DSKY de l'AGC : afficheurs en haut à gauche, clavier en haut à droite.
            var dskySize = new float2(600f, 350f);
            DskyUi.DrawPanel(game, dl, origin + new float2(24f, 14f),
                origin + new float2(SceneView.CanvasWidth - 24f - dskySize.X, 14f), dskySize);

            // Boule de navigation au centre.
            const float ball = 330f;
            var ballOrigin = At(0.0, -0.035) - new float2(ball * 0.5f, ball * 0.5f);
            dl.AddCircleFilled(ballOrigin + new float2(ball * 0.5f, ball * 0.5f), ball * 0.54f, Bezel, 64);
            FlightUi.DrawAttitude(v, game.LiveTarget, ballOrigin, ball);

            // Cadrans à aiguille.
            var g = v.ProperAcceleration.Length() / 9.80665;
            Gauge(dl, At(-0.45, -0.265), StageFuel(v), 1.0, "ERGOLS", redBelow: 0.15);
            Gauge(dl, At(-0.33, -0.265), g, 8.0, "G", redAbove: 5.0);
            Gauge(dl, At(-0.21, -0.265), v.DynamicPressure / 1000.0, 60.0, "Q kPa", redAbove: 40.0);

            // Interrupteurs et bouton d'étage.
            if (Switch(dl, At(-0.08, -0.27), "SAS", v.SasOn))
                v.ToggleSas();
            if (Switch(dl, At(0.0, -0.27), "RCS", v.RcsOn))
                v.RcsOn = !v.RcsOn;
            if (PushButton(dl, At(0.11, -0.265), "ETAGE"))
                game.Stage();

            // Voyants.
            Light(dl, At(0.26, -0.245), "G ELEVE", g > 5.0, (255, 77, 51));
            Light(dl, At(0.26, -0.285), "ERGOLS", StageFuel(v) < 0.1, (255, 166, 26));
            Light(dl, At(0.36, -0.245), "MAX Q", v.DynamicPressure > 40e3, (255, 166, 26));
            Light(dl, At(0.36, -0.285), "AU SOL", v.Landed, (77, 230, 255));
            Light(dl, At(0.46, -0.245), "ATMO", v.Density > 1e-6, (77, 230, 255));
            Light(dl, At(0.46, -0.285), "SURCHAUFFE", v.HottestRatio > 0.8, (255, 77, 51));

            // Lecture de la manette (la poignée 3D est sur la console de droite).
            Label(dl, At(0.11, -0.335), $"GAZ {v.Throttle * 100.0:0} %", 18f, Ink);
        }
        ImGui.End();
        ImGui.PopStyleVar();
    }

    /// <summary>Point de la toile pour une position (m) sur la planche, origine au centre, Y vers le haut.</summary>
    private static float2 At(double x, double y)
    {
        var (ox, oy) = CockpitInterior.CanvasOrigin;
        return new float2(
            ox + (float)((x + CockpitInterior.PanelWidth * 0.5) * PxPerMeter),
            oy + (float)((CockpitInterior.PanelHeight * 0.5 - y) * PxPerMeter));
    }

    private static void Screen(Apoapsis.Game.Game game, ImDrawListPtr dl, int screen, float2 corner)
    {
        dl.AddRectFilled(corner - new float2(12f, 12f), corner + new float2(492f, MfdUi.PanelScreenHeight + 12f), Bezel, 10f);
        MfdUi.DrawPanelScreen(game, screen, corner);
    }

    /// <summary>Fraction d'ergols du segment qui alimente les moteurs actifs.</summary>
    private static double StageFuel(Vessel v)
    {
        var segment = v.ActiveEngines.Select(e => e.Part.Segment).DefaultIfEmpty(-1).First();
        if (segment < 0)
            return 0.0;
        var (amount, capacity) = v.PropellantIn(segment);
        return capacity > 0.0 ? amount / capacity : 0.0;
    }

    private static void Label(ImDrawListPtr dl, float2 center, string text, float size, ImColor8 color)
    {
        var width = text.Length * size * 0.55f;
        dl.AddText(ImGui.GetFont(), size, center - new float2(width * 0.5f, size * 0.5f), color, text);
    }

    /// <summary>Cadran rond : graduations sur 270°, aiguille, zone rouge, légende.</summary>
    private static void Gauge(ImDrawListPtr dl, float2 c, double value, double max, string caption,
        double redAbove = double.PositiveInfinity, double redBelow = double.NegativeInfinity)
    {
        const float r = 78f;
        dl.AddCircleFilled(c, r + 6f, Bezel, 48);
        dl.AddCircleFilled(c, r, new ImColor8(12, 13, 15, 255), 48);
        for (var i = 0; i <= 10; i++)
        {
            var f = i / 10.0;
            var tickValue = f * max;
            var a = (135.0 + 270.0 * f) * Math.PI / 180.0;
            var (s, co) = Math.SinCos(a);
            var red = tickValue > redAbove || tickValue < redBelow;
            var outer = c + new float2((float)co, (float)s) * (r - 4f);
            var inner = c + new float2((float)co, (float)s) * (r - (i % 5 == 0 ? 20f : 12f));
            dl.AddLine(inner, outer, red ? RedInk : Ink, i % 5 == 0 ? 3f : 2f);
        }

        var t = Math.Clamp(value / max, 0.0, 1.0);
        var angle = (135.0 + 270.0 * t) * Math.PI / 180.0;
        var (sn, cs) = Math.SinCos(angle);
        var alarm = value > redAbove || value < redBelow;
        dl.AddLine(c, c + new float2((float)cs, (float)sn) * (r - 12f), alarm ? RedInk : new ImColor8(255, 200, 80, 255), 4f);
        dl.AddCircleFilled(c, 7f, Ink, 16);
        Label(dl, c + new float2(0f, r * 0.45f), caption, 16f, DimInk);
    }

    /// <summary>Interrupteur à bascule cliquable ; renvoie true quand il est basculé.</summary>
    private static bool Switch(ImDrawListPtr dl, float2 c, string caption, bool on)
    {
        dl.AddRectFilled(c - new float2(34f, 52f), c + new float2(34f, 52f), Bezel, 6f);
        var lever = on ? -1f : 1f;
        dl.AddRectFilled(c + new float2(-9f, -6f), c + new float2(9f, 6f), DimInk, 3f);
        dl.AddLine(c, c + new float2(0f, 34f * lever), Ink, 9f);
        dl.AddCircleFilled(c + new float2(0f, 34f * lever), 9f, on ? new ImColor8(120, 255, 150, 255) : Ink, 16);
        Label(dl, c + new float2(0f, 70f), caption, 16f, on ? new ImColor8(120, 255, 150, 255) : DimInk);
        ImGui.SetCursorScreenPos(c - new float2(34f, 52f));
        return ImGui.InvisibleButton($"##{caption}", new float2(68f, 104f));
    }

    /// <summary>Gros bouton poussoir rouge ; renvoie true au clic.</summary>
    private static bool PushButton(ImDrawListPtr dl, float2 c, string caption)
    {
        ImGui.SetCursorScreenPos(c - new float2(48f, 48f));
        var clicked = ImGui.InvisibleButton($"##{caption}", new float2(96f, 96f));
        var held = ImGui.IsItemActive();
        dl.AddCircleFilled(c, 48f, Bezel, 32);
        dl.AddCircleFilled(c, held ? 34f : 38f, new ImColor8(190, 40, 30, 255), 32);
        Label(dl, c + new float2(0f, 66f), caption, 16f, Ink);
        return clicked;
    }

    private static void Light(ImDrawListPtr dl, float2 c, string caption, bool on, (byte R, byte G, byte B) color)
    {
        var half = new float2(70f, 26f);
        dl.AddRectFilled(c - half - new float2(4f, 4f), c + half + new float2(4f, 4f), Bezel, 4f);
        var fill = on
            ? new ImColor8(color.R, color.G, color.B, 255)
            : new ImColor8((byte)(color.R / 6), (byte)(color.G / 6), (byte)(color.B / 6), 255);
        dl.AddRectFilled(c - half, c + half, fill, 3f);
        Label(dl, c, caption, 17f, on ? new ImColor8(20, 10, 5, 255) : DimInk);
    }
}
