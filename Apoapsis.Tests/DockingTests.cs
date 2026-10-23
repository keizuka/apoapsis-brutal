using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Amarrage : approche, capture, fusion des vaisseaux, désamarrage.</summary>
public class DockingTests(ITestOutputHelper output)
{
    private static Vessel Load(string id, CelestialBody body)
    {
        var entry = Craft.Catalog().First(c => c.Id == id);
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        v.RefBody = body;
        v.Name = entry.Craft.Name;
        v.Throttle = 0.0;
        return v;
    }

    /// <summary>Station en orbite à 400 km ; capsule à <paramref name="gap"/> m de son port supérieur, en approche.</summary>
    private static (Vessel Capsule, Vessel Station) Rendezvous(double gap, double closing, double lateral = 0.0)
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var station = Load("station_heliade", earth);
        var orbit = Orbit.FromElements(earth.Mu, earth.Radius + 400e3, 0.0, 0.5, 0.0, 0.0, 0.0, 0.0);
        station.Position = orbit.PositionAt(0.0);
        station.Velocity = orbit.VelocityAt(0.0);
        station.Attitude = DQuat.FromTo(DVec3.UnitY, -station.Velocity.Normalized());

        var capsule = Load("mistral_amarrage", earth);
        var stationPort = station.Ports.First(p => p.Part.Parent is null);
        var face = station.PortFace(stationPort);
        var axis = station.PortAxis(stationPort);

        // Capsule nez (port) face au port de la station, décalée latéralement si demandé.
        capsule.Attitude = DQuat.FromTo(DVec3.UnitY, -axis);
        var side = axis.AnyPerpendicular().Normalized();
        var capsulePort = capsule.Ports.First();
        var portFromCom = capsule.Attitude.Rotate(Vessel.PortFaceLocal(capsulePort) - capsule.CenterOfMassLocal);
        capsule.Position = face + axis * gap + side * lateral - portFromCom;
        capsule.Velocity = station.Velocity - axis * closing;
        return (capsule, station);
    }

    [Fact]
    public void Capsule_Docks_With_The_Station_And_Undocks()
    {
        var (capsule, station) = Rendezvous(gap: 3.0, closing: 0.15, lateral: 0.12);
        var capsuleParts = capsule.Parts.Count;
        var stationParts = station.Parts.Count;
        var totalMass = capsule.Mass + station.Mass;
        var momentum = capsule.Velocity * capsule.Mass + station.Velocity * station.Mass;

        Vessel? absorbed = null;
        const double dt = 1.0 / 50.0;
        var t = 0.0;
        for (; t < 60.0 && absorbed is null; t += dt)
        {
            absorbed = Docking.Update(capsule, [station]);
            capsule.StepPhysics(dt);
            station.PropagateRails(dt);
        }

        output.WriteLine($"amarré après {t:0.0} s : {capsule.Parts.Count} pièces, {capsule.Mass / 1000:0.0} t");
        Assert.Same(station, absorbed);
        Assert.Empty(station.Parts);
        Assert.Equal(capsuleParts + stationParts, capsule.Parts.Count);
        Assert.Equal(totalMass, capsule.Mass, 0);
        Assert.Contains("Amarré", string.Join(" ", capsule.Events));

        // Les deux ports sont liés l'un à l'autre, faces confondues, axes opposés.
        var docked = capsule.Ports.Where(p => p.DockedTo is not null).ToList();
        Assert.Equal(2, docked.Count);
        Assert.True((capsule.PortFace(docked[0]) - capsule.PortFace(docked[1])).Length() < 1e-3);
        Assert.True(capsule.PortAxis(docked[0]).Dot(capsule.PortAxis(docked[1])) < -0.999);

        // Désamarrage : on retrouve deux vaisseaux qui s'écartent à ~0,3 m/s.
        var separated = capsule.Undock(docked[0]);
        Assert.NotNull(separated);
        Assert.Equal(capsuleParts + stationParts, capsule.Parts.Count + separated!.Parts.Count);
        Assert.Contains(new[] { capsuleParts, stationParts }, n => n == separated.Parts.Count);
        var relative = (separated.Velocity - capsule.Velocity).Length();
        Assert.InRange(relative, 0.2, 0.4);
        Assert.All(capsule.Ports.Concat(separated.Ports), p => Assert.Null(p.DockedTo));
        _ = momentum;
    }

    [Fact]
    public void Too_Fast_Approach_Does_Not_Capture()
    {
        var (capsule, station) = Rendezvous(gap: 1.0, closing: 2.0);
        Vessel? absorbed = null;
        for (var t = 0.0; t < 2.0 && absorbed is null; t += 1.0 / 50.0)
        {
            absorbed = Docking.Update(capsule, [station]);
            capsule.StepPhysics(1.0 / 50.0);
            station.PropagateRails(1.0 / 50.0);
        }
        Assert.Null(absorbed); // 2 m/s > 1 m/s de vitesse de capture
    }

    [Fact]
    public void Approach_Info_Measures_The_Port_Offset()
    {
        var (capsule, station) = Rendezvous(gap: 10.0, closing: 0.5, lateral: 0.5);
        var info = Docking.Approach(capsule, station);
        Assert.NotNull(info);
        Assert.Equal(10.0, info!.Value.Offset.Y, 3);
        Assert.Equal(0.5, Math.Sqrt(info.Value.Offset.X * info.Value.Offset.X + info.Value.Offset.Z * info.Value.Offset.Z), 3);
        Assert.Equal(0.5, info.Value.Closing, 3);
        Assert.True(info.Value.AngleDeg < 0.01);
    }
}
