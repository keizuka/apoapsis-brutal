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
    public void Decouple_Pushes_Halves_Apart_When_Com_Sits_In_Lower_Stage()
    {
        var catalog = PartCatalog.LoadEmbedded();
        // Un gros premier étage met le centre de masse du vaisseau *sous* le découpleur.
        // L'impulsion doit pourtant écarter le débris (vers le bas) de l'étage supérieur :
        // avant, le sens se lisait depuis le découpleur et les deux moitiés se rentraient
        // dedans (« les pièces se snappent »).
        var craft = new Craft { Id = "test_separation" };
        craft.Parts.Add(new CraftPart { PartId = "apollo_cm", Pos = new DVec3(0, 45.47, 0), Parent = -1 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_separation", Pos = new DVec3(0, 43.936, 0), Parent = 0 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_s1c", Pos = new DVec3(0, 21.9555, 0), Parent = 1 });

        var v = Vessel.FromCraft(craft, catalog);
        Assert.NotNull(v);
        Assert.True(v.CenterOfMassLocal.Y < 43.936, "le centre de masse doit être sous le découpleur");

        var dec = v.Parts.First(p => p.Id == "saturn_separation");
        var debris = v.Decouple(dec, 40_000);
        Assert.NotNull(debris);
        Assert.Contains(debris.Parts, p => p.Id == "saturn_s1c");
        Assert.DoesNotContain(v.Parts, p => p.Id == "saturn_s1c");

        var relative = debris.Velocity - v.Velocity;
        Assert.True(relative.Y < -1e-6, $"le débris doit partir vers le bas, vitesse relative Y = {relative.Y:0.000000}");
    }

    [Fact]
    public void Saturn_Separation_Gives_About_Half_A_Meter_Per_Second()
    {
        var catalog = PartCatalog.LoadEmbedded();
        // Pile au moment de la séparation du S-IC : premier étage vide, le reste plein.
        // 60 kN·s doivent écarter le S-IC (131 t) de l'étage supérieur (661 t) d'environ
        // 0,5 m/s, au lieu de le laisser collé.
        var craft = new Craft { Id = "test_saturn_sep" };
        craft.Parts.Add(new CraftPart { PartId = "apollo_cm", Pos = new DVec3(0, 97.0016, 0), Parent = -1 });
        craft.Parts.Add(new CraftPart { PartId = "apollo_les", Pos = new DVec3(0, 103.2439, 0), Parent = 0 });
        craft.Parts.Add(new CraftPart { PartId = "apollo_separation", Pos = new DVec3(0, 95.4699, 0), Parent = 0 });
        craft.Parts.Add(new CraftPart { PartId = "apollo_sm", Pos = new DVec3(0, 93.2924, 0), Parent = 2 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_separation", Pos = new DVec3(0, 91.1149, 0), Parent = 3 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_s4b", Pos = new DVec3(0, 80.0449, 0), Parent = 4 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_separation", Pos = new DVec3(0, 68.9750, 0), Parent = 5 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_s2", Pos = new DVec3(0, 56.4555, 0), Parent = 6 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_separation", Pos = new DVec3(0, 43.9360, 0), Parent = 7 });
        craft.Parts.Add(new CraftPart { PartId = "saturn_s1c", Pos = new DVec3(0, 21.9555, 0), Parent = 8, Fuel = 0.0 });

        var v = Vessel.FromCraft(craft, catalog);
        Assert.NotNull(v);
        var dec = v.Parts[8];
        var debris = v.Decouple(dec, dec.Module<DecouplerModule>()!.Impulse);
        Assert.NotNull(debris);

        var relative = debris.Velocity - v.Velocity;
        Assert.True(relative.Y < 0.0, $"le S-IC doit partir vers le bas, Y = {relative.Y:0.000}");
        Assert.InRange(relative.Length(), 0.4, 0.7);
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
    public void Engine_Cuts_Flame_When_Tanks_Are_Dry()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var v = Load("aurore");
        v.RefBody = earth;
        v.Position = new DVec3(earth.Radius + 200e3, 0, 0);
        v.Velocity = new DVec3(0, 7780, 0);
        v.Attitude = DQuat.Identity;
        v.CurrentStage = 0;
        foreach (var e in v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
            e.Active = true;
        v.Throttle = 1.0;
        foreach (var t in v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>())
            t.Amount = 0.0;
        v.StepPhysics(0.02);
        var engines = v.ActiveEngines.ToList();
        Assert.NotEmpty(engines);
        Assert.All(engines, e =>
        {
            Assert.True(e.Flameout);
            Assert.Equal(0.0, e.CurrentThrust);
        });
    }

    [Fact]
    public void Rcs_Jets_Stop_When_Rcs_Is_Off()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var v = Load("mistral_amarrage");
        v.RefBody = earth;
        v.Position = new DVec3(earth.Radius + 200e3, 0, 0);
        v.Velocity = new DVec3(0, 7780, 0);
        v.Attitude = DQuat.Identity;
        var rcs = v.Parts.Select(p => p.Module<RcsModule>()).OfType<RcsModule>().ToList();
        Assert.NotEmpty(rcs);
        v.RcsOn = true;
        v.Translate = new DVec3(1, 0, 0);
        v.StepPhysics(0.02);
        Assert.Contains(rcs, r => r.Firing > 0.0);
        v.RcsOn = false;
        v.Translate = DVec3.Zero;
        v.StepPhysics(0.02);
        Assert.All(rcs, r => Assert.Equal(0.0, r.Firing));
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
