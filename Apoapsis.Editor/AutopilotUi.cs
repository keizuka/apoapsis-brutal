using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Fenêtre du pilote automatique (F6) : ascension vers une orbite, atterrissage.</summary>
public static class AutopilotUi
{
    public static bool Open;

    private static int _altitudeKm = 200;

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        var pilot = game.Autopilot;
        ImGui.SetNextWindowSize(new float2(320f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Pilote automatique (F6)"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        if (pilot.Mode == AutopilotMode.Off)
        {
            ImGui.SetNextItemWidth(120f);
            ImGui.InputInt("Orbite (km)"u8, ref _altitudeKm);
            _altitudeKm = Math.Clamp(_altitudeKm, 10, 100_000);
            if (ImGui.Button("Mise en orbite"u8))
                pilot.StartAscent(_altitudeKm * 1000.0);
            ImGui.SameLine();
            if (ImGui.Button("Atterrissage"u8))
                pilot.StartLanding();
            if (game.Vessel.RefBody.Atmosphere is null && !game.Vessel.Landed && ImGui.Button("Alunissage guidé Apollo (P63 / P64 / P66)"u8))
                pilot.StartLunarLanding(game);
            if (game.Target is { } target && ImGui.Button($"Rendez-vous et amarrage avec {target.Name}"))
                pilot.StartRendezvous(game);
        }
        else
        {
            var what = pilot.Mode switch
            {
                AutopilotMode.Ascent => $"Mise en orbite {pilot.TargetAltitude / 1000:0} km",
                AutopilotMode.LunarLanding => "Alunissage guidé",
                AutopilotMode.Rendezvous or AutopilotMode.Docking => $"Rendez-vous avec {game.Target?.Name}",
                _ => "Atterrissage",
            };
            ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), what);
            ImGui.Text($"Phase : {pilot.Phase}");
            if (ImGui.Button("Désengager"u8))
                pilot.Stop(game.Vessel);
        }
        ImGui.End();
    }
}
