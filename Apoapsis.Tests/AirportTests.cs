using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Aéroports réels : une piste au bon endroit et au bon cap, d'où un avion part sur ses roues.</summary>
public class AirportTests(ITestOutputHelper output)
{
    [Fact]
    public void Airports_Have_Runways_Where_They_Really_Are()
    {
        Assert.True(LaunchSite.Airports.Length >= 15);
        Assert.All(LaunchSite.Airports, a => Assert.True(a.IsAirport));
        Assert.Equal(LaunchSite.Airports.Length, LaunchSite.Airports.Select(a => a.Id).Distinct().Count());
        Assert.Same(LaunchSite.Airports.First(a => a.Id == "lfpg"), LaunchSite.Find("lfpg"));

        var game = new Apoapsis.Game.Game();
        var earth = game.System.GetBody("earth")!;
        game.GroundFor(earth);
        foreach (var airport in LaunchSite.Airports)
        {
            var complex = game.ComplexFor(airport)!;
            Assert.NotNull(complex.RunwayDirection);
            // Centre de la piste sur le site, axe au cap annoncé.
            Assert.True(complex.RunwayDirection!.Value.Dot(airport.BodyDirection()) > 0.999999);
            var up = airport.BodyDirection();
            var east = DVec3.UnitY.Cross(up).Normalized();
            var north = up.Cross(east);
            var heading = (Math.Atan2(complex.RunwayAxis.Dot(east), complex.RunwayAxis.Dot(north)) * 180.0 / Math.PI + 360.0) % 360.0;
            output.WriteLine($"{airport.Name,-40} piste au {heading:000}°, altitude {complex.RunwayLevel:0} m");
            Assert.InRange(heading, airport.RunwayHeading!.Value - 0.5, airport.RunwayHeading.Value + 0.5);
        }
    }

    [Fact]
    public void Plane_Starts_At_Paris_And_Its_Runway_Is_The_Nearest()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("lfpg") };
        Assert.True(game.Launch("faucon"));
        for (var t = 0.0; t < 3.0; t += 0.02)
            game.Update(0.02);
        var v = game.Vessel;
        Assert.False(v.Crashed);
        Assert.Equal(3, v.GroundedWheels);
        Assert.Equal("Paris-Charles-de-Gaulle (LFPG)", game.NearestRunway(v)!.Value.Name);
        var (heading, _, _) = Autopilot.Angles(v);
        output.WriteLine($"Faucon à Roissy : cap {heading:0}°");
        Assert.InRange(heading, 84.0, 88.0);
    }
}
