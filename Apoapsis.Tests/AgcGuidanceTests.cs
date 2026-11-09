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
}
