using Apoapsis.Core;
using Apoapsis.Render;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// UI de l'application : barre de modes (vol / carte / atelier), HUD de vol,
/// vue carte et tableau de bord technique (F1).
/// </summary>
public static class EditorUi
{
    private static VabEditor? _vab;
    private static bool _showDebug = Environment.GetEnvironmentVariable("APOAPSIS_DEBUG") == "1";
    private static float _smoothedFps;

    public static VabEditor Vab(Apoapsis.Game.Game game) => _vab ??= new VabEditor(game);

    public static void ToggleDebug() => _showDebug = !_showDebug;

    public static void ToggleDsky() => DskyUi.Open = !DskyUi.Open;

    public static void Build(Renderer renderer, Apoapsis.Game.Game game, MapCamera mapCamera, FlightCamera flightCamera)
    {
        BuildTopBar(renderer, game);

        switch (game.View)
        {
            case Apoapsis.Game.ViewMode.Flight:
                FlightUi.Build(game, flightCamera);
                break;

            case Apoapsis.Game.ViewMode.Map:
                BuildMapPanel(game, mapCamera);
                break;

            case Apoapsis.Game.ViewMode.Vab:
                Vab(game).BuildUi(out var launch);
                if (launch)
                {
                    game.Launch(Vab(game).Craft.ToCraft());
                    game.View = Apoapsis.Game.ViewMode.Flight;
                    MenuUi.FlightStarted = true;
                }
                break;
        }

        DskyUi.Build(game);
        MfdUi.Build(game);

        if (_showDebug)
            BuildDebugWindow(renderer, game);
    }

    // ---------------------------------------------------------------- barre

    private static void BuildTopBar(Renderer renderer, Apoapsis.Game.Game game)
    {
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, 8f), ImGuiCond.Always, new float2(0.5f, 0f));
        ImGui.SetNextWindowSize(new float2(0f, 0f), ImGuiCond.Always);
        const ImGuiWindowFlags flags =
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar;

        if (ImGui.Begin("##topbar"u8, flags))
        {
            ModeButton(game, "Vol"u8, Apoapsis.Game.ViewMode.Flight);
            ImGui.SameLine();
            ModeButton(game, "Carte"u8, Apoapsis.Game.ViewMode.Map);
            ImGui.SameLine();
            ModeButton(game, "Atelier"u8, Apoapsis.Game.ViewMode.Vab);
            ImGui.SameLine();
            ModeButton(game, "Menu"u8, Apoapsis.Game.ViewMode.Menu);

            ImGui.SameLine();
            if (game.Apollo is not null)
            {
                if (ImGui.Button("DSKY"u8))
                    DskyUi.Open = !DskyUi.Open;
                ImGui.SameLine();
            }

            ImGui.Text("   "u8);
            ImGui.SameLine();

            if (ImGui.SmallButton("<"u8))
                game.System.WarpIndex = Math.Max(game.System.WarpIndex - 1, 0);
            ImGui.SameLine();
            ImGui.Text($"x{game.System.WarpRate():0}");
            ImGui.SameLine();
            if (ImGui.SmallButton(">"u8))
                game.System.WarpIndex = Math.Min(game.System.WarpIndex + 1, SolarSystem.WarpRails.Length - 1);

            var delta = ImGui.GetIO().DeltaTime;
            if (delta > 0f)
                _smoothedFps += (1f / delta - _smoothedFps) * 0.05f;
            ImGui.SameLine();
            ImGui.Text($"   {_smoothedFps:0} FPS   {SolarSystem.UtcDate(game.System.Ut):HH:mm:ss}");
        }
        ImGui.End();
    }

    private static void ModeButton(Apoapsis.Game.Game game, ImString label, Apoapsis.Game.ViewMode mode)
    {
        var active = game.View == mode;
        if (active)
            ImGui.PushStyleColor(ImGuiCol.Button, new ImColor8(70, 120, 200, 255));

        if (ImGui.Button(label))
            game.View = mode;

        if (active)
            ImGui.PopStyleColor();
    }

    // ------------------------------------------------------------------ carte

    private static void BuildMapPanel(Apoapsis.Game.Game game, MapCamera camera)
    {
        var ut = game.System.Ut;
        var v = game.Vessel;

        ImGui.SetNextWindowSize(new float2(380f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Carte"u8))
        {
            ImGui.Text($"Corps : {v.RefBody.Name}");
            ImGui.Text($"Altitude : {v.Altitude(ut) / 1000.0:0.0} km");
            ImGui.Text($"Vitesse : {v.RelativeVelocity(ut).Length():0} m/s");
            ImGui.Text($"Apoapse : {(v.Apoapsis() - v.RefBody.Radius) / 1000.0:0.0} km");
            ImGui.Text($"Périapse : {(v.Periapsis() - v.RefBody.Radius) / 1000.0:0.0} km");
            ImGui.Text($"Période : {v.Period() / 60.0:0.00} min");

            // Prédictions : plus proche approche de la cible, rencontre de SOI.
            if (game.TargetApproach is { } approach && game.LiveTarget is { } target)
            {
                ImGui.Separator();
                ImGui.TextColored(new float4(1f, 0.35f, 0.86f, 1f), $"Cible : {target.Name}");
                ImGui.Text($"Approche min : {Dist(approach.Distance)} dans {Duration(approach.Ut - ut)}");
                ImGui.Text($"Vitesse relative alors : {approach.RelativeSpeed:0.0} m/s");
            }
            if (game.NextEncounter is { } encounter)
            {
                ImGui.Separator();
                ImGui.TextColored(new float4(1f, 0.9f, 0.25f, 1f), $"Rencontre : {encounter.Body.Name} dans {Duration(encounter.Ut - ut)}");
                ImGui.Text(encounter.PeriapsisAltitude < 0.0
                    ? $"Trajectoire d'impact ({Dist(encounter.PeriapsisAltitude)})"
                    : $"Périapse prévu : {Dist(encounter.PeriapsisAltitude)}");
            }
            if (game.Maneuvers.Current is { } node)
            {
                ImGui.Separator();
                ImGui.TextColored(new float4(0.3f, 0.8f, 1f, 1f), $"Noeud dans {Duration(node.Ut - ut)} : {node.Total:0.0} m/s (MFD MAN pour régler)");
            }

            ImGui.Separator();
            ImGui.TextDisabled("Clic gauche sur l'orbite : poser un noeud de manoeuvre."u8);
            ImGui.Text($"Distance caméra : {camera.Distance / 1000.0:0.###} km");
            ImGui.TextDisabled("Glisser bouton droit : orbite. Molette : zoom."u8);
            if (ImGui.Button("Recentrer (V)"u8))
            {
                camera.Distance = Math.Max(camera.MinDistance, v.TotalHeight * 4.0);
                camera.Reset();
            }

            ImGui.Separator();
            if (ImGui.CollapsingHeader("Corps célestes"u8))
            {
                foreach (var b in game.System.Bodies.Values)
                {
                    var parent = b.Parent?.Name ?? "-";
                    ImGui.Text($"{b.Name,-10} R {b.Radius / 1000.0,7:0} km   SOI {b.Soi / 1e6,8:0.#} Mm   ({parent})");
                }
            }
        }
        ImGui.End();
    }

    private static string Dist(double meters) => Math.Abs(meters) switch
    {
        < 10_000.0 => $"{meters:0} m",
        < 10_000_000.0 => $"{meters / 1000.0:0.0} km",
        _ => $"{meters / 1e6:0.0} Mm",
    };

    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(seconds, 0.0));
        return t.TotalDays >= 1.0 ? $"{(int)t.TotalDays} j {t:hh\\:mm}" : $"{t:hh\\:mm\\:ss}";
    }

    // ------------------------------------------------------------------ debug

    private static void BuildDebugWindow(Renderer renderer, Apoapsis.Game.Game game)
    {
        ImGui.SetNextWindowSize(new float2(420f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Socle BRUTAL (F1)"u8))
        {
            var delta = ImGui.GetIO().DeltaTime;
            ImGui.Text($"GPU : {renderer.GpuName}");
            ImGui.Text($"Swapchain : {renderer.Width} x {renderer.Height}, {renderer.ImageCount} images");
            ImGui.Text($"Frame : {delta * 1000f:0.00} ms   ({_smoothedFps:0.0} FPS)");
            ImGui.Text($"Débris : {game.Debris.Count}");

            ImGui.Separator();
            ImGui.Text($"UT : {game.System.Ut:0} s depuis J2000");
            ImGui.Text($"SAS : {game.Vessel.SasMode}");

            if (game.Terrain is { } terrain)
            {
                ImGui.Separator();
                ImGui.Text($"Terrain voxel : {terrain.Body.Name} ({(game.TerrainVisible ? "affiché" : "masqué")})");
                ImGui.Text($"Relief : {terrain.Field.Source}");
                ImGui.Text($"Tronçons : {terrain.DrawnChunks} dessinés, {terrain.GpuChunks} sur le GPU, {terrain.PendingJobs} en attente");
                ImGui.Text($"LOD : niveau {terrain.DeepestDrawnLevel} / {terrain.MaxLevel}");
                ImGui.Text($"Sommets : {terrain.GpuVertices / 1000} k, indices {terrain.GpuIndices / 1000} k (arène {renderer.TerrainArenaUsage * 100f:0} %)");
                ImGui.Text($"Maillage : {terrain.JobsDone} tâches, {terrain.MeshMilliseconds / Math.Max(terrain.JobsDone, 1):0.0} ms/tâche");
            }

            ImGui.Separator();
            if (ImGui.Button("Quitter"u8))
                renderer.RequestClose();
        }
        ImGui.End();
    }
}
