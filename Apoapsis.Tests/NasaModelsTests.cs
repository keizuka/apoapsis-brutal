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

public class EvaTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Astronaut_Steps_Out_On_The_Moon_Walks_And_Boards_Again()
    {
        var game = new Apoapsis.Game.Game();
        var moon = game.System.GetBody("moon")!;
        // LM posé sur la Lune (départ au sol).
        game.LaunchBody = moon;
        game.LaunchHeight = 0.0;
        Assert.True(game.Launch("apollo_lm"));
        var lm = game.Vessel;
        for (var t = 0.0; t < 15.0 && !lm.Landed; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(lm.Landed, "le LM doit être posé");

        var crewBefore = lm.Parts.Sum(p => p.Crew);
        Assert.True(game.StartEva());
        Assert.True(game.IsEva);
        Assert.Equal(crewBefore - 1, lm.Parts.Sum(p => p.Crew));
        var astronaut = game.Vessel;
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.False(astronaut.Crashed);

        // Drapeau et échantillon.
        Assert.True(game.PlantFlag());
        var flag = Assert.Single(game.Others, o => o.Name.StartsWith("Drapeau"));
        Assert.True(game.CollectSample());
        Assert.False(game.CollectSample()); // même cellule
        var oxygen = astronaut.Parts[0].Module<SuitModule>()!.Oxygen;
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(astronaut.Parts[0].Module<SuitModule>()!.Oxygen < oxygen);
        Assert.False(flag.Crashed);
        Assert.Contains("moon", game.Missions.Flags);
        var start = astronaut.Position - lm.Position; // la Lune tourne : on mesure par rapport au LM

        // Marche 5 s vers l'avant.
        for (var t = 0.0; t < 5.0; t += 1.0 / 50.0)
        {
            astronaut.Translate = new DVec3(0, 1, 0);
            game.Update(1.0 / 50.0);
        }
        astronaut.Translate = DVec3.Zero;
        var walked = (astronaut.Position - lm.Position - start).Length();
        output.WriteLine($"marché {walked:0.0} m");
        Assert.False(astronaut.Crashed);
        Assert.InRange(walked, 3.0, 12.0);

        // Retour vers le LM puis à bord.
        for (var t = 0.0; t < 6.0 && game.BoardableShip() is null; t += 1.0 / 50.0)
        {
            astronaut.Translate = new DVec3(0, -1, 0);
            game.Update(1.0 / 50.0);
        }
        Assert.True(game.Board());
        Assert.Same(lm, game.Vessel);
        Assert.Equal(crewBefore, lm.Parts.Sum(p => p.Crew));
        Assert.Single(lm.Samples);
        Assert.DoesNotContain(game.Others, o => o == astronaut);
    }
}
