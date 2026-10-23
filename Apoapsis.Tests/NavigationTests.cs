using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Prédictions de la carte : plus proche approche, rencontre de SOI.</summary>
public class NavigationTests(ITestOutputHelper output)
{
    [Fact]
    public void Closest_Approach_Of_A_Station_Ahead_On_The_Same_Orbit()
    {
        var game = new Apoapsis.Game.Game();
        var station = game.SpawnStation(distance: 150.0)!;
        var approach = Navigation.ClosestApproach(game.System, game.Vessel, station, game.System.Ut);
        output.WriteLine($"approche {approach.Distance:0.0} m, vitesse relative {approach.RelativeSpeed:0.000} m/s");
        Assert.InRange(approach.Distance, 140.0, 160.0);
        Assert.True(approach.RelativeSpeed < 0.5);
    }

    [Fact]
    public void Hohmann_Transfer_Meets_The_Moon()
    {
        var game = new Apoapsis.Game.Game();
        var system = game.System;
        var earth = system.GetBody("earth")!;
        var moon = system.GetBody("moon")!;
        var v = game.Vessel;
        var ut = system.Ut;
        var r0 = earth.Radius + 200e3;

        // Arrivée à mi-période du transfert : on vise la Lune à cet instant (deux itérations).
        var arrival = ut + 5.0 * 86400.0;
        for (var i = 0; i < 3; i++)
        {
            var rMoon = system.PositionBetween(moon, earth, arrival).Length();
            var a = 0.5 * (r0 + rMoon);
            arrival = ut + Math.PI * Math.Sqrt(a * a * a / earth.Mu);
        }

        var moonAt = system.PositionBetween(moon, earth, arrival);
        var normal = moonAt.Cross(system.VelocityBetween(moon, earth, arrival)).Normalized();
        var start = -moonAt.Normalized() * r0;
        var aT = 0.5 * (r0 + moonAt.Length());
        var speed = Math.Sqrt(earth.Mu * (2.0 / r0 - 1.0 / aT));
        v.Ut = ut;
        v.Position = start;
        v.Velocity = normal.Cross(start.Normalized()) * speed;

        var encounter = Navigation.NextEncounter(system, v, ut);
        Assert.NotNull(encounter);
        output.WriteLine($"rencontre {encounter!.Value.Body.Name} dans {(encounter.Value.Ut - ut) / 86400.0:0.00} j, périapse {encounter.Value.PeriapsisAltitude / 1000:0} km");
        Assert.Equal("moon", encounter.Value.Body.Id);
        Assert.InRange(encounter.Value.Ut - ut, 3.0 * 86400.0, 6.0 * 86400.0);
    }
}
