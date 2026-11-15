namespace Apoapsis.Core;

/// <summary>Nature d'une liaison entre deux modules posés.</summary>
public enum LinkKind { Pipe, Power, Corridor }

/// <summary>
/// Tuyau (ressources) ou ligne électrique (courant) entre deux vaisseaux posés : identifiants
/// des vaisseaux, pièce raccordée de chaque côté (indice), longueur posée.
/// </summary>
public sealed record ColonyLink(LinkKind Kind, string A, int PartA, string B, int PartB, double Length);

/// <summary>
/// Réseaux de colonie : vaisseaux posés reliés par des tuyaux (stocks en commun) ou des
/// lignes (production et batteries en commun). Dans un même vaisseau, tout est relié d'office.
/// </summary>
public static class ColonyNetwork
{
    /// <summary>Portée d'une liaison (m, d'une pièce à l'autre).</summary>
    public const double MaxLength = 60.0;

    /// <summary>Débit d'un tuyau (kg/s) : 3 t/h.</summary>
    public const double PipeRate = 3000.0 / 3600.0;

    /// <summary>Matériaux par mètre posé (kg), en carrière.</summary>
    public static double CostPerMeter(LinkKind kind) => kind switch { LinkKind.Pipe => 15.0, LinkKind.Corridor => 60.0, _ => 5.0 };

    public static string Label(LinkKind kind) => kind switch { LinkKind.Pipe => "tuyau", LinkKind.Corridor => "couloir pressurisé", _ => "ligne électrique" };

    /// <summary>Nom court, avec majuscule (boutons, journal).</summary>
    public static string Title(LinkKind kind) => kind switch { LinkKind.Pipe => "Tuyau", LinkKind.Corridor => "Couloir", _ => "Ligne" };

    /// <summary>Accord : « posé » ou « posée ».</summary>
    public static string Agree(LinkKind kind) => kind == LinkKind.Power ? "e" : "";

    /// <summary>Clé de sauvegarde et d'aperçu : « tuyau », « ligne », « couloir ».</summary>
    public static string Key(LinkKind kind) => kind switch { LinkKind.Pipe => "tuyau", LinkKind.Corridor => "couloir", _ => "ligne" };

    public static LinkKind FromKey(string? key) => key switch { "ligne" => LinkKind.Power, "couloir" => LinkKind.Corridor, _ => LinkKind.Pipe };

    /// <summary>
    /// Groupes de vaisseaux reliés par des liaisons de cette nature (chaque vaisseau seul
    /// forme son propre groupe), dans l'ordre de <paramref name="vessels"/>.
    /// </summary>
    public static List<List<Vessel>> Groups(IReadOnlyList<Vessel> vessels, IEnumerable<ColonyLink> links, LinkKind kind)
    {
        var index = new Dictionary<string, int>();
        for (var i = 0; i < vessels.Count; i++)
            index.TryAdd(vessels[i].Id, i);
        var parent = Enumerable.Range(0, vessels.Count).ToArray();
        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        foreach (var link in links)
            if (link.Kind == kind && index.TryGetValue(link.A, out var a) && index.TryGetValue(link.B, out var b))
                parent[Find(a)] = Find(b);

        var groups = new Dictionary<int, List<Vessel>>();
        var order = new List<List<Vessel>>();
        for (var i = 0; i < vessels.Count; i++)
        {
            var root = Find(i);
            if (!groups.TryGetValue(root, out var group))
            {
                groups[root] = group = [];
                order.Add(group);
            }
            group.Add(vessels[i]);
        }
        return order;
    }
}
