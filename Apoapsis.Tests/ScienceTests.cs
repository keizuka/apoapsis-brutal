using Apoapsis.Core;
using Xunit;

namespace Apoapsis.Tests;

public class ScienceTests
{
    [Fact]
    public void Measures_Are_Unique_Per_Situation_And_Transmitted_Over_The_Network()
    {
        var game = new Apoapsis.Game.Game();
        game.StartCareer();
        var v = game.Vessel;
        var thermo = game.Catalog.Create("thermometre_t1")!;
        var baro = game.Catalog.Create("barometre_b1")!;
        foreach (var p in new[] { thermo, baro })
        {
            p.Parent = v.Parts[0];
            v.Parts[0].Children.Add(p);
            v.Parts.Add(p);
        }
        v.Rebuild();
        for (var t = 0.0; t < 2.0; t += 1.0 / 30.0)
            game.Update(1.0 / 30.0);

        Assert.Equal("proche", game.Situation);
        game.Measure(thermo.Module<ScienceModule>()!);
        game.Measure(thermo.Module<ScienceModule>()!); // déjà faite
        game.Measure(baro.Module<ScienceModule>()!);   // pas d'air en orbite
        Assert.Single(v.ScienceData);

        // Attendre (en accéléré) le passage au-dessus d'une station sol.
        game.System.WarpIndex = 3;
        for (var i = 0; i < 20_000 && !game.CanTransmit; i++)
            game.Update(1.0 / 30.0);
        game.System.WarpIndex = 0;
        var funds = game.Missions.Funds;
        Assert.True(game.CanTransmit, "liaison avec le sol attendue en moins d'une orbite");
        var points = game.Transmit();
        Assert.Equal(Science.Value("thermometre", v.RefBody, "proche"), points);
        Assert.Empty(v.ScienceData);
        Assert.Equal(funds + points * Apoapsis.Game.Game.CreditsPerScience, game.Missions.Funds, 3);

        // Plus rien à gagner au même endroit.
        game.Measure(thermo.Module<ScienceModule>()!);
        Assert.Empty(v.ScienceData);
    }
}
