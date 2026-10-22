namespace Apoapsis.Core;

/// <summary>
/// Source d'éphémérides externe (SPICE). Repère du jeu : écliptique J2000,
/// Y = nord, mètres. <see cref="SolarSystem"/> retombe sur ses éléments
/// képlériens quand un corps n'est pas couvert.
/// </summary>
public interface IEphemeris
{
    bool Covers(CelestialBody body);

    /// <summary>Position et vitesse de <paramref name="body"/> relatives à <paramref name="frame"/> au temps t (s TDB depuis J2000).</summary>
    (DVec3 Position, DVec3 Velocity) State(CelestialBody body, CelestialBody frame, double t);
}
