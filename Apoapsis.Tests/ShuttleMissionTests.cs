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
    [Theory]
    [InlineData("sts")]
    [InlineData("sts_iss")]
    [InlineData("sts31")]
    [InlineData("sts41b")]
    public void Sts_Procedure_Flies_From_The_Pad_To_Orbit(string mission)
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("navette"));
        Assert.True(game.Checklist.Start(mission));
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
            var deck = game.Cockpit; // null pendant la sortie sur le MMU
            var handled = false;
            if (s.Switch is { } sw && deck is not null && deck.HasSwitch(sw))
            {
                deck.SetSwitchState(sw, s.State);
                ShuttleSwitchActions.Apply(game, deck, sw, s.State);
                handled = true;
            }
            else if (s.Button is { } button && deck is not null && deck.HasSwitch(button))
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
            else if (s.Condition is null || s.Manual)
            {
                run.Next(); // capot ouvert, « Fait »
                continue;
            }
            var c = s.Condition ?? "";
            var v = game.Vessel;
            if (c.StartsWith("rms:"))
                RunUntil(() => game.ProcedureCondition(c), 600.0); // le bras rejoint sa consigne (4°/s)
            else if (handled || c.Length == 0)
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
            else if (c == "docked")
            {
                Assert.True(game.Autopilot.StartRendezvous(game));
                for (var t = 0.0; t < 6000.0 && !game.Vessel.Ports.Any(p => p.DockedTo is not null) && !game.Vessel.Crashed; t += 0.02)
                    game.Update(0.02);
            }
            else if (c == "undocked")
                game.UndockActive();
            else if (c == "eva")
            {
                Assert.True(game.StartEva());
                Assert.True(game.Vessel.Mmu);
            }
            else if (c.StartsWith("loin:") || c == "aboard")
            {
                // Vol au MMU : translation vers la consigne (s'éloigner, puis revenir au sas).
                var ship = game.Target!;
                var away = c != "aboard";
                for (var t = 0.0; t < 900.0 && !(away ? game.ProcedureCondition(c) : game.BoardableShip() is not null); t += 0.05)
                {
                    var eva = game.Vessel;
                    var offset = ship.Position - eva.Position;
                    var wanted = (away ? -offset.Normalized() : offset.Normalized()) * Math.Min(1.0, 0.1 + offset.Length() * (away ? 1.0 : 0.05));
                    var local = eva.Attitude.RotateInverse(wanted - (eva.Velocity - ship.Velocity)) * 3.0;
                    eva.Translate = local.Length() > 1.0 ? local.Normalized() : local;
                    game.Update(0.05);
                }
                game.Vessel.Translate = DVec3.Zero;
                if (!away)
                    Assert.True(game.Board(), "trop loin du sas pour rentrer");
            }
            else if (c == "soute_ouverte")
                RunUntil(() => game.ProcedureCondition(c), 200.0);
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
        if (mission == "sts31")
        {
            // Hubble libre, sorti de la soute, qui s'éloigne.
            var hubble = game.Others.Single(o => o.Parts.Any(p => p.Id == "hubble"));
            RunUntil(() => false, 60.0);
            output.WriteLine($"Hubble à {(hubble.Position - orbiter.Position).Length():0.0} m de l'orbiteur");
            Assert.InRange((hubble.Position - orbiter.Position).Length(), 8.0, 200.0);
            Assert.Null(game.BayCargo);
        }
        else if (mission is "sts" or "sts41b")
            Assert.True(orbiter.BayDoorsOpen);
        else
            Assert.Contains(orbiter.Parts, p => p.Id == "docking_port");
    }
}
