using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Sol physique d'un corps : le même <see cref="TerrainField"/> que le terrain
/// voxel affiché (creusements compris), interrogé dans le repère tournant du corps.
/// </summary>
public sealed class TerrainGround(TerrainField field) : IGround
{
    /// <summary>Pas des différences finies de la normale (m).</summary>
    private const double Epsilon = 0.5;

    public TerrainField Field { get; } = field;

    public CelestialBody Body => Field.Body;

    public double MaxHeight => Math.Max(Field.MaxHeight, Field.StructureTop);

    public double Distance(DVec3 point, double ut) =>
        Field.GroundDistance(BodyFrame.At(Body, ut).ToBody(point));

    public DVec3 Normal(DVec3 point, double ut)
    {
        var frame = BodyFrame.At(Body, ut);
        var p = frame.ToBody(point);
        var g = new DVec3(
            Field.GroundDistance(p + DVec3.UnitX * Epsilon) - Field.GroundDistance(p - DVec3.UnitX * Epsilon),
            Field.GroundDistance(p + DVec3.UnitY * Epsilon) - Field.GroundDistance(p - DVec3.UnitY * Epsilon),
            Field.GroundDistance(p + DVec3.UnitZ * Epsilon) - Field.GroundDistance(p - DVec3.UnitZ * Epsilon));
        var n = g.LengthSquared() > 1e-12 ? g.Normalized() : p.Normalized();
        return frame.ToInertial(n);
    }

    /// <summary>Hauteur (m) du point au-dessus du sol à la verticale (altitude radar).</summary>
    public double HeightAbove(DVec3 point, double ut)
    {
        var p = BodyFrame.At(Body, ut).ToBody(point);
        var r = p.Length();
        return r - (Body.Radius + Field.Height(p / r) + Field.DeckHeight(p / r));
    }
}
