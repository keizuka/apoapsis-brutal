using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Procédure STS de retour : désorbitation vers une piste, rentrée guidée (incidence 40°, virages en S), TAEM,
/// alignement, approche à 20°, arrondi, arrêt sur la piste.
/// </summary>
public class ShuttleReturnTests(ITestOutputHelper output)
{
    [Fact]
    public void Sts_Return_Procedure_Lands_On_A_Runway()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("navette"));
        var v = game.Vessel;
        while (v.Parts.Any(p => p.Id is "navette_reservoir" or "navette_srb") && v.CurrentStage > 0)
            game.Stage();
        game.Update(0.02);
        Assert.True(game.Checklist.Start("sts_retour"));
        var run = game.Checklist;
        run.VerifyDelay = 0.0;
        var peakG = 0.0;
        var peakAt = "";
        void RunUntil(Func<bool> done, double seconds)
        {
            for (var t = 0.0; t < seconds && !done() && !v.Crashed; t += 0.02)
            {
                game.Update(0.02);
                if (v.AltitudeM is > 1000.0 and < 130_000.0 && v.ProperAcceleration.Length() / 9.81 > peakG)
                {
                    peakG = v.ProperAcceleration.Length() / 9.81;
                    peakAt = $"{v.AltitudeM / 1000:0} km, {v.AirSpeed:0} m/s, {game.Autopilot.Phase}";
                }
            }
        }
        for (var steps = 0; run.Active is not null && steps < 100; steps++)
        {
            var s = run.Step!;
            var index = run.Index;
            var deck = game.Cockpit!;
            var c = s.Condition ?? "";
            if (s.Switch is { } sw)
            {
                deck.SetSwitchState(sw, s.State);
                ShuttleSwitchActions.Apply(game, deck, sw, s.State);
            }
            else if (s.Button is { } button)
            {
                ShuttleSwitchActions.Apply(game, deck, button, 1);
                run.OnSwitch(button);
            }
            else if (s.Plan is not null)
            {
                game.Update(0.02);
                continue;
            }
            else if (c.StartsWith("ops:"))
                deck.Meds.Cdr.Ops = int.Parse(c[4..]);
            else if (c.StartsWith("executing"))
            {
                game.WarpTo(game.Maneuvers.Current!.Ut - 120.0, "test");
                for (var k = 0; k < 400_000 && game.WarpTarget is not null; k++)
                    game.Update(0.02);
                game.CancelWarp();
                game.Maneuvers.Execute(v);
            }
            else if (c == "nonode")
                RunUntil(() => game.Maneuvers.Nodes.Count == 0, 1500.0);
            else if (c.StartsWith("autopilot:"))
                game.Autopilot.StartShuttleEntry(game);
            else if (c.StartsWith("below:"))
            {
                game.System.WarpIndex = 3;
                for (var k = 0; k < 400_000 && !game.ProcedureCondition(c); k++)
                    game.Update(0.02);
                game.CancelWarp();
            }
            else if (c.Length > 0)
                RunUntil(() => game.ProcedureCondition(c), 4000.0);
            game.Update(0.02);
            for (var k = 0; k < 100 && run.Index == index && run.Active is not null; k++)
                game.Update(0.02);
            output.WriteLine($"{index + 1} {c} : {v.AltitudeM / 1000:0.0} km, {v.AirSpeed:0} m/s, {game.Autopilot.Phase}");
            Assert.False(v.Crashed, $"écrasée à l'étape {index + 1} « {s.Text} »");
            Assert.True(run.Index != index || run.Active is null, $"bloqué à l'étape {index + 1} « {s.Text} » ({c})");
        }
        output.WriteLine($"{peakG:0.0} g au plus fort ({peakAt}) ; {string.Join(" / ", game.FlightLog.TakeLast(4).Select(l => l.Item2))}");
        Assert.Null(run.Active);
        game.Update(0.02);
        output.WriteLine(game.MissionSummary ?? "(pas de récapitulatif)");
        Assert.Contains("mission accomplie", game.MissionSummary);
        Assert.Contains("du seuil de", game.MissionSummary);
        // Inscrite au carnet de vol.
        Assert.Contains(MissionLog.Load(), e => e.Title == "STS : retour et atterrissage" && e.Summary.Contains("du seuil de"));
        Assert.False(v.BayDoorsOpen);
        Assert.InRange(peakG, 1.0, 4.5); // la vraie navette : moins de 3 g ; celle du jeu ≈ 3,8 g (traînée transsonique)
        // Arrêtée sur la piste : entre le seuil et le bout, près de l'axe.
        var runway = game.NearestRunway(v)!.Value;
        var up = v.Position.Normalized();
        var axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
        var from = v.Position - runway.Threshold;
        output.WriteLine($"arrêtée à {from.Dot(axis):0} m du seuil, {from.Dot(axis.Cross(up)):0} m de l'axe, sur {runway.Name}");
        Assert.InRange(from.Dot(axis), -100.0, LaunchComplex.RunwayHalfLength * 2.0 - 250.0);
        Assert.InRange(Math.Abs(from.Dot(axis.Cross(up))), 0.0, 40.0);
    }
}
