using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Voies au bord des quais, gares déplaçables, liaison automatique de gares lointaines sur le
/// relief, gestion des trains (commandes, démantèlement).
/// </summary>
public class RailRouteTests(ITestOutputHelper output)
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

    /// <summary>Point du sol à <paramref name="east"/> m à l'est et <paramref name="north"/> m au nord du vaisseau actif.</summary>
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

    private static Vessel Build(Apoapsis.Game.Game game, string part, string name, DVec3 ground, double heading)
    {
        Assert.Equal("", game.BuildStation(game.Catalog.Templates[part], name, ground, heading));
        return game.Others.Last();
    }

    /// <summary>Gare posée loin du joueur (hors de la portée de construction), comme construite lors d'une expédition.</summary>
    private static Vessel FarStation(Apoapsis.Game.Game game, string name, DVec3 ground, double heading)
    {
        var craft = Craft.ParseOrThrow("""
            {"id": "gare", "name": "Gare", "version": 2, "parts": [
              {"part": "gare_g1", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1}]}
            """);
        var v = Vessel.FromCraft(craft, game.Catalog)!;
        (v.Name, v.RefBody, v.Ground, v.Ut, v.CurrentStage) = (name, game.Vessel.RefBody, game.Vessel.Ground, game.System.Ut, -1);
        v.Attitude = game.StationAttitude(v.RefBody, ground, heading);
        game.PlaceOnGround(v, ground);
        game.Others.Add(v);
        return v;
    }

    /// <summary>Écart latéral au centre de la dalle et position le long du quai d'un point de voie.</summary>
    private static (double Side, double Along) OnPlatform(Apoapsis.Game.Game game, Vessel station, DVec3 at)
    {
        var (center, axis, side, _, _) = game.StationFrame(station, Apoapsis.Game.Game.StationPart(station)!.Value);
        var d = at.Normalized() * center.Length() - center;
        return (d.Dot(side), d.Dot(axis));
    }

    [Fact]
    public void Track_Runs_Along_The_Platform_Edge()
    {
        var game = Moon();
        var west = Build(game, "gare_g1", "Ouest", Ground(game, 300.0, 0.0), 0.0);
        var east = Build(game, "gare_g1", "Est", Ground(game, 1300.0, 0.0), 0.0);
        Assert.Equal("", game.LayTrack(west, east));
        var track = game.Tracks.Single();
        var part = game.Catalog.Templates["gare_g1"];
        var edge = part.SizeZ * 0.5 + Apoapsis.Game.Game.PlatformTrack;
        foreach (var (station, end, s) in new[] { (west, track.EndA, 0.0), (east, track.EndB, track.Length) })
        {
            var (side, along) = OnPlatform(game, station, end);
            output.WriteLine($"{station.Name} : bout de voie à {side:0.00} m du milieu de la dalle, {along:0.0} m le long du quai");
            Assert.Equal(edge, side, 1);
            Assert.Equal(part.SizeX * 0.5, Math.Abs(along), 1);
            // La voie posée sur le relief passe au même endroit, et le long du quai (dans son axe).
            Assert.Equal(edge, OnPlatform(game, station, game.TrackPoint(track, s)).Side, 1);
            Assert.True(Math.Abs(game.TangentAt(track, s).Dot(game.StationAxis(station, 0))) > 0.999);
        }
        // Chaque gare : la voie aboutit au bout du quai opposé à la ligne (le train longe tout le quai).
        Assert.True(OnPlatform(game, west, track.EndA).Along < 0.0 && OnPlatform(game, east, track.EndB).Along > 0.0);
    }

    [Fact]
    public void Platform_Tracks_Of_A_Big_Station_Line_Up_With_Its_Platforms()
    {
        var game = Moon();
        var small = Build(game, "gare_g1", "Petite", Ground(game, 200.0, 0.0), 0.0);
        var central = Build(game, "gare_voyageurs", "Centrale", Ground(game, 1500.0, 0.0), 0.0);
        Assert.Equal("", game.LayTrack(small, central));
        var part = game.Catalog.Templates["gare_voyageurs"];
        var quais = game.Tracks.Where(t => t.B == central.Id).OrderBy(t => t.Platform).ToList();
        Assert.Equal(3, quais.Count);
        for (var q = 0; q < 3; q++)
        {
            var (side, _) = OnPlatform(game, central, quais[q].EndB);
            Assert.Equal(part.SizeZ * 0.5 + Apoapsis.Game.Game.PlatformTrack + q * Apoapsis.Game.Game.LoopSpacing, side, 1);
        }
    }

    [Fact]
    public void Station_And_Depot_Move_And_Their_Tracks_Follow()
    {
        var game = Moon();
        var a = Build(game, "gare_g1", "Départ", Ground(game, 300.0, 0.0), 0.0);
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 1300.0, 0.0), 0.0);
        Assert.Equal("", game.LayTrack(a, depot));
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain([])));
        var train = game.Others.Last();
        Assert.Same(depot, game.StationAt(train));

        // Le dépôt part 400 m au nord, tourné de 30° : sa voie et le train à quai suivent.
        Assert.Equal("", game.MoveStation(depot, Ground(game, 1300.0, 400.0), 30.0));
        Assert.Equal(30.0, game.StationHeading(depot), 1);
        var track = game.Tracks.Single(t => t.B == depot.Id && t.Platform == 0);
        var (side, along) = OnPlatform(game, depot, track.EndB);
        output.WriteLine($"après déplacement : bout de voie {side:0.0} m sur le côté, {along:0.0} m le long ; voie {track.Length:0} m");
        Assert.Equal(game.Catalog.Templates["depot_ferroviaire_df1"].SizeZ * 0.5 + Apoapsis.Game.Game.PlatformTrack, side, 1);
        Assert.True(Math.Abs(game.TangentAt(track, track.Length).Dot(game.StationAxis(depot, 0))) > 0.999);
        Assert.Same(depot, game.StationAt(train));
        var trainAt = BodyFrame.At(train.RefBody, game.System.Ut).ToBody(train.Position);
        Assert.True((trainAt - track.EndB).Length() < 60.0, "le train est resté au quai du dépôt");

        // Une base entière ne se déplace pas ; trop loin du joueur non plus.
        Assert.NotEqual("", game.MoveStation(game.Vessel, Ground(game, 50.0, 50.0), 0.0));
        Assert.NotEqual("", game.MoveStation(a, Ground(game, 30_000.0, 0.0), 0.0));
    }

    [Fact]
    public void Distant_Stations_Are_Linked_By_A_Route_Over_The_Terrain()
    {
        var game = Moon();
        var near = Build(game, "gare_g1", "Base", Ground(game, 300.0, 0.0), 0.0);
        var far = FarStation(game, "Lointaine", Ground(game, 18_000.0, 15_000.0), 90.0);
        Assert.Contains(game.StationsToLink(near), c => c.Other == far);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("", game.LinkStations(near, far));
        output.WriteLine($"tracé en {watch.ElapsedMilliseconds} ms : {game.Tracks.Count} tronçons, {game.Junctions.Count} jalons");

        // Le réseau va d'une gare à l'autre, chaque tronçon dans les limites.
        var path = RailNetwork.Path(game.Tracks, near.Id, far.Id);
        Assert.NotNull(path);
        Assert.All(game.Tracks, t => Assert.InRange(t.Length, 15.0, RailNetwork.MaxLength));
        var length = path!.Sum(t => t.Length);
        var straight = Math.Acos(Math.Clamp(game.PartOnBody(near, 0).Normalized().Dot(game.PartOnBody(far, 0).Normalized()), -1.0, 1.0))
                       * near.RefBody.Radius;
        output.WriteLine($"ligne {length / 1000.0:0.0} km pour {straight / 1000.0:0.0} km à vol d'oiseau");
        Assert.InRange(length, straight, straight * 1.6);

        // Elle part et arrive dans l'axe des quais, au bord des quais.
        var first = path[0];
        var last = path[^1];
        Assert.True(Math.Abs(game.TangentAt(first, 0.0).Dot(game.StationAxis(near, 0))) > 0.999);
        Assert.True(Math.Abs(game.TangentAt(last, last.Length).Dot(game.StationAxis(far, 0))) > 0.999);

        // Pente sur 200 m (les petites bosses du relief n'y comptent pas) : le tracé évite le relief mieux que la ligne droite.
        double Steepest(IEnumerable<Track> tracks) => tracks.Where(t => t.Length > 200.0).Max(t =>
            Enumerable.Range(0, (int)(t.Length / 50.0) - 3).Max(k =>
                Math.Abs(game.TrackPoint(t, k * 50.0 + 200.0).Length() - game.TrackPoint(t, k * 50.0).Length()) / 200.0));
        var straightTrack = new Track("droite", near.RefBody.Id, near.Id, 0, game.PartOnBody(near, 0), far.Id, 0, game.PartOnBody(far, 0));
        var (auto, direct) = (Steepest(path), Steepest([straightTrack]));
        output.WriteLine($"pente maxi : tracé {auto * 100.0:0.0} %, ligne droite {direct * 100.0:0.0} %");
        Assert.True(auto <= direct + 0.01, "le tracé n'est pas plus raide que la ligne droite");

        // Déjà reliées : refus ; un train peut la parcourir (la gare lointaine est une destination).
        Assert.NotEqual("", game.LinkStations(far, near));
        Assert.DoesNotContain(game.StationsToLink(near), c => c.Other == far);
    }

    [Fact]
    public void Trains_Are_Managed_From_Anywhere()
    {
        var game = Moon();
        var a = Build(game, "gare_g1", "Gare", Ground(game, 300.0, 0.0), 0.0);
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 1300.0, 0.0), 0.0);
        Assert.Equal("", game.LayTrack(a, depot));
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain(["wagon_minerai"])));
        var train = game.Others.Last();

        // Prendre les commandes d'un train précis, puis rendre la main à la base.
        var basis = game.Vessel;
        game.SwitchTo(train);
        Assert.Same(train, game.Vessel);
        Assert.NotEqual("", game.ScrapTrain(train)); // pas celui qu'on conduit
        game.SwitchTo(basis);
        Assert.Same(basis, game.Vessel);

        // Démanteler au dépôt : le train disparaît, la moitié de ses matériaux revient au dépôt.
        var group = game.NetworkOf(depot, LinkKind.Pipe);
        var before = ColonyEconomy.Available(group, Resources.Materials);
        var mass = train.DryMass;
        Assert.Equal("", game.ScrapTrain(train));
        Assert.False(game.OnTrack(train));
        Assert.DoesNotContain(train, game.Others);
        var back = ColonyEconomy.Available(group, Resources.Materials) - before;
        output.WriteLine($"rendu {back / 1000.0:0.0} t sur {mass / 1000.0:0.0} t");
        Assert.True(back > 0.0 || ColonyEconomy.Space(group, Resources.Materials) <= 0.0, "matériaux rendus au dépôt");
    }

    /// <summary>APOAPSIS_EXPORT_PARTIE=fichier : partie de démonstration (gare, dépôt, grande gare, trains à quai) pour les captures.</summary>
    [Fact]
    public void Export_Station_Scene()
    {
        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is not { Length: > 0 } export)
            return;
        var game = Moon();
        var quai = Build(game, "gare_g1", "Quai", Ground(game, 70.0, 0.0), 0.0);
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 40.0, 140.0), 0.0);
        var central = Build(game, "gare_voyageurs", "Centrale", Ground(game, 900.0, 0.0), 0.0);
        Assert.Equal("", game.LayTrack(quai, central));
        Assert.Equal("", game.LayTrack(depot, quai));
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain(["voiture_passagers", "wagon_minerai"])));
        var first = game.Others.Last();
        (game.Trains[first.Id].Auto, game.Trains[first.Id].Stops) = (true, [quai.Id]);
        game.System.WarpIndex = 3;
        for (var i = 0; i < 4000 && game.StationAt(first) != quai && Environment.GetEnvironmentVariable("APOAPSIS_SCENE_DEPOT") != "1"; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        game.Trains[first.Id].Auto = false;
        output.WriteLine($"{first.Name} : {game.Trains[first.Id].State}, voies {string.Join(", ", game.Tracks.Select(t => $"{game.NodeName(t.A)}-{game.NodeName(t.B)} {t.Length:0} m"))}");
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"{first.Name} : {game.Trains[first.Id].State}");
        game.SwitchTo(first);
        File.WriteAllText(export, game.SaveState().ToJsonString());
    }

    [Fact]
    public void Platform_Of_A_Track_Survives_Saving()
    {
        var t = new Track("x", "moon", "a", 0, new DVec3(1, 0, 0), "b", 0, new DVec3(0, 1, 0), TanA: new DVec3(0, 1, 0), Platform: 2);
        Assert.Equal(2, Apoapsis.Game.Game.TrackFromJson(Apoapsis.Game.Game.TrackJson(t))!.Platform);
    }
}
