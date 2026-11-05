using System.Text.Json;

namespace Apoapsis.Core;

/// <summary>Contrôle d'une planche de poste, placé en u/v sur le fond de planche.</summary>
/// <param name="Kind">Type de contrôle : <c>toggle</c> pour l'instant, boutons et
/// rotatifs viendront avec l'éditeur.</param>
/// <param name="Action">Action liée, en clair (<c>sas</c>, <c>gear</c>, <c>none</c>…) : le
/// jeu la traduit en comportement, le fichier reste indépendant du code.</param>
public sealed record CockpitControl(string Kind, double U, double V, string Action, string Label);

/// <summary>
/// Planche de poste décrite par données (<c>Data/cockpit/*.json</c> embarqués dans
/// l'assembly) : positions des contrôles, libellés et actions. Les fichiers sont
/// la source de vérité ; l'éditeur de poste écrira dans ce même format.
/// </summary>
public sealed class CockpitDeck
{
    public required string Id { get; init; }
    public required int Version { get; init; }
    public required IReadOnlyList<CockpitControl> Controls { get; init; }

    /// <summary>Planche embarquée portant cet identifiant, ou null si absente.</summary>
    public static CockpitDeck? LoadEmbedded(string id)
    {
        var asm = typeof(CockpitDeck).Assembly;
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.Contains(".cockpit.", StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal))
                continue;
            using var stream = asm.GetManifestResourceStream(name);
            if (stream is null)
                continue;
            using var reader = new StreamReader(stream);
            if (Parse(reader.ReadToEnd()) is { } deck && deck.Id == id)
                return deck;
        }
        return null;
    }

    /// <summary>Planche depuis un répertoire (tests, outils, mods).</summary>
    public static CockpitDeck? LoadFromFile(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Lit une planche ; null si le JSON est invalide ou sans identifiant.</summary>
    public static CockpitDeck? Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var idElement)
                || idElement.GetString() is not { Length: > 0 } id)
                return null;

            var controls = new List<CockpitControl>();
            if (root.TryGetProperty("controls", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !TryDouble(item, "u", out var u)
                        || !TryDouble(item, "v", out var v))
                        continue;
                    var kind = Text(item, "kind", "toggle");
                    var action = Text(item, "action", "none");
                    var label = Text(item, "label", string.Empty);
                    controls.Add(new CockpitControl(kind, u, v, action, label));
                }
            }

            var version = root.TryGetProperty("version", out var versionElement)
                && versionElement.TryGetDouble(out var versionValue) ? (int)versionValue : 1;
            return new CockpitDeck { Id = id, Version = version, Controls = controls };
        }
    }

    private static bool TryDouble(JsonElement item, string key, out double value)
    {
        value = 0.0;
        return item.TryGetProperty(key, out var element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetDouble(out value)
            && double.IsFinite(value);
    }

    private static string Text(JsonElement item, string key, string fallback) =>
        item.TryGetProperty(key, out var element) && element.GetString() is { } text ? text : fallback;
}
