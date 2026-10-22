using Apoapsis.Core;

namespace Apoapsis.Spice;

/// <summary>Éphémérides NASA via CSPICE, dans le repère du jeu (écliptique J2000, Y nord).</summary>
public sealed class SpiceEphemeris : IEphemeris
{
    /// <summary>Charge les noyaux génériques ; null si CSPICE ou data/spice manque.</summary>
    public static SpiceEphemeris? TryCreate() => Cspice.LoadDefault() ? new SpiceEphemeris() : null;

    public bool Covers(CelestialBody body) => body.SpiceTarget is not null;

    public (DVec3 Position, DVec3 Velocity) State(CelestialBody body, CelestialBody frame, double t)
    {
        var (p, v) = Cspice.State(body.SpiceTarget!, t, frame.SpiceTarget!);
        return (Cspice.ToGodot(p), Cspice.ToGodot(v));
    }

    /// <summary>
    /// Rotation du repère fixé au corps (IAU_*) vers le repère du jeu à l'instant t :
    /// colonnes = axes X (méridien 0), Y (pôle nord… ramené en Y jeu), Z du corps.
    /// C'est ce qui relie une latitude/longitude du terrain à une position inertielle.
    /// </summary>
    public static double[,] BodyToGame(CelestialBody body, double t)
    {
        var m = Cspice.Pxform(body.SpiceFrame!, "ECLIPJ2000", t);
        // Lignes SPICE (x, y, z) → lignes jeu (x, z, −y).
        var r = new double[3, 3];
        for (var c = 0; c < 3; c++)
        {
            r[0, c] = m[0, c];
            r[1, c] = m[2, c];
            r[2, c] = -m[1, c];
        }
        return r;
    }

    /// <summary>Rayons de l'ellipsoïde (a, b, c) en mètres, depuis pck00011.</summary>
    public static DVec3 Radii(CelestialBody body)
    {
        var r = Cspice.BodyValues(body.SpiceName!, "RADII");
        return new DVec3(r[0], r[1], r[2]) * 1000.0;
    }
}
