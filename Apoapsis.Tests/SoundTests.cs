using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Son : boucles procédurales sans clic, mixage selon l'état du vol.</summary>
public class SoundTests
{
    [Theory]
    [InlineData(SoundLoop.Engine)]
    [InlineData(SoundLoop.Wind)]
    [InlineData(SoundLoop.Cabin)]
    [InlineData(SoundLoop.Plasma)]
    public void Loops_Are_Seamless_And_Not_Clipped(SoundLoop loop)
    {
        var pcm = SoundSynth.Generate(loop, seconds: 2.0);
        Assert.Equal(2 * SoundSynth.SampleRate, pcm.Length);

        // Normalisé à 80 % : ni saturé ni silencieux.
        var peak = pcm.Max(s => Math.Abs((int)s));
        Assert.InRange(peak, 0.75 * short.MaxValue, 0.85 * short.MaxValue);

        // Le saut au raccord (dernier → premier échantillon) reste de l'ordre d'un pas ordinaire.
        var steps = new List<int>();
        for (var i = 1; i < pcm.Length; i++)
            steps.Add(Math.Abs(pcm[i] - pcm[i - 1]));
        steps.Sort();
        var p99 = steps[(int)(steps.Count * 0.99)];
        Assert.True(Math.Abs(pcm[0] - pcm[^1]) <= Math.Max(p99, 200), $"clic au raccord : {Math.Abs(pcm[0] - pcm[^1])} > {p99}");
    }

    /// <summary>Balises de l'ILS : bonne tonalité et bon rythme (traits, point-trait, points).</summary>
    [Theory]
    [InlineData(SoundLoop.MarkerOuter, 400.0, 0.75)]
    [InlineData(SoundLoop.MarkerMiddle, 1300.0, 0.5)]
    [InlineData(SoundLoop.MarkerInner, 3000.0, 0.5)]
    public void Marker_Beacons_Have_Their_Tone_And_Rhythm(SoundLoop loop, double freq, double duty)
    {
        var pcm = SoundSynth.Generate(loop);
        var seconds = pcm.Length / (double)SoundSynth.SampleRate;
        var crossings = 0;
        for (var i = 1; i < pcm.Length; i++)
            if ((pcm[i - 1] < 0) != (pcm[i] < 0))
                crossings++;
        Assert.InRange(crossings / (2.0 * seconds * duty), freq * 0.9, freq * 1.1);
    }

    [Fact]
    public void Engine_Sound_Follows_Thrust_And_Air()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        var v = game.Vessel;
        game.Update(1.0 / 50.0);

        Assert.Equal(0.0, SoundMix.Levels(v, cockpit: false, timeWarp: false).Engine.Gain);

        v.Throttle = 1.0;
        var full = SoundMix.Levels(v, cockpit: false, timeWarp: false).Engine;
        Assert.True(full.Gain > 0.5, $"moteurs trop faibles : {full.Gain:0.00}");
        Assert.True(full.Pitch > 1.0);

        Assert.True(SoundMix.Levels(v, cockpit: true, timeWarp: false).Engine.Gain < full.Gain);
        Assert.True(SoundMix.Levels(v, cockpit: true, timeWarp: false).EngineInside.Gain > 0.0); // grondement assourdi en cabine
        Assert.Equal(0.0, SoundMix.Levels(v, cockpit: false, timeWarp: true).Engine.Gain);
        Assert.True(SoundMix.Levels(v, cockpit: true, timeWarp: false).Cabin.Gain > 0.0);

        // Même poussée dans le vide : plus sourd (seul le bâti transmet).
        v.Density = 0.0;
        Assert.True(SoundMix.Levels(v, cockpit: false, timeWarp: false).Engine.Gain < full.Gain * 0.6);
    }
}

public class SoundExtraTests
{
    [Fact]
    public void Shuttle_Cockpit_Has_Its_Own_Ambiance_And_New_Loops_Synthesize()
    {
        var catalog = Apoapsis.Core.PartCatalog.LoadEmbedded();
        var navette = Apoapsis.Core.Vessel.FromCraft(Apoapsis.Core.Craft.Catalog().First(c => c.Id == "navette").Craft, catalog)!;
        var levels = Apoapsis.Game.SoundMix.Levels(navette, cockpit: true, timeWarp: false);
        Xunit.Assert.True(levels.Shuttle.Gain > 0.0);
        Xunit.Assert.Equal(0.0, levels.Cabin.Gain);
        foreach (var loop in new[] { Apoapsis.Game.SoundLoop.Radio, Apoapsis.Game.SoundLoop.Shuttle })
            Xunit.Assert.Contains(Apoapsis.Game.SoundSynth.Generate(loop, 1.0), s => s != 0);
    }
}
