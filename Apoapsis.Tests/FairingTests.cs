using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Coiffes : forme automatique, charge à l'abri, étage propre, largage en deux demi-coques.</summary>
public class FairingTests(ITestOutputHelper output)
{
    private static readonly PartCatalog Catalog = PartCatalog.LoadEmbedded();

    private static Vessel Sonde()
    {
        var craft = Craft.Catalog().First(c => c.Id == "aurore_sonde").Craft;
        var v = Vessel.FromCraft(craft, Catalog);
        StageStats.AutoStage(v.Parts);
        v.Rebuild();
        return v;
    }

    [Fact]
    public void Fairing_Wraps_The_Payload_And_Shields_It()
    {
        var v = Sonde();
        var basePart = v.Parts.Single(p => p.Id == "coiffe_4m");
        var f = basePart.Module<FairingModule>()!;
        output.WriteLine($"profil : {string.Join(" ", f.Profile.Select(q => $"({q.R:0.00},{q.Y:0.00})"))}, masse {f.ShellMass:0} kg");

        Assert.True(f.Profile.Count > 5);
        Assert.True(f.MaxRadius >= 2.0, "au moins la largeur de la base");
        Assert.InRange(f.ShellMass, 100.0, 2000.0);

        // La sonde et son découpleur sont à l'abri, le reste non.
        Assert.True(v.Parts.Single(p => p.Id == "probe_core").Shielded);
        Assert.True(v.Parts.Single(p => p.Id == "decoupler_2m").Shielded);
        Assert.False(v.Parts.Single(p => p.Id == "tank_t30").Shielded);

        // La pointe de l'ogive dépasse le haut de la sonde.
        var probeTop = 0.0 - basePart.Position.Y; // la sonde finit en Y = 0 du plan
        Assert.True(f.Profile[^1].Y > probeTop, "la coiffe doit couvrir la sonde");
    }

    [Fact]
    public void Fairing_Without_Payload_Is_A_Cone()
    {
        var f = (FairingModule)Catalog.Template("coiffe_2m")!.Clone().Module<FairingModule>()!;
        var basePart = Catalog.Template("coiffe_2m")!;
        f.Shape(basePart, []);
        Assert.Equal(basePart.RadiusTop, f.MaxRadius, 6);
        Assert.True(f.Profile[^1].R < 0.1 * f.MaxRadius, "pointe");
        Assert.True(f.Profile[^1].Y - f.Profile[0].Y > 1.5 * f.MaxRadius, "un cône élancé");
    }

    [Fact]
    public void Fairing_Jettisons_After_Upper_Stage_Ignition_And_Before_Payload_Separation()
    {
        var v = Sonde();
        int Stage(string id) => v.Parts.First(p => p.Id == id).Stage;
        Assert.True(Stage("engine_alcyon") > Stage("coiffe_4m"), "la coiffe tombe après l'allumage du second étage");
        Assert.True(Stage("coiffe_4m") > Stage("decoupler_2m"), "et avant la séparation de la sonde");

        var massBefore = v.Mass;
        v.CurrentStage = v.MaxStage + 1;
        List<Vessel> shells = [];
        while (v.CurrentStage > Stage("coiffe_4m"))
        {
            var debris = v.ActivateNextStage();
            if (v.CurrentStage == Stage("coiffe_4m"))
                shells = debris;
        }

        Assert.Equal(2, shells.Count);
        Assert.All(shells, s => Assert.Equal("Demi-coiffe", Assert.Single(s.Parts).Name));
        Assert.True(shells[0].Mass > 50.0);
        Assert.True((shells[0].Velocity - shells[1].Velocity).Length() > 5.0, "les demi-coques s'écartent");
        Assert.False(v.Parts.Single(p => p.Id == "probe_core").Shielded, "la sonde est à nu");
        Assert.True(v.Mass < massBefore);

        // Une demi-coque se sauvegarde et se relit.
        var system = new SolarSystem();
        shells[0].RefBody = system.GetBody("earth")!;
        var json = VesselSnapshot.ToJson(shells[0]);
        var again = VesselSnapshot.FromJson(json, Catalog, system);
        Assert.NotNull(again);
        Assert.Equal(shells[0].Mass, again!.Mass, 3);
    }
}
