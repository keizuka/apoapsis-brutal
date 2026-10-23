using Apoapsis.Core;
using Apoapsis.Render;
using Brutal.StbApi;

namespace Apoapsis.Game;

/// <summary>
/// Textures d'albédo des corps (<c>data/&lt;corps&gt;/albedo.jpg</c>, installées
/// par <c>tools/setup_textures.sh</c>), décodées par stb_image hors du thread
/// principal :
///
/// - une couche 2048 × 1024 par corps pour la vue globale (sphère du raytracer) ;
/// - la pleine résolution du corps survolé pour le terrain voxel (8k pour la
///   Lune et Mars, 5400 × 2700 pour la Terre). Vénus a un <c>surface.jpg</c> : le
///   sol sous ses nuages.
/// </summary>
public static class PlanetTextures
{
    /// <summary>Plus grand côté gardé pour la texture du sol (limite courante des GPU : 16k).</summary>
    public const int MaxSurfaceWidth = 8192;

    /// <summary>Couches en plus des corps, à la suite : nuages et lumières nocturnes de la Terre.</summary>
    public static readonly (string Body, string File)[] Extras = [("earth", "clouds.jpg"), ("earth", "night.jpg")];

    /// <summary>L'image d'une couche supplémentaire est installée (tools/setup_textures.sh).</summary>
    public static bool HasExtra(string body, string file) =>
        ElevationMap.CandidateDirectories(body).Any(d => File.Exists(Path.Combine(d, file)));

    /// <summary>
    /// Une couche par corps, dans l'ordre donné (couleur unie si l'image manque),
    /// puis les couches de <see cref="Extras"/> (noires si absentes).
    /// </summary>
    public static Task<PlanetImage?[]> LoadLayersAsync(IReadOnlyList<CelestialBody> bodies) => Task.Run(() =>
    {
        var layers = new PlanetImage?[bodies.Count + Extras.Length];
        Parallel.For(0, layers.Length, i =>
        {
            PlanetImage? image;
            PlanetImage fallback;
            if (i < bodies.Count)
            {
                image = Load(bodies[i].Id, "albedo.jpg");
                fallback = Solid(bodies[i], SceneView.PlanetLayerWidth, SceneView.PlanetLayerHeight);
            }
            else
            {
                var (body, file) = Extras[i - bodies.Count];
                image = Load(body, file);
                fallback = new PlanetImage
                {
                    Width = SceneView.PlanetLayerWidth,
                    Height = SceneView.PlanetLayerHeight,
                    Rgba = new byte[SceneView.PlanetLayerWidth * SceneView.PlanetLayerHeight * 4],
                };
            }
            var layer = image is null ? fallback : Resize(image, SceneView.PlanetLayerWidth, SceneView.PlanetLayerHeight);
            layer.BuildMips();
            layers[i] = layer;
        });
        return layers;
    });

    private static PlanetImage Solid(CelestialBody body, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        var c = body.Color;
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = (byte)(c.X * 255f);
            rgba[i + 1] = (byte)(c.Y * 255f);
            rgba[i + 2] = (byte)(c.Z * 255f);
            rgba[i + 3] = 255;
        }
        return new PlanetImage { Width = width, Height = height, Rgba = rgba };
    }

    /// <summary>Texture pleine résolution du sol d'un corps (null si aucune).</summary>
    public static Task<PlanetImage?> LoadSurfaceAsync(CelestialBody body) => Task.Run(() =>
    {
        var image = Load(body.Id, "surface.jpg") ?? Load(body.Id, "albedo.jpg");
        if (image is null)
            return null;
        if (image.Width > MaxSurfaceWidth)
            image = Resize(image, MaxSurfaceWidth, MaxSurfaceWidth / 2);
        image.BuildMips();
        return image;
    });

    /// <summary>Décode <c>data/&lt;corps&gt;/&lt;fichier&gt;</c> en RGBA8.</summary>
    public static PlanetImage? Load(string bodyId, string file)
    {
        foreach (var dir in ElevationMap.CandidateDirectories(bodyId))
        {
            var path = Path.Combine(dir, file);
            if (!File.Exists(path))
                continue;

            try
            {
                using var image = Stb.Load(path, 4);
                if (image.IsNull())
                {
                    Stb.TryGetFailureReason(out var reason);
                    Console.WriteLine($"[apoapsis] texture illisible ({path}) : {reason}");
                    continue;
                }

                Console.WriteLine($"[apoapsis] texture {bodyId} : {image.Width}x{image.Height} ({path})");
                return new PlanetImage
                {
                    Width = image.Width,
                    Height = image.Height,
                    Rgba = image.AsSpan().ToArray(),
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[apoapsis] texture illisible ({path}) : {ex.Message}");
            }
        }

        return null;
    }

    /// <summary>Réduction par moyenne de zone (filtre boîte aux bords fractionnaires près).</summary>
    public static PlanetImage Resize(PlanetImage source, int width, int height)
    {
        if (source.Width == width && source.Height == height)
            return source;

        var src = source.Rgba;
        var dst = new byte[width * height * 4];
        var sx = source.Width / (double)width;
        var sy = source.Height / (double)height;

        Parallel.For(0, height, y =>
        {
            var y0 = (int)(y * sy);
            var y1 = Math.Max(y0 + 1, Math.Min((int)((y + 1) * sy), source.Height));
            for (var x = 0; x < width; x++)
            {
                var x0 = (int)(x * sx);
                var x1 = Math.Max(x0 + 1, Math.Min((int)((x + 1) * sx), source.Width));
                int r = 0, g = 0, b = 0, a = 0;
                for (var j = y0; j < y1; j++)
                {
                    var row = j * source.Width * 4;
                    for (var i = x0; i < x1; i++)
                    {
                        var k = row + i * 4;
                        r += src[k];
                        g += src[k + 1];
                        b += src[k + 2];
                        a += src[k + 3];
                    }
                }

                var n = (y1 - y0) * (x1 - x0);
                var o = (y * width + x) * 4;
                dst[o] = (byte)(r / n);
                dst[o + 1] = (byte)(g / n);
                dst[o + 2] = (byte)(b / n);
                dst[o + 3] = (byte)(a / n);
            }
        });

        return new PlanetImage { Width = width, Height = height, Rgba = dst };
    }
}
