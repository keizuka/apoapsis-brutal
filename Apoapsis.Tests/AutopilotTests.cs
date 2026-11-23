using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

public class AutopilotTests(ITestOutputHelper output)
{
    [Fact]
    public void Ascent_Reaches_Orbit_From_Kourou()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        var v = game.Vessel;
        game.Autopilot.StartAscent(200e3);
        var t = 0.0;
        var lastPhase = "";
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1500.0 && !v.Crashed)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
            if (game.Autopilot.Phase != lastPhase)
            {
                lastPhase = game.Autopilot.Phase;
                output.WriteLine($"{t:0} s : {lastPhase}, {v.AltitudeM / 1000:0.0} km, apo {(v.OsculatingOrbit.Apoapsis() - v.RefBody.Radius) / 1000:0} km");
            }
        }
        var orbit = v.OsculatingOrbit;
        var peri = orbit.Periapsis() - v.RefBody.Radius;
        output.WriteLine($"fin à {t:0} s : {(orbit.Apoapsis() - v.RefBody.Radius) / 1000:0} × {peri / 1000:0} km");
        Assert.False(v.Crashed);
        Assert.Equal(AutopilotMode.Off, game.Autopilot.Mode);
        Assert.True(peri > 150e3, $"périapse {peri / 1000:0} km");
        // Contrats remplis en chemin.
        Assert.Contains("karman", game.Missions.Done);
        Assert.Contains("orbite", game.Missions.Done);
        Assert.True(game.Missions.Funds >= 480_000);
    }
}

public class MercuryAtlasTests(ITestOutputHelper output)
{
    [Fact]
    public void Mercury_Atlas_Puts_Friendship_7_In_Orbit()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("mercury_atlas"));
        var v = game.Vessel;
        output.WriteLine($"masse au départ {v.Mass / 1000:0.0} t");
        Assert.InRange(v.Mass, 110_000.0, 125_000.0);
        game.Autopilot.StartAscent(160e3);
        var t = 0.0;
        var phase = "";
        var stages = v.CurrentStage;
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1200.0 && !v.Crashed)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
            if (game.Autopilot.Phase != phase || v.CurrentStage != stages)
            {
                (phase, stages) = (game.Autopilot.Phase, v.CurrentStage);
                output.WriteLine($"{t:0} s : {phase}, étage {stages}, {v.AltitudeM / 1000:0.0} km, {v.Mass / 1000:0.0} t, apo {(v.OsculatingOrbit.Apoapsis() - v.RefBody.Radius) / 1000:0} km");
            }
        }
        var orbit = v.OsculatingOrbit;
        var peri = orbit.Periapsis() - v.RefBody.Radius;
        output.WriteLine($"fin à {t:0} s : {(orbit.Apoapsis() - v.RefBody.Radius) / 1000:0} × {peri / 1000:0} km, {v.Mass / 1000:0.00} t");
        Assert.False(v.Crashed);
        Assert.True(peri > 120e3, $"périapse {peri / 1000:0} km");
        Assert.Contains(v.Parts, p => p.Id == "mercury_capsule");
    }
}

public class GeminiTitanTests(ITestOutputHelper output)
{
    [Fact]
    public void Gemini_Titan_II_Reaches_Orbit_With_Fire_In_The_Hole_Staging()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("gemini_titan"));
        var v = game.Vessel;
        output.WriteLine($"masse au départ {v.Mass / 1000:0.0} t");
        Assert.InRange(v.Mass, 145_000.0, 160_000.0);
        game.Autopilot.StartAscent(200e3);
        var t = 0.0;
        var stage = v.CurrentStage;
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1200.0 && !v.Crashed)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
            if (v.CurrentStage != stage)
            {
                stage = v.CurrentStage;
                output.WriteLine($"{t:0} s : étage {stage}, {v.AltitudeM / 1000:0.0} km, {v.Mass / 1000:0.0} t, apo {(v.OsculatingOrbit.Apoapsis() - v.RefBody.Radius) / 1000:0} km");
            }
        }
        var orbit = v.OsculatingOrbit;
        var peri = orbit.Periapsis() - v.RefBody.Radius;
        output.WriteLine($"fin à {t:0} s : {(orbit.Apoapsis() - v.RefBody.Radius) / 1000:0} × {peri / 1000:0} km, {v.Mass / 1000:0.00} t");
        Assert.False(v.Crashed);
        Assert.True(peri > 150e3, $"périapse {peri / 1000:0} km");
        Assert.Contains(v.Parts, p => p.Id == "gemini_capsule");
        Assert.DoesNotContain(v.Parts, p => p.Id == "titan_lr87");
    }
}

public class AutopilotGuidanceTests(ITestOutputHelper output)
{
    [Fact]
    public void Lunar_Module_Lands_With_Apollo_Guidance_From_15_Km()
    {
        var game = new Apoapsis.Game.Game();
        game.LaunchBody = game.System.GetBody("moon");
        game.LaunchHeight = 15_000.0;
        Assert.True(game.Launch("apollo_lm"));
        var v = game.Vessel;
        game.Autopilot.StartLunarLanding(game);
        var t = 0.0;
        var phase = "";
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1200.0)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
            if (game.Autopilot.Phase != phase)
            {
                phase = game.Autopilot.Phase;
                var s = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
                output.WriteLine($"{t:0} s : {phase}, {game.RadarAltitude:0} m, {s.Length():0.0} m/s");
            }
        }
        output.WriteLine($"fin {t:0} s, posé {v.Landed}, détruit {v.Crashed}, ergols {v.Parts.Sum(p => p.Module<TankModule>()?.Amount ?? 0):0} kg");
        Assert.False(v.Crashed);
        Assert.True(v.Landed);
    }

    [Fact]
    public void Rendezvous_And_Docking_Autopilot_Docks_With_The_Station()
    {
        var game = new Apoapsis.Game.Game();
        game.System.Ut = 0.0;
        Assert.True(game.Launch("mistral_amarrage"));
        var station = game.SpawnStation(distance: 1500.0)!;
        // Un peu de vitesse relative, comme après une manœuvre imparfaite.
        game.Vessel.Velocity += new DVec3(0.0, 2.0, 0.0);
        Assert.Same(station, game.Target); // SpawnStation la cible
        Assert.True(game.Autopilot.StartRendezvous(game));
        var t = 0.0;
        var phase = "";
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1500.0)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
            var p = game.Autopilot.Phase.Split(' ')[0];
            if (p != phase)
            {
                phase = p;
                output.WriteLine($"{t:0} s : {game.Autopilot.Phase}");
            }
        }
        output.WriteLine($"fin {t:0} s : {game.Autopilot.Mode} {game.Autopilot.Phase}, pièces {game.Vessel.Parts.Count},");
        Assert.Contains(game.Vessel.Ports, p => p.DockedTo is not null);
    }
}
