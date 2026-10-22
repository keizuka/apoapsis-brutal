using Apoapsis.Agc;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Vraie corde d'Apollo 11 dans yaAGC (libyaagc.so + data/agc, cf. tools/setup_agc.sh).
/// Sans eux, les tests passent sans rien vérifier.
/// </summary>
public class AgcTests(ITestOutputHelper output)
{
    [Fact]
    public void Luminary099_LampTest_Shows_Eights()
    {
        using var agc = GuidanceComputer.TryLoadApollo11();
        if (agc is null)
            return;
        agc.Run(2.0); // démarrage (fresh start)
        agc.Type("V35E");
        agc.Run(1.0);
        output.WriteLine(agc.Dsky.ToString());
        Assert.Equal("88", agc.Dsky.Prog);
        Assert.Equal("88", agc.Dsky.Verb);
        Assert.Equal("88", agc.Dsky.Noun);
        Assert.Equal("+88888", agc.Dsky.Register(0));
    }

    [Fact]
    public void Luminary099_V16N65_Shows_Clock()
    {
        using var agc = GuidanceComputer.TryLoadApollo11();
        if (agc is null)
            return;
        agc.Run(2.0);
        agc.Type("V16N65E"); // temps de mission : h, min, s×100
        agc.Run(3.0);
        output.WriteLine(agc.Dsky.ToString());
        Assert.Equal("16", agc.Dsky.Verb);
        Assert.Equal("65", agc.Dsky.Noun);
        Assert.False(agc.Dsky.OprErr);
        // R3 = secondes ×100 depuis le démarrage : 2 s + 7 touches × 0,2 s + 3 s ≈ 6,4 s.
        var seconds = int.Parse(agc.Dsky.Register(2)) / 100.0;
        Assert.InRange(seconds, 5.0, 7.0);
    }

    [Fact]
    public void Comanche055_Boots()
    {
        using var agc = GuidanceComputer.TryLoadApollo11(commandModule: true);
        if (agc is null)
            return;
        agc.Run(2.0);
        agc.Type("V35E");
        agc.Run(1.0);
        output.WriteLine(agc.Dsky.ToString());
        Assert.Equal("88", agc.Dsky.Verb);
    }

    [Fact]
    public void Jets_Decode_Both_Directions()
    {
        Assert.Equal(0.0, Apoapsis.Game.AgcPilot.JetsFrom(0, 0).Length());
        Assert.Equal(1.0, Apoapsis.Game.AgcPilot.JetsFrom(0x1, 0).X);   // tangage +
        Assert.Equal(-1.0, Apoapsis.Game.AgcPilot.JetsFrom(0x4, 0).X);  // tangage −
        Assert.Equal(1.0, Apoapsis.Game.AgcPilot.JetsFrom(0x10, 0).Z);  // lacet +
        Assert.Equal(1.0, Apoapsis.Game.AgcPilot.JetsFrom(0, 0x2).Y);   // roulis +
        Assert.Equal(-1.0, Apoapsis.Game.AgcPilot.JetsFrom(0, 0x20).Y); // roulis −
    }

    [Fact]
    public void Throttle_And_Engine_Drive_Decode()
    {
        Assert.False(Apoapsis.Game.AgcPilot.IsEngineDriven(0));
        Assert.True(Apoapsis.Game.AgcPilot.IsEngineDriven(0x8));
        Assert.Equal(0.0, Apoapsis.Game.AgcPilot.ThrottleFrom(0));
        Assert.Equal(0.5, Apoapsis.Game.AgcPilot.ThrottleFrom(4096), 3);
        Assert.Equal(1.0, Apoapsis.Game.AgcPilot.ThrottleFrom(16384), 3);
    }
}
