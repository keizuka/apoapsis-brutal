using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Décollage depuis un vrai site : pas de tir, poussée, ascension dans l'atmosphère.</summary>
public class LaunchTests(ITestOutputHelper output)
{
    [Fact]
    public void Aurore_Lifts_Off_From_Kourou()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        var v = game.Vessel;

        // Quelques secondes posée : elle tient debout sur son pas de tir.
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.False(v.Crashed);
        Assert.True(v.Landed);
        var up = v.Position.Normalized();
        Assert.True(v.Nose.Dot(up) > 0.99);

        // Plein gaz, SAS en stabilité : ascension verticale.
        v.SetSas(SasMode.Stability);
        v.Throttle = 1.0;
        for (var t = 0.0; t < 60.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);

        output.WriteLine($"après 60 s : {v.AltitudeM / 1000:0.0} km, {v.AirSpeed:0} m/s, Mach {v.Mach:0.00}, Q {v.DynamicPressure / 1000:0.0} kPa, pièces {v.Parts.Count}");
        Assert.False(v.Crashed);
        Assert.True(v.AltitudeM > 5_000.0, $"seulement {v.AltitudeM:0} m après 60 s");
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.95, "la fusée a basculé pendant l'ascension");
        Assert.DoesNotContain(game.FlightLog, e => e.Text.Contains("détruite"));
    }

    [Fact]
    public void Warp_To_Target_Stops_Exactly_And_Returns_To_Real_Time()
    {
        var game = new Apoapsis.Game.Game(); // orbite basse de 200 km
        var target = game.System.Ut + 1500.0;
        game.WarpTo(target, "essai");

        var frames = 0;
        var fastest = 0;
        while (game.WarpTarget is not null && frames < 5000)
        {
            game.Update(1.0 / 60.0);
            fastest = Math.Max(fastest, game.System.WarpIndex);
            frames++;
        }

        output.WriteLine($"{frames} frames, palier max ×{SolarSystem.WarpRails[fastest]}, écart {game.System.Ut - target:0.000} s");
        Assert.Null(game.WarpTarget);
        Assert.Equal(0, game.System.WarpIndex);
        Assert.InRange(game.System.Ut - target, 0.0, 1.0 / 60.0 + 1e-9);
        Assert.True(frames < 600, $"{frames} frames : le warp n'accélère pas assez");
        Assert.True(fastest >= 4, "palier trop prudent");
    }

    [Fact]
    public void Switching_Vessels_Puts_The_Previous_One_On_Rails_As_Target()
    {
        var game = new Apoapsis.Game.Game();
        var first = game.Vessel;
        var station = game.SpawnStation(distance: 300.0)!;

        game.SwitchVessel(1);
        Assert.Same(station, game.Vessel);
        Assert.Contains(first, game.Others);
        Assert.DoesNotContain(station, game.Others);
        Assert.Same(first, game.Target);

        // Les deux continuent leur orbite (l'ancien sur rails).
        for (var t = 0.0; t < 2.0; t += 1.0 / 60.0)
            game.Update(1.0 / 60.0);
        var gap = (game.AbsoluteOf(first) - game.VesselPosition()).Length();
        Assert.InRange(gap, 250.0, 350.0);

        game.SwitchVessel(-1);
        Assert.Same(first, game.Vessel);
        Assert.Contains(station, game.Others);
    }

    [Fact]
    public void Shuttle_Waits_On_The_Pad_Then_Lifts_Off_On_Ignition()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("navette"));
        var v = game.Vessel;
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(v.Landed, "les propulseurs à poudre ne doivent pas s'allumer tout seuls");
        Assert.True((v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length() < 0.5);

        // Allumage : SSME et propulseurs d'appoint ensemble, SAS en stabilité.
        v.Throttle = 1.0;
        v.SetSas(SasMode.Stability);
        game.Stage();
        for (var t = 0.0; t < 40.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"après 40 s : {v.AltitudeM / 1000:0.0} km, {v.AirSpeed:0} m/s, nez·haut {v.Nose.Dot(v.Position.Normalized()):0.000}");
        Assert.False(v.Crashed);
        Assert.True(v.AltitudeM > 2_000.0, $"seulement {v.AltitudeM:0} m");
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.9, "la navette a basculé");
    }

    [Fact]
    public void Mercury_Redstone_Flies_A_Suborbital_Hop_And_Separates_The_Capsule()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("canaveral") };
        Assert.True(game.Launch("mercury_redstone"));
        var v = game.Vessel;
        Assert.InRange(v.Mass, 28_000.0, 32_000.0);
        v.SetSas(SasMode.Stability);
        v.Throttle = 1.0;
        game.Stage(); // moteur A-7
        for (var t = 0.0; t < 150.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"Mercury-Redstone après 150 s : {v.AltitudeM / 1000:0.0} km, {v.AirSpeed:0} m/s, apogée {(v.Apoapsis() - v.RefBody.Radius) / 1000:0} km");
        Assert.False(v.Crashed);
        Assert.True(v.AltitudeM > 40_000.0, $"seulement {v.AltitudeM:0} m");

        // Tour de sauvetage larguée, puis capsule séparée du lanceur.
        var parts = v.Parts.Count;
        game.Stage();
        Assert.DoesNotContain(v.Parts, p => p.Id == "mercury_tour");
        game.Stage();
        Assert.True(v.Parts.Count < parts - 3);
        Assert.Contains(v.Parts, p => p.Id == "mercury_capsule");
        Assert.DoesNotContain(v.Parts, p => p.Id == "redstone_queue");
        Assert.InRange(v.Mass, 1_200.0, 1_500.0);
        Assert.True(v.Apoapsis() - v.RefBody.Radius > 120_000.0, "l'apogée devrait dépasser 120 km (187 km pour Freedom 7)");
    }

    [Fact]
    public void Saturn_V_Climbs_And_Drops_Its_First_Stage()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("saturn_v"));
        var v = game.Vessel;
        Assert.InRange(v.Mass, 2.8e6, 3.1e6);
        v.SetSas(SasMode.Stability);
        v.Throttle = 1.0;
        for (var t = 0.0; t < 60.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"Saturn V après 60 s : {v.AltitudeM / 1000:0.0} km, {v.AirSpeed:0} m/s");
        Assert.False(v.Crashed);
        Assert.True(v.AltitudeM > 3_000.0, $"seulement {v.AltitudeM:0} m");
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.95);

        // Séparation du S-IC : le S-II prend le relais.
        var before = v.Parts.Count;
        game.Stage();
        Assert.True(v.Parts.Count < before);
        Assert.Contains(v.ActiveEngines, e => e.Part.Id == "saturn_s2");
    }
}

public class AircraftControlTests
{
    private static (Apoapsis.Game.Game Game, Vessel V) Flying()
    {
        var game = new Apoapsis.Game.Game();
        game.LaunchBody = game.System.GetBody("earth");
        game.LaunchHeight = 3000.0;
        Assert.True(game.Launch("faucon"));
        var v = game.Vessel;
        // En palier vers l'est à 150 m/s, dos vers le haut.
        var up = v.Position.Normalized();
        var east = DVec3.UnitY.Cross(up).Normalized();
        v.Attitude = DQuat.FromBasis(east.Cross(up), east, up);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + east * 150.0;
        v.AngularVelocity = DVec3.Zero;
        v.SetSas(SasMode.Stability);
        v.ToggleSas();
        Assert.True(v.IsAircraft);
        return (game, v);
    }

    [Fact]
    public void W_Pitches_The_Nose_Down_And_A_Yaws_Left()
    {
        // Ce que Program envoie pour W (tangage) et A (lacet) sur un avion.
        var (game, v) = Flying();
        var up0 = v.Position.Normalized();
        var noseUp0 = v.Nose.Dot(up0);
        for (var t = 0.0; t < 1.5; t += 1.0 / 60.0)
        {
            v.UserControl = new DVec3(-1.0, 0.0, 0.0);
            game.Update(1.0 / 60.0);
        }
        Assert.True(v.Nose.Dot(v.Position.Normalized()) < noseUp0 - 0.02, "W devrait faire piquer");

        (game, v) = Flying();
        var left = -v.Attitude.Rotate(DVec3.UnitX);
        for (var t = 0.0; t < 1.5; t += 1.0 / 60.0)
        {
            v.UserControl = new DVec3(0.0, 0.0, 1.0); // A
            game.Update(1.0 / 60.0);
        }
        Assert.True(v.Nose.Dot(left) > 0.01, "A devrait tourner le nez à gauche");

        // Au sol, A tourne aussi à gauche (roues directrices).
        var ground = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(ground.Launch("faucon"));
        var plane = ground.Vessel;
        for (var t = 0.0; t < 2.0; t += 1.0 / 60.0)
            ground.Update(1.0 / 60.0);
        var leftOnGround = -plane.Attitude.Rotate(DVec3.UnitX);
        plane.Throttle = 0.6;
        for (var t = 0.0; t < 10.0; t += 1.0 / 60.0)
        {
            plane.Brakes = false;
            plane.UserControl = new DVec3(0.0, 0.0, t > 3.0 ? 1.0 : 0.0);
            ground.Update(1.0 / 60.0);
        }
        Assert.True(plane.Nose.Dot(leftOnGround) > 0.05, "au sol, A devrait tourner à gauche");
    }

    [Fact]
    public void Brakes_Stop_A_Landing_Plane_From_70_Ms_In_Under_25_Seconds()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("faucon"));
        var v = game.Vessel;
        for (var t = 0.0; t < 2.0; t += 1.0 / 60.0)
            game.Update(1.0 / 60.0);
        v.Velocity += v.Nose * 70.0;
        double Speed() => (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length();
        var time = 0.0;
        for (; time < 40.0 && Speed() > 1.0; time += 1.0 / 60.0)
        {
            v.Brakes = true;
            game.Update(1.0 / 60.0);
        }
        Assert.False(v.Crashed);
        Assert.True(time < 25.0, $"arrêt en {time:0} s");
    }
}
