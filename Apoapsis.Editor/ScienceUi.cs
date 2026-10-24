using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Fenêtre de science (F8) : instruments, mesures à bord, transmission.</summary>
public static class ScienceUi
{
    public static bool Open;
    private static string _status = "";

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        var v = game.Vessel;
        ImGui.SetNextWindowSize(new float2(420f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Science (F8)"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        var situation = game.Situation;
        ImGui.Text($"{v.RefBody.Name}, {Science.SituationLabel(situation)}    total {game.Missions.Science:0.#} pts");
        ImGui.Separator();
        var instruments = v.Parts.Select(p => p.Module<ScienceModule>()).OfType<ScienceModule>().ToList();
        if (instruments.Count == 0)
            ImGui.TextDisabled("Aucun instrument à bord (catégorie Science du VAB)."u8);
        foreach (var (inst, i) in instruments.Select((x, i) => (x, i)))
        {
            var works = Science.Works(inst.Instrument, v.RefBody, situation);
            var id = Science.Id(inst.Instrument, v.RefBody, situation);
            var done = v.ScienceData.Contains(id) || game.Missions.ScienceDone.Contains(id);
            ImGui.Text($"{Science.Label(inst.Instrument),-14}");
            ImGui.SameLine(150f);
            if (!works)
                ImGui.TextDisabled("rien à mesurer ici"u8);
            else if (done)
                ImGui.TextDisabled("déjà mesuré"u8);
            else if (ImGui.Button($"Mesurer ({Science.Value(inst.Instrument, v.RefBody, situation):0.#} pts)##{i}"))
                _status = game.Measure(inst);
        }
        ImGui.Separator();
        ImGui.Text($"Données à bord : {v.ScienceData.Count}");
        foreach (var d in v.ScienceData)
            ImGui.TextDisabled($"  {d}  ({Science.ValueOf(d, game.System.GetBody):0.#} pts)");
        if (game.CanTransmit)
        {
            if (ImGui.Button("Transmettre par le réseau"u8))
                _status = $"{game.Transmit():0.#} points reçus au sol";
        }
        else if (v.ScienceData.Count > 0)
            ImGui.TextDisabled("Transmission : il faut une liaison (signal) et du courant ; sinon ramener le vaisseau."u8);
        if (_status.Length > 0)
            ImGui.TextColored(new float4(0.6f, 0.9f, 1f, 1f), _status);
        ImGui.End();
    }
}
