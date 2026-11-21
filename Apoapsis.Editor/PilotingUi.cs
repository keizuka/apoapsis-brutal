using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre « Pilotage » : ce qui sert en vol dans une seule page à onglets — Vaisseaux (Tab),
/// Pilote automatique (F6), Contrats (F7), Multijoueur (F4). La barre du haut n'a plus qu'un bouton.
/// </summary>
public static class PilotingUi
{
    public static bool Open;

    public enum Tab { Vessels, Autopilot, Missions, Multiplayer }

    private static Tab? _request;
    private static Tab _current;

    /// <summary>Ouvre la fenêtre sur un onglet ; la même touche la referme si l'onglet est déjà affiché.</summary>
    public static void Toggle(Tab tab)
    {
        if (Open && _current == tab)
            Open = false;
        else
            (Open, _request) = (true, tab);
    }

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(640f, 520f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Pilotage"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        if (ImGui.BeginTabBar("##pilotage"u8))
        {
            foreach (var (tab, label) in new[]
                     {
                         (Tab.Vessels, "Vaisseaux"), (Tab.Autopilot, "Pilote automatique (F6)"), (Tab.Missions, "Contrats (F7)"),
                         (Tab.Multiplayer, "Multijoueur (F4)"),
                     })
            {
                if (!ImGui.BeginTabItem(label, _request == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                    continue;
                _current = tab;
                ImGui.PushTextWrapPos(0f);
                switch (tab)
                {
                    case Tab.Vessels: VesselsUi.Draw(game); break;
                    case Tab.Autopilot: AutopilotUi.Draw(game); break;
                    case Tab.Missions: MissionsUi.Draw(game); break;
                    case Tab.Multiplayer: MultiplayerUi.Draw(game); break;
                }
                ImGui.PopTextWrapPos();
                ImGui.EndTabItem();
            }
            _request = null;
            ImGui.EndTabBar();
        }
        ImGui.End();
    }
}
