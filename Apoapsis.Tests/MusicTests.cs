using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Choix du morceau d'ambiance selon la vue et le corps du vaisseau.</summary>
public class MusicTests
{
    [Fact]
    public void Track_Follows_View_And_Body()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("csm_essai"));

        game.View = ViewMode.Menu;
        Assert.Equal(Music.Menu, Music.Track(game));
        // Centre de mission : assis dans la salle du centre spatial (s'il est installé).
        if (game.EnterMissionControl())
        {
            Assert.Equal(ViewMode.Flight, game.View);
            Assert.Equal(Music.MissionControl, Music.Track(game));
            Assert.True(game.Launch("csm_essai"));
            game.Update(0.02);   // de retour dans un vaisseau : plus au pupitre
            Assert.Null(game.CentreSeat);
        }

        game.View = ViewMode.Flight;
        Assert.Equal("earth", game.Vessel.RefBody.Id);
        Assert.Equal(Music.Earth, Music.Track(game));
        game.Vessel.AltitudeM = 200_000e3;
        Assert.Equal(Music.Moon, Music.ForVessel(game.Vessel));

        game.Vessel.RefBody = game.System.Bodies["moon"];
        Assert.Equal(Music.Moon, Music.ForVessel(game.Vessel));
        game.Vessel.RefBody = game.System.Bodies["mars"];
        Assert.Equal(Music.DeepSpace, Music.ForVessel(game.Vessel));
    }
}
