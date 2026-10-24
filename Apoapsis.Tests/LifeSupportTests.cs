using Apoapsis.Core;
using Xunit;

namespace Apoapsis.Tests;

public class LifeSupportTests
{
    private static Vessel Load(string id) =>
        Vessel.FromCraft(Craft.Catalog().First(c => c.Id == id).Craft, PartCatalog.LoadEmbedded())!;

    private static void Days(Vessel v, double days)
    {
        for (var d = 0.0; d < days; d += 0.25)
            LifeSupport.Step(v, 0.25 * 86400.0);
    }

    [Fact]
    public void Capsule_Crew_Lives_Two_Weeks_Then_Dies()
    {
        var v = Load("mistral_retour");
        var crew = LifeSupport.Crew(v);
        Assert.True(crew > 0);
        Assert.InRange(LifeSupport.DaysLeft(v), 13.0, 15.0);
        Days(v, 13.0);
        Assert.Equal(crew, LifeSupport.Crew(v));
        Days(v, 2.0);
        Assert.Equal(0, LifeSupport.Crew(v));
        Assert.Contains(v.Events, e => e.Contains("est mort"));
    }

    [Fact]
    public void Recycler_Stretches_Supplies_And_Cargo_Tops_Them_Up()
    {
        var station = Load("station_heliade");
        var withRecycler = LifeSupport.DaysLeft(station);
        Assert.True(withRecycler > 100.0, $"{withRecycler:0} jours");

        // Réserves presque vides : le cargo amarré (même vaisseau) les complète.
        var cargo = Load("ravitailleur");
        foreach (var m in LifeSupport.Modules(station))
            (m.Oxygen, m.Water, m.Food) = (1.0, 1.0, 1.0);
        station.Parts.AddRange(cargo.Parts.Where(p => p.Module<StorageModule>() is not null));
        LifeSupport.Step(station, 60.0);
        Assert.True(LifeSupport.Modules(station).Sum(m => m.Food) > 100.0);
    }
}
