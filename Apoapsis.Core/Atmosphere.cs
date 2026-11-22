using System.Numerics;

namespace Apoapsis.Core;

/// <summary>
/// Atmosphère d'un corps (port de <c>celestial_body.gd</c>) : densité exponentielle
/// ou tabulée (interpolation logarithmique), pression proportionnelle à la
/// densité, vitesse du son, coefficient de chauffe de Sutton-Graves et
/// coefficients de diffusion pour le rendu du ciel.
/// </summary>
public sealed class Atmosphere
{
    /// <summary>Sommet de l'atmosphère (m) : au-dessus, le vide.</summary>
    public required double Height { get; init; }

    /// <summary>Densité au sol (kg/m³).</summary>
    public required double Density { get; init; }

    /// <summary>Hauteur d'échelle (m).</summary>
    public required double ScaleHeight { get; init; }

    /// <summary>Pression au sol (Pa).</summary>
    public double Pressure { get; init; } = 101325.0;

    /// <summary>Rapport des capacités thermiques (vitesse du son).</summary>
    public double Gamma { get; init; } = 1.4;

    /// <summary>Constante de Sutton-Graves k (q = k √(ρ/rₙ) v³).</summary>
    public double HeatK { get; init; } = 1.7415e-4;

    /// <summary>Air respirable par un réacteur (oxygène libre) : la Terre seulement ; Mars et Vénus sont du CO₂.</summary>
    public bool Oxygen { get; init; }

    /// <summary>Teinte de l'atmosphère (brume, ciel), 0..1.</summary>
    public Vector3 Color { get; init; } = new(0.45f, 0.65f, 1f);

    /// <summary>
    /// Coefficients de diffusion au sol (1/km, RVB) pour le rendu : épaisseur
    /// optique verticale = β · H. Rayleigh pour la Terre, poussières pour Mars.
    /// </summary>
    public Vector3 Scattering { get; init; } = new(5.8e-3f, 13.5e-3f, 33.1e-3f);

    /// <summary>(altitude m, densité kg/m³) croissants ; vide : modèle exponentiel.</summary>
    public (double Altitude, double Density)[] DensityTable { get; init; } = [];

    /// <summary>Densité (kg/m³) à l'altitude donnée.</summary>
    public double DensityAt(double altitude)
    {
        if (altitude >= Height)
            return 0.0;

        var h = Math.Max(altitude, 0.0);
        var table = DensityTable;
        if (table.Length >= 2)
        {
            for (var i = 1; i < table.Length; i++)
            {
                if (h > table[i].Altitude)
                    continue;
                var (a0, d0) = table[i - 1];
                var (a1, d1) = table[i];
                var f = (h - a0) / (a1 - a0);
                return Math.Exp(Math.Log(d0) + (Math.Log(d1) - Math.Log(d0)) * f);
            }
            return table[^1].Density;
        }

        return Density * Math.Exp(-h / ScaleHeight);
    }

    /// <summary>Pression (Pa), proportionnelle à la densité.</summary>
    public double PressureAt(double altitude) => Pressure * DensityAt(altitude) / Density;

    /// <summary>
    /// Pression en « atmosphères terrestres » pour l'Isp des moteurs : ρ / 1,225,
    /// comme dans le jeu Godot.
    /// </summary>
    public double PressureAtmAt(double altitude) => DensityAt(altitude) / 1.225;

    /// <summary>Vitesse du son (m/s) : gaz parfait isotherme √(γ P₀ / ρ₀).</summary>
    public double SpeedOfSound => Math.Sqrt(Gamma * Pressure / Density);

    /// <summary>Traînée transsonique : le Cd monte vers Mach 1, retombe ensuite.</summary>
    public static double MachFactor(double mach)
    {
        if (mach < 0.8)
            return 1.0;
        if (mach < 1.1)
            return 1.0 + (2.1 - 1.0) * (mach - 0.8) / 0.3;
        return 2.1 + (1.3 - 2.1) * Math.Clamp((mach - 1.1) / 2.0, 0.0, 1.0);
    }

    /// <summary>Atmosphères des corps du système (données du jeu Godot, mods/core/bodies).</summary>
    public static Atmosphere? For(string bodyId) => bodyId switch
    {
        "earth" => new Atmosphere
        {
            Height = 140e3,
            Density = 1.225,
            ScaleHeight = 8500.0,
            Pressure = 101325.0,
            Gamma = 1.4,
            Oxygen = true,
            Color = new(0.45f, 0.65f, 1f),
            Scattering = new(5.8e-3f, 13.5e-3f, 33.1e-3f),
            DensityTable =
            [
                (0, 1.225), (5000, 0.7364), (10000, 0.4135), (15000, 0.1948), (20000, 0.08891),
                (25000, 0.04008), (30000, 0.01841), (40000, 0.003996), (50000, 0.001027),
                (60000, 0.0003097), (70000, 8.283e-05), (80000, 1.846e-05), (90000, 3.416e-06),
                (100000, 5.604e-07), (110000, 9.708e-08), (120000, 2.222e-08), (140000, 3.8e-09),
            ],
        },
        "mars" => new Atmosphere
        {
            Height = 125e3,
            Density = 0.02,
            ScaleHeight = 11100.0,
            Pressure = 610.0,
            Gamma = 1.29,
            HeatK = 0.00019027,
            Color = new(0.85f, 0.6f, 0.45f),
            Scattering = new(19e-3f, 12e-3f, 8e-3f), // poussières : ciel ocre
        },
        "venus" => new Atmosphere
        {
            Height = 250e3,
            Density = 65.0,
            ScaleHeight = 15900.0,
            Pressure = 9.2e6,
            Gamma = 1.29,
            HeatK = 0.0001896,
            Color = new(0.95f, 0.85f, 0.6f),
            Scattering = new(0.25f, 0.21f, 0.12f), // nuages : opaque
        },
        _ => null,
    };
}
