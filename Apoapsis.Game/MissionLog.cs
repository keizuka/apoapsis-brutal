using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Carnet de vol : les missions guidées menées au bout (date réelle, titre, récapitulatif), gardées d'une partie à
/// l'autre dans <c>DataPaths.UserConfig/apoapsis-brutal/carnet.json</c> ; le menu les affiche (Archives → Carnet de vol).
/// </summary>
public static class MissionLog
{
    public sealed record Entry(DateTime Date, string Title, string Summary);

    /// <summary>Fichier du carnet (null : celui de l'utilisateur) ; les tests le détournent.</summary>
    public static string? PathOverride { get; set; }

    private static string File_ => PathOverride ?? Path.Combine(DataPaths.UserConfig, "apoapsis-brutal", "carnet.json");

    public static List<Entry> Load()
    {
        try
        {
            if (!File.Exists(File_) || JsonNode.Parse(File.ReadAllText(File_)) is not JsonArray list)
                return [];
            return [.. list.OfType<JsonObject>().Select(o => new Entry(
                DateTime.TryParse((string?)o["date"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.MinValue,
                (string?)o["titre"] ?? "", (string?)o["bilan"] ?? ""))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.WriteLine($"[carnet] illisible : {e.Message}");
            return [];
        }
    }

    public static void Add(string title, string summary)
    {
        var all = Load();
        all.Add(new Entry(DateTime.Now, title, summary));
        var json = new JsonArray([.. all.Select(e => (JsonNode)new JsonObject
        {
            ["date"] = e.Date.ToString("o"), ["titre"] = e.Title, ["bilan"] = e.Summary,
        })]);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[carnet] non enregistré : {e.Message}");
        }
    }
}
