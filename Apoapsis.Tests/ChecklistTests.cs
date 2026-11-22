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
        foreach (var c in ChecklistRunner.Library.Where(c => c.Vehicle != "OV"))
            foreach (var s in c.Steps)
            {
                if ((s.Switch ?? s.Cover ?? s.Button) is { } n)
                    Assert.True(table.ContainsKey(n) || (c.Phase == "Mission" && lm.ContainsKey(n)), $"{c.Id} : {n}");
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
}
