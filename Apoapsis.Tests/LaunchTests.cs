using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Décollage depuis un vrai site : pas de tir, poussée, ascension dans l'atmosphère.</summary>
public class LaunchTests(ITestOutputHelper output)
{
    [Fact]
    public void Aurore_Lifts_Off_From_Kourou()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        var v = game.Vessel;

        // Quelques secondes posée : elle tient debout sur son pas de tir.
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.False(v.Crashed);
        Assert.True(v.Landed);
        var up = v.Position.Normalized();
        Assert.True(v.Nose.Dot(up) > 0.99);

        // Plein gaz, SAS en stabilité : ascension verticale.
        v.SetSas(SasMode.Stability);
        v.Throttle = 1.0;
        for (var t = 0.0; t < 60.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);

        output.WriteLine($"après 60 s : {v.AltitudeM / 1000:0.0} km, {v.AirSpeed:0} m/s, Mach {v.Mach:0.00}, Q {v.DynamicPressure / 1000:0.0} kPa, pièces {v.Parts.Count}");
        Assert.False(v.Crashed);
        Assert.True(v.AltitudeM > 5_000.0, $"seulement {v.AltitudeM:0} m après 60 s");
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.95, "la fusée a basculé pendant l'ascension");
        Assert.DoesNotContain(game.FlightLog, e => e.Text.Contains("détruite"));
    }
}
