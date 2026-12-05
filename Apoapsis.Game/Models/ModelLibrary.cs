using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game.Models;

/// <summary>
/// Bibliothèque des modèles glTF (data/models) : chargés à la première demande, leurs
/// textures rangées dans un tableau de couches commun (1024 × 1024, téléversé quand il
/// change), et pour chaque pièce qui en porte un, une copie placée dans le repère de la
/// pièce (échelle, axes, décalage du JSON « model »). Sans fichier, rien : la pièce
/// garde son modèle procédural.
/// </summary>
public static class ModelLibrary
{
    public const int LayerSize = 1024;

    private static readonly Dictionary<string, ImportedModel?> Files = [];
    private static readonly Dictionary<string, PartModel?> Parts = [];
    private static readonly object Lock = new();

    /// <summary>Couches du tableau de textures des modèles (toutes en <see cref="LayerSize"/>²).</summary>
    public static List<PlanetImage> Images { get; } = [];

    /// <summary>Incrémenté quand des couches sont ajoutées (la scène les renvoie au renderer).</summary>
    public static int Revision { get; private set; }

    /// <summary>Le fichier existe dans data/models (ou $APOAPSIS_TERRAIN/models).</summary>
    public static string? PathOf(string file) =>
        ElevationMap.CandidateDirectories("models").Select(d => Path.Combine(d, file)).FirstOrDefault(System.IO.File.Exists);

    /// <summary>Modèle d'un fichier (repère du fichier, unités du fichier), null s'il manque ou est illisible.</summary>
    public static ImportedModel? File(string file)
    {
        lock (Lock)
        {
            if (Files.TryGetValue(file, out var cached))
                return cached;
            ImportedModel? model = null;
            if (PathOf(file) is { } path)
            {
                try
                {
                    model = Gltf.Load(path);
                    var first = Images.Count;
                    foreach (var image in model.Images)
                        Images.Add(Resize(KeyBackground(image), LayerSize));
                    var tex = model.Mesh.Tex;
                    for (var i = 0; i < tex.Count; i++)
                        if (tex[i].Layer >= 0f)
                            tex[i] = (tex[i].U, tex[i].V, tex[i].Layer + first);
                    if (model.Images.Count > 0)
                        Revision++;
                    Console.WriteLine($"[apoapsis] modèle {file} : {model.Mesh.Positions.Count} sommets, {model.Mesh.Indices.Count / 3} triangles, {model.Images.Count} textures");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[apoapsis] modèle illisible ({path}) : {ex.Message}");
                    model = null;
                }
            }
            Files[file] = model;
            return model;
        }
    }

    /// <summary>Modèle glTF placé dans le repère de la pièce, ou null (pas de modèle, fichier absent).</summary>
    public static PartModel? ForPart(Part part)
    {
        if (part.ModelFile.Length == 0 && part.ModelAttachments.Count == 0)
            return null;
        lock (Lock)
        {
            if (Parts.TryGetValue(part.Id, out var cached))
                return cached;
        }
        // Modèles posés en plus : ceux qui se chargent retirent les nœuds qu'ils remplacent.
        var attached = part.ModelAttachments.Select(a => (Attachment: a, Source: File(a.File)))
            .Where(a => a.Source is not null).ToList();
        var replaced = attached.SelectMany(a => a.Attachment.Replaces).ToArray();
        // Plusieurs fichiers possibles (« a.glb;b.glb ») : même placement, maillages réunis.
        PartModel? placed = null;
        foreach (var file in part.ModelFile.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (File(file) is not { } source)
                continue;
            placed = Place(source.Mesh, part.ModelScale, part.ModelAxes, part.ModelOffset, placed, part.ModelClip,
                NodeMask(source, part.ModelNodes, replaced));
        }
        if (placed is not null || part.ModelFile.Length == 0)
            foreach (var (attachment, source) in attached)
                foreach (var (position, yaw) in attachment.At)
                    placed = Place(source!.Mesh, attachment.Scale, DQuat.FromAxisAngle(DVec3.UnitY, yaw * Math.PI / 180.0),
                        position, placed);
        lock (Lock)
            Parts[part.Id] = placed;
        return placed;
    }

    /// <summary>
    /// Sommets des nœuds nommés et de leurs descendants, moins ceux des nœuds écartés (remplacés
    /// par un modèle posé en plus), ou null (tout le fichier).
    /// </summary>
    private static bool[]? NodeMask(ImportedModel source, string[] nodes, string[] removed)
    {
        var dropped = removed.Where(source.Subtrees.ContainsKey).ToArray();
        if (nodes.Length == 0 && dropped.Length == 0)
            return null;
        var keep = new bool[source.Mesh.Positions.Count];
        if (nodes.Length == 0)
            Array.Fill(keep, true);
        foreach (var name in nodes)
            if (source.Subtrees.TryGetValue(name, out var range))
                Array.Fill(keep, true, range.First, range.Count);
            else
                Console.WriteLine($"[apoapsis] nœud « {name} » absent du modèle");
        foreach (var name in dropped)
        {
            var range = source.Subtrees[name];
            Array.Fill(keep, false, range.First, range.Count);
        }
        return keep;
    }

    /// <summary>Copie mise à l'échelle (uniforme), tournée et décalée.</summary>
    public static PartModel Place(PartModel source, double scale, DQuat axes, DVec3 offset, PartModel? into = null,
        (double Min, double Max)? clip = null) =>
        Place(source, new DVec3(scale, scale, scale), axes, offset, into, clip);

    /// <summary>
    /// Copie mise à l'échelle axe par axe, tournée et décalée. Sans tranche ni nœuds, les sommets
    /// gardent leur indice du fichier (les articulations s'en servent) ; avec, seuls les sommets
    /// des triangles gardés sont copiés (un étage n'emporte pas tout le lanceur).
    /// </summary>
    public static PartModel Place(PartModel source, DVec3 scale, DQuat axes, DVec3 offset, PartModel? into = null,
        (double Min, double Max)? clip = null, bool[]? keep = null)
    {
        var m = into ?? new PartModel();
        var whole = clip is null && keep is null;
        var copied = new int[source.Positions.Count];
        Array.Fill(copied, -1);

        int Vertex(int i)
        {
            if (copied[i] >= 0)
                return copied[i];
            var (u, v, layer) = source.Tex[i];
            var p = source.Positions[i];
            p = new DVec3(p.X * scale.X, p.Y * scale.Y, p.Z * scale.Z);
            // Échelle non uniforme : les normales suivent la transposée inverse (diagonale).
            var n = source.Normals[i];
            n = new DVec3(n.X / scale.X, n.Y / scale.Y, n.Z / scale.Z);
            n = n.LengthSquared() > 1e-12 ? n.Normalized() : DVec3.UnitY;
            return copied[i] = m.AddVertex(axes.Rotate(p) + offset, axes.Rotate(n), source.Colors[i], u, v, layer,
                source.Materials[i]);
        }

        if (whole)
            for (var i = 0; i < source.Positions.Count; i++)
                Vertex(i);
        for (var i = 0; i + 2 < source.Indices.Count; i += 3)
        {
            int a = source.Indices[i], b = source.Indices[i + 1], c = source.Indices[i + 2];
            if (keep is not null && !keep[a])
                continue;
            // Tranche : le triangle appartient à la pièce si son centre y est.
            if (clip is { } k)
            {
                var y = (source.Positions[a].Y + source.Positions[b].Y + source.Positions[c].Y) / 3.0;
                if (y < k.Min || y >= k.Max)
                    continue;
            }
            m.AddTriangle(Vertex(a), Vertex(b), Vertex(c));
        }
        return m;
    }

    /// <summary>
    /// Décalque sur fond uni (drapeaux sur bleu marine de la Saturn V, inscriptions sur blanc) :
    /// si la couleur du coin couvre plus de 85 % de l'image, elle devient transparente et
    /// laisse voir la couleur du matériau. Les vraies textures (tuiles, panneaux) restent intactes.
    /// </summary>
    private static PlanetImage KeyBackground(PlanetImage image)
    {
        var rgba = image.Rgba;
        var (r, g, b) = (rgba[0], rgba[1], rgba[2]);
        var count = 0;
        for (var i = 0; i < rgba.Length; i += 4)
            if (Math.Abs(rgba[i] - r) <= 3 && Math.Abs(rgba[i + 1] - g) <= 3 && Math.Abs(rgba[i + 2] - b) <= 3)
                count++;
        if (count < rgba.Length / 4 * 0.85)
            return image;
        var keyed = (byte[])rgba.Clone();
        for (var i = 0; i < keyed.Length; i += 4)
            if (Math.Abs(keyed[i] - r) <= 3 && Math.Abs(keyed[i + 1] - g) <= 3 && Math.Abs(keyed[i + 2] - b) <= 3)
                keyed[i + 3] = 0;
        return new PlanetImage { Width = image.Width, Height = image.Height, Rgba = keyed };
    }

    /// <summary>Redimensionnement bilinéaire en carré (les coordonnées de texture restent normalisées).</summary>
    private static PlanetImage Resize(PlanetImage src, int size)
    {
        if (src.Width == size && src.Height == size)
            return src;
        var dst = new byte[size * size * 4];
        Parallel.For(0, size, y =>
        {
            var fy = (y + 0.5) * src.Height / size - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(fy), 0, src.Height - 1);
            var y1 = Math.Min(y0 + 1, src.Height - 1);
            var ty = Math.Clamp(fy - y0, 0.0, 1.0);
            for (var x = 0; x < size; x++)
            {
                var fx = (x + 0.5) * src.Width / size - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(fx), 0, src.Width - 1);
                var x1 = Math.Min(x0 + 1, src.Width - 1);
                var tx = Math.Clamp(fx - x0, 0.0, 1.0);
                for (var c = 0; c < 4; c++)
                {
                    var a = src.Rgba[(y0 * src.Width + x0) * 4 + c] * (1 - tx) + src.Rgba[(y0 * src.Width + x1) * 4 + c] * tx;
                    var b = src.Rgba[(y1 * src.Width + x0) * 4 + c] * (1 - tx) + src.Rgba[(y1 * src.Width + x1) * 4 + c] * tx;
                    dst[(y * size + x) * 4 + c] = (byte)Math.Round(a * (1 - ty) + b * ty);
                }
            }
        });
        return new PlanetImage { Width = size, Height = size, Rgba = dst };
    }
}
