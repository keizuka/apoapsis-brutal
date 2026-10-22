using Apoapsis.Core;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Réplica xunit de <c>tests/test_orbit.gd</c> du projet Godot (la moitié « math » —
/// l'autre moitié testait les éphémérides SPICE, absentes ici par choix d'architecture).
/// Mêmes vecteurs d'entrée, mêmes tolérances.
/// </summary>
public class OrbitTests
{
    private const double MuEarth = 3.986004418e14;

    [Fact]
    public void RoundTrip_State_Orbit_State()
    {
        var r = new DVec3(7000e3, 1200e3, -300e3);
        var v = new DVec3(-1200.0, 300.0, 7400.0);
        var o = Orbit.FromState(r, v, MuEarth, 100.0);

        Assert.True(o.PositionAt(100.0).DistanceTo(r) < 1e-3, $"position à epoch, écart {o.PositionAt(100.0).DistanceTo(r)} m");
        Assert.True(o.VelocityAt(100.0).DistanceTo(v) < 1e-6, "vitesse à epoch");

        var period = o.Period();
        Assert.True(o.PositionAt(100.0 + period).DistanceTo(r) < 1e-2, $"retour après une période (T = {period:0} s)");
    }

    [Fact]
    public void Energy_Conserved_Midway()
    {
        var r = new DVec3(7000e3, 1200e3, -300e3);
        var v = new DVec3(-1200.0, 300.0, 7400.0);
        var o = Orbit.FromState(r, v, MuEarth, 100.0);

        var t = 100.0 + o.Period() * 0.37;
        var r2 = o.PositionAt(t);
        var v2 = o.VelocityAt(t);
        var e1 = v.LengthSquared() / 2 - MuEarth / r.Length();
        var e2 = v2.LengthSquared() / 2 - MuEarth / r2.Length();
        Assert.True(Math.Abs(e1 - e2) < 1e-3, $"énergie non conservée : écart {e1 - e2}");
    }

    [Fact]
    public void Hyperbola_Energy_Conserved()
    {
        var vh = new DVec3(0, 0, 12000.0);
        var oh = Orbit.FromState(new DVec3(7000e3, 0, 0), vh, MuEarth, 0.0);
        Assert.True(oh.E > 1.0, $"hyperbole attendue, e = {oh.E}");

        var p5 = oh.PositionAt(5000.0);
        var v5 = oh.VelocityAt(5000.0);
        var e1 = vh.LengthSquared() / 2 - MuEarth / 7000e3;
        var e2 = v5.LengthSquared() / 2 - MuEarth / p5.Length();
        Assert.True(Math.Abs(e1 - e2) < 1e-3, "énergie hyperbole");
    }

    [Fact]
    public void Circular_NoSingularity()
    {
        var vc = Math.Sqrt(MuEarth / 7000e3);
        var oc = Orbit.FromState(new DVec3(7000e3, 0, 0), new DVec3(0, 0, -vc), MuEarth, 0.0);

        Assert.True(Math.Abs(oc.Apoapsis() - 7000e3) < 1.0, "apoapse circulaire");
        Assert.True(Math.Abs(oc.Periapsis() - 7000e3) < 1.0, "périapse circulaire");
        Assert.True(oc.PositionAt(oc.Period() / 4).DistanceTo(new DVec3(0, 0, -7000e3)) < 1.0, "quart d'orbite");
    }

    [Fact]
    public void Elements_State_Elements()
    {
        const double deg = Math.PI / 180.0;
        var oe = Orbit.FromElements(MuEarth, 8000e3, 0.1, 28.5 * deg, 0.3, 0.7, 1.0, 0.0);

        Assert.True(Math.Abs(oe.Inclination() / deg - 28.5) < 1e-9, "inclinaison 28,5°");

        var back = Orbit.FromState(oe.PositionAt(500.0), oe.VelocityAt(500.0), MuEarth, 500.0);
        Assert.True(Math.Abs(back.A - 8000e3) < 1e-2, $"demi-grand axe {back.A}");
        Assert.True(Math.Abs(back.E - 0.1) < 1e-9, $"excentricité {back.E}");
        Assert.True(back.PositionAt(9000.0).DistanceTo(oe.PositionAt(9000.0)) < 1e-2, "propagation identique");
    }

    [Fact]
    public void SamplePoints_ClosedEllipse()
    {
        var vc = Math.Sqrt(MuEarth / 7000e3);
        var oc = Orbit.FromState(new DVec3(7000e3, 0, 0), new DVec3(0, 0, -vc), MuEarth, 0.0);
        var pts = oc.SamplePoints(64);

        Assert.Equal(65, pts.Length);
        Assert.True(pts[0].DistanceTo(pts[64]) < 1e-6, "ellipse fermée : premier point == dernier");
        foreach (var p in pts)
            Assert.True(Math.Abs(p.Length() - 7000e3) < 1.0, "point à rayon constant");
    }
}
