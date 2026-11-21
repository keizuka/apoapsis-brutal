using Apoapsis.Core;
using Apoapsis.Game.Models;

namespace Apoapsis.Game;

/// <summary>
/// Personnages harmonisés : partout les deux mêmes modèles articulés (squelette Mixamo) que ceux
/// qui marchent — le scaphandre (pièce « astronaute ») pour les équipages, la tenue de ville
/// (<see cref="Game.Civilian"/>) pour les gens du centre spatial. Une pose (assis aux commandes,
/// assis au pupitre, debout au repos) est appliquée au squelette puis « cuite » en maillage
/// statique, allégé par une grille : les figures immobiles ne coûtent pas une peau par image.
/// Repère des figures : +Y vers la tête, +Z vers l'avant ; origine aux hanches (assis aux
/// commandes, comme <see cref="CrewFigure"/>) ou au sol sous les hanches (pupitre, debout).
/// </summary>
public static class Characters
{
    public enum Stance
    {
        /// <summary>Assis aux commandes d'un poste de pilotage : mains vers le tableau.</summary>
        Controls,
        /// <summary>Assis à un pupitre : avant-bras posés devant soi.</summary>
        Desk,
        /// <summary>Debout, bras le long du corps.</summary>
        Standing,
    }

    private static readonly Dictionary<(string Model, Stance Stance, double Cell), PartModel?> Cache = [];
    private static readonly object Lock = new();

    /// <summary>
    /// Rotations des articulations pour une pose (mêmes axes que <see cref="SuitAnimation"/> :
    /// cuisse vers l'avant en +X, genou plié en −X ; bras abaissé en +X, porté vers l'avant en
    /// +Z à gauche et −Z à droite, coude de même).
    /// </summary>
    public static DQuat[] Rotations(SkinnedModel model, Stance stance)
    {
        var q = new DQuat[model.Rig.Names.Length];
        Array.Fill(q, DQuat.Identity);
        void Add(string fragment, double x = 0.0, double z = 0.0)
        {
            var i = model.Bone(fragment);
            if (i < 0)
                return;
            q[i] = (DQuat.FromAxisAngle(DVec3.UnitX, x * Math.PI / 180.0) * DQuat.FromAxisAngle(DVec3.UnitZ, z * Math.PI / 180.0)).Normalized();
        }

        var armDown = 98.0 - SuitAnimation.RestArmDrop(model);
        switch (stance)
        {
            case Stance.Standing:
                Add(model.Bone("Spine_") >= 0 ? "Spine_" : ":Spine", x: 2.0);
                Add("LeftArm", x: armDown);
                Add("RightArm", x: armDown);
                Add("LeftForeArm", z: 12.0);
                Add("RightForeArm", z: -14.0);
                Add("LeftLeg", x: -4.0);
                Add("RightLeg", x: -4.0);
                break;
            default:
                // Cuisses à l'horizontale, jambes pendantes ; buste droit, un peu penché au pupitre.
                var desk = stance == Stance.Desk;
                Add(model.Bone("Spine_") >= 0 ? "Spine_" : ":Spine", x: desk ? 8.0 : 3.0);
                Add("LeftUpLeg", x: SeatHip);
                Add("RightUpLeg", x: SeatHip);
                Add("LeftLeg", x: SeatKnee);
                Add("RightLeg", x: SeatKnee);
                Add("LeftFoot", x: 10.0);
                Add("RightFoot", x: 10.0);
                // Bras abaissés puis avancés, coudes pliés : mains vers le tableau ou sur le pupitre.
                var forward = desk ? ArmForwardDesk : ArmForwardControls;
                Add("LeftArm", x: armDown - 6.0, z: forward);
                Add("RightArm", x: armDown - 6.0, z: -forward);
                Add("LeftForeArm", z: desk ? ElbowDesk : ElbowControls);
                Add("RightForeArm", z: -(desk ? ElbowDesk : ElbowControls));
                break;
        }
        return q;
    }

    // Angles (°) de la pose assise, réglés sur les deux modèles (voir CharactersTests).
    internal static double SeatHip = 88.0, SeatKnee = -86.0;
    internal static double ArmForwardControls = 35.0, ElbowControls = 55.0, ArmForwardDesk = 30.0, ElbowDesk = 75.0;

    /// <summary>
    /// Figure figée d'un modèle articulé dans une pose, origine aux hanches (assis) ou aux pieds
    /// (debout) ; <paramref name="cell"/> &gt; 0 : sommets regroupés par cases de cette taille (m).
    /// Null sans modèle articulé (fichier absent).
    /// </summary>
    public static PartModel? Baked(Part part, Stance stance, double cell = 0.0)
    {
        var key = (part.ModelFile, stance, cell);
        lock (Lock)
            if (Cache.TryGetValue(key, out var cached))
                return cached;
        var baked = SkinnedModel.For(part) is { } model ? Bake(model, Rotations(model, stance), stance != Stance.Controls, cell) : null;
        lock (Lock)
            Cache[key] = baked;
        return baked;
    }

    /// <summary>Scaphandre de la pièce « astronaute » (équipages), ou null.</summary>
    public static Part? Suit => _suit ??= PartCatalog.LoadEmbedded().Create("astronaute");
    private static Part? _suit;

    /// <summary>Peau calculée sur le processeur, recentrée (hanches ou pieds), puis allégée.</summary>
    public static PartModel Bake(SkinnedModel model, DQuat[] pose, bool feetOrigin, double cell)
    {
        var skin = model.Pose(pose);
        var src = model.Mesh;
        var n = src.Positions.Count;
        var positions = new DVec3[n];
        var normals = new DVec3[n];
        for (var i = 0; i < n; i++)
        {
            var (p, nr) = (src.Positions[i], src.Normals[i]);
            DVec3 sp = DVec3.Zero, sn = DVec3.Zero;
            var total = 0.0;
            for (var k = 0; k < 4; k++)
            {
                var w = model.Weights[i * 4 + k];
                if (w <= 1e-5f)
                    continue;
                var m = skin[model.Joints[i * 4 + k]];
                var (x, y, z) = Mat4.Point(m, p.X, p.Y, p.Z);
                var (nx, ny, nz) = Mat4.Vector(m, nr.X, nr.Y, nr.Z);
                sp += new DVec3(x, y, z) * w;
                sn += new DVec3(nx, ny, nz) * w;
                total += w;
            }
            (positions[i], normals[i]) = total < 1e-5 ? (p, nr) : (sp / total, sn.LengthSquared() > 1e-12 ? sn.Normalized() : nr);
        }

        // Origine : les hanches (articulation racine, que la pose ne déplace pas), ou entre les pieds.
        var hips = model.Bone("Hips");
        var origin = hips >= 0 ? RestPoint(model, hips) : DVec3.Zero;
        if (feetOrigin)
            origin = new DVec3(origin.X, positions.Min(p => p.Y), origin.Z);

        var map = new int[n];
        // Regroupement par case et par matériau seulement : la couleur des sommets dépend du chargement des
        // textures (elle varierait d'une partie à l'autre et l'allègement avec).
        var cells = new Dictionary<(long, long, long, uint), int>();
        var baked = new PartModel();
        for (var i = 0; i < n; i++)
        {
            var p = positions[i] - origin;
            if (cell > 0.0)
            {
                var key = ((long)Math.Floor(p.X / cell), (long)Math.Floor(p.Y / cell), (long)Math.Floor(p.Z / cell), src.Materials[i]);
                if (cells.TryGetValue(key, out var index))
                {
                    map[i] = index;
                    continue;
                }
                cells[key] = baked.Positions.Count;
            }
            map[i] = baked.Positions.Count;
            var (u, v, layer) = src.Tex[i];
            baked.AddVertex(p, normals[i], src.Colors[i], u, v, layer, src.Materials[i]);
        }
        for (var t = 0; t + 2 < src.Indices.Count; t += 3)
        {
            var (a, b, c) = (map[src.Indices[t]], map[src.Indices[t + 1]], map[src.Indices[t + 2]]);
            if (a != b && b != c && a != c)
                baked.AddTriangle(a, b, c);
        }
        return baked;
    }

    /// <summary>Position au repos d'une articulation, dans le repère de la pièce.</summary>
    public static DVec3 RestPoint(SkinnedModel model, int bone)
    {
        var (x, y, z) = Mat4.Point(Mat4.Multiply(model.Placement, model.Rig.RestWorld[bone]), 0.0, 0.0, 0.0);
        return new DVec3(x, y, z);
    }
}
