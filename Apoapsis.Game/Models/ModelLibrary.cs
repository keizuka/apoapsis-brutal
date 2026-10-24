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
                        Images.Add(Resize(image, LayerSize));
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
        if (part.ModelFile.Length == 0)
            return null;
        lock (Lock)
        {
            if (Parts.TryGetValue(part.Id, out var cached))
                return cached;
        }
        // Plusieurs fichiers possibles (« a.glb;b.glb ») : même placement, maillages réunis.
        PartModel? placed = null;
        foreach (var file in part.ModelFile.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (File(file) is not { } source)
                continue;
            placed = Place(source.Mesh, part.ModelScale, part.ModelAxes, part.ModelOffset, placed);
        }
        lock (Lock)
            Parts[part.Id] = placed;
        return placed;
    }

    /// <summary>Copie mise à l'échelle, tournée et décalée.</summary>
    public static PartModel Place(PartModel source, double scale, DQuat axes, DVec3 offset, PartModel? into = null)
    {
        var m = into ?? new PartModel();
        var first = m.Positions.Count;
        for (var i = 0; i < source.Positions.Count; i++)
        {
            var (u, v, layer) = source.Tex[i];
            m.AddVertex(axes.Rotate(source.Positions[i] * scale) + offset, axes.Rotate(source.Normals[i]), source.Colors[i], u, v, layer,
                source.Materials[i]);
        }
        for (var i = 0; i + 2 < source.Indices.Count; i += 3)
            m.AddTriangle(first + source.Indices[i], first + source.Indices[i + 1], first + source.Indices[i + 2]);
        return m;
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
