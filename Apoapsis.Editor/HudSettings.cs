using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Editor;

/// <summary>
/// Réglages rapides de la fenêtre F1 : ce que l'interface montre (HUD de vol, barre du haut, notifications,
/// repères, compteur d'images), mode photo (tout masqué, F1 pour revenir) et champs de vision.
/// Enregistrés dans <c>DataPaths.UserConfig/apoapsis-brutal/hud.json</c>.
/// </summary>
public static class HudSettings
{
    /// <summary>Panneaux du vol : orbite, systèmes, boule de navigation (en cabine : le bandeau compact).</summary>
    public static bool Hud = true;

    /// <summary>Barre du haut (Vol, Carte, Centre, Atelier, Menu…).</summary>
    public static bool TopBar = true;

    /// <summary>Notifications passagères (bas de l'écran).</summary>
    public static bool Toasts = true;

    /// <summary>Repères dessinés sur la scène : cible, noms des gares, marques des colonies, jauges de chaleur.</summary>
    public static bool Marks = true;

    /// <summary>Compteur d'images par seconde dans le coin.</summary>
    public static bool Fps;

    /// <summary>Mode photo : toute l'interface masquée (non enregistré) ; F1 le quitte.</summary>
    public static bool Photo;

    /// <summary>Champ de vision de la caméra extérieure (°, vertical).</summary>
    public static double Fov = 60.0;

    /// <summary>Champ de vision par défaut en cabine (°) ; la molette le change pendant le vol.</summary>
    public static double CockpitFov = 75.0;

    private static string File_ => Path.Combine(DataPaths.UserConfig, "apoapsis-brutal", "hud.json");

    public static void Load()
    {
        try
        {
            if (!File.Exists(File_) || JsonNode.Parse(File.ReadAllText(File_)) is not JsonObject json)
                return;
            bool Flag(string key, bool fallback) =>
                json[key]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? (bool)json[key]! : fallback;
            double Num(string key, double fallback, double min, double max) =>
                json[key]?.GetValueKind() == JsonValueKind.Number ? Math.Clamp((double)json[key]!, min, max) : fallback;
            Hud = Flag("hud", Hud);
            TopBar = Flag("barre", TopBar);
            Toasts = Flag("notifications", Toasts);
            Marks = Flag("reperes", Marks);
            Fps = Flag("images", Fps);
            Fov = Num("champ", Fov, 30.0, 100.0);
            CockpitFov = Num("champ_cabine", CockpitFov, 20.0, 90.0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[interface] réglages illisibles : {e.Message}");
        }
    }

    public static void Save()
    {
        var json = new JsonObject
        {
            ["hud"] = Hud, ["barre"] = TopBar, ["notifications"] = Toasts, ["reperes"] = Marks, ["images"] = Fps,
            ["champ"] = Fov, ["champ_cabine"] = CockpitFov,
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[interface] réglages non enregistrés : {e.Message}");
        }
    }
}
