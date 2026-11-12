using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Gemini 12 (projet gemini_cockpit) : pièces aux vraies cotes, poste et commandes, cible
/// Agena et amarrage nez dans le cône du TDA.
/// </summary>
[Collection("XDG_DATA_HOME")]
public class GeminiTests(ITestOutputHelper output)
{
    private static bool Has(Apoapsis.Game.Game game, string id) => game.Vessel.Parts.Any(p => p.Id == id);

    /// <summary>Pile empilée sans trou ni chevauchement entre pièces voisines (hauteurs réelles).</summary>
    [Fact]
    public void Gemini_Titan_Stack_Is_Contiguous_At_Real_Heights()
    {
        var entry = Craft.Catalog().First(c => c.Id == "gemini_titan");
        var catalog = PartCatalog.LoadEmbedded();
        var parts = entry.Craft.Parts.Where(p => p.PartId != "titan_lr91")
            .Select(p => (Id: p.PartId, Y: p.Pos.Y, H: catalog.Template(p.PartId)!.Height))
            .OrderByDescending(p => p.Y).ToList();
        for (var i = 1; i < parts.Count; i++)
        {
            var gap = parts[i - 1].Y - parts[i - 1].H / 2 - (parts[i].Y + parts[i].H / 2);
            Assert.True(Math.Abs(gap) < 0.002, $"{parts[i - 1].Id} / {parts[i].Id} : écart {gap:0.000} m");
        }
        var top = parts[0].Y + parts[0].H / 2;
        var bottom = parts[^1].Y - parts[^1].H / 2;
        output.WriteLine($"hauteur totale {top - bottom:0.00} m");
        Assert.InRange(top - bottom, 32.5, 33.5);          // GLV 90 ft + vaisseau 18,6 ft (nez d'orbite)
    }

    [Fact]
    public void Gemini12_Cockpit_Switches_Are_Found_And_The_Sequence_Flies()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/gemini12.glb") is null)
            return;
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("gemini_titan"));
        var part = game.Vessel.Parts.First(p => p.Module<CockpitModule>()?.Interior == "capsules/gemini12");
        var c = new CockpitInterior(part, part.Module<CockpitModule>()!);
        Assert.Equal(GeminiSwitchActions.Table, c.SwitchTableId);
        Assert.True(c.ModelSwitches.Count > 200, $"{c.ModelSwitches.Count} commandes");
        foreach (var (name, kind) in new[] { ("CENTER.SEP_SPCFT", "button"), ("ABORT.ABORT_HANDLE", "handle"),
                     ("PEDESTAL.CNTL_PWR_RCS_A", "lever"), ("OVERHEAD.ATT_THRUSTER_1", "lever") })
            Assert.Contains(c.ModelSwitches, s => s.Name == name && s.Kind == kind);

        GeminiSwitchActions.Apply(game, c, "CENTER.SEP_SPCFT", 1);
        Assert.False(Has(game, "titan_s2"));
        GeminiSwitchActions.Apply(game, c, "CENTER.SEP_ADAPT", 1);
        Assert.False(Has(game, "gemini_equipement"));
        GeminiSwitchActions.Apply(game, c, "CENTER.MAN_FIRE_RETRO", 1);
        Assert.True(game.Vessel.Parts.First(p => p.Id == "gemini_retro").Module<EngineModule>()!.Active);
        GeminiSwitchActions.Apply(game, c, "CENTER.JETT_RETRO", 1);
        Assert.False(Has(game, "gemini_retro"));
        GeminiSwitchActions.Apply(game, c, "PEDESTAL.PARA", 1);
        Assert.Equal(ParachuteState.Deployed,
            game.Vessel.Parts.Select(p => p.Module<ParachuteModule>()).First(m => m is not null)!.State);
    }

    /// <summary>Gemini séparé de son lanceur, Agena apparue devant : le pilote automatique de
    /// rendez-vous amarre le nez du Gemini dans le TDA.</summary>
    [Fact]
    public void Gemini_Docks_With_The_Agena_Target()
    {
        var game = new Apoapsis.Game.Game();
        game.System.Ut = 0.0;
        Assert.True(game.Launch("gemini_titan"));
        game.FirePart(game.Vessel.Parts.First(p => p.Id == "titan_decoupleur_gemini"));
        Assert.False(Has(game, "titan_s2"));
        var agena = game.SpawnStation("agena_cible", 600.0)!;
        Assert.Contains(agena.Parts, p => p.Id == "agena_tda");
        Assert.Contains(game.Vessel.Ports, p => p.Part.Id == "gemini_nez");
        Assert.True(game.Autopilot.StartRendezvous(game));
        var t = 0.0;
        while (game.Autopilot.Mode != AutopilotMode.Off && t < 1500.0)
        {
            game.Update(1.0 / 25.0);
            t += 1.0 / 25.0;
        }
        output.WriteLine($"fin {t:0} s : {game.Autopilot.Phase}, pièces {game.Vessel.Parts.Count}");
        Assert.Contains(game.Vessel.Ports, p => p.DockedTo is not null);
        Assert.Contains(game.Vessel.Parts, p => p.Id == "agena_moteur");
    }
}
