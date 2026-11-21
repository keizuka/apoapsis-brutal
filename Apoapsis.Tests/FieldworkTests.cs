using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Travaux des colonies : caisses portées à pied, échelles, marche en faible pesanteur, chantiers,
/// poussière de Mars, limites de vitesse et horaires des trains, annonces, sauvegarde avant risque.
/// </summary>
public class FieldworkTests(ITestOutputHelper output)
{
    private static Apoapsis.Game.Game Moon()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("base_selene"));
        Run(game, 2.0);
        return game;
    }

    private static void Run(Apoapsis.Game.Game game, double seconds, Action? each = null)
    {
        for (var t = 0.0; t < seconds; t += 1.0 / 50.0)
        {
            each?.Invoke();
            game.Update(1.0 / 50.0);
        }
    }

    private static Vessel Make(Apoapsis.Game.Game game, Craft craft, Vessel near, double east)
    {
        var v = Vessel.FromCraft(craft, game.Catalog)!;
        (v.Name, v.RefBody, v.Ground, v.Ut) = (craft.Name, near.RefBody, near.Ground, game.System.Ut);
        var frame = BodyFrame.At(near.RefBody, game.System.Ut);
        var here = frame.ToBody(near.Position).Normalized();
        var dir = (here + DVec3.UnitY.Cross(here).Normalized() * (east / near.RefBody.Radius)).Normalized();
        v.Attitude = DQuat.FromTo(DVec3.UnitY, frame.ToInertial(dir)); // debout : +Y à la verticale
        game.PlaceOnGround(v, dir);
        game.Others.Add(v);
        return v;
    }

    private static DVec3 Local(Apoapsis.Game.Game game) =>
        BodyFrame.At(game.Vessel.RefBody, game.System.Ut).ToBody(game.Vessel.Position);

    [Fact]
    public void Crates_Are_Taken_Dropped_Picked_Up_And_Deposited()
    {
        var game = Moon();
        var basis = game.Vessel;
        foreach (var r in Resources.All)
            ColonyEconomy.Take(basis, r, 1e9);
        ColonyEconomy.Add(basis, Resources.Materials, 100.0);
        Assert.True(game.StartEva());
        Run(game, 1.0);
        Assert.Contains(Resources.Materials, game.CrateResources());
        Assert.Equal("", game.TakeCrate(Resources.Materials));
        Assert.InRange(ColonyEconomy.Available(basis, Resources.Materials), 75.0, 76.0); // la base produit un peu entre-temps
        Assert.StartsWith("Tu portes déjà", game.TakeCrate(Resources.Materials));

        // Posée au sol, ramassée, puis rendue au module qui l'accepte.
        Assert.Equal("", game.DropCrate());
        Assert.Null(game.HeldCrate);
        Assert.Single(game.GroundCrates);
        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Single(copy.GroundCrates);
        Assert.NotNull(game.CrateWithinReach());
        Assert.Equal("", game.PickUpCrate());
        Assert.Empty(game.GroundCrates);
        Assert.Same(basis, game.DepositTarget());
        Assert.Equal("", game.DepositCrate());
        Assert.InRange(ColonyEconomy.Available(basis, Resources.Materials), 100.0, 101.0);

        // Échantillons : prélevés à pied, déposés dans un vaisseau habitable proche.
        Assert.True(game.CollectSample());
        Assert.Same(basis, game.SampleTarget());
        Assert.Equal("", game.DepositSamples());
        Assert.Single(basis.Samples);
    }

    [Fact]
    public void Astronaut_Climbs_A_Ladder_And_Lets_Go()
    {
        var game = Moon();
        var basis = game.Vessel;
        var tall = game.Catalog.Templates.Values.First(t => t.Shape == "cylinder" && t.Height is >= 4.0 and <= 12.0 && t.Radius >= 1.0
                                                            && t.Module<TankModule>() is not null && t.Module<EngineModule>() is null);
        output.WriteLine($"module : {tall.Id} ({tall.Height:0.0} m)");
        var tower = Make(game, Craft.ParseOrThrow($$"""
            {"id": "tour", "name": "Tour", "version": 2, "parts": [
              {"part": "{{tall.Id}}", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1}]}
            """), basis, 40.0);
        Run(game, 1.0);
        output.WriteLine($"posée {tower.Landed}, axe {tower.Parts[0].Rotation.Rotate(DVec3.UnitY).Dot(tower.Attitude.Conjugate().Rotate(tower.Position.Normalized())):0.00}");
        var ladder = Assert.Single(game.LaddersOf(tower));
        Assert.True(ladder.Height >= Apoapsis.Game.Game.LadderMinHeight);

        // À pied, au pied de l'échelle, face à elle.
        Assert.True(game.StartEva());
        var foot = tower.Position + tower.Attitude.Rotate(ladder.Foot + ladder.Out * 0.6);
        var dir = BodyFrame.At(tower.RefBody, game.System.Ut).ToBody(foot).Normalized();
        game.PlaceOnGround(game.Vessel, dir);
        var up = game.Vessel.Position.Normalized();
        var face = -tower.Attitude.Rotate(ladder.Out);
        face = (face - up * face.Dot(up)).Normalized();
        game.Vessel.Attitude = DQuat.FromBasis(up.Cross(face), up, face);
        Run(game, 0.5);
        var start = game.Vessel.Position.Length();
        Run(game, 4.0, () => game.Vessel.Translate = new DVec3(0, 1, 0));
        Assert.NotNull(game.Climbing);
        var climbed = game.Vessel.Position.Length() - start;
        output.WriteLine($"monté de {climbed:0.0} m");
        Assert.True(climbed > 2.0, $"monté de {climbed:0.0} m");

        // Un pas de côté : on lâche l'échelle.
        Run(game, 0.1, () => game.Vessel.Translate = new DVec3(1, 0, 0));
        Assert.Null(game.Climbing);
    }

    [Fact]
    public void Low_Gravity_Running_Bounds_And_Slides_To_A_Stop()
    {
        var game = Moon();
        Assert.True(game.StartEva());
        Run(game, 1.0);
        var bounded = false;
        Run(game, 4.0, () =>
        {
            game.Vessel.Translate = new DVec3(0, 1, 0);
            game.Running = true;
            bounded |= game.Bounding;
        });
        Assert.True(bounded, "course par bonds sur la Lune");
        var released = Local(game);
        Run(game, 4.0, () => { game.Vessel.Translate = DVec3.Zero; game.Running = false; });
        var slide = (Local(game) - released).Length();
        output.WriteLine($"glissade sur la Lune : {slide:0.0} m");
        Assert.True(slide > 0.8, $"on ne s'arrête pas net sur la Lune ({slide:0.00} m)");
    }

    [Fact]
    public void Station_Rises_From_A_Worksite()
    {
        var game = Moon();
        var basis = game.Vessel;
        var field = game.GroundFor(basis.RefBody)!.Field;
        var here = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        var dir = (here + DVec3.UnitY.Cross(here).Normalized() * (80.0 / basis.RefBody.Radius)).Normalized();
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Chantier", dir * (field.Radius + field.Height(dir)), 0.0));
        var station = game.Others.Last();
        Assert.True(game.UnderConstruction(station));
        Assert.True(game.BuildProgress(station) < 0.1);
        var (_, duration) = game.Worksites[station.Id];
        game.System.WarpIndex = 3;
        for (var i = 0; i < 2000 && game.UnderConstruction(station); i++)
        {
            game.Update(0.5);
            if (game.UnderConstruction(station))
                Assert.InRange(game.BuildProgress(station), 0.0, 1.0);
        }
        game.System.WarpIndex = 0;
        Assert.False(game.UnderConstruction(station));
        Assert.Contains(game.FlightLog, l => l.Text.Contains("Construction terminée"));
        output.WriteLine($"chantier de {duration:0} s");
        // Modèle du chantier : la moitié montée a moins de triangles que le tout.
        var up = station.Attitude.Conjugate().Rotate(station.Position.Normalized());
        Assert.True(PartModel.BuiltUpTo(station, up, 0.5).Indices.Count < PartModel.BuiltUpTo(station, up, 1.0).Indices.Count);
        Assert.NotEmpty(PartModel.Scaffold(station, up).Indices);
    }

    [Fact]
    public void Trains_Slow_Down_In_Stations_And_Keep_A_Timetable()
    {
        var game = Moon();
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Horaire"));
        Vessel Station(string name, double east)
        {
            var v = Make(game, Craft.ParseOrThrow("""
                {"id": "g", "name": "Gare", "version": 2, "parts": [
                  {"part": "gare_g1", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1}]}
                """), basis, east);
            v.Name = name;
            return v;
        }
        var west = Station("Ouest", 60.0);
        var east = Station("Est", 1500.0);
        Assert.Equal("", game.LayTrack(west, east));
        var track = game.Tracks.Single();
        Assert.Equal(Apoapsis.Game.Game.StationSpeed, game.LineSpeedLimit(track, 10.0));
        Assert.Equal(Track.NormalSpeed, game.LineSpeedLimit(track, track.Length * 0.5)); // ligne normale : 120 km/h
        Assert.True(game.AheadLimit(track, track.Length - 150.0, 1, 20.0, 1.0).Limit < 20.0, "on freine avant la gare");

        var train = Make(game, Craft.Catalog().First(c => c.Id == "train_minerai").Craft, west, 0.0);
        Assert.Equal("", game.PutOnTrack(train));
        var state = game.Trains[train.Id];
        (state.Auto, state.Stops) = (true, [east.Id, west.Id]);
        var fastest = 0.0;
        var nearStation = 0.0;
        for (var i = 0; i < 20_000 && state.Trips < 3; i++)
        {
            game.Update(1.0 / 20.0);
            var t = game.TrackById(state.Track)!;
            var toEnd = Math.Min(state.S, t.Length - state.S);
            fastest = Math.Max(fastest, Math.Abs(state.Speed));
            if (toEnd < 30.0)
                nearStation = Math.Max(nearStation, Math.Abs(state.Speed));
        }
        output.WriteLine($"pointe {fastest:0.0} m/s, en gare {nearStation:0.0} m/s, {state.Trips} arrêts ; horaire : {game.Timetable(train).Count} lignes");
        Assert.True(state.Trips >= 3);
        Assert.True(fastest > Apoapsis.Game.Game.StationSpeed + 2.0, "vite en ligne");
        Assert.True(nearStation <= Apoapsis.Game.Game.StationSpeed + 0.5, "lent en gare");
        Assert.Equal(2, game.Timetable(train).Count);
        Assert.InRange(state.LastDelay, -10.0, 10.0);
    }

    [Fact]
    public void Mars_Dust_Covers_Panels_Until_Cleaned()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("jezero") };
        game.StartSandbox();
        Assert.True(game.Launch("base_jezero"));
        Run(game, 2.0);
        var basis = game.Vessel;
        game.System.WarpIndex = 6;
        var end = game.System.Ut + 5.0 * 86400.0;
        for (var i = 0; i < 2000 && game.System.Ut < end; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        var dust = game.PanelDust.GetValueOrDefault(basis.Id);
        output.WriteLine($"poussière après 5 jours : {dust * 100.0:0.0} %");
        Assert.True(dust > 0.0);
        Assert.True(game.StormSpeedFactor(basis.RefBody) is > 0.39 and <= 1.0);
        Assert.True(game.StartEva());
        Run(game, 1.0);
        Assert.Contains(game.DustyPanels(), d => d.Vessel == basis);
        Assert.Equal("", game.CleanPanels(basis));
        Assert.Equal(0.0, game.PanelDust[basis.Id]);
    }

    [Fact]
    public void Callouts_And_Risk_Saves_Follow_The_Flight()
    {
        var game = Moon();
        Assert.Contains("go", game.CalloutLog);
        var before = game.RiskSaves;
        Assert.True(game.StartEva());
        Assert.Equal(before + 1, game.RiskSaves);
        // Une même annonce n'est pas répétée tout de suite.
        var count = game.CalloutLog.Count;
        game.Say("panne");
        game.Say("panne");
        Assert.Equal(count + 1, game.CalloutLog.Count);
        Assert.All(Callouts.All, c => Assert.False(string.IsNullOrWhiteSpace(c.Text)));
    }

    [Fact]
    public void Callout_Voices_Are_Recorded_And_Put_On_The_Radio()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "apoapsis.sln")))
            root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        foreach (var (id, _) in Callouts.All)
        {
            var path = Path.Combine(root, "Apoapsis.Editor", "Annonces", id + ".wav");
            Assert.True(File.Exists(path), $"voix manquante : {id} (tools/annonces.sh)");
            var wav = CalloutAudio.ReadWav(File.ReadAllBytes(path));
            Assert.NotNull(wav);
            var pcm = CalloutAudio.Compose(wav.Value.Samples, wav.Value.Rate);
            // Bips Quindar (2 × 0,25 s) et silences autour de la voix.
            Assert.True(pcm.Length > wav.Value.Samples.Length + wav.Value.Rate * 0.6);
        }
        Assert.True(CalloutAudio.Compose(null, 22050).Length > 22050 * 0.6, "sans voix, les bips passent");
    }

    [Fact]
    public void Camera_Track_Counts_Jumps_Not_Steady_Motion()
    {
        // Marche régulière à pas de temps variable : positions cohérentes avec le temps.
        var steady = new CameraTrack();
        var x = 0.0;
        for (var i = 0; i < 100; i++)
        {
            var dt = i % 3 == 0 ? 1.0 / 30.0 : 1.0 / 60.0;
            x += 1.2 * dt;
            steady.Add(new DVec3(x, 0.0, 0.0), dt);
        }
        Assert.Equal(0, steady.Jolts(0.005).Count);
        // Un saut de 2 cm au milieu : compté.
        var jump = new CameraTrack();
        for (var i = 0; i < 100; i++)
            jump.Add(new DVec3(i * 0.02 + (i >= 50 ? 0.02 : 0.0), 0.0, 0.0), 1.0 / 60.0);
        Assert.True(jump.Jolts(0.005).Count >= 1);
    }

    /// <summary>Voies courbes : départ et arrivée dans l'axe des quais, virage par un jalon, trains ralentis dans les courbes.</summary>
    [Fact]
    public void Tracks_Curve_Out_Of_Stations_Along_Their_Platforms()
    {
        var game = Moon();
        var basis = game.Vessel;
        var field = game.GroundFor(basis.RefBody)!.Field;
        var frame = BodyFrame.At(basis.RefBody, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        var east = DVec3.UnitY.Cross(here).Normalized();
        var north = here.Cross(east);
        DVec3 Ground(double e, double n)
        {
            var dir = (here + east * (e / basis.RefBody.Radius) + north * (n / basis.RefBody.Radius)).Normalized();
            return dir * (field.Radius + field.Height(dir));
        }
        // Deux gares dont les quais regardent vers le nord, la seconde 700 m à l'est et 300 m au nord.
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Sud", Ground(60.0, 0.0), 90.0));
        var south = game.Others.Last();
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Nord", Ground(760.0, 300.0), 90.0));
        var northSt = game.Others.Last();
        Run(game, 1.0);
        Assert.Equal("", game.LayTrack(south, northSt));
        var track = game.Tracks.Single();
        Assert.True(track.Curved);
        var curve = TrackCurve.Of(track);
        var axisSouth = game.StationAxis(south, Apoapsis.Game.Game.StationPart(south)!.Value);
        output.WriteLine($"voie de {track.Length:0} m (corde {(track.EndB - track.EndA).Length():0} m), rayon mini {curve.MinRadius:0} m");
        Assert.True(Math.Abs(curve.At(0.0).Tangent.Dot(axisSouth)) > 0.99, "la voie part dans l'axe du quai");
        Assert.True(Math.Abs(curve.At(track.Length).Tangent.Dot(game.StationAxis(northSt, Apoapsis.Game.Game.StationPart(northSt)!.Value))) > 0.99,
            "et arrive dans l'axe du quai d'en face");
        Assert.True(track.Length > (track.EndB - track.EndA).Length() + 5.0, "elle tourne");
        var tightest = Enumerable.Range(0, 50).Min(k => game.LineSpeedLimit(track, track.Length * (0.1 + 0.8 * k / 49.0)));
        Assert.True(tightest < 20.0, $"vitesse limitée dans le virage ({tightest:0.0} m/s)");

        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is { Length: > 0 } export)
            File.WriteAllText(export, game.SaveState().ToJsonString());

        // Le train fait l'aller et le retour, aligné sur le quai à l'arrivée.
        var train = Make(game, Craft.Catalog().First(c => c.Id == "train_minerai").Craft, south, 0.0);
        Assert.Equal("", game.PutOnTrack(train));
        var state = game.Trains[train.Id];
        (state.Auto, state.Stops) = (true, [northSt.Id, south.Id]);
        for (var i = 0; i < 20_000 && state.Trips < 2; i++)
            game.Update(1.0 / 20.0);
        Assert.True(state.Trips >= 2, $"aller et retour ({state.State})");

        // Les virages passent la sauvegarde.
        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        var loaded = copy.Tracks.Single();
        Assert.True(loaded.Curved);
        Assert.Equal(track.Length, loaded.Length, 3);

        // Par un jalon : le virage passe dessus en douceur (pas d'angle au jalon).
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Ouest", Ground(-600.0, 500.0), 0.0));
        var westSt = game.Others.Last();
        Run(game, 0.5);
        Assert.Equal("", game.LayTrackVia(south, [Ground(-300.0, 250.0)], westSt, null));
        var jalon = game.Junctions.Last();
        var legs = game.Tracks.Where(t => t.A == jalon.Id || t.B == jalon.Id).ToList();
        Assert.Equal(2, legs.Count);
        DVec3 Out(Track t) => t.A == jalon.Id ? TrackCurve.Of(t).At(0.0).Tangent : -TrackCurve.Of(t).At(t.Length).Tangent;
        Assert.True(Out(legs[0]).Dot(Out(legs[1])) < -0.99, "virage lisse au jalon");
    }
}
