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
}
