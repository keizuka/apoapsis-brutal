using Apoapsis.Core;
using Apoapsis.Spice;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// CSPICE réel (libcspice.so + data/spice, cf. tools/setup_spice.sh).
/// Sans eux, les tests passent sans rien vérifier.
/// </summary>
public class SpiceTests
{
    private static readonly SpiceEphemeris? Ephemeris = SpiceEphemeris.TryCreate();

    [Fact]
    public void EarthMoon_Distance_AtJ2000()
    {
        if (Ephemeris is null)
            return;
        var sys = new SolarSystem { Ephemeris = Ephemeris };
        var d = sys.PositionBetween(sys.GetBody("moon")!, sys.GetBody("earth")!, 0.0).Length();
        // DE440 : 402 448 km à J2000 TDB.
        Assert.InRange(d / 1000.0, 402_400.0, 402_500.0);
    }

    [Fact]
    public void Ecliptic_Is_GameHorizontal()
    {
        if (Ephemeris is null)
            return;
        var sys = new SolarSystem { Ephemeris = Ephemeris };
        var p = sys.AbsolutePosition(sys.GetBody("earth")!, 0.0);
        // La Terre reste dans le plan de l'écliptique : Y (nord du jeu) ≈ 0.
        Assert.True(Math.Abs(p.Y) / p.Length() < 1e-3, $"Terre = {p}");
        Assert.InRange(p.Length() / 149_597_870_700.0, 0.98, 1.02);
    }

    [Fact]
    public void Apollo11_Date_RoundTrips()
    {
        if (Ephemeris is null)
            return;
        var et = Cspice.StrToEt("1969-07-20 20:17:40 UTC");
        Assert.Equal("1969 JUL 20 20:17:40", Cspice.EtToUtc(et));
    }

    [Fact]
    public void Earth_Radii_And_Rotation()
    {
        if (Ephemeris is null)
            return;
        var earth = new SolarSystem().GetBody("earth")!;
        var r = SpiceEphemeris.Radii(earth);
        Assert.Equal(6378136.6, r.X, 1);
        Assert.Equal(6356751.9, r.Z, 1);

        // Le méridien de Greenwich fait un tour par jour sidéral.
        var a = SpiceEphemeris.BodyToGame(earth, 0.0);
        var b = SpiceEphemeris.BodyToGame(earth, 86164.0905);
        for (var i = 0; i < 3; i++)
            Assert.Equal(a[i, 0], b[i, 0], 3);
        // Le pôle nord du corps (colonne Z) pointe vers le haut du jeu, incliné de ~23,4°.
        Assert.Equal(Math.Cos(23.44 * Math.PI / 180.0), a[1, 2], 2);
    }

    [Fact]
    public void Errors_Become_Exceptions()
    {
        if (Ephemeris is null)
            return;
        var ex = Assert.Throws<SpiceException>(() => Cspice.State("PLUTO_INEXISTANT", 0.0, "SUN"));
        Assert.Contains("SPICE(", ex.ShortMessage);
    }
}
