using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Véhicules à roues construits au hangar : roues posées sur les flancs du châssis (essieu
/// latéral, jambe vers le bas) ou dessous, en symétrie miroir ; ils roulent, tournent sans
/// glisser en crabe et sans se renverser.
/// </summary>
public class WheelTests(ITestOutputHelper output)
{
    private static (double X, double Y)? Front(DVec3 p) => (p.X * 20.0, -p.Y * 20.0);

    /// <summary>Châssis C-2 et quatre roues RM-1 (toutes directrices), en miroir.</summary>
    private static Craft Car(PartCatalog catalog, bool side)
    {
        var editor = new CraftEditor(catalog) { Mode = "hangar", Name = "Voiture d'essai", Mirror = true };
        editor.Grab("chassis_c2");
        Assert.True(editor.Place(editor.FindPlacement(DVec3.Zero, DVec3.UnitY, Front, (0, 0))!));
        var c = editor.Root!.Pos;
        foreach (var y in new[] { -1.9, 1.9 })
        {
            editor.Grab("roue_rover");
            var placement = side
                ? editor.FindPlacement(new DVec3(10, c.Y + y, c.Z), -DVec3.UnitX, Front, (0, 0))
                : editor.FindPlacement(new DVec3(0.9, c.Y + y, c.Z - 10), DVec3.UnitZ, Front, (0, 0));
            Assert.Equal(2, placement!.Poses.Count);
            Assert.True(editor.Place(placement));
        }
        return editor.ToCraft();
    }

    /// <summary>Les projecteurs du Mule portent leur module « light » (sinon ni lumière la nuit, ni touche Ù).</summary>
    [Fact]
    public void Rover_Floodlights_Are_Lights()
    {
        var mule = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "rover_mule").Craft, PartCatalog.LoadEmbedded())!;
        Assert.Equal(2, mule.Parts.Count(p => p.Module("light") is not null));
        Assert.True(mule.LightsOn);
    }

    [Theory]
    [InlineData("earth", true)]
    [InlineData("earth", false)]
    [InlineData("moon", true)]
    public void Player_Car_Drives_And_Turns(string body, bool side)
    {
        var game = new Apoapsis.Game.Game();
        if (body == "earth")
            game.Site = LaunchSite.Find("kourou");
        else
        {
            game.LaunchBody = game.System.GetBody(body);
            game.LaunchHeight = 0.0;
        }
        Assert.True(game.Launch(Car(game.Catalog, side)));
        var v = game.Vessel;
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Equal(4, v.GroundedWheels);

        var start = BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position);
        var heading = v.Attitude.Rotate(DVec3.UnitY);
        for (var t = 0.0; t < 15.0; t += 1.0 / 50.0)
        {
            v.RcsOn = false;
            v.DriveInput = 1.0;
            v.UserControl = new DVec3(0, 0, t > 8.0 ? 1.0 : 0.0);   // plein braquage à pleine vitesse
            game.Update(1.0 / 50.0);
        }
        var moved = (BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position) - start).Length();
        var turned = Math.Acos(Math.Clamp(v.Attitude.Rotate(DVec3.UnitY).Dot(heading), -1.0, 1.0)) * 180.0 / Math.PI;
        output.WriteLine($"{body} {(side ? "flancs" : "dessous")} : {moved:0} m, tourné de {turned:0}°, roues au sol {v.GroundedWheels}");
        Assert.False(v.Crashed);
        Assert.True(moved > 80.0, $"seulement {moved:0} m");
        // Sur la Lune, g/6 : peu d'adhérence, virage large à pleine vitesse.
        Assert.True(turned > (body == "moon" ? 15.0 : 45.0), $"tourné de {turned:0}° seulement (glissement en crabe ?)");
        Assert.True(v.GroundedWheels >= 3, "renversé dans le virage");
    }
}
