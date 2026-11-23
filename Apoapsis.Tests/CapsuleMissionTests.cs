using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Missions guidées de Mercury (Friendship 7) et de Gemini 12, jouées de bout en bout comme le ferait l'équipage.</summary>
public class CapsuleMissionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("ma6", "mercury_atlas", 160)]
    [InlineData("gt12", "gemini_titan", 200)]
    [InlineData("vostok1", "vostok", 200)]
    public void Capsule_Mission_Flies_To_Recovery(string mission, string craft, int orbitKm)
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find(mission == "vostok1" ? "baikonour" : "canaveral") };
        Assert.True(game.Launch(craft));
        Assert.True(game.Checklist.Start(mission));
        var run = game.Checklist;
        run.VerifyDelay = 0.0;
        void Apply(CockpitInterior deck, string name, int state)
        {
            if (mission == "ma6")
                MercurySwitchActions.Apply(game, deck, name, state);
            else
                GeminiSwitchActions.Apply(game, deck, name, state);
        }
        void RunUntil(Func<bool> done, double seconds)
        {
            for (var t = 0.0; t < seconds && !done() && !game.Vessel.Crashed; t += 0.02)
                game.Update(0.02);
        }
        for (var steps = 0; run.Active is not null && steps < 100; steps++)
        {
            var s = run.Step!;
            var index = run.Index;
            var deck = game.Cockpit!; // Vostok : pas de poste (vol automatique), aucune commande à manœuvrer
            var c = s.Condition ?? "";
            var v = game.Vessel;
            if (s.Plan is not null)
            {
                game.Update(0.02);
                continue;
            }
            // Commande à manœuvrer au bon moment : d'abord l'état attendu quand il ne dépend pas d'elle (altitude).
            if (s.Button is not null && c.StartsWith("below:"))
                RunUntil(() => game.ProcedureCondition(c), 4000.0);
            if (s.Switch is { } sw)
            {
                deck.SetSwitchState(sw, s.State);
                Apply(deck, sw, s.State);
            }
            else if (s.Button is { } button)
            {
                Apply(deck, button, 1);
                run.OnSwitch(button);
                if (button.EndsWith("FIRE_RETRO"))
                    RunUntil(() => game.ProcedureCondition(c), 120.0);
            }
            else if (s.Manual || s.Condition is null)
            {
                run.Next();
                continue;
            }
            else if (c.StartsWith("executing"))
            {
                game.WarpTo(game.Maneuvers.Current!.Ut - 120.0, "test");
                for (var k = 0; k < 400_000 && game.WarpTarget is not null; k++)
                    game.Update(0.02);
                game.CancelWarp();
                game.Maneuvers.Execute(game.Vessel);
            }
            else if (c == "nonode")
                RunUntil(() => game.Maneuvers.Nodes.Count == 0, 1500.0);
            // Vostok : les séparations et la rétrofusée se font à l'étage suivant (Espace) ; le SAS tient le rétrograde.
            else if (mission == "vostok1" && c is "absent:vostok_bloc_e" or "absent:vostok_equipement")
                game.Stage();
            else if (mission == "vostok1" && c == "sas:retrograde")
                game.Vessel.SetSas(SasMode.Retrograde);
            else if (mission == "vostok1" && c.StartsWith("perigee:"))
            {
                game.Stage();
                game.Vessel.Throttle = 1.0;
                RunUntil(() => game.ProcedureCondition(c), 120.0);
                RunUntil(() => game.Vessel.AvailableThrust() <= 0.0, 120.0);
                game.Vessel.Throttle = 0.0;
            }
            else if (c.StartsWith("autopilot:ascent"))
                game.Autopilot.StartAscent(orbitKm * 1000.0);
            else if (c == "docked")
            {
                Assert.True(game.Autopilot.StartRendezvous(game));
                RunUntil(() => game.Vessel.Ports.Any(p => p.DockedTo is not null), 6000.0);
            }
            else if (c == "recovered")
                Assert.True(game.Recover(), game.RecoveryRefusal(game.Vessel));
            else if (c.StartsWith("elapsed:"))
            {
                Assert.True(game.WarpToStep());
                for (var k = 0; k < 400_000 && game.WarpTarget is not null; k++)
                    game.Update(0.02);
                game.CancelWarp();
            }
            else if (c.Length > 0)
                RunUntil(() => game.ProcedureCondition(c), 4000.0);
            game.Update(0.02);
            for (var k = 0; k < 100 && run.Index == index && run.Active is not null; k++)
                game.Update(0.02);
            var w = game.Vessel;
            output.WriteLine($"{index + 1} {c} : {ManeuverGuide.Describe(w.OsculatingOrbit, w.RefBody)}, {w.AltitudeM / 1000:0.0} km, pièces {w.Parts.Count}");
            Assert.False(w.Crashed, $"écrasé à l'étape {index + 1} « {s.Text} »");
            Assert.True(run.Index != index || run.Active is null, $"bloqué à l'étape {index + 1} « {s.Text} » ({c})");
        }
        game.Update(0.02);
        output.WriteLine(game.MissionSummary ?? "(pas de récapitulatif)");
        Assert.Null(run.Active);
        Assert.Contains("mission accomplie", game.MissionSummary);
    }
}
