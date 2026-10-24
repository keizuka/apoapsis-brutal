using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

public class AutopilotTests(ITestOutputHelper output)
{
    [Fact]
    public void Ascent_Reaches_Orbit_From_Kourou()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        var v = game.Vessel;
        game.Autopilot.StartAscent(200e3);
        var t = 0.0;
        var lastPhase = "";
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1500.0 && !v.Crashed)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
            if (game.Autopilot.Phase != lastPhase)
            {
                lastPhase = game.Autopilot.Phase;
                output.WriteLine($"{t:0} s : {lastPhase}, {v.AltitudeM / 1000:0.0} km, apo {(v.OsculatingOrbit.Apoapsis() - v.RefBody.Radius) / 1000:0} km");
            }
        }
        var orbit = v.OsculatingOrbit;
        var peri = orbit.Periapsis() - v.RefBody.Radius;
        output.WriteLine($"fin à {t:0} s : {(orbit.Apoapsis() - v.RefBody.Radius) / 1000:0} × {peri / 1000:0} km");
        Assert.False(v.Crashed);
        Assert.Equal(AutopilotMode.Off, game.Autopilot.Mode);
        Assert.True(peri > 150e3, $"périapse {peri / 1000:0} km");
        // Contrats remplis en chemin.
        Assert.Contains("karman", game.Missions.Done);
        Assert.Contains("orbite", game.Missions.Done);
        Assert.True(game.Missions.Funds >= 480_000);
    }
}
