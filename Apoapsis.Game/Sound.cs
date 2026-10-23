using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Boucles sonores générées au lancement (aucun fichier audio).</summary>
public enum SoundLoop { Engine, Wind, Cabin, Plasma }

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
                // Rentrée : bruit rugueux, très modulé (crépitements).
                double lp = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    lp += (White() - lp) * 0.5;
                    var crackle = rng.NextDouble() < 0.002 ? White() * 3.0 : 0.0;
                    raw[i] = lp * (0.7 + 0.3 * White()) + crackle;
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
    public static (SoundLevel Engine, SoundLevel Wind, SoundLevel Cabin, SoundLevel Plasma) Levels(
        Vessel v, bool cockpit, bool timeWarp)
    {
        if (timeWarp || v.Crashed)
            return (default, default, cockpit ? new SoundLevel(0.25, 1.0) : default, default);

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

        var cabin = cockpit ? new SoundLevel(0.25, 1.0) : default;
        return (engine, wind, cabin, plasma);
    }
}
