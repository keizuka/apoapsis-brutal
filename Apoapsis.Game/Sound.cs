using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Boucles sonores générées au lancement (aucun fichier audio).</summary>
public enum SoundLoop { Engine, Wind, Cabin, Plasma, Radio, Shuttle, EngineInside, ControlRoom, Rails, TrainBrake, MarkerOuter, MarkerMiddle, MarkerInner }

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
            case SoundLoop.EngineInside:
            {
                // Moteurs entendus de l'intérieur : seulement le grondement grave transmis
                // par la structure (bruit brun filtré deux fois), sans le souffle aigu.
                double brown = 0.0, lp = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    brown = brown * 0.996 + White() * 0.05;
                    lp += (brown - lp) * 0.02;
                    var throb = 1.0 + 0.2 * Math.Sin(2.0 * Math.PI * 6.0 * t);
                    raw[i] = lp * throb + 0.08 * Math.Sin(2.0 * Math.PI * 32.0 * t);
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
                // Poste de pilotage de la navette : ventilation (bruit doux, sans aigus),
                // ronflement de l'avionique (400 Hz) et sifflement discret des APU. Les
                // fréquences tombent juste sur la durée de la boucle : raccord sans clic.
                double fan = 0.0, fan2 = 0.0, apuPhase = 0.0;
                for (var i = 0; i < raw.Length; i++)
                {
                    var t = (double)i / SampleRate;
                    fan += (White() - fan) * 0.04;
                    fan2 += (fan - fan2) * 0.04;
                    apuPhase += 2.0 * Math.PI * (1800.0 + 6.0 * Math.Sin(2.0 * Math.PI * 0.5 * t)) / SampleRate;
                    raw[i] = 0.12 * Math.Sin(2.0 * Math.PI * 400.0 * t)
                             + 0.04 * Math.Sin(2.0 * Math.PI * 800.0 * t)
                             + 0.12 * Math.Sin(2.0 * Math.PI * 120.0 * t)
                             + fan2 * 2.2 + 0.025 * Math.Sin(apuPhase);
                }
                break;
            }
        }

        if (loop == SoundLoop.ControlRoom)
        {
            // Salle de contrôle : ventilation douce, bips de consoles, claviers, et bribes de
            // voix à la radio (bruit passe-bande haché au rythme des syllabes, de loin en loin).
            double fan = 0.0, fan2 = 0.0, low = 0.0, band = 0.0;
            var beepUntil = -1;
            var beepFreq = 1000.0;
            var talk = 0.0;
            var talking = false;
            for (var i = 0; i < raw.Length; i++)
            {
                var t = (double)i / SampleRate;
                fan += (White() - fan) * 0.03;
                fan2 += (fan - fan2) * 0.03;
                var sample = fan2 * 2.0;
                if (beepUntil < i && rng.NextDouble() < 0.00002)
                    (beepUntil, beepFreq) = (i + (int)(SampleRate * 0.09), rng.NextDouble() < 0.5 ? 1200.0 : 1800.0);
                if (i < beepUntil)
                    sample += 0.12 * Math.Sin(2.0 * Math.PI * beepFreq * t);
                if (rng.NextDouble() < 0.00012)
                    sample += White() * 0.35; // touche de clavier
                if (rng.NextDouble() < 0.00003)
                    talking = !talking;
                talk += ((talking ? 1.0 : 0.0) - talk) * 0.0005;
                var high = White() - low - band * 0.5;
                band += 0.12 * high;
                low += 0.12 * band;
                var syllables = Math.Max(0.0, Math.Sin(2.0 * Math.PI * 4.3 * t) * Math.Sin(2.0 * Math.PI * 0.7 * t));
                raw[i] = sample + band * 0.35 * talk * syllables;
            }
        }

        if (loop == SoundLoop.Rails)
        {
            // Roulement d'un train : grondement sourd et claquements des joints de rail (deux essieux
            // d'un bogie, toutes les 0,8 s à la hauteur nominale ; la hauteur suit la vitesse).
            double brown = 0.0, ring = 0.0, ringV = 0.0;
            for (var i = 0; i < raw.Length; i++)
            {
                var t = (double)i / SampleRate;
                brown = brown * 0.996 + White() * 0.05;
                var phase = t % 0.8;
                var clack = phase < 0.012 || (phase > 0.16 && phase < 0.172) ? White() * 0.9 : 0.0;
                // Résonance métallique brève après chaque claquement.
                ringV += (clack - ring) * 0.02 - ringV * 0.01;
                ring += ringV;
                raw[i] = brown * 1.6 + clack * 0.5 + ring * 0.6;
            }
        }

        if (loop == SoundLoop.TrainBrake)
        {
            // Crissement des freins : bruit passe-bande étroit vers 3,2 kHz dont la fréquence ondule.
            double low = 0.0, band = 0.0;
            for (var i = 0; i < raw.Length; i++)
            {
                var t = (double)i / SampleRate;
                var f = 3200.0 + 180.0 * Math.Sin(2.0 * Math.PI * 0.9 * t) + 60.0 * Math.Sin(2.0 * Math.PI * 5.3 * t);
                var k = 2.0 * Math.Sin(Math.PI * f / SampleRate);
                var high = White() - low - band * 0.04;
                band += k * high;
                low += k * band;
                raw[i] = band * (0.7 + 0.3 * Math.Sin(2.0 * Math.PI * 0.37 * t)) + 0.3 * Math.Sin(2.0 * Math.PI * f * t) * 0.2;
            }
        }

        if (loop is SoundLoop.MarkerOuter or SoundLoop.MarkerMiddle or SoundLoop.MarkerInner)
        {
            // Balises de l'ILS : extérieure 400 Hz en traits (2 par seconde), médiane 1 300 Hz point-trait,
            // intérieure 3 000 Hz en points (6 par seconde). Motifs qui tombent juste sur la boucle de 4 s.
            var (freq, period) = loop switch
            {
                SoundLoop.MarkerOuter => (400.0, 0.5),
                SoundLoop.MarkerMiddle => (1300.0, 0.8),
                _ => (3000.0, 1.0 / 6.0),
            };
            for (var i = 0; i < raw.Length; i++)
            {
                var t = (double)i / SampleRate;
                var phase = t % period;
                var on = loop switch
                {
                    SoundLoop.MarkerOuter => phase < 0.375,
                    SoundLoop.MarkerMiddle => phase < 0.1 || (phase > 0.2 && phase < 0.5),
                    _ => phase < period * 0.5,
                };
                raw[i] = on ? Math.Sin(2.0 * Math.PI * freq * t) : 0.0;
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
    public static (SoundLevel Engine, SoundLevel Wind, SoundLevel Cabin, SoundLevel Plasma, SoundLevel Radio, SoundLevel Shuttle, SoundLevel EngineInside) Levels(
        Vessel v, bool cockpit, bool timeWarp)
    {
        // Le poste de la navette a son ambiance à lui (à la place de celle des capsules).
        var shuttle = cockpit && v.Parts.Any(p => p.Module<CockpitModule>() is { Style: "navette" });
        var ambiance = cockpit && !shuttle ? new SoundLevel(0.25, 1.0) : default;
        var orbiter = shuttle ? new SoundLevel(0.3, 1.0) : default;
        if (timeWarp || v.Crashed)
            return (default, default, ambiance, default, default, orbiter, default);

        var thrust = v.Throttle > 0.0 ? v.AvailableThrust() * v.Throttle : 0.0;
        // Plus fort pour un gros lanceur : log de la poussée, 1 MN ≈ plein volume.
        var size = Math.Clamp(Math.Log10(1.0 + thrust / 1e3) / 3.0, 0.0, 1.0);
        var air = Math.Clamp(v.Density / 1.225, 0.0, 1.0);
        // En cabine : le grondement assourdi remplace le son extérieur (et ses aigus).
        var engineGain = size * (0.35 + 0.65 * air);
        var engine = cockpit ? default : new SoundLevel(engineGain, 0.8 + 0.35 * v.Throttle);
        var inside = cockpit ? new SoundLevel(engineGain * 0.8, 0.8 + 0.25 * v.Throttle) : default;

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
        return (engine, wind, ambiance, plasma, radio, orbiter, inside);
    }
}
