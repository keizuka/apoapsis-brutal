namespace Apoapsis.Game;

/// <summary>
/// Mise en ondes des annonces : bip Quindar d'ouverture (2 525 Hz), voix passée dans une bande
/// radio (300 à 3 000 Hz) avec un léger souffle, bip de fermeture (2 475 Hz). Sans voix
/// enregistrée, seuls les bips passent (le texte est au journal).
/// </summary>
public static class CalloutAudio
{
    /// <summary>Lit un WAV PCM 16 bits mono : échantillons et fréquence, ou null.</summary>
    public static (short[] Samples, int Rate)? ReadWav(byte[] data)
    {
        if (data.Length < 44 || data[0] != 'R' || data[1] != 'I' || data[8] != 'W')
            return null;
        var rate = 22050;
        var bits = 16;
        var channels = 1;
        for (var at = 12; at + 8 <= data.Length;)
        {
            var id = System.Text.Encoding.ASCII.GetString(data, at, 4);
            var size = BitConverter.ToInt32(data, at + 4);
            var body = at + 8;
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(data, body + 2);
                rate = BitConverter.ToInt32(data, body + 4);
                bits = BitConverter.ToInt16(data, body + 14);
            }
            else if (id == "data")
            {
                if (bits != 16)
                    return null;
                size = size <= 0 || body + size > data.Length ? data.Length - body : size;
                var samples = new short[size / 2 / channels];
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = BitConverter.ToInt16(data, body + i * 2 * channels);
                return (samples, rate);
            }
            at = body + Math.Max(size, 0) + (size & 1);
        }
        return null;
    }

    /// <summary>Annonce complète prête à jouer (PCM 16 bits mono à <paramref name="rate"/>).</summary>
    public static short[] Compose(short[]? voice, int rate, int seed = 7)
    {
        var rng = new Random(seed);
        var output = new List<double>();
        void Tone(double freq, double seconds)
        {
            var n = (int)(seconds * rate);
            for (var i = 0; i < n; i++)
            {
                var edge = Math.Min(1.0, Math.Min(i, n - i) / (0.005 * rate));
                output.Add(0.35 * edge * Math.Sin(2.0 * Math.PI * freq * i / rate));
            }
        }
        void Silence(double seconds) => output.AddRange(Enumerable.Repeat(0.0, (int)(seconds * rate)));

        Tone(2525.0, 0.25);
        Silence(0.08);
        if (voice is { Length: > 0 })
        {
            // Bande radio : passe-haut 300 Hz puis passe-bas 3 kHz (premier ordre), un peu saturée, et du souffle.
            var hp = Math.Exp(-2.0 * Math.PI * 300.0 / rate);
            var lp = 1.0 - Math.Exp(-2.0 * Math.PI * 3000.0 / rate);
            double prevIn = 0.0, high = 0.0, low = 0.0;
            foreach (var s in voice)
            {
                var x = s / 32768.0;
                high = hp * (high + x - prevIn);
                prevIn = x;
                low += (high - low) * lp;
                output.Add(Math.Tanh(low * 2.2) * 0.8 + (rng.NextDouble() * 2.0 - 1.0) * 0.015);
            }
        }
        Silence(0.08);
        Tone(2475.0, 0.25);

        var peak = Math.Max(output.Max(Math.Abs), 1e-9);
        var scale = 0.85 * short.MaxValue / peak;
        return [.. output.Select(x => (short)Math.Round(x * scale))];
    }
}
