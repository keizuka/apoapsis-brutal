using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Tutoriels guidés : chacun prépare son vol, et ses étapes avancent quand elles sont remplies.</summary>
public class TutorialTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static Tutorial Find(string id) => Tutorials.All.First(t => t.Id == id);

    [Fact]
    public void Every_Tutorial_Sets_Up_Its_Flight_And_Restores_Launch_Settings()
    {
        var game = new Apoapsis.Game.Game();
        var (site, body, height) = (game.Site, game.LaunchBody, game.LaunchHeight);

        Assert.True(game.Tutorial.Begin(game, Find("orbite")));
        Assert.Equal("earth", game.Vessel.RefBody.Id);
        Assert.True(game.Vessel.Altitude(game.System.Ut) < 1_000.0, "Aurore doit attendre sur le pas de tir");

        Assert.True(game.Tutorial.Begin(game, Find("amarrage")));
        Assert.NotNull(game.LiveTarget);
        Assert.InRange((game.LiveTarget!.Position - game.Vessel.Position).Length(), 1_000.0, 2_000.0);

        Assert.True(game.Tutorial.Begin(game, Find("alunissage")));
        Assert.Equal("moon", game.Vessel.RefBody.Id);
        Assert.Equal(0, game.Tutorial.Step);

        Assert.Equal((site, body, height), (game.Site, game.LaunchBody, game.LaunchHeight));
    }

    [Fact]
    public void Rendezvous_Steps_Advance_With_Distance_And_Relative_Speed()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("amarrage")));
        var station = game.LiveTarget!;
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(0, game.Tutorial.Step);

        // 300 m derrière la station, encore à 3 m/s : première étape seulement.
        var along = station.Velocity.Normalized();
        game.Vessel.Position = station.Position - along * 300.0;
        game.Vessel.Velocity = station.Velocity + along * 3.0;
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(1, game.Tutorial.Step);

        // 60 m, vitesses égalisées : on passe à l'approche finale.
        game.Vessel.Position = station.Position - along * 60.0;
        game.Vessel.Velocity = station.Velocity;
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(2, game.Tutorial.Step);
        Assert.False(game.Tutorial.Finished);
    }

    [Fact]
    public void Moon_Transfer_Steps_Follow_The_Node()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("lune")));
        Assert.Equal("earth", game.Vessel.RefBody.Id);
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(0, game.Tutorial.Step);

        // Nœud prograde de 3 150 m/s : on le fait glisser le long de l'orbite jusqu'à la rencontre.
        var node = game.Maneuvers.AddAt(game.System.Ut + 600.0);
        node.Dv = new DVec3(3_150.0, 0.0, 0.0);
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(1, game.Tutorial.Step);
        var period = game.Vessel.OsculatingOrbit.Period();
        for (var k = 0; k < 120 && game.Tutorial.Step == 1; k++)
        {
            node.Ut += period / 120.0;
            game.Tutorial.Update(game, 0.6);
        }
        output.WriteLine($"rencontre après {(node.Ut - game.System.Ut) / 60:0} min");
        Assert.Equal(2, game.Tutorial.Step);
    }

    [Fact]
    public void Reentry_Tutorial_Lands_The_Capsule()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("rentree")));
        var v = game.Vessel;
        var peri = v.Periapsis() - v.RefBody.Radius;
        output.WriteLine($"périapse {peri / 1000:0} km");
        Assert.InRange(peri, 0.0, 50_000.0);
        Assert.All(v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>(), c => Assert.Equal(ParachuteState.Stowed, c.State));

        v.SetSas(SasMode.Retrograde);
        game.Stage();
        var watch = global::System.Diagnostics.Stopwatch.StartNew();
        var t = 0.0;
        for (; t < 3_600.0 && !v.Landed && !v.Crashed; t += 1.0 / 50.0)
        {
            game.Update(1.0 / 50.0);
            game.Tutorial.Update(game, 1.0 / 50.0);
        }
        output.WriteLine($"{t / 60:0.0} min simulées en {watch.Elapsed.TotalSeconds:0.0} s, posée {v.Landed}, écrasée {v.Crashed} ({v.ImpactSpeed:0.0} m/s), étape {game.Tutorial.Step}");
        game.Tutorial.Update(game, 0.6);
        Assert.True(v.Landed && !v.Crashed);
        Assert.True(game.Tutorial.Finished);
    }

    [Fact]
    public void Rover_Tutorial_Drives_Turns_And_Stops()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("rover")));
        var v = game.Vessel;
        Assert.Equal("moon", v.RefBody.Id);
        v.RcsOn = false;

        void Run(double seconds, double drive, double steer, bool brakes)
        {
            for (var t = 0.0; t < seconds; t += 1.0 / 50.0)
            {
                v.DriveInput = drive;
                v.UserControl = new DVec3(0.0, 0.0, steer);
                v.Brakes = brakes;
                game.Update(1.0 / 50.0);
                game.Tutorial.Update(game, 1.0 / 50.0);
            }
        }
        Run(3.0, 0.0, 0.0, false); // posé sur ses roues
        Assert.True(game.CanControl, "le LRV doit être relié à la Terre (face visible)");
        Run(8.0, 1.0, 0.0, false);
        Assert.True(game.Tutorial.Step >= 1, "le rover n'avance pas");
        for (var k = 0; k < 40 && game.Tutorial.Step == 1; k++)
            Run(1.0, 0.6, 0.6, false);
        Assert.True(game.Tutorial.Step >= 2, "le rover ne tourne pas");
        for (var k = 0; k < 120 && game.Tutorial.Step == 2; k++)
            Run(1.0, 1.0, 0.0, false);
        Assert.True(game.Tutorial.Step >= 3, "le rover ne s'éloigne pas");
        for (var k = 0; k < 30 && !game.Tutorial.Finished; k++)
            Run(1.0, 0.0, 0.0, true);
        output.WriteLine($"étape {game.Tutorial.Step}, renversé ? {v.Crashed}, roues au sol {v.GroundedWheels}");
        Assert.False(v.Crashed);
        Assert.True(game.Tutorial.Finished);
    }

    [Fact]
    public void Perseverance_Drives_On_Mars()
    {
        var game = new Apoapsis.Game.Game { LaunchBody = null };
        game.LaunchBody = game.System.GetBody("mars");
        game.LaunchHeight = 0.0;
        Assert.True(game.Launch("perseverance"));
        var v = game.Vessel;
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var start = BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position);
        for (var t = 0.0; t < 15.0; t += 1.0 / 50.0)
        {
            v.RcsOn = false;
            v.DriveInput = 1.0;
            game.Update(1.0 / 50.0);
        }
        var moved = (BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position) - start).Length();
        output.WriteLine($"Perseverance : {moved:0.0} m en 15 s, roues au sol {v.GroundedWheels}, commande {game.CanControl}");
        Assert.True(game.CanControl, "Perseverance doit joindre la Terre depuis Mars");
        Assert.False(v.Crashed);
        Assert.True(moved > 5.0);
    }
}
