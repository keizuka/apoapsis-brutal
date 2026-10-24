using Apoapsis.Core;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Électricité : panneaux au Soleil, ombre, batteries vides.</summary>
public class PowerTests
{
    private static Vessel Probe(bool panel)
    {
        var catalog = PartCatalog.LoadEmbedded();
        var craft = new Craft { Name = "Sonde" };
        craft.Parts.Add(new CraftPart { PartId = "probe_core" });
        craft.Parts.Add(new CraftPart { PartId = "antenne_a1", Pos = new DVec3(1, 0, 0), Parent = 0 });
        if (panel)
            craft.Parts.Add(new CraftPart { PartId = "solar_panel", Pos = new DVec3(-1, 0, 0), Parent = 0 });
        return Vessel.FromCraft(craft, catalog);
    }

    [Fact]
    public void Probe_Drains_In_Shadow_And_Recharges_In_Sunlight()
    {
        const double au = 1.495978707e11;
        var v = Probe(panel: true);
        var full = Electric.Stored(v);
        Electric.Step(v, 7200.0, DVec3.UnitZ, au, lit: false); // deux heures à l'ombre
        Assert.True(Electric.Stored(v) < full);
        Assert.True(Electric.Powered(v));

        var drained = Electric.Stored(v);
        Electric.Step(v, 600.0, DVec3.UnitZ, au, lit: true); // panneau face au Soleil (normale ±Z)
        Assert.True(Electric.Stored(v) > drained);

        var dark = Probe(panel: false);
        Electric.Step(dark, 3600.0 * 20.0, DVec3.UnitZ, au, lit: false); // 20 h sans Soleil : à sec
        Assert.False(Electric.Powered(dark));
    }
}
