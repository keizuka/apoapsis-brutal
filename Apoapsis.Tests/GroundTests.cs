using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Contact avec le sol : posé en douceur, écrasement, basculement, accélération
/// du temps au sol, et atterrissage sur le vrai relief lunaire (terrain voxel).
/// </summary>
public class GroundTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static CelestialBody Moon() => new()
    {
        Id = "moon",
        Name = "Lune",
        Mu = 4.9048695e12,
        Radius = 1_737_400.0,
        SpinRate = 2.0 * Math.PI / (27.321661 * 86400.0),
        Color = new System.Numerics.Vector3(0.6f, 0.6f, 0.58f),
    };

    private static Vessel Load(string id, CelestialBody body, IGround ground)
    {
        var catalog = PartCatalog.LoadEmbedded();
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == id);
        Assert.NotNull(entry.Craft);
        var v = Vessel.FromCraft(entry.Craft, catalog)!;
        v.RefBody = body;
        v.Ground = ground;
        v.Throttle = 0.0;
        foreach (var e in v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
            e.Active = false;
        return v;
    }

    /// <summary>Debout, le bas de la pile à <paramref name="height"/> m au-dessus du sol local.</summary>
    private static void PlaceUpright(Vessel v, DVec3 up, double groundRadius, double height, double verticalSpeed = 0.0)
    {
        v.Attitude = DQuat.FromTo(DVec3.UnitY, up);
        v.Position = up * (groundRadius + height + v.CenterOfMassLocal.Y);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + up * verticalSpeed;
        v.AngularVelocity = DVec3.Zero;
    }

    private static void Run(Vessel v, double seconds)
    {
        for (var t = 0.0; t < seconds; t += 1.0 / 60.0)
            v.StepPhysics(1.0 / 60.0);
    }

    [Fact]
    public void Lander_Settles_Upright_On_A_Sphere()
    {
        var moon = Moon();
        var v = Load("selene_lm", moon, new SphereGround(moon));
        var up = new DVec3(0.2, 0.5, 0.84).Normalized();
        PlaceUpright(v, up, moon.Radius, 3.0);

        Run(v, 20.0);

        Assert.False(v.Crashed);
        Assert.True(v.Landed, "le module devrait être posé");
        Assert.InRange(v.GroundClearance, -0.3, 0.05);
        var relative = v.Velocity - Vessel.SurfaceVelocity(moon, v.Position);
        Assert.True(relative.Length() < 0.3, $"glisse encore à {relative.Length():0.00} m/s");
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.99, "le module a basculé");
    }

    [Fact]
    public void Hard_Impact_Crashes()
    {
        var moon = Moon();
        var v = Load("selene_lm", moon, new SphereGround(moon));
        PlaceUpright(v, DVec3.UnitX, moon.Radius, 10.0, verticalSpeed: -40.0);

        Run(v, 2.0);

        Assert.True(v.Crashed);
        Assert.True(v.ImpactSpeed > Vessel.CrashSpeed);
        Assert.False(v.Landed);
    }

    [Fact]
    public void Rocket_Dropped_On_Its_Side_Ends_Lying_Down()
    {
        var moon = Moon();
        var v = Load("aurore", moon, new SphereGround(moon));
        var up = DVec3.UnitZ;

        // Couchée : le nez horizontal, à 2 m au-dessus du sol.
        v.Attitude = DQuat.FromTo(DVec3.UnitY, DVec3.UnitX);
        v.Position = up * (moon.Radius + 2.0 + v.Parts.Max(p => p.MaxRadius));
        v.Velocity = Vessel.SurfaceVelocity(moon, v.Position);

        Run(v, 25.0);

        Assert.False(v.Crashed);
        Assert.True(v.Landed);
        Assert.True(Math.Abs(v.Nose.Dot(v.Position.Normalized())) < 0.35, "la fusée devrait rester couchée");
    }

    [Fact]
    public void Time_Warp_Keeps_A_Landed_Vessel_Fixed_To_The_Ground()
    {
        var moon = Moon();
        var v = Load("selene_lm", moon, new SphereGround(moon));
        PlaceUpright(v, new DVec3(0.6, 0.0, 0.8), moon.Radius, 1.0);
        Run(v, 10.0);
        Assert.True(v.Landed);

        var before = BodyFrame.At(moon, v.Ut).ToBody(v.Position);
        v.PropagateLanded(5.0 * 86400.0);
        var after = BodyFrame.At(moon, v.Ut).ToBody(v.Position);

        Assert.True((after - before).Length() < 1e-3, $"dérive de {(after - before).Length():0.000} m dans le repère du corps");
        Assert.Equal(0.0, (v.Velocity - Vessel.SurfaceVelocity(moon, v.Position)).Length(), 6);
    }

    [Fact]
    public void Lander_Touches_Down_On_Real_Lunar_Relief()
    {
        var moon = Moon();
        var ground = new TerrainGround(new TerrainField(moon));
        var v = Load("selene_lm", moon, ground);

        // Verticale du point choisi, au temps 0 : le repère du corps coïncide avec l'inertiel.
        var up = new DVec3(-0.4, 0.3, 0.87).Normalized();
        var groundRadius = moon.Radius + ground.Field.Height(up);
        PlaceUpright(v, up, groundRadius, 4.0, verticalSpeed: -2.0);

        Run(v, 20.0);

        Assert.False(v.Crashed);
        Assert.True(v.ContactCount > 0);
        Assert.True(v.GroundClearance > -0.5 && v.GroundClearance < 0.1, $"garde au sol {v.GroundClearance:0.00} m");
        Assert.True(ground.HeightAbove(v.Position, v.Ut) > 0.0, "centre de masse sous le relief");
    }

    [Fact]
    public void Rocket_Stands_On_A_Launch_Pad_In_The_Himalaya()
    {
        var earth = new CelestialBody
        {
            Id = "earth",
            Name = "Terre",
            Mu = 3.986004418e14,
            Radius = 6_371_000.0,
            Color = new System.Numerics.Vector3(0.3f, 0.45f, 0.7f),
        };
        var field = new TerrainField(earth);
        var ground = new TerrainGround(field);
        var v = Load("aurore", earth, ground);

        // 28° N, 86,9° E (repère du jeu : longitude = atan2(-z, x)).
        var lat = 28.0 * Math.PI / 180.0;
        var lon = 86.9 * Math.PI / 180.0;
        var up = new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
        var level = field.FlattenPad(up, 45.0);

        // Le plateau est plat sous la base de la fusée.
        foreach (var side in new[] { DVec3.UnitX, DVec3.UnitZ, -DVec3.UnitX })
        {
            var offset = (side - up * side.Dot(up)).Normalized() * (20.0 / earth.Radius);
            Assert.Equal(level, field.Height((up + offset).Normalized()), 2);
        }

        PlaceUpright(v, up, earth.Radius + level, 0.3);
        Run(v, 20.0);

        Assert.False(v.Crashed);
        Assert.True(v.Landed);
        Assert.True(v.Nose.Dot(v.Position.Normalized()) > 0.99, "la fusée devrait rester debout sur son pas de tir");
    }

    /// <summary>Faucon (avion) posé à plat sur ses roues, au repos par rapport au sol.</summary>
    private static Vessel PlaneOnGround(CelestialBody body)
    {
        var v = Load("faucon", body, new SphereGround(body));
        var up = DVec3.UnitX;
        var north = DVec3.UnitY;
        // Avion : nez (+Y) à l'horizontale vers le nord, dessus (+Z) vers le haut.
        v.Attitude = DQuat.FromBasis(north.Cross(up), north, up);
        var lowest = v.Wheels.Min(w => (w.Part.Position + w.Part.Rotation.Rotate(DVec3.UnitX) * w.Reach - v.CenterOfMassLocal).Z);
        v.Position = up * (body.Radius - lowest + 0.15);
        v.Velocity = Vessel.SurfaceVelocity(body, v.Position);
        return v;
    }

    [Fact]
    public void Plane_Rests_On_Its_Wheels_Then_Rolls_And_Brakes()
    {
        var moonless = new CelestialBody { Id = "plat", Name = "Plat", Mu = 3.986004418e14, Radius = 6_371_000.0, Color = default };
        var v = PlaneOnGround(moonless);
        Run(v, 5.0);

        Assert.False(v.Crashed);
        Assert.Equal(3, v.GroundedWheels);
        Assert.Equal(0, v.ContactCount); // la coque ne touche pas : l'avion est sur ses roues
        Assert.True(v.Landed);

        // Poussé à 10 m/s vers l'avant : il roule librement…
        var nose = v.Nose;
        v.Velocity += nose * 10.0;
        Run(v, 3.0);
        var rolling = (v.Velocity - Vessel.SurfaceVelocity(moonless, v.Position)).Dot(nose);
        Assert.InRange(rolling, 8.5, 10.1);

        // … et s'arrête aux freins.
        v.Brakes = true;
        Run(v, 6.0);
        var braked = (v.Velocity - Vessel.SurfaceVelocity(moonless, v.Position)).Length();
        Assert.True(braked < 0.3, $"encore {braked:0.00} m/s après freinage");
    }

    [Fact]
    public void Retracted_Gear_Leaves_The_Plane_On_Its_Belly()
    {
        var flat = new CelestialBody { Id = "plat", Name = "Plat", Mu = 3.986004418e14, Radius = 6_371_000.0, Color = default };
        var v = PlaneOnGround(flat);
        v.GearDown = false;
        Run(v, 8.0);
        Assert.Equal(0, v.GroundedWheels);
        Assert.True(v.ContactCount > 0, "sans train, la coque doit toucher");
        Assert.All(v.Wheels, w => Assert.Equal(0.0, w.Extension, 3));
    }

    [Fact]
    public void Plane_Takes_Off_From_A_Runway()
    {
        var earth = new SolarSystem().GetBody("earth")!;
        var v = PlaneOnGround(earth);
        v.CurrentStage = v.MaxStage + 1;
        v.ActivateNextStage();
        Run(v, 2.0);
        Assert.Equal(3, v.GroundedWheels);

        v.Throttle = 1.0;
        var liftoff = double.NaN;
        var maxHeight = 0.0;
        for (var t = 0.0; t < 90.0 && !v.Crashed; t += 1.0 / 50.0)
        {
            var air = v.AirSpeed;
            // Rotation à 75 m/s, puis maintien d'une assiette de +10° (pilote simple).
            var pitch = Math.Asin(Math.Clamp(v.Nose.Dot(v.Position.Normalized()), -1.0, 1.0)) * 180.0 / Math.PI;
            var stick = air > 75.0 ? Math.Clamp((10.0 - pitch) * 0.08 - v.AngularVelocity.X * 2.0, -1.0, 1.0) : 0.0;
            v.UserControl = new DVec3(stick, 0.0, 0.0);
            v.StepPhysics(1.0 / 50.0);
            var height = v.Position.Length() - earth.Radius;
            maxHeight = Math.Max(maxHeight, height);
            if (double.IsNaN(liftoff) && v.GroundedWheels == 0 && v.ContactCount == 0 && air > 50.0)
                liftoff = t;
        }

        output.WriteLine($"décollage à t={liftoff:0.0} s, hauteur max {maxHeight:0} m, vitesse {v.AirSpeed:0} m/s, écrasé {v.Crashed}");
        Assert.False(double.IsNaN(liftoff), "l'avion n'a jamais quitté le sol");
        Assert.False(v.Crashed);
        Assert.True(maxHeight > 100.0, $"monté à {maxHeight:0} m seulement");
    }
}
