namespace Apoapsis.Core;

/// <summary>
/// Vecteur en double précision. Le système solaire évolue à 150 millions de km :
/// la précision simple provoquerait du jitter dès qu'on s'approche d'une planète.
/// Port du <c>DVec3</c> de Godot (et de l'ancien port).
/// </summary>
public readonly record struct DVec3(double X, double Y, double Z)
{
    public static DVec3 operator -(DVec3 a) => new(-a.X, -a.Y, -a.Z);
    public static DVec3 operator +(DVec3 a, DVec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static DVec3 operator -(DVec3 a, DVec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static DVec3 operator *(DVec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static DVec3 operator /(DVec3 a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    public double LengthSquared() => X * X + Y * Y + Z * Z;
    public double Length() => Math.Sqrt(LengthSquared());
    public DVec3 Normalized() => this / Length();

    public double Dot(DVec3 o) => X * o.X + Y * o.Y + Z * o.Z;

    public double DistanceTo(DVec3 o) => (this - o).Length();

    public DVec3 Cross(DVec3 o) => new(
        Y * o.Z - Z * o.Y,
        Z * o.X - X * o.Z,
        X * o.Y - Y * o.X);

    /// <summary>Vecteur unitaire quelconque perpendiculaire à celui-ci.</summary>
    public DVec3 AnyPerpendicular()
    {
        var c = Math.Abs(X) < 0.9 * Length() ? new DVec3(1, 0, 0) : new DVec3(0, 1, 0);
        return Cross(c).Normalized();
    }

    public bool IsFinite() => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";

    public static readonly DVec3 Zero = new(0, 0, 0);
    public static readonly DVec3 One = new(1, 1, 1);
    public static readonly DVec3 UnitX = new(1, 0, 0);
    public static readonly DVec3 UnitY = new(0, 1, 0);
    public static readonly DVec3 UnitZ = new(0, 0, 1);

    /// <summary>Composante par indice (0 = X, 1 = Y, 2 = Z).</summary>
    public double this[int i] => i switch { 0 => X, 1 => Y, _ => Z };

    public DVec3 Abs() => new(Math.Abs(X), Math.Abs(Y), Math.Abs(Z));
}
