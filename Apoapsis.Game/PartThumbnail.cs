using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Aperçu d'une pièce pour sa fiche : son modèle (le bâtiment au sol pour un module de colonie) rendu sur le
/// processeur, vu de trois quarts d'en haut, faces ombrées par une lumière fixe, sur fond sombre. Pas de GPU : une
/// image RGBA que l'interface envoie une fois comme texture.
/// </summary>
public static class PartThumbnail
{
    /// <summary>Aperçu d'un véhicule : les modèles de ses pièces à leur place (repère du plan, +Z vers le haut au hangar).</summary>
    public static PlanetImage Render(Vessel v, bool hangar, int size = 192)
    {
        var (positions, colors, indices) = (new List<DVec3>(), new List<uint>(), new List<int>());
        // Plan du hangar : +Z est le haut, +Y l'avant ; on le redresse (+Y vers le haut, l'avant vers −Z).
        var upright = hangar ? DQuat.FromAxisAngle(DVec3.UnitX, -Math.PI * 0.5) : DQuat.Identity;
        foreach (var part in v.Parts.Where(p => !p.Hidden))
        {
            var model = PartModel.For(part);
            var start = positions.Count;
            positions.AddRange(model.Positions.Select(x => upright.Rotate(part.Position + part.Rotation.Rotate(x))));
            colors.AddRange(model.Colors);
            indices.AddRange(model.Indices.Select(i => i + start));
        }
        return Render(positions, colors, indices, size);
    }

    public static PlanetImage Render(PartModel model, int size = 192) => Render(model.Positions, model.Colors, model.Indices, size);

    private static PlanetImage Render(IReadOnlyList<DVec3> positions, IReadOnlyList<uint> colors, IReadOnlyList<int> idx, int size)
    {
        var rgba = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = (22, 26, 30, 255);
        var image = new PlanetImage { Width = size, Height = size, Rgba = rgba };
        if (positions.Count == 0)
            return image;

        // Vue de trois quarts, façade (−Z) vers nous : 215° autour de la verticale, puis 25° vers le bas.
        var yaw = DQuat.FromAxisAngle(DVec3.UnitY, 215.0 * Math.PI / 180.0);
        var pitch = DQuat.FromAxisAngle(DVec3.UnitX, 25.0 * Math.PI / 180.0);
        var view = (pitch * yaw).Normalized();
        var points = positions.Select(p => view.Rotate(p)).ToArray();
        double minX = points.Min(p => p.X), maxX = points.Max(p => p.X), minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        var scale = (size - 12) / Math.Max(maxX - minX, maxY - minY);
        var (cx, cy) = ((minX + maxX) * 0.5, (minY + maxY) * 0.5);
        (double X, double Y, double Z) Screen(DVec3 p) => (size * 0.5 + (p.X - cx) * scale, size * 0.5 - (p.Y - cy) * scale, p.Z);

        var depth = new double[size * size];
        Array.Fill(depth, double.NegativeInfinity);
        var light = new DVec3(-0.4, 0.8, 0.45).Normalized();
        for (var t = 0; t + 2 < idx.Count; t += 3)
        {
            var (a, b, c) = (points[idx[t]], points[idx[t + 1]], points[idx[t + 2]]);
            var normal = (b - a).Cross(c - a);
            if (normal.LengthSquared() < 1e-18)
                continue;
            normal = normal.Normalized();
            if (normal.Z < 0.0)
                normal = -normal; // faces vues des deux côtés (modèles non fermés)
            var shade = 0.35 + 0.65 * Math.Max(0.0, normal.Dot(light));
            var color = colors[idx[t]];
            var (r, g, bl) = (color & 0xFF, (color >> 8) & 0xFF, (color >> 16) & 0xFF);
            Fill(Screen(a), Screen(b), Screen(c), size, depth, rgba,
                ((byte)Math.Min(255.0, r * shade), (byte)Math.Min(255.0, g * shade), (byte)Math.Min(255.0, bl * shade)));
        }
        return image;
    }

    /// <summary>Remplit un triangle (coordonnées écran, profondeur : plus grand = plus près) avec test de profondeur.</summary>
    private static void Fill((double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c,
        int size, double[] depth, byte[] rgba, (byte R, byte G, byte B) color)
    {
        var x0 = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))));
        var x1 = Math.Min(size - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X))));
        var y0 = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
        var y1 = Math.Min(size - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (Math.Abs(area) < 1e-9)
            return;
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var (px, py) = (x + 0.5, y + 0.5);
                var w0 = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area;
                var w1 = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                var w2 = 1.0 - w0 - w1;
                if (w0 < 0.0 || w1 < 0.0 || w2 < 0.0)
                    continue;
                var z = w0 * a.Z + w1 * b.Z + w2 * c.Z;
                var k = y * size + x;
                if (z <= depth[k])
                    continue;
                depth[k] = z;
                (rgba[k * 4], rgba[k * 4 + 1], rgba[k * 4 + 2]) = color;
            }
    }
}
