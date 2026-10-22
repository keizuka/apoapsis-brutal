using Apoapsis.Render;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// UI de l'éditeur (phase 1 : tableau de bord du socle — GPU, swapchain, FPS).
/// Les littéraux passés à ImGui sont en UTF-8 (u8) comme demandé par les
/// analyseurs BRUTAL.
/// </summary>
public static class EditorUi
{
    private static bool _showDemoWindow;
    private static float _smoothedFps;

    public static void Build(Renderer renderer)
    {
        BuildDashboard(renderer);

        if (_showDemoWindow)
            ImGui.ShowDemoWindow(ref _showDemoWindow);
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
