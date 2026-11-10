using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Game.Models;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Modèles 3D du catalogue : découpe des gouvernes et chargement des postes.
/// Ces tests attrapent les régressions silencieuses du type « coque remplacée,
/// gouvernes à zéro triangle » ou « poste introuvable ».
/// </summary>
public class ModelTests
{
    private static Vessel? FromCraft(string id) =>
        Apoapsis.Core.Craft.Catalog().FirstOrDefault(c => c.Id == id) is { } entry
            ? Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded())
            : null;

    [Fact]
    public void Every_Hidden_Control_Surface_Gets_Triangles_From_Its_Host()
    {
        if (ModelLibrary.PathOf("navette/atlantis_clean.glb") is null)
            return; // données 3D absentes (dépôt de test minimal)

        var hosts = 0;
        foreach (var entry in Apoapsis.Core.Craft.Catalog())
        {
            if (Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded()) is not { } vessel)
                continue;
            foreach (var group in vessel.Parts
                         .Where(p => p.ModelCut is not null && p.Hidden)
                         .GroupBy(p => p.ModelCut!.Value.Host))
            {
                var host = vessel.Parts.FirstOrDefault(p => p.Id == group.Key);
                if (host is null || ModelLibrary.ForPart(host) is null)
                    continue;
                var split = ModelCuts.Split(host, group.ToList());
                Assert.NotNull(split);
                Assert.Equal(group.Count(), split!.Value.Pieces.Length);
                foreach (var piece in split.Value.Pieces)
                    Assert.True(piece.Model.Indices.Count > 0,
                        $"{entry.Id} : une gouverne de {host.Id} n'a aucun triangle (boîte de coupe périmée ?)");
                hosts++;
            }
        }
        Assert.True(hosts > 0, "aucune gouverne découpée dans tout le catalogue");
    }

    [Theory]
    [InlineData("csm_essai")]
    [InlineData("navette")]
    [InlineData("mercury")]
    [InlineData("gemini_titan")]
    public void Cockpit_Interior_Loads_Its_Modeled_Deck(string craftId)
    {
        var vessel = FromCraft(craftId);
        if (vessel is null)
            return;
        var part = vessel.Parts.FirstOrDefault(p => p.Module<CockpitModule>()?.Interior is { Length: > 0 });
        if (part is null)
            return;
        var config = part.Module<CockpitModule>()!;
        if (ModelLibrary.PathOf(config.Interior + ".glb") is null)
            return; // modèle absent (CI sans données)

        var cockpit = new CockpitInterior(part, config);
        Assert.True(cockpit.ModeledDeck,
            $"{craftId} : l'intérieur modélisé {config.Interior}.glb n'a pas été utilisé");
        Assert.True(cockpit.HasModeledInstruments || cockpit.HasCanvas,
            $"{craftId} : le poste n'a ni instruments modélisés ni planche dessinée");
    }
}
