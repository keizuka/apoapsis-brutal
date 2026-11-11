using Apoapsis.Core;

namespace Apoapsis.Game.Models;

/// <summary>
/// Matrice 4 × 4 en colonnes (même convention que glTF) pour le squelette du
/// scaphandre : compositions et transformations de sommets. Les tableaux sont
/// réutilisés d'une frame à l'autre, donc les fonctions écrivent dans une cible.
/// </summary>
public static class Mat4
{
    public const int Size = 16;

    public static double[] Identity() => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

    /// <summary>Translation, rotation puis échelle (l'ordre de glTF : m = T · R · S).</summary>
    public static double[] FromTrs(DVec3 t, DQuat r, DVec3 s)
    {
        var x = r.Rotate(DVec3.UnitX) * s.X;
        var y = r.Rotate(DVec3.UnitY) * s.Y;
        var z = r.Rotate(DVec3.UnitZ) * s.Z;
        return
        [
            x.X, x.Y, x.Z, 0,
            y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0,
            t.X, t.Y, t.Z, 1,
        ];
    }

    /// <summary>Placement d'un modèle de pièce : échelle axe par axe, axes, décalage.</summary>
    public static double[] Placement(DVec3 scale, DQuat axes, DVec3 offset)
    {
        var m = FromTrs(offset, axes, scale);
        return m;
    }

    public static void Multiply(double[] a, double[] b, double[] into)
    {
        for (var col = 0; col < 4; col++)
            for (var row = 0; row < 4; row++)
            {
                var sum = 0.0;
                for (var k = 0; k < 4; k++)
                    sum += a[k * 4 + row] * b[col * 4 + k];
                into[col * 4 + row] = sum;
            }
    }

    public static double[] Multiply(double[] a, double[] b)
    {
        var m = new double[16];
        Multiply(a, b, m);
        return m;
    }

    /// <summary>Rotation seule (translation nulle), autour de l'axe local donné.</summary>
    public static double[] Rotation(DVec3 axis, double angle)
    {
        var q = DQuat.FromAxisAngle(axis, angle);
        return FromTrs(DVec3.Zero, q, new DVec3(1, 1, 1));
    }

    public static (double X, double Y, double Z) Point(double[] m, double x, double y, double z) => (
        m[0] * x + m[4] * y + m[8] * z + m[12],
        m[1] * x + m[5] * y + m[9] * z + m[13],
        m[2] * x + m[6] * y + m[10] * z + m[14]);

    public static (double X, double Y, double Z) Vector(double[] m, double x, double y, double z) => (
        m[0] * x + m[4] * y + m[8] * z,
        m[1] * x + m[5] * y + m[9] * z,
        m[2] * x + m[6] * y + m[10] * z);

    /// <summary>Inverse d'une matrice affine (3 × 3 inversée, translation recalculée).</summary>
    public static double[] Inverse(double[] m)
    {
        double a = m[0], b = m[4], c = m[8];
        double d = m[1], e = m[5], f = m[9];
        double g = m[2], h = m[6], i = m[10];
        var det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        if (Math.Abs(det) < 1e-18)
            return Identity();
        var inv = 1.0 / det;
        double i00 = (e * i - f * h) * inv, i01 = (c * h - b * i) * inv, i02 = (b * f - c * e) * inv;
        double i10 = (f * g - d * i) * inv, i11 = (a * i - c * g) * inv, i12 = (c * d - a * f) * inv;
        double i20 = (d * h - e * g) * inv, i21 = (b * g - a * h) * inv, i22 = (a * e - b * d) * inv;
        double tx = m[12], ty = m[13], tz = m[14];
        return
        [
            i00, i10, i20, 0,
            i01, i11, i21, 0,
            i02, i12, i22, 0,
            -(i00 * tx + i01 * ty + i02 * tz), -(i10 * tx + i11 * ty + i12 * tz), -(i20 * tx + i21 * ty + i22 * tz), 1,
        ];
    }
}
