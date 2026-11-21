using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Commerce : bourse spatiale (vendre, acheter) pour la colonie choisie, contrats d'approvisionnement.</summary>
public static class TradeUi
{
    public static bool Open;
    private static string _colony = "";
    private static string _status = "";

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(560f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Commerce"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        var colonies = game.Colonies.ToList();
        if (colonies.Count == 0)
        {
            ImGui.TextDisabled("Il faut une colonie fondée."u8);
            ImGui.End();
            return;
        }
        var colony = colonies.FirstOrDefault(c => c.Id == _colony) ?? colonies[0];
        _colony = colony.Id;
        foreach (var c in colonies)
        {
            if (ImGui.RadioButton($"{c.Name}##marche{c.Id}", c == colony))
                _colony = c.Id;
            ImGui.SameLine();
        }
        ImGui.NewLine();
        ImGui.TextWrapped($"Crédits : {game.Missions.Funds:N0}");
        ImGui.Separator();
        ImGui.TextWrapped("Ressource            stock     cours (vente)   achat livré"u8);
        var group = game.NetworkOf(colony, LinkKind.Pipe);
        foreach (var r in Resources.All)
        {
            var have = ColonyEconomy.Available(group, r);
            ImGui.TextWrapped($"{Resources.Label(r),-18} {have / 1000.0,7:0.0} t   {game.Price(r) * (1.0 - Apoapsis.Game.Game.SaleFreight),8:0.##} /kg   {Apoapsis.Game.Game.BuyPrice(r),8:0.##} /kg");
            Flow.Next($"Vendre 1 t##v1{r}");
            if (ImGui.SmallButton($"Vendre 1 t##v1{r}"))
                _status = game.Sell(colony, r, 1000.0);
            Flow.Next($"10 t##v10{r}");
            if (ImGui.SmallButton($"10 t##v10{r}"))
                _status = game.Sell(colony, r, 10_000.0);
            Flow.Next($"Acheter 1 t##a1{r}");
            if (ImGui.SmallButton($"Acheter 1 t##a1{r}"))
                _status = game.Buy(colony, r, 1000.0);
        }

        ImGui.Separator();
        ImGui.TextWrapped("Contrats d'approvisionnement entre colonies"u8);
        var any = false;
        foreach (var c in game.SupplyContracts.Where(c => c.Outcome.Length == 0))
        {
            any = true;
            var to = game.VesselById(c.Colony)?.Name ?? "?";
            var days = (c.Deadline - game.System.Ut) / 86400.0;
            ImGui.TextWrapped($"{c.Amount / 1000.0:0} t de {Resources.Label(c.Resource).ToLowerInvariant()} pour {to} : {c.Reward:N0} crédits, {days:0.0} j");
            ImGui.SameLine();
            if (!c.Accepted)
            {
                if (ImGui.SmallButton($"Accepter##{c.Id}"))
                    c.Accepted = true;
            }
            else
                ImGui.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"{c.Delivered / c.Amount * 100.0:0} % livré");
        }
        if (!any)
            ImGui.TextDisabled("Aucun : il faut deux colonies fondées ; les offres arrivent toutes les 12 h."u8);
        if (_status.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(_status);
        }
        ImGui.End();
    }
}
