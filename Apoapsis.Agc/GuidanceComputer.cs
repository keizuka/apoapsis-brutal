namespace Apoapsis.Agc;

/// <summary>
/// Ordinateur de guidage Apollo émulé (yaAGC, Virtual AGC) exécutant une
/// vraie corde (Luminary099 = LM d'Apollo 11, Comanche055 = CM).
///
/// L'AGC avance par <see cref="Run"/> au rythme du jeu (1 MCT = 11,7 µs).
/// Ses sorties de canaux mettent à jour <see cref="Dsky"/> et sont aussi
/// transmises à <see cref="ChannelOutput"/> (moteurs, RCS, IMU…).
/// Pas thread-safe : un AGC = un thread. yaAGC garde quelques globales
/// (CM/LM, main de commande) : un seul type d'AGC par processus.
/// </summary>
public sealed unsafe class GuidanceComputer : IDisposable
{
    /// <summary>Durée d'un cycle mémoire (MCT) : 12 / 1,024 MHz.</summary>
    public const double MctSeconds = 12.0 / 1_024_000.0;

    private nint _handle;
    private double _pending;

    public Dsky Dsky { get; } = new();

    /// <summary>Toutes les sorties de canaux (canal, valeur), après mise à jour du DSKY.</summary>
    public event Action<int, int>? ChannelOutput;

    public bool IsCommandModule { get; }

    private GuidanceComputer(nint handle, bool cm)
    {
        _handle = handle;
        IsCommandModule = cm;
    }

    /// <summary>Charge une corde (.bin). Lève si libyaagc.so ou la corde manque.</summary>
    public static GuidanceComputer Load(string ropePath, bool commandModule = false)
    {
        if (!File.Exists(ropePath))
            throw new FileNotFoundException("Corde AGC introuvable (tools/setup_agc.sh)", ropePath);
        var h = Native.agcb_create(ropePath, commandModule ? 1 : 0);
        if (h == 0)
            throw new InvalidOperationException($"yaAGC n'a pas pu charger {ropePath}");
        return new GuidanceComputer(h, commandModule);
    }

    /// <summary>Dossier data/agc, cherché en remontant depuis l'exécutable puis dans le paquet de données.</summary>
    public static string? FindRopeDirectory()
    {
        foreach (var root in Apoapsis.Core.DataPaths.Roots())
        {
            var candidate = Path.Combine(root, "agc");
            if (Directory.Exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>Luminary099 (LM) ou Comanche055 (CM) depuis data/agc ; null s'il manque quelque chose.</summary>
    public static GuidanceComputer? TryLoadApollo11(bool commandModule = false)
    {
        try
        {
            var dir = FindRopeDirectory();
            return dir is null ? null : Load(Path.Combine(dir, commandModule ? "Comanche055.bin" : "Luminary099.bin"), commandModule);
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Fait avancer l'AGC de <paramref name="seconds"/> secondes de temps simulé.</summary>
    public void Run(double seconds)
    {
        _pending += seconds / MctSeconds;
        var n = (int)Math.Min(_pending, int.MaxValue);
        _pending -= n;
        // Par tranches, pour que la file de sorties (4096) ne déborde pas.
        while (n > 0)
        {
            var chunk = Math.Min(n, 2000);
            Native.agcb_step(Handle, chunk);
            n -= chunk;
            DrainOutputs();
        }
        Dsky.Advance(seconds);
    }

    private void DrainOutputs()
    {
        int ch, val;
        while (Native.agcb_poll_output(Handle, &ch, &val) != 0)
        {
            Dsky.Apply(ch, val);
            ChannelOutput?.Invoke(ch, val);
        }
    }

    /// <summary>Appui sur une touche du DSKY (PRO : appui seulement, cf. <see cref="ReleasePro"/>).</summary>
    public void Press(DskyKey key)
    {
        if (key == DskyKey.Pro)
            Native.agcb_pro(Handle, 1);
        else
            Native.agcb_key(Handle, (int)key);
    }

    public void ReleasePro() => Native.agcb_pro(Handle, 0);

    /// <summary>
    /// Tape une séquence DSKY (« V35E », « V16N36E », « V37E63E »…) en laissant
    /// <paramref name="gap"/> secondes à l'AGC entre deux touches.
    /// V/N/E/C/R/+/− et chiffres ; P = PRO, K = KEY REL.
    /// </summary>
    public void Type(string keys, double gap = 0.2)
    {
        foreach (var c in keys.ToUpperInvariant())
        {
            DskyKey? k = c switch
            {
                >= '1' and <= '9' => (DskyKey)(c - '0'),
                '0' => DskyKey.D0,
                'V' => DskyKey.Verb,
                'N' => DskyKey.Noun,
                'E' => DskyKey.Enter,
                'C' => DskyKey.Clear,
                'R' => DskyKey.Reset,
                'K' => DskyKey.KeyRel,
                '+' => DskyKey.Plus,
                '-' => DskyKey.Minus,
                'P' => DskyKey.Pro,
                _ => null,
            };
            if (k is null)
                continue;
            Press(k.Value);
            Run(gap);
            if (k == DskyKey.Pro)
            {
                ReleasePro();
                Run(gap);
            }
        }
    }

    public void WriteInput(int channel, int value, int mask = 0x7fff) => Native.agcb_write_input(Handle, channel, value, mask);
    public int ReadChannel(int channel) => Native.agcb_read_channel(Handle, channel);

    /// <summary>Impulsion sur un compteur (PIPA, CDU…) : la voie par laquelle l'IMU parle à l'AGC.</summary>
    public void PulseCounter(int counter, int type) => Native.agcb_counter(Handle, counter, type);

    public int ReadErasable(int bank, int address) => Native.agcb_read_erasable(Handle, bank, address);
    public void WriteErasable(int bank, int address, int value) => Native.agcb_write_erasable(Handle, bank, address, value);

    /// <summary>Mot de liaison montante (comme Houston qui envoie un état vecteur).</summary>
    public void Uplink(int word) => Native.agcb_uplink(Handle, word);

    private nint Handle => _handle != 0 ? _handle : throw new ObjectDisposedException(nameof(GuidanceComputer));

    public void Dispose()
    {
        if (_handle != 0)
        {
            Native.agcb_destroy(_handle);
            _handle = 0;
        }
    }
}
