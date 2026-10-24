using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

public class CareerTests
{
    [Fact]
    public void Career_Charges_Launches_Locks_Parts_And_Recovers()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        game.StartCareer();
        var funds = game.Missions.Funds;

        // L'Aurore utilise des pièces encore verrouillées : refusée, rien n'est payé.
        Assert.False(game.Launch("aurore"));
        Assert.Equal(funds, game.Missions.Funds);

        // Le Faucon (pièces de départ) se paie.
        var faucon = Craft.Catalog().First(c => c.Id == "faucon").Craft;
        var cost = game.CostOf(faucon);
        Assert.Equal("", game.CareerRefusal(faucon));
        Assert.True(game.Launch("faucon"));
        Assert.Equal(funds - cost, game.Missions.Funds, 3);

        // Posé sur Terre : récupération à 80 %.
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(game.CanRecover);
        Assert.True(game.Recover());
        Assert.Equal(funds - cost * 0.2, game.Missions.Funds, 0);
        Assert.False(game.CanRecover);

        // Les contrats débloquent les pièces.
        game.Missions.Done.UnionWith(["saut", "karman"]);
        Assert.Equal("", game.CareerRefusal(Craft.Catalog().First(c => c.Id == "mistral_retour").Craft));
    }
}
