using Apoapsis.Core;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Atmosphère : densité, traînée (vitesse limite, stabilité des capsules) et
/// rentrée (échauffement, ablation du bouclier, surchauffe des pièces nues).
/// </summary>
public class AtmosphereTests(ITestOutputHelper output)
{
    private static readonly SolarSystem System = new();

    private static Vessel Load(string id, CelestialBody body)
    {
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == id);
        Assert.NotNull(entry.Craft);
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())!;
        v.RefBody = body;
        v.Throttle = 0.0;
        foreach (var e in v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
            e.Active = false;
        return v;
    }

    private static void Run(Vessel v, double seconds, double dt = 1.0 / 60.0)
    {
        for (var t = 0.0; t < seconds && !v.Crashed; t += dt)
            v.StepPhysics(dt);
    }

    [Fact]
    public void Earth_Density_Follows_The_Standard_Table()
    {
        var air = System.GetBody("earth")!.Atmosphere!;
        Assert.Equal(1.225, air.DensityAt(0.0), 6);
        Assert.Equal(0.4135, air.DensityAt(10_000.0), 6);
        Assert.InRange(air.DensityAt(7_500.0), 0.4135, 0.7364);
        Assert.Equal(0.0, air.DensityAt(150_000.0));
        Assert.InRange(air.SpeedOfSound, 335.0, 345.0);

        var mars = System.GetBody("mars")!.Atmosphere!;
        Assert.Equal(0.02 * Math.Exp(-1.0), mars.DensityAt(11_100.0), 6);
        Assert.Null(System.GetBody("moon")!.Atmosphere);
    }

    [Fact]
    public void No_Drag_In_Vacuum()
    {
        var moon = System.GetBody("moon")!;
        var v = Load("mistral_retour", moon);
        v.Position = new DVec3(moon.Radius + 20_000.0, 0.0, 0.0);
        v.Velocity = new DVec3(0.0, 0.0, 1500.0);
        Run(v, 1.0);
        Assert.Equal(0.0, v.DragForce);
        Assert.Equal(0.0, v.DynamicPressure);
    }

    [Fact]
    public void Capsule_Falls_At_Terminal_Velocity_Heatshield_First()
    {
        var earth = System.GetBody("earth")!;
        var v = Load("mistral_retour", earth);
        var up = DVec3.UnitX;

        // Lâchée à 8 km, inclinée de 40° : le corps émoussé doit se redresser bouclier en bas.
        v.Attitude = DQuat.FromAxisAngle(DVec3.UnitZ, 40.0 * Math.PI / 180.0) * DQuat.FromTo(DVec3.UnitY, up);
        v.Position = up * (earth.Radius + 8_000.0);
        v.Velocity = Vessel.SurfaceVelocity(earth, v.Position);

        Run(v, 60.0);

        var air = v.Velocity - Vessel.SurfaceVelocity(earth, v.Position);
        var falling = -air.Dot(v.Position.Normalized());
        var g = earth.Mu / v.Position.LengthSquared();
        output.WriteLine($"altitude {v.AltitudeM:0} m, chute {falling:0.0} m/s, traînée {v.DragForce / 1000:0.0} kN, poids {v.Mass * g / 1000:0.0} kN, nez·haut {v.Nose.Dot(v.Position.Normalized()):0.00}");

        Assert.InRange(falling, 20.0, 250.0);
        Assert.InRange(v.DragForce / (v.Mass * g), 0.8, 1.2); // traînée ≈ poids : vitesse limite
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.9, "la capsule devrait descendre bouclier en bas");
    }

    [Fact]
    public void Reentry_Heats_The_Shield_And_Burns_Ablator()
    {
        var earth = System.GetBody("earth")!;
        var v = Load("mistral_retour", earth);
        var up = DVec3.UnitX;
        var east = DVec3.UnitZ;

        // 75 km, 7,6 km/s, pente -1,5°, bouclier face au vent.
        var dir = (east * Math.Cos(-0.026) + up * Math.Sin(-0.026)).Normalized();
        v.Position = up * (earth.Radius + 75_000.0);
        v.Velocity = dir * 7_600.0;
        v.Attitude = DQuat.FromTo(DVec3.UnitY, -dir);

        var shield = v.Parts.Select(p => p.Module<HeatshieldModule>()).OfType<HeatshieldModule>().Single();
        var ablatorBefore = shield.Ablator;
        var peak = 0.0;
        for (var t = 0.0; t < 240.0 && !v.Crashed; t += 1.0 / 30.0)
        {
            v.StepPhysics(1.0 / 30.0);
            peak = Math.Max(peak, shield.Part.Temperature);
        }

        output.WriteLine($"T max bouclier {peak:0} K, ablateur {shield.Ablator:0}/{ablatorBefore:0} kg, altitude {v.AltitudeM / 1000:0.0} km, vitesse air {v.AirSpeed:0} m/s, événements : {string.Join(" ; ", v.Events)}");

        Assert.True(peak > shield.AblateTemp, "le bouclier devrait chauffer jusqu'à l'ablation");
        Assert.True(shield.Ablator < ablatorBefore, "l'ablateur devrait être consommé");
        Assert.Contains(v.Parts, p => p.Module<CommandModule>() is not null); // la capsule survit
        Assert.True(v.AirSpeed < 2_000.0, "la rentrée devrait freiner la capsule");
    }

    [Fact]
    public void Reentry_Blacks_Out_The_Radio_And_Lift_Steers_By_Roll()
    {
        var earth = System.GetBody("earth")!;
        var up = DVec3.UnitX;
        var east = DVec3.UnitZ;
        var dir = (east * Math.Cos(-0.026) + up * Math.Sin(-0.026)).Normalized();

        // Deux capsules identiques, l'une roulée de 180° : la portance les écarte.
        (DVec3 Position, bool Blackout, bool StartsClear) Fly(double roll)
        {
            var v = Load("mistral_retour", earth);
            v.Position = up * (earth.Radius + 75_000.0);
            v.Velocity = dir * 7_600.0;
            v.Attitude = DQuat.FromAxisAngle(-dir, roll) * DQuat.FromTo(DVec3.UnitY, -dir);
            var startsClear = !v.RadioBlackout;
            var blackout = false;
            for (var t = 0.0; t < 200.0 && !v.Crashed; t += 1.0 / 30.0)
            {
                v.StepPhysics(1.0 / 30.0);
                blackout |= v.RadioBlackout;
            }
            return (v.Position, blackout, startsClear);
        }

        var a = Fly(0.0);
        var b = Fly(Math.PI);
        var spread = (a.Position - b.Position).Length();
        output.WriteLine($"écart entre les deux trajectoires : {spread / 1000:0.0} km");
        Assert.True(a.StartsClear);
        Assert.True(a.Blackout, "la gaine de plasma devrait couper la radio");
        Assert.True(spread > 5_000.0, $"la portance devrait écarter les trajectoires ({spread:0} m)");
    }

    [Fact]
    public void Unprotected_Rocket_Burns_Up_On_Reentry()
    {
        var earth = System.GetBody("earth")!;
        var v = Load("aurore", earth);
        var up = DVec3.UnitX;
        var east = DVec3.UnitZ;

        // Nez en avant dans la haute atmosphère à vitesse orbitale : pas de bouclier.
        var dir = (east * Math.Cos(-0.03) + up * Math.Sin(-0.03)).Normalized();
        v.Position = up * (earth.Radius + 65_000.0);
        v.Velocity = dir * 7_700.0;
        v.Attitude = DQuat.FromTo(DVec3.UnitY, dir);

        Run(v, 120.0, 1.0 / 30.0);

        output.WriteLine(string.Join(" ; ", v.Events));
        Assert.Contains(v.Events, e => e.Contains("surchauffe"));
    }

    [Fact]
    public void Capsule_Lands_Softly_Under_Parachutes()
    {
        var earth = System.GetBody("earth")!;
        var v = Load("mistral_retour", earth);
        v.Ground = new SphereGround(earth);
        var up = DVec3.UnitX;
        v.Attitude = DQuat.FromTo(DVec3.UnitY, up);
        v.Position = up * (earth.Radius + 8_000.0);
        v.Velocity = Vessel.SurfaceVelocity(earth, v.Position) - up * 150.0;
        v.CurrentStage = v.MaxStage + 1;
        v.ActivateNextStage(); // arme les parachutes (étage 0)

        var chutes = v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>().ToList();
        Assert.NotEmpty(chutes);
        Assert.All(chutes, c => Assert.Equal(ParachuteState.Armed, c.State));

        var states = new HashSet<ParachuteState>();
        var impact = 0.0;
        for (var t = 0.0; t < 900.0 && !v.Landed && !v.Crashed; t += 1.0 / 30.0)
        {
            var before = -(v.Velocity - Vessel.SurfaceVelocity(earth, v.Position)).Dot(v.Position.Normalized());
            v.StepPhysics(1.0 / 30.0);
            foreach (var c in chutes)
                states.Add(c.State);
            if (v.ContactCount > 0 && impact == 0.0)
                impact = before;
        }

        output.WriteLine($"toucher à {impact:0.0} m/s, posé {v.Landed}, écrasé {v.Crashed}, états {string.Join(",", states)}");
        Assert.Contains(ParachuteState.Drogue, states);
        Assert.Contains(ParachuteState.Deployed, states);
        Assert.False(v.Crashed, "la capsule s'est écrasée sous parachute");
        Assert.InRange(impact, 0.5, 10.0);

        // Posée : les voiles sont larguées.
        for (var t = 0.0; t < 5.0; t += 1.0 / 30.0)
            v.StepPhysics(1.0 / 30.0);
        Assert.All(chutes, c => Assert.Equal(ParachuteState.Cut, c.State));
    }
}
