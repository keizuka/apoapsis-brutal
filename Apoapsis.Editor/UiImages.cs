using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.StbApi;

namespace Apoapsis.Editor;

/// <summary>
/// Images dans les fenêtres : vignettes des sauvegardes (PNG à côté du fichier) et aperçus des pièces et des
/// véhicules (rendus sur le processeur, voir <see cref="PartThumbnail"/>), mis en cache sur le GPU par le moteur de rendu.
/// </summary>
public static class UiImages
{
    /// <summary>Moteur de rendu (posé au démarrage).</summary>
    public static Renderer? Renderer;

    /// <summary>Affiche l'image <paramref name="key"/> (chargée la première fois) ; faux si elle n'existe pas.</summary>
    public static bool Show(string key, Func<PlanetImage?> load, float2 size)
    {
        if (Renderer?.UiImage(key, load) is not { } texture)
            return false;
        ImGui.Image(texture, size);
        return true;
    }

    /// <summary>Vignette d'une sauvegarde (clé : chemin et date du PNG, une nouvelle vignette se recharge).</summary>
    public static bool Thumbnail(string savePath, float width)
    {
        var png = Apoapsis.Game.Game.ThumbnailPath(savePath);
        if (!File.Exists(png))
            return false;
        var key = $"{png}@{File.GetLastWriteTimeUtc(png).Ticks}";
        return Show(key, () => LoadPng(png), new float2(width, width * 9f / 16f));
    }

    private static PlanetImage? LoadPng(string path)
    {
        using var image = Stb.Load(path, 4);
        return image.IsNull() ? null : new PlanetImage { Width = image.Width, Height = image.Height, Rgba = image.AsSpan().ToArray() };
    }
}
