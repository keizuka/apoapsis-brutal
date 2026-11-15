using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Suivi de la caméra pour mesurer la fluidité : positions successives (repère du corps) avec le pas
/// de temps de chaque image, et à-coups : les images où la vitesse de la caméra change d'un coup
/// (écart à la position prévue par la vitesse précédente, à pas de temps égal) de plus d'un seuil.
/// Un pas de temps qui varie ne compte pas ; un saut de position (pied recalé, caméra qui accroche) si.
/// </summary>
public sealed class CameraTrack
{
    private readonly List<(DVec3 P, double Dt)> _points = [];

    public void Add(DVec3 p, double dt) => _points.Add((p, dt));

    public void Clear() => _points.Clear();

    public int Count => _points.Count;

    /// <summary>Nombre d'à-coups au-delà de <paramref name="threshold"/> (m) et le plus grand écart.</summary>
    public (int Count, double Largest) Jolts(double threshold)
    {
        var (count, largest) = (0, 0.0);
        for (var i = 2; i < _points.Count; i++)
        {
            var (dt0, dt1) = (_points[i - 1].Dt, _points[i].Dt);
            if (dt0 <= 1e-6 || dt1 <= 1e-6)
                continue;
            var before = (_points[i - 1].P - _points[i - 2].P) * (1.0 / dt0);
            var now = (_points[i].P - _points[i - 1].P) * (1.0 / dt1);
            var jerk = (now - before).Length() * dt1;
            largest = Math.Max(largest, jerk);
            if (jerk > threshold)
                count++;
        }
        return (count, largest);
    }
}
