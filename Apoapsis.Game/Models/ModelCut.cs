using Apoapsis.Core;

namespace Apoapsis.Game.Models;

/// <summary>
/// Gouverne détachée : maillage relatif à la charnière (repère de la gouverne) et axe de
/// braquage ; pour un aérofrein, ses deux volets (côtés +Z et −Z de la gouverne).
/// </summary>
public sealed record CutPiece(PartModel Model, DVec3 Hinge, DVec3 Axis, PartModel? PlusZ = null, PartModel? MinusZ = null);

/// <summary>
/// Découpe des gouvernes (élevons, gouverne de direction) dans un modèle glTF d'un seul
/// tenant : chaque triangle de la boîte d'une gouverne est coupé par le plan de sa
/// charnière, la partie arrière lui revient. Résultat mis en cache par disposition.
/// </summary>
public static class ModelCuts
{
    private static readonly Dictionary<string, (PartModel Base, CutPiece[] Pieces)> Cache = [];
    private static readonly object Lock = new();

    /// <summary>Modèle de l'hôte sans les gouvernes, et une pièce par gouverne (même ordre).</summary>
    public static (PartModel Base, CutPiece[] Pieces)? Split(Part host, IReadOnlyList<Part> cuts)
    {
        // Modèle de l'hôte sans ses pièces articulées (trappes, portes) s'il en a.
        if ((ModelJoints.Split(host)?.Base ?? ModelLibrary.ForPart(host)) is not { } source)
            return null;
        var key = host.Id + string.Concat(cuts.Select(c =>
            FormattableString.Invariant($"|{c.Id}:{c.Position.X:0.0},{c.Position.Y:0.0},{c.Position.Z:0.0},{c.Rotation.X:0.00},{c.Rotation.Y:0.00},{c.Rotation.Z:0.00},{c.Rotation.W:0.00}")));
        lock (Lock)
        {
            if (Cache.TryGetValue(key, out var hit))
                return hit;
        }

        var main = new Emitter(source);
        var pieces = cuts.Select(c => new Emitter(source)).ToArray();
        // Repère de chaque gouverne : hôte → gouverne, boîte, plan de charnière.
        var frames = cuts.Select(c =>
        {
            var k = c.ModelCut!;
            var inv = c.Rotation.Conjugate();
            var (hingeA, hingeB) = (k.HingeA, k.HingeB);
            var axis = (hingeB - hingeA).Normalized();
            if (axis.X < 0.0)
                axis = -axis;
            // Plan de découpe : perpendiculaire à la charnière et tourné vers l'arrière.
            // Une charnière verticale (gouverne de direction) rend axis×Z nul, d'où la
            // projection de −Y sur le plan perpendiculaire à l'axe ; l'épaisseur de la
            // gouverne (côtés gauche/droite de l'aérofrein) en découle.
            var aft = -(DVec3.UnitY - axis * axis.Dot(DVec3.UnitY));
            if (aft.LengthSquared() < 1e-9)
                aft = -(DVec3.UnitZ - axis * axis.Dot(DVec3.UnitZ));
            var normal = aft.Normalized();
            return (Part: c, Cut: k, Inv: inv, Axis: axis, Normal: normal, HingeA: hingeA,
                Thickness: axis.Cross(normal).Normalized());
        }).ToArray();

        DVec3 Local(int f, DVec3 p) => frames[f].Inv.Rotate(host.Position + host.Rotation.Rotate(p) - frames[f].Part.Position);

        var idx = source.Indices;
        for (var i = 0; i + 2 < idx.Count; i += 3)
        {
            int a = idx[i], b = idx[i + 1], c = idx[i + 2];
            var owner = -1;
            for (var f = 0; f < frames.Length && owner < 0; f++)
            {
                var centroid = Local(f, (source.Positions[a] + source.Positions[b] + source.Positions[c]) / 3.0);
                var (lo, hi) = (frames[f].Cut.Min, frames[f].Cut.Max);
                if (centroid.X >= lo.X && centroid.X <= hi.X && centroid.Y >= lo.Y && centroid.Y <= hi.Y && centroid.Z >= lo.Z && centroid.Z <= hi.Z)
                    owner = f;
            }
            if (owner < 0)
            {
                main.Triangle(a, b, c);
                continue;
            }
            var fr = frames[owner];
            double S(int v) => (Local(owner, source.Positions[v]) - fr.HingeA).Dot(fr.Normal);
            double sa = S(a), sb = S(b), sc = S(c);
            if (sa <= 0.0 && sb <= 0.0 && sc <= 0.0)
                main.Triangle(a, b, c);
            else if (sa >= 0.0 && sb >= 0.0 && sc >= 0.0)
                pieces[owner].Triangle(a, b, c);
            else
            {
                // Coupe : polygone avant (s ≤ 0) à l'hôte, arrière (s ≥ 0) à la gouverne.
                Span<(int V, double S)> tri = [(a, sa), (b, sb), (c, sc)];
                main.Clipped(tri, -1.0);
                pieces[owner].Clipped(tri, 1.0);
            }
        }

        var result = (main.Model, frames.Select((f, n) =>
        {
            // Gouverne : sommets en repère de la gouverne, relatifs à la charnière.
            var m = pieces[n].Model;
            var placed = new PartModel();
            for (var v = 0; v < m.Positions.Count; v++)
            {
                var (u, w, layer) = m.Tex[v];
                placed.AddVertex(Local(n, m.Positions[v]) - f.HingeA, f.Inv.Rotate(host.Rotation.Rotate(m.Normals[v])), m.Colors[v], u, w, layer, m.Materials[v]);
            }
            for (var t = 0; t + 2 < m.Indices.Count; t += 3)
                placed.AddTriangle(m.Indices[t], m.Indices[t + 1], m.Indices[t + 2]);
            if (!f.Part.SpeedBrake)
                return new CutPiece(placed, f.HingeA, f.Axis);
            // Aérofrein : chaque triangle va au volet du côté de son centre, le long de
            // l'épaisseur de la gouverne (travers de la dérive, verticale des élevons).
            var plus = new Emitter(placed);
            var minus = new Emitter(placed);
            var pi = placed.Indices;
            for (var t = 0; t + 2 < pi.Count; t += 3)
                ((placed.Positions[pi[t]] + placed.Positions[pi[t + 1]] + placed.Positions[pi[t + 2]]).Dot(f.Thickness) >= 0.0 ? plus : minus)
                    .Triangle(pi[t], pi[t + 1], pi[t + 2]);
            return new CutPiece(placed, f.HingeA, f.Axis, plus.Model, minus.Model);
        }).ToArray());
        Console.WriteLine($"[apoapsis] gouvernes découpées dans {host.Id} : {string.Join(", ", result.Item2.Select(p => p.Model.Indices.Count / 3))} triangles");
        lock (Lock)
            Cache[key] = result;
        return result;
    }

    /// <summary>Copie de triangles d'un modèle source (sommets partagés gardés).</summary>
    private sealed class Emitter(PartModel source)
    {
        public readonly PartModel Model = new();
        private readonly Dictionary<int, int> _map = [];

        private int Vertex(int v)
        {
            if (_map.TryGetValue(v, out var n))
                return n;
            var (u, w, layer) = source.Tex[v];
            n = Model.AddVertex(source.Positions[v], source.Normals[v], source.Colors[v], u, w, layer, source.Materials[v]);
            _map[v] = n;
            return n;
        }

        public void Triangle(int a, int b, int c) => Model.AddTriangle(Vertex(a), Vertex(b), Vertex(c));

        /// <summary>Garde le côté <paramref name="side"/>·s ≥ 0 du triangle, en éventail.</summary>
        public void Clipped(ReadOnlySpan<(int V, double S)> tri, double side)
        {
            Span<int> poly = stackalloc int[4];
            var count = 0;
            for (var i = 0; i < 3; i++)
            {
                var (v, s) = tri[i];
                var (nv, ns) = tri[(i + 1) % 3];
                if (s * side >= 0.0)
                    poly[count++] = Vertex(v);
                if (s * ns < 0.0 && count < 4)
                    poly[count++] = Lerp(v, nv, s / (s - ns));
            }
            for (var i = 1; i + 1 < count; i++)
                Model.AddTriangle(poly[0], poly[i], poly[i + 1]);
        }

        private int Lerp(int a, int b, double t)
        {
            var (ua, va, la) = source.Tex[a];
            var (ub, vb, _) = source.Tex[b];
            var n = source.Normals[a] * (1.0 - t) + source.Normals[b] * t;
            return Model.AddVertex(source.Positions[a] * (1.0 - t) + source.Positions[b] * t,
                n.LengthSquared() > 1e-12 ? n.Normalized() : source.Normals[a],
                t < 0.5 ? source.Colors[a] : source.Colors[b],
                (float)(ua + (ub - ua) * t), (float)(va + (vb - va) * t), la, source.Materials[a]);
        }
    }
}
