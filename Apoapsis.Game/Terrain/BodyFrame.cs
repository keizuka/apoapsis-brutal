using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Repère fixé au corps : le repère inertiel du jeu tourné de l'angle de rotation
/// propre autour de +Y (le pôle). Le terrain voxel y vit, ce qui le garde collé
/// au sol quand la planète tourne : un tronçon maillé n'a plus à être refait.
///
/// Même convention que <see cref="ElevationMap.SampleDirection"/> : longitude
/// = atan2(-z, x) - angle, donc un point fixe garde sa longitude.
/// </summary>
public readonly record struct BodyFrame(double Cos, double Sin)
{
    public static BodyFrame At(CelestialBody body, double ut)
    {
        var angle = body.SpinRate * ut;
        return new BodyFrame(Math.Cos(angle), Math.Sin(angle));
    }

    /// <summary>Inertiel → fixé au corps.</summary>
    public DVec3 ToBody(DVec3 v) => new(v.X * Cos - v.Z * Sin, v.Y, v.X * Sin + v.Z * Cos);

    /// <summary>Fixé au corps → inertiel (inverse de <see cref="ToBody"/>).</summary>
    public DVec3 ToInertial(DVec3 v) => new(v.X * Cos + v.Z * Sin, v.Y, -v.X * Sin + v.Z * Cos);
}
