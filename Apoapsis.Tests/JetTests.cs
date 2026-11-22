using Apoapsis.Core;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Réacteurs : ils brûlent l'oxygène de l'air. Ni dans le vide, ni sur la Lune, ni dans le CO₂ de Mars ;
/// moins de poussée en altitude, plus rien vers 26 km ni au-delà de leur Mach limite ; montée en régime.
/// </summary>
public class JetTests(ITestOutputHelper output)
{
    private static Vessel Faucon(CelestialBody body, double altitude, double airspeed)
    {
        var catalog = PartCatalog.LoadEmbedded();
        var v = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "faucon").Craft, catalog)!;
        v.RefBody = body;
        var up = DVec3.UnitX;
        var north = DVec3.UnitY;
        v.Attitude = DQuat.FromBasis(north.Cross(up), north, up);
        v.Position = up * (body.Radius + altitude);
        v.Velocity = Vessel.SurfaceVelocity(body, v.Position) + north * airspeed;
        v.CurrentStage = v.MaxStage + 1;
        v.ActivateNextStage();
        v.Throttle = 1.0;
        return v;
    }

    private static double Thrust(Vessel v) =>
        v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().Where(e => e.AirBreathing).Sum(e => e.CurrentThrust);

    private static double ThrustAfter(Vessel v, double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.02)
            v.StepPhysics(0.02);
        return Thrust(v);
    }

    [Fact]
    public void Jets_Need_Oxygen()
    {
        var system = new SolarSystem();
        var earth = system.GetBody("earth")!;
        var low = ThrustAfter(Faucon(earth, 1000.0, 150.0), 6.0);
        output.WriteLine($"Terre 1 km : {low / 1000:0} kN");
        Assert.True(low > 20_000.0);

        foreach (var id in new[] { "moon", "mars" })
        {
            var v = Faucon(system.GetBody(id)!, 1000.0, 150.0);
            Assert.Equal(0.0, ThrustAfter(v, 6.0));
            Assert.Contains("pas d'air", v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().First(e => e.AirBreathing).Status());
        }
        // En orbite terrestre : le vide.
        Assert.Equal(0.0, ThrustAfter(Faucon(earth, 200_000.0, 7800.0), 2.0));
    }

    [Fact]
    public void Jet_Thrust_Falls_With_Altitude_And_Mach()
    {
        var engine = new EngineModule { AirBreathing = true, MaxMach = 2.4 };
        var sea = engine.AirFactor(1.225, 0.5, true);
        var high = engine.AirFactor(0.1948, 0.5, true); // 15 km
        Assert.InRange(high / sea, 0.2, 0.4);
        Assert.Equal(0.0, engine.AirFactor(0.01841, 0.5, true)); // 30 km : éteint
        Assert.Equal(0.0, engine.AirFactor(1.225, 2.4, true)); // à sa limite de Mach
        Assert.True(engine.AirFactor(1.225, 1.5, true) > sea); // compression dynamique
        Assert.Equal(1.0, new EngineModule().AirFactor(0.0, 0.0, false)); // une fusée n'en dépend pas
    }

    [Fact]
    public void Jet_Spools_Up()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var v = Faucon(earth, 1000.0, 150.0);
        var early = ThrustAfter(v, 0.5);
        var later = ThrustAfter(v, 6.0);
        output.WriteLine($"0,5 s : {early / 1000:0} kN, 6,5 s : {later / 1000:0} kN");
        Assert.True(early < later * 0.4, "plein régime dès l'allumage");
    }

    /// <summary>Entrées d'air obligatoires : sans elles, pas de poussée ; trop petites, poussée réduite ; l'atelier prévient.</summary>
    [Fact]
    public void Jets_Need_Intakes()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var full = ThrustAfter(Faucon(earth, 1000.0, 150.0), 6.0);

        var half = Faucon(earth, 1000.0, 150.0);
        var scoops = half.Parts.Where(p => p.Module<IntakeModule>() is not null).ToList();
        Assert.Equal(2, scoops.Count);
        Assert.Empty(StageStats.FuelProblems(half.Parts));
        scoops[0].Module<IntakeModule>()!.Area = 0.0;
        var reduced = ThrustAfter(half, 6.0);
        output.WriteLine($"deux écopes {full / 1000:0} kN, une seule {reduced / 1000:0} kN");
        Assert.InRange(reduced / full, 0.45, 0.65);
        Assert.Contains(StageStats.FuelProblems(half.Parts), p => p.Contains("réduite"));

        var none = Faucon(earth, 1000.0, 150.0);
        foreach (var i in none.Parts.Select(p => p.Module<IntakeModule>()).OfType<IntakeModule>())
            i.Area = 0.0;
        Assert.Equal(0.0, ThrustAfter(none, 6.0));
        Assert.Contains("entrée d'air", none.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().First(e => e.AirBreathing).Status());
        Assert.Contains(StageStats.FuelProblems(none.Parts), p => p.Contains("sans entrée d'air"));
    }

    /// <summary>Kérosène : les réservoirs d'avion n'alimentent que les réacteurs, et les réacteurs ne boivent qu'eux.</summary>
    [Fact]
    public void Kerosene_Is_For_Jets_Only()
    {
        var kero = new TankModule { Fuel = TankModule.Kerosene };
        var generic = new TankModule();
        Assert.True(kero.Feeds(TankModule.Kerosene));
        Assert.False(kero.Feeds(""));
        Assert.False(kero.Feeds("kerolox"));
        Assert.False(generic.Feeds(TankModule.Kerosene));
        Assert.True(generic.Feeds("kerolox"));
        var catalog = PartCatalog.LoadEmbedded();
        Assert.Equal(TankModule.Kerosene, catalog.Templates["jet_martinet"].Module<EngineModule>()!.Fuel);
        Assert.Equal(TankModule.Kerosene, catalog.Templates["tank_fs4"].Module<TankModule>()!.Fuel);
    }

    [Fact]
    public void Afterburner_Adds_Thrust_And_Burns_Much_More()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var foudre = catalog.Templates["jet_foudre"].Module<EngineModule>()!;
        Assert.Equal(1.5, foudre.AfterburnerThrust);
        // Faucon dont le Martinet devient un Foudre (même place), entrées d'air suffisantes.
        var earth = new SolarSystem().GetBody("earth")!;
        double Run(bool reheat)
        {
            var v = Faucon(earth, 1000.0, 150.0);
            var e = v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().First(x => x.AirBreathing);
            (e.ThrustVac, e.IspVac, e.AfterburnerThrust, e.AfterburnerIsp, e.IntakeNeed) = (foudre.ThrustVac, foudre.IspVac, 1.5, foudre.AfterburnerIsp, 0.1);
            v.AfterburnerOn = reheat;
            var fuel0 = v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().Sum(t => t.Amount);
            var thrust = ThrustAfter(v, 6.0);
            var burnt = fuel0 - v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().Sum(t => t.Amount);
            output.WriteLine($"postcombustion {reheat} : {thrust / 1000:0} kN, {burnt:0.0} kg en 6 s");
            return thrust / burnt;
        }
        var dry = Run(false);
        var wet = Run(true);
        Assert.InRange(wet / dry, 0.4, 0.6); // poussée par kilo brûlé divisée par deux
    }

    /// <summary>Moteur combiné : réacteur au sol, fusée en altitude (et retour en descendant) ; Δv de l'atelier en fusée.</summary>
    [Fact]
    public void Combined_Engine_Switches_To_Rocket_When_Air_Runs_Out()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var template = catalog.Templates["jet_sterne"].Module<EngineModule>()!;
        Assert.True(template.Combined);
        Assert.Equal(345.0, template.VacuumMode()!.Value.IspVac);

        var earth = new SolarSystem().GetBody("earth")!;
        var v = Faucon(earth, 1000.0, 150.0);
        var e = v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().First(x => x.AirBreathing);
        (e.Combined, e.OtherThrust, e.OtherIspVac, e.OtherIspSl, e.OtherFuel) = (true, 320_000.0, 345.0, 290.0, "");
        e.IntakeNeed = 0.5;
        // Le petit réservoir du Faucon devient un réservoir fusée (LOX / kérosène) pour le mode fusée.
        v.Parts.First(p => p.Id == "tank_fs2").Module<TankModule>()!.Fuel = "";
        ThrustAfter(v, 3.0);
        Assert.True(e.AirBreathing, "réacteur dans l'air dense");

        // Haute altitude : plus assez d'air, il passe en fusée et pousse dans le vide.
        v.Position = v.Position.Normalized() * (earth.Radius + 40_000.0);
        ThrustAfter(v, 0.5);
        var rocket = e.CurrentThrust;
        Assert.False(e.AirBreathing, "fusée en altitude");
        Assert.True(rocket > 200_000.0, $"{rocket / 1000:0} kN en fusée");
        Assert.Contains("fusée", e.Status());

        v.Position = v.Position.Normalized() * (earth.Radius + 2000.0);
        v.Velocity = Vessel.SurfaceVelocity(earth, v.Position) + v.Velocity.Normalized() * 150.0;
        ThrustAfter(v, 0.5);
        Assert.True(e.AirBreathing, "retour en réacteur");
    }

    /// <summary>Écope : pleine jusqu'à Mach 1,6 puis étranglée ; prise à cône : pleine jusqu'à Mach 3,5.</summary>
    [Fact]
    public void Scoops_Choke_Above_Their_Mach()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var scoop = catalog.Templates["intake_radiale"].Module<IntakeModule>()!;
        var cone = catalog.Templates["intake_nez"].Module<IntakeModule>()!;
        Assert.Equal(scoop.Area, scoop.AreaAt(1.5));
        Assert.InRange(scoop.AreaAt(2.6) / scoop.Area, 0.45, 0.55);
        Assert.Equal(cone.Area, cone.AreaAt(3.0));
    }
}
