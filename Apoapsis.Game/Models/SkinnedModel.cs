using Apoapsis.Core;

namespace Apoapsis.Game.Models;

/// <summary>
/// Modèle articulé prêt à dessiner : maillage placé dans le repère de la pièce
/// (échelle, axes, décalage du JSON « model »), influences de chaque sommet, et
/// matrices de peau calculées à partir d'une pose d'articulations.
///
/// La peau est calculée dans l'espace du fichier puis ramenée dans celui de la
/// pièce : M' = P · W(t) · W(repos)⁻¹ · P⁻¹, où P est le placement du modèle.
/// Au repos, M' vaut l'identité et le maillage reste exactement celui du fichier.
/// </summary>
public sealed class SkinnedModel
{
    private static readonly Dictionary<string, SkinnedModel?> Cache = [];
    private static readonly object Lock = new();

    public required PartModel Mesh { get; init; }
    public required SkinRig Rig { get; init; }
    public required int[] Joints { get; init; }
    public required float[] Weights { get; init; }

    /// <summary>Placement fichier → pièce.</summary>
    public required double[] Placement { get; init; }

    /// <summary>Par articulation : W(repos)⁻¹ · P⁻¹.</summary>
    public required double[][] InverseRest { get; init; }

    private readonly double[][] _world;
    private readonly double[][] _skin;
    private readonly double[] _tmp = new double[16];

    private SkinnedModel(int bones)
    {
        _world = new double[bones][];
        _skin = new double[bones][];
        for (var i = 0; i < bones; i++)
        {
            _world[i] = new double[16];
            _skin[i] = new double[16];
        }
    }

    /// <summary>Première articulation dont le nom contient le fragment, ou −1.</summary>
    public int Bone(string fragment) => Rig.Find(fragment);

    /// <summary>Modèle articulé d'une pièce (null si le fichier n'a pas de squelette ou manque).</summary>
    public static SkinnedModel? For(Part part)
    {
        if (part.ModelFile.Length == 0)
            return null;
        lock (Lock)
        {
            if (Cache.TryGetValue(part.Id, out var cached))
                return cached;
        }
        var built = Build(part);
        lock (Lock)
            Cache[part.Id] = built;
        return built;
    }

    private static SkinnedModel? Build(Part part)
    {
        if (ModelLibrary.File(part.ModelFile) is not { Skin: { } rig } source)
            return null;
        var scale = part.ModelScale;
        var axes = part.ModelAxes;
        var offset = part.ModelOffset;
        var mesh = new PartModel();
        var count = source.Mesh.Positions.Count;
        for (var i = 0; i < count; i++)
        {
            var p = source.Mesh.Positions[i];
            p = new DVec3(p.X * scale.X, p.Y * scale.Y, p.Z * scale.Z);
            var n = source.Mesh.Normals[i];
            n = new DVec3(n.X / scale.X, n.Y / scale.Y, n.Z / scale.Z);
            n = n.LengthSquared() > 1e-12 ? n.Normalized() : DVec3.UnitY;
            var (u, v, layer) = source.Mesh.Tex[i];
            mesh.AddVertex(axes.Rotate(p) + offset, axes.Rotate(n), source.Mesh.Colors[i], u, v, layer,
                source.Mesh.Materials[i]);
        }
        mesh.Indices.AddRange(source.Mesh.Indices);

        if (rig.VertexJoints.Length != count * 4)
        {
            Console.WriteLine($"[apoapsis] {part.ModelFile} : influences ({rig.VertexJoints.Length / 4}) " +
                              $"et sommets ({count}) ne concordent pas, maillage figé");
            return null;
        }

        var placement = Mat4.Placement(scale, axes, offset);
        var inversePlacement = Mat4.Inverse(placement);
        var bones = rig.Names.Length;
        var inverseRest = new double[bones][];
        for (var j = 0; j < bones; j++)
            inverseRest[j] = Mat4.Multiply(Mat4.Inverse(rig.RestWorld[j]), inversePlacement);

        var model = new SkinnedModel(bones)
        {
            Mesh = mesh,
            Rig = rig,
            Joints = rig.VertexJoints,
            Weights = rig.VertexWeights,
            Placement = placement,
            InverseRest = inverseRest,
        };
        Console.WriteLine($"[apoapsis] {part.ModelFile} : squelette {bones} articulations, " +
                          $"{count} sommets animés");
        return model;
    }

    /// <summary>
    /// Matrices de peau pour une pose (une rotation locale par articulation, identité
    /// par défaut). Les tableaux rendus sont réutilisés à la frame suivante.
    /// </summary>
    public double[][] Pose(DQuat[] rotations)
    {
        var bones = _world.Length;
        for (var j = 0; j < bones; j++)
        {
            var local = Rig.Local[j];
            var r = j < rotations.Length ? rotations[j] : DQuat.Identity;
            if (r != DQuat.Identity)
            {
                var rot = Mat4.FromTrs(DVec3.Zero, r, new DVec3(1, 1, 1));
                Mat4.Multiply(local, rot, _world[j]); // scratch : local · rotation
            }
            else
                Array.Copy(local, _world[j], 16);

            var parent = Rig.Parent[j];
            if (parent >= 0)
            {
                // Produit à part : Multiply lit sa seconde entrée, l'écrire sur place la corromprait.
                Mat4.Multiply(_world[parent], _world[j], _tmp);
                Array.Copy(_tmp, _world[j], 16);
            }
            else
            {
                Mat4.Multiply(Rig.RootPrefix[j], _world[j], _tmp);
                Array.Copy(_tmp, _world[j], 16);
            }
        }
        for (var j = 0; j < bones; j++)
            Mat4.Multiply(Mat4.Multiply(Placement, _world[j]), InverseRest[j], _skin[j]);
        return _skin;
    }
}
