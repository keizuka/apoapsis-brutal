using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Le centre de mission est la salle vitrée du centre de contrôle du centre spatial (l'ancienne
/// salle à part n'existe plus) : on y arrive assis au poste FLIGHT, le vaisseau reste dans la partie.
/// </summary>
public class MissionCentreTests
{
    [Fact]
    public void Mission_Control_Seats_The_Player_In_The_Space_Centre_Room()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        var rocket = game.Vessel;
        if (game.CenterOf() is null)
            return;   // centre spatial absent (paquet de données) : rien à vérifier

        Assert.True(game.EnterMissionControl());
        Assert.Equal(ViewMode.Flight, game.View);
        Assert.True(game.IsEva);
        Assert.Same(Apoapsis.Game.Game.Civilian, game.Vessel.Avatar);
        Assert.Equal("FLIGHT", game.CentreSeat?.Role);
        Assert.Contains(rocket, game.Others);
        Assert.NotNull(game.CentreSeatView());
        Assert.Equal(1.0, game.ControlRoomPresence());
        Assert.Equal("Aurore", game.Control.Tracked(game).Name);   // pas le visiteur à pied

        // La fusée quittée juste après son lancement reste debout sur le pas, à portée de Kourou.
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        Assert.False(rocket.Crashed);
        Assert.True(MissionControl.HasSignal(game, rocket));

        // Debout (H) : dans la salle, devant le pupitre qu'on vient de quitter.
        game.StandUpFromCentreDesk();
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        Assert.True(game.ControlRoomPresence() > 0.99, "debout dans la salle");
        Assert.Equal("FLIGHT", game.CentreDeskInFront()?.Role);

        // Un autre poste ; puis retour au vaisseau : on quitte le pupitre.
        Assert.True(game.EnterMissionControl("FIDO"));
        Assert.Equal("FIDO", game.CentreSeat?.Role);
        for (var i = 0; i < 50 && game.Vessel != rocket; i++)
            game.SwitchVessel(1);
        Assert.Same(rocket, game.Vessel);
        game.Update(0.02);
        Assert.Null(game.CentreSeat);
    }
}
