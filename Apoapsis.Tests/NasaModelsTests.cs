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

    [Fact]
    public void Iss_Modules_Dock_Into_The_Same_Frame_As_The_Complete_Station()
    {
        var catalog = PartCatalog.LoadEmbedded();
        Vessel Build(string id) => Vessel.FromCraft(Craft.Catalog().First(c => c.Id == id).Craft, catalog)!;
        var game = new Apoapsis.Game.Game();
        var earth = game.System.GetBody("earth")!;
        var station = Build("iss_depart");
        var destiny = Build("iss_destiny");
        station.RefBody = destiny.RefBody = earth;
        station.Position = new DVec3(earth.Radius + 400e3, 0, 0);
        station.Attitude = DQuat.FromAxisAngle(new DVec3(0, 1, 0), 0.3);
        // Destiny arrive tournée de 20° en roulis par rapport à la station.
        var mine = station.Ports.Single(p => station.PortAxis(p).Dot(station.Attitude.Rotate(new DVec3(-1, 0, 0))) > 0.9);
        var theirs = destiny.Ports.Single(p => destiny.PortAxis(p).Dot(new DVec3(1, 0, 0)) > 0.9);
        destiny.Attitude = DQuat.FromAxisAngle(station.PortAxis(mine), 0.35) * station.Attitude;
        destiny.Position = station.PortFace(mine) - destiny.Attitude.Rotate(Vessel.PortFaceLocal(theirs) - destiny.CenterOfMassLocal);
        station.Merge(mine, destiny, theirs);

        // Les deux modules gardent leurs places relatives de la station complète.
        var full = Build("station_iss");
        Part Find(Vessel v, string id) => v.Parts.First(p => p.Id == id);
        var expected = Find(full, "iss_destiny").Position - Find(full, "iss_unity").Position;
        var got = Find(station, "iss_destiny").Position - Find(station, "iss_unity").Position;
        Assert.True((expected - got).Length() < 0.05, $"écart {(expected - got).Length():0.000} m");
        var rel = Find(station, "iss_destiny").Rotation.Conjugate() * Find(station, "iss_unity").Rotation;
        Assert.True(Math.Abs(rel.W) > 0.9999, "le roulis devrait être recalé");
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

public class RoverTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Lunar_Rover_Deploys_From_The_Lm_And_Drives()
    {
        var game = new Apoapsis.Game.Game();
        game.LaunchBody = game.System.GetBody("moon");
        game.LaunchHeight = 0.0;
        Assert.True(game.Launch("apollo_lm_lrv"));
        var lm = game.Vessel;
        for (var t = 0.0; t < 15.0 && !lm.Landed; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(game.CanDeployRover);
        var rover = game.DeployRover()!;
        Assert.False(game.CanDeployRover);
        Assert.Equal(0, rover.Parts.Sum(p => p.Crew));

        while (game.Vessel != rover)
            game.SwitchVessel(1);
        for (var t = 0.0; t < 4.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.False(rover.Crashed);
        var start = rover.Position - lm.Position;
        for (var t = 0.0; t < 10.0; t += 1.0 / 50.0)
        {
            rover.DriveInput = 1.0;
            rover.Brakes = false;
            game.Update(1.0 / 50.0);
        }
        var moved = (rover.Position - lm.Position - start).Length();
        var speed = (rover.Velocity - Vessel.SurfaceVelocity(rover.RefBody, rover.Position)).Length();
        output.WriteLine($"roulé {moved:0.0} m, {speed:0.0} m/s, roues au sol {rover.GroundedWheels}");
        Assert.False(rover.Crashed);
        Assert.True(moved > 8.0, $"seulement {moved:0.0} m");
        Assert.True(speed < 6.0);
    }
}
