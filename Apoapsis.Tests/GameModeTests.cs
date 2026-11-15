using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Deux types de partie : bac à sable (triche « colonies sans coût » à cocher ou non) et carrière.</summary>
public class GameModeTests(ITestOutputHelper output)
{
    private static (Apoapsis.Game.Game Game, Vessel Basis, DVec3 Spot) Base(bool career, bool freeColonies)
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        game.FreeColonies = freeColonies;
        Assert.True(game.Launch("base_selene"));
        if (career)
            game.StartCareer(); // la base posée, la partie passe en carrière (ses pièces ne sont pas encore débloquées)
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        foreach (var r in Resources.All)
            ColonyEconomy.Take(basis, r, 1e9); // colonie vide : rien pour payer
        var field = game.GroundFor(basis.RefBody)!.Field;
        var here = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        var dir = (here + DVec3.UnitY.Cross(here).Normalized() * (60.0 / basis.RefBody.Radius)).Normalized();
        return (game, basis, dir * (field.Radius + field.Height(dir)));
    }

    [Fact]
    public void Sandbox_Cheat_Makes_Colonies_Free()
    {
        var (free, _, spot) = Base(career: false, freeColonies: true);
        Assert.False(free.PaysColonies);
        Assert.Equal("", free.BuildStation(free.Catalog.Templates["gare_g1"], "Gratuite", spot, 0.0));

        var (paying, _, spot2) = Base(career: false, freeColonies: false);
        Assert.True(paying.PaysColonies);
        var refused = paying.BuildStation(paying.Catalog.Templates["gare_g1"], "Payante", spot2, 0.0);
        output.WriteLine($"bac à sable sans triche : {refused}");
        Assert.StartsWith("Matériaux insuffisants", refused);
        // Les pièces restent toutes débloquées, sans recherche, en bac à sable.
        Assert.True(paying.Unlocked(paying.Catalog.Templates["depot_ferroviaire_df1"]));

        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(paying.SaveState()));
        Assert.False(copy.FreeColonies);
        Assert.Equal("Bac à sable", copy.ModeName);
    }

    [Fact]
    public void Career_Pays_For_Colonies_And_Repairs()
    {
        var (game, basis, _) = Base(career: true, freeColonies: true);
        Assert.True(game.PaysColonies, "en carrière, la triche ne s'applique pas");
        Assert.Equal("Carrière", game.ModeName);
        var drill = basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().First();
        var part = basis.Parts.First(p => p.Module<DrillModule>() == drill);
        drill.Broken = true;
        Assert.True(game.StartEva());
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var refused = game.Repair(basis, part);
        output.WriteLine($"carrière, réparation sans pièces : {refused}");
        Assert.StartsWith("Il faut", refused);

        var (sandbox, sbBasis, _) = Base(career: false, freeColonies: true);
        var sbDrill = sbBasis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().First();
        var sbPart = sbBasis.Parts.First(p => p.Module<DrillModule>() == sbDrill);
        sbDrill.Broken = true;
        Assert.True(sandbox.StartEva());
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            sandbox.Update(1.0 / 50.0);
        Assert.Equal("", sandbox.Repair(sbBasis, sbPart));
        Assert.False(sbDrill.Broken);
    }

    /// <summary>Caisse portée : en carrière, on prend 10 kg de pièces à la colonie et on répare avec, même la colonie vidée.</summary>
    [Fact]
    public void Carried_Crate_Repairs_Without_Colony_Spares()
    {
        var (game, basis, _) = Base(career: true, freeColonies: true);
        ColonyEconomy.Add(basis, Resources.Spares, 10.0);
        var drill = basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().First();
        var part = basis.Parts.First(p => p.Module<DrillModule>() == drill);
        drill.Broken = true;
        Assert.True(game.StartEva());
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Equal("", game.TakeSparesCrate());
        Assert.Equal(10.0, game.HeldSpares, 3);
        Assert.True(ColonyEconomy.Available(basis, Resources.Spares) < 0.01, "la caisse vient de la colonie");
        Assert.Equal("", game.Repair(basis, part));
        Assert.False(drill.Broken);
        Assert.Equal(0.0, game.HeldSpares);
    }

    /// <summary>Abri anti-radiations : dedans, on est sous pression (et à l'abri des éruptions).</summary>
    [Fact]
    public void Radiation_Shelter_Protects()
    {
        var (game, basis, _) = Base(career: false, freeColonies: true);
        var moon = basis.RefBody;
        var here = BodyFrame.At(moon, game.System.Ut).ToBody(basis.Position).Normalized();
        var dir = (here + DVec3.UnitY.Cross(here).Normalized() * (40.0 / moon.Radius)).Normalized();
        var shelter = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "abri_radiations").Craft, game.Catalog)!;
        (shelter.Name, shelter.RefBody, shelter.Ground, shelter.Ut) = ("Abri", moon, basis.Ground, game.System.Ut);
        game.PlaceOnGround(shelter, dir);
        game.Others.Add(shelter);
        Assert.True(game.StartEva());
        game.PlaceOnGround(game.Vessel, dir);
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(game.Pressurized(game.Vessel), "dans l'abri");
    }
}
