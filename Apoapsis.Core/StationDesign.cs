using System.Text.Json;
using System.Text.Json.Nodes;

namespace Apoapsis.Core;

/// <summary>
/// Gare dessinée par le joueur : quai (longueur, largeur), abri, bâtiment, stockage et couleur.
/// Enregistrée comme une pièce perso (<c>perso_gare_…</c>, catégorie « Mes pièces ») dont le
/// modèle est construit d'après ses <see cref="Part.Options"/> ; posée à la souris ou au VAB.
/// </summary>
public sealed class StationDesign
{
    public const string Role = "gare";

    public static readonly string[] Shelters = ["Aucun", "Auvent", "Halle"];
    public static readonly string[] Buildings = ["Aucun", "Guichet", "Bâtiment voyageurs"];
    public static readonly (string Id, string Name)[] Storages =
        [("", "Aucun"), ("brut", "Minerai (brut)"), ("materiaux", "Matériaux"), ("ergols", "Ergols")];

    public const double MinLength = 8.0, MaxLength = 60.0, MinWidth = 3.0, MaxWidth = 10.0;

    public string Id = "";
    public string Name = "Ma gare";
    public double Length = 16.0;
    public double Width = 5.0;
    public int Shelter = 1;
    public int Building = 1;
    /// <summary>Quais (1 à 4) : autant de trains à la fois en gare.</summary>
    public int Platforms = 1;
    public string Storage = "";
    /// <summary>Capacité du stockage (t).</summary>
    public double Capacity = 20.0;
    public float R = 0.62f, G = 0.6f, B = 0.56f;

    public void Clamp()
    {
        Length = Math.Clamp(Length, MinLength, MaxLength);
        Width = Math.Clamp(Width, MinWidth, MaxWidth);
        Shelter = Math.Clamp(Shelter, 0, Shelters.Length - 1);
        Building = Math.Clamp(Building, 0, Buildings.Length - 1);
        Platforms = Math.Clamp(Platforms, 1, 4);
        if (!Storages.Any(s => s.Id == Storage))
            Storage = "";
        Capacity = Math.Clamp(Capacity, 5.0, 100.0);
    }

    /// <summary>Masse à vide (kg) : dalle, abri, bâtiment, cuves ou silos.</summary>
    public double DryMass
    {
        get
        {
            var mass = Length * Width * 60.0;
            mass += Shelter switch { 1 => Length * 40.0, 2 => Length * Width * 30.0, _ => 0.0 };
            mass += Building switch { 1 => 1500.0, 2 => 6000.0, _ => 0.0 };
            mass += (Platforms - 1) * Length * 40.0; // voies à quai supplémentaires
            if (Storage.Length > 0)
                mass += Capacity * 60.0;
            return Math.Round(mass);
        }
    }

    /// <summary>Pièce : boîte de la dalle (longueur X, épaisseur 1 m, largeur Z), réglages du modèle en options.</summary>
    public JsonObject ToJson()
    {
        Clamp();
        var modules = new JsonArray { new JsonObject { ["type"] = "rail_station" } };
        if (Storage == "ergols")
            modules.Add(new JsonObject { ["type"] = "tank", ["propellant"] = Capacity * 1000.0 });
        else if (Storage.Length > 0)
            modules.Add(new JsonObject { ["type"] = "storage", ["resource"] = Storage, ["capacity"] = Capacity * 1000.0 });
        return new JsonObject
        {
            ["id"] = Id,
            ["name"] = Name,
            ["category"] = PartDesign.Category,
            ["pattern"] = "gare",
            ["description"] = $"Gare dessinée dans l'éditeur de gares : quai de {Length:0} m, abri {Shelters[Shelter].ToLowerInvariant()}, "
                              + $"bâtiment {Buildings[Building].ToLowerInvariant()}"
                              + (Storage.Length > 0 ? $", stockage {Storages.First(s => s.Id == Storage).Name.ToLowerInvariant()} {Capacity:0} t." : "."),
            ["custom"] = true,
            ["mass"] = DryMass,
            ["shape"] = "box",
            ["size"] = new JsonArray(Length, 1.0, Width),
            ["color"] = new JsonArray(Math.Round(R, 3), Math.Round(G, 3), Math.Round(B, 3)),
            ["crash_tolerance"] = 20,
            ["options"] = new JsonObject
            {
                ["abri"] = Shelter,
                ["batiment"] = Building,
                ["stockage"] = Storage switch { "brut" => 1, "materiaux" => 2, "ergols" => 3, _ => 0 },
                ["capacite"] = Capacity,
                ["quais"] = Platforms,
            },
            ["modules"] = modules,
            ["editor"] = new JsonObject
            {
                ["role"] = Role, ["length"] = Length, ["width"] = Width, ["shelter"] = Shelter,
                ["building"] = Building, ["storage"] = Storage, ["capacity"] = Capacity, ["platforms"] = Platforms,
            },
        };
    }

    public string ToJsonText() => ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    public static StationDesign? FromJson(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o || o["editor"] is not JsonObject e || (string?)e["role"] != Role)
                return null;
            static double D(JsonNode? n, double fallback) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;
            var d = new StationDesign
            {
                Id = (string?)o["id"] ?? "",
                Name = (string?)o["name"] ?? "Gare",
                Length = D(e["length"], 16.0),
                Width = D(e["width"], 5.0),
                Shelter = (int)D(e["shelter"], 1),
                Building = (int)D(e["building"], 1),
                Storage = (string?)e["storage"] ?? "",
                Capacity = D(e["capacity"], 20.0),
                Platforms = (int)D(e["platforms"], 1),
            };
            if (o["color"] is JsonArray c && c.Count >= 3)
                (d.R, d.G, d.B) = ((float)D(c[0], 0.6), (float)D(c[1], 0.6), (float)D(c[2], 0.56));
            d.Clamp();
            return d;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public StationDesign Copy() => (StationDesign)MemberwiseClone();

    /// <summary>Gares dessinées par le joueur (dossier des pièces perso), triées par nom.</summary>
    public static List<StationDesign> LoadAll()
    {
        var list = new List<StationDesign>();
        if (!Directory.Exists(PartDesign.Folder))
            return list;
        foreach (var file in Directory.EnumerateFiles(PartDesign.Folder, PartDesign.Prefix + "*.json"))
        {
            try
            {
                if (FromJson(File.ReadAllText(file)) is { } d)
                    list.Add(d);
            }
            catch (IOException)
            {
            }
        }
        return [.. list.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Enregistre la gare (identifiant perso_gare_… créé au besoin) ; renvoie le fichier écrit.</summary>
    public string Save()
    {
        if (Id.Length == 0)
            Id = PartDesign.NewId("gare " + Name, id => File.Exists(PartDesign.PathOf(id)));
        Directory.CreateDirectory(PartDesign.Folder);
        var path = PartDesign.PathOf(Id);
        File.WriteAllText(path, ToJsonText());
        return path;
    }
}
