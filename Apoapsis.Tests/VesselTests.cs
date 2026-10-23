using Apoapsis.Core;
using Xunit;

namespace Apoapsis.Tests;

public class VesselTests
{
    private static Vessel Load(string id)
    {
        var catalog = PartCatalog.LoadEmbedded();
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == id);
        Assert.NotNull(entry.Craft);
        var v = Vessel.FromCraft(entry.Craft, catalog);
        Assert.NotNull(v);
        return v;
    }

    [Fact]
    public void Catalogue_Loads_All_Parts()
    {
        var catalog = PartCatalog.LoadEmbedded();
        Assert.True(catalog.Templates.Count >= 100);
        Assert.NotNull(catalog.Template("capsule_mistral"));
        Assert.NotNull(catalog.Template("engine_sirocco"));
        Assert.NotNull(catalog.Template("tank_t250"));
    }

    [Fact]
    public void PartModules_Parse_Correctly()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var eng = catalog.Template("engine_alcyon")!.Clone();
        var e = eng.Module<EngineModule>()!;
        Assert.True(e.ThrustVac > 0);
        Assert.True(e.IspVac > 0);
        Assert.True(eng.TotalMass > 0);

        var tank = catalog.Template("tank_t100")!.Clone();
        var t = tank.Module<TankModule>()!;
        Assert.True(t.Capacity > 0);
        Assert.Equal(t.Capacity, t.Amount);

        var cmd = catalog.Template("capsule_mistral")!.Clone();
        Assert.NotNull(cmd.Module<CommandModule>());
    }

    [Fact]
    public void Craft_Load_And_Build_Vessel()
    {
        var v = Load("aurore");
        Assert.True(v.Parts.Count >= 9);
        Assert.True(v.Mass > 10_000);
        Assert.True(v.TotalHeight > 20);
        Assert.True(v.MaxStage >= 0);
    }

    [Fact]
    public void StageStats_Auto_Stages_And_DeltaV()
    {
        var v = Load("aurore");
        var (stages, dvVac, dvAsl) = StageStats.Compute(v.Parts);
        Assert.True(stages.Count >= 1);
        Assert.True(dvVac > 5_000);
        Assert.True(dvVac < 25_000);
        foreach (var s in stages)
            Assert.True(s.Mass0 > 0);
    }

    [Fact]
    public void Staging_Activates_Engines_And_Separates()
    {
        var v = Load("aurore");
        // Allume les étages jusqu'à avoir un moteur actif
        while (v.CurrentStage > 0 && !v.ActiveEngines.Any())
            v.ActivateNextStage();
        Assert.NotEmpty(v.ActiveEngines);
        var massBefore = v.Mass;
        var debris = v.ActivateNextStage();
        Assert.NotEmpty(debris);
        Assert.True(v.Mass < massBefore);
    }

    [Fact]
    public void DQuat_Rotate_And_FromBasis()
    {
        var q = DQuat.FromBasis(DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ);
        var p = q.Rotate(DVec3.UnitY);
        Assert.True(p.DistanceTo(DVec3.UnitY) < 1e-9);

        var q2 = DQuat.FromAxisAngle(DVec3.UnitY, Math.PI / 2.0);
        var x = q2.Rotate(DVec3.UnitX);
        Assert.True(Math.Abs(x.X) < 1e-9);
        Assert.True(x.DistanceTo(-DVec3.UnitZ) < 1e-9);
    }

    [Fact]
    public void Physics_Thrust_Changes_Velocity()
    {
        var v = Load("mistral_amarrage");
        var earth = new SolarSystem().GetBody("earth")!;
        v.RefBody = earth;
        v.Position = new DVec3(earth.Radius + 200e3, 0, 0);
        v.Velocity = new DVec3(0, 7780, 0);
        v.Attitude = DQuat.Identity;
        v.CurrentStage = 0;
        foreach (var e in v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
            e.Active = true;
        v.Throttle = 1.0;
        v.Rebuild();
        var v0 = v.Velocity.Length();
        v.StepPhysics(1.0);
        Assert.True(v.Velocity.Length() > v0);
    }

    [Fact]
    public void SAS_PD_Stabilizes_Attitude()
    {
        var v = Load("mistral_amarrage");
        var earth = new SolarSystem().GetBody("earth")!;
        v.RefBody = earth;
        v.Position = new DVec3(earth.Radius + 200e3, 0, 0);
        v.Velocity = new DVec3(0, 7780, 0);
        v.Attitude = DQuat.Identity;
        v.AngularVelocity = new DVec3(0.5, -0.3, 0.2);
        v.SasOn = true;
        v.SasMode = SasMode.Stability;
        for (var i = 0; i < 500; i++)
            v.StepPhysics(0.02);
        var w = v.AngularVelocity.Length();
        Assert.True(w < 0.15);
    }

    [Fact]
    public void SAS_Turns_A_Heavy_Rocket_Without_Oscillating()
    {
        // Aurore (310 t, 44 m) en orbite, nez à l'opposé du prograde : SAS prograde.
        var earth = new SolarSystem().GetBody("earth")!;
        var v = Load("aurore");
        v.RefBody = earth;
        var orbit = Orbit.FromElements(earth.Mu, earth.Radius + 300e3, 0.0, 0.3, 0.0, 0.0, 0.0, 0.0);
        v.Position = orbit.PositionAt(0.0);
        v.Velocity = orbit.VelocityAt(0.0);
        v.Attitude = Apoapsis.Game.Game.ProgradeAttitude(v.Position, -v.Velocity);
        v.SetSas(SasMode.Prograde);

        double Angle() => Math.Acos(Math.Clamp(v.Nose.Dot(v.Velocity.Normalized()), -1.0, 1.0)) * 180.0 / Math.PI;

        var settled = double.NaN;
        var worstAfter = 0.0;
        for (var t = 0.0; t < 240.0; t += 1.0 / 50.0)
        {
            v.StepPhysics(1.0 / 50.0);
            var a = Angle();
            if (double.IsNaN(settled) && a < 2.0)
                settled = t;
            else if (!double.IsNaN(settled))
                worstAfter = Math.Max(worstAfter, a);
        }

        Assert.False(double.IsNaN(settled), $"jamais aligné (angle final {Angle():0.0}°)");
        Assert.True(settled < 150.0, $"aligné seulement après {settled:0} s");
        Assert.True(worstAfter < 3.0, $"dépassement de {worstAfter:0.0}° après l'alignement");
    }
}
