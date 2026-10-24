using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Boucles sonores générées au lancement (aucun fichier audio).</summary>
public enum SoundLoop { Engine, Wind, Cabin, Plasma, Radio, Shuttle }

/// <summary>
/// Synthèse procédurale des boucles : bruits filtrés et harmoniques, en PCM 16 bits
/// mono. Chaque boucle est raccordée par un fondu enchaîné de sa fin sur son début,
/// pour tourner sans clic.
/// </summary>
public static class SoundSynth
{
    public const int SampleRate = 44100;

    public static short[] Generate(SoundLoop loop, double seconds = 4.0, int seed = 1)
    {
        var fade = (int)(SampleRate * 0.4);
        var n = (int)(SampleRate * seconds);
        var raw = new double[n + fade];
        var rng = new Random(seed + (int)loop * 7919);
        double White() => rng.NextDouble() * 2.0 - 1.0;

        switch (loop)
        {
            case SoundLoop.Engine:
            {
                // Grondement : bruit brun (intégré, à fuite) modulé par des pulsations lentes,
                // plus un craquement aigu léger (combustion).
                double brown = 0.0, lp = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    brown = brown * 0.995 + White() * 0.06;
                    lp += (White() - lp) * 0.25;
                    var throb = 1.0 + 0.25 * Math.Sin(2.0 * Math.PI * 7.0 * t) * Math.Sin(2.0 * Math.PI * 0.6 * t);
                    raw[i] = brown * throb + lp * 0.12 + 0.15 * Math.Sin(2.0 * Math.PI * 38.0 * t + Math.Sin(t * 9.0));
                }
                break;
            }
            case SoundLoop.Wind:
            {
                // Souffle : bruit blanc passé dans un passe-bande lent qui balaie (rafales).
                double low = 0.0, band = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    var f = 0.05 + 0.03 * Math.Sin(2.0 * Math.PI * 0.21 * t) + 0.015 * Math.Sin(2.0 * Math.PI * 0.53 * t);
                    var high = White() - low - band * 0.7;
                    band += f * high;
                    low += f * band;
                    raw[i] = band * (0.8 + 0.2 * Math.Sin(2.0 * Math.PI * 0.33 * t));
                }
                break;
            }
            case SoundLoop.Cabin:
            {
                // Ambiance de cabine : ronflement électrique (secteur 400 Hz des avions et
                // capsules, et ses harmoniques), ventilateur en bruit doux.
                double fan = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    fan += (White() - fan) * 0.08;
                    raw[i] = 0.35 * Math.Sin(2.0 * Math.PI * 100.0 * t)
                             + 0.12 * Math.Sin(2.0 * Math.PI * 200.0 * t)
                             + 0.05 * Math.Sin(2.0 * Math.PI * 400.0 * t)
                             + fan * 0.9;
                }
                break;
            }
            case SoundLoop.Plasma:
            {
                // Rentrée : grondement grave (bruit brun) sous un souffle rugueux très
                // modulé, avec des crépitements.
                double lp = 0.0, brown = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    lp += (White() - lp) * 0.5;
                    brown = brown * 0.997 + White() * 0.05;
                    var crackle = rng.NextDouble() < 0.002 ? White() * 3.0 : 0.0;
                    var surge = 0.8 + 0.2 * Math.Sin(2.0 * Math.PI * 0.4 * t) * Math.Sin(2.0 * Math.PI * 1.7 * t);
                    raw[i] = (lp * (0.7 + 0.3 * White()) * 0.6 + brown * 2.2) * surge + crackle;
                }
                break;
            }
            case SoundLoop.Radio:
            {
                // Radio coupée : souffle de bande étroite (2 kHz) haché, avec des bribes de
                // porteuse qui reviennent et repartent (squelch).
                double low = 0.0, band = 0.0, gate = 0.0;
                var open = false;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    var high = White() - low - band * 0.35;
                    band += 0.28 * high;
                    low += 0.28 * band;
                    if (rng.NextDouble() < 0.0004)
                        open = !open;
                    gate += ((open ? 1.0 : 0.35) - gate) * 0.002;
                    var tone = open ? 0.25 * Math.Sin(2.0 * Math.PI * 1000.0 * t) * (0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 3.0 * t)) : 0.0;
                    var pop = rng.NextDouble() < 0.0015 ? White() * 2.0 : 0.0;
                    raw[i] = (band * 0.6 + tone) * gate + pop;
                }
                break;
            }
            case SoundLoop.Shuttle:
            {
                // Poste de pilotage de la navette : ventilation forte, avionique (400 Hz et
                // harmoniques), sifflement aigu des APU hydrauliques, tic des relais.
                double fan = 0.0, fan2 = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    fan += (White() - fan) * 0.06;
                    fan2 += (White() - fan2) * 0.3;
                    var apu = 0.06 * Math.Sin(2.0 * Math.PI * (2350.0 + 15.0 * Math.Sin(t * 1.3)) * t);
                    var tick = (i % (SampleRate * 7 / 3)) < 60 ? 0.4 * White() : 0.0;
                    raw[i] = 0.2 * Math.Sin(2.0 * Math.PI * 400.0 * t)
                             + 0.08 * Math.Sin(2.0 * Math.PI * 800.0 * t)
                             + 0.15 * Math.Sin(2.0 * Math.PI * 120.0 * t)
                             + fan * 1.1 + fan2 * 0.15 + apu + tick;
                }
                break;
            }
        }

        // Raccord : les `fade` échantillons après la fin se fondent dans le début.
        for (var i = 0; i < fade; i++)
        {
            var w = (double)i / fade;
            raw[i] = raw[i] * w + raw[n + i] * (1.0 - w);
        }

        var peak = 1e-9;
        for (var i = 0; i < n; i++)
            peak = Math.Max(peak, Math.Abs(raw[i]));
        var pcm = new short[n];
        var scale = 0.8 * short.MaxValue / peak;
        for (var i = 0; i < n; i++)
            pcm[i] = (short)Math.Round(raw[i] * scale);
        return pcm;
    }
}

/// <summary>Volume (0..1) et hauteur (1 = nominale) d'une boucle.</summary>
public readonly record struct SoundLevel(double Gain, double Pitch);

/// <summary>
/// Mixage selon l'état du vol : moteurs suivant la poussée (étouffés dans le vide,
/// où seul le bâti les transmet), vent suivant la pression dynamique, plasma
/// pendant la rentrée, ambiance de cabine en vue intérieure. Muet en accéléré.
/// </summary>
public static class SoundMix
{
    public static (SoundLevel Engine, SoundLevel Wind, SoundLevel Cabin, SoundLevel Plasma, SoundLevel Radio, SoundLevel Shuttle) Levels(
        Vessel v, bool cockpit, bool timeWarp)
    {
        // Le poste de la navette a son ambiance à lui (à la place de celle des capsules).
        var shuttle = cockpit && v.Parts.Any(p => p.Module<CockpitModule>() is { Style: "navette" });
        var ambiance = cockpit && !shuttle ? new SoundLevel(0.25, 1.0) : default;
        var orbiter = shuttle ? new SoundLevel(0.3, 1.0) : default;
        if (timeWarp || v.Crashed)
            return (default, default, ambiance, default, default, orbiter);

        var thrust = v.Throttle > 0.0 ? v.AvailableThrust() * v.Throttle : 0.0;
        // Plus fort pour un gros lanceur : log de la poussée, 1 MN ≈ plein volume.
        var size = Math.Clamp(Math.Log10(1.0 + thrust / 1e3) / 3.0, 0.0, 1.0);
        var air = Math.Clamp(v.Density / 1.225, 0.0, 1.0);
        var engineGain = size * (0.35 + 0.65 * air) * (cockpit ? 0.7 : 1.0);
        var engine = new SoundLevel(engineGain, 0.8 + 0.35 * v.Throttle);

        var q = v.DynamicPressure;
        var windGain = Math.Clamp(q / 30e3, 0.0, 1.0) * (cockpit ? 0.5 : 0.9);
        var wind = new SoundLevel(windGain, 0.7 + 0.5 * Math.Clamp(v.Mach / 5.0, 0.0, 1.0));

        var heat = Math.Clamp((v.HottestRatio - 0.3) / 0.5, 0.0, 1.0) * Math.Clamp(v.Mach / 3.0, 0.0, 1.0);
        var plasma = new SoundLevel(heat * 0.8, 0.9 + 0.2 * heat);

        // Radio : grésillement pendant la coupure de rentrée (équipage à bord).
        var radio = v.RadioBlackout && v.IsCrewed ? new SoundLevel(cockpit ? 0.35 : 0.2, 1.0) : default;
        // Navette en vol plané : les APU sifflent plus aigu.
        if (shuttle && v.Throttle <= 0.0 && v.DynamicPressure > 500.0)
            orbiter = new SoundLevel(0.38, 1.08);
        return (engine, wind, ambiance, plasma, radio, orbiter);
    }
}
