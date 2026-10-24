using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Gisements : fraction massique de chaque ressource brute dans le sol, selon le
/// corps, la latitude et le relief (direction dans le repère du corps).
///
/// Lune : régolithe partout ; glace dans les cratères polaires (latitude > 75°, sol
/// bas = ombre permanente) ; métaux en taches, plus riches dans les mers (plaines
/// basses) ; hélium-3 implanté par le vent solaire, surtout dans les mers (≈ 20 ppm).
/// Mars : calottes de glace aux pôles, glace enfouie aux moyennes latitudes,
/// régolithe ferreux. Mercure : glace des cratères polaires, métaux abondants.
/// Terre, Vénus : sol et métaux seulement.
/// </summary>
public static class Deposits
{
    public static Dictionary<string, double> At(CelestialBody body, DVec3 direction, TerrainField? field)
    {
        var d = direction.Normalized();
        var lat = Math.Asin(Math.Clamp(d.Y, -1.0, 1.0)) * 180.0 / Math.PI;
        var polar = Math.Abs(lat);
        var low = 0.0;
        if (field is not null)
        {
            // Relief relatif : −1 (fond de cratère, plaine basse) … +1 (hauts plateaux).
            var span = Math.Max(field.MaxHeight - field.MinHeight, 1.0);
            low = Math.Clamp(-(field.RawHeight(d) - (field.MaxHeight + field.MinHeight) * 0.5) / (span * 0.25), -1.0, 1.0);
        }

        double Blob(int seed, double scale) => Smooth(Noise(d * scale + new DVec3(seed * 17.3, seed * 5.1, seed * 11.7)));

        var c = new Dictionary<string, double>();
        switch (body.Id)
        {
            case "moon":
                c[Resources.Regolith] = 0.55;
                c[Resources.Ice] = polar > 75.0 ? (0.04 + 0.3 * Blob(1, 18.0)) * Math.Clamp(0.5 + low, 0.0, 1.0) * Ramp(polar, 75.0, 85.0) : 0.0;
                c[Resources.Metals] = (0.03 + 0.14 * Blob(2, 7.0)) * (1.0 + 0.6 * Math.Max(low, 0.0));
                c[Resources.Helium3] = 2e-5 * (0.5 + Blob(3, 5.0)) * (1.0 + Math.Max(low, 0.0));
                break;
            case "mars":
                c[Resources.Regolith] = 0.45;
                c[Resources.Ice] = polar > 75.0 ? 0.7 * Ramp(polar, 75.0, 82.0)
                    : polar > 35.0 ? 0.05 + 0.25 * Blob(4, 9.0) * Ramp(polar, 35.0, 60.0) : 0.01;
                c[Resources.Metals] = 0.06 + 0.12 * Blob(5, 8.0);
                break;
            case "mercury":
                c[Resources.Regolith] = 0.5;
                c[Resources.Ice] = polar > 80.0 ? 0.2 * Blob(6, 15.0) * Ramp(polar, 80.0, 87.0) : 0.0;
                c[Resources.Metals] = 0.1 + 0.2 * Blob(7, 6.0);
                c[Resources.Helium3] = 1e-5 * Blob(8, 4.0);
                break;
            case "earth":
            case "venus":
                c[Resources.Regolith] = 0.3;
                c[Resources.Metals] = 0.02 + 0.08 * Blob(9, 6.0);
                break;
            default:
                c[Resources.Regolith] = 0.4;
                c[Resources.Metals] = 0.05 + 0.1 * Blob(10, 6.0);
                break;
        }
        return c;
    }

    /// <summary>Gisement sous un vaisseau (repère inertiel) à l'instant <paramref name="ut"/>.</summary>
    public static Dictionary<string, double> Under(Vessel v, double ut, TerrainField? field) =>
        At(v.RefBody, BodyFrame.At(v.RefBody, ut).ToBody(v.Position), field);

    private static double Ramp(double x, double from, double to) => Math.Clamp((x - from) / (to - from), 0.0, 1.0);

    private static double Smooth(double x)
    {
        x = Math.Clamp((x - 0.35) / 0.4, 0.0, 1.0);
        return x * x * (3.0 - 2.0 * x);
    }

    /// <summary>Bruit de valeur 3D lissé (0..1), déterministe.</summary>
    private static double Noise(DVec3 p)
    {
        var (ix, iy, iz) = (Math.Floor(p.X), Math.Floor(p.Y), Math.Floor(p.Z));
        var (fx, fy, fz) = (p.X - ix, p.Y - iy, p.Z - iz);
        double S(double t) => t * t * (3.0 - 2.0 * t);
        (fx, fy, fz) = (S(fx), S(fy), S(fz));
        double H(double x, double y, double z)
        {
            var h = Math.Sin(x * 127.1 + y * 311.7 + z * 74.7) * 43758.5453;
            return h - Math.Floor(h);
        }
        double L(double a, double b, double t) => a + (b - a) * t;
        return L(
            L(L(H(ix, iy, iz), H(ix + 1, iy, iz), fx), L(H(ix, iy + 1, iz), H(ix + 1, iy + 1, iz), fx), fy),
            L(L(H(ix, iy, iz + 1), H(ix + 1, iy, iz + 1), fx), L(H(ix, iy + 1, iz + 1), H(ix + 1, iy + 1, iz + 1), fx), fy),
            fz);
    }
}
