using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Statistiques des colonies : débits de production et de consommation (kg/h) par ressource,
/// courbes des stocks relevés toutes les heures (7 jours), bilan des trains.
/// </summary>
public static class StatsUi
{
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_STATS") == "1";
    private static string _colony = "";
    private static string _resource = Resources.Materials;

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(520f, 560f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Statistiques des colonies"u8, ref Open))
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
        var colonies = game.Colonies.ToList();
        if (colonies.Count == 0)
        {
            ImGui.TextDisabled("Aucune colonie fondée (fenêtre Colonie, F3 : « Fonder »)."u8);
            return;
        }
        var colony = colonies.FirstOrDefault(c => c.Id == _colony) ?? colonies[0];
        _colony = colony.Id;
        foreach (var c in colonies)
        {
            if (ImGui.RadioButton($"{c.Name}##col{c.Id}", c == colony))
                _colony = c.Id;
            ImGui.SameLine();
        }
        ImGui.NewLine();

        // Débits et stocks actuels.
        ImGui.Separator();
        ImGui.Text("Ressource          stock        débit"u8);
        var rates = game.Rates(colony);
        var group = game.NetworkOf(colony, LinkKind.Pipe);
        foreach (var r in Resources.All)
        {
            var have = ColonyEconomy.Available(group, r);
            var rate = rates.GetValueOrDefault(r);
            if (have < 0.5 && Math.Abs(rate) < 0.01 && ColonyEconomy.Space(group, r) < 0.5)
                continue;
            if (ImGui.RadioButton($"##courbe{r}", _resource == r))
                _resource = r;
            ImGui.SameLine();
            var color = rate > 0.01 ? new float4(0.5f, 1f, 0.6f, 1f) : rate < -0.01 ? new float4(1f, 0.6f, 0.45f, 1f) : new float4(0.7f, 0.7f, 0.7f, 1f);
            ImGui.Text($"{Resources.Label(r),-18} {Mass(have),9}");
            ImGui.SameLine();
            ImGui.TextColored(color, $"{(rate >= 0 ? "+" : "")}{rate:0.##} kg/h");
        }

        // Courbe du stock choisi.
        ImGui.Separator();
        var samples = game.Stats.GetValueOrDefault(colony.Id) ?? [];
        ImGui.Text($"{Resources.Label(_resource)} : {samples.Count} relevés horaires");
        var origin = ImGui.GetCursorScreenPos();
        var size = new float2(Math.Max(ImGui.GetContentRegionAvail().X, 200f), 140f);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(origin, origin + size, new ImColor8(14, 18, 24, 255), 4f);
        if (samples.Count >= 2)
        {
            var values = samples.Select(x => x.Stocks.GetValueOrDefault(_resource)).ToList();
            var max = Math.Max(values.Max(), 1.0);
            for (var k = 1; k < values.Count; k++)
            {
                float2 P(int i) => origin + new float2(size.X * i / (values.Count - 1), size.Y - 8f - (float)(values[i] / max) * (size.Y - 16f));
                dl.AddLine(P(k - 1), P(k), new ImColor8(120, 200, 255, 255), 2f);
            }
            dl.AddText(origin + new float2(6f, 4f), new ImColor8(200, 200, 200, 255), Mass(max));
            dl.AddText(origin + new float2(6f, size.Y - 18f), new ImColor8(160, 160, 160, 255), $"il y a {(samples[^1].Ut - samples[0].Ut) / 3600.0:0} h");
        }
        else
            dl.AddText(origin + new float2(8f, 8f), new ImColor8(160, 160, 160, 255), "Relevé toutes les heures de jeu : patiente ou accélère le temps."u8);
        ImGui.Dummy(size);

        // Trains.
        if (game.Trains.Count > 0)
        {
            ImGui.Separator();
            ImGui.Text("Trains"u8);
            foreach (var (id, t) in game.Trains)
                if (game.VesselById(id) is { } v)
                    ImGui.Text($"{v.Name,-18} {t.Trips,4} arrêts  {Mass(t.Moved),9} transportés   {t.State}");
        }
    }

    private static string Mass(double kg) => kg >= 1000.0 ? $"{kg / 1000.0:0.0} t" : $"{kg:0} kg";
}
