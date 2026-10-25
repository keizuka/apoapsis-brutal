using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

public class MechJebTests(ITestOutputHelper output)
{
    [Fact]
    public void Maneuver_Planner_Changes_Apoapsis_Inclination_And_Plans_A_Hohmann_Transfer()
    {
        var game = new Apoapsis.Game.Game();
        var v = game.Vessel;
        var R = v.RefBody.Radius;
        var planner = game.Maneuvers;

        var apo = planner.ChangeApoapsis(v, 500e3)!;
        var after = ManeuverPlanner.OrbitAfter(v.OsculatingOrbit, apo);
        output.WriteLine($"apoapse visée 500 km : {(after.Apoapsis() - R) / 1000:0.0} km");
        Assert.InRange(after.Apoapsis() - R, 495e3, 505e3);
        planner.Nodes.Clear();

        var inc = planner.ChangeInclination(v, 0.0)!;
        var flat = ManeuverPlanner.OrbitAfter(v.OsculatingOrbit, inc);
        output.WriteLine($"inclinaison : {v.OsculatingOrbit.Inclination() * 180 / Math.PI:0.0}° → {flat.Inclination() * 180 / Math.PI:0.00}°");
        Assert.True(flat.Inclination() * 180.0 / Math.PI < 0.5);
        planner.Nodes.Clear();

        // Cible sur une orbite à 400 km, dans le même plan.
        var station = game.SpawnStation(distance: 300.0)!;
        var orbit = v.OsculatingOrbit;
        var r = orbit.PositionAt(game.System.Ut);
        var vel = orbit.VelocityAt(game.System.Ut);
        var high = Orbit.FromState(r.Normalized() * (R + 400e3), vel.Normalized() * Math.Sqrt(orbit.Mu / (R + 400e3)), orbit.Mu, game.System.Ut);
        station.Position = high.PositionAt(game.System.Ut + 1500.0);
        station.Velocity = high.VelocityAt(game.System.Ut + 1500.0);
        station.Ut = game.System.Ut;
        var node = planner.HohmannTo(v, station, game.System.Ut)!;
        var transfer = ManeuverPlanner.OrbitAfter(v.OsculatingOrbit, node);
        var (_, distance) = planner.ClosestApproach(v, station, game.System.Ut);
        output.WriteLine($"Hohmann : Δv {node.Dv.X:0.0} m/s, apoapse {(transfer.Apoapsis() - R) / 1000:0} km, rencontre à {distance / 1000:0.0} km");
        Assert.InRange(transfer.Apoapsis() - R, 390e3, 410e3);
        Assert.True(distance < 20e3, $"rencontre à {distance / 1000:0} km");
    }

    private static (Apoapsis.Game.Game, Vessel) Plane(double altitude, double speed, Func<DVec3, DVec3, DVec3, DVec3> heading)
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("faucon"));
        var v = game.Vessel;
        var (up, north, east) = Autopilot.Local(v);
        var fwd = heading(up, north, east);
        v.Position = up * (v.RefBody.Radius + altitude);
        (up, north, east) = Autopilot.Local(v);
        v.Attitude = DQuat.FromBasis(fwd.Cross(up), fwd, up);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + fwd * speed;
        v.AngularVelocity = DVec3.Zero;
        v.Throttle = 0.5;
        v.GearDown = false;
        return (game, v);
    }

    [Fact]
    public void Aircraft_Autopilot_Holds_Altitude_Heading_And_Speed()
    {
        var (game, v) = Plane(3000.0, 140.0, (up, n, e) => e);
        game.Autopilot.StartAircraft(v);
        game.Autopilot.HoldHeading = 0.0;
        game.Autopilot.HoldAltitude = 3500.0;
        game.Autopilot.HoldSpeed = 130.0;
        for (var t = 0.0; t < 150.0 && !v.Crashed; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var (heading, _, _) = Autopilot.Angles(v);
        var altitude = v.Position.Length() - v.RefBody.Radius;
        var speed = (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length();
        output.WriteLine($"cap {heading:0}, altitude {altitude:0} m, vitesse {speed:0} m/s");
        Assert.False(v.Crashed);
        Assert.True(Math.Min(heading, 360.0 - heading) < 15.0, $"cap {heading:0}");
        Assert.InRange(altitude, 3200.0, 3800.0);
        Assert.InRange(speed, 100.0, 160.0);
    }

    [Fact]
    public void Aircraft_Lands_On_The_Kourou_Runway()
    {
        var game0 = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game0.Launch("faucon"));
        var runway = game0.NearestRunway(game0.Vessel)!.Value;
        var game = game0;
        var v = game.Vessel;
        var up = runway.Threshold.Normalized();
        var axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
        var start = runway.Threshold - axis * 9000.0;
        v.Position = start.Normalized() * (v.RefBody.Radius + runway.Level + 550.0);
        var u2 = v.Position.Normalized();
        v.Attitude = DQuat.FromBasis(axis.Cross(u2), axis, u2);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + axis * 95.0;
        v.AngularVelocity = DVec3.Zero;
        v.Throttle = 0.5;
        Assert.True(game.Autopilot.StartRunwayLanding(game, v));
        var t = 0.0;
        var phase = "";
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 500.0 && !v.Crashed)
        {
            game.Update(1.0 / 50.0);
            t += 1.0 / 50.0;
            var p = game.Autopilot.Phase.Split(' ')[0];
            if (p != phase || Math.Abs(t % 8.0) < 0.01)
            {
                phase = p;
                output.WriteLine($"{t:0} s : {game.Autopilot.Phase}, h {v.Position.Length() - v.RefBody.Radius - runway.Level:0} m");
            }
        }
        var rw = game.NearestRunway(v)!.Value;
        var ax = (rw.Axis - v.Position.Normalized() * rw.Axis.Dot(v.Position.Normalized())).Normalized();
        var lateral = (v.Position - rw.Threshold).Dot(ax.Cross(v.Position.Normalized()));
        var along = (v.Position - rw.Threshold).Dot(ax);
        output.WriteLine($"fin {t:0} s, détruit {v.Crashed}, sur roues {v.GroundedWheels}, écart latéral {lateral:0.0} m, après le seuil {along:0} m");
        Assert.False(v.Crashed);
        Assert.Equal(AutopilotMode.Off, game.Autopilot.Mode);
        Assert.True(Math.Abs(lateral) < 30.0);
        Assert.InRange(along, 0.0, 2550.0);
    }
}
