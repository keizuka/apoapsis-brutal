using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Fenêtres de tir : Lambert, diagramme Terre → Mars, nœud d'injection.</summary>
public class TransferTests(ITestOutputHelper output)
{
    [Fact]
    public void Lambert_Recovers_A_Propagated_Orbit()
    {
        const double mu = 1.327e20;
        var orbit = Orbit.FromElements(mu, 1.8e11, 0.2, 0.05, 0.3, 0.7, 0.1);
        var tof = 200.0 * 86400.0;
        var r1 = orbit.PositionAt(0.0);
        var r2 = orbit.PositionAt(tof);
        var solution = TransferPlanner.Lambert(r1, r2, tof, mu, orbit.W);
        Assert.NotNull(solution);
        var error = (solution!.Value.V1 - orbit.VelocityAt(0.0)).Length();
        output.WriteLine($"écart v1 : {error:0.000} m/s");
        Assert.True(error < 1.0);
        Assert.True((solution.Value.V2 - orbit.VelocityAt(tof)).Length() < 1.0);
    }

    [Fact]
    public void Earth_To_Mars_Window_Costs_About_A_Hohmann()
    {
        var game = new Apoapsis.Game.Game(); // orbite basse terrestre
        var earth = TransferPlanner.OriginFor(game.Vessel);
        Assert.NotNull(earth);
        var mars = TransferPlanner.Destinations(earth!).First(b => b.Id == "mars");
        var planner = new TransferPlanner();
        var watch = global::System.Diagnostics.Stopwatch.StartNew();
        planner.Compute(earth!, mars, game.System.Ut, game.Vessel.OsculatingOrbit.A);
        var best = planner.Grid![planner.Best.I, planner.Best.J];
        output.WriteLine($"{watch.ElapsedMilliseconds} ms ; meilleur départ dans {(best.Departure - game.System.Ut) / 86400:0} j, "
            + $"trajet {best.FlightTime / 86400:0} j, injection {best.DepartureDv:0} m/s, capture {best.CaptureDv:0} m/s");
        // Hohmann depuis 200 km : ~3,6 km/s d'injection ; une vraie fenêtre fait un peu plus.
        Assert.InRange(best.DepartureDv, 3_400.0, 4_300.0);
        Assert.InRange(best.FlightTime / 86400.0, 150.0, 350.0);
    }

    [Fact]
    public void Ejection_Node_Leaves_In_The_Right_Direction()
    {
        var game = new Apoapsis.Game.Game();
        var earth = TransferPlanner.OriginFor(game.Vessel)!;
        var mars = game.System.GetBody("mars")!;
        var planner = new TransferPlanner();
        planner.Compute(earth, mars, game.System.Ut, game.Vessel.OsculatingOrbit.A);
        var best = planner.Grid![planner.Best.I, planner.Best.J];

        var parking = game.Vessel.OsculatingOrbit;
        var node = TransferPlanner.EjectionNode(parking, best.Departure, best.VInfinity, game.System.Ut);
        var vInf = TransferPlanner.OutgoingVInfinity(ManeuverPlanner.OrbitAfter(parking, node));
        Assert.NotNull(vInf);
        var angle = Math.Acos(Math.Clamp(vInf!.Value.Normalized().Dot(best.VInfinity.Normalized()), -1.0, 1.0)) * 180.0 / Math.PI;
        output.WriteLine($"nœud à {(node.Ut - best.Departure) / 60:0} min du départ idéal, Δv {node.Total:0} m/s, écart {angle:0.00}°, "
            + $"v∞ {vInf.Value.Length():0} / {best.VInfinity.Length():0} m/s");
        Assert.True(angle < 1.0);
        Assert.InRange(vInf.Value.Length(), best.VInfinity.Length() * 0.98, best.VInfinity.Length() * 1.02);
    }
}
