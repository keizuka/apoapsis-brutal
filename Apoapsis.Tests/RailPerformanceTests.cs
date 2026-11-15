using System.Diagnostics;
using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Grand réseau : 20 lignes de 8 km, 100 trains en navette ; coût d'une image et d'une visée à la souris.</summary>
// Mesure de temps : seul (sans tests en parallèle qui fausseraient le chronomètre).
[Collection("Données exclusives")]
public class RailPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void Large_Network_Stays_Fast()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var body = basis.RefBody;
        var frame = BodyFrame.At(body, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        var east = DVec3.UnitY.Cross(here).Normalized();
        var north = here.Cross(east);
        Vessel Station(double e, double n, string name)
        {
            var dir = (here + east * (e / body.Radius) + north * (n / body.Radius)).Normalized();
            var field = game.GroundFor(body)!.Field;
            Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], name, dir * (field.Radius + field.Height(dir)), 0.0));
            return game.Others.Last();
        }
        var trains = new List<Vessel>();
        for (var k = 0; k < 20; k++)
        {
            var a = Station(-4000.0, -7600.0 + k * 800.0, $"Ouest {k}");
            var b = Station(4000.0, -7600.0 + k * 800.0, $"Est {k}");
            Assert.Equal("", game.LayTrackVia(a, [], b, null));
            var track = game.Tracks.Last();
            for (var j = 0; j < 5; j++)
            {
                var craft = Craft.Catalog().First(c => c.Id == "train_minerai").Craft;
                var train = Vessel.FromCraft(craft, game.Catalog)!;
                (train.Name, train.RefBody, train.Ground, train.Ut) = ($"Train {k}-{j}", body, basis.Ground, game.System.Ut);
                game.Others.Add(train);
                game.Trains[train.Id] = new Apoapsis.Game.Game.TrainState
                {
                    Track = track.Id, S = 300.0 + j * 1500.0, Facing = 1, Auto = true, Stops = [b.Id, a.Id],
                };
                trains.Add(train);
            }
        }

        // Mises à jour : temps réel et accéléré.
        game.Update(1.0 / 50.0);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 50; i++)
            game.Update(1.0 / 50.0);
        var frameMs = watch.Elapsed.TotalMilliseconds / 50.0;
        game.System.WarpIndex = 4;
        watch.Restart();
        for (var i = 0; i < 20; i++)
            game.Update(0.5);
        var warpMs = watch.Elapsed.TotalMilliseconds / 20.0;
        game.System.WarpIndex = 0;

        // Visée à la souris (chaque image pendant une pose : aperçu) vers le milieu d'une ligne.
        var bodyAbs = game.System.AbsolutePosition(body, game.System.Ut);
        var line = game.Tracks[10];
        var target = bodyAbs + BodyFrame.At(body, game.System.Ut).ToInertial(game.TrackPoint(line, line.Length * 0.5));
        var camPos = target + BodyFrame.At(body, game.System.Ut).ToInertial(here) * 80.0 + BodyFrame.At(body, game.System.Ut).ToInertial(east) * 40.0;
        var ray = (target - camPos).Normalized();
        watch.Restart();
        (Track Track, double S, double Distance)? hit = null;
        for (var i = 0; i < 10; i++)
            hit = game.PickTrack(camPos, ray);
        var pickMs = watch.Elapsed.TotalMilliseconds / 10.0;
        output.WriteLine($"{game.Tracks.Count} voies, {game.Trains.Count} trains : image {frameMs:0.00} ms, accéléré {warpMs:0.0} ms, visée {pickMs:0.00} ms");
        Assert.NotNull(hit);
        Assert.Equal(line.Id, hit!.Value.Track.Id);
        Assert.True(frameMs < 8.0, "une image de simulation reste sous 8 ms");
        Assert.True(warpMs < 40.0, "un pas accéléré (×100) reste sous 40 ms");
        Assert.True(pickMs < 4.0, "une visée à la souris reste sous 4 ms");
    }
}
