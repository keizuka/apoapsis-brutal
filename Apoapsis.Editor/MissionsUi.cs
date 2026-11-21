using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Fenêtre des contrats (F7) : proposés, remplis, crédits.</summary>
public static class MissionsUi
{
    public static bool Open;

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(440f, 420f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Contrats (F7)"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        Flow.Wrapped(() => Draw(game));
        ImGui.End();
    }

    /// <summary>Contenu de la fenêtre (aussi un onglet de la fenêtre Vol).</summary>
    internal static void Draw(Apoapsis.Game.Game game)
    {
        var missions = game.Missions;
        ImGui.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"Crédits : {missions.Funds:N0}   ({missions.Done.Count} / {Missions.All.Length} contrats)");
        {
            if (game.CanRecover)
            {
                var value = (game.Career ? game.RecoveryValue(game.Vessel) : 0.0)
                            + game.Vessel.Samples.Where(s => !game.Missions.Samples.Contains(s)).Sum(Apoapsis.Game.Game.SampleValue);
                if (ImGui.Button($"Récupérer {game.Vessel.Name} (+{value:N0} cr.)"))
                {
                    var before = game.Vessel;
                    game.Recover();
                    if (game.Vessel == before)
                    {
                        MenuUi.FlightStarted = false;
                        game.View = ViewMode.Menu;
                    }
                }
            }
            else
                ImGui.TextDisabled("Récupération (crédits, échantillons) : vaisseau posé sur Terre."u8);
        }
        ImGui.Separator();
        ImGui.TextWrapped("Proposés"u8);
        foreach (var c in missions.Offered)
        {
            ImGui.Bullet();
            ImGui.TextWrapped($"{c.Title}  -  {c.Reward:N0} cr.");
            ImGui.Indent();
            ImGui.TextDisabled(c.Description);
            ImGui.Unindent();
        }
        ImGui.Separator();
        ImGui.TextWrapped("Remplis"u8);
        foreach (var c in Missions.All.Where(c => missions.Done.Contains(c.Id)))
            ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"  {c.Title}");
    }
}
