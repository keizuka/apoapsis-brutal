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
        // Salle de contrôle : celle du centre spatial (dedans ou assis), ou la salle d'origine.
        var room = game.View == ViewMode.MissionControl ? 1.0 : flight ? game.ControlRoomPresence() : 0.0;
        Apply(SoundLoop.ControlRoom, new SoundLevel(0.35 * room, 1.0), k);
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
