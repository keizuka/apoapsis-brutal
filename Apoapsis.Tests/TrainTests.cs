using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Trains : voie entre deux gares, navette automatique de minerai, conduite à la main, sauvegarde.</summary>
public class TrainTests(ITestOutputHelper output)
{
    private static Vessel Make(Apoapsis.Game.Game game, string craftId, Vessel near, double east, double north)
    {
        var entry = Craft.Catalog().First(c => c.Id == craftId);
        var v = Vessel.FromCraft(entry.Craft, game.Catalog)!;
        v.Name = entry.Craft.Name;
        v.RefBody = near.RefBody;
        v.Ground = near.Ground;
        v.Ut = game.System.Ut;
        var frame = BodyFrame.At(near.RefBody, game.System.Ut);
        var here = frame.ToBody(near.Position).Normalized();
        var eastDir = DVec3.UnitY.Cross(here).Normalized();
        var northDir = here.Cross(eastDir);
        var r = near.RefBody.Radius;
        game.PlaceOnGround(v, here + eastDir * (east / r) + northDir * (north / r));
        game.Others.Add(v);
        return v;
    }

    [Fact]
    public void Ore_Train_Shuttles_Between_Outpost_And_Base()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 4.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        foreach (var d in basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>())
            d.On = false;
        foreach (var r in Resources.Raw)
            ColonyEconomy.Take(basis, r, 1e9); // conteneurs de la base vides : le train y décharge tout

        var outpost = Make(game, "avant_poste_minier", basis, 1500.0, 300.0);
        ColonyEconomy.Add(outpost, Resources.Regolith, 8000.0);
        Assert.Contains(game.TrackCandidates(basis), c => c.Other == outpost);
        Assert.Equal("", game.LayTrack(basis, outpost));
        var track = Assert.Single(game.Tracks);
        output.WriteLine($"voie : {track.Length:0} m");
        Assert.InRange(track.Length, 1400.0, 1700.0);

        // Train posé près de la gare de la base, mis sur la voie, navette avant-poste - base.
        var train = Make(game, "train_minerai", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(train));
        Assert.Same(basis, game.StationAt(train));
        var state = game.Trains[train.Id];
        state.Auto = true;
        state.Stops = [outpost.Id, basis.Id];

        double Raw(Vessel v) => Resources.Raw.Sum(r => ColonyEconomy.Available(v, r));
        var before = Raw(basis);
        game.System.WarpIndex = 3;
        var visitedOutpost = false;
        for (var i = 0; i < 2000 && game.System.Ut < 3.0 * 3600.0; i++)
        {
            game.Update(0.5);
            visitedOutpost |= game.StationAt(train) == outpost;
        }
        game.System.WarpIndex = 0;
        output.WriteLine($"base +{(Raw(basis) - before) / 1000.0:0.0} t de brut, avant-poste {Raw(outpost) / 1000.0:0.0} t, train {state.State}");
        Assert.True(visitedOutpost, "le train est allé à l'avant-poste");
        Assert.True(Raw(basis) - before > 5000.0, "le minerai de l'avant-poste arrive à la base");
        // Le train est resté sur la voie (repère de la Lune : elle a tourné pendant ces 3 h).
        var gare = game.PartOnBody(basis, Apoapsis.Game.Game.StationPart(basis)!.Value);
        Assert.True((BodyFrame.At(train.RefBody, game.System.Ut).ToBody(train.Position) - gare).Length() < 2_000.0);
        Assert.True(train.Landed && !train.Crashed);

        // APOAPSIS_EXPORT_PARTIE=fichier : garde cette partie (captures avec APOAPSIS_PARTIE).
        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is { Length: > 0 } export)
            File.WriteAllText(export, game.SaveState().ToJsonString());

        // Sauvegarde : voie et train reviennent.
        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Single(copy.Tracks);
        Assert.True(copy.Trains[train.Id].Auto);
    }

    [Fact]
    public void Train_Is_Driven_By_Hand_Along_The_Track()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var outpost = Make(game, "gare_seule", basis, -600.0, 0.0);
        Assert.Equal("", game.LayTrack(basis, outpost));
        var train = Make(game, "train_mixte", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(train));

        // Aux commandes du train.
        for (var k = 0; k < 10 && game.Vessel != train; k++)
            game.SwitchVessel(1);
        Assert.Same(train, game.Vessel);
        var start = game.Trains[train.Id].S;
        for (var t = 0.0; t < 20.0; t += 1.0 / 50.0)
        {
            train.DriveInput = 1.0;
            game.Update(1.0 / 50.0);
        }
        var state = game.Trains[train.Id];
        output.WriteLine($"20 s : {Math.Abs(state.S - start):0} m, {Math.Abs(state.Speed) * 3.6:0} km/h ({state.State})");
        Assert.True(Math.Abs(state.S - start) > 60.0, "le train avance");
        Assert.True(Math.Abs(state.Speed) > 8.0);
        for (var t = 0.0; t < 20.0; t += 1.0 / 50.0)
        {
            train.DriveInput = 0.0;
            train.Brakes = true;
            game.Update(1.0 / 50.0);
        }
        Assert.Equal(0.0, game.Trains[train.Id].Speed, 3);
        Assert.False(train.Crashed);

        // Descendre de la voie, y remonter près d'une gare.
        game.LeaveTrack(train);
        Assert.False(game.OnTrack(train));
    }
}
