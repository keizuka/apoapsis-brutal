using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

public class NasaModelsTests
{
    [Fact]
    public void Lunar_Module_Ascent_Stage_Leaves_The_Descent_Stage()
    {
        var game = new Apoapsis.Game.Game();
        var entry = Craft.Catalog().First(c => c.Id == "apollo_lm");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        v.RefBody = game.System.GetBody("moon")!;
        v.CurrentStage = v.MaxStage + 1;
        v.ActivateNextStage();
        Assert.Contains(v.ActiveEngines, e => e.Part.Id == "apollo_lm_descente");
        Assert.DoesNotContain(v.ActiveEngines, e => e.Part.Id == "apollo_lm_remontee");

        while (v.CurrentStage > 0 && v.Parts.Any(p => p.Id == "apollo_lm_descente"))
            v.ActivateNextStage();
        Assert.DoesNotContain(v.Parts, p => p.Id == "apollo_lm_descente");
        Assert.Contains(v.Parts, p => p.Id == "apollo_lm_remontee");
        Assert.Contains(v.ActiveEngines, e => e.Part.Id == "apollo_lm_remontee");
        Assert.True(v.IsCrewed);
    }

    [Theory]
    [InlineData("station_iss")]
    [InlineData("hubble")]
    public void Nasa_Craft_Loads(string id)
    {
        var entry = Craft.Catalog().First(c => c.Id == id);
        Assert.NotNull(Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded()));
    }
}
