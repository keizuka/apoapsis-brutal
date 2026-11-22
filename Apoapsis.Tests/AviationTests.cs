using Apoapsis.Core;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Aides au vol des avions : guide d'approche vers la piste (pente de 3°, écart d'axe).</summary>
public class AviationTests(ITestOutputHelper output)
{
    [Fact]
    public void Approach_Guide_Reads_The_Glide_Slope_And_The_Axis()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("faucon"));
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        Assert.Null(game.Approach()); // au sol
        var v = game.Vessel;
        var runway = game.NearestRunway(v)!.Value;
        var up = runway.Threshold.Normalized();
        var axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
        var side = axis.Cross(up);
        var aim = runway.Threshold + axis * 200.0;

        // 8 km avant le point visé, sur la pente de 3°, 100 m à droite de l'axe, en vol vers la piste.
        var at = aim - axis * 8000.0 + side * 100.0;
        v.Position = at.Normalized() * (v.RefBody.Radius + runway.Level + Math.Tan(3.0 * Math.PI / 180.0) * 8000.0);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + axis * 80.0;
        v.GearDown = false;
        game.Update(0.02);
        var a = game.Approach();
        Assert.NotNull(a);
        output.WriteLine($"{a!.Value.Runway} : {a.Value.Distance:0} m, écart {a.Value.Lateral:0} m, pente {a.Value.Glide:0.00}°");
        Assert.InRange(a.Value.Glide, 2.8, 3.2);
        Assert.InRange(a.Value.Lateral, 80.0, 120.0);
        Assert.InRange(a.Value.Distance, 7800.0, 8200.0);
        // Aiguilles ILS : 100 m à 10 km de l'antenne d'alignement ≈ 0,6° ; sur la pente ; pas de balise ici.
        Assert.InRange(a.Value.Localizer, 0.4, 0.8);
        Assert.InRange(a.Value.GlideError, -0.2, 0.2);
        Assert.Null(a.Value.Marker);
        Assert.InRange(a.Value.Dme, 7700.0, 8300.0);

        // Au-dessus de la balise extérieure (7,2 km du seuil), puis de la médiane.
        foreach (var (before, marker) in new[] { (7400.0, "OM"), (1250.0, "MM") })
        {
            var p = aim - axis * before;
            v.Position = p.Normalized() * (v.RefBody.Radius + runway.Level + Math.Tan(3.0 * Math.PI / 180.0) * before);
            v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + axis * 80.0;
            game.Update(0.02);
            Assert.Equal(marker, game.Approach()?.Marker);
        }
    }

    /// <summary>Ralliement : le pilote automatique met le cap sur une destination au nord-est et tourne vers elle.</summary>
    [Fact]
    public void Autopilot_Homes_On_A_Destination()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("faucon"));
        game.Update(0.02);
        var v = game.Vessel;
        var (up, north, east) = Apoapsis.Game.Autopilot.Local(v);
        // En vol à 2 km, cap au sud, 150 m/s.
        v.Position = up * (v.RefBody.Radius + 2000.0) + v.Position - up * v.Position.Dot(up);
        v.Position = v.Position.Normalized() * (v.RefBody.Radius + 2000.0);
        v.GearDown = false;
        (up, north, east) = Apoapsis.Game.Autopilot.Local(v);
        v.Attitude = DQuat.FromBasis(-north.Cross(up), -north, up);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) - north * 150.0;
        var goal = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "rover_mule").Craft, game.Catalog)!;
        goal.Name = "Base nord-est";
        goal.RefBody = v.RefBody;
        goal.Position = (v.Position + (north + east).Normalized() * 30_000.0).Normalized() * v.RefBody.Radius;
        // La destination tourne avec la Terre (comme une structure posée).
        var ground = Apoapsis.Game.BodyFrame.At(v.RefBody, game.System.Ut).ToBody(goal.Position);

        game.Autopilot.StartAircraft(v);
        (game.Autopilot.HoldAltitude, game.Autopilot.HoldSpeed) = (2000.0, 150.0);
        game.Autopilot.Destination = goal;
        for (var t = 0.0; t < 60.0; t += 0.02)
        {
            goal.Position = Apoapsis.Game.BodyFrame.At(v.RefBody, game.System.Ut).ToInertial(ground);
            game.Update(0.02);
        }
        var (heading, _, _) = Apoapsis.Game.Autopilot.Angles(v);
        output.WriteLine($"cap {heading:0}°, visé {game.Autopilot.HoldHeading:0}°, {game.Autopilot.Phase}");
        Assert.InRange(game.Autopilot.HoldHeading, 30.0, 60.0);
        Assert.InRange(heading, 20.0, 70.0);
        Assert.False(v.Crashed);
    }

    /// <summary>Vent : présent sur Terre et sur Mars, plus fort en altitude, absent sur la Lune ; l'avion le sent dans sa vitesse air.</summary>
    [Fact]
    public void Wind_Blows_Stronger_Aloft_And_Moves_The_Air()
    {
        var system = new SolarSystem();
        var earth = system.GetBody("earth")!;
        var at = new DVec3(0.3, 0.4, 0.86).Normalized() * earth.Radius;
        var ground = Wind.At(earth, at, 10.0, 1e6).Length();
        var aloft = Wind.At(earth, at, 10_000.0, 1e6).Length();
        output.WriteLine($"vent au sol {ground:0.0} m/s, à 10 km {aloft:0.0} m/s");
        Assert.InRange(ground, 0.3, 15.0);
        Assert.True(aloft > ground * 2.0);
        Assert.Equal(0.0, Wind.At(system.GetBody("moon")!, at, 10.0, 1e6).Length());
        Assert.True(Wind.At(system.GetBody("mars")!, at, 10.0, 1e6).Length() > 0.0);
        // Il souffle à l'horizontale.
        var w = Wind.At(earth, at, 500.0, 1e6);
        Assert.InRange(Math.Abs(w.Normalized().Dot(at.Normalized())), 0.0, 1e-9);
    }

    /// <summary>Plein de kérosène : à l'arrêt sur la piste, la pompe remplit les réservoirs (payant en carrière), pas en vol.</summary>
    [Fact]
    public void Kerosene_Refuel_On_The_Runway()
    {
        var game = new Apoapsis.Game.Game { Career = true, Site = Apoapsis.Game.LaunchSite.Find("lfpg") };
        game.Missions.Funds = 100_000;
        Assert.True(game.Launch("faucon"));
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        var tanks = game.Vessel.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().Where(t => t.Fuel == TankModule.Kerosene).ToList();
        Assert.NotEmpty(tanks);
        Assert.False(game.CanRefuel); // déjà plein
        foreach (var tank in tanks)
            tank.Amount *= 0.5;
        var missing = game.KeroseneMissing;
        Assert.True(game.CanRefuel);
        var funds = game.Missions.Funds;
        Assert.Equal("", game.ToggleRefuel());
        for (var t = 0.0; t < missing / Apoapsis.Game.Game.RefuelRate + 2.0; t += 0.02)
            game.Update(0.02);
        Assert.Null(game.Refueling);
        Assert.True(game.KeroseneMissing < 1.0);
        Assert.InRange(funds - game.Missions.Funds, missing * Apoapsis.Game.Game.KerosenePrice * 0.99, missing * Apoapsis.Game.Game.KerosenePrice * 1.01);

        // En vol : pas de plein.
        var v = game.Vessel;
        v.Position = v.Position.Normalized() * (v.Position.Length() + 1000.0);
        game.Update(0.02);
        Assert.False(game.CanRefuel);
    }

    /// <summary>Traînées de condensation au-dessus de 8 km (pas en dessous) ; fumée des pneus au contact de la piste.</summary>
    [Fact]
    public void Contrails_High_Up_And_Tire_Smoke_On_Touchdown()
    {
        var game = new Apoapsis.Game.Game { Site = Apoapsis.Game.LaunchSite.Find("lfpg") };
        Assert.True(game.Launch("faucon"));
        for (var t = 0.0; t < 1.0; t += 0.02)
            game.Update(0.02);
        var v = game.Vessel;
        var runway = game.NearestRunway(v)!.Value;
        var up = v.Position.Normalized();
        var axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
        int Contrails(double altitude)
        {
            game.Smoke.Clear();
            for (var t = 0.0; t < 4.0; t += 0.02)
            {
                v.Position = up * (v.RefBody.Radius + runway.Level + altitude);
                v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + axis * 220.0;
                v.Attitude = DQuat.FromBasis(axis.Cross(up), axis, up);
                v.Throttle = 1.0;
                game.Update(0.02);
            }
            return game.Smoke.ContrailPuffs;
        }
        v.GearDown = false;
        Assert.Equal(0, Contrails(3000.0));
        Assert.True(Contrails(10_000.0) > 20);

        // Posé sur la piste à 70 m/s, train sorti : les pneus fument.
        v.GearDown = true;
        foreach (var w in v.Wheels)
            w.Extension = 1.0;
        v.Throttle = 0.0;
        var before = game.Smoke.TireSmokes;
        runway = game.NearestRunway(v)!.Value; // la Terre a tourné pendant le vol
        up = runway.Threshold.Normalized();
        axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
        v.Attitude = DQuat.FromBasis(axis.Cross(up), axis, up);
        v.Position = runway.Threshold.Normalized() * (v.RefBody.Radius + runway.Level + Apoapsis.Game.Game.RestHeight(v) + 0.6);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + axis * 70.0 - v.Position.Normalized() * 1.5;
        v.AngularVelocity = DVec3.Zero;
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        Assert.True(game.Smoke.TireSmokes > before, "pas de fumée au contact");
    }
}
