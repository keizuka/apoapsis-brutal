using System.Text.Json;

namespace Apoapsis.Core;

/// <summary>Contrôle d'une planche de poste, placé en u/v sur le fond de planche.</summary>
/// <param name="Kind">Type de contrôle : <c>toggle</c> pour l'instant, boutons et
/// rotatifs viendront avec l'éditeur.</param>
/// <param name="Action">Action liée, en clair (<c>sas</c>, <c>gear</c>, <c>none</c>…) : le
/// jeu la traduit en comportement, le fichier reste indépendant du code.</param>
public sealed record CockpitControl(string Kind, double U, double V, string Action, string Label,
    double Param = 0.0, string Arg = "", double Width = 0.0, double Height = 0.0, double Rotation = 0.0);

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
    /// <summary>Copie de la planche avec une nouvelle liste de contrôles.</summary>
    public CockpitDeck WithControls(IEnumerable<CockpitControl> controls) =>
        new() { Id = Id, Version = Version, Controls = controls.ToList() };

    /// <summary>Écrit la planche dans le format des fichiers embarqués.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("id", Id);
            writer.WriteNumber("version", Version);
            writer.WriteStartArray("controls");
            foreach (var control in Controls)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", control.Kind);
                writer.WriteNumber("u", Math.Round(control.U, 4));
                writer.WriteNumber("v", Math.Round(control.V, 4));
                writer.WriteString("action", control.Action);
                writer.WriteString("label", control.Label);
                if (control.Param != 0.0)
                    writer.WriteNumber("param", Math.Round(control.Param, 3));
                if (control.Arg.Length > 0)
                    writer.WriteString("arg", control.Arg);
                if (control.Width > 0.0)
                    writer.WriteNumber("w", Math.Round(control.Width, 3));
                if (control.Height > 0.0)
                    writer.WriteNumber("h", Math.Round(control.Height, 3));
                if (control.Rotation != 0.0)
                    writer.WriteNumber("rot", Math.Round(control.Rotation, 1));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Enregistre la planche (création des dossiers comprise).</summary>
    public void Save(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, ToJson() + "\n");
    }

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

    /// <summary>
    /// Fichier du dépôt (ou d'un dossier de mods) portant cet identifiant : l'éditeur et
    /// le jeu partagent ainsi la même planche, sans passer par la copie compilée.
    /// </summary>
    public static string? FindSourceFile(string id, string? directory = null)
    {
        directory ??= Path.Combine(Directory.GetCurrentDirectory(), "Apoapsis.Core", "Data", "cockpit");
        if (!Directory.Exists(directory))
            return null;
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                if (Parse(File.ReadAllText(file))?.Id == id)
                    return file;
            }
            catch (IOException)
            {
                // Fichier en cours d'écriture : on l'ignore.
            }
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
                    var param = TryDouble(item, "param", out var pv) ? pv : 0.0;
                    var arg = Text(item, "arg", string.Empty);
                    var width = TryDouble(item, "w", out var wv) ? wv : 0.0;
                    var height = TryDouble(item, "h", out var hv) ? hv : 0.0;
                    var rotation = TryDouble(item, "rot", out var rv) ? rv : 0.0;
                    controls.Add(new CockpitControl(kind, u, v, action, label, param, arg, width, height, rotation));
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
