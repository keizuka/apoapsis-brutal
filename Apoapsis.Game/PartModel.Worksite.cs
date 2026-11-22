using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Chantier : modèle d'un vaisseau monté jusqu'à une hauteur, et son échafaudage.</summary>
public sealed partial class PartModel
{
    /// <summary>
    /// Pièces du vaisseau réunies dans son repère (autour du centre de masse), sans les triangles
    /// au-dessus de la fraction <paramref name="progress"/> de sa hauteur le long de <paramref name="up"/>.
    /// </summary>
    public static PartModel BuiltUpTo(Vessel v, DVec3 up, double progress)
    {
        var com = v.CenterOfMassLocal;
        var parts = v.Parts.Where(p => !p.Shielded).Select(p => (Part: p, Model: Shown(v, p))).ToList();
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var (p, m) in parts)
            foreach (var x in m.Positions)
            {
                var h = (p.Position + p.Rotation.Rotate(x) - com).Dot(up);
                (lo, hi) = (Math.Min(lo, h), Math.Max(hi, h));
            }
        var top = lo + (hi - lo) * Math.Clamp(progress, 0.0, 1.0);
        var built = new PartModel();
        foreach (var (p, m) in parts)
        {
            var map = new Dictionary<int, int>();
            int Copy(int i)
            {
                if (map.TryGetValue(i, out var j))
                    return j;
                j = built.Positions.Count;
                built.Positions.Add(p.Position + p.Rotation.Rotate(m.Positions[i]) - com);
                built.Normals.Add(p.Rotation.Rotate(m.Normals[i]));
                built.Colors.Add(m.Colors[i]);
                built.Materials.Add(m.Materials[i]);
                built.Tex.Add(i < m.Tex.Count ? m.Tex[i] : (0f, 0f, -1f));
                return map[i] = j;
            }
            for (var t = 0; t + 2 < m.Indices.Count; t += 3)
            {
                var (a, b, c) = (m.Indices[t], m.Indices[t + 1], m.Indices[t + 2]);
                double H(int i) => (p.Position + p.Rotation.Rotate(m.Positions[i]) - com).Dot(up);
                if (Math.Min(H(a), Math.Min(H(b), H(c))) > top)
                    continue;
                built.Indices.AddRange([Copy(a), Copy(b), Copy(c)]);
            }
        }
        return built;
    }

    /// <summary>
    /// Échafaudage autour du vaisseau (son repère, autour du centre de masse) : poteaux aux coins
    /// de son emprise, planchers tous les 2 m jusqu'au sommet, filet de chantier orange.
    /// </summary>
    public static PartModel Scaffold(Vessel v, DVec3 up)
    {
        var com = v.CenterOfMassLocal;
        var side = up.AnyPerpendicular().Normalized();
        var depth = up.Cross(side).Normalized();
        double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = double.PositiveInfinity, y1 = double.NegativeInfinity,
            z0 = double.PositiveInfinity, z1 = double.NegativeInfinity;
        foreach (var p in v.Parts)
            foreach (var x in Shown(v, p).Positions)
            {
                var at = p.Position + p.Rotation.Rotate(x) - com;
                (x0, x1) = (Math.Min(x0, at.Dot(side)), Math.Max(x1, at.Dot(side)));
                (y0, y1) = (Math.Min(y0, at.Dot(up)), Math.Max(y1, at.Dot(up)));
                (z0, z1) = (Math.Min(z0, at.Dot(depth)), Math.Max(z1, at.Dot(depth)));
            }
        (x0, x1, z0, z1, y1) = (x0 - 0.8, x1 + 0.8, z0 - 0.8, z1 + 0.8, y1 + 1.0);
        DVec3 P(double x, double y, double z) => side * x + up * y + depth * z;
        var m = new PartModel { Material = Mat.Brushed };
        foreach (var x in new[] { x0, x1 })
            foreach (var z in new[] { z0, z1 })
                m.Strut(P(x, y0, z), P(x, y1, z), 0.05, Steel);
        var axes = (side, up, depth);
        var plank = Color(0.55, 0.42, 0.25, Finish.Matte);
        var net = Color(1.0, 0.45, 0.1, Finish.Matte);
        for (var y = y0 + 2.0; y <= y1; y += 2.0)
        {
            // Planchers en bois sur deux côtés, lisses en acier sur les quatre.
            m.Material = Mat.Plain;
            m.Box(P((x0 + x1) * 0.5, y, z0 + 0.35), axes, new DVec3(x1 - x0, 0.05, 0.7), plank);
            m.Box(P((x0 + x1) * 0.5, y, z1 - 0.35), axes, new DVec3(x1 - x0, 0.05, 0.7), plank);
            m.Material = Mat.Brushed;
            m.Strut(P(x0, y + 1.0, z0), P(x1, y + 1.0, z0), 0.03, Yellow);
            m.Strut(P(x0, y + 1.0, z1), P(x1, y + 1.0, z1), 0.03, Yellow);
            m.Strut(P(x0, y + 1.0, z0), P(x0, y + 1.0, z1), 0.03, Yellow);
            m.Strut(P(x1, y + 1.0, z0), P(x1, y + 1.0, z1), 0.03, Yellow);
        }
        // Filet de chantier sur la face avant (bas de l'échafaudage).
        m.Material = Mat.Plain;
        m.Box(P((x0 + x1) * 0.5, y0 + Math.Min(1.2, (y1 - y0) * 0.5), z0 - 0.05), axes, new DVec3(x1 - x0, Math.Min(2.4, y1 - y0), 0.02), net);
        return m;
    }

    private static readonly Dictionary<(int Size, int Kind, bool Box), PartModel> WindowCache = [];

    /// <summary>
    /// Fenêtres éclairées d'un module (repère de la pièce, +Y en haut) : anneau de hublots autour
    /// d'un cylindre de rayon <paramref name="radius"/>, ou deux par face d'une boîte (demi-côtés
    /// <paramref name="radius"/> × <paramref name="halfZ"/>). <paramref name="kind"/> : 0 lumière chaude,
    /// 1 secours (rouge sombre, courant coupé).
    /// </summary>
    public static PartModel Windows(double radius, double halfZ, bool box, int kind)
    {
        var key = ((int)Math.Round(radius * 4.0) * 1000 + (int)Math.Round(halfZ * 4.0), kind, box);
        lock (WindowCache)
        {
            if (WindowCache.TryGetValue(key, out var cached))
                return cached;
            var m = new PartModel { Material = Mat.Plain };
            var color = kind == 0 ? Color(1.0, 0.78, 0.45, Finish.Emissive) : Color(0.55, 0.06, 0.04, Finish.Emissive);
            var size = new DVec3(0.55, 0.38, 0.03);
            if (box)
            {
                foreach (var (normal, half, span) in new[] { (DVec3.UnitX, radius, halfZ), (-DVec3.UnitX, radius, halfZ), (DVec3.UnitZ, halfZ, radius), (-DVec3.UnitZ, halfZ, radius) })
                {
                    var along = DVec3.UnitY.Cross(normal);
                    foreach (var f in new[] { -0.35, 0.35 })
                        m.Box(normal * (half + 0.02) + along * (f * span), (along, DVec3.UnitY, normal), size, color);
                }
            }
            else
            {
                var count = Math.Clamp((int)(radius * 3.0), 4, 16);
                for (var i = 0; i < count; i++)
                {
                    var a = 2.0 * Math.PI * i / count;
                    var normal = new DVec3(Math.Cos(a), 0.0, Math.Sin(a));
                    m.Box(normal * (radius + 0.02), (DVec3.UnitY.Cross(normal), DVec3.UnitY, normal), size, color);
                }
            }
            return WindowCache[key] = m;
        }
    }

    private static readonly Dictionary<int, PartModel> LadderCache = [];

    /// <summary>
    /// Échelle à crinoline (repère : pied à l'origine, +Y le long de l'échelle, +Z vers l'extérieur) :
    /// deux montants, un échelon tous les 30 cm, arceaux de sécurité au-dessus de 2,2 m.
    /// </summary>
    public static PartModel LadderModel(double height)
    {
        var key = (int)Math.Round(height * 2.0);
        lock (LadderCache)
        {
            if (LadderCache.TryGetValue(key, out var cached))
                return cached;
            var h = key / 2.0;
            var m = new PartModel { Material = Mat.Brushed };
            foreach (var x in new[] { -0.22, 0.22 })
                m.Strut(new DVec3(x, 0.0, 0.0), new DVec3(x, h, 0.0), 0.025, Yellow);
            for (var y = 0.3; y < h; y += 0.3)
                m.Strut(new DVec3(-0.22, y, 0.0), new DVec3(0.22, y, 0.0), 0.015, Steel);
            for (var y = 2.2; y < h; y += 0.9)
                for (var k = 0; k < 6; k++)
                {
                    var (a0, a1) = (Math.PI * k / 6.0, Math.PI * (k + 1) / 6.0);
                    DVec3 Arc(double a) => new(-0.35 * Math.Cos(a), y, 0.35 * Math.Sin(a) * 1.6);
                    m.Strut(Arc(a0), Arc(a1), 0.012, Yellow);
                }
            return LadderCache[key] = m;
        }
    }
}
