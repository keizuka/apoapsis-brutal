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
}
