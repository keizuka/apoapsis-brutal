using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Recherche des colonies (carrière) : technologies achetées avec les points de science.</summary>
public static class ResearchUi
{
    public static bool Open;
    private static string _status = "";

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(520f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Recherche"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        Flow.Wrapped(() => Draw(game));
        ImGui.End();
    }

    /// <summary>Contenu de la fenêtre (aussi un onglet de la fenêtre Surface).</summary>
    internal static void Draw(Apoapsis.Game.Game game)
    {
        if (!game.Career)
            ImGui.TextDisabled("Bac à sable : tout est déjà disponible. La recherche compte en carrière."u8);
        ImGui.Text($"Points de science : {game.Missions.Science:0}");
        ImGui.Separator();
        foreach (var tech in Apoapsis.Game.Game.Techs)
        {
            var done = game.Researched(tech.Id);
            if (done)
                ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"{tech.Name} : acquise");
            else
            {
                ImGui.Text($"{tech.Name} ({tech.Cost:0} points)");
                Flow.Next($"Rechercher##{tech.Id}");
                if (ImGui.SmallButton($"Rechercher##{tech.Id}"))
                    _status = game.Buy(tech);
            }
            ImGui.TextDisabled($"   {tech.Description}");
        }
        if (_status.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(_status);
        }
    }
}
