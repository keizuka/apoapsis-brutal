using System.Diagnostics;
using Apoapsis.Core;
using Apoapsis.Render;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;

namespace Apoapsis.Editor;

/// <summary>
/// Point d'entrée de l'éditeur. Étape 2 : système solaire képlérien rendu par
/// le raytracer SSBO du renderer, vaisseau sur rails, warp et télémétrie ImGui.
/// </summary>
public static class Program
{
    private const float FovDeg = 60f;

    public static void Main()
    {
        using var renderer = new Renderer("Apoapsis", 1600, 900);
        var game = new Apoapsis.Game.Game();
        var camera = new MapCamera();

        var last = Stopwatch.GetTimestamp();
        var prevWarpUp = false;
        var prevWarpDown = false;

        while (!renderer.WindowShouldClose)
        {
            renderer.PollEvents();

            var now = Stopwatch.GetTimestamp();
            var dt = Math.Clamp((now - last) / (double)Stopwatch.Frequency, 0.0, 0.25);
            last = now;

            // Backends ImGui d'abord : l'IO (molette, WantCaptureMouse) est fraîche ensuite.
            renderer.BeginUiFrame();

            HandleWarpKeys(renderer.Window, game, ref prevWarpUp, ref prevWarpDown);
            camera.Update(renderer.Window);
            game.Update(dt);

            var vesselPos = game.VesselPosition();
            camera.GetBasis(vesselPos, out var camPos, out var forward, out var up);

            var tanFov = (float)Math.Tan(FovDeg * Math.PI / 360.0);
            var aspect = (float)renderer.Width / renderer.Height;
            var pixelAngle = 2f * tanFov / renderer.Height;

            renderer.SetScene(game.BuildScene(camPos, forward, up, tanFov, aspect, pixelAngle));
            EditorUi.Build(renderer, game, camera);
            renderer.RenderFrame();

            // Contrat « life-span of one frame » des ImString interpolés : l'arène
            // commune (8 Mo, append-only) est vidée après le rendu, sinon elle
            // se remplit indéfiniment et finit par planter l'UI.
            ImString.SharedStorage.Reset();
        }
    }

    /// <summary>Z / X comme dans KSP : faire monter/descendre l'échelle de warp (détection de front montant).</summary>
    private static void HandleWarpKeys(GlfwWindow window, Apoapsis.Game.Game game, ref bool prevUp, ref bool prevDown)
    {
        var up = Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_X) == Glfw.Constants.GLFW_PRESS;
        var down = Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_Z) == Glfw.Constants.GLFW_PRESS;

        if (up && !prevUp)
            game.System.WarpIndex = Math.Min(game.System.WarpIndex + 1, SolarSystem.WarpRails.Length - 1);
        if (down && !prevDown)
            game.System.WarpIndex = Math.Max(game.System.WarpIndex - 1, 0);

        prevUp = up;
        prevDown = down;
    }
}
