using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Procédure Apollo 11 complète : du pas de tir de Cap Canaveral au posé sur la Lune, avec la vraie physique. Les
/// étapes qui attendent une commande (levier, DSKY, « Fait ») sont validées comme le ferait l'équipage ; celles qui
/// attendent un état du vol doivent se valider d'elles-mêmes quand le vol y arrive.
/// </summary>
public class ApolloMissionTests(ITestOutputHelper output)
{
    [Fact]
    public void Apollo_11_Procedure_Flies_From_The_Pad_To_The_Moon()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("saturn_v"));
        Assert.True(game.Checklist.Start("apollo11"));
        var run = game.Checklist;
        run.VerifyDelay = 0.0; // « vérifié » s'affiche en temps réel : rien à attendre ici
        var steps = 0;
        string last = "";

        void Update(double dt) => game.Update(dt);
        void RunUntil(Func<bool> done, double seconds, double dt = 0.02)
        {
            for (var t = 0.0; t < seconds && !done() && !game.Vessel.Crashed; t += dt)
                Update(dt);
        }
        // Avance le temps vers une date (accéléré du jeu).
        void WarpTo(double ut)
        {
            game.WarpTo(ut, "test");
            for (var k = 0; k < 200_000 && game.System.Ut < ut - 1.0 && game.WarpTarget is not null; k++)
                Update(0.02);
            game.CancelWarp();
        }

        // Joue la procédure jusqu'au bout : ce que fait l'équipage à chaque étape.
        while (run.Active is not null && steps++ < 400)
        {
            var s = run.Step!;
            var v = game.Vessel;
            if (s.Chapter is { } chapter)
                output.WriteLine($"— {chapter} (t = {game.System.Ut - 0:0} s, {v.RefBody.Name}, {v.AltitudeM / 1000:0} km)");
            var index = run.Index;
            // Commande du poste : levier placé ou bouton pressé, avec son effet (CM ou LM selon le poste).
            var deck = game.Cockpit;
            void Apply(string name, int state)
            {
                if (deck!.Part.Id == "apollo_cm")
                    ApolloSwitchActions.Apply(game, deck, name, state);
                else
                    LmSwitchActions.Apply(game, deck, name, state);
            }
            var handled = false;
            if (s.Switch is { } sw && deck is not null && deck.HasSwitch(sw))
            {
                deck.SetSwitchState(sw, s.State);
                Apply(sw, s.State);
                handled = true;
            }
            else if (s.Button is { } button && deck is not null && deck.HasSwitch(button))
            {
                Apply(button, 1);
                run.OnSwitch(button);
                handled = true;
            }
            else if (s.Condition is null)
            {
                run.Next(); // cache ouvert, séquence tapée au DSKY, « Fait »
                continue;
            }
            // Ce que l'équipage fait pour amener l'état attendu.
            var c = s.Condition ?? "";
            if (handled || c.Length == 0)
            {
            }
            else if (c.StartsWith("autopilot:ascent"))
                game.Autopilot.StartAscent(185e3);
            else if (c == "liftoff" || c.StartsWith("absent:saturn") || c.StartsWith("absent:apollo_les") || c.StartsWith("orbit:earth"))
                RunUntil(() => game.ProcedureCondition(c), 900.0);
            else if (c == "uplink" && game.Apollo is null)
            {
                run.Next(); // sans ordinateur émulé, pas de mise à jour du sol
                continue;
            }
            else if (c.StartsWith("nodein"))
                WarpTo(game.Maneuvers.Current!.Ut - 400.0);
            else if (c.StartsWith("executing"))
            {
                WarpTo(game.Maneuvers.Current!.Ut - 300.0);
                game.Maneuvers.Execute(v);
            }
            else if (c.StartsWith("nonode"))
                RunUntil(() => game.Maneuvers.Nodes.Count == 0, 1500.0);
            else if (c.StartsWith("target:"))
                game.SetTarget(game.Debris.Concat(game.Others).First(d => d.Parts.Any(p => p.Id == "apollo_lm_remontee")));
            else if (c == "docked")
            {
                var stack = game.LiveTarget!;
                var probe = v.Parts.First(p => p.Id == "apollo_cm").Module<DockingPortModule>()!;
                v.Merge(probe, stack, stack.Parts.First(p => p.Id == "apollo_drogue").Module<DockingPortModule>()!);
                game.Debris.Remove(stack);
                game.Others.Remove(stack);
            }
            else if (c.StartsWith("docked&absent:saturn_s4b"))
                game.Stage(); // extraction du LM
            else if (c == "soi:moon")
            {
                game.System.WarpIndex = SolarSystem.WarpRails.Length - 1;
                RunUntil(() => game.Vessel.RefBody.Id == "moon", 400_000.0, 0.05);
                game.CancelWarp();
            }
            else if (c.StartsWith("orbit:moon"))
            {
                // Poussée guidée de la LOI : à défaut d'ordinateur émulé, le nœud est exécuté par le jeu.
                if (game.Maneuvers.Current is { } loi)
                {
                    WarpTo(loi.Ut - 300.0);
                    game.Maneuvers.Execute(v);
                    RunUntil(() => game.Maneuvers.Nodes.Count == 0, 1500.0);
                }
            }
            else if (c.StartsWith("cockpit:"))
                game.SitAt(v.Parts.First(p => p.Id == c[8..]));
            else if (c.StartsWith("present:apollo_lm_descente&undocked"))
                game.UndockActive();
            else if (c.StartsWith("below:"))
            {
                game.System.WarpIndex = 3;
                RunUntil(() => game.ProcedureCondition(c), 20_000.0, 0.05);
                game.CancelWarp();
            }
            else if (c.StartsWith("landed:moon"))
            {
                game.Vessel.GearDown = true;
                game.Autopilot.StartLunarLanding(game);
                RunUntil(() => game.Vessel.Landed, 1500.0);
            }
            Update(0.02);
            Update(0.02);
            // L'étape se valide d'elle-même (affichée « vérifiée » un instant).
            for (var k = 0; k < 100 && run.Index == index && run.Active is not null; k++)
                Update(0.02);
            last = $"étape {index + 1} « {s.Text} » ({c})";
            if (c.Length > 0 && game.Vessel.RefBody.Id == "moon")
                output.WriteLine($"  {index + 1} {c} → {ManeuverGuide.Describe(game.Vessel.OsculatingOrbit, game.Vessel.RefBody)}, nœuds {game.Maneuvers.Nodes.Count}");
            Assert.False(game.Vessel.Crashed, $"écrasé à l'{last}");
            var w = game.Vessel;
            Assert.True(run.Index != index || run.Active is null,
                $"bloqué à l'{last} : nœuds {game.Maneuvers.Nodes.Count}, exécution {game.Maneuvers.Executing}, gaz {w.Throttle:0.00}, "
                + $"moteurs [{string.Join(",", w.ActiveEngines.Select(e => $"{e.Part.Id}:{e.CurrentThrust / 1000:0}kN"))}], "
                + $"{ManeuverGuide.Describe(w.OsculatingOrbit, w.RefBody)}, rencontre {Navigation.NextEncounter(game.System, w, game.System.Ut)?.Body.Id}, "
                + $"ergols S-IVB {w.Parts.FirstOrDefault(p => p.Id == "saturn_s4b")?.Module<TankModule>()?.Amount:0}");
        }
        var lm = game.Vessel;
        output.WriteLine($"fin : {lm.Name} posé {lm.Landed} sur {lm.RefBody.Name}, poste {game.Cockpit?.Part.Id}, AGC CM {game.Apollo?.CommandModule}");
        Assert.Null(run.Active);
        Assert.True(lm.Landed);
        Assert.Equal("moon", lm.RefBody.Id);
        Assert.Contains(lm.Parts, p => p.Id == "apollo_lm_descente");
        Assert.DoesNotContain(lm.Parts, p => p.Id == "apollo_cm");
    }
}
