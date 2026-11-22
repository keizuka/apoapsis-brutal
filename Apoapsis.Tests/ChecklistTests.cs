using Apoapsis.Agc;
using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Procédures Apollo : données valides, avancement par commande, DSKY et bouton.</summary>
public class ChecklistTests
{
    [Fact]
    public void Every_Step_Names_A_Real_Switch_And_A_Valid_Dsky_Sequence()
    {
        var table = SwitchTable.LoadEmbedded("apollo_mdc");
        var lm = SwitchTable.LoadEmbedded("apollo_lm"); // la mission passe du CM au LM
        Assert.NotEmpty(ChecklistRunner.Library);
        Assert.NotEmpty(ChecklistRunner.ReferenceFor(true).Programs);
        // Missions Mercury et Gemini : leurs propres tables ; l'orbiteur : la sienne.
        var own = new Dictionary<string, IReadOnlyDictionary<string, SwitchSpec>>
        {
            ["MA"] = SwitchTable.LoadEmbedded("mercury_ma6"),
            ["GT"] = SwitchTable.LoadEmbedded("gemini12"),
            ["OV"] = SwitchTable.LoadEmbedded("navette_ov104"),
        };
        foreach (var c in ChecklistRunner.Library)
            foreach (var s in c.Steps)
            {
                if ((s.Switch ?? s.Cover ?? s.Button) is { } n)
                    Assert.True(own.TryGetValue(c.Vehicle, out var t) ? t.ContainsKey(n)
                        : table.ContainsKey(n) || (c.Phase == "Mission" && lm.ContainsKey(n)), $"{c.Id} : {n}");
                if (s.Dsky is { } k)
                    Assert.All(ChecklistRunner.Parse(k), key => Assert.True(Enum.IsDefined(key), $"{c.Id} : {k}"));
            }
    }

    [Fact]
    public void Every_Program_Of_Both_Ropes_Has_A_Procedure()
    {
        foreach (var (cm, vehicle) in new[] { (true, "CSM"), (false, "LM") })
            foreach (var (code, _) in ChecklistRunner.ReferenceFor(cm).Programs)
            {
                var proc = ChecklistRunner.ForProgram(code, vehicle);
                Assert.True(proc is { Steps.Count: > 0 }, $"{vehicle} {code}");
                Assert.False(string.IsNullOrWhiteSpace(proc!.Description), $"{vehicle} {code}");
            }
    }

    [Fact]
    public void Orbiter_Procedures_Name_Real_Switches_And_Have_A_Gpc_Reference()
    {
        var table = SwitchTable.LoadEmbedded("navette_ov104");
        var ov = ChecklistRunner.Library.Where(c => c.Vehicle == "OV").ToList();
        Assert.NotEmpty(ov);
        foreach (var c in ov)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Description), c.Id);
            Assert.NotEmpty(c.Steps);
            foreach (var s in c.Steps)
            {
                if ((s.Switch ?? s.Cover ?? s.Button) is { } n)
                    Assert.True(table.ContainsKey(n), $"{c.Id} : {n}");
                Assert.Null(s.Dsky);
            }
        }
        Assert.NotEmpty(ChecklistRunner.Gpc.Programs);
        Assert.NotEmpty(ChecklistRunner.Gpc.Specs);
        Assert.NotEmpty(ChecklistRunner.Gpc.Recipes);
        Assert.NotEmpty(ChecklistRunner.Gpc.Keys);
    }

    [Fact]
    public void Steps_Advance_On_Dsky_Keys_And_Buttons()
    {
        var run = new ChecklistRunner { VerifyDelay = 0.0 };
        run.StartKeys("test", "V35E");
        foreach (var k in new[] { DskyKey.Verb, DskyKey.D3, DskyKey.D5, DskyKey.Enter })
            run.OnKey(k);
        run.Update(null, null);
        Assert.Null(run.Active);

        Assert.True(run.Start("sps_burn"));
        while (run.Step is { Button: null })
            run.Next();
        run.OnSwitch("P1.THRUST_ON");
        run.Update(null, null);
        Assert.Equal("P1.DV_THRUST_A", run.Step!.Switch);
    }

    /// <summary>« Accélérer jusqu'à l'étape » : l'orbite dit quand l'altitude attendue sera franchie, et l'accéléré s'y arrête.</summary>
    [Fact]
    public void Warp_To_Step_Stops_When_The_Altitude_Is_Reached()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("aurore"));
        var v = game.Vessel;
        v.Velocity *= 1.08; // orbite elliptique : l'apoapse monte
        var o = v.OsculatingOrbit;
        var middle = ((o.Apoapsis() + o.Periapsis()) * 0.5 - v.RefBody.Radius) / 1000.0;
        var condition = FormattableString.Invariant($"alt:{middle:0}");
        Assert.False(game.ProcedureCondition(condition));
        var eta = game.ProcedureEta(condition);
        Assert.NotNull(eta);
        Assert.InRange(eta!.Value - game.System.Ut, 60.0, o.Period());

        game.Checklist.Start(new Checklist("essai", "Essai", "Mission", [new ChecklistStep("Attendre", null, null, null, 0, null, null, false, condition)]));
        Assert.True(game.WarpToStep());
        for (var k = 0; k < 200_000 && game.WarpTarget is not null; k++)
            game.Update(0.02);
        Assert.True(game.ProcedureCondition(condition) || Math.Abs(game.System.Ut - eta.Value) < 5.0);
        Assert.Null(game.ProcedureEta("orbit:earth:0")); // pas une affaire de temps
    }

    /// <summary>Chaque nouveau chapitre d'une procédure de mission commence par une sauvegarde automatique.</summary>
    [Fact]
    public void A_New_Chapter_Saves_The_Game()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("aurore"));
        var steps = new[]
        {
            new ChecklistStep("Un", null, null, null, 0, null, null, true, Chapter: "Premier"),
            new ChecklistStep("Deux", null, null, null, 0, null, null, true),
            new ChecklistStep("Trois", null, null, null, 0, null, null, true, Chapter: "Second"),
        };
        game.Checklist.Start(new Checklist("essai", "Essai", "Mission", steps));
        game.Update(0.02);
        var before = game.RiskSaves;
        game.Checklist.Next();
        game.Update(0.02);
        Assert.Equal(before, game.RiskSaves); // même chapitre
        game.Checklist.Next();
        game.Update(0.02);
        Assert.Equal(before + 1, game.RiskSaves);
    }
}
