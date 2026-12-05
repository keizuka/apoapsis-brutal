using Apoapsis.Core;
using Apoapsis.Game.Models;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Saturn V : pile jointive (pas de jour entre les étages), étagement dans l'ordre réel
/// (S-IC, S-II, interétage, tour, S-IVB, CSM, LM) et transposition-amarrage-extraction du
/// LM logé dans le SLA.
/// </summary>
public class SaturnVTests(ITestOutputHelper output)
{
    /// <summary>Plan fourni avec le jeu (une copie sauvegardée par le joueur porterait le même identifiant).</summary>
    private static Craft BuiltIn()
    {
        var asm = typeof(Craft).Assembly;
        var name = asm.GetManifestResourceNames().Single(n => n.EndsWith(".crafts.saturn_v.json", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
        return Craft.Parse(reader.ReadToEnd(), "saturn_v")!;
    }

    /// <summary>
    /// Moteurs texturés posés sur les étages : un par tuyère, et, quand leur fichier est là, ils
    /// remplacent ceux du modèle devPilot (dans l'axe du S-IC, le bas du modèle est la sortie du
    /// F-1 central, 0,4 m au-dessus de celle du F-1 devPilot).
    /// </summary>
    [Fact]
    public void Textured_Engines_Replace_Stage_Engines()
    {
        var catalog = PartCatalog.LoadEmbedded();
        foreach (var (id, file, count) in new[] { ("saturn_s1c", "moteurs/f1.glb", 5), ("saturn_s2", "moteurs/j2.glb", 5),
                     ("saturn_s4b", "moteurs/j2.glb", 1) })
        {
            var part = catalog.Templates[id];
            var attachment = Assert.Single(part.ModelAttachments);
            Assert.Equal(file, attachment.File);
            Assert.Equal(count, attachment.At.Count);
            Assert.Equal(count, attachment.Replaces.Length);
            Assert.Equal(count, part.Nozzles.Count);
        }
        if (ModelLibrary.PathOf("apollo_new/saturn_v.glb") is null || ModelLibrary.PathOf("moteurs/f1.glb") is null)
            return; // données 3D absentes (dépôt de test minimal)
        var part1 = catalog.Templates["saturn_s1c"];
        var s1c = ModelLibrary.ForPart(part1)!;
        var bottom = s1c.Indices.Select(n => s1c.Positions[n])
            .Where(q => q.X * q.X + q.Z * q.Z < 2.0 * 2.0).Min(q => q.Y);
        var exit = part1.Nozzles[0].Exit.Y;
        output.WriteLine($"S-IC : bas du modèle dans l'axe {bottom:0.000}, sortie du F-1 {exit:0.000}");
        Assert.InRange(bottom, exit - 0.05, exit + 0.05);
    }

    private static Apoapsis.Game.Game InOrbit()
    {
        var game = new Apoapsis.Game.Game();
        game.LaunchBody = game.System.GetBody("earth");
        game.LaunchHeight = 200e3;
        Assert.True(game.Launch(BuiltIn()));
        return game;
    }

    private static void Run(Apoapsis.Game.Game game, double seconds)
    {
        for (var t = 0.0; t < seconds; t += 0.02)
            game.Update(0.02);
    }

    private static DVec3 World(Vessel v, string id) =>
        v.Position + v.Attitude.Rotate(v.Parts.First(p => p.Id == id).Position - v.CenterOfMassLocal);

    [Fact]
    public void Stages_Touch_Each_Other()
    {
        var v = Vessel.FromCraft(BuiltIn(), PartCatalog.LoadEmbedded())!;
        string[] stack = ["apollo_sm", "apollo_sla", "saturn_s4b", "saturn_s2", "saturn_interetage", "saturn_s1c"];
        for (var i = 0; i + 1 < stack.Length; i++)
        {
            var upper = v.Parts.First(p => p.Id == stack[i]);
            var lower = v.Parts.First(p => p.Id == stack[i + 1]);
            var gap = upper.Position.Y - upper.Height * 0.5 - (lower.Position.Y + lower.Height * 0.5);
            Assert.True(Math.Abs(gap) < 1e-3, $"{stack[i]} / {stack[i + 1]} : jour de {gap:0.000} m");
        }

        // Les modèles découpés par nœuds remplissent leur pièce sur toute la hauteur.
        if (ModelLibrary.PathOf("apollo_new/saturn_v.glb") is null)
            return; // données 3D absentes (dépôt de test minimal)
        foreach (var id in stack.Skip(2))
        {
            var part = v.Parts.First(p => p.Id == id);
            var model = ModelLibrary.ForPart(part)!;
            var ys = model.Indices.Select(n => model.Positions[n].Y).ToList();
            var skinTop = id == "saturn_s1c" ? 21.0 : part.Height * 0.5;
            output.WriteLine($"{id} : modèle {ys.Min():0.000} .. {ys.Max():0.000}, pièce ±{part.Height * 0.5:0.000}");
            Assert.InRange(ys.Max(), skinTop - 0.05, skinTop + 0.05);
        }
    }

    [Fact]
    public void Staging_Drops_Each_Piece_In_Order_Without_Breaking_The_Stack()
    {
        var game = InOrbit();
        var v = game.Vessel;
        Assert.InRange(v.Mass, 2.9e6, 3.1e6);
        // Le LM est à l'abri dans le SLA (ses pieds, invisibles, débordent de l'axe à 3,9 m).
        Assert.All(v.Parts.Where(p => p.Id.StartsWith("apollo_lm", StringComparison.Ordinal) && p.Id != "apollo_lm_pied"),
            p => Assert.True(p.Shielded, p.Id));

        var cm = World(v, "apollo_cm");
        string[][] dropped =
        [
            ["saturn_s1c"],
            ["saturn_interetage"],
            ["apollo_les"],
            ["saturn_s2"],
        ];
        foreach (var ids in dropped)
        {
            game.Stage();
            foreach (var id in ids)
                Assert.DoesNotContain(v.Parts, p => p.Id == id);
            // Ce qui reste ne bouge pas d'un pouce à la séparation.
            Assert.True((World(v, "apollo_cm") - cm).Length() < 0.01, $"le CM a sauté en larguant {ids[0]}");
            Run(game, 3.0);
            cm = World(v, "apollo_cm");
        }
        Assert.Contains(v.ActiveEngines, e => e.Part.Id == "saturn_s4b");
        Assert.Contains(v.Parts, p => p.Id == "apollo_sla");

        // Séparation du CSM : le SLA s'ouvre et reste sur le S-IVB avec le LM, à l'air libre.
        game.Stage();
        Assert.Equal(["apollo_cm", "apollo_separation", "apollo_sm"], v.Parts.Select(p => p.Id).Order().ToArray());
        var stack = game.Debris.Single(d => d.Parts.Any(p => p.Id == "apollo_sla"));
        Assert.True(stack.Parts.First(p => p.Id == "apollo_sla").Module<DecouplerModule>()!.Fired);
        Assert.Contains(stack.Parts, p => p.Id == "saturn_s4b");
        Assert.Contains(stack.Parts, p => p.Id == "apollo_lm_remontee");
        Assert.All(stack.Parts, p => Assert.False(p.Shielded));
        Run(game, 5.0);
        Assert.Equal(3, v.Parts.Count);
        Assert.Equal(11, stack.Parts.Count); // SLA, S-IVB et les 9 pièces du LM
        output.WriteLine($"CSM à {(stack.Position - v.Position).Length():0.0} m du S-IVB après 5 s");
    }

    [Fact]
    public void Csm_Docks_To_The_Lm_And_Pulls_It_Out_Of_The_Sla()
    {
        var game = InOrbit();
        var v = game.Vessel;
        for (var i = 0; i < 4; i++)
        {
            game.Stage();
            Run(game, 2.0);
        }
        game.Stage(); // CSM libéré
        Run(game, 2.0);
        var stack = game.Debris.Single(d => d.Parts.Any(p => p.Id == "apollo_sla"));

        // Transposition et amarrage : sonde du CM sur la drogue du LM.
        var probe = v.Parts.First(p => p.Id == "apollo_cm").Module<DockingPortModule>()!;
        var drogue = stack.Parts.First(p => p.Id == "apollo_drogue").Module<DockingPortModule>()!;
        v.Merge(probe, stack, drogue);
        game.Debris.Remove(stack);
        Assert.Contains(v.Parts, p => p.Id == "saturn_s4b");

        // Le même lanceur : la libération du LM garde son étage et suit l'amarrage.
        Assert.Equal(1, v.Parts.First(p => p.Id == "apollo_lm_adaptateur").Stage);
        game.Stage();
        Assert.DoesNotContain(v.Parts, p => p.Id == "saturn_s4b" || p.Id == "apollo_sla");
        Assert.Contains(v.Parts, p => p.Id == "apollo_lm_descente");
        Assert.Contains(v.Parts, p => p.Id == "apollo_sm");
        Assert.Contains(game.Debris, d => d.Parts.Any(p => p.Id == "saturn_s4b") && d.Parts.Any(p => p.Id == "apollo_sla"));
        Run(game, 5.0);
        Assert.Contains(v.Parts, p => p.Id == "apollo_lm_remontee");
    }

    [Fact]
    public void Docking_A_Foreign_Vessel_Clears_Its_Stages()
    {
        var game = InOrbit();
        var v = game.Vessel;
        for (var i = 0; i < 5; i++)
        {
            game.Stage();
            Run(game, 2.0);
        }
        var stack = game.Debris.Single(d => d.Parts.Any(p => p.Id == "apollo_sla"));
        stack.Lineage = "autre-lancement";
        var probe = v.Parts.First(p => p.Id == "apollo_cm").Module<DockingPortModule>()!;
        var drogue = stack.Parts.First(p => p.Id == "apollo_drogue").Module<DockingPortModule>()!;
        v.Merge(probe, stack, drogue);
        Assert.Equal(-1, v.Parts.First(p => p.Id == "apollo_lm_adaptateur").Stage);
    }
}
