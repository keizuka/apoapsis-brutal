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
            AssertNoHeadOn(game);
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

    /// <summary>Voie unique de 2 km avec une voie d'évitement au milieu : deux navettes en sens contraires s'y croisent.</summary>
    [Fact]
    public void Trains_Cross_On_A_Passing_Loop()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var far = Make(game, "gare_seule", basis, 2000.0, 0.0);
        far.Name = "Terminus est";
        Assert.Equal("", game.LayTrack(basis, far));
        var line = game.Tracks[0];
        Assert.Equal("", game.AddPassingLoop(line, line.Length * 0.5, 400.0));
        Assert.Equal(4, game.Tracks.Count);
        var loop = game.Tracks.Single(t => t.Offset != 0.0);
        var main = game.Tracks.Single(t => t.Parallel(loop));
        // La voie d'évitement est bien à côté de la voie principale, au milieu.
        var gap = (game.TrackPoint(loop, loop.Length * 0.5) - game.TrackPoint(main, main.Length * 0.5)).Length();
        output.WriteLine($"écart des voies au milieu : {gap:0.0} m ; voies : {string.Join(", ", game.Tracks.Select(t => $"{game.NodeName(t.A)} - {game.NodeName(t.B)} {t.Length:0} m"))}");
        Assert.InRange(gap, 4.0, 5.0);

        var west = Make(game, "train_minerai", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(west));
        (game.Trains[west.Id].Auto, game.Trains[west.Id].Stops) = (true, [far.Id, basis.Id]);
        var east = Make(game, "train_mixte", far, 0.0, 20.0);
        Assert.Equal("", game.PutOnTrack(east));
        (game.Trains[east.Id].Auto, game.Trains[east.Id].Stops) = (true, [basis.Id, far.Id]);

        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is { Length: > 0 } export)
            File.WriteAllText(export, game.SaveState().ToJsonString());

        var arrivals = new Dictionary<string, int> { [west.Id] = 0, [east.Id] = 0 };
        var dwelling = new Dictionary<string, bool> { [west.Id] = false, [east.Id] = false };
        var usedLoop = false;
        game.System.WarpIndex = 3;
        for (var i = 0; i < 3000 && game.System.Ut < 4.0 * 3600.0; i++)
        {
            game.Update(0.5);
            foreach (var id in arrivals.Keys.ToList())
            {
                var st = game.Trains[id];
                var at = st.Dwell > 0.0;
                if (at && !dwelling[id])
                    arrivals[id]++;
                dwelling[id] = at;
            }
            usedLoop |= game.Trains.Values.Any(x => x.Track == loop.Id);
            AssertNoHeadOn(game);
        }
        game.System.WarpIndex = 0;
        output.WriteLine($"arrêts : ouest {arrivals[west.Id]}, est {arrivals[east.Id]} ; évitement utilisé : {usedLoop}");
        Assert.True(usedLoop, "un train a pris la voie d'évitement");
        Assert.True(arrivals[west.Id] >= 4 && arrivals[east.Id] >= 4, "les deux navettes font leurs allers-retours sans se bloquer");

        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Equal(LoopSpacingOf(copy), Apoapsis.Game.Game.LoopSpacing);
    }

    private static double LoopSpacingOf(Apoapsis.Game.Game game) => game.Tracks.Single(t => t.Offset != 0.0).Offset;

    /// <summary>Jamais deux trains face à face sur une voie, ni à moins de 10 m l'un de l'autre.</summary>
    private static void AssertNoHeadOn(Apoapsis.Game.Game game)
    {
        foreach (var g in game.Trains.Where(kv => game.VesselById(kv.Key) is not null).GroupBy(kv => kv.Value.Track).Where(g => g.Count() > 1))
        {
            var list = g.OrderBy(kv => kv.Value.S).ToList();
            int Motion(Apoapsis.Game.Game.TrainState x) => Math.Abs(x.Speed) > 0.01 ? Math.Sign(x.Speed) : x.Facing;
            for (var k = 0; k + 1 < list.Count; k++)
            {
                var (a, b) = (list[k].Value, list[k + 1].Value);
                // Face à face : le premier va vers le second et le second vers le premier, tous deux en marche.
                Assert.False(Motion(a) > 0 && Motion(b) < 0 && Math.Abs(a.Speed) > 0.01 && Math.Abs(b.Speed) > 0.01,
                    $"deux trains face à face sur la même voie à {game.System.Ut:0} s");
                var half = Half(game.VesselById(list[k].Key)!) + Half(game.VesselById(list[k + 1].Key)!);
                Assert.True(b.S - a.S >= half + 5.0, $"deux trains se touchent à {game.System.Ut:0} s ({b.S - a.S:0} m)");
            }
        }
    }

    private static double Half(Vessel v)
    {
        var parts = v.Parts.Select(p => Math.Abs(p.Position.Y - v.CenterOfMassLocal.Y) + p.SizeY * 0.5);
        return parts.Max();
    }

    /// <summary>Signal de canton par sens de marche : un train en suit un autre à 300 m sur la même voie.</summary>
    [Fact]
    public void Train_Follows_Another_In_The_Same_Direction()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var far = Make(game, "gare_seule", basis, 3000.0, 0.0);
        var mid = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        var east = DVec3.UnitY.Cross(mid).Normalized();
        var jalon = (mid + east * (1000.0 / basis.RefBody.Radius)).Normalized() * basis.RefBody.Radius;
        Assert.Equal("", game.LayTrackVia(basis, [jalon], far, null));
        Assert.Equal(2, game.Tracks.Count);
        var second = game.Tracks.Single(t => t.B == far.Id || t.A == far.Id);

        // Le premier train roule déjà sur le second tronçon ; l'autre part de la base derrière lui.
        var leader = Make(game, "train_minerai", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(leader));
        var lead = game.Trains[leader.Id];
        (lead.Track, lead.S, lead.Facing, lead.Auto, lead.Stops) = (second.Id, 150.0, second.A == far.Id ? -1 : 1, true, [far.Id, basis.Id]);
        if (second.A == far.Id)
            lead.S = second.Length - 150.0;
        var follower = Make(game, "train_mixte", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(follower));
        (game.Trains[follower.Id].Auto, game.Trains[follower.Id].Stops) = (true, [far.Id, basis.Id]);

        var together = false;
        for (var t = 0.0; t < 400.0; t += 0.5)
        {
            game.Update(0.5);
            together |= game.Trains[leader.Id].Track == second.Id && game.Trains[follower.Id].Track == second.Id;
            AssertNoHeadOn(game);
        }
        output.WriteLine($"meneur : {game.Trains[leader.Id].State} ; suiveur : {game.Trains[follower.Id].State}");
        Assert.True(together, "le suiveur est entré sur la voie derrière le meneur");
    }

    /// <summary>Horaires et chargement choisi par arrêt.</summary>
    [Fact]
    public void Timetable_Waits_And_Stop_Rules_Choose_The_Cargo()
    {
        Apoapsis.Game.Game Setup(out Vessel basis, out Vessel outpost, out Vessel train)
        {
            var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
            Assert.True(game.Launch("base_selene"));
            for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
                game.Update(1.0 / 50.0);
            basis = game.Vessel;
            foreach (var d in basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>())
                d.On = false;
            foreach (var r in Resources.Raw)
                ColonyEconomy.Take(basis, r, 1e9);
            outpost = Make(game, "avant_poste_minier", basis, 1200.0, 0.0);
            ColonyEconomy.Add(outpost, Resources.Regolith, 8000.0);
            Assert.Equal("", game.LayTrack(basis, outpost));
            train = Make(game, "train_minerai", basis, 0.0, -25.0);
            Assert.Equal("", game.PutOnTrack(train));
            (game.Trains[train.Id].Auto, game.Trains[train.Id].Stops) = (true, [basis.Id, outpost.Id]);
            return game;
        }
        double Raw(Vessel v) => Resources.Raw.Sum(r => ColonyEconomy.Available(v, r));
        void Run(Apoapsis.Game.Game game, double hours, Action? each = null)
        {
            game.System.WarpIndex = 3;
            var end = game.System.Ut + hours * 3600.0;
            for (var i = 0; i < 5000 && game.System.Ut < end; i++)
            {
                game.Update(0.5);
                each?.Invoke();
            }
            game.System.WarpIndex = 0;
        }

        // Règle de l'avant-poste : ne rien charger. Le train revient vide, la base ne reçoit rien.
        var game = Setup(out var basis, out var outpost, out var train);
        game.Trains[train.Id].Rules[outpost.Id] = new Apoapsis.Game.Game.StopRule();
        Run(game, 1.0);
        output.WriteLine($"règle « rien » : base {Raw(basis):0} kg, avant-poste {Raw(outpost):0} kg");
        Assert.True(Raw(basis) < 1.0, "rien n'est chargé à l'avant-poste");

        // Attendre le plein : le train reste à quai tant qu'il n'est pas plein de ce que la gare
        // produit (ici d'abord la base, qui produit des matériaux), 2 h au plus.
        game = Setup(out basis, out outpost, out train);
        var state = game.Trains[train.Id];
        state.WaitFull = true;
        var waitedFull = false;
        Run(game, 1.0, () => waitedFull |= state.State.Contains("attend le plein"));
        output.WriteLine($"attendre le plein : {state.State}");
        Assert.True(waitedFull, "le train attend le plein");
        Assert.NotNull(game.StationAt(train));

        // Départ toutes les 60 min de la première gare (la base).
        game = Setup(out basis, out outpost, out train);
        state = game.Trains[train.Id];
        state.Interval = 60.0;
        var departures = new List<double>();
        var last = state.LastDeparture;
        Run(game, 3.5, () =>
        {
            if (state.LastDeparture != last)
                departures.Add(last = state.LastDeparture);
        });
        output.WriteLine($"départs : {string.Join(", ", departures.Select(d => $"{d / 60.0:0} min"))}");
        Assert.True(departures.Count >= 2);
        for (var k = 1; k < departures.Count; k++)
            Assert.True(departures[k] - departures[k - 1] >= 3600.0 - 1.0, "départs espacés d'une heure");
    }

    /// <summary>Un train chargé accélère et freine moins fort qu'à vide.</summary>
    [Fact]
    public void Loaded_Train_Accelerates_And_Brakes_Less()
    {
        var game = new Apoapsis.Game.Game();
        var train = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "train_minerai").Craft, game.Catalog)!;
        var loco = Apoapsis.Game.Game.Locomotive(train)!;
        var (emptyAccel, emptyBrake) = (Apoapsis.Game.Game.TrainAccel(train, loco), Apoapsis.Game.Game.TrainBraking(train, loco));
        ColonyEconomy.Add(train, Resources.Regolith, 40_000.0);
        ColonyEconomy.Add(train, Resources.Materials, 20_000.0);
        train.Rebuild();
        var (fullAccel, fullBrake) = (Apoapsis.Game.Game.TrainAccel(train, loco), Apoapsis.Game.Game.TrainBraking(train, loco));
        output.WriteLine($"vide {train.DryMass / 1000.0:0} t : {emptyAccel:0.00} / {emptyBrake:0.00} m/s² ; plein {train.Mass / 1000.0:0} t : {fullAccel:0.00} / {fullBrake:0.00} m/s²");
        Assert.True(fullAccel < emptyAccel * 0.8);
        Assert.True(fullBrake < emptyBrake);
    }

    /// <summary>Vivres des colons (réserve de vie de la base) et passagers conduits en train jusqu'à une gare voyageurs.</summary>
    [Fact]
    public void Colonists_Eat_From_Stores_And_Ride_To_Another_Station()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        var crewBefore = LifeSupport.Crew(basis);
        var stores = ColonyEconomy.Available(basis, Resources.Food);
        output.WriteLine($"base : {crewBefore} colons, {stores:0} kg de vivres, {ColonyEconomy.Available(basis, Resources.Materials):0} kg de matériaux");
        Assert.True(stores > 900.0, "réserve de vie de départ");

        // Gare voyageurs à 800 m, reliée ; navette : montée à la base, descente au terminus.
        var frame = BodyFrame.At(basis.RefBody, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        var east = DVec3.UnitY.Cross(here).Normalized();
        var spot = (here + east * (800.0 / basis.RefBody.Radius)).Normalized();
        var field = game.GroundFor(basis.RefBody)!.Field;
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_voyageurs"], "Terminus", spot * (field.Radius + field.Height(spot)), 90.0));
        var terminus = game.Others.Last();
        Assert.Equal("", game.LayTrack(basis, terminus));
        var train = Make(game, "train_mixte", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(train));
        var state = game.Trains[train.Id];
        (state.Auto, state.Stops) = (true, [basis.Id, terminus.Id]);
        state.Passengers[basis.Id] = Apoapsis.Game.Game.Boarding;
        state.Passengers[terminus.Id] = Apoapsis.Game.Game.Alighting;

        game.System.WarpIndex = 3;
        for (var i = 0; i < 8000 && game.System.Ut < 2.0 * 86400.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        var arrived = terminus.Parts.Sum(p => p.Crew);
        output.WriteLine($"après 2 jours : base {LifeSupport.Crew(basis)} colons, terminus {arrived}, vivres {ColonyEconomy.Available(basis, Resources.Food):0} kg");
        Assert.True(arrived >= 1, "des colons sont arrivés au terminus en train");
        Assert.True(LifeSupport.Crew(basis) >= 1, "la base garde au moins un colon");
        Assert.True(ColonyEconomy.Available(basis, Resources.Food) < stores, "les colons mangent les vivres de la réserve");
    }

    /// <summary>Rover automatique : il va miner à 800 m, rentre décharger à la base et repart.</summary>
    [Fact]
    public void Mining_Rover_Brings_Ore_Home_On_Its_Own()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        foreach (var d in basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>())
            d.On = false;
        foreach (var r in Resources.Raw)
            ColonyEconomy.Take(basis, r, 1e9);
        var rover = Make(game, "rover_prospecteur", basis, 0.0, 30.0);
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var frame = BodyFrame.At(basis.RefBody, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        var site = (here + DVec3.UnitY.Cross(here).Normalized() * (800.0 / basis.RefBody.Radius)).Normalized() * basis.RefBody.Radius;
        Assert.Equal("", game.StartRoverJob(rover, site));

        var reached = false;
        game.System.WarpIndex = 3;
        for (var i = 0; i < 4000 && game.System.Ut < 9.0 * 3600.0; i++)
        {
            game.Update(0.5);
            reached |= game.RoverJobs[rover.Id].Phase == Apoapsis.Game.Game.RoverPhase.Mining;
        }
        game.System.WarpIndex = 0;
        var job = game.RoverJobs[rover.Id];
        var raw = Resources.Raw.Sum(r => ColonyEconomy.Available(basis, r));
        output.WriteLine($"rover : {job.State}, {job.Loads} chargement(s), base +{raw:0} kg de brut ; foreuse : {rover.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().First().State}");
        Assert.True(reached, "le rover a atteint le site");
        Assert.True(job.Loads >= 1, "il a rapporté au moins un chargement");
        Assert.True(raw > 500.0, "le minerai est à la base");
        Assert.False(rover.Crashed);
    }

    /// <summary>Contrats de carrière des colonies : rail, réseau de colonies, gare centrale.</summary>
    [Fact]
    public void Colony_Contracts_Are_Met()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        bool Met(string id) => Missions.All.Single(c => c.Id == id).Met(game, game.Vessel);
        Assert.False(Met("voie_ferree"));
        Assert.False(Met("deux_colonies"));

        var outpost = Make(game, "avant_poste_minier", basis, 1500.0, 0.0);
        Assert.Equal("", game.LayTrack(basis, outpost));
        Assert.True(Met("deux_colonies"), "une colonie et un avant-poste à plus de 1 km reliés par le rail");
        Assert.False(Met("voie_ferree"), "pas encore de train");
        var train = Make(game, "train_minerai", basis, 0.0, -25.0);
        Assert.Equal("", game.PutOnTrack(train));
        Assert.True(Met("voie_ferree"));

        Assert.False(Met("gare_voyageurs"));
        var frame = BodyFrame.At(basis.RefBody, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        var spot = (here + DVec3.UnitY.Cross(here).Normalized() * (-500.0 / basis.RefBody.Radius)).Normalized();
        var field = game.GroundFor(basis.RefBody)!.Field;
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_voyageurs"], "Centrale", spot * (field.Radius + field.Height(spot)), 0.0));
        Assert.True(Met("gare_voyageurs"));
        Assert.False(Met("glace_50"));
        Assert.False(Met("orbite_ravitaillee"));
    }
}
