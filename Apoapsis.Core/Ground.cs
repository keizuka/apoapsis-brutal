namespace Apoapsis.Core;

/// <summary>
/// Sol d'un corps vu par la physique : distance signée d'un point (mètres,
/// relatif au centre du corps, repère inertiel) à la surface, négative sous le
/// sol. Le jeu la branche sur le terrain voxel (mêmes données que le rendu,
/// creusements compris) ; les tests sur une sphère.
/// </summary>
public interface IGround
{
    CelestialBody Body { get; }

    /// <summary>Distance signée (m) au temps <paramref name="ut"/> (le sol tourne avec le corps).</summary>
    double Distance(DVec3 point, double ut);

    /// <summary>Normale sortante du sol près de <paramref name="point"/> (repère inertiel).</summary>
    DVec3 Normal(DVec3 point, double ut);

    /// <summary>Altitude maximale du relief (m) : au-dessus, aucun contact possible.</summary>
    double MaxHeight { get; }
}

/// <summary>Sol sphérique lisse (corps sans relief, tests).</summary>
public sealed class SphereGround(CelestialBody body) : IGround
{
    public CelestialBody Body { get; } = body;

    public double MaxHeight => 0.0;

    public double Distance(DVec3 point, double ut) => point.Length() - Body.Radius;

    public DVec3 Normal(DVec3 point, double ut) => point.Normalized();
}
