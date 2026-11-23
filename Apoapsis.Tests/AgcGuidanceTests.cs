using Apoapsis.Agc;
using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Navigation et poussée guidée du CSM par Comanche055 émulé (sauté si l'AGC manque).</summary>
// Ces tests changent XDG_DATA_HOME pour tout le processus : jamais en parallèle entre eux.
// L'AGC tourne en temps réel : seul (sans tests en parallèle qui lui voleraient le processeur),
// sinon la rentrée P61-P67 dérape parfois.
[Collection("Données exclusives")]
public class AgcGuidanceTests : IDisposable
{
    private readonly ITestOutputHelper log;
    private readonly string? previousDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

    public AgcGuidanceTests(ITestOutputHelper log)
    {
        this.log = log;
        // États des commandes lus et écrits dans un dossier jetable : ceux du joueur
        // (CMC MODE, ΔV THRUST…) changeraient le déroulé de la poussée.
        Environment.SetEnvironmentVariable("XDG_DATA_HOME",
            Path.Combine(Path.GetTempPath(), $"apoapsis-agc-{Guid.NewGuid():N}"));
    }

    public void Dispose() => Environment.SetEnvironmentVariable("XDG_DATA_HOME", previousDataHome);

    private static void Run(Apoapsis.Game.Game game, double seconds, Func<bool>? until = null)
    {
        for (var t = 0.0; t < seconds; t += 0.05)
        {
            game.Update(0.05);
            if (until?.Invoke() == true)
                return;
        }
    }

    [Fact]
    public void Ground_Update_Gives_The_Cmc_The_Real_Orbit()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        if (game.Apollo is not { CommandModule: true } agc)
            return;
        Run(game, 10.0);
        Assert.NotNull(agc.UplinkedUt);                      // mise à jour automatique en orbite
        Run(game, 120.0, () => !agc.Typing);
        Run(game, 3.0);
        log.WriteLine($"apres P27 : {agc.Computer.Dsky}");
        agc.Queue("V82E_P");                                  // V04N12 : PRO (ce vaisseau)
        Run(game, 15.0);
        var d = agc.Computer.Dsky;
        log.WriteLine($"V82 : {d}");
        Assert.Equal("44", d.Noun);
        // N44 : HA et HP en milles nautiques (xxxx.x) ; orbite de 200 km = 108 nmi.
        var ha = double.Parse(d.Register(0)) / 10.0;
        var hp = double.Parse(d.Register(1)) / 10.0;
        Assert.InRange(ha, 95.0, 125.0);
        Assert.InRange(hp, 95.0, 125.0);
    }

    [Fact]
    public void Burn_Guide_Loads_P30_Key_By_Key_Then_Hands_Over_To_P40()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        if (game.Apollo is not { CommandModule: true } agc)
            return;
        Run(game, 10.0);                     // mise à jour par le sol (P27) d'abord
        Run(game, 200.0, () => !agc.Typing);
        Run(game, 3.0);

        // Nœud du joueur : 15 m/s prograde, 2 m/s radial dans 10 min.
        game.Maneuvers.Nodes.Clear();
        game.Maneuvers.AddAt(game.System.Ut + 600.0).Dv = new DVec3(15.0, 0.0, 2.0);
        var proc = DskyGuide.BurnProcedure(game);
        Assert.NotNull(proc);
        game.Checklist.VerifyDelay = 0.0;   // délai d'affichage « vérifié » en temps réel
        game.Checklist.Start(proc);

        // Le joueur appuie sur la touche en surbrillance, posément, jusqu'à la fin de P30 (6 étapes).
        for (var guard = 0; guard < 400 && game.Checklist.Active == proc && game.Checklist.Index < 6; guard++)
        {
            if (game.Checklist.NextKey is DskyKey.Pro)
                agc.PressPro();
            else if (game.Checklist.NextKey is { } key)
                agc.Press(key);
            Run(game, 0.5);
        }
        log.WriteLine($"apres P30 guidé : étape {game.Checklist.Index}, {agc.Computer.Dsky}");
        Assert.True(game.Checklist.Index >= 6, $"bloqué à l'étape {game.Checklist.Index + 1} : {game.Checklist.Step?.Text}");

        // L'ordinateur a bien le ΔV : V06N81 relu.
        agc.Queue("V06N81E");
        Run(game, 10.0, () => !agc.Typing);
        Run(game, 2.0);
        var d = agc.Computer.Dsky;
        log.WriteLine($"N81 : {d}");
        var reading = DskyGuide.Read(d, true);
        log.WriteLine(string.Join(" | ", reading.Registers));
        Assert.Equal("81", d.Noun);
        Assert.InRange(DskyGuide.Value(d.Register(0))! / 10.0 * 0.3048 ?? 0, 14.8, 15.2);
        Assert.InRange(DskyGuide.Value(d.Register(2))! / 10.0 * 0.3048 ?? 0, -2.2, -1.8);   // Z vers le bas
        Assert.Contains("prograde", reading.Registers[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Maneuver_Menu_Plans_Orbit_Changes_And_A_Lunar_Injection()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        string Plan(string id, double value)
        {
            var k = ManeuverGuide.All.Single(m => m.Id == id);
            Assert.True(k.Available(game), id);
            var msg = k.Plan(game, value);
            log.WriteLine($"{id} : {msg}");
            return msg;
        }

        // Hohmann vers 400 km : deux poussées prograde, la première assez tard pour s'orienter.
        Plan("hohmann", 400);
        var nodes = ManeuverGuide.Upcoming(game);
        Assert.Equal(2, nodes.Count);
        Assert.True(nodes[0].Ut - game.System.Ut >= ManeuverGuide.MinLead);
        Assert.All(nodes, n => Assert.True(n.Dv.X > 50.0));
        var after = ManeuverPlanner.OrbitAfter(ManeuverPlanner.OrbitAfter(game.Vessel.OsculatingOrbit, nodes[0]), nodes[1]);
        Assert.InRange((after.Periapsis() - game.Vessel.RefBody.Radius) / 1000.0, 390.0, 410.0);
        Assert.InRange((after.Apoapsis() - game.Vessel.RefBody.Radius) / 1000.0, 390.0, 410.0);
        if (game.Apollo is { CommandModule: true })
        {
            var proc = ManeuverGuide.Procedure(game);
            Assert.NotNull(proc);
            Assert.Equal(2, proc.Steps.Count(s => s.Dsky == "V37E30E"));      // P30 pour chaque poussée
            Assert.Equal(2, proc.Steps.Count(s => s.Dsky == "V37E40E"));      // puis P40 (SPS)
            Assert.Equal(2, proc.Steps.Count(s => s.Dsky == "V82E"));         // et l'orbite relue
        }

        // Désorbitation : périapse dans l'atmosphère.
        Plan("desorbitation", 40);
        var deorbit = ManeuverGuide.Upcoming(game).Single();
        Assert.True(deorbit.Dv.X < 0.0);
        Assert.InRange((ManeuverPlanner.OrbitAfter(game.Vessel.OsculatingOrbit, deorbit).Periapsis() - game.Vessel.RefBody.Radius) / 1000.0, 35.0, 45.0);

        // TLI : rencontre de la Lune avec un périsélène proche de 110 km.
        Plan("tli", 110);
        var tli = ManeuverGuide.Upcoming(game).Single();
        Assert.InRange(tli.Total, 2900.0, 3400.0);
        var e = Navigation.NextEncounter(game.System, game.Vessel.RefBody, ManeuverPlanner.OrbitAfter(game.Vessel.OsculatingOrbit, tli), tli.Ut);
        Assert.NotNull(e);
        Assert.Equal("moon", e.Value.Body.Id);
        Assert.InRange(e.Value.PeriapsisAltitude / 1000.0, 60.0, 160.0);
    }

    [Fact]
    public void Maneuver_Menu_Plans_A_Return_From_Lunar_Orbit()
    {
        var game = new Apoapsis.Game.Game();
        (game.LaunchBody, game.LaunchHeight) = (game.System.GetBody("moon"), 110_000.0);
        Assert.True(game.Launch("csm_essai"));
        Assert.Equal("moon", game.Vessel.RefBody.Id);
        var k = ManeuverGuide.All.Single(m => m.Id == "tei");
        Assert.True(k.Available(game));
        log.WriteLine(k.Plan(game, 40));
        var tei = ManeuverGuide.Upcoming(game).Single();
        log.WriteLine($"TEI {tei.Total:0.0} m/s");
        Assert.InRange(tei.Total, 700.0, 1500.0);
        Assert.Contains("Périgée prévu à", k.Plan(game, 40), StringComparison.Ordinal);
    }

    [Fact]
    public void Orbit_Check_After_A_Burn_Reads_N44()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        if (game.Apollo is not { CommandModule: true } agc)
            return;
        Run(game, 10.0);
        Run(game, 200.0, () => !agc.Typing);
        Run(game, 3.0);
        // Les trois dernières étapes de la procédure : V82E, PRO (ce vaisseau), PRO (fin).
        game.Maneuvers.Nodes.Clear();
        game.Maneuvers.AddAt(game.System.Ut + 600.0).Dv = new DVec3(10.0, 0.0, 0.0);
        var steps = ManeuverGuide.Procedure(game)!.Steps.TakeLast(3).ToList();
        agc.Queue(steps[0].Dsky + "_" + steps[1].Dsky);
        Run(game, 15.0, () => !agc.Typing);
        Run(game, 3.0);
        log.WriteLine($"V82 : {agc.Computer.Dsky}");
        Assert.Equal("44", agc.Computer.Dsky.Noun);
        agc.Queue(steps[2].Dsky!);
        Run(game, 10.0, () => !agc.Typing);
        Run(game, 3.0);
        log.WriteLine($"apres PRO : {agc.Computer.Dsky}");
        Assert.NotEqual("44", agc.Computer.Dsky.Noun);
    }

    [Fact]
    public void Dsky_Reading_Explains_A_Flashing_Display()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        if (game.Apollo is not { CommandModule: true } agc)
            return;
        Run(game, 10.0);                     // mise à jour par le sol (P27) d'abord
        Run(game, 200.0, () => !agc.Typing);
        Run(game, 3.0);
        agc.Queue("V37E30E");
        Run(game, 20.0, () => !agc.Typing);
        Run(game, 3.0);
        var r = DskyGuide.Read(agc.Computer.Dsky, true);
        log.WriteLine($"{r.Program} / {r.Display} / {string.Join(" | ", r.Registers)} / {r.Action}");
        Assert.StartsWith("P30", r.Program, StringComparison.Ordinal);
        Assert.Contains("NOUN 33", r.Display, StringComparison.Ordinal);
        Assert.StartsWith("R1 heures", r.Registers[0], StringComparison.Ordinal);
        Assert.Contains("PRO", r.Action, StringComparison.Ordinal);
    }

    [Fact]
    public void P40_Guided_Sps_Burn_Delivers_The_Planned_Delta_V()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        if (game.Apollo is not { CommandModule: true } agc)
            return;
        var v = game.Vessel;
        Run(game, 4.0);
        Run(game, 200.0, () => !agc.Typing);
        Run(game, 3.0);

        // P30 : 20 m/s vers l'avant dans 4 min, puis P40.
        agc.Queue(MissionControl.P30Keys(agc.ClockCentiseconds, 240.0, new DVec3(20.0, 0.0, 0.0)));
        Run(game, 200.0, () => !agc.Typing);
        Run(game, 3.0);
        agc.Queue("V37E40E");
        Run(game, 30.0, () => !agc.Typing);
        agc.Engaged = true;
        // Équipage : ΔV THRUST A sur NORMAL (le SPS n'obéit à l'ordinateur que s'il est armé).
        game.Cockpit?.SetSwitchState("P1.DV_THRUST_A", 1);

        var before = v.Velocity;
        var log2 = new List<string>();
        var lastShown = "";
        var manoeuvres = 0;
        var (burned, along) = (0.0, 0.0);
        for (var t = 0.0; t < 420.0; t += 0.05)
        {
            game.Update(0.05);
            var d = agc.Computer.Dsky;
            var shown = $"P{d.Prog} V{d.Verb} N{d.Noun}";
            if ((int)(t / 60.0) != (int)((t - 0.05) / 60.0) || (v.Throttle > 0 && (int)(t / 1.0) != (int)((t - 0.05) / 1.0)))
            {
                var (og, ig, mg) = AgcPilot.GimbalAngles(AgcPilot.ToBrc(v.Attitude.Rotate(DVec3.UnitY)),
                    AgcPilot.ToBrc(v.Attitude.Rotate(DVec3.UnitX)), AgcPilot.ToBrc(v.Attitude.Rotate(-DVec3.UnitZ)));
                double Deg(double a) => (a * 180.0 / Math.PI + 360.0) % 360.0;
                log2.Add($"   {t,6:0.0}s cardans {Deg(og):0.0} {Deg(ig):0.0} {Deg(mg):0.0} jets {agc.CsmJets} ctl {v.UserControl} w {v.AngularVelocity} rcs {v.RcsOn} eng {agc.Engaged} ch5 {agc.Computer.ReadChannel(5)} ch6 {agc.Computer.ReadChannel(6)}");
            }
            if (shown != lastShown)
            {
                log2.Add($"{t,6:0.0}s {shown} R1 {d.Register(0)} R2 {d.Register(1)} R3 {d.Register(2)} thr {v.Throttle:0.0}");
                lastShown = shown;
            }
            // Réponses de l'équipage : manœuvre automatique, angles, autorisation d'allumage.
            // R60 : premier V50N18 → PRO (manœuvre automatique), suivant → ENTR (attitude acceptée).
            if (!agc.Typing && d.VerbNounFlash && d.Verb == "50" && d.Noun == "18")
                agc.Queue(manoeuvres++ == 0 ? "P" : "E");
            else if (!agc.Typing && d.VerbNounFlash && d.Verb is "99" or "06" or "50" && d.Noun is "40" or "25" or "18")
                agc.Queue("P");
            burned += v.ProperAcceleration.Length() * 0.05;
            if (v.Throttle > 0.0)
                along += v.ProperAcceleration.Dot(v.Velocity.Normalized()) * 0.05;
        }
        foreach (var l in log2)
            log.WriteLine(l);
        log.WriteLine($"dv = {burned:0.0} m/s, vers l'avant {along:0.0}");
        Assert.InRange(burned, 15.0, 25.0);
        Assert.True(along > 0.8 * burned);
    }


    [Fact]
    public void Cmc_Clock_Catches_Up_After_Time_Warp_And_Navigation_Is_Refreshed()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        if (game.Apollo is not { CommandModule: true } agc)
            return;
        Run(game, 10.0);
        Run(game, 200.0, () => !agc.Typing);
        var first = agc.UplinkedUt;
        var clock0 = agc.ClockCentiseconds;
        var ut0 = game.System.Ut;
        game.System.WarpIndex = 3;
        Run(game, 2.0);
        game.System.WarpIndex = 0;
        Run(game, 2.0);
        var advanced = (agc.ClockCentiseconds - clock0) / 100.0;
        Assert.InRange(advanced, (game.System.Ut - ut0) - 3.0, (game.System.Ut - ut0) + 3.0);
        Assert.True(game.System.Ut - ut0 > 20.0);
        Assert.True(agc.UplinkedUt > first);                // le sol a refait la mise à jour
    }

    /// <summary>
    /// Rentrée depuis l'orbite basse : Comanche enchaîne P61 → P67 (séparation CM/SM signalée
    /// par le canal 030) et la portance tenue vers le haut garde la décélération sous 6 g.
    /// </summary>
    [Fact]
    public void Entry_P61_To_P67_Keeps_Deceleration_Reasonable()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));
        if (game.Apollo is not { CommandModule: true } agc)
            return;
        var v = game.Vessel;
        Run(game, 10.0);
        Run(game, 200.0, () => !agc.Typing);
        // Désorbitation : périgée vers 40 km (on freine de ~ 120 m/s), puis mise à jour du sol.
        v.Velocity -= v.Velocity.Normalized() * 120.0;
        agc.UplinkNavigation(v);
        Run(game, 200.0, () => !agc.Typing);
        Run(game, 3.0);
        agc.Queue("V37E61E");
        agc.Engaged = true;

        var lines = new List<string>();
        var last = "";
        var staged = false;
        var (peakG, sawP67) = (0.0, false);
        for (var t = 0.0; t < 3000.0 && !v.Landed; t += 0.05)
        {
            game.Update(0.05);
            var d = agc.Computer.Dsky;
            var shown = $"P{d.Prog} V{d.Verb} N{d.Noun} {(d.VerbNounFlash ? "*" : "")}";
            if (shown != last)
            {
                lines.Add($"{t,7:0.0}s alt {v.AltitudeM / 1e3,6:0.0} km v {v.Velocity.Length(),6:0} {shown} R1 {d.Register(0)} R2 {d.Register(1)} R3 {d.Register(2)}");
                last = shown;
            }
            else if ((int)(t / (v.AltitudeM < 90e3 ? 5.0 : 30.0)) != (int)((t - 0.05) / (v.AltitudeM < 90e3 ? 5.0 : 30.0)))
            {
                // Inclinaison de la portance : angle entre l'axe de portance (−Z du vaisseau,
                // projeté hors du vent) et la verticale locale, 0 = portance vers le haut.
                var up = v.RelativePosition(game.System.Ut).Normalized();
                var w = v.Velocity.Normalized();
                var lift = v.Attitude.Rotate(-DVec3.UnitZ);
                lift -= w * lift.Dot(w);
                var upPerp = up - w * up.Dot(w);
                var bank = Math.Acos(Math.Clamp(lift.Normalized().Dot(upPerp.Normalized()), -1, 1)) * 180 / Math.PI;
                lines.Add($"{t,7:0.0}s alt {v.AltitudeM / 1e3,6:0.0} km v {v.Velocity.Length(),6:0} g {v.ProperAcceleration.Length() / 9.81:0.00} bank {bank:0} w {v.AngularVelocity} ch5 {agc.Computer.ReadChannel(5)} ch6 {agc.Computer.ReadChannel(6)} R1 {d.Register(0)}");
            }
            if (!staged && d.Prog == "62" && d.VerbNounFlash)
            {
                game.Stage();
                staged = true;
                lines.Add($"{t,7:0.0}s *** séparation CM/SM");
            }
            if (!agc.Typing && d.VerbNounFlash)
                agc.Queue("P");
            if (!sawP67 && d.Prog == "67")
            {
                // Procédure P67 : l'équipage arme la séquence d'atterrissage (ELS AUTO + LOGIC).
                if (game.Cockpit is { } deck)
                    foreach (var name in new[] { "P1.ELS_AUTO", "P1.ELS_LOGIC" })
                    {
                        deck.SetSwitchState(name, 1);
                        ApolloSwitchActions.Apply(game, deck, name, 1);
                    }
            }
            sawP67 |= d.Prog == "67";
            if (v.AltitudeM > 20e3)
                peakG = Math.Max(peakG, v.ProperAcceleration.Length() / 9.81);
        }
        foreach (var l in lines.Take(200))
            log.WriteLine(l);
        var chutes = v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>().Select(c => c.State.ToString());
        var ground = (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.RelativePosition(game.System.Ut))).Length();
        log.WriteLine($"fin : posé {v.Landed} alt {v.AltitudeM / 1e3:0.0} km, vitesse sol {ground:0.0} m/s, parachutes {string.Join(",", chutes)}, pic {peakG:0.0} g");
        Assert.NotNull(game.EntryTarget);
        var target = game.EntryTarget!.Value;
        var here = BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.RelativePosition(game.System.Ut));
        var (lat, lon) = (Math.Asin(here.Y / here.Length()) * 180 / Math.PI, Math.Atan2(-here.Z, here.X) * 180 / Math.PI);
        var miss = Math.Acos(Math.Clamp(Math.Sin(lat * Math.PI / 180) * Math.Sin(target.Latitude * Math.PI / 180)
            + Math.Cos(lat * Math.PI / 180) * Math.Cos(target.Latitude * Math.PI / 180) * Math.Cos((lon - target.Longitude) * Math.PI / 180), -1, 1)) * 6371.0;
        log.WriteLine($"cible {target.Latitude:0.00}° {target.Longitude:0.00}°, arrivée {lat:0.00}° {lon:0.00}°, écart {miss:0} km");
        Assert.True(staged);
        Assert.True(sawP67);
        Assert.InRange(peakG, 2.0, 6.0);
        // Parachutes ouverts, ou largués au contact de l'eau (comme l'équipage d'Apollo).
        Assert.Contains(v.Parts, p => p.Module<ParachuteModule>() is { IsOpen: true } or { State: ParachuteState.Cut });
    }
}
