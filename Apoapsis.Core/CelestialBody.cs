using System.Numerics;

namespace Apoapsis.Core;

/// <summary>
/// Corps céleste : port simplifié de <c>core/universe/celestial_body.gd</c>
/// (éléments képlériens, positions SPICE en option via IEphemeris).
/// </summary>
public sealed class CelestialBody
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    public CelestialBody? Parent { get; set; }
    public List<CelestialBody> Children { get; } = [];

    /// <summary>Paramètre gravitationnel GM (m³/s²).</summary>
    public required double Mu { get; init; }

    /// <summary>Rayon moyen (m).</summary>
    public required double Radius { get; init; }

    /// <summary>Hauteur de l'atmosphere (m), 0 si pas d'atmosphère.</summary>
    public double AtmoHeight { get; init; }

    /// <summary>Modèle d'atmosphère (densité, pression, chauffe, diffusion) ; null : vide.</summary>
    public Atmosphere? Atmosphere { get; init; }

    /// <summary>Vitesse angulaire de rotation (rad/s), négative si rétrograde.</summary>
    public double SpinRate { get; init; }

    public bool IsStar { get; init; }

    /// <summary>Identifiant NAIF de l'objet suivi par SPICE (« 399 », « 4 » pour le barycentre de Mars…).</summary>
    public string? SpiceTarget { get; init; }

    /// <summary>Nom NAIF pour les constantes du pool (RADII, GM) : « EARTH ».</summary>
    public string? SpiceName { get; init; }

    /// <summary>Repère tournant fixé au corps : « IAU_EARTH ».</summary>
    public string? SpiceFrame { get; init; }

    /// <summary>Couleur d'albédo (RVB, 0..1) — la même que dans le JSON Godot.</summary>
    public required Vector3 Color { get; init; }

    /// <summary>Orbite képlérienne autour du parent (null pour l'étoile racine).</summary>
    public Orbit? Orbit { get; set; }

    /// <summary>Sphère d'influence (m) : |a| · (μ_enfant/μ_parent)^0,4.</summary>
    public double Soi { get; set; } = double.PositiveInfinity;

    public bool HasAtmosphere => AtmoHeight > 0.0;

    public double SurfaceGravity() => Mu / (Radius * Radius);

    /// <summary>Altitude sous laquelle l'accélération « sur rails » est interdite.</summary>
    public double WarpFloor() => HasAtmosphere ? AtmoHeight : Math.Min(Radius * 0.02, 20000.0);

    public override string ToString() => Name;
}
