using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Animations et effets : flammes selon l'ergol, roues qui tournent et marquent le sol, grue à caisses,
/// attaches du pas de tir, séparations, inverseurs de poussée.</summary>
public class AnimationTests(ITestOutputHelper output)
{
    private static void Run(Apoapsis.Game.Game game, double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.02)
            game.Update(0.02);
    }

    [Fact]
    public void Each_Engine_Has_The_Flame_Of_Its_Propellants()
    {
        var catalog = PartCatalog.LoadEmbedded();
        string Plume(string id) => catalog.Templates[id].Module<EngineModule>()!.PlumeKind;
        Assert.Equal("kerolox", Plume("saturn_s1c"));
        Assert.Equal("hydrolox", Plume("saturn_s4b"));
        Assert.Equal("hydrolox", Plume("navette_ssme"));
        Assert.Equal("hypergolique", Plume("apollo_sm"));
        Assert.Equal("solide", Plume("navette_srb"));
        Assert.Equal("reacteur", Plume("jet_martinet"));
    }

    [Fact]
    public void Rover_Wheels_Turn_And_Leave_Tracks_On_The_Moon()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("rover_mule"));
        Run(game, 1.0);
        var v = game.Vessel;
        var spins = v.Wheels.Select(w => w.Spin).ToArray();
        for (var t = 0.0; t < 8.0; t += 0.02)
        {
            v.DriveInput = 1.0;
            game.Update(0.02);
        }
        output.WriteLine($"{game.TrackCount} empreintes, roue {spins[0]:0.00} → {v.Wheels.First().Spin:0.00} rad");
        Assert.Contains(v.Wheels, w => Math.Abs(w.Spin - spins[0]) > 0.5);
        Assert.True(game.TrackCount > 20, $"{game.TrackCount} empreintes seulement");
    }

    [Fact]
    public void Crane_Hooks_A_Crate_Carries_It_And_Sets_It_Down()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("rover_grue"));
        Run(game, 1.0);
        var rover = game.Vessel;
        var (index, crane) = Apoapsis.Game.Game.CraneOf(rover)!.Value;
        var hook = Apoapsis.Game.Game.HookPosition(rover, index, crane);
        var frame = BodyFrame.At(rover.RefBody, game.System.Ut);
        var crate = new Apoapsis.Game.Game.GroundCrate("c1", rover.RefBody.Id, frame.ToBody(hook.Normalized() * rover.RefBody.Radius), Resources.Materials, 25.0);
        game.GroundCrates.Add(crate);
        Assert.Single(game.CrateCandidates(rover));
        var mass = rover.Mass;
        Assert.Equal("", game.HookCrate(rover, crate));
        Assert.Empty(game.GroundCrates);
        Assert.InRange(rover.Mass - mass, 24.0, 26.0);
        Assert.Equal("", game.ReleaseCrate(rover));
        Assert.Single(game.GroundCrates);
        Assert.InRange(Math.Abs(rover.Mass - mass), 0.0, 1.0);
    }

    [Fact]
    public void Hold_Down_Arms_Keep_The_Saturn_V_On_The_Pad_Two_Seconds()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("saturn_v"));
        Run(game, 2.0);
        var v = game.Vessel;
        var start = v.Position.Length();
        v.Throttle = 1.0;
        Run(game, 1.5);
        Assert.True(game.MissionStart >= 0.0);
        Assert.InRange(v.Position.Length() - start, -0.05, 0.05); // tenu
        Run(game, 4.0);
        Assert.True(v.Position.Length() - start > 1.0, "libéré, il monte");
        Assert.False(v.Crashed);
    }

    [Fact]
    public void Separations_Fire_Retros_And_Tumble_The_Interstage()
    {
        var game = new Apoapsis.Game.Game();
        game.LaunchBody = game.System.GetBody("earth");
        game.LaunchHeight = 200e3;
        Assert.True(game.Launch("saturn_v"));
        game.Stage(); // S-IC
        Run(game, 0.2);
        var s1c = game.Debris.Single(d => d.Parts.Any(p => p.Id == "saturn_s1c"));
        Assert.Equal(8, game.TransientFlames(s1c));          // rétrofusées
        Assert.Equal(4, game.TransientFlames(game.Vessel));  // moteurs de tassement du S-II
        Assert.True((s1c.Velocity - game.Vessel.Velocity).Dot(game.Vessel.Nose) < -1.0, "les rétrofusées freinent le S-IC");
        Run(game, 3.5);
        Assert.Equal(0, game.TransientFlames(s1c));
        Assert.Equal(0, game.TransientFlames(game.Vessel));
        game.Stage(); // interétage
        Run(game, 0.2);
        var ring = game.Debris.Single(d => d.Parts.Any(p => p.Id == "saturn_interetage"));
        Assert.True(ring.AngularVelocity.Length() > 0.1, "l'interétage tourne");
        game.Stage(); // tour de sauvetage
        Run(game, 3.0);
        var les = game.Debris.Single(d => d.Parts.Any(p => p.Id == "apollo_les"));
        Assert.True((les.Position - game.Vessel.Position).Length() > 30.0, "la tour s'est éloignée sur son moteur");
        Assert.Contains(game.Vessel.Parts, p => p.Id == "saturn_s4b");
    }

    [Fact]
    public void Thrust_Reversers_Push_A_Landed_Plane_Backwards()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("faucon"));
        Run(game, 1.0);
        var v = game.Vessel;
        v.SpeedBrakeCommand = 1.0;
        v.Throttle = 1.0;
        output.WriteLine($"avion {v.IsAircraft}, roues {v.GroundedWheels}, posé {v.Landed}, contacts {v.ContactCount}, radar {game.RadarAltitude:0.0}, site {game.Site?.Name}");
        Assert.True(v.ThrustReversed);
        Run(game, 6.0);
        var along = (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Dot(v.Nose);
        output.WriteLine($"vitesse le long du nez : {along:0.0} m/s");
        Assert.True(along < -0.5, "les inverseurs tirent l'avion vers l'arrière");
    }

    /// <summary>CM : les cinq hublots (deux de rendez-vous, deux latéraux, celui de l'écoutille) passent en verre transparent.</summary>
    [Fact]
    public void Command_Module_Windows_Are_Glass()
    {
        var part = PartCatalog.LoadEmbedded().Create("apollo_cm")!;
        var hull = Apoapsis.Game.Models.ModelJoints.Split(part)!.Value.Base;
        var glazed = Apoapsis.Game.CmWindows.Of(hull);
        Assert.NotNull(glazed.Glass);
        Assert.Equal(Apoapsis.Game.PartModel.Mat.Canopy, glazed.Glass!.Material);
        var panes = Apoapsis.Game.CmWindows.Panes(hull);
        Assert.Equal(5, panes.Count);
        // Toutes du côté de l'équipage (−Z), tournées vers le dehors.
        Assert.All(panes, p => Assert.True(p.Center.Z < -0.5 && p.Normal.Dot(new DVec3(p.Center.X, 0.0, p.Center.Z)) > 0.0));
        Assert.Equal(hull.Indices.Count, glazed.Indices.Count + glazed.Glass.Indices.Count);
    }

    /// <summary>LM : l'échelle de la jambe avant, du premier barreau au porche sous l'écoutille.</summary>
    [Fact]
    public void Lunar_Module_Ladder_Runs_Up_The_Front_Leg()
    {
        var part = PartCatalog.LoadEmbedded().Create("apollo_lm_descente")!;
        var ladder = Apoapsis.Game.LmLegs.Ladder(Apoapsis.Game.Models.ModelLibrary.ForPart(part)!);
        Assert.NotNull(ladder);
        var (foot, top, outward) = ladder!.Value;
        Assert.True(outward.X > 0.99); // côté des hublots et de l'écoutille
        Assert.True(top.Y - foot.Y > 1.0);
        Assert.True(foot.X > top.X); // la jambe s'écarte vers le bas
    }
}
