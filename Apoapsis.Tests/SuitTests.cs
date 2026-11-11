using Apoapsis.Core;
using Apoapsis.Game.Models;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Scaphandre articulé : les matrices de peau doivent rester rigides (aucune
/// déformation au repos) et l'inverse d'un placement doit ramener l'identité.
/// </summary>
public class SuitTests
{
    private static void AssertIdentity(double[] m, double tolerance = 1e-6)
    {
        for (var col = 0; col < 4; col++)
            for (var row = 0; row < 4; row++)
                Assert.Equal(col == row ? 1.0 : 0.0, m[col * 4 + row], tolerance);
    }

    [Fact]
    public void Mat4_Inverse_Roundtrips_A_Placement()
    {
        var m = Mat4.FromTrs(new DVec3(3, -2, 5),
            DQuat.FromAxisAngle(new DVec3(1, 2, 3).Normalized(), 0.8),
            new DVec3(2, 2, 2));
        AssertIdentity(Mat4.Multiply(m, Mat4.Inverse(m)));
        AssertIdentity(Mat4.Multiply(Mat4.Inverse(m), m));
    }

    [Fact]
    public void Astronaut_Skeleton_At_Rest_Does_Not_Deform_The_Suit()
    {
        var part = PartCatalog.LoadEmbedded().Templates.GetValueOrDefault("astronaute");
        if (part is null)
            return;
        var suit = SkinnedModel.For(part);
        if (suit is null)
            return; // données 3D absentes (dépôt de test minimal)

        var rotations = new DQuat[suit.Rig.Names.Length];
        Array.Fill(rotations, DQuat.Identity);
        var skin = suit.Pose(rotations);

        // Chaque articulation doit ramener son maillage exactement au repos : une
        // matrice non rigide ici déchirerait le scaphandre dès la première frame.
        for (var bone = 0; bone < skin.Length; bone++)
            AssertIdentity(skin[bone]);
    }
}
