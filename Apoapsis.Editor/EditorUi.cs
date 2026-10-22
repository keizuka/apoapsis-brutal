using Apoapsis.Core;
using Apoapsis.Render;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// UI de l'éditeur : télémétrie du vaisseau (apo/peri/période), échelle de
/// warp, liste des corps, plus le tableau de bord du socle (GPU, swapchain, FPS).
/// Les littéraux passés à ImGui sont en UTF-8 (u8) comme demandé par les analyseurs BRUTAL.
/// </summary>
public static class EditorUi
{
    private static bool _showDemoWindow;
    private static float _smoothedFps;

    public static void Build(Renderer renderer, Apoapsis.Game.Game game, MapCamera camera)
    {
        BuildTelemetry(game);
        BuildWarp(game);
        BuildBodies(game);
        BuildDashboard(renderer);

        if (_showDemoWindow)
            ImGui.ShowDemoWindow(ref _showDemoWindow);
    }

    /// <summary>Distance lisible : m → km → Mm → Gm selon l'ordre de grandeur.</summary>
    private static string Dist(double meters) => Math.Abs(meters) switch
    {
        < 1e6 => $"{meters:0} m",
        < 1e9 => $"{meters / 1e3:0} km",
        < 1e12 => $"{meters / 1e6:0.#} Mm",
        _ => $"{meters / 1e9:0.##} Gm",
    };

    private static void BuildTelemetry(Apoapsis.Game.Game game)
    {
        ImGui.SetNextWindowSize(new float2(360f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Vaisseau"u8))
        {
            var sys = game.System;
            var vessel = game.Vessel;
            var rel = vessel.RelativePosition(sys.Ut);
            var vel = vessel.RelativeVelocity(sys.Ut);

            ImGui.Text($"Corps de référence : {vessel.RefBody.Name}");
            ImGui.Text($"Altitude : {Dist(vessel.Altitude(sys.Ut))}");
            ImGui.Text($"Vitesse : {vel.Length():0} m/s");
            ImGui.Text($"Apoapse : {Dist(vessel.Apoapsis())}");
            ImGui.Text($"Périapse : {Dist(vessel.Periapsis())}");
            ImGui.Text($"Période : {vessel.Period() / 60.0:0.0} min");
            ImGui.Text($"Distance au centre : {Dist(rel.Length())}");

            ImGui.Separator();
            ImGui.Text($"UT : {SolarSystem.UtcDate(sys.Ut):yyyy-MM-dd HH:mm:ss} UTC");
            ImGui.Text($"({sys.Ut:0} s depuis J2000)");
        }
        ImGui.End();
    }

    private static void BuildWarp(Apoapsis.Game.Game game)
    {
        var sys = game.System;
        ImGui.SetNextWindowSize(new float2(360f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Accélération du temps"u8))
        {
            ImGui.Text($"x{sys.WarpRate():0}  (Z / X pour changer)");
            ImGui.Separator();

            for (var i = 0; i < SolarSystem.WarpRails.Length; i++)
            {
                if (i > 0)
                    ImGui.SameLine();

                if (i == sys.WarpIndex)
                {
                    // Rail actif : affiché en texte, pas en bouton.
                    ImGui.Text($"x{SolarSystem.WarpRails[i]:0}");
                }
                else if (ImGui.Button($"x{SolarSystem.WarpRails[i]:0}##warp{i}"))
                {
                    sys.WarpIndex = i;
                }
            }
        }
        ImGui.End();
    }

    private static void BuildBodies(Apoapsis.Game.Game game)
    {
        ImGui.SetNextWindowSize(new float2(360f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Corps célestes"u8))
        {
            ImGui.Text($"Système : {game.System.Bodies.Count} corps (éléments képlériens J2000)");
            ImGui.Separator();
            foreach (var b in game.System.Bodies.Values)
            {
                var parent = b.Parent is null ? "—" : b.Parent.Name;
                ImGui.Text($"{b.Name,-10} R = {b.Radius / 1000,8:0} km   SOI = {b.Soi / 1e6,9:0.#} Mm   ({parent})");
            }
        }
        ImGui.End();
    }

    private static void BuildDashboard(Renderer renderer)
    {
        ImGui.SetNextWindowSize(new float2(400f, 0f), ImGuiCond.FirstUseEver);

        if (ImGui.Begin("Apoapsis — socle BRUTAL"u8))
        {
            var delta = ImGui.GetIO().DeltaTime;
            if (delta > 0f)
                _smoothedFps += (1f / delta - _smoothedFps) * 0.1f;

            ImGui.Text($"GPU : {renderer.GpuName}");
            ImGui.Text($"Swapchain : {renderer.Width} x {renderer.Height}, {renderer.ImageCount} images");
            ImGui.Text($"FPS : {_smoothedFps:0.0}  ({delta * 1000f:0.00} ms)");

            ImGui.Separator();

            ImGui.Checkbox("Fenêtre démo ImGui"u8, ref _showDemoWindow);

            if (ImGui.Button("Quitter"u8))
                renderer.RequestClose();
        }
        ImGui.End();
    }
}
