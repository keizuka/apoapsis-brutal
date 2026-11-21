using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre « Vaisseaux » : tout ce qui existe dans la partie (vaisseau actif, vaisseaux en orbite, posés,
/// en vol, trains, colonies), groupé par astre, avec l'état, l'altitude et la distance ; prendre les
/// commandes, viser, récupérer un vaisseau revenu sur Terre.
/// </summary>
public static class VesselsUi
{
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_LISTE") == "1";

    private static string _status = "";
    private static bool _debris;

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(640f, 420f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Vaisseaux"u8, ref Open))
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
        ImGui.Checkbox("Montrer les débris"u8, ref _debris);
        ImGui.SameLine();
        ImGui.TextDisabled("Tab / Maj+Tab : vaisseau suivant / précédent."u8);
        var all = new[] { game.Vessel }.Concat(game.Others).Concat(_debris ? game.Debris : [])
            .Where(v => !(v.IsDebris && !_debris)).ToList();
        var active = game.Vessel;
        foreach (var body in all.GroupBy(v => v.RefBody).OrderBy(g => g.Key == active.RefBody ? 0 : 1).ThenBy(g => g.Key.Name))
        {
            if (!ImGui.CollapsingHeader($"{body.Key.Name} ({body.Count()})##astre{body.Key.Id}", ImGuiTreeNodeFlags.DefaultOpen))
                continue;
            if (!ImGui.BeginTable($"##liste{body.Key.Id}", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                continue;
            ImGui.TableSetupColumn("Vaisseau"u8);
            ImGui.TableSetupColumn("État"u8);
            ImGui.TableSetupColumn("Altitude"u8);
            ImGui.TableSetupColumn("Distance"u8);
            ImGui.TableSetupColumn(""u8);
            ImGui.TableHeadersRow();
            foreach (var v in body.OrderBy(v => v == active ? 0 : 1).ThenBy(v => v.Name))
            {
                var (state, altitude) = game.Status(v);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (v == active)
                    ImGui.TextColored(new float4(0.95f, 0.8f, 0.45f, 1f), $"{v.Name} (aux commandes)");
                else
                    ImGui.TextWrapped(v.Name);
                ImGui.TableNextColumn();
                ImGui.TextWrapped(state);
                ImGui.TableNextColumn();
                ImGui.TextWrapped(v.Landed || state == "sur la voie" ? "au sol" : Distance(altitude));
                ImGui.TableNextColumn();
                ImGui.TextWrapped(v == active || v.RefBody != active.RefBody ? "" : Distance((v.Position - active.Position).Length()));
                ImGui.TableNextColumn();
                if (v != active && game.Controllable.Contains(v) && ImGui.SmallButton($"Commandes##cmd{v.Id}"))
                    game.SwitchTo(v);
                if (v != active)
                {
                    Flow.Next(game.Target == v ? $"Cible ×##cible{v.Id}" : $"Cible##cible{v.Id}");
                    if (ImGui.SmallButton(game.Target == v ? $"Cible ×##cible{v.Id}" : $"Cible##cible{v.Id}"))
                        game.SetTarget(game.Target == v ? null : v);
                }
                if (game.RecoveryRefusal(v).Length == 0)
                {
                    ImGui.SameLine();
                    var value = game.Career ? $" (+{game.RecoveryValue(v):N0} cr)" : "";
                    if (ImGui.SmallButton($"Récupérer{value}##recup{v.Id}"))
                    {
                        var wasActive = v == active;
                        _status = game.Recover(v);
                        if (_status.Length == 0 && wasActive && game.Vessel == v)
                        {
                            // Plus rien en vol : retour à l'atelier pour le prochain lancement.
                            game.View = Apoapsis.Game.ViewMode.Vab;
                        }
                    }
                }
            }
            ImGui.EndTable();
        }
        if (_status.Length > 0)
            ImGui.TextColored(new float4(1f, 0.8f, 0.45f, 1f), _status);
    }

    private static string Distance(double m) =>
        Math.Abs(m) >= 1_000_000.0 ? $"{m / 1000.0:N0} km" : Math.Abs(m) >= 1000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";
}
