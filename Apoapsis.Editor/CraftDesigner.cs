using Apoapsis.Core;

namespace Apoapsis.Editor;

/// <summary>
/// Atelier simplifié : le vaisseau est une pile de pièces (pas encore de pièces
/// radiales ni de grappes). On ajoute/retire des pièces, l'étagement et le bilan
/// Δv/TWR sont recalculés à chaque modification, puis on sauvegarde ou on lance.
/// </summary>
public sealed class CraftDesigner
{
    private readonly PartCatalog _catalog;

    public Craft Craft { get; private set; }

    public string Status = "";

    public CraftDesigner(PartCatalog catalog)
    {
        _catalog = catalog;
        var aurore = Craft.Catalog().FirstOrDefault(c => c.Id == "aurore").Craft;
        Craft = aurore is null ? new Craft { Name = "Nouveau vaisseau" } : Clone(aurore);
        Restack();
    }

    private static Craft Clone(Craft c) => Craft.ParseOrThrow(c.ToJson(), c.Id);

    public void Add(string partId)
    {
        Craft.Parts.Add(new CraftPart { PartId = partId, Parent = Craft.Parts.Count - 1 });
        Restack();
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= Craft.Parts.Count)
            return;
        Craft.Parts.RemoveAt(index);
        Restack();
    }

    public void Clear()
    {
        Craft.Parts.Clear();
        Restack();
    }

    public void Load(string id)
    {
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == id).Craft;
        if (entry is null)
        {
            Status = $"Plan introuvable : {id}";
            return;
        }
        Craft = Clone(entry);
        Restack();
        Status = $"Chargé : {entry.Name}";
    }

    public void Save()
    {
        if (Craft.Parts.Count == 0)
        {
            Status = "Rien à sauvegarder : la pile est vide.";
            return;
        }
        Craft.Id = Craft.Slug(Craft.Name);
        Craft.Save();
        Status = $"Sauvegardé : {Path.Combine(Craft.UserDir, Craft.Id + ".json")}";
    }

    /// <summary>Reconstruit la pile de haut en bas et réétage automatiquement.</summary>
    public void Restack()
    {
        var total = 0.0;
        foreach (var p in Craft.Parts)
            total += _catalog.Template(p.PartId)?.Height ?? 1.0;

        var y = total;
        for (var i = 0; i < Craft.Parts.Count; i++)
        {
            var h = _catalog.Template(Craft.Parts[i].PartId)?.Height ?? 1.0;
            y -= h * 0.5;
            Craft.Parts[i].Pos = new DVec3(0.0, y, 0.0);
            Craft.Parts[i].Rot = DQuat.Identity;
            Craft.Parts[i].Parent = i - 1;
            Craft.Parts[i].Stage = -1;
            y -= h * 0.5;
        }

        if (Craft.Parts.Count == 0)
            return;

        var v = Vessel.FromCraft(Craft, _catalog);
        StageStats.AutoStage(v.Parts);
        for (var i = 0; i < Craft.Parts.Count && i < v.Parts.Count; i++)
            Craft.Parts[i].Stage = v.Parts[i].Stage;
    }

    public Vessel Preview() => Vessel.FromCraft(Craft, _catalog);

    public (List<StageInfo> Stages, double DvVac, double DvAsl) Stats()
    {
        var v = Preview();
        return StageStats.Compute(v.Parts);
    }
}
