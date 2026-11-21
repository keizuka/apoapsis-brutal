using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Lignes à grande vitesse : tracé à jalons espacés, rame MGV à 500 km/h qui freine à temps pour
/// les courbes et la gare d'arrivée (limites lues sur tout l'itinéraire) ; ligne normale à 120 km/h.
/// </summary>
public class HighSpeedRailTests(ITestOutputHelper output)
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

    private static Vessel Build(Apoapsis.Game.Game game, string part, string name, DVec3 ground, double heading)
    {
        Assert.Equal("", game.BuildStation(game.Catalog.Templates[part], name, ground, heading, fromMap: true));
        return game.Others.Last();
    }

    /// <summary>Navette d'une gare à l'autre ; vitesse de pointe et arrivée.</summary>
    private (double Top, double Seconds) Ride(Apoapsis.Game.Game game, Vessel train, Vessel from, Vessel to)
    {
        var s = game.Trains[train.Id];
        (s.Auto, s.Stops, s.WaitConnections) = (true, [from.Id, to.Id], false);
        var (top, t) = (0.0, 0.0);
        for (; t < 20_000.0 && !(game.StationAt(train) == to && s.Arrived); t += 0.5)
        {
            game.Update(0.5);
            top = Math.Max(top, Math.Abs(s.Speed));
        }
        Assert.Same(to, game.StationAt(train));
        Assert.False(train.Crashed);
        return (top, t);
    }

    [Fact]
    public void High_Speed_Train_Runs_At_500_On_A_High_Speed_Line()
    {
        var game = Moon();
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 200.0, 300.0), 90.0);
        var a = Build(game, "gare_voyageurs", "Tranquillité", Ground(game, 200.0, -100.0), 0.0);
        var b = Build(game, "gare_voyageurs", "Lointaine", Ground(game, 40_000.0, 15_000.0), 0.0);
        Assert.Equal("", game.LayTrack(depot, a));

        // Aperçu : la ligne à grande vitesse a moins de jalons (courbes de grand rayon) que la normale.
        var normal = game.PlanLink(a, b, out _)!;
        var fast = game.PlanLink(a, b, out _, highSpeed: true)!;
        output.WriteLine($"jalons : normale {normal.Waypoints.Count}, grande vitesse {fast.Waypoints.Count} ; {fast.Length / 1000.0:0.0} km");
        Assert.True(fast.Waypoints.Count <= normal.Waypoints.Count);
        Assert.All(fast.Route, t => Assert.True(t.HighSpeed));
        Assert.Equal("", game.BuildLink(fast));
        var line = game.Tracks.Where(t => t.HighSpeed).ToList();
        Assert.NotEmpty(line);
        output.WriteLine($"rayon mini de la ligne : {line.Where(t => t.Curved).Min(t => TrackCurve.Of(t).MinRadius):0} m");

        // La rame MGV y dépasse largement 120 km/h et s'arrête à quai à l'autre bout.
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain(["voiture_mgv", "voiture_mgv"], "maglev_mgv")));
        var mgv = game.Others.Last();
        var (top, seconds) = Ride(game, mgv, a, b);
        output.WriteLine($"MGV : pointe {top * 3.6:0} km/h, trajet {seconds / 60.0:0.0} min");
        Assert.True(top > 300.0 / 3.6, $"pointe {top * 3.6:0} km/h seulement");
        Assert.True(top <= 500.0 / 3.6 + 0.5);

        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is { Length: > 0 } export)
        {
            game.SwitchTo(mgv); // capture : la rame à quai, caméra de poursuite
            File.WriteAllText(export, game.SaveState().ToJsonString());
        }

        // Sauvegardée et relue, la ligne reste à grande vitesse.
        Assert.True(Apoapsis.Game.Game.TrackFromJson(Apoapsis.Game.Game.TrackJson(line[0]))!.HighSpeed);
    }

    [Fact]
    public void Normal_Line_Caps_Every_Train_At_120()
    {
        var game = Moon();
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 200.0, 300.0), 90.0);
        var a = Build(game, "gare_voyageurs", "Tranquillité", Ground(game, 200.0, -100.0), 0.0);
        var b = Build(game, "gare_voyageurs", "Lointaine", Ground(game, 15_000.0, 5_000.0), 0.0);
        Assert.Equal("", game.LayTrack(depot, a));
        Assert.Equal("", game.LinkStations(a, b));
        Assert.DoesNotContain(game.Tracks, t => t.HighSpeed);
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain(["voiture_mgv"], "maglev_mgv")));
        var (top, _) = Ride(game, game.Others.Last(), a, b);
        output.WriteLine($"MGV sur ligne normale : pointe {top * 3.6:0} km/h");
        Assert.InRange(top, 100.0 / 3.6, Track.NormalSpeed + 0.1);
    }

    /// <summary>Construction depuis la carte : au-delà des 10 km autour du vaisseau, jusqu'à 300 km d'une gare ou colonie.</summary>
    [Fact]
    public void Map_Builds_Far_From_The_Vessel_But_Near_The_Network()
    {
        var game = Moon();
        var g1 = game.Catalog.Templates["gare_g1"];
        var far = Ground(game, 60_000.0, 0.0);
        Assert.NotEqual("", game.BuildStation(g1, "Trop loin à pied", far, 0.0));          // 10 km autour du vaisseau
        Assert.Equal("", game.OutOfMapReach(far));
        Assert.Equal("", game.BuildStation(g1, "Relais", far, 0.0, fromMap: true));
        var relay = game.Others.Last();

        // De proche en proche : à 250 km du relais (310 km de la base), encore permis ; à 400 km, refusé.
        Assert.Equal("", game.OutOfMapReach(Ground(game, 310_000.0, 0.0)));
        Assert.NotEqual("", game.OutOfMapReach(Ground(game, 400_000.0, 0.0)));

        // Déplacer depuis la carte aussi.
        Assert.Equal("", game.MoveStation(relay, Ground(game, 61_000.0, 500.0), 45.0, fromMap: true));
    }
}
