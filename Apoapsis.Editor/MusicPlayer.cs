using System.Runtime.InteropServices;
using Brutal.OpenAlApi;

namespace Apoapsis.Editor;

/// <summary>
/// Musique d'ambiance : un morceau Ogg (data/music) décodé en arrière-plan par NVorbis,
/// joué en boucle sur une source OpenAL ; au changement de morceau, fondu enchaîné
/// de <see cref="FadeSeconds"/> entre l'ancienne source et la nouvelle.
/// </summary>
public sealed class MusicPlayer : IDisposable
{
    private const double FadeSeconds = 3.0;

    private sealed class Playing(string track, AlSource source, AlBuffer buffer)
    {
        public readonly string Track = track;
        public readonly AlSource Source = source;
        public readonly AlBuffer Buffer = buffer;
        public double Fade;
    }

    private readonly List<Playing> _playing = [];
    private string? _wanted;
    private string? _loadingTrack;
    private Task<(short[] Pcm, int Channels, int Rate)?>? _loading;
    private double _volume = 0.6;

    /// <summary>Volume de la musique (0..1), sous le volume général de l'auditeur.</summary>
    public double Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0.0, 1.0);
    }

    public void Update(string? track, double dt)
    {
        if (track != _wanted)
            _wanted = track;

        var current = _playing.LastOrDefault();
        if (_wanted is not null && current?.Track != _wanted && _loadingTrack != _wanted)
        {
            _loadingTrack = _wanted;
            var path = Apoapsis.Game.Music.PathOf(_wanted);
            _loading = path is null ? null : Task.Run(() => Decode(path));
        }

        if (_loading is { IsCompleted: true } done)
        {
            var name = _loadingTrack!;
            _loading = null;
            _loadingTrack = null;
            if (done.Result is { } pcm && name == _wanted)
                Start(name, pcm.Pcm, pcm.Channels, pcm.Rate);
        }

        // Le dernier morceau monte jusqu'au volume voulu (s'il est encore voulu), les autres s'éteignent.
        var step = dt / FadeSeconds;
        for (var i = _playing.Count - 1; i >= 0; i--)
        {
            var p = _playing[i];
            var up = i == _playing.Count - 1 && p.Track == _wanted;
            p.Fade = Math.Clamp(p.Fade + (up ? step : -step), 0.0, 1.0);
            p.Source.Gain = (float)(p.Fade * _volume);
            if (!up && p.Fade <= 0.0)
            {
                p.Source.Stop();
                p.Source.Delete();
                p.Buffer.Delete();
                _playing.RemoveAt(i);
            }
        }
    }

    private void Start(string track, short[] pcm, int channels, int rate)
    {
        var buffer = Al.GenBuffer();
        buffer.SetData(channels == 1 ? AlFormat.Mono16 : AlFormat.Stereo16, MemoryMarshal.AsBytes(pcm.AsSpan()), rate);
        var source = Al.GenSource();
        source.Buffer = buffer;
        source.Looping = true;
        source.SourceRelative = true;
        source.Gain = 0f;
        source.Play();
        _playing.Add(new Playing(track, source, buffer));
    }

    private static (short[] Pcm, int Channels, int Rate)? Decode(string path)
    {
        try
        {
            using var reader = new NVorbis.VorbisReader(path);
            var channels = Math.Min(reader.Channels, 2);
            var samples = new List<short>((int)Math.Min(reader.TotalSamples * channels, int.MaxValue));
            var block = new float[4096 * reader.Channels];
            int read;
            while ((read = reader.ReadSamples(block, 0, block.Length)) > 0)
                for (var i = 0; i < read; i += reader.Channels)
                    for (var c = 0; c < channels; c++)
                        samples.Add((short)(Math.Clamp(block[i + c], -1f, 1f) * short.MaxValue));
            return (samples.ToArray(), channels, reader.SampleRate);
        }
        catch (Exception e)
        {
            Console.WriteLine($"[musique] {Path.GetFileName(path)} illisible : {e.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var p in _playing)
        {
            p.Source.Stop();
            p.Source.Delete();
            p.Buffer.Delete();
        }
        _playing.Clear();
    }
}
