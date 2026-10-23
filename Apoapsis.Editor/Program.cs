using System.Diagnostics;
using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;

namespace Apoapsis.Editor;

/// <summary>
/// Point d'entrée. Trois vues : vol (caméra poursuite/cockpit + HUD), carte
/// orbitale et atelier (VAB simplifié). Les commandes suivent KSP.
/// </summary>
public static class Program
{
    private const float FovDeg = 60f;

    private static readonly HashSet<int> Down = [];

    public static void Main()
    {
        using var renderer = new Renderer("Apoapsis", 1600, 900);
        var game = new Apoapsis.Game.Game();
        var mapCamera = new MapCamera();
        var flightCamera = new FlightCamera();

        var last = Stopwatch.GetTimestamp();

        // APOAPSIS_CAPTURE=chemin.png : capture après APOAPSIS_CAPTURE_DELAY s (15 par défaut), puis quitte.
        var capturePath = Environment.GetEnvironmentVariable("APOAPSIS_CAPTURE");
        var captureDelay = double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_CAPTURE_DELAY"),
            System.Globalization.CultureInfo.InvariantCulture, out var delay) ? delay : 15.0;
        var started = Stopwatch.GetTimestamp();

        while (!renderer.WindowShouldClose)
        {
            renderer.PollEvents();

            var now = Stopwatch.GetTimestamp();
            var dt = Math.Clamp((now - last) / (double)Stopwatch.Frequency, 0.0, 0.25);
            last = now;

            // Backends ImGui d'abord : l'IO (clavier, souris, WantCapture*) est fraîche ensuite.
            renderer.BeginUiFrame();

            HandleInput(renderer.Window, game, mapCamera, flightCamera, dt);

            if (game.View == ViewMode.Map)
                mapCamera.Update(renderer.Window);
            else if (game.View == ViewMode.Flight)
                flightCamera.Update(renderer.Window);

            game.Paused = game.View == ViewMode.Vab;
            game.Update(dt);

            var ut = game.System.Ut;
            var refAbs = game.System.AbsolutePosition(game.Vessel.RefBody, ut);

            DVec3 camPos, forward, up;
            if (game.View == ViewMode.Map)
            {
                mapCamera.GetBasis(game.Vessel.RelativePosition(ut), out var camRel, out forward, out up);
                camPos = refAbs + camRel;
            }
            else
            {
                // Près du sol (altitude radar < 20 km), caméra calée sur l'horizon.
                DVec3? localUp = game.RadarAltitude < 20_000.0 ? game.Vessel.Position.Normalized() : null;
                flightCamera.GetBasis(game.Vessel, game.VesselPosition(), out camPos, out forward, out up, localUp);

                // Caméra poursuite sous le relief : on la remonte et on revise le vaisseau.
                var lifted = game.KeepAboveGround(camPos);
                if (lifted != camPos && !flightCamera.Cockpit)
                {
                    camPos = lifted;
                    forward = (game.VesselPosition() - camPos).Normalized();
                    up -= forward * up.Dot(forward);
                    up = up.LengthSquared() > 1e-12 ? up.Normalized() : DVec3.UnitY;
                }
            }

            var tanFov = (float)Math.Tan(FovDeg * Math.PI / 360.0);
            var aspect = (float)renderer.Width / renderer.Height;
            var pixelAngle = 2f * tanFov / renderer.Height;

            renderer.SetScene(game.BuildScene(camPos, forward, up, tanFov, aspect, pixelAngle));
            EditorUi.Build(renderer, game, mapCamera, flightCamera);
            renderer.RenderFrame();

            if (capturePath is not null)
            {
                if (renderer.LastCapture is not null)
                    renderer.RequestClose();
                else if (Stopwatch.GetElapsedTime(started).TotalSeconds > captureDelay)
                    renderer.RequestCapture(capturePath);
            }

            // Contrat « life-span of one frame » des ImString interpolés.
            ImString.SharedStorage.Reset();
        }
    }

    // ------------------------------------------------------------------ entrées

    private static void HandleInput(GlfwWindow window, Apoapsis.Game.Game game, MapCamera mapCamera, FlightCamera flightCamera, double dt)
    {
        var io = ImGui.GetIO();

        if (Edge(window, Glfw.Constants.GLFW_KEY_F1))
            EditorUi.ToggleDebug();

        if (Edge(window, Glfw.Constants.GLFW_KEY_F2))
            MfdUi.Toggle();

        if (Edge(window, Glfw.Constants.GLFW_KEY_Y) && !io.WantCaptureKeyboard && game.Apollo is not null)
            EditorUi.ToggleDsky();

        if (!io.WantCaptureKeyboard)
        {
            if (Edge(window, Glfw.Constants.GLFW_KEY_M))
                game.View = game.View == ViewMode.Map ? ViewMode.Flight : ViewMode.Map;

            if (Edge(window, Glfw.Constants.GLFW_KEY_B))
                game.View = game.View == ViewMode.Vab ? ViewMode.Flight : ViewMode.Vab;

            HandleWarp(window, game);
        }

        if (game.View == ViewMode.Vab)
        {
            game.Vessel.UserControl = DVec3.Zero;
            game.Vessel.Translate = DVec3.Zero;
            return;
        }

        if (io.WantCaptureKeyboard || game.View == ViewMode.Map)
        {
            game.Vessel.UserControl = DVec3.Zero;
            game.Vessel.Translate = DVec3.Zero;
            return;
        }

        var v = game.Vessel;

        // Rotation : W/S tangage, A/D lacet, Q/E roulis (comme KSP).
        v.UserControl = new DVec3(
            (Held(window, Glfw.Constants.GLFW_KEY_S) ? 1.0 : 0.0) - (Held(window, Glfw.Constants.GLFW_KEY_W) ? 1.0 : 0.0),
            (Held(window, Glfw.Constants.GLFW_KEY_E) ? 1.0 : 0.0) - (Held(window, Glfw.Constants.GLFW_KEY_Q) ? 1.0 : 0.0),
            (Held(window, Glfw.Constants.GLFW_KEY_D) ? 1.0 : 0.0) - (Held(window, Glfw.Constants.GLFW_KEY_A) ? 1.0 : 0.0));

        // Translation RCS : flèches (x droite, y nez, z haut).
        v.Translate = new DVec3(
            (Held(window, Glfw.Constants.GLFW_KEY_RIGHT) ? 1.0 : 0.0) - (Held(window, Glfw.Constants.GLFW_KEY_LEFT) ? 1.0 : 0.0),
            (Held(window, Glfw.Constants.GLFW_KEY_UP) ? 1.0 : 0.0) - (Held(window, Glfw.Constants.GLFW_KEY_DOWN) ? 1.0 : 0.0),
            (Held(window, Glfw.Constants.GLFW_KEY_PAGE_UP) ? 1.0 : 0.0) - (Held(window, Glfw.Constants.GLFW_KEY_PAGE_DOWN) ? 1.0 : 0.0));

        // Poussée : Maj/Ctrl progressif, Z pleine, X coupée.
        if (Held(window, Glfw.Constants.GLFW_KEY_LEFT_SHIFT))
            v.Throttle = Math.Min(1.0, v.Throttle + dt * 0.7);
        if (Held(window, Glfw.Constants.GLFW_KEY_LEFT_CONTROL))
            v.Throttle = Math.Max(0.0, v.Throttle - dt * 0.7);

        if (Edge(window, Glfw.Constants.GLFW_KEY_Z))
            v.Throttle = 1.0;
        if (Edge(window, Glfw.Constants.GLFW_KEY_X))
            v.Throttle = 0.0;

        if (Edge(window, Glfw.Constants.GLFW_KEY_SPACE))
            game.Stage();
        if (Edge(window, Glfw.Constants.GLFW_KEY_T))
            v.ToggleSas();
        if (Edge(window, Glfw.Constants.GLFW_KEY_R))
            v.RcsOn = !v.RcsOn;
        if (Edge(window, Glfw.Constants.GLFW_KEY_C))
        {
            flightCamera.ToggleCockpit();
            if (flightCamera.Cockpit)
                MfdUi.Open = true; // dans le cockpit, les écrans s'allument
        }
        if (Edge(window, Glfw.Constants.GLFW_KEY_V))
            flightCamera.Reset();

        // Modes SAS : 1 stabilité, 2 prograde, 3 rétrograde, 4/5 radial, 6/7 normal.
        if (Edge(window, Glfw.Constants.GLFW_KEY_1)) v.SetSas(SasMode.Stability);
        if (Edge(window, Glfw.Constants.GLFW_KEY_2)) v.SetSas(SasMode.Prograde);
        if (Edge(window, Glfw.Constants.GLFW_KEY_3)) v.SetSas(SasMode.Retrograde);
        if (Edge(window, Glfw.Constants.GLFW_KEY_4)) v.SetSas(SasMode.RadialOut);
        if (Edge(window, Glfw.Constants.GLFW_KEY_5)) v.SetSas(SasMode.RadialIn);
        if (Edge(window, Glfw.Constants.GLFW_KEY_6)) v.SetSas(SasMode.NormalPlus);
        if (Edge(window, Glfw.Constants.GLFW_KEY_7)) v.SetSas(SasMode.NormalMinus);

        _ = mapCamera;
    }

    private static void HandleWarp(GlfwWindow window, Apoapsis.Game.Game game)
    {
        if (Edge(window, Glfw.Constants.GLFW_KEY_COMMA))
            game.System.WarpIndex = Math.Max(game.System.WarpIndex - 1, 0);
        if (Edge(window, Glfw.Constants.GLFW_KEY_PERIOD))
            game.System.WarpIndex = Math.Min(game.System.WarpIndex + 1, SolarSystem.WarpRails.Length - 1);
    }

    private static bool Held(GlfwWindow window, int key) =>
        Glfw.PInvoke.GetKey(window, key) == Glfw.Constants.GLFW_PRESS;

    /// <summary>Front montant d'une touche (une seule action par appui).</summary>
    private static bool Edge(GlfwWindow window, int key)
    {
        var down = Held(window, key);
        var was = Down.Contains(key);
        if (down)
            Down.Add(key);
        else
            Down.Remove(key);
        return down && !was;
    }
}
