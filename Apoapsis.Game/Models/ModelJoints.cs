using Apoapsis.Core;

namespace Apoapsis.Game.Models;

/// <summary>
/// Pièce mobile détachée d'un modèle importé : maillage relatif au pivot (repère de la
/// pièce) et, pour une articulation « deploy », l'angle (rad, autour de l'axe) qui la
/// ramène en position repliée (le bras, du pivot au nœud suivant, sur la direction repliée).
/// </summary>
public sealed record JointPiece(ModelJoint Joint, PartModel Model, DVec3 Pivot, double StowAngle);

/// <summary>
/// Découpe des articulations d'un modèle importé (<see cref="Part.ModelJoints"/>) : les
/// triangles des nœuds glTF de chaque articulation (plages de sommets du lecteur) sont
/// retirés du modèle de la pièce et forment une pièce mobile autour du pivot.
/// </summary>
public static class ModelJoints
{
    private static readonly Dictionary<string, (PartModel Base, JointPiece[] Pieces)?> Cache = [];
    private static readonly object Lock = new();

    /// <summary>Modèle sans les pièces mobiles et une pièce par articulation (même ordre), ou null.</summary>
    public static (PartModel Base, JointPiece[] Pieces)? Split(Part part)
    {
        // Les articulations se repèrent aux indices de sommets du fichier : la pièce doit le reprendre entier.
        if (part.ModelJoints.Count == 0 || part.ModelFile.Contains(';') || part.ModelClip is not null || part.ModelNodes.Length > 0)
            return null;
        lock (Lock)
        {
            if (Cache.TryGetValue(part.Id, out var hit))
                return hit;
        }
        var result = Build(part);
        lock (Lock)
            Cache[part.Id] = result;
        return result;
    }

    private static (PartModel Base, JointPiece[] Pieces)? Build(Part part)
    {
        if (ModelLibrary.File(part.ModelFile) is not { } file || ModelLibrary.ForPart(part) is not { } placed)
            return null;
        // ForPart recopie les sommets du fichier dans l'ordre : l'indice d'un sommet du fichier
        // est celui du modèle placé.
        DVec3 Place(DVec3 p) =>
            part.ModelAxes.Rotate(new DVec3(p.X * part.ModelScale.X, p.Y * part.ModelScale.Y, p.Z * part.ModelScale.Z)) + part.ModelOffset;

        var owner = new int[placed.Positions.Count];
        Array.Fill(owner, -1);
        var joints = part.ModelJoints;
        for (var j = 0; j < joints.Count; j++)
            foreach (var name in joints[j].Nodes)
                if (file.Nodes.TryGetValue(name, out var node))
                    for (var v = node.FirstVertex; v < node.FirstVertex + node.VertexCount && v < owner.Length; v++)
                        owner[v] = j;

        var pivots = joints.Select(j => file.Nodes.TryGetValue(j.Pivot, out var n) ? Place(n.Position) : DVec3.Zero).ToArray();
        var main = new Copier(placed, DVec3.Zero);
        var pieces = joints.Select((j, n) => new Copier(placed, pivots[n])).ToArray();
        var idx = placed.Indices;
        for (var i = 0; i + 2 < idx.Count; i += 3)
        {
            var o = owner[idx[i]];
            (o >= 0 && owner[idx[i + 1]] == o && owner[idx[i + 2]] == o ? pieces[o] : main).Triangle(idx[i], idx[i + 1], idx[i + 2]);
        }

        var result = (main.Model, joints.Select((j, n) =>
        {
            var model = pieces[n].Model;
            var stow = 0.0;
            if (j.Kind == "deploy" && j.Axis.LengthSquared() > 1e-12 && model.Positions.Count > 0)
            {
                // Direction de la pièce dépliée (pivot → origine du nœud suivant, le bout du bras ;
                // à défaut le centre de ses sommets), ramenée dans le plan de la charnière, puis
                // angle signé jusqu'à la direction repliée.
                var axis = j.Axis.Normalized();
                var center = DVec3.Zero;
                if (j.Nodes.Length > 1 && file.Nodes.TryGetValue(j.Nodes[1], out var tip))
                    center = Place(tip.Position) - pivots[n];
                else
                {
                    foreach (var p in model.Positions)
                        center += p;
                    center /= model.Positions.Count;
                }
                var d = center - axis * center.Dot(axis);
                var s = j.Stowed - axis * j.Stowed.Dot(axis);
                if (d.LengthSquared() > 1e-12 && s.LengthSquared() > 1e-12)
                    stow = Math.Atan2(axis.Dot(d.Cross(s)), d.Dot(s));
            }
            return new JointPiece(j, model, pivots[n], stow);
        }).ToArray());
        Console.WriteLine($"[apoapsis] articulations de {part.Id} : " +
            string.Join(", ", result.Item2.Select(p => $"{p.Joint.Kind} {p.Model.Indices.Count / 3} triangles")));
        return result;
    }

    /// <summary>Copie de triangles (sommets partagés gardés), positions relatives à <paramref name="origin"/>.</summary>
    private sealed class Copier(PartModel source, DVec3 origin)
    {
        public readonly PartModel Model = new();
        private readonly Dictionary<int, int> _map = [];

        private int Vertex(int v)
        {
            if (_map.TryGetValue(v, out var n))
                return n;
            var (u, w, layer) = source.Tex[v];
            n = Model.AddVertex(source.Positions[v] - origin, source.Normals[v], source.Colors[v], u, w, layer, source.Materials[v]);
            _map[v] = n;
            return n;
        }

        public void Triangle(int a, int b, int c) => Model.AddTriangle(Vertex(a), Vertex(b), Vertex(c));
    }
}
