using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Enregistrement et relecture d'un vol.</summary>
public class ReplayTests(ITestOutputHelper output)
{
    [Fact]
    public void A_Flight_Is_Recorded_Saved_And_Replayed()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        game.Vessel.SetSas(SasMode.Stability);
        game.Vessel.Throttle = 1.0;
        for (var t = 0.0; t < 30.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        game.Stage(); // largage : nouvel instantané de pièces
        for (var t = 0.0; t < 5.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);

        var rec = game.Recorder;
        output.WriteLine($"{rec.Frames.Count} images, {rec.Snapshots.Count} instantanés, {rec.Duration:0.0} s");
        Assert.InRange(rec.Frames.Count, 120, 160);
        Assert.True(rec.Snapshots.Count >= 2);

        var path = Path.Combine(Path.GetTempPath(), $"apoapsis-vol-{Guid.NewGuid():N}.json");
        try
        {
            rec.Save(path);
            var flight = FlightRecorder.Load(path);
            Assert.NotNull(flight);
            Assert.Equal(rec.Frames.Count, flight!.Frames.Count);

            // Au milieu du vol enregistré, la maquette est là où était la fusée.
            var ut = game.System.Ut;
            var parts = game.Vessel.Parts.Count;
            var mid = flight.Frames[60];
            Assert.True(game.StartReplay(flight));
            game.Replay!.Time = mid.Ut;
            game.Replay.Playing = false;
            game.Update(1.0 / 50.0);
            Assert.True((game.Vessel.Position - mid.Position).Length() < 1e-6);
            Assert.Equal(mid.Ut, game.System.Ut, 6);

            // Lecture jusqu'au bout, puis retour à la partie.
            game.Replay.Playing = true;
            game.Replay.Speed = 100.0;
            for (var k = 0; k < 50; k++)
                game.Update(1.0 / 50.0);
            Assert.False(game.Replay.Playing);
            Assert.True(game.Vessel.Parts.Count < flight.Snapshots[0]["parts"]!.AsArray().Count, "l'étage largué doit avoir disparu");
            game.StopReplay();
            Assert.Null(game.Replay);
            Assert.Equal(ut, game.System.Ut, 6);
            Assert.Equal(parts, game.Vessel.Parts.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
