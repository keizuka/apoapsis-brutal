using Apoapsis.Agc;
using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Chargement de P30 par le sol dans Comanche055 émulé (sauté si l'AGC n'est pas installé).</summary>
public class AgcUplinkTests
{
    [Fact]
    public void Ground_Pad_Fills_P30_In_Comanche()
    {
        using var agc = GuidanceComputer.TryLoadApollo11(commandModule: true);
        if (agc is null)
        {
            Console.WriteLine("SEQ AGC absent");
            return;
        }
        agc.Run(3.0);
        var keys = MissionControl.P30Keys(0, 600.0, new DVec3(30.0, 0.0, -5.0));
        var seen = new List<string>();
        foreach (var part in keys.Split('_', StringSplitOptions.RemoveEmptyEntries))
        {
            agc.Type(part, 0.25);
            agc.Run(1.5);
            seen.Add($"P{agc.Dsky.Prog} V{agc.Dsky.Verb} N{agc.Dsky.Noun}");
        }
        Console.WriteLine("SEQ " + string.Join(" | ", seen));
        Assert.Contains(seen, s => s.StartsWith("P30") && s.EndsWith("N81"));
        Assert.Contains(seen, s => s.EndsWith("N42"));
    }

    [Fact]
    public void P30_Keys_Encode_Tig_And_Local_Delta_V()
    {
        // TIG = 1 h 02 min 03,45 s d'horloge AGC ; ΔV 10 m/s vers l'avant = 32,8 ft/s.
        var keys = MissionControl.P30Keys(0, 3723.45, new DVec3(10.0, 0.0, 0.0));
        Assert.StartsWith("V37E30E__V25E+00001E+00002E+00345E_P__V25E+00328E+00000E+00000E", keys);
    }

    [Fact]
    public void Program_Alarm_Lights_Guido()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("orbiteur"));
        game.Control.Dsky[game.Vessel.Id] = ("PROG 63", true, false, false);
        game.Control.Survey(game);
        Assert.Contains(game.Control.Alarms, a => a.Code == "PROG" && a.Role == "GUIDO" && a.Warning);
    }
}
