using Brutal.ImGuiApi;

namespace Apoapsis.Editor;

/// <summary>
/// Mise en page qui suit la taille des fenêtres : un bouton (ou une case) se met à côté du précédent
/// s'il tient encore dans la largeur, sinon il passe à la ligne ; largeurs proportionnelles bornées.
/// </summary>
public static class Flow
{
    /// <summary>
    /// À appeler à la place de <c>ImGui.SameLine()</c> avant un bouton : reste sur la ligne si
    /// <paramref name="label"/> y tient. <paramref name="box"/> : case à cocher ou bouton radio
    /// (le carré s'ajoute au texte).
    /// </summary>
    public static void Next(ImString label, bool box = false)
    {
        var style = ImGui.GetStyle();
        var text = ImGui.CalcTextSize(label, true, -1f).X;
        var width = box ? ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + text : text + style.FramePadding.X * 2f;
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - style.WindowPadding.X;
        if (ImGui.GetItemRectMax().X + style.ItemSpacing.X + width <= right)
            ImGui.SameLine();
    }

    /// <summary>Largeur disponible multipliée par <paramref name="fraction"/>, bornée.</summary>
    public static float Width(float fraction, float min, float max) =>
        Math.Clamp(ImGui.GetContentRegionAvail().X * fraction, min, max);

    /// <summary>Contenu d'une fenêtre avec le texte replié au bord (le texte suit la largeur).</summary>
    public static void Wrapped(Action draw)
    {
        ImGui.PushTextWrapPos(0f);
        try
        {
            draw();
        }
        finally
        {
            ImGui.PopTextWrapPos();
        }
    }
}
