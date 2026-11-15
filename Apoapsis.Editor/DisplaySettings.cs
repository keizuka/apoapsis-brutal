using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Editor;

/// <summary>
/// Réglages d'affichage : taille de la fenêtre et échelle de l'interface.
/// Enregistrés dans <c>DataPaths.UserConfig/apoapsis-brutal/video.json</c> ; la taille
/// s'applique au démarrage (la swapchain se recrée ensuite toute seule au redimensionnement),
/// l'échelle de l'interface tout de suite.
/// </summary>
public static class DisplaySettings
{
    public const int MinWidth = 1024, MinHeight = 640;

    /// <summary>Tailles proposées dans les options (largeur, hauteur, libellé).</summary>
    public static readonly (int Width, int Height)[] Presets =
        [(1280, 720), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160)];

    /// <summary>Ombres projetées par le Soleil (carte de 2048²) : à couper sur une petite carte graphique.</summary>
    public static bool Shadows { get; set; } = true;

    /// <summary>Qualité : 0 basse, 1 moyenne, 2 haute (carte d'ombre, détail du relief).</summary>
    public static int Quality { get; set; } = 2;

    public static readonly string[] QualityNames = ["Basse", "Moyenne", "Haute"];

    /// <summary>Résolution du rendu de la scène (%) : 100, 75 ou 50 ; l'interface reste nette.</summary>
    public static int RenderPercent { get; set; } = 100;

    public static readonly int[] RenderPercents = [100, 75, 50];

    /// <summary>
    /// Applique la qualité : détail du relief tout de suite, taille de la carte d'ombre au prochain
    /// démarrage (le moteur de rendu la crée une fois). Basse : relief plus grossier au loin,
    /// ombres en 1024² ; moyenne : ombres en 1024² ; haute : 2048², relief le plus fin.
    /// </summary>
    public static void ApplyQuality()
    {
        Apoapsis.Game.VoxelTerrain.SplitFactor = Quality switch { 0 => 1.35, 1 => 1.7, _ => 2.0 };
        Apoapsis.Render.Renderer.ShadowSize = Quality >= 2 ? 2048 : 1024;
        // APOAPSIS_ECHELLE=75 : résolution du rendu imposée (captures).
        var percent = int.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_ECHELLE"), out var forced) ? forced : RenderPercent;
        Apoapsis.Render.Renderer.RenderScale = Math.Clamp(percent, 50, 100) / 100f;
    }

    public static int Width { get; set; } = 1600;
    public static int Height { get; set; } = 900;

    private static string File_ =>
        Path.Combine(DataPaths.UserConfig, "apoapsis-brutal", "video.json");

    public static void Load()
    {
        try
        {
            if (!File.Exists(File_) || JsonNode.Parse(File.ReadAllText(File_)) is not JsonObject json)
                return;
            if (json["largeur"]?.GetValueKind() == JsonValueKind.Number)
                Width = Math.Max(MinWidth, (int)json["largeur"]!);
            if (json["ombres"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
                Shadows = (bool)json["ombres"]!;
            if (json["hauteur"]?.GetValueKind() == JsonValueKind.Number)
                Height = Math.Max(MinHeight, (int)json["hauteur"]!);
            if (json["qualite"]?.GetValueKind() == JsonValueKind.Number)
                Quality = Math.Clamp((int)json["qualite"]!, 0, 2);
            if (json["rendu"]?.GetValueKind() == JsonValueKind.Number)
                RenderPercent = Math.Clamp((int)json["rendu"]!, 50, 100);

        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[affichage] réglages illisibles : {e.Message}");
        }
    }

    public static void Save()
    {
        var json = new JsonObject { ["largeur"] = Width, ["hauteur"] = Height, ["ombres"] = Shadows, ["qualite"] = Quality, ["rendu"] = RenderPercent };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[affichage] réglages non enregistrés : {e.Message}");
        }
    }
}
