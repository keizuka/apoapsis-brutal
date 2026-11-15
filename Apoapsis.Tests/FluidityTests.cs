using System.Diagnostics;
using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Fluidité à pied au centre spatial : simulation et construction de la scène (sans le GPU) sur
/// 120 images en marchant. Une régression ne passe plus inaperçue : image médiane, pire image et
/// nombre d'à-coups (images deux fois plus longues que la médiane).
/// </summary>
[Collection("Données exclusives")]
public class FluidityTests(ITestOutputHelper output)
{
    [Fact]
    public void Walking_In_The_Space_Center_Has_No_Hitches()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf($"{SpaceCenter.Folder}/centre_principal/center.json") is null)
            return;
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        game.PlaceOnFoot(c, new DVec3(0.0, 0.2, 60.0), new DVec3(0.0, 0.0, 1.0));
        double Frame()
        {
            var start = Stopwatch.GetTimestamp();
            game.Vessel.Translate = new DVec3(0, 1, 0);
            game.Update(1.0 / 60.0);
            var eye = game.VesselPosition() + game.Vessel.Position.Normalized() * 0.8;
            var forward = game.Vessel.Attitude.Rotate(DVec3.UnitZ);
            var up = game.Vessel.Position.Normalized();
            forward = (forward - up * forward.Dot(up)).Normalized();
            game.BuildScene(eye - forward * 4.0, forward, up, 0.6f, 1.6f, 0.001f);
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        // Mise en train : textures, modèles, premiers tronçons de terrain.
        for (var i = 0; i < 120; i++)
            Frame();
        var times = Enumerable.Range(0, 120).Select(_ => Frame()).ToList();
        var sorted = times.OrderBy(t => t).ToList();
        var median = sorted[sorted.Count / 2];
        var worst = sorted[^1];
        var hitches = times.Count(t => t > 2.0 * median + 1.0);
        output.WriteLine($"image médiane {median:0.00} ms, 95e centile {sorted[(int)(sorted.Count * 0.95)]:0.00} ms, pire {worst:0.00} ms, à-coups {hitches}");
        Assert.True(median < 12.0, "simulation + scène sous 12 ms (médiane)");
        Assert.True(hitches <= 6, "pas plus de 5 % d'à-coups");
        Assert.True(worst < Math.Max(40.0, median * 5.0), "aucune image figée");
    }
}
