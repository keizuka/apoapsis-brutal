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

    /// <summary>Base, avant-poste au bout de la ligne, second avant-poste sur un embranchement.</summary>
    private static (Apoapsis.Game.Game Game, Vessel Base, Vessel Far, Vessel Branch, Track Main) Network()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        foreach (var d in basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>())
            d.On = false;
        foreach (var r in Resources.Raw)
            ColonyEconomy.Take(basis, r, 1e9);
        var far = Make(game, "avant_poste_minier", basis, 1500.0, 0.0);
        far.Name = "Avant-poste est";
        Assert.Equal("", game.LayTrack(basis, far));
        var main = game.Tracks[0];
        var branch = Make(game, "avant_poste_minier", basis, 800.0, 500.0);
        branch.Name = "Avant-poste nord";
        var candidate = Assert.Single(game.BranchCandidates(branch));
        Assert.Equal("", game.Branch(branch, candidate.Track, candidate.S));
        return (game, basis, far, branch, main);
    }

    [Fact]
    public void Two_Shuttles_Share_The_Line_Through_A_Junction_And_Signals()
    {
        var (game, basis, far, branch, _) = Network();
        Assert.Equal(3, game.Tracks.Count);
        var junction = Assert.Single(game.Junctions);
        Assert.Equal(3, game.TracksAt(junction.Id).Count);
        output.WriteLine(string.Join(", ", game.Tracks.Select(t => $"{game.NodeName(t.A)} - {game.NodeName(t.B)} {t.Length:0} m")));

        // Train 1 part de la base vers l'avant-poste est ; train 2 part de l'avant-poste nord.
        var one = Make(game, "train_minerai", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(one));
        (game.Trains[one.Id].Auto, game.Trains[one.Id].Stops) = (true, [far.Id, basis.Id]);
        var two = Make(game, "train_minerai", branch, 0.0, 20.0);
        Assert.Equal("", game.PutOnTrack(two));
        (game.Trains[two.Id].Auto, game.Trains[two.Id].Stops) = (true, [basis.Id, branch.Id]);

        double Raw(Vessel v) => Resources.Raw.Sum(r => ColonyEconomy.Available(v, r));
        var before = Raw(basis);
        var (visitedFar, visitedBranch, waited) = (false, false, false);
        game.System.WarpIndex = 3;
        for (var i = 0; i < 3000 && game.System.Ut < 6.0 * 3600.0; i++)
        {
            game.Update(0.5);
            visitedFar |= game.StationAt(one) == far;
            visitedBranch |= game.StationAt(two) == branch && game.Trains[two.Id].Dwell > 0.0;
            waited |= game.Trains.Values.Any(x => x.State.StartsWith("signal fermé"));
            // APOAPSIS_EXPORT_PARTIE=fichier : partie gardée en route, de jour (captures avec APOAPSIS_PARTIE).
            if (game.System.Ut >= 3.0 * 3600.0 && game.System.Ut < 3.0 * 3600.0 + 30.0
                && Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is { Length: > 0 } export)
                File.WriteAllText(export, game.SaveState().ToJsonString());
            // Jamais deux trains dans le même canton.
            Assert.True(game.Trains.Values.GroupBy(x => x.Track).All(g => g.Count() == 1),
                $"deux trains sur la même voie à {game.System.Ut:0} s");
        }
        game.System.WarpIndex = 0;
        output.WriteLine($"base +{(Raw(basis) - before) / 1000.0:0.0} t, signal fermé vu : {waited}, trains : {game.Trains[one.Id].State} / {game.Trains[two.Id].State}");
        Assert.True(visitedFar && visitedBranch, "chaque train dessert son avant-poste");
        Assert.True(waited, "un train a attendu au signal");
        Assert.True(Raw(basis) - before > 9_000.0, "le minerai arrive à la base (10 t de stockage de brut)");
        Assert.False(one.Crashed || two.Crashed);

        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Single(copy.Junctions);
        Assert.Equal(3, copy.Tracks.Count);
    }

    [Fact]
    public void Driver_Sets_The_Switch_And_Stops_At_A_Red_Signal()
    {
        var (game, basis, _, branch, main) = Network();
        var junction = game.Junctions[0];
        var train = Make(game, "train_mixte", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(train));
        for (var k = 0; k < 10 && game.Vessel != train; k++)
            game.SwitchVessel(1);
        Assert.Same(train, game.Vessel);

        // Aiguillage basculé vers l'embranchement nord.
        var next = game.NextSwitch(train)!.Value;
        Assert.Equal(junction.Id, next.Junction);
        var toBranch = game.TracksAt(junction.Id).Single(t => t.A == branch.Id || t.B == branch.Id);
        for (var k = 0; k < 3 && game.NextSwitch(train)!.Value.Route?.Id != toBranch.Id; k++)
            game.ToggleSwitch(junction.Id, main);
        Assert.Equal(toBranch.Id, game.NextSwitch(train)!.Value.Route?.Id);

        // Un autre train occupe l'embranchement : signal rouge, le train conduit s'arrête avant.
        var blocker = Make(game, "train_minerai", branch, 0.0, 20.0);
        Assert.Equal("", game.PutOnTrack(blocker));
        for (var t = 0.0; t < 120.0; t += 1.0 / 25.0)
        {
            train.DriveInput = 1.0;
            game.Update(1.0 / 25.0);
        }
        var state = game.Trains[train.Id];
        output.WriteLine($"devant le signal : {state.State}, voie {game.NodeName(game.TrackById(state.Track)!.A)} - {game.NodeName(game.TrackById(state.Track)!.B)}");
        Assert.Equal(main.Id, state.Track);
        Assert.Equal(0.0, state.Speed, 3);
        Assert.StartsWith("signal fermé", state.State);

        // Le canton se libère : le train passe l'aiguillage et prend l'embranchement.
        game.LeaveTrack(blocker);
        for (var t = 0.0; t < 120.0 && game.Trains[train.Id].Track != toBranch.Id; t += 1.0 / 25.0)
        {
            train.DriveInput = 1.0;
            game.Update(1.0 / 25.0);
        }
        output.WriteLine($"après : {game.Trains[train.Id].State}");
        Assert.Equal(toBranch.Id, game.Trains[train.Id].Track);
        Assert.False(train.Crashed);
    }

    /// <summary>Visée d'une voie à la souris : le rayon trouve la voie et le point visé ; on y branche une gare.</summary>
    [Fact]
    public void Mouse_Ray_Picks_A_Track_And_Branches_There()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var far = Make(game, "gare_seule", basis, 1200.0, 0.0);
        Assert.Equal("", game.LayTrack(basis, far));
        var main = game.Tracks[0];

        // Caméra 60 m au-dessus d'un point de la voie à 700 m, un peu en retrait, qui vise ce point.
        var body = basis.RefBody;
        var frame = BodyFrame.At(body, game.System.Ut);
        var bodyAbs = game.System.AbsolutePosition(body, game.System.Ut);
        var target = bodyAbs + frame.ToInertial(game.TrackPoint(main, 700.0));
        var up = frame.ToInertial(game.TrackPoint(main, 700.0).Normalized());
        var camPos = target + up * 60.0 + frame.ToInertial(game.TrackPoint(main, 650.0) - game.TrackPoint(main, 700.0));
        var ray = (target - camPos).Normalized();
        var hit = game.PickTrack(camPos, ray);
        Assert.NotNull(hit);
        output.WriteLine($"voie visée à s = {hit!.Value.S:0} m, {hit.Value.Distance:0} m de la caméra");
        Assert.Equal(main.Id, hit.Value.Track.Id);
        Assert.InRange(hit.Value.S, 680.0, 720.0);
        Assert.Null(game.PickTrack(camPos, (up * -1.0 + ray * 0.2).Normalized() * -1.0)); // vers le ciel : rien

        // Une gare au nord, branchée au point visé.
        var north = Make(game, "gare_seule", basis, 700.0, 400.0);
        Assert.Equal("", game.Branch(north, hit.Value.Track, hit.Value.S));
        Assert.Single(game.Junctions);
        Assert.Equal(3, game.Tracks.Count);
    }
}
