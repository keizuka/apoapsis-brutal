namespace Apoapsis.Core;

/// <summary>
/// Quaternion en double précision : orientation du vaisseau (local → monde).
/// Convention Hamilton (w, x, y, z), identique à Godot pour les plans de
/// vaisseau : <c>rot = [x, y, z, w]</c> dans les JSON.
/// </summary>
public readonly record struct DQuat(double W, double X, double Y, double Z)
{
    public static readonly DQuat Identity = new(1.0, 0.0, 0.0, 0.0);

    public static DQuat operator *(DQuat a, DQuat b) => new(
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z,
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W);

    public DQuat Conjugate() => new(W, -X, -Y, -Z);

    public double LengthSquared() => W * W + X * X + Y * Y + Z * Z;

    public DQuat Normalized()
    {
        var n = Math.Sqrt(LengthSquared());
        return n < 1e-12 ? Identity : new DQuat(W / n, X / n, Y / n, Z / n);
    }

    /// <summary>Fait tourner un vecteur du repère local vers le repère monde.</summary>
    public DVec3 Rotate(DVec3 v)
    {
        var q = new DVec3(X, Y, Z);
        var t = q.Cross(v) * 2.0;
        return v + t * W + q.Cross(t);
    }

    /// <summary>Rotation inverse (monde → local).</summary>
    public DVec3 RotateInverse(DVec3 v) => Conjugate().Rotate(v);

    public static DQuat FromAxisAngle(DVec3 axis, double angle)
    {
        var l = axis.Length();
        if (l < 1e-12 || Math.Abs(angle) < 1e-12)
            return Identity;
        var s = Math.Sin(angle * 0.5) / l;
        return new DQuat(Math.Cos(angle * 0.5), axis.X * s, axis.Y * s, axis.Z * s);
    }

    /// <summary>Rotation la plus courte amenant <paramref name="from"/> sur <paramref name="to"/>.</summary>
    public static DQuat FromTo(DVec3 from, DVec3 to)
    {
        var a = from.Normalized();
        var b = to.Normalized();
        var d = a.Dot(b);
        if (d > 1.0 - 1e-12)
            return Identity;
        if (d < -1.0 + 1e-12)
        {
            // Opposés : n'importe quel axe perpendiculaire convient.
            var axis = a.Cross(new DVec3(0.0, 1.0, 0.0));
            if (axis.LengthSquared() < 1e-12)
                axis = a.Cross(new DVec3(1.0, 0.0, 0.0));
            return FromAxisAngle(axis, Math.PI);
        }
        var c = a.Cross(b);
        return new DQuat(1.0 + d, c.X, c.Y, c.Z).Normalized();
    }

    /// <summary>
    /// Quaternion dont les colonnes de la matrice sont x, y, z (images des axes
    /// locaux dans le monde) : <c>Rotate(UnitX) == x</c>, etc.
    /// </summary>
    public static DQuat FromBasis(DVec3 x, DVec3 y, DVec3 z)
    {
        var m00 = x.X; var m01 = y.X; var m02 = z.X;
        var m10 = x.Y; var m11 = y.Y; var m12 = z.Y;
        var m20 = x.Z; var m21 = y.Z; var m22 = z.Z;
        var trace = m00 + m11 + m22;
        if (trace > 0.0)
        {
            var s = Math.Sqrt(trace + 1.0) * 2.0;
            return new DQuat(0.25 * s, (m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s).Normalized();
        }
        if (m00 > m11 && m00 > m22)
        {
            var s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2.0;
            return new DQuat((m21 - m12) / s, 0.25 * s, (m01 + m10) / s, (m02 + m20) / s).Normalized();
        }
        if (m11 > m22)
        {
            var s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2.0;
            return new DQuat((m02 - m20) / s, (m01 + m10) / s, 0.25 * s, (m12 + m21) / s).Normalized();
        }
        var s2 = Math.Sqrt(1.0 + m22 - m00 - m11) * 2.0;
        return new DQuat((m10 - m01) / s2, (m02 + m20) / s2, (m12 + m21) / s2, 0.25 * s2).Normalized();
    }

    /// <summary>
    /// Erreur de rotation (axe × angle, repère monde) de <paramref name="current"/>
    /// vers <paramref name="target"/>, en prenant le chemin le plus court.
    /// </summary>
    public static DVec3 ErrorTo(DQuat current, DQuat target)
    {
        var dq = (target * current.Conjugate()).Normalized();
        if (dq.W < 0.0)
            dq = new DQuat(-dq.W, -dq.X, -dq.Y, -dq.Z);
        var axis = new DVec3(dq.X, dq.Y, dq.Z);
        var l = axis.Length();
        if (l < 1e-9)
            return default;
        var angle = 2.0 * Math.Acos(Math.Clamp(dq.W, -1.0, 1.0));
        return axis * (angle / l);
    }
}
