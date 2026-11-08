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
        Assert.NotEmpty(ChecklistRunner.Library);
        Assert.NotEmpty(ChecklistRunner.ReferenceFor(true).Programs);
        foreach (var c in ChecklistRunner.Library)
            foreach (var s in c.Steps)
            {
                if ((s.Switch ?? s.Cover ?? s.Button) is { } n)
                    Assert.True(table.ContainsKey(n), $"{c.Id} : {n}");
                if (s.Dsky is { } k)
                    Assert.All(ChecklistRunner.Parse(k), key => Assert.True(Enum.IsDefined(key), $"{c.Id} : {k}"));
            }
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
