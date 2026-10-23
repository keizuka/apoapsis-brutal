using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Systèmes derrière les pages du MFD : nœuds de manœuvre (MAN) et transferts (TRF).</summary>
public class MfdSystemsTests(ITestOutputHelper output)
{
    private static Vessel Aurore(CelestialBody body)
    {
        var entry = Craft.Catalog().First(c => c.Id == "aurore");
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        v.RefBody = body;
        v.CurrentStage = v.MaxStage + 1;
        v.ActivateNextStage();
        return v;
    }

    [Fact]
    public void Circularization_Node_Is_Flown_Automatically()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var v = Aurore(earth);
        var orbit = Orbit.FromElements(earth.Mu, earth.Radius + 300e3, 100e3 / (2 * earth.Radius + 600e3), 0.3, 0.0, 0.0, 0.0, 0.0);
        v.Position = orbit.PositionAt(0.0);
        v.Velocity = orbit.VelocityAt(0.0);
        v.Attitude = Apoapsis.Game.Game.ProgradeAttitude(v.Position, v.Velocity);

        var planner = new ManeuverPlanner();
        var node = planner.Circularize(v, apoapsis: true)!;
        var predicted = ManeuverPlanner.OrbitAfter(v.OsculatingOrbit, node);
        Assert.True(predicted.E < 1e-3, $"orbite prévue e = {predicted.E}");

        // Sur rails jusqu'à 3 min du nœud, puis physique avec le pilote de manœuvre.
        v.PropagateRails(node.Ut - 180.0 - v.Ut);
        planner.Execute(v);
        const double dt = 1.0 / 50.0;
        for (var t = 0.0; t < 600.0 && planner.Executing; t += dt)
        {
            planner.Update(v, dt);
            v.StepPhysics(dt);
        }

        var after = v.OsculatingOrbit;
        output.WriteLine($"e = {after.E:0.00000}, Pe {(after.Periapsis() - earth.Radius) / 1000:0.0} km, Ap {(after.Apoapsis() - earth.Radius) / 1000:0.0} km, Δv {node.Total:0.0} m/s");
        Assert.False(planner.Executing);
        Assert.Empty(planner.Nodes);
        Assert.True(after.E < 0.005, $"orbite non circulaire : e = {after.E}");
        Assert.InRange((after.Periapsis() - earth.Radius) / 1000.0, 340.0, 360.0); // apoapse de départ : 350 km
    }

    [Fact]
    public void Fuel_Moves_Between_Tank_Groups()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var v = Aurore(earth);
        var groups = ResourceTransfer.Groups(v);
        Assert.True(groups.Count >= 2);

        var (source, destination) = (groups[0], groups[^1]);
        var destinationBefore = ResourceTransfer.Level(v, destination, ResourceKind.Fuel);

        // La destination est pleine : on la vide de moitié pour faire de la place.
        foreach (var t in v.Parts.Where(p => p.Segment == destination).Select(p => p.Module<TankModule>()).OfType<TankModule>())
            t.Amount *= 0.5;
        var room = destinationBefore.Capacity - ResourceTransfer.Level(v, destination, ResourceKind.Fuel).Amount;
        var available = ResourceTransfer.Level(v, source, ResourceKind.Fuel).Amount;
        var expected = Math.Min(room, available);
        var destinationStart = ResourceTransfer.Level(v, destination, ResourceKind.Fuel).Amount;

        var transfer = new Transfer { Kind = ResourceKind.Fuel, Source = source, Destination = destination };
        while (ResourceTransfer.Step(v, transfer, 1.0)) { }

        Assert.Equal(expected, transfer.Moved, 3);
        Assert.Equal(destinationStart + expected, ResourceTransfer.Level(v, destination, ResourceKind.Fuel).Amount, 3);
        Assert.Equal(available - expected, ResourceTransfer.Level(v, source, ResourceKind.Fuel).Amount, 3);
    }
}
