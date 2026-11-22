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
    /// Réglage automatique (tant que le joueur n'a pas choisi lui-même dans les options) : qualité et
    /// résolution du rendu selon la carte graphique au premier démarrage, puis rendu baissé d'un cran
    /// si l'image reste lente en vol. Coupé pendant les captures (APOAPSIS_CAPTURE).
    /// </summary>
    public static bool Auto { get; set; } = true;

    private static bool Capturing => Environment.GetEnvironmentVariable("APOAPSIS_CAPTURE") is { Length: > 0 };

    /// <summary>Premier démarrage, réglage automatique : qualité moyenne (ombres 1024²) avant de connaître la carte.</summary>
    public static void BeforeRenderer()
    {
        if (Auto && !_loaded && !Capturing)
            Quality = 1;
    }

    /// <summary>Carte graphique connue : intégrée → qualité moyenne, rendu à 75 % ; dédiée → haute, 100 %.</summary>
    public static void Detect(bool integrated, string gpu)
    {
        if (!Auto || Capturing || _loaded)
            return; // déjà réglé (au premier démarrage, ou par le joueur)
        (Quality, RenderPercent) = integrated ? (1, 75) : (2, 100);
        ApplyQuality();
        Save();
        Console.WriteLine($"[affichage] réglage automatique pour {gpu} : qualité {QualityNames[Quality].ToLowerInvariant()}, rendu à {RenderPercent} %");
    }

    private static double _slowSeconds;

    /// <summary>
    /// En vol, réglage automatique : 8 s d'affilée sous 35 images/s (scène lourde, carte intégrée) font
    /// baisser la résolution du rendu d'un cran (100 → 75 → 50 %) ; renvoie le message à journaliser.
    /// </summary>
    public static string? Tune(double frameSeconds)
    {
        if (!Auto || Capturing || RenderPercent <= 50)
            return null;
        _slowSeconds = frameSeconds > 1.0 / 35.0 ? _slowSeconds + frameSeconds : Math.Max(0.0, _slowSeconds - frameSeconds * 2.0);
        if (_slowSeconds < 8.0)
            return null;
        _slowSeconds = 0.0;
        RenderPercent = RenderPercent > 75 ? 75 : 50;
        ApplyQuality();
        Save();
        return $"Image lente : rendu réduit automatiquement à {RenderPercent} % (Options pour choisir)";
    }

    private static bool _loaded;

    /// <summary>
    /// Applique la qualité : détail du relief tout de suite, taille de la carte d'ombre au prochain
    /// démarrage (le moteur de rendu la crée une fois). Basse : relief plus grossier au loin,
    /// ombres en 1024² ; moyenne : ombres en 1024² ; haute : 2048², relief le plus fin.
    /// </summary>
    public static void ApplyQuality()
    {
        Apoapsis.Game.Game.TerrainDetail = Quality switch { 0 => 1.35, 1 => 1.7, _ => 2.0 };
        // APOAPSIS_OMBRE_LOINTAINE=0 : carte d'ombre lointaine coupée (comparaison en capture).
        Apoapsis.Game.Game.FarShadows = Quality >= 1 && Environment.GetEnvironmentVariable("APOAPSIS_OMBRE_LOINTAINE") != "0";
        Apoapsis.Render.Renderer.ShadowSize = Quality >= 2 ? 2048 : 1024;
        // APOAPSIS_ECHELLE=75 : résolution du rendu imposée (captures).
        var percent = int.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_ECHELLE"), out var forced) ? forced : RenderPercent;
        Apoapsis.Render.Renderer.RenderScale = Math.Clamp(percent, 50, 100) / 100f;
    }

    /// <summary>Taille de l'interface (%) ; 0 : automatique, selon la hauteur de la fenêtre (100 % en 1080p).</summary>
    public static int UiScale { get; set; }

    public static readonly int[] UiScales = [0, 80, 100, 125, 150, 200];

    /// <summary>Facteur appliqué au texte de l'interface (les écrans de bord ont leur propre contexte, inchangés).</summary>
    public static float UiFactor(float windowHeight) =>
        ForcedScale > 0 ? ForcedScale / 100f : UiScale > 0 ? UiScale / 100f : Math.Clamp(windowHeight / 1080f, 0.8f, 2f);

    /// <summary>APOAPSIS_INTERFACE=150 : taille d'interface imposée (captures), sans toucher au réglage enregistré.</summary>
    private static readonly int ForcedScale = int.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_INTERFACE"), out var forced) ? forced : 0;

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
            _loaded = json["qualite"] is not null;
            if (json["largeur"]?.GetValueKind() == JsonValueKind.Number)
                Width = Math.Max(MinWidth, (int)json["largeur"]!);
            if (json["ombres"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
                Shadows = (bool)json["ombres"]!;
            if (json["hauteur"]?.GetValueKind() == JsonValueKind.Number)
                Height = Math.Max(MinHeight, (int)json["hauteur"]!);
            if (json["qualite"]?.GetValueKind() == JsonValueKind.Number)
                Quality = Math.Clamp((int)json["qualite"]!, 0, 2);
            if (json["interface"]?.GetValueKind() == JsonValueKind.Number)
                UiScale = Math.Clamp((int)json["interface"]!, 0, 200);
            if (json["rendu"]?.GetValueKind() == JsonValueKind.Number)
                RenderPercent = Math.Clamp((int)json["rendu"]!, 50, 100);
            // Automatique : demandé, ou fichier d'avant ce réglage resté aux valeurs par défaut.
            Auto = json["auto"]?.GetValueKind() is JsonValueKind.True
                   || (json["auto"] is null && (!_loaded || (Quality == 2 && RenderPercent == 100)));

        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[affichage] réglages illisibles : {e.Message}");
        }
    }

    public static void Save()
    {
        var json = new JsonObject { ["largeur"] = Width, ["hauteur"] = Height, ["ombres"] = Shadows, ["qualite"] = Quality, ["rendu"] = RenderPercent, ["auto"] = Auto, ["interface"] = UiScale };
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
