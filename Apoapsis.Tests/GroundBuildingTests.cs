using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Bâtiments au sol des modules de colonie : un module posé seul est dessiné en bâtiment (dalle enfoncée sous le
/// niveau de pose, taille raisonnable) ; dans un plan à plusieurs pièces, il garde son modèle empilable d'atelier.
/// </summary>
public class GroundBuildingTests(ITestOutputHelper output)
{
    [Fact]
    public void Every_Colony_Module_Has_A_Building_On_Its_Pad()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var modules = catalog.Templates.Values.Where(p => Apoapsis.Game.Game.Groundable(p) && p.Module("rail_station") is null
                                                          && p.Pattern is not ("dome" or "abri" or "aire" or "ascenseur" or "catapulte" or "berceau" or "gare" or "depot"))
            .ToList();
        Assert.NotEmpty(modules);
        foreach (var p in modules)
        {
            var building = PartModel.ForGround(p);
            Assert.True(building is not null, $"{p.Id} ({p.Pattern}) n'a pas de bâtiment au sol");
            var low = building!.Positions.Min(x => x.Y);
            var extent = building.Extent();
            output.WriteLine($"{p.Id,-30} {building.Positions.Count,6} sommets, bas {low + p.Height * 0.5:0.00} m, rayon {extent:0.0} m");
            // La dalle descend de 0,6 m sous le niveau de pose (elle suit une pente douce), pas davantage.
            Assert.InRange(low + p.Height * 0.5, -0.61, -0.59);
            Assert.InRange(extent, 4.0, 16.0);
            Assert.InRange(building.Positions.Count, 200, 60_000);
        }
    }

    [Fact]
    public void Only_A_Lone_Landed_Module_Is_Drawn_As_A_Building()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        // Base livrée par une fusée (plusieurs pièces) : modules d'atelier.
        Assert.True(game.Vessel.Parts.Count > 1);
        Assert.False(PartModel.StandsAlone(game.Vessel));
        var plant = game.Vessel.Parts.FirstOrDefault(p => p.Id == "usine_u1");
        if (plant is not null)
            Assert.Same(PartModel.For(plant), PartModel.Shown(game.Vessel, plant));

        // Posé seul : bâtiment.
        var frame = BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
        var here = frame.ToBody(game.Vessel.Position);
        var east = DVec3.UnitY.Cross(here.Normalized()).Normalized();
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["usine_u1"], "", here + east * 60.0, 0.0));
        var lone = game.Others.Last();
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        Assert.True(PartModel.StandsAlone(lone));
        Assert.Same(PartModel.ForGround(lone.Parts[0]), PartModel.Shown(lone, lone.Parts[0]));
        // Chantier : le bâtiment monte, échafaudé, jusqu'en haut.
        Assert.NotEmpty(PartModel.BuiltUpTo(lone, DVec3.UnitY, 0.5).Positions);
    }

    /// <summary>On ne traverse pas un bâtiment : un rover mis dans le hall de l'usine en ressort, et ne passe pas le mur en roulant dessus.</summary>
    [Fact]
    public void Rover_Cannot_Drive_Through_A_Building()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        var frame = BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
        var here = frame.ToBody(game.Vessel.Position);
        var east = DVec3.UnitY.Cross(here.Normalized()).Normalized();
        var north = here.Normalized().Cross(east);
        Assert.Equal("", game.PlaceStructure(game.Catalog.Templates["usine_u1"], "", here + north * 80.0, 0.0));
        var plant = game.Others.Last();
        Assert.Equal("", game.SpawnVehicle(Craft.Catalog().First(c => c.Id == "rover_mule").Craft, here + north * 50.0, 90.0));
        var rover = game.Others.Last();
        game.SwitchTo(rover);
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        var building = PartModel.BuildingOf(plant, plant.Parts[0])!;
        Assert.NotEmpty(building.Solids);
        var part = plant.Parts[0];
        DVec3 Local() => (plant.Attitude * part.Rotation).RotateInverse(rover.Position - (plant.Position + plant.Attitude.Rotate(part.Position - plant.CenterOfMassLocal)));
        bool Inside() => building.Solids.Any(b => Local() is var l && l.X > b.Min.X && l.X < b.Max.X && l.Z > b.Min.Z && l.Z < b.Max.Z && l.Y < b.Max.Y && l.Y > b.Min.Y - 2.0);

        // Lancé à 6 m/s vers le hall, pendant 8 s : il s'arrête au mur.
        var toward = (plant.Position - rover.Position);
        toward = (toward - rover.Position.Normalized() * toward.Dot(rover.Position.Normalized())).Normalized();
        var crossed = false;
        for (var t = 0.0; t < 8.0; t += 0.02)
        {
            rover.Velocity = Vessel.SurfaceVelocity(rover.RefBody, rover.Position) + toward * 6.0;
            game.Update(0.02);
            crossed |= Inside();
        }
        output.WriteLine($"rover à {(rover.Position - plant.Position).Length():0.0} m du centre de l'usine");
        Assert.False(crossed, "le rover est entré dans le hall");
        Assert.True((rover.Position - plant.Position).Length() < 25.0, "le rover devait atteindre le mur");
    }

    /// <summary>Colons visibles : une colonie fondée et habitée a des portes où passer, et ses colons marchent de l'une à l'autre.</summary>
    [Fact]
    public void Colonists_Walk_Between_Doors()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("rover_mule"));
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        output.WriteLine(string.Join(" ; ", game.Showcase("colonie")));
        for (var t = 0.0; t < 5.0; t += 0.02)
            game.Update(0.02);
        var anchor = game.Others.First(o => o.Parts[0].Id == "colonie_ancre");
        output.WriteLine($"colons {game.ColonyCrew(anchor)}, portes {game.WalkerStops(anchor).Count}");
        Assert.True(game.ColonyCrew(anchor) > 0);
        var stops = game.WalkerStops(anchor);
        Assert.True(stops.Count >= 3, "portes de l'Ancre et de l'usine");
        Assert.True(stops[0].Door);
        output.WriteLine($"arrêts : {stops.Count} dont {stops.Count(s => !s.Door)} au travail");
        // Le rover à cabine garé près de l'Ancre : les colons y montent (arrêt où l'on entre, à côté du rover).
        var frame = BodyFrame.At(anchor.RefBody, game.System.Ut);
        var rover = frame.ToBody(game.Vessel.Position);
        var atRover = stops.Where(s => (s.At - rover).Length() < game.Vessel.BoundingRadius + 4.0).ToList();
        Assert.NotEmpty(atRover);
        Assert.All(atRover, s => Assert.True(s.Door));
        // À la première porte : il entre (visible une seconde et demie), reste dedans, ressort, puis marche vers la suivante.
        Assert.False(Apoapsis.Game.Game.WalkerAt(stops, 0, 1.0).Walking);
        Assert.False(Apoapsis.Game.Game.WalkerAt(stops, 0, 1.0).Inside);
        Assert.True(Apoapsis.Game.Game.WalkerAt(stops, 0, 10.0).Inside);
        var (at, _, walking, inside) = Apoapsis.Game.Game.WalkerAt(stops, 0, Apoapsis.Game.Game.DoorPause + 1.0);
        Assert.True(walking);
        Assert.False(inside);
        Assert.InRange((at - stops[0].At).Length(), 0.5, 1.6);
    }

    /// <summary>Teinte du sol selon l'astre, éclairage à part (et sa version de secours), faisceau des projecteurs, aperçu des pièces.</summary>
    [Fact]
    public void Buildings_Follow_Their_Body_And_Light_Up()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var anchor = catalog.Templates["colonie_ancre"];
        var moon = PartModel.ForGround(anchor, "moon")!;
        var mars = PartModel.ForGround(anchor, "mars")!;
        Assert.NotSame(moon, mars);
        Assert.NotEqual(moon.Colors[0], mars.Colors[0]); // la dalle (premiers sommets) prend la teinte de l'astre
        Assert.NotNull(moon.Lit);
        Assert.Equal(moon.Lit!.Positions.Count, moon.LitRed!.Positions.Count);
        Assert.All(moon.LitRed.Colors, c => Assert.Equal(moon.LitRed.Colors[0], c));
        Assert.True(moon.Footprint() > 5.0);
        Assert.Equal(2, moon.Doors.Count); // les deux sas

        var light = catalog.Templates["projecteur"].Module<LightModule>();
        Assert.NotNull(light);
        Assert.Equal(150.0, light!.Range);
        Assert.Equal(28.0, light.Angle);

        var image = PartThumbnail.Render(moon, 96);
        var lit = 0;
        for (var k = 0; k < image.Rgba.Length; k += 4)
            if (image.Rgba[k] != 22 || image.Rgba[k + 1] != 26)
                lit++;
        output.WriteLine($"aperçu : {lit} pixels sur {96 * 96}");
        Assert.InRange(lit, 96 * 96 / 10, 96 * 96 * 9 / 10);
    }

    /// <summary>Les sas s'ouvrent quand un colon arrive devant, restent fermés sinon.</summary>
    [Fact]
    public void Doors_Open_When_A_Colonist_Comes()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("rover_mule"));
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        game.Showcase("colonie");
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        var anchor = game.Others.First(o => o.Parts[0].Id == "colonie_ancre");
        var door = game.WalkerStops(anchor).First(s => s.Door).At;
        Assert.Empty(game.DoorsNear(anchor, []));
        Assert.Single(game.DoorsNear(anchor, [door + door.Normalized().AnyPerpendicular().Normalized() * 1.0]));
        Assert.Empty(game.DoorsNear(anchor, [door + door.Normalized().AnyPerpendicular().Normalized() * 8.0]));
    }
}
