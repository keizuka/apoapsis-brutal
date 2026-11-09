using Apoapsis.Agc;
using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Navigation et poussée guidée du CSM par Comanche055 émulé (sauté si l'AGC manque).</summary>
// Ces tests changent XDG_DATA_HOME pour tout le processus : jamais en parallèle entre eux.
[Collection("XDG_DATA_HOME")]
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
        Assert.Contains(v.Parts, p => p.Module<ParachuteModule>() is { IsOpen: true });
    }
}
