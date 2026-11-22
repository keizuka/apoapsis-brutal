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

    /// <summary>Trajectoires du trafic : départ du seuil au sol puis en montée ; arrivée sur la pente, contact au point visé, freinage.</summary>
    [Fact]
    public void Traffic_Flights_Take_Off_And_Land_Smoothly()
    {
        var start = Apoapsis.Game.Game.TrafficAt(true, 0.0)!.Value;
        Assert.Equal(0.0, start.Height);
        Assert.Equal(0.0, start.Speed);
        var climbing = Apoapsis.Game.Game.TrafficAt(true, 90.0)!.Value;
        Assert.True(climbing.Height > 300.0 && !climbing.Gear);
        var arrival = Apoapsis.Game.Game.TrafficAt(false, 0.0)!.Value;
        Assert.InRange(arrival.Height, 700.0, 850.0); // 15 km sur la pente de 3°
        // Pas de saut d'une frame à l'autre, et contact vers le point visé.
        foreach (var departure in new[] { true, false })
        {
            Apoapsis.Game.Game.TrafficState? previous = null;
            for (var t = 0.0; t < Apoapsis.Game.Game.TrafficCycle; t += 0.1)
            {
                if (Apoapsis.Game.Game.TrafficAt(departure, t) is not { } s)
                    break;
                if (previous is { } p)
                {
                    Assert.InRange(s.Along - p.Along, 0.0, 20.0);
                    Assert.InRange(Math.Abs(s.Height - p.Height), 0.0, 2.0);
                }
                previous = s;
            }
        }
        var touchdown = Enumerable.Range(0, 3000).Select(k => Apoapsis.Game.Game.TrafficAt(false, k * 0.1))
            .OfType<Apoapsis.Game.Game.TrafficState>().First(s => s.Height <= 0.0);
        Assert.InRange(touchdown.Along, -50.0, 50.0);
        Assert.Null(Apoapsis.Game.Game.TrafficAt(false, Apoapsis.Game.Game.TrafficCycle));
    }

    /// <summary>Trafic de Roissy : rien sur la piste où l'on est ; des avions dessinés quand on la quitte, jamais sous le
    /// revêtement ; posés, leurs roues sont à la hauteur d'un vrai avion sur la piste.</summary>
    [Fact]
    public void Traffic_Is_Drawn_Near_The_Airport_With_Wheels_On_The_Runway()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("lfpg") };
        Assert.True(game.Launch("faucon"));
        for (var t = 0.0; t < 3.0; t += 0.02)
            game.Update(0.02);
        var v = game.Vessel;
        Assert.True(v.Landed);
        var runway = game.NearestRunway(v)!.Value;
        var rest = v.Position.Length() - (v.RefBody.Radius + runway.Level);
        output.WriteLine($"posé : centre de masse {rest:0.00} m au-dessus de la piste, estimé {Apoapsis.Game.Game.RestHeight(v):0.00} m");
        Assert.InRange(Apoapsis.Game.Game.RestHeight(v) - rest, -0.2, 0.2);

        var up = v.Position.Normalized();
        void Frame()
        {
            var eye = game.VesselPosition() + up * 30.0;
            game.BuildScene(eye, up.AnyPerpendicular().Normalized(), up, 0.6f, 1.6f, 0.001f);
        }
        Frame();
        Assert.Empty(game.TrafficShown); // on est sur la piste : elle est à nous

        // En vol à 4 km sur le côté des pistes (hors de l'axe d'approche) : le trafic reprend.
        var side = runway.Axis.Cross(up).Normalized();
        v.Position += side * 4000.0 + up * 300.0;
        game.Update(0.02);
        Frame();
        output.WriteLine(string.Join(", ", game.TrafficShown.Select(p => $"{p.Name} {(p.Position.Length() - v.RefBody.Radius - runway.Level):0} m")));
        Assert.NotEmpty(game.TrafficShown);
        foreach (var plane in game.TrafficShown)
            Assert.True(plane.Position.Length() - (v.RefBody.Radius + runway.Level) > 0.5, "sous la piste");
    }
}
