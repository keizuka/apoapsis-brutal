using Apoapsis.Render;

namespace Apoapsis.Editor;

/// <summary>
/// Point d'entrée de l'éditeur. Étape 1 : valider la chaîne officielle
/// Glfw → Vulkan → shaderc → ImGui avant d'attaquer le jeu.
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        using var renderer = new Renderer("Apoapsis", 1280, 720);

        while (!renderer.WindowShouldClose)
        {
            renderer.PollEvents();
            renderer.BeginUiFrame();
            EditorUi.Build(renderer);
            renderer.RenderFrame();
        }
    }
}
