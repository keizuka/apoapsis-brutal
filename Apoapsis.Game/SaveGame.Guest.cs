using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Multijoueur, côté invité : F5 garde nos propres vaisseaux dans une sauvegarde par hôte
/// (le temps et le reste du monde appartiennent à l'hôte). En rejoignant ce même hôte,
/// ceux qu'il n'a pas gardés nous reviennent.
/// </summary>
public sealed partial class Game
{
    public static string GuestSavePath(string hostAddress) =>
        Path.Combine(SaveDir, "invite-" + string.Concat(hostAddress.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_')) + ".json");

    /// <summary>Nos vaisseaux (actif s'il est à nous, et les autres non débris).</summary>
    public IEnumerable<Vessel> OwnVessels() =>
        (IsPassenger ? [] : new[] { Vessel }).Concat(Others.Where(o => !o.IsDebris && o.Owner is null));

    public bool SaveGuest(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = new JsonObject
            {
                ["version"] = 1,
                ["ut"] = System.Ut,
                ["vessels"] = new JsonArray([.. OwnVessels().Select(v => (JsonNode)VesselSnapshot.ToJson(v))]),
            };
            File.WriteAllText(path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            Log($"Vaisseaux sauvegardés ({OwnVessels().Count()}) pour cet hôte");
            return true;
        }
        catch (Exception ex)
        {
            Log($"Sauvegarde impossible : {ex.Message}");
            return false;
        }
    }

    /// <summary>Vaisseaux de la sauvegarde invité absents de la partie (ni chez nous, ni chez l'hôte).</summary>
    public List<JsonObject> GuestVessels(string path)
    {
        try
        {
            if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o)
                return [];
            var known = Others.Concat(Remote).Append(Vessel).Select(v => v.Id).ToHashSet();
            return [.. (o["vessels"]?.AsArray() ?? []).OfType<JsonObject>().Where(v => !known.Contains((string?)v["id"] ?? ""))];
        }
        catch (Exception)
        {
            return [];
        }
    }
}
