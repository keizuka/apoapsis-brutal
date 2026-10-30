using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Tutoriels guidés : chacun prépare son vol, et ses étapes avancent quand elles sont remplies.</summary>
public class TutorialTests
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
}
