using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Éditeur de surface : poser une pièce au sol, déplacer, tourner, démolir ; lignes ; couper une partie de voie.</summary>
public class SurfaceEditorTests(ITestOutputHelper output)
{
    private static Apoapsis.Game.Game Moon()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        return game;
    }

    private static DVec3 Ground(Apoapsis.Game.Game game, double east, double north)
    {
        var basis = game.Vessel;
        var field = game.GroundFor(basis.RefBody)!.Field;
        var here = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        var e = DVec3.UnitY.Cross(here).Normalized();
        var n = here.Cross(e);
        var dir = (here + e * (east / basis.RefBody.Radius) + n * (north / basis.RefBody.Radius)).Normalized();
        return dir * (field.Radius + field.Height(dir));
    }

    private static DVec3 At(Apoapsis.Game.Game game, Vessel v) => BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position);

    [Fact]
    public void Modules_Are_Placed_Moved_Turned_And_Demolished()
    {
        var game = Moon();
        Assert.Contains(game.GroundParts(), p => p.Id == "usine_u1");
        Assert.DoesNotContain(game.GroundParts(), p => p.Radial);
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["usine_u1"], "Usine nord", Ground(game, 0.0, 120.0), 0.0));
        var plant = game.Others.Last();
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["conteneur_materiaux"], "Stock", Ground(game, 20.0, 120.0), 0.0));
        var store = game.Others.Last();
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        Assert.True(plant.Landed);
        Assert.Contains(plant, game.Structures());
        Assert.Equal("Module", Apoapsis.Game.Game.Kind(plant));

        // Déplacer de 60 m, tourner de 90° : sa verticale ne bouge pas.
        var up = plant.Attitude.Rotate(DVec3.UnitY);
        Assert.Equal("", game.MoveStructure(plant, Ground(game, 60.0, 120.0)));
        Assert.InRange((At(game, plant) - Ground(game, 60.0, 120.0)).Length(), 0.0, 5.0);
        var side = plant.Attitude.Rotate(DVec3.UnitX);
        Assert.Equal("", game.RotateStructure(plant, 90.0));
        Assert.True(plant.Attitude.Rotate(DVec3.UnitY).Dot(At(game, plant).Normalized() is var u ? BodyFrame.At(plant.RefBody, game.System.Ut).ToInertial(u) : u) > 0.99);
        Assert.InRange(Math.Abs(plant.Attitude.Rotate(DVec3.UnitX).Dot(side)), 0.0, 0.05);

        // Démolir : le tuyau qui y arrive part avec.
        Assert.Equal("", game.Link(plant, store, LinkKind.Pipe));
        Assert.Single(game.Links);
        Assert.Equal("", game.Demolish(plant));
        Assert.DoesNotContain(plant, game.Others);
        Assert.Empty(game.Links);
        Assert.NotEqual("", game.Demolish(game.Vessel));
    }

    [Fact]
    public void Lines_Are_Listed_And_Part_Of_A_Track_Is_Removed()
    {
        var game = Moon();
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Ouest", Ground(game, 200.0, -100.0), 0.0));
        var west = game.Others.Last();
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Est", Ground(game, 5_000.0, 3_000.0), 0.0, fromMap: true));
        var east = game.Others.Last();
        Assert.Equal("", game.LinkStations(west, east));
        var lines = game.TrackLines();
        output.WriteLine($"{lines.Count} ligne(s), {game.Tracks.Count} tronçons, {game.Junctions.Count} jalons");
        Assert.Single(lines);
        Assert.Equal(game.Tracks.Count, lines[0].Count);

        // Passer la ligne à grande vitesse, puis couper 300 m au milieu du plus long tronçon : deux lignes.
        game.SetHighSpeed(lines[0], true);
        Assert.All(game.Tracks, t => Assert.True(t.HighSpeed));
        var longest = game.Tracks.MaxBy(t => t.Length)!;
        var before = game.Tracks.Sum(t => t.Length);
        Assert.Equal("", game.RemoveTrackPart(longest, longest.Length * 0.5 - 150.0, longest.Length * 0.5 + 150.0));
        output.WriteLine($"après la coupe : {game.TrackLines().Count} lignes, {before - game.Tracks.Sum(t => t.Length):0} m retirés");
        Assert.Equal(2, game.TrackLines().Count);
        Assert.InRange(before - game.Tracks.Sum(t => t.Length), 280.0, 320.0);
        Assert.Null(RailNetwork.Path(game.Tracks, west.Id, east.Id));

        // Démolir une gare emporte ses voies ; supprimer la ligne restante vide le réseau.
        Assert.Equal("", game.Demolish(east));
        game.RemoveLine(game.TrackLines().SelectMany(l => l));
        Assert.Empty(game.Tracks);
        Assert.Empty(game.Junctions);
    }

    /// <summary>Annuler (instantané de l'éditeur de surface) : une structure démolie revient avec son tuyau.</summary>
    [Fact]
    public void Undo_Snapshot_Brings_Back_A_Demolished_Structure()
    {
        var game = Moon();
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["usine_u1"], "Usine", Ground(game, 0.0, 120.0), 0.0));
        var plant = game.Others.Last();
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["conteneur_materiaux"], "Stock", Ground(game, 20.0, 120.0), 0.0));
        var store = game.Others.Last();
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        Assert.Equal("", game.Link(plant, store, LinkKind.Pipe));
        var before = game.SaveState();
        Assert.Equal("", game.Demolish(plant));
        Assert.DoesNotContain(game.Others, o => o.Name == "Usine");
        Assert.True(game.LoadState(before));
        Assert.Contains(game.Others, o => o.Name == "Usine");
        Assert.Single(game.Links);
    }

    /// <summary>Un module de fondation posé seul se gère sans le piloter : on fonde la colonie depuis sa fiche.</summary>
    [Fact]
    public void Placed_Anchor_Founds_A_Colony()
    {
        var game = Moon();
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["colonie_ancre"], "", Ground(game, -80.0, 60.0), 0.0));
        var anchor = game.Others.Last();
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        Assert.True(anchor.Landed);
        Assert.Equal("", game.Found("Tranquillité Sud", anchor));
        Assert.Equal("Tranquillité Sud", anchor.Name);
        Assert.Equal("Colonie", Apoapsis.Game.Game.Kind(anchor));
        Assert.DoesNotContain(game.Vessel.Parts, p => p.Module<ColonyCoreModule>() is { Founded: true } && game.Vessel.Name == "Tranquillité Sud");
    }

    /// <summary>Bac à sable : un rover du catalogue apparaît posé sur ses roues, se pilote et se retire ; pas de train ni en carrière.</summary>
    [Fact]
    public void Sandbox_Spawns_Vehicles()
    {
        var game = Moon();
        var mule = Craft.Catalog().First(c => c.Id == "rover_mule").Craft;
        Assert.Equal("", game.SpawnVehicle(mule, Ground(game, 0.0, -90.0), 90.0));
        var rover = game.Others.Last();
        for (var t = 0.0; t < 3.0; t += 0.02)
            game.Update(0.02);
        output.WriteLine($"rover : {Apoapsis.Game.Game.Kind(rover)}, posé {rover.Landed}, à {(At(game, rover) - Ground(game, 0.0, -90.0)).Length():0.0} m du point");
        Assert.True(rover.Landed);
        Assert.False(rover.Crashed);
        Assert.InRange((At(game, rover) - Ground(game, 0.0, -90.0)).Length(), 0.0, 6.0);
        Assert.Equal("Véhicule", Apoapsis.Game.Game.Kind(rover));
        // Roues en bas : +Z du plan du hangar vers le haut.
        var up = BodyFrame.At(rover.RefBody, game.System.Ut).ToInertial(At(game, rover).Normalized());
        Assert.True(rover.Attitude.Rotate(DVec3.UnitZ).Dot(up) > 0.95);
        Assert.Contains(rover, game.Controllable);
        Assert.Equal("", game.Demolish(rover));

        var train = Craft.Catalog().First(c => c.Id == "train_mixte").Craft;
        Assert.NotEqual("", game.SpawnVehicle(train, Ground(game, 0.0, -90.0), 0.0));
        game.Career = true;
        Assert.NotEqual("", game.SpawnVehicle(mule, Ground(game, 0.0, -90.0), 0.0));
    }

    /// <summary>Pose guidée : refus d'un chevauchement, cap relu, aimantation au cap du voisin (à 90° près) et au mètre.</summary>
    [Fact]
    public void Placement_Refuses_Overlaps_And_Snaps_To_Neighbours()
    {
        var game = Moon();
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["usine_u1"], "", Ground(game, 0.0, 120.0), 30.0));
        var plant = game.Others.Last();
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        Assert.InRange(Math.Abs(game.HeadingOf(plant) - 30.0), 0.0, 0.5);
        var store = game.Catalog.Templates["conteneur_materiaux"];
        Assert.Contains("Trop près", game.PlaceStructure(store, "", Ground(game, 4.0, 120.0), 0.0));
        Assert.Equal("", game.PlacementProblem(store, Ground(game, 25.0, 120.0)));

        // À 18 m environ, cap voulu 100° : aimanté à 120° (30 + 90), point calé au mètre dans les axes de l'usine.
        var (at, heading, anchor) = game.Snap(Ground(game, 11.3, 133.7), 100.0);
        Assert.Same(plant, anchor);
        Assert.InRange(Math.Abs(heading - 120.0), 0.0, 0.01);
        var center = At(game, plant);
        var a = 30.0 * Math.PI / 180.0;
        var up = center.Normalized();
        var east = DVec3.UnitY.Cross(up).Normalized();
        var north = up.Cross(east);
        var ax = east * Math.Cos(a) + north * Math.Sin(a);
        var az = north * Math.Cos(a) - east * Math.Sin(a);
        foreach (var axis in new[] { ax, az })
        {
            var u = (at - center).Dot(axis);
            Assert.InRange(Math.Abs(u - Math.Round(u)), 0.0, 0.05);
        }
        // Loin de tout : rien ne change.
        var far = Ground(game, 400.0, 400.0);
        Assert.Null(game.Snap(far, 77.0).Anchor);
    }
}
