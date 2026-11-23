using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Procédure Apollo 11 complète : du pas de tir de Cap Canaveral au posé sur la Lune, puis la sortie, la remontée, le
/// rendez-vous avec le CSM, le retour et l'amerrissage, avec la vraie physique. Les
/// étapes qui attendent une commande (levier, DSKY, « Fait ») sont validées comme le ferait l'équipage ; celles qui
/// attendent un état du vol doivent se valider d'elles-mêmes quand le vol y arrive.
/// </summary>
public class ApolloMissionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("apollo11")]
    [InlineData("apollo13")]
    public void Apollo_11_Procedure_Flies_To_The_Moon_And_Back(string mission)
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("saturn_v"));
        Assert.True(game.Checklist.Start(mission));
        var run = game.Checklist;
        run.VerifyDelay = 0.0; // « vérifié » s'affiche en temps réel : rien à attendre ici
        var steps = 0;
        string last = "";
        var landedOnMoon = false;
        var peakG = 0.0;
        var peakAt = "";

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
            else if (s.Condition is null || s.Manual)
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
            {
                // Poussée guidée P30 / P40 (TEI) : à défaut d'ordinateur émulé, le nœud est exécuté par le jeu.
                if (!game.Maneuvers.Executing && game.Maneuvers.Current is { } burn)
                {
                    WarpTo(burn.Ut - 300.0);
                    game.Maneuvers.Execute(v);
                }
                RunUntil(() => game.Maneuvers.Nodes.Count == 0, 1500.0);
            }
            else if (c.StartsWith("target:"))
                game.SetTarget(game.Debris.Concat(game.Others).First(d => d.Parts.Any(p => p.Id == c[7..])));
            else if (c == "docked" && v.RefBody.Id == "moon")
            {
                Assert.True(game.Autopilot.StartRendezvous(game));
                RunUntil(() => game.Vessel.Ports.Any(p => p.DockedTo is not null), 4000.0);
            }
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
            else if (c.StartsWith("soi:"))
            {
                game.System.WarpIndex = SolarSystem.WarpRails.Length - 1;
                RunUntil(() => game.Vessel.RefBody.Id == c[4..], 400_000.0, 0.05);
                game.CancelWarp();
            }
            else if (c == "eva")
            {
                Assert.True(game.StartEva());
                // Sortie par l'écoutille : en haut de l'échelle de la jambe avant, on la descend (reculer).
                Assert.NotNull(game.Climbing);
                var top = game.Climbing!.Value.Height;
                for (var t = 0.0; t < 30.0 && game.Climbing is not null; t += 0.02)
                {
                    game.Vessel.Translate = new DVec3(0.0, -1.0, 0.0);
                    Update(0.02);
                }
                game.Vessel.Translate = DVec3.Zero;
                output.WriteLine($"échelle du LM : {top + 1.0:0.0} m descendus");
                Assert.Null(game.Climbing);
                Assert.InRange(top, 0.5, 5.0);
            }
            else if (c.StartsWith("flag:"))
            {
                RunUntil(() => game.OnFoot && game.RadarAltitude < 0.3, 30.0);
                Assert.True(game.PlantFlag(), $"drapeau : à {game.RadarAltitude:0.00} m du sol");
            }
            else if (c.StartsWith("samples:"))
            {
                RunUntil(() => false, 3.0);
                Assert.True(game.CollectSample());
            }
            else if (c.StartsWith("aboard"))
            {
                // Retour au pied de l'échelle, face à elle : on l'attrape et on monte jusqu'au porche, puis l'écoutille.
                var lm = game.Others.First(o => o.Parts.Any(p => p.Id == "apollo_lm_remontee"));
                var ladder = game.LaddersOf(lm).First(l => l.Built);
                var outward = lm.Attitude.Rotate(ladder.Out);
                game.PlaceOnGround(game.Vessel, BodyFrame.At(lm.RefBody, game.System.Ut).ToBody(lm.Position + lm.Attitude.Rotate(ladder.Foot) + outward * 1.2));
                var up = game.Vessel.Position.Normalized();
                var face = -(outward - up * outward.Dot(up)).Normalized();
                game.Vessel.Attitude = DQuat.FromBasis(up.Cross(face), up, face);
                RunUntil(() => false, 0.5);
                for (var t = 0.0; t < 10.0 && !(game.Climbing is { } climb && climb.Height >= ladder.Height - 1.05); t += 0.02)
                {
                    game.Vessel.Translate = new DVec3(0.0, 1.0, 0.0);
                    Update(0.02);
                }
                game.Vessel.Translate = DVec3.Zero;
                Assert.NotNull(game.Climbing);
                Assert.True(game.Board(), "trop loin du LM pour remonter à bord");
            }
            else if (c.StartsWith("orbit:moon:10&"))
            {
                game.Autopilot.StartAscent(25e3);
                RunUntil(() => game.ProcedureCondition(c), 1500.0);
            }
            else if (c.StartsWith("autopilot:attitude"))
                game.Autopilot.StartAttitude(AttitudeMode.Entry);
            else if (c == "landed:earth" || c.StartsWith("blackout") || c == "contact")
            {
                for (var t = 0.0; t < 4000.0 && !game.ProcedureCondition(c) && !game.Vessel.Crashed; t += 0.02)
                {
                    Update(0.02);
                    if (game.Vessel.AltitudeM is > 10_000.0 and < 130_000.0) // freinage atmosphérique (ni la séparation du SM ni l'amerrissage)
                    {
                        var gNow = game.Vessel.ProperAcceleration.Length() / 9.81;
                        if (gNow > peakG)
                            peakAt = $"{game.Vessel.AltitudeM / 1000:0.0} km, {game.Vessel.Velocity.Length():0} m/s";
                        peakG = Math.Max(peakG, gNow);
                    }
                }
                if (c == "landed:earth")
                {
                    output.WriteLine($"rentrée : {peakG:0.0} g au plus fort ({peakAt}), {game.Status(game.Vessel).State}");
                    // Point d'amerrissage visé à l'entrée dans l'air (guidage de la portance).
                    Assert.NotNull(game.Autopilot.SplashTarget);
                    var landedAt = BodyFrame.At(game.Vessel.RefBody, game.System.Ut).ToBody(game.Vessel.Position);
                    var miss = Math.Acos(Math.Clamp(landedAt.Normalized().Dot(game.Autopilot.SplashTarget!.Value.Normalized()), -1.0, 1.0))
                               * game.Vessel.RefBody.Radius / 1000.0;
                    output.WriteLine($"amerri à {miss:0.0} km du point visé");
                    Assert.True(miss < 30.0, $"amerri à {miss:0} km du point visé");
                    Assert.InRange(peakG, 3.0, 10.0);
                }
            }
            else if (c == "recovered")
                Assert.True(game.Recover(), game.RecoveryRefusal(game.Vessel));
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
            else if (c.StartsWith("present:apollo_lm_descente&undocked") || c == "undocked")
                game.UndockActive();
            else if (c.StartsWith("below:"))
            {
                game.System.WarpIndex = v.RefBody.Id == "earth" ? 5 : 3;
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
            landedOnMoon |= game.Vessel.Landed && game.Vessel.RefBody.Id == "moon" && game.Vessel.Parts.Any(p => p.Id == "apollo_lm_descente");
            last = $"étape {index + 1} « {s.Text} » ({c})";
            if (c.Length > 0 && game.Vessel.RefBody.Id != "earth" || s.Chapter is "Rentrée")
                output.WriteLine($"  {index + 1} {c} → {ManeuverGuide.Describe(game.Vessel.OsculatingOrbit, game.Vessel.RefBody)}, nœuds {game.Maneuvers.Nodes.Count}");
            Assert.False(game.Vessel.Crashed, $"écrasé à l'{last}");
            var w = game.Vessel;
            Assert.True(run.Index != index || run.Active is null,
                $"bloqué à l'{last} : nœuds {game.Maneuvers.Nodes.Count}, exécution {game.Maneuvers.Executing}, gaz {w.Throttle:0.00}, "
                + $"moteurs [{string.Join(",", w.ActiveEngines.Select(e => $"{e.Part.Id}:{e.CurrentThrust / 1000:0}kN"))}], "
                + $"{ManeuverGuide.Describe(w.OsculatingOrbit, w.RefBody)}, rencontre {Navigation.NextEncounter(game.System, w, game.System.Ut)?.Body.Id}, "
                + $"ergols S-IVB {w.Parts.FirstOrDefault(p => p.Id == "saturn_s4b")?.Module<TankModule>()?.Amount:0}");
        }
        output.WriteLine($"fin : {game.Vessel.Name}, drapeaux {string.Join(",", game.Missions.Flags)}, échantillons {game.Missions.Samples.Count}");
        Assert.Null(run.Active);
        if (mission == "apollo13")
        {
            // Retour sans alunissage, au moteur du LM ; le CM seul amerrit (récupéré plus haut).
            Assert.False(landedOnMoon);
            Assert.Contains("probleme", game.CalloutLog);
            return;
        }
        Assert.True(landedOnMoon, "jamais posé sur la Lune");
        // Voix du contrôle de mission aux étapes clés.
        foreach (var line in new[] { "go_tli", "aigle", "petit_pas", "amerrissage" })
            Assert.Contains(line, game.CalloutLog);
        Assert.Contains("moon", game.Missions.Flags);
        Assert.Contains(game.Missions.Samples, s => s.StartsWith("moon:"));
    }
}
