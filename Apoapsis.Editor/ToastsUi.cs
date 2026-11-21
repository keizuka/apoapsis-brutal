using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Notifications : chaque message du journal (Game.Log) s'affiche quelques secondes en bulle sous la barre du
/// haut, dans toutes les vues de jeu — vert pour une réussite (construit, posé, relié…), orange pour un problème
/// (refusé, insuffisant, panne…), bleu sinon — et s'efface en fondu. Le journal complet reste dans le menu.
/// </summary>
public static class ToastsUi
{
    private const double Life = 6.0, Fade = 1.5;
    private const int MaxShown = 4;

    private static readonly string[] Good = ["construit", "posé", "posée", "reliée", "relié", "déplacé", "posée :", "révisée", "fondée", "Voie posée", "Ligne"];
    private static readonly string[] Bad = ["impossible", "insuffisant", "Trop loin", "panne", "refus", "écrasé", "plus d'oxygène", "Il faut", "n'a pas", "fermé", "retard"];

    private static float4 Tint(string text) =>
        Bad.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)) ? new float4(1f, 0.65f, 0.35f, 1f)
        : Good.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)) ? new float4(0.55f, 1f, 0.6f, 1f)
        : new float4(0.6f, 0.82f, 1f, 1f);

    public static void Build(Apoapsis.Game.Game game)
    {
        var now = DateTime.Now;
        var recent = game.FlightLog.Where(e => (now - e.At).TotalSeconds < Life).TakeLast(MaxShown).ToList();
        if (recent.Count == 0)
            return;
        var display = ImGui.GetIO().DisplaySize;
        var y = 64f;
        for (var i = 0; i < recent.Count; i++)
        {
            var (at, text) = recent[i];
            var age = (now - at).TotalSeconds;
            var alpha = (float)Math.Clamp((Life - age) / Fade, 0.0, 1.0);
            ImGui.SetNextWindowPos(new float2(display.X * 0.5f, y), ImGuiCond.Always, new float2(0.5f, 0f));
            ImGui.SetNextWindowBgAlpha(0.75f * alpha);
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, alpha);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 8f);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoInputs
                                           | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoSavedSettings;
            if (ImGui.Begin($"##toast{i}", flags))
            {
                ImGui.PushTextWrapPos(display.X * 0.6f);
                ImGui.TextColored(Tint(text), text);
                ImGui.PopTextWrapPos();
                y += ImGui.GetWindowHeight() + 6f;
            }
            ImGui.End();
            ImGui.PopStyleVar(2);
        }
    }
}
