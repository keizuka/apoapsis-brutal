using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Game;
using Brutal.OpenAlApi;

namespace Apoapsis.Editor;

/// <summary>
/// Son du vol par OpenAL (Brutal.OpenAl) : quatre sources en boucle (moteurs,
/// vent, plasma, cabine) relatives à l'auditeur, dont le volume et la hauteur
/// suivent <see cref="SoundMix"/> avec un lissage d'un dixième de seconde.
/// La musique d'ambiance passe par <see cref="MusicPlayer"/>.
/// Sans périphérique audio (ou APOAPSIS_SON=0), tout est silencieusement désactivé.
/// </summary>
public sealed class FlightAudio : IDisposable
{
    private readonly Device? _device;
    private readonly Context? _context;
    private readonly (AlSource Source, AlBuffer Buffer, double Gain, double Pitch)[] _loops = [];
    private readonly MusicPlayer? _music;

    /// <summary>Annonces de la salle de contrôle : source unique, annonces mises en ondes gardées par identifiant.</summary>
    private AlSource _voice;
    private readonly Dictionary<string, AlBuffer> _callouts = [];

    public FlightAudio()
    {
        if (Environment.GetEnvironmentVariable("APOAPSIS_SON") == "0")
            return;
        try
        {
            _device = Alc.OpenDevice();
            _context = _device.CreateContext();
            _context.MakeCurrent();

            var kinds = Enum.GetValues<SoundLoop>();
            _loops = new (AlSource, AlBuffer, double, double)[kinds.Length];
            foreach (var kind in kinds)
            {
                var pcm = SoundSynth.Generate(kind);
                var buffer = Al.GenBuffer();
                buffer.SetData(AlFormat.Mono16, MemoryMarshal.AsBytes(pcm.AsSpan()), SoundSynth.SampleRate);
                var source = Al.GenSource();
                source.Buffer = buffer;
                source.Looping = true;
                source.SourceRelative = true;
                source.Gain = 0f;
                source.Play();
                _loops[(int)kind] = (source, buffer, 0.0, 1.0);
            }
            _voice = Al.GenSource();
            _voice.SourceRelative = true;
            _music = new MusicPlayer();
            Console.WriteLine($"[son] OpenAL : {_device.Specifier}");
            LoadSettings();
        }
        catch (Exception e)
        {
            Console.WriteLine($"[son] désactivé : {e.Message}");
            _loops = [];
        }
    }

    private double _volume = 1.0;

    /// <summary>Volume général (0..1), appliqué à l'auditeur.</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0, 1.0);
            if (_loops.Length > 0)
                Al.Listener.Gain = (float)_volume;
        }
    }

    /// <summary>Volume de la musique (0..1).</summary>
    public double MusicVolume
    {
        get => _music?.Volume ?? 0.0;
        set
        {
            if (_music is not null)
                _music.Volume = value;
        }
    }

    /// <summary>Volumes enregistrés : <see cref="Apoapsis.Core.DataPaths.UserConfig"/>/apoapsis-brutal/son.json.</summary>
    private static string SettingsPath =>
        Path.Combine(Apoapsis.Core.DataPaths.UserConfig, "apoapsis-brutal", "son.json");

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath) || JsonNode.Parse(File.ReadAllText(SettingsPath)) is not JsonObject json)
                return;
            if (json["volume"]?.GetValueKind() == JsonValueKind.Number)
                Volume = (double)json["volume"]!;
            if (json["musique"]?.GetValueKind() == JsonValueKind.Number)
                MusicVolume = (double)json["musique"]!;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[son] réglages illisibles ({e.Message}) : valeurs par défaut");
        }
    }

    public void SaveSettings()
    {
        var json = new JsonObject { ["volume"] = Volume, ["musique"] = MusicVolume };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[son] réglages non enregistrés : {e.Message}");
        }
    }

    public void Update(Apoapsis.Game.Game game, bool cockpit, double dt)
    {
        if (_loops.Length == 0)
            return;
        _music?.Update(Music.Track(game), dt);

        var flight = game.View == ViewMode.Flight || game.View == ViewMode.Map;
        var warp = game.Paused || game.System.WarpIndex > 0;
        var (engine, wind, cabin, plasma, radio, shuttle, inside) = SoundMix.Levels(game.Vessel, cockpit, warp);
        if (!flight)
            (engine, wind, cabin, plasma, radio, shuttle, inside) = (default, default, default, default, default, default, default);

        var k = 1.0 - Math.Exp(-dt / 0.1);
        Apply(SoundLoop.Engine, engine, k);
        Apply(SoundLoop.Wind, wind, k);
        Apply(SoundLoop.Cabin, cabin, k);
        Apply(SoundLoop.Plasma, plasma, k);
        Apply(SoundLoop.Radio, radio, k);
        Apply(SoundLoop.Shuttle, shuttle, k);
        Apply(SoundLoop.EngineInside, inside, k);
        // Salle de contrôle du centre spatial (dedans ou assis).
        var room = flight ? game.ControlRoomPresence() : 0.0;
        Apply(SoundLoop.ControlRoom, new SoundLevel(0.35 * room, 1.0), k);
        // Trains proches : roulement (hauteur suivant la vitesse) et freins qui crissent ; muets en accéléré.
        var (rolling, squeal, speed) = flight && !warp ? game.TrainSound() : default;
        Apply(SoundLoop.Rails, new SoundLevel(0.5 * rolling, 0.6 + speed / 25.0), k);
        Apply(SoundLoop.TrainBrake, new SoundLevel(0.22 * squeal, 1.0), k);
        // Balise de l'ILS survolée en approche.
        var marker = flight && !warp ? game.Approach()?.Marker : null;
        Apply(SoundLoop.MarkerOuter, new SoundLevel(marker == "OM" ? 0.18 : 0.0, 1.0), 1.0);
        Apply(SoundLoop.MarkerMiddle, new SoundLevel(marker == "MM" ? 0.18 : 0.0, 1.0), 1.0);
        Apply(SoundLoop.MarkerInner, new SoundLevel(marker == "IM" ? 0.15 : 0.0, 1.0), 1.0);
        PlayCallouts(game, flight, room, cockpit);
    }

    /// <summary>
    /// Annonce suivante quand la précédente est finie : forte dans la salle de contrôle, à la radio
    /// (plus bas) en vol ; hors du vol et de la salle, les annonces en attente sont oubliées.
    /// </summary>
    private void PlayCallouts(Apoapsis.Game.Game game, bool flight, double room, bool cockpit)
    {
        if (!flight)
        {
            game.PendingCallouts.Clear();
            return;
        }
        if (_voice.State == AlSourceState.Playing || game.PendingCallouts.Count == 0)
            return;
        var id = game.PendingCallouts.Dequeue();
        if (!_callouts.TryGetValue(id, out var buffer))
        {
            var (voice, rate) = LoadVoice(id) ?? (null, 22050);
            var pcm = CalloutAudio.Compose(voice, rate);
            buffer = Al.GenBuffer();
            buffer.SetData(AlFormat.Mono16, MemoryMarshal.AsBytes(pcm.AsSpan()), rate);
            _callouts[id] = buffer;
        }
        _voice.Stop();
        _voice.Buffer = buffer;
        _voice.Gain = (float)Math.Max(room, cockpit ? 0.6 : 0.4);
        _voice.Play();
    }

    /// <summary>Voix enregistrée de l'annonce (ressource annonces/&lt;id&gt;.wav), ou null.</summary>
    private static (short[]? Samples, int Rate)? LoadVoice(string id)
    {
        using var stream = typeof(FlightAudio).Assembly.GetManifestResourceStream($"annonces/{id}.wav");
        if (stream is null)
            return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return CalloutAudio.ReadWav(memory.ToArray()) is { } wav ? (wav.Samples, wav.Rate) : null;
    }

    private void Apply(SoundLoop kind, SoundLevel level, double k)
    {
        ref var loop = ref _loops[(int)kind];
        loop.Gain += (level.Gain - loop.Gain) * k;
        loop.Pitch += (Math.Max(level.Pitch, 0.5) - loop.Pitch) * k;
        loop.Source.Gain = (float)Math.Clamp(loop.Gain, 0.0, 1.0);
        loop.Source.Pitch = (float)Math.Clamp(loop.Pitch, 0.5, 2.0);
    }

    public void Dispose()
    {
        _music?.Dispose();
        if (_loops.Length > 0)
        {
            _voice.Stop();
            _voice.Delete();
            foreach (var b in _callouts.Values)
                b.Delete();
        }
        foreach (var (source, buffer, _, _) in _loops)
        {
            source.Stop();
            source.Delete();
            buffer.Delete();
        }
        if (_context is not null)
        {
            Context.MakeCurrent(null);
            _context.Dispose();
        }
        _device?.Dispose();
    }
}
