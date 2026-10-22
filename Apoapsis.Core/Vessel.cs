namespace Apoapsis.Core;

/// <summary>
/// Vaisseau « sur rails » : une orbite képlérienne autour de son corps de
/// référence. La physique libre (poussée, atmosphère, chocs) viendra dans une
/// phase ultérieure ; ici le vaisseau se contente de défiler avec le temps.
/// </summary>
public sealed class Vessel
{
    public string Name { get; init; } = "Vaisseau";

    /// <summary>Corps dont la sphère d'influence contient le vaisseau.</summary>
    public CelestialBody RefBody { get; set; } = null!;

    /// <summary>Orbite osculatrice autour de <see cref="RefBody"/>.</summary>
    public Orbit Orbit { get; set; } = null!;

    /// <summary>Position relative au corps de référence.</summary>
    public DVec3 RelativePosition(double ut) => Orbit.PositionAt(ut);

    /// <summary>Vitesse relative au corps de référence.</summary>
    public DVec3 RelativeVelocity(double ut) => Orbit.VelocityAt(ut);

    /// <summary>Altitude au-dessus de la surface (m).</summary>
    public double Altitude(double ut) => RelativePosition(ut).Length() - RefBody.Radius;

    /// <summary>Périapse au-dessus de la surface (m), négatif si l'orbite percute le corps.</summary>
    public double Periapsis() => Orbit.Periapsis() - RefBody.Radius;

    /// <summary>Apoapse au-dessus de la surface (m), infini si hyperbolique.</summary>
    public double Apoapsis() => Orbit.Apoapsis() - RefBody.Radius;

    /// <summary>Période orbitale (s), infinie si hyperbolique.</summary>
    public double Period() => Orbit.Period();

    /// <summary>
    /// Repasse l'orbite sous un nouveau corps de référence (changement de sphère
    /// d'influence) à partir des vecteurs d'état absolus.
    /// </summary>
    public void ChangeSoi(SolarSystem sys, CelestialBody newBody, double ut)
    {
        if (newBody == RefBody)
            return;
        var abs = sys.AbsolutePosition(RefBody, ut) + Orbit.PositionAt(ut);
        var absVel = sys.AbsoluteVelocity(RefBody, ut) + Orbit.VelocityAt(ut);
        RefBody = newBody;
        Orbit = Orbit.FromState(abs - sys.AbsolutePosition(newBody, ut), absVel - sys.AbsoluteVelocity(newBody, ut), newBody.Mu, ut);
    }
}
