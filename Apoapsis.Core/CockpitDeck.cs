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
/// Forme dessinée sur le fond de planche (rectangle plein, trait ou creux), en u/v.
/// </summary>
/// <param name="Kind">"plate" (plaque), "line" (trait), "hole" (creux sombre).</param>
/// <param name="Color">Nuance : "panel", "dark", "red", "white", "black".</param>
public sealed record CockpitShape(string Kind, double U, double V, double Width, double Height,
    double Rotation = 0.0, string Color = "panel");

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

    /// <summary>Formes du fond (contours, plaques, traits) dessinées sous les contrôles.</summary>
    public IReadOnlyList<CockpitShape> Shapes { get; init; } = [];

    /// <summary>Demi-largeur de la section centrale : les flancs se replient au-delà (m).</summary>
    public double Fold { get; init; } = 0.32;

    /// <summary>Angle de repli des flancs, en degrés.</summary>
    public double FoldAngle { get; init; } = 25.0;

    /// <summary>Fond de planche (plaque métallique) : masque le panneau d'origine du modèle.
    /// Une planche dessinée à la main n'en a pas besoin : ses propres formes suffisent.</summary>
    public bool Backing { get; init; }

    /// <summary>Largeur du fond (m, 0 = celle du panneau du poste).</summary>
    public double BackingWidth { get; init; }

    /// <summary>Hauteur du fond (m, 0 = 0,80 m).</summary>
    public double BackingHeight { get; init; }

    /// <summary>Planche embarquée portant cet identifiant, ou null si absente.</summary>
    /// <summary>Copie de la planche avec une nouvelle liste de contrôles.</summary>
    public CockpitDeck WithControls(IEnumerable<CockpitControl> controls) =>
        new()
        {
            Id = Id, Version = Version, Controls = controls.ToList(), Shapes = Shapes,
            Fold = Fold, FoldAngle = FoldAngle, Backing = Backing,
            BackingWidth = BackingWidth, BackingHeight = BackingHeight,
        };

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
            if (Shapes.Count > 0)
            {
                writer.WriteStartArray("shapes");
                foreach (var shape in Shapes)
                {
                    writer.WriteStartObject();
                    writer.WriteString("kind", shape.Kind);
                    writer.WriteNumber("u", Math.Round(shape.U, 4));
                    writer.WriteNumber("v", Math.Round(shape.V, 4));
                    writer.WriteNumber("w", Math.Round(shape.Width, 4));
                    writer.WriteNumber("h", Math.Round(shape.Height, 4));
                    if (shape.Rotation != 0.0)
                        writer.WriteNumber("rot", Math.Round(shape.Rotation, 1));
                    if (shape.Color != "panel")
                        writer.WriteString("color", shape.Color);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            if (Math.Abs(Fold - 0.32) > 1e-9)
                writer.WriteNumber("fold", Math.Round(Fold, 4));
            if (Math.Abs(FoldAngle - 25.0) > 1e-9)
                writer.WriteNumber("fold_angle", Math.Round(FoldAngle, 2));
            if (Backing)
                writer.WriteBoolean("backing", true);
            if (BackingWidth > 0.0)
                writer.WriteNumber("backing_w", Math.Round(BackingWidth, 3));
            if (BackingHeight > 0.0)
                writer.WriteNumber("backing_h", Math.Round(BackingHeight, 3));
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

    /// <summary>Planche d'une pièce du joueur (éditeur de pièces) : identifiant perso/….</summary>
    public static bool IsPlayerDeck(string id) => id.StartsWith("perso/", StringComparison.Ordinal);

    /// <summary>Planches du jeu (copies compilées) : points de départ en lecture seule pour le joueur.</summary>
    public static List<CockpitDeck> AllEmbedded()
    {
        var list = new List<CockpitDeck>();
        var asm = typeof(CockpitDeck).Assembly;
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.Contains(".cockpit.", StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal))
                continue;
            using var stream = asm.GetManifestResourceStream(name);
            if (stream is null)
                continue;
            using var reader = new StreamReader(stream);
            if (Parse(reader.ReadToEnd()) is { } deck && !IsPlayerDeck(deck.Id))
                list.Add(deck);
        }
        return [.. list.OrderBy(d => d.Id, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Postes aménagés reçus avec une pièce perso qu'on n'a pas (plan, sauvegarde, vaisseau d'un
    /// autre joueur) : gardés en mémoire, jamais écrits dans le dossier du joueur.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> s_received = new();

    /// <summary>Retient un poste reçu (identifiant perso/…) ; false si ce n'est pas une planche du joueur.</summary>
    public static bool Receive(string json)
    {
        if (Parse(json) is not { } deck || !IsPlayerDeck(deck.Id))
            return false;
        s_received[deck.Id] = json;
        return true;
    }

    /// <summary>Texte d'un poste du joueur : son fichier, sinon le poste reçu ; null sinon.</summary>
    public static string? PlayerDeckJson(string id)
    {
        if (!IsPlayerDeck(id))
            return null;
        if (FindSourceFile(id) is { } file)
        {
            try
            {
                return File.ReadAllText(file);
            }
            catch (IOException)
            {
            }
        }
        return s_received.GetValueOrDefault(id);
    }

    /// <summary>Oublie les postes reçus (tests).</summary>
    public static void ForgetReceived() => s_received.Clear();

    public static CockpitDeck? LoadEmbedded(string id)
    {
        if (IsPlayerDeck(id) && s_received.TryGetValue(id, out var received))
            return Parse(received);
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
    /// <summary>
    /// Dossiers où chercher les planches, dans l'ordre : à côté de l'exécutable en remontant
    /// (bin → dépôt), puis le paquet de données partagé, puis le répertoire courant.
    /// Le chemin du lancement n'a donc plus d'importance.
    /// </summary>
    public static IEnumerable<string> SourceDirectories()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            yield return Path.Combine(dir.FullName, "Apoapsis.Core", "Data", "cockpit");
            yield return Path.Combine(dir.FullName, "data", "cockpit");
        }
        yield return Path.Combine(DataPaths.Shared, "cockpit");
        yield return Path.Combine(Directory.GetCurrentDirectory(), "Apoapsis.Core", "Data", "cockpit");
    }

    /// <summary>Premier dossier de planches qui existe (dépôt, données partagées).</summary>
    public static string? SourceDirectory() => SourceDirectories().FirstOrDefault(Directory.Exists);

    public static string? FindSourceFile(string id, string? directory = null)
    {
        if (directory is not null)
            return FindIn(id, directory);
        // Planches des pièces du joueur (perso/…) : seulement dans son dossier, et ce dossier
        // ne sert jamais pour une planche du jeu (Mercury, Gemini, Apollo, orbiteur…).
        if (IsPlayerDeck(id))
            return FindIn(id, PartDesign.DeckFolder);
        foreach (var candidate in SourceDirectories())
            if (FindIn(id, candidate) is { } found)
                return found;
        return null;
    }

    private static string? FindIn(string id, string directory)
    {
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

            var shapes = new List<CockpitShape>();
            if (root.TryGetProperty("shapes", out var shapesElement) && shapesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in shapesElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !TryDouble(item, "u", out var su) || !TryDouble(item, "v", out var sv)
                        || !TryDouble(item, "w", out var sw) || !TryDouble(item, "h", out var sh))
                        continue;
                    shapes.Add(new CockpitShape(Text(item, "kind", "plate"), su, sv, sw, sh,
                        TryDouble(item, "rot", out var srot) ? srot : 0.0, Text(item, "color", "panel")));
                }
            }

            var version = root.TryGetProperty("version", out var versionElement)
                && versionElement.TryGetDouble(out var versionValue) ? (int)versionValue : 1;
            return new CockpitDeck
            {
                Id = id, Version = version, Controls = controls, Shapes = shapes,
                Fold = TryDouble(root, "fold", out var fold) ? fold : 0.32,
                FoldAngle = TryDouble(root, "fold_angle", out var foldAngle) ? foldAngle : 25.0,
                Backing = root.TryGetProperty("backing", out var backingElement)
                    && backingElement.ValueKind == JsonValueKind.True,
                BackingWidth = TryDouble(root, "backing_w", out var backingW) ? backingW : 0.0,
                BackingHeight = TryDouble(root, "backing_h", out var backingH) ? backingH : 0.0,
            };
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
