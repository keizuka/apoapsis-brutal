using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Fenêtre Colonie : triches du bac à sable et finances de la carrière (charges, prêts, but).</summary>
public static partial class ColonyUi
{
    /// <summary>Cases des triches du bac à sable (menu Jouer et fenêtre Colonie).</summary>
    public static void Cheats(Apoapsis.Game.Game game, string indent)
    {
        var free = game.FreeColonies;
        if (ImGui.Checkbox($"{indent}Triche : colonies sans coût", ref free))
            game.FreeColonies = free;
        var resources = game.CheatResources;
        if (ImGui.Checkbox($"{indent}Triche : réserves des colonies toujours pleines", ref resources))
            game.CheatResources = resources;
        var breakdowns = game.CheatNoBreakdowns;
        if (ImGui.Checkbox($"{indent}Triche : aucune panne ni micrométéorite", ref breakdowns))
            game.CheatNoBreakdowns = breakdowns;
        var events = game.CheatNoEvents;
        if (ImGui.Checkbox($"{indent}Triche : ni éruption solaire ni tempête", ref events))
            game.CheatNoEvents = events;
        var warp = game.CheatWarp;
        if (ImGui.Checkbox($"{indent}Triche : accéléré du temps partout (atmosphère comprise)", ref warp))
            game.CheatWarp = warp;
    }

    /// <summary>Carrière : charges du jour, dette et prêts, avancement vers la colonie autonome.</summary>
    private static void Finances(Apoapsis.Game.Game game)
    {
        var (wages, upkeep, interest) = game.DailyCharges();
        ImGui.Text($"Crédits : {game.Missions.Funds:N0}   difficulté {Apoapsis.Game.Game.DifficultyNames[(int)game.Difficulty].ToLowerInvariant()}");
        ImGui.TextDisabled($"Par jour : salaires {wages:N0}, entretien des gares et dépôts {upkeep:N0}, intérêts {interest:N0}");
        if (game.Missions.Funds < 0.0)
            ImGui.TextColored(new float4(1f, 0.45f, 0.35f, 1f), "Crédits négatifs : le moral des colons baisse chaque jour."u8);
        ImGui.Text($"Dette : {game.Debt:N0} (plafond {Apoapsis.Game.Game.MaxDebt:N0})");
        if (ImGui.SmallButton($"Emprunter {Apoapsis.Game.Game.LoanStep:N0}"))
            _status = game.Borrow();
        Flow.Next("Rembourser"u8);
        if (ImGui.SmallButton("Rembourser"u8))
            _status = game.Repay();
        var (progress, detail) = game.GoalProgress();
        ImGui.Text($"But : colonie autonome de {Apoapsis.Game.Game.GoalColonists} colons");
        ImGui.ProgressBar((float)progress, new float2(-1f, 0f), $"{progress * 100.0:0} %");
        ImGui.TextDisabled(detail);
        if (!double.IsNaN(game.GoalReached))
            ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), "But atteint : la colonie vit seule !"u8);
    }
}
