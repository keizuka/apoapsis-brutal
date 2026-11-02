using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Prévision de trajectoire : impact, traversée de l'atmosphère, orbite stable.</summary>
public class TrajectoryTests(ITestOutputHelper output)
{
    [Fact]
    public void Stable_Orbit_Has_No_Prediction()
    {
        var game = new Apoapsis.Game.Game(); // orbite basse de 200 km
        Assert.Null(new TrajectoryPredictor().Predict(game.Vessel));
    }

    [Fact]
    public void Vacuum_Drop_Matches_Free_Fall()
    {
        var game = new Apoapsis.Game.Game();
        var moon = game.System.GetBody("moon")!;
        var r = new DVec3(0.0, 0.0, moon.Radius + 1_000.0);
        var v = Vessel.SurfaceVelocity(moon, r); // immobile par rapport au sol
        var path = TrajectoryPredictor.Predict(moon, new SphereGround(moon), r, v, 0.0, 1_000.0, 1.0);

        Assert.NotNull(path?.Impact);
        var g = moon.Mu / (moon.Radius * moon.Radius);
        var expected = Math.Sqrt(2.0 * 1_000.0 / g);
        output.WriteLine($"impact {path!.Impact!.Value.Ut:0.00} s (attendu {expected:0.00}), {path.Impact.Value.Speed:0.0} m/s");
        Assert.InRange(path.Impact.Value.Ut, expected - 0.5, expected + 0.5);
        Assert.InRange(path.Impact.Value.Speed, Math.Sqrt(2.0 * g * 1_000.0) - 1.0, Math.Sqrt(2.0 * g * 1_000.0) + 1.0);
        Assert.False(path.Atmospheric);
    }

    [Fact]
    public void Low_Periapsis_Reentry_Hits_The_Ground()
    {
        var game = new Apoapsis.Game.Game();
        var v = game.Vessel;
        // Freinage rétrograde : périapse vers 30 km.
        v.Velocity -= v.Velocity.Normalized() * 50.0;
        var path = new TrajectoryPredictor().Predict(v);

        Assert.NotNull(path);
        Assert.True(path!.Atmospheric);
        Assert.NotNull(path.Impact);
        output.WriteLine($"périapse {(v.Periapsis() - v.RefBody.Radius) / 1000:0} km, impact dans {(path.Impact!.Value.Ut - v.Ut) / 60:0.0} min à {path.Impact.Value.Speed:0} m/s, "
            + $"{path.Impact.Value.Latitude:0.0}° {path.Impact.Value.Longitude:0.0}°, {path.Points.Length} points, {v.Mass / 1000:0.0} t");
        // L'air freine (fusée pleine de 300 t) : on touche bien plus lentement qu'en orbite.
        Assert.True(path.Impact.Value.Speed < 2_500.0, $"{path.Impact.Value.Speed:0} m/s au sol");
        Assert.True(path.Impact.Value.Ut - v.Ut < 3_600.0);
    }

    [Fact]
    public void High_Periapsis_Pass_Aerobrakes_And_Exits()
    {
        var game = new Apoapsis.Game.Game();
        var v = game.Vessel;
        var earth = v.RefBody;
        // Orbite très elliptique (apoapse ~ 20 000 km), périapse à 90 km : on passe dans l'air haut.
        var rp = earth.Radius + 90e3;
        var ra = earth.Radius + 20_000e3;
        var a = (rp + ra) / 2.0;
        var r = new DVec3(rp, 0.0, 0.0);
        var vel = new DVec3(0.0, 0.0, -Math.Sqrt(earth.Mu * (2.0 / rp - 1.0 / a)));
        // On part un peu avant le périapse, au-dessus de l'atmosphère.
        var before = Orbit.FromState(r, vel, earth.Mu, 0.0);
        var t0 = -before.Period() * 0.02;
        var path = TrajectoryPredictor.Predict(earth, game.GroundFor(earth), before.PositionAt(t0), before.VelocityAt(t0), t0, 5_000.0, 10.0);

        Assert.NotNull(path);
        Assert.True(path!.Atmospheric);
        Assert.Null(path.Impact);
        Assert.NotNull(path.Exit);
        var newApo = path.Exit!.Apoapsis() - earth.Radius;
        output.WriteLine($"apoapse {(ra - earth.Radius) / 1000:0} km → {newApo / 1000:0} km, périapse {(path.Exit.Periapsis() - earth.Radius) / 1000:0.0} km");
        Assert.True(newApo < ra - earth.Radius - 10e3, "l'air n'a pas freiné");
        Assert.True(newApo > 1_000e3, "freinage trop fort pour un passage à 90 km");
    }

    [Fact]
    public void Grazing_Lunar_Orbit_Is_Predicted_Quickly()
    {
        var game = new Apoapsis.Game.Game();
        var moon = game.System.GetBody("moon")!;
        var ground = game.GroundFor(moon)!;
        var r = new DVec3(moon.Radius + 4_000.0, 0.0, 0.0);
        var v = new DVec3(0.0, 0.0, -Math.Sqrt(moon.Mu / r.Length()));
        // Premier appel : compilation à la volée et relief chargés ; on mesure le suivant
        // (le premier dépassait parfois le seuil quand toute la suite tourne en parallèle).
        TrajectoryPredictor.Predict(moon, ground, r, v, 0.0, 10_000.0, 5.0);
        var watch = global::System.Diagnostics.Stopwatch.StartNew();
        var path = TrajectoryPredictor.Predict(moon, ground, r, v, 0.0, 10_000.0, 5.0);
        watch.Stop();
        output.WriteLine($"{watch.Elapsed.TotalMilliseconds:0} ms, {path?.Points.Length} points, impact {(path?.Impact is { } i ? $"à {i.Ut / 60:0.0} min" : "aucun")}");
        Assert.NotNull(path);
        Assert.True(watch.Elapsed.TotalMilliseconds < 400.0);
    }

    [Fact]
    public void Node_Lowering_Periapsis_Predicts_Reentry_In_Background()
    {
        var game = new Apoapsis.Game.Game(); // orbite basse de 200 km
        var node = game.Maneuvers.AddAt(game.System.Ut + 600.0);
        node.Dv = new DVec3(-60.0, 0.0, 0.0); // rétrograde : périapse dans l'air
        Assert.Null(game.Prediction.Current);

        // Calcul en tâche de fond : on lui laisse le temps même quand toute la suite tourne en parallèle.
        var watch = global::System.Diagnostics.Stopwatch.StartNew();
        while (game.NodePrediction.Current is null && watch.Elapsed.TotalSeconds < 15.0)
        {
            game.Update(1.0 / 50.0);
            global::System.Threading.Thread.Sleep(5);
        }
        var path = game.NodePrediction.Current;
        Assert.NotNull(path);
        Assert.True(path!.Atmospheric);
        Assert.True(path.Impact is not null || path.Exit is not null);
        Assert.True(path.Points[0].Length() > game.Vessel.RefBody.Radius + 150e3, "le chemin doit partir du noeud, en orbite");

        game.Maneuvers.Remove();
        game.Update(1.0 / 50.0);
        Assert.Null(game.NodePrediction.Current);
    }
}
