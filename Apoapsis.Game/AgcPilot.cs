using Apoapsis.Agc;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Relie l'ordinateur de guidage Apollo au vaisseau.
///
/// Sorties de l'AGC décodées (numéros de canaux en octal, d'après l'en-tête de
/// Luminary099) :
///   005 PYJETS   : jets de tangage et de lacet (8 bits) ;
///   006 ROLLJETS : jets de roulis (8 bits) ;
///   014 CHAN14   : bit 4 = activation du moteur de descente ;
///   055 THRUST   : commande d'ouverture du moteur (15 bits).
///
/// Entrées : l'horloge de l'AGC avance avec le jeu, à vitesse réelle seulement
/// (au-delà de ×1 le temps simulé dépasse ce que l'émulateur peut suivre) ;
/// l'attitude du vaisseau lui est envoyée par impulsions CDU, comme l'IMU
/// (X = tangage, Y = lacet, Z = roulis, 16 384 impulsions par tour).
///
/// Le décodage des jets est volontairement simplifié : moitié basse du mot =
/// sens positif, moitié haute = sens négatif. Le but est que l'AGC pilote
/// réellement le vaisseau, pas de reproduire le câblage des 16 propulseurs.
/// </summary>
public sealed class AgcPilot : IDisposable
{
    /// <summary>Canaux AGC (valeurs décimales des numéros octaux).</summary>
    public const int ChannelPyjets = 5;      // 0005 octal
    public const int ChannelRollJets = 6;    // 0006 octal
    public const int ChannelDsal = 9;        // 0011 octal (DSALMOUT)
    public const int ChannelChan14 = 12;     // 0014 octal
    public const int ChannelThrust = 45;     // 0055 octal

    /// <summary>Résolution des compteurs CDU : 2^14 impulsions par tour.</summary>
    public const int CountsPerTurn = 16384;

    /// <summary>Pleine ouverture supposée de la commande moteur (canal 055).</summary>
    private const double FullThrottleWord = 8192.0;

    /// <summary>Impulsions CDU envoyées au plus par axe et par frame (anti-à-coup).</summary>
    private const int MaxPulsesPerFrame = 300;

    private readonly GuidanceComputer _agc;
    private readonly Dictionary<int, int> _outputs = [];

    private double _cduX, _cduY, _cduZ;

    private AgcPilot(GuidanceComputer agc)
    {
        _agc = agc;
        _agc.ChannelOutput += (channel, value) => _outputs[channel] = value;
    }

    /// <summary>Charge Luminary099 (ou Comanche055) ; null si CSPICE/yaAGC ou la corde manque.</summary>
    public static AgcPilot? TryCreate(bool commandModule = false)
    {
        var agc = GuidanceComputer.TryLoadApollo11(commandModule);
        return agc is null ? null : new AgcPilot(agc) { CommandModule = commandModule };
    }

    /// <summary>Corde du module de commande (Comanche055) plutôt que du LM (Luminary099).</summary>
    public bool CommandModule { get; private init; }

    public GuidanceComputer Computer => _agc;

    /// <summary>L'AGC a la main : ses canaux remplacent les commandes du joueur.</summary>
    public bool Engaged { get; set; }

    /// <summary>Commande d'ouverture du moteur, 0..1.</summary>
    public double DpsThrottle { get; private set; }

    /// <summary>Le moteur est alimenté (bit 4 du canal 014).</summary>
    public bool DpsDriveOn { get; private set; }

    /// <summary>Couple demandé par les jets, dans le repère du vaisseau (tangage, roulis, lacet).</summary>
    public DVec3 Jets { get; private set; }

    /// <summary>Dernier canal moteur reçu, pour l'affichage.</summary>
    public int LastThrustWord { get; private set; }

    /// <summary>Vrai si l'horloge de l'AGC tourne (warp ×1).</summary>
    public bool ClockRunning { get; private set; }

    /// <summary>Touche du DSKY pressée (clavier 3D, fenêtre DSKY) : suivi des procédures.</summary>
    public event Action<DskyKey>? KeyPressed;

    public void Press(DskyKey key)
    {
        _agc.Press(key);
        _agc.Run(0.05);
        KeyPressed?.Invoke(key);
    }

    /// <summary>PRO est un contact momentané : appui, un court instant, relâchement.</summary>
    public void PressPro()
    {
        _agc.Press(DskyKey.Pro);
        _agc.Run(0.05);
        _agc.ReleasePro();
        KeyPressed?.Invoke(DskyKey.Pro);
    }

    /// <summary>Tape une séquence (« V16N65E ») comme au clavier du DSKY.</summary>
    public void Type(string keys) => _agc.Type(keys);

    /// <summary>Avance l'AGC, décode ses canaux et applique la commande au vaisseau.</summary>
    public void Update(Vessel vessel, double dt, double warp)
    {
        if (warp <= 1.0 && dt > 0.0)
        {
            var slice = Math.Min(dt, 0.1);
            _agc.Run(slice);
            FeedImu(vessel, slice);
            ClockRunning = true;
            TypeQueued(slice);
        }
        else
        {
            ClockRunning = false;
        }

        Decode();

        if (!Engaged)
            return;

        vessel.RcsOn = true;
        vessel.SasOn = false;
        vessel.UserControl = Jets;
        vessel.Throttle = CommandModule ? (SpsOn ? 1.0 : 0.0) : DpsDriveOn ? DpsThrottle : 0.0;
    }

    /// <summary>Décode les dernières sorties de canaux (indépendant du temps).</summary>
    private void Decode()
    {
        var py = _outputs.GetValueOrDefault(ChannelPyjets);
        var roll = _outputs.GetValueOrDefault(ChannelRollJets);
        var chan14 = _outputs.GetValueOrDefault(ChannelChan14);
        var thrust = _outputs.GetValueOrDefault(ChannelThrust);

        LastThrustWord = thrust;
        // CSM (Comanche) : canal 011 bit 13 = ordre d'allumage du SPS.
        SpsOn = CommandModule && (_outputs.GetValueOrDefault(ChannelDsal) & 0x1000) != 0;
        DpsDriveOn = IsEngineDriven(chan14);
        DpsThrottle = ThrottleFrom(thrust);
        Jets = JetsFrom(py, roll);
    }

    /// <summary>Ordre d'allumage du SPS donné par l'ordinateur du CSM (P40).</summary>
    public bool SpsOn { get; private set; }

    private readonly Queue<char> _typed = new();
    private double _typeWait;

    /// <summary>
    /// Frappe différée (« V37E30E_V25E… ») : une touche toutes les 0,25 s d'horloge AGC, « _ »
    /// attend une seconde (le programme change d'affichage). Sert aux chargements par le sol.
    /// </summary>
    public void Queue(string keys)
    {
        foreach (var c in keys)
            _typed.Enqueue(c);
    }

    public bool Typing => _typed.Count > 0;

    private void TypeQueued(double dt)
    {
        _typeWait -= dt;
        while (_typeWait <= 0.0 && _typed.TryDequeue(out var c))
        {
            if (c == '_')
            {
                _typeWait = 1.0;
                break;
            }
            DskyKey? k = c switch
            {
                >= '1' and <= '9' => (DskyKey)(c - '0'), '0' => DskyKey.D0, 'V' => DskyKey.Verb, 'N' => DskyKey.Noun,
                'E' => DskyKey.Enter, 'C' => DskyKey.Clear, 'R' => DskyKey.Reset, 'K' => DskyKey.KeyRel,
                '+' => DskyKey.Plus, '-' => DskyKey.Minus, 'P' => DskyKey.Pro, _ => null,
            };
            if (k == DskyKey.Pro)
                PressPro();
            else if (k is { } key)
                Press(key);
            _typeWait = 0.25;
        }
    }

    /// <summary>Horloge de l'AGC (TIME2:TIME1, centièmes de seconde depuis le démarrage).</summary>
    public long ClockCentiseconds => _agc.ReadErasable(0, 20) * 16384L + _agc.ReadErasable(0, 21);

    /// <summary>Bit 4 du canal 014 : le circuit de poussée du moteur de descente est alimenté.</summary>
    public static bool IsEngineDriven(int chan14) => (chan14 & 0x8) != 0;

    /// <summary>Commande d'ouverture du moteur (canal 055, mot 15 bits signé).</summary>
    public static double ThrottleFrom(int thrustWord) =>
        Math.Clamp(Math.Abs((short)thrustWord) / FullThrottleWord, 0.0, 1.0);

    /// <summary>
    /// Jets → couple local (tangage, roulis, lacet). Moitié basse du mot = sens
    /// positif, moitié haute = sens négatif (câblage simplifié).
    /// </summary>
    public static DVec3 JetsFrom(int pyjets, int rolljets)
    {
        double Bit(int value, int mask) => (value & mask) != 0 ? 1.0 : 0.0;

        return new DVec3(
            Bit(pyjets, 0x3) - Bit(pyjets, 0xC),
            Bit(rolljets, 0xF) - Bit(rolljets, 0xF0),
            Bit(pyjets, 0x30) - Bit(pyjets, 0xC0));
    }

    /// <summary>Envoie la rotation du vaisseau à l'IMU sous forme d'impulsions CDU.</summary>
    private void FeedImu(Vessel vessel, double dt)
    {
        var w = vessel.AngularVelocity; // local : X tangage, Y roulis, Z lacet
        var scale = CountsPerTurn / (2.0 * Math.PI) * dt;

        _cduX += w.X * scale;
        _cduY += w.Z * scale; // CDUY = lacet
        _cduZ += w.Y * scale; // CDUZ = roulis

        Pulse(26, ref _cduX); // 032 octal
        Pulse(27, ref _cduY); // 033 octal
        Pulse(28, ref _cduZ); // 034 octal
    }

    private void Pulse(int counter, ref double pending)
    {
        var n = (int)pending;
        if (n == 0)
            return;

        pending -= n;
        var type = n > 0 ? 1 : 3; // PCDU (+) ou MCDU (−)
        var count = Math.Min(Math.Abs(n), MaxPulsesPerFrame);
        for (var i = 0; i < count; i++)
            _agc.PulseCounter(counter, type);
    }

    public void Dispose() => _agc.Dispose();
}
