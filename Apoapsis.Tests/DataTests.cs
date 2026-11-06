using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Validation des données (pièces, crafts, planches) : ce qui est référencé existe,
/// et ce qu'une planche déclare a un sens. Attrape les fichiers fantômes avant le
/// lancement du jeu.
/// </summary>
public class DataTests
{
    /// <summary>Racine du dépôt (contient Apoapsis.Core/Data), trouvée depuis l'exécutable.</summary>
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Apoapsis.Core", "Data")))
                return dir.FullName;
        throw new InvalidOperationException("Dépôt introuvable depuis " + AppContext.BaseDirectory);
    }

    /// <summary>Planches du dépôt, lues une fois.</summary>
    private static readonly Lazy<List<(string Path, CockpitDeck Deck)>> Decks = new(LoadDecks);

    private static List<(string Path, CockpitDeck Deck)> LoadDecks()
    {
        var list = new List<(string, CockpitDeck)>();
        var directory = CockpitDeck.SourceDirectory();
        if (directory is null)
            return list;
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
            if (CockpitDeck.LoadFromFile(file) is { } deck)
                list.Add((file, deck));
        return list;
    }

    [Fact]
    public void Every_Model_File_Referenced_Exists()
    {
        var root = RepoRoot();
        var catalog = PartCatalog.LoadEmbedded();
        Assert.NotEmpty(catalog.All);

        var missing = catalog.All
            .Where(part => part.ModelFile.Length > 0)
            .Where(part => !File.Exists(Path.Combine(root, "data", "models", part.ModelFile)))
            .Select(part => $"{part.Id} → {part.ModelFile}")
            .ToList();

        Assert.True(missing.Count == 0, "Modèles introuvables :\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Every_Craft_Part_Exists_In_The_Catalog()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var unknown = new List<string>();
        foreach (var entry in Craft.Catalog())
        {
            if (entry.Craft is null)
                continue;
            foreach (var part in entry.Craft.Parts)
                if (catalog.Template(part.PartId) is null)
                    unknown.Add($"{entry.Id} → {part.PartId}");
        }

        Assert.True(unknown.Count == 0, "Pièces inconnues :\n" + string.Join("\n", unknown));
    }

    [Fact]
    public void Every_Cockpit_Part_Declares_A_Real_Deck()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var known = Decks.Value.Select(d => d.Deck.Id).ToHashSet();
        var broken = new List<string>();
        foreach (var part in catalog.All)
        {
            if (part.Module<CockpitModule>() is not { Deck.Length: > 0 } module)
                continue;
            var id = module.Deck.Split(';')[0].Trim();
            if (!known.Contains(id) && CockpitDeck.LoadEmbedded(id) is null)
                broken.Add($"{part.Id} → {id}");
        }

        Assert.True(broken.Count == 0, "Planches introuvables :\n" + string.Join("\n", broken));
    }

    [Fact]
    public void Every_Deck_Action_Is_Known_And_Shapes_Are_Sane()
    {
        Assert.NotEmpty(Decks.Value);
        var problems = new List<string>();
        foreach (var (_, deck) in Decks.Value)
        {
            foreach (var control in deck.Controls)
            {
                if (!CockpitActionCatalog.IsKnown(control.Action))
                    problems.Add($"{deck.Id} : action inconnue « {control.Action} » ({control.Label})");
                if (Math.Abs(control.U) > 0.75 || Math.Abs(control.V) > 0.45)
                    problems.Add($"{deck.Id} : contrôle hors planche ({control.Label} en {control.U:0.00}, {control.V:0.00})");
            }
            foreach (var shape in deck.Shapes)
            {
                if (shape.Width <= 0.0 || shape.Height <= 0.0)
                    problems.Add($"{deck.Id} : forme de taille nulle");
                if (Math.Abs(shape.U) > 0.75 || Math.Abs(shape.V) > 0.45)
                    problems.Add($"{deck.Id} : forme hors planche ({shape.U:0.00}, {shape.V:0.00})");
            }
        }

        Assert.True(problems.Count == 0, "Planches incohérentes :\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Every_Deck_Id_Is_Unique()
    {
        var seen = new Dictionary<string, string>();
        var duplicates = new List<string>();
        foreach (var (path, deck) in Decks.Value)
        {
            if (seen.TryGetValue(deck.Id, out var first))
                duplicates.Add($"{deck.Id} : {Path.GetFileName(first)} et {Path.GetFileName(path)}");
            else
                seen[deck.Id] = path;
        }

        Assert.True(duplicates.Count == 0, "Planches en double :\n" + string.Join("\n", duplicates));
    }
}
