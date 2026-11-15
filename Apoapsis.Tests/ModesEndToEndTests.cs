using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Les deux types de partie de bout en bout : une petite partie bac à sable (triches) et une petite
/// carrière (difficulté, prix, charges du jour, prêt, but), pour qu'aucun coût ne réapparaisse là
/// où il ne faut pas et qu'aucun ne manque en carrière.
/// </summary>
public class ModesEndToEndTests(ITestOutputHelper output)
{
    private static Apoapsis.Game.Game Moon(Action<Apoapsis.Game.Game> mode)
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("base_selene"));
        mode(game);
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        return game;
    }

    private static void Warp(Apoapsis.Game.Game game, double seconds)
    {
        var end = game.System.Ut + seconds;
        game.System.WarpIndex = 6;
        for (var i = 0; i < 20_000 && game.System.Ut < end; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
    }

    private static DVec3 Spot(Apoapsis.Game.Game game, Vessel near, double east)
    {
        var field = game.GroundFor(near.RefBody)!.Field;
        var here = BodyFrame.At(near.RefBody, game.System.Ut).ToBody(near.Position).Normalized();
        var dir = (here + DVec3.UnitY.Cross(here).Normalized() * (east / near.RefBody.Radius)).Normalized();
        return dir * (field.Radius + field.Height(dir));
    }

    [Fact]
    public void Sandbox_Game_Never_Charges_And_Cheats_Work()
    {
        var game = Moon(g =>
        {
            g.CheatResources = true;
            g.CheatNoBreakdowns = true;
            g.CheatNoEvents = true;
            g.CheatWarp = true;
        });
        var basis = game.Vessel;
        var funds = game.Missions.Funds;
        foreach (var r in Resources.All)
            ColonyEconomy.Take(basis, r, 1e9);

        // Triches : réserves pleines au premier pas, ni panne ni événement, accéléré partout.
        Assert.True(game.InfiniteResources && game.NoBreakdowns && game.NoEvents && game.FreeWarp);
        Warp(game, 600.0);
        var storage = basis.Parts.Select(p => p.Module<StorageModule>()).OfType<StorageModule>().First();
        Assert.True(storage.Total >= storage.Capacity * 0.99, "réserves remplies par la triche");
        Assert.Null(game.FlareAt(game.System.Ut));
        Assert.Equal(1.0, game.StormAt(game.System.GetBody("mars")!, 30.0 * Apoapsis.Game.Game.MarsSol));

        // Gare gratuite, pas de charges ni de crédits dépensés.
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Libre", Spot(game, basis, 80.0), 0.0));
        foreach (var d in basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>())
            d.On = true;
        Warp(game, 2.0 * 86400.0);
        Assert.Equal(funds, game.Missions.Funds);
        Assert.DoesNotContain(basis.Parts, p => p.Module<DrillModule>() is { Broken: true });
        Assert.Equal((0.0, 0.0, 0.0), game.LastCharges);

        // Les triches ne s'appliquent jamais en carrière.
        game.StartCareer();
        Assert.False(game.InfiniteResources || game.NoBreakdowns || game.NoEvents || game.FreeWarp);

        // Elles passent la sauvegarde.
        game.StartSandbox();
        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.True(copy.CheatResources && copy.CheatNoBreakdowns && copy.CheatNoEvents && copy.CheatWarp);
    }

    [Fact]
    public void Career_Game_Pays_Wages_Upkeep_And_Interest()
    {
        var game = Moon(g => g.StartCareer(Difficulty.Hard));
        var basis = game.Vessel;
        Assert.Equal(Apoapsis.Game.Game.StartFunds(Difficulty.Hard), game.Missions.Funds);
        Assert.Equal(1.3, game.CostFactor, 6);
        Assert.Equal(2.0, game.BreakdownFactor, 6);

        // Prix d'un plan : 30 % de plus en difficile qu'en normale.
        var craft = Craft.Catalog().First(c => c.Id == "base_selene").Craft;
        var hard = game.CostOf(craft);
        game.Difficulty = Difficulty.Normal;
        Assert.Equal(hard / 1.3, game.CostOf(craft), 3);
        game.Difficulty = Difficulty.Hard;

        // Colonie fondée et une gare : salaires et entretien chaque jour.
        Assert.Equal("", game.Found("Sérénité"));
        game.Research.Add("rail");
        if (PartCost.UnlockedBy(game.Catalog.Templates["gare_g1"]) is { } contract)
            game.Missions.Done.Add(contract);
        ColonyEconomy.Add(basis, Resources.Materials, 50_000.0);
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Quai", Spot(game, basis, 80.0), 0.0));
        Assert.Equal("", game.Borrow());
        Assert.Equal(Apoapsis.Game.Game.LoanStep, game.Debt);
        var (wages, upkeep, interest) = game.DailyCharges();
        output.WriteLine($"par jour : salaires {wages:N0}, entretien {upkeep:N0}, intérêts {interest:N0}");
        Assert.True(wages > 0.0 && upkeep >= Apoapsis.Game.Game.StationUpkeepPerDay && interest > 0.0);
        var before = game.Missions.Funds;
        Warp(game, 86400.0 + 600.0);
        Assert.True(game.Missions.Funds < before - wages * 0.9, $"charges payées : {before:N0} → {game.Missions.Funds:N0}");
        Assert.True(game.Debt > Apoapsis.Game.Game.LoanStep, "intérêts ajoutés à la dette");

        // Remboursement, but en cours, sauvegarde.
        Assert.Equal("", game.Repay());
        Assert.True(game.Debt < Apoapsis.Game.Game.LoanStep);
        var (progress, detail) = game.GoalProgress();
        output.WriteLine($"but : {progress * 100.0:0} % ({detail})");
        Assert.InRange(progress, 0.01, 0.999);
        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Equal(Difficulty.Hard, copy.Difficulty);
        Assert.Equal(game.Debt, copy.Debt, 3);
        Assert.True(copy.Career);
    }

    [Fact]
    public void Sandbox_Has_No_Bank_And_Easy_Career_Is_Generous()
    {
        var sandbox = Moon(_ => { });
        Assert.StartsWith("Pas de banque", sandbox.Borrow());
        Assert.Equal(1.0, sandbox.CostFactor);
        var easy = Moon(g => g.StartCareer(Difficulty.Easy));
        Assert.Equal(150_000.0, easy.Missions.Funds);
        Assert.True(easy.CostFactor < 1.0 && easy.RewardFactor > 1.0 && easy.BreakdownFactor < 1.0);
    }
}
