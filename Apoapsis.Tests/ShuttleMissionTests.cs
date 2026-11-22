using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Procédure STS complète : du pas de tir 39A à l'orbite, soute ouverte, avec la vraie physique. Les commandes du poste
/// sont manœuvrées comme le ferait le commandant ; les claviers DPS sont simulés (mode majeur posé directement).
/// </summary>
public class ShuttleMissionTests(ITestOutputHelper output)
{
    [Fact]
    public void Sts_Procedure_Flies_From_The_Pad_To_Orbit()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("navette"));
        Assert.True(game.Checklist.Start("sts"));
        var run = game.Checklist;
        run.VerifyDelay = 0.0;
        var steps = 0;

        void RunUntil(Func<bool> done, double seconds, double dt = 0.02)
        {
            for (var t = 0.0; t < seconds && !done() && !game.Vessel.Crashed; t += dt)
                game.Update(dt);
        }
        void WarpTo(double ut)
        {
            game.WarpTo(ut, "test");
            for (var k = 0; k < 200_000 && game.System.Ut < ut - 1.0 && game.WarpTarget is not null; k++)
                game.Update(0.02);
            game.CancelWarp();
        }

        while (run.Active is not null && steps++ < 200)
        {
            var s = run.Step!;
            var index = run.Index;
            if (s.Chapter is { } chapter)
                output.WriteLine($"— {chapter} (t = {game.System.Ut:0} s, {game.Vessel.AltitudeM / 1000:0} km)");
            var deck = game.Cockpit;
            Assert.NotNull(deck);
            var handled = false;
            if (s.Switch is { } sw && deck!.HasSwitch(sw))
            {
                deck.SetSwitchState(sw, s.State);
                ShuttleSwitchActions.Apply(game, deck, sw, s.State);
                handled = true;
            }
            else if (s.Button is { } button && deck!.HasSwitch(button))
            {
                ShuttleSwitchActions.Apply(game, deck, button, 1);
                run.OnSwitch(button);
                handled = true;
            }
            else if (s.Plan is not null)
            {
                game.Update(0.02); // calcul de la manœuvre par le jeu
                continue;
            }
            else if (s.Condition is null)
            {
                run.Next(); // capot ouvert, « Fait »
                continue;
            }
            var c = s.Condition ?? "";
            var v = game.Vessel;
            if (handled || c.Length == 0)
            {
            }
            else if (c.StartsWith("ops:"))
                deck!.Meds.Cdr.Ops = int.Parse(c[4..]); // OPS nnn PRO tapé au clavier C2
            else if (c.StartsWith("autopilot:ascent"))
                game.Autopilot.StartAscent(200e3);
            else if (c == "liftoff" || c.StartsWith("absent:navette_srb") || c.StartsWith("autopilot:off") || c.StartsWith("orbit:"))
                RunUntil(() => game.ProcedureCondition(c), 1500.0);
            else if (c.StartsWith("executing"))
            {
                WarpTo(game.Maneuvers.Current!.Ut - 120.0);
                game.Maneuvers.Execute(v);
            }
            else if (c.StartsWith("nonode"))
                RunUntil(() => game.Maneuvers.Nodes.Count == 0, 1500.0);
            game.Update(0.02);
            for (var k = 0; k < 100 && run.Index == index && run.Active is not null; k++)
                game.Update(0.02);
            var w = game.Vessel;
            if (c.Length > 0)
                output.WriteLine($"  {index + 1} {c} → {ManeuverGuide.Describe(w.OsculatingOrbit, w.RefBody)}, pièces {w.Parts.Count}, masse {w.Mass / 1000:0.0} t");
            Assert.False(w.Crashed, $"écrasé à l'étape {index + 1} « {s.Text} »");
            Assert.True(run.Index != index || run.Active is null,
                $"bloqué à l'étape {index + 1} « {s.Text} » ({c}) : {ManeuverGuide.Describe(w.OsculatingOrbit, w.RefBody)}, pilote {game.Autopilot.Mode} {game.Autopilot.Phase}, "
                + $"moteurs [{string.Join(",", w.ActiveEngines.Select(e => $"{e.Part.Id}:{e.CurrentThrust / 1000:0}kN"))}], nœuds {game.Maneuvers.Nodes.Count}");
        }
        var orbiter = game.Vessel;
        output.WriteLine($"fin : {ManeuverGuide.Describe(orbiter.OsculatingOrbit, orbiter.RefBody)}, soute {orbiter.BayDoors:0.00}");
        Assert.Null(run.Active);
        Assert.True(orbiter.OsculatingOrbit.Periapsis() - orbiter.RefBody.Radius > 150e3);
        Assert.DoesNotContain(orbiter.Parts, p => p.Id is "navette_reservoir" or "navette_srb");
        Assert.True(orbiter.BayDoorsOpen);
    }
}
