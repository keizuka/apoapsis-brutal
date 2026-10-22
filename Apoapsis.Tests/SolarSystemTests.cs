using Apoapsis.Core;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Port de la partie « Univers » de <c>tests/test_orbit.gd</c> : sphères
/// d'influence, distance Terre-Lune, rotation terrestre, sélection de SOI.
/// </summary>
public class SolarSystemTests
{
    [Fact]
    public void Earth_Mu_MatchesJpl()
    {
        var sys = new SolarSystem();
        var earth = sys.GetBody("earth");
        Assert.NotNull(earth);
        Assert.True(Math.Abs(earth!.Mu - 3.986004e14) < 1e9, $"GM Terre = {earth.Mu}");
    }

    [Fact]
    public void Soi_Formula_MatchesGodotExpectations()
    {
        var sys = new SolarSystem();
        var earth = sys.GetBody("earth")!;
        var moon = sys.GetBody("moon")!;

        Assert.True(Math.Abs(moon.Soi / 1000 - 66000) < 3000, $"SOI Lune = {moon.Soi / 1000:0} km (≈ 66 000)");
        Assert.True(Math.Abs(earth.Soi / 1e9 - 0.925) < 0.03, $"SOI Terre = {earth.Soi / 1000:0} km (≈ 925 000)");
    }

    [Fact]
    public void EarthMoon_Distance_AtJ2000()
    {
        var sys = new SolarSystem { Ut = 0.0 };
        var earth = sys.GetBody("earth")!;
        var moon = sys.GetBody("moon")!;

        var d = sys.PositionBetween(moon, earth, sys.Ut).Length();
        Assert.True(d > 356e6 && d < 407e6, $"distance Terre-Lune = {d / 1000:0} km");
    }

    [Fact]
    public void Earth_SiderealRotation()
    {
        var sys = new SolarSystem();
        var earth = sys.GetBody("earth")!;
        var degPerDay = earth.SpinRate * 86400.0 * (180.0 / Math.PI);
        Assert.True(Math.Abs(degPerDay - 360.9856) < 1e-3, $"rotation Terre = {degPerDay:0.0000}°/j");
    }

    [Fact]
    public void SoiFor_FindsMoon_ThenEarth_ThenSun()
    {
        var sys = new SolarSystem { Ut = 0.0 };
        var earth = sys.GetBody("earth")!;
        var moon = sys.GetBody("moon")!;

        // Juste à côté de la Lune (1 000 km de décalage) → la Lune.
        var nearMoon = sys.PositionBetween(moon, earth, sys.Ut) + new DVec3(1000e3, 0, 0);
        Assert.Equal(moon, sys.SoiFor(earth, nearMoon, sys.Ut));

        // Orbite basse terrestre → la Terre.
        Assert.Equal(earth, sys.SoiFor(earth, new DVec3(7000e3, 0, 0), sys.Ut));

        // Loin de tout → le Soleil.
        Assert.Equal("sun", sys.SoiFor(earth, new DVec3(3e9, 0, 0), sys.Ut).Id);
    }

    [Fact]
    public void AllBodies_HaveOrbits_AndRootHasNone()
    {
        var sys = new SolarSystem();
        Assert.Equal(10, sys.Bodies.Count);
        Assert.Null(sys.Root.Orbit);
        foreach (var b in sys.Bodies.Values)
        {
            if (b == sys.Root)
                continue;
            Assert.NotNull(b.Orbit);
            Assert.True(b.Orbit!.PositionAt(0.0).IsFinite(), $"{b.Id} : position finie à J2000");
        }
    }
}
