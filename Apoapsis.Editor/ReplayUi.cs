using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>Barre de lecture d'un vol enregistré : pause, vitesse, position dans le temps, caméra de cinéma, sortie.</summary>
public static class ReplayUi
{
    private static readonly double[] Speeds = [0.25, 1.0, 10.0, 100.0, 1000.0];

    public static void Build(Apoapsis.Game.Game game)
    {
        if (game.Replay is not { } replay)
            return;
        var flight = replay.Flight;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y - 16f), ImGuiCond.Always, new float2(0.5f, 1f));
        ImGui.SetNextWindowSize(new float2(Math.Min(720f, display.X - 40f), 0f), ImGuiCond.Always);
        if (ImGui.Begin("##lecture"u8, ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove))
        {
            var start = flight.Frames[0].Ut;
            var elapsed = replay.Time - start;
            Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"LECTURE  {flight.Name}");
            ImGui.SameLine();
            Safe.TextDisabled($"{TimeSpan.FromSeconds(elapsed):h\\:mm\\:ss} / {TimeSpan.FromSeconds(flight.Duration):h\\:mm\\:ss}");

            if (ImGui.Button(replay.Playing ? "Pause"u8 : "Lecture"u8, new float2(80f, 0f)))
            {
                if (!replay.Playing && replay.Time >= flight.Frames[^1].Ut)
                    replay.Time = start;
                replay.Playing = !replay.Playing;
            }
            foreach (var speed in Speeds)
            {
                ImGui.SameLine();
                var label = speed < 1.0 ? $"x{speed:0.##}" : $"x{speed:0}";
                if (ImGui.RadioButton(label, replay.Speed == speed))
                    replay.Speed = speed;
            }
            Flow.Next("Caméra de cinéma"u8);
            var cinema = CinemaCamera.Active;
            if (ImGui.Checkbox("Caméra de cinéma"u8, ref cinema))
                CinemaCamera.Active = cinema;
            Flow.Next("Quitter la lecture"u8);
            if (ImGui.Button("Quitter la lecture"u8))
                game.StopReplay();

            if (game.Replay is not null)
            {
                var t = (float)elapsed;
                ImGui.SetNextItemWidth(-1f);
                if (ImGui.SliderFloat("##temps"u8, ref t, 0f, (float)flight.Duration, ""u8))
                    replay.Time = start + t;
            }
        }
        ImGui.End();
    }
}
