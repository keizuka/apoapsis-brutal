using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Colonies : gisements, extraction, conversion, trou dans le terrain, fondation, chantier.</summary>
public class ColonyTests(ITestOutputHelper output)
{
    [Fact]
    public void Deposits_Follow_Latitude_And_Body()
    {
        var game = new Apoapsis.Game.Game();
        var moon = game.System.GetBody("moon")!;
        var mars = game.System.GetBody("mars")!;
        var equator = Deposits.At(moon, new DVec3(1, 0, 0), null);
        var pole = Deposits.At(moon, new DVec3(0.05, -1, 0.05), null);
        Assert.Equal(0.0, equator[Resources.Ice]);
        Assert.True(equator[Resources.Regolith] > 0.3);
        Assert.True(Deposits.At(mars, new DVec3(0, 1, 0), null)[Resources.Ice] > 0.5, "calotte polaire martienne");
        Assert.True(pole[Resources.Helium3] < 1e-4);
        output.WriteLine($"pôle sud lunaire : glace {pole[Resources.Ice] * 100:0.0} %");
    }

    [Fact]
    public void Lunar_Base_Mines_Converts_Digs_And_Builds()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 4.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var v = game.Vessel;
        Assert.True(v.Landed, "la base doit être posée");
        Assert.Equal("", game.Found("Tranquillité"));
        Assert.Single(game.Colonies);

        // Dix heures en accéléré : extraction, fonderie, trou sous les foreuses.
        var field = game.GroundFor(v.RefBody)!.Field;
        var editsBefore = field.Edits().Count();
        game.System.WarpIndex = 3;
        for (var i = 0; i < 400 && game.System.Ut < 10.0 * 3600.0 + 4.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;

        var regolith = ColonyEconomy.Available(v, Resources.Regolith);
        var materials = ColonyEconomy.Available(v, Resources.Materials);
        output.WriteLine($"régolithe {regolith:0} kg, métaux {ColonyEconomy.Available(v, Resources.Metals):0} kg, matériaux {materials:0} kg, glace {ColonyEconomy.Available(v, Resources.Ice):0} kg");
        Assert.True(regolith + materials > 1000.0, "les foreuses doivent remplir les stocks");
        Assert.True(materials > 100.0, "l'usine doit produire des matériaux");
        Assert.True(field.Edits().Count() > editsBefore, "les foreuses doivent creuser le terrain");
        Assert.True(v.Landed, "la base reste posée");

        // Chantier : un petit atterrisseur, payé en matériaux, posé à côté.
        ColonyEconomy.Add(v, Resources.Materials, 10_000.0);
        var lander = Craft.Catalog().First(c => c.Id == "selene_lm").Craft;
        var stock = ColonyEconomy.Available(v, Resources.Materials);
        Assert.Equal("", game.BuildAt(v, lander));
        Assert.NotEqual(v, game.Vessel);
        Assert.Contains(v, game.Others);
        Assert.True(ColonyEconomy.Available(v, Resources.Materials) < stock);
        Assert.True((game.Vessel.Position - v.Position).Length() < 200.0);
    }
}
