using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Gares où l'on veut : gares dessinées (JSON, catalogue), point du sol visé, construction, coût.</summary>
[Collection("XDG_DATA_HOME")]
public class StationTests(ITestOutputHelper output)
{
    [Fact]
    public void Station_Design_Round_Trips_As_A_Custom_Part()
    {
        var d = new StationDesign { Name = "Dépôt d'ergols", Length = 30, Width = 6, Shelter = 2, Building = 0, Storage = "ergols", Capacity = 40 };
        d.Id = "perso_gare_depot";
        var json = d.ToJsonText();
        var part = PartCatalog.ParsePart(json)!;
        Assert.Equal("gare", part.Pattern);
        Assert.NotNull(part.Module("rail_station"));
        Assert.Equal(40_000.0, part.Module<TankModule>()!.Capacity);
        Assert.Equal(2.0, part.Options["abri"]);
        Assert.Equal(30.0, part.SizeX);
        Assert.Null(PartDesign.FromJson(json)); // pas une pièce de l'éditeur de pièces
        var back = StationDesign.FromJson(json)!;
        Assert.Equal((d.Length, d.Shelter, d.Storage, d.Capacity), (back.Length, back.Shelter, back.Storage, back.Capacity));
        output.WriteLine($"masse {d.DryMass:0} kg");
    }

    private static (Apoapsis.Game.Game Game, Vessel Base) Base()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        return (game, game.Vessel);
    }

    /// <summary>Point du sol à <paramref name="east"/> m à l'est de la base, visé d'une caméra 80 m au-dessus de la base.</summary>
    private static DVec3 Aim(Apoapsis.Game.Game game, Vessel basis, double east)
    {
        var body = basis.RefBody;
        var frame = BodyFrame.At(body, game.System.Ut);
        var bodyAbs = game.System.AbsolutePosition(body, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        var eastDir = DVec3.UnitY.Cross(here).Normalized();
        var target = (here + eastDir * (east / body.Radius)).Normalized();
        var field = game.GroundFor(body)!.Field;
        var targetAbs = bodyAbs + frame.ToInertial(target * (field.Radius + field.Height(target)));
        var camPos = bodyAbs + frame.ToInertial(here * (body.Radius + field.Height(here) + 80.0));
        var ground = game.PickGround(camPos, (targetAbs - camPos).Normalized());
        Assert.NotNull(ground);
        Assert.True((ground!.Value - frame.ToBody(targetAbs - bodyAbs)).Length() < 3.0, "le rayon touche le sol au point visé");
        return ground.Value;
    }

    [Fact]
    public void Station_Is_Built_Where_The_Mouse_Points()
    {
        var (game, basis) = Base();
        var ground = Aim(game, basis, 300.0);
        var depot = game.Catalog.Templates["gare_marchandises"];
        Assert.Equal("", game.BuildStation(depot, "Dépôt Est", ground, 45.0));
        var station = game.Others.Last();
        Assert.Equal("Dépôt Est", station.Name);
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(station.Landed && !station.Crashed);
        Assert.NotNull(Apoapsis.Game.Game.StationPart(station));
        Assert.True(ColonyEconomy.Space(station, Resources.Regolith) >= 40_000.0, "silos de la gare de marchandises");
        var at = BodyFrame.At(station.RefBody, game.System.Ut).ToBody(station.Position);
        output.WriteLine($"gare à {(at - ground).Length():0.0} m du point visé");
        Assert.True((at - ground).Length() < 5.0);

        // Une voie de la base vers la nouvelle gare.
        Assert.Contains(game.TrackCandidates(basis), c => c.Other == station);
        Assert.Equal("", game.LayTrack(basis, station));

        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is { Length: > 0 } export)
            File.WriteAllText(export, game.SaveState().ToJsonString());

        // Hors de portée : refusée.
        var far = ground.Normalized().Normalized();
        var remote = (far + DVec3.UnitY.Cross(far).Normalized() * (30_000.0 / basis.RefBody.Radius)).Normalized() * ground.Length();
        Assert.StartsWith("Trop loin", game.BuildStation(depot, "Lointaine", remote, 0.0));
    }

    [Fact]
    public void Drawn_Station_Is_Saved_Registered_And_Paid_In_Career()
    {
        var folder = Path.Combine(Path.GetTempPath(), "apoapsis-gares-" + Guid.NewGuid().ToString("N"));
        PartDesign.FolderOverride = folder;
        try
        {
            var (game, basis) = Base();
            var d = new StationDesign { Name = "Halte nord", Length = 20, Width = 6, Shelter = 1, Building = 1 };
            d.Save();
            Assert.StartsWith("perso_gare", d.Id);
            Assert.Single(StationDesign.LoadAll());
            var part = game.RegisterStation(d)!;
            Assert.NotNull(PartModel.For(part));

            game.Career = true;
            game.Research.Add("rail"); // carrière : les gares demandent la recherche « Chemin de fer »
            game.Missions.Done.Add("saut"); // et une pièce perso, le premier contrat
            foreach (var r in new[] { Resources.Materials })
                ColonyEconomy.Take(basis, r, 1e9);
            var ground = Aim(game, basis, 400.0);
            Assert.StartsWith("Matériaux insuffisants", game.BuildStation(part, "Halte nord", ground, 0.0));
            ColonyEconomy.Add(basis, Resources.Materials, 10_000.0);
            var before = ColonyEconomy.Available(basis, Resources.Materials);
            Assert.Equal("", game.BuildStation(part, "Halte nord", ground, 0.0));
            Assert.Equal(part.DryMass, before - ColonyEconomy.Available(basis, Resources.Materials), 1);
            output.WriteLine($"halle : {part.DryMass / 1000.0:0.0} t de matériaux");
        }
        finally
        {
            PartDesign.FolderOverride = null;
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    /// <summary>Recherche en carrière : les gares se débloquent avec des points de science.</summary>
    [Fact]
    public void Research_Unlocks_Stations_In_Career()
    {
        var (game, basis) = Base();
        game.Career = true;
        var gare = game.Catalog.Templates["gare_g1"];
        var rail = Apoapsis.Game.Game.Techs.Single(t => t.Id == "rail");
        Assert.False(game.Unlocked(gare) && game.Researched("rail"));
        game.Missions.Science = 10.0;
        Assert.StartsWith("Il faut", game.Buy(rail));
        game.Missions.Science = 100.0;
        Assert.Equal("", game.Buy(rail));
        Assert.True(game.Researched("rail"));
        Assert.Equal(40.0, game.Missions.Science, 3);
        Assert.False(game.Researched("fusion"));

        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Contains("rail", copy.Research);
    }
}
