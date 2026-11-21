using System.Text;
using System.Text.Json;

namespace Apoapsis.Core;

/// <summary>Une pièce dans un plan de vaisseau (format 2 du jeu Godot).</summary>
public sealed class CraftPart
{
    public string PartId = "";
    public DVec3 Pos;
    public DQuat Rot = DQuat.Identity;
    public int Parent = -1;
    public int Stage = -1;
    public int Sym = -1;
    /// <summary>Copie miroir (reflet par le plan X = 0) de l'autre pièce de son groupe <see cref="Sym"/>.</summary>
    public bool Mirror;
    public double? Fuel;
    public double? Mono;
    /// <summary>Stock de départ d'un conteneur (kg) : matériaux, régolithe pour le brut, eau / oxygène / vivres à parts égales pour une réserve de vie.</summary>
    public double? Stock;
    public bool Active;

    /// <summary>Réglages du clic droit (<see cref="Tweaks"/>) qui diffèrent du défaut.</summary>
    public Dictionary<string, double> Settings = [];
}

/// <summary>
/// Plan de vaisseau (craft/*.json). Format 2 : pièces positionnées et reliées
/// par un arbre. Le format 1 (liste empilée de haut en bas, sans « pos ») est
/// converti à la lecture.
/// </summary>
public sealed class Craft
{
    public string Id = "";
    public string Name = "Vaisseau";
    public string Description = "";
    public string Editor = "";

    /// <summary>Train d'atterrissage sorti au lancement (« gear » : false pour la navette, train rentré).</summary>
    public bool GearDown = true;

    public List<CraftPart> Parts = [];

    /// <summary>Définitions des pièces perso du plan (format des pièces), pour le partager tel quel.</summary>
    public List<System.Text.Json.Nodes.JsonObject> CustomParts = [];

    public static Craft? Parse(string json, string? fallbackId = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object)
                return null;
            var craft = new Craft
            {
                Id = PartCatalog.Str(r, "id", fallbackId ?? ""),
                Name = PartCatalog.Str(r, "name", "Vaisseau"),
                Description = PartCatalog.Str(r, "description", ""),
                Editor = PartCatalog.Str(r, "editor", ""),
                GearDown = PartCatalog.Bool(r, "gear", true),
            };
            if (!r.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                return null;
            if (r.TryGetProperty("custom_parts", out var customs) && customs.ValueKind == JsonValueKind.Array)
                foreach (var c in customs.EnumerateArray())
                    if (System.Text.Json.Nodes.JsonNode.Parse(c.GetRawText()) is System.Text.Json.Nodes.JsonObject def)
                        craft.CustomParts.Add(def);

            foreach (var e in parts.EnumerateArray())
            {
                var cp = new CraftPart { PartId = PartCatalog.Str(e, "part", "") };
                if (e.TryGetProperty("pos", out var pos) && pos.ValueKind == JsonValueKind.Array && pos.GetArrayLength() >= 3)
                    cp.Pos = new DVec3(pos[0].GetDouble(), pos[1].GetDouble(), pos[2].GetDouble());
                else
                    cp.Pos = new DVec3(0.0, double.NaN, 0.0); // format 1 : calculé par Normalize

                if (e.TryGetProperty("rot", out var rot) && rot.ValueKind == JsonValueKind.Array && rot.GetArrayLength() >= 4)
                    cp.Rot = new DQuat(rot[3].GetDouble(), rot[0].GetDouble(), rot[1].GetDouble(), rot[2].GetDouble()).Normalized();

                cp.Parent = (int)PartCatalog.Num(e, "parent", -1);
                cp.Stage = (int)PartCatalog.Num(e, "stage", -1);
                cp.Sym = (int)PartCatalog.Num(e, "sym", -1);
                cp.Mirror = PartCatalog.Bool(e, "mirror", false);
                cp.Active = PartCatalog.Bool(e, "active", false);
                if (e.TryGetProperty("fuel", out var fuel) && fuel.ValueKind == JsonValueKind.Number)
                    cp.Fuel = fuel.GetDouble();
                if (e.TryGetProperty("mono", out var mono) && mono.ValueKind == JsonValueKind.Number)
                    cp.Mono = mono.GetDouble();
                if (e.TryGetProperty("stock", out var stock) && stock.ValueKind == JsonValueKind.Number)
                    cp.Stock = stock.GetDouble();
                if (e.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
                    foreach (var s in settings.EnumerateObject())
                        if (s.Value.ValueKind == JsonValueKind.Number)
                            cp.Settings[s.Name] = s.Value.GetDouble();
                craft.Parts.Add(cp);
            }
            return craft;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Convertit le format 1 (sans positions) en pile de haut en bas.</summary>
    public void Normalize(PartCatalog catalog)
    {
        if (Parts.Count == 0 || !double.IsNaN(Parts[0].Pos.Y))
            return;
        var y = 0.0;
        for (var i = 0; i < Parts.Count; i++)
        {
            var h = catalog.Template(Parts[i].PartId)?.Height ?? 1.0;
            y -= h * 0.5;
            Parts[i].Pos = new DVec3(0.0, y, 0.0);
            y -= h * 0.5;
            Parts[i].Parent = i - 1;
        }
    }

    public string ToJson()
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append($"  \"id\": {JsonSerializer.Serialize(Id)},\n");
        sb.Append($"  \"name\": {JsonSerializer.Serialize(Name)},\n");
        sb.Append($"  \"description\": {JsonSerializer.Serialize(Description)},\n");
        if (Editor.Length > 0)
            sb.Append($"  \"editor\": {JsonSerializer.Serialize(Editor)},\n");
        if (!GearDown)
            sb.Append("  \"gear\": false,\n");
        sb.Append("  \"version\": 2,\n");
        if (CustomParts.Count > 0)
            sb.Append("  \"custom_parts\": " + new System.Text.Json.Nodes.JsonArray([.. CustomParts.Select(c => (System.Text.Json.Nodes.JsonNode)c.DeepClone())]).ToJsonString() + ",\n");
        sb.Append("  \"parts\": [\n");
        for (var i = 0; i < Parts.Count; i++)
        {
            var p = Parts[i];
            sb.Append("    {");
            sb.Append($"\"part\": {JsonSerializer.Serialize(p.PartId)}, ");
            // Nombres en culture invariante : en français, « 0,5 » casserait le JSON.
            sb.Append(FormattableString.Invariant($"\"pos\": [{p.Pos.X:0.###}, {p.Pos.Y:0.###}, {p.Pos.Z:0.###}], "));
            sb.Append(FormattableString.Invariant($"\"rot\": [{p.Rot.X:0.#####}, {p.Rot.Y:0.#####}, {p.Rot.Z:0.#####}, {p.Rot.W:0.#####}], "));
            sb.Append($"\"parent\": {p.Parent}, \"stage\": {p.Stage}, \"sym\": {p.Sym}");
            if (p.Mirror)
                sb.Append(", \"mirror\": true");
            if (p.Fuel is { } f)
                sb.Append(FormattableString.Invariant($", \"fuel\": {f:0.###}"));
            if (p.Mono is { } mo)
                sb.Append(FormattableString.Invariant($", \"mono\": {mo:0.###}"));
            if (p.Stock is { } st)
                sb.Append(FormattableString.Invariant($", \"stock\": {st:0.###}"));
            if (p.Active)
                sb.Append(", \"active\": true");
            if (p.Settings.Count > 0)
                sb.Append(", \"settings\": {" + string.Join(", ", p.Settings.Select(kv =>
                    JsonSerializer.Serialize(kv.Key) + FormattableString.Invariant($": {kv.Value:0.####}"))) + "}");
            sb.Append('}');
            if (i + 1 < Parts.Count)
                sb.Append(',');
            sb.Append('\n');
        }
        sb.Append("  ]\n}\n");
        return sb.ToString();
    }

    public static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name.Trim().ToLowerInvariant())
            sb.Append(char.IsAsciiLetterOrDigit(ch) ? ch : '_');
        var s = sb.ToString().Trim('_');
        return s.Length == 0 ? "vaisseau" : s;
    }

    // — Stockage ---------------------------------------------------------------

    /// <summary>Dossier des plans du joueur ($XDG_DATA_HOME/apoapsis/crafts).</summary>
    public static string UserDir
    {
        get
        {
            return Path.Combine(DataPaths.UserData, "apoapsis", "crafts");
        }
    }

    public void Save()
    {
        if (Id.Length == 0)
            Id = Slug(Name);
        Directory.CreateDirectory(UserDir);
        File.WriteAllText(Path.Combine(UserDir, Id + ".json"), ToJson());
    }

    public static Craft? LoadUser(string id)
    {
        var path = Path.Combine(UserDir, id + ".json");
        return File.Exists(path) ? Parse(File.ReadAllText(path), id) : null;
    }

    /// <summary>Tous les plans : intégrés (assembly) puis ceux du joueur (prioritaires).</summary>
    public static List<(string Id, Craft Craft, string Source)> Catalog()
    {
        var byId = new Dictionary<string, (string Id, Craft Craft, string Source)>(StringComparer.Ordinal);
        var asm = typeof(Craft).Assembly;
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.Contains(".crafts.", StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal))
                continue;
            using var stream = asm.GetManifestResourceStream(name);
            if (stream is null)
                continue;
            using var reader = new StreamReader(stream);
            var baseName = name[..^5];
            var fileId = baseName[(baseName.LastIndexOf('.') + 1)..];
            var craft = Parse(reader.ReadToEnd(), fileId);
            if (craft is null)
                continue;
            if (craft.Id.Length == 0)
                craft.Id = fileId;
            byId[craft.Id] = (craft.Id, craft, "fourni");
        }

        if (Directory.Exists(UserDir))
        {
            foreach (var file in Directory.EnumerateFiles(UserDir, "*.json"))
            {
                var craft = Parse(File.ReadAllText(file), Path.GetFileNameWithoutExtension(file));
                if (craft is null)
                    continue;
                if (craft.Id.Length == 0)
                    craft.Id = Path.GetFileNameWithoutExtension(file);
                byId[craft.Id] = (craft.Id, craft, "joueur");
            }
        }

        return byId.Values.OrderBy(v => v.Source != "fourni").ThenBy(v => v.Craft.Name).ToList();
    }

    public static Craft ParseOrThrow(string json, string? id = null) =>
        Parse(json, id) ?? throw new FormatException("plan de vaisseau invalide");
}
