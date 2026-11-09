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
        if (agc is null)
            return null;
        if (commandModule)
        {
            // Canal 030 (entrées actives à 0) : ISS en marche (bit 9), température dans les
            // limites (bit 15). Sans demande de mise en route : initialisation des CDU, sans cage.
            agc.WriteInput(24, 0, 0x4100);
        }
        return new AgcPilot(agc) { CommandModule = commandModule };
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

    /// <summary>
    /// Touche du DSKY pressée par l'équipage (clavier 3D, fenêtre DSKY) : suivi des procédures.
    /// Les touches tapées par le sol (<see cref="Queue"/>) ne le déclenchent pas.
    /// </summary>
    public event Action<DskyKey>? KeyPressed;

    public void Press(DskyKey key)
    {
        PressKey(key);
        KeyPressed?.Invoke(key);
    }

    private void PressKey(DskyKey key)
    {
        _agc.Press(key);
        _agc.Run(0.05);
    }

    /// <summary>PRO est un contact momentané : appui, un court instant, relâchement.</summary>
    public void PressPro()
    {
        PressProKey();
        KeyPressed?.Invoke(DskyKey.Pro);
    }

    private void PressProKey()
    {
        // L'AGC lit le contact PRO toutes les ~120 ms (T4RUPT) : appui tenu 0,3 s.
        _agc.Press(DskyKey.Pro);
        _agc.Run(0.3);
        _agc.ReleasePro();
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
            if (CommandModule)
            {
                // Canal 030 bit 2 (actif à 0) : CM/SM SEPARATE, qui fait passer le CMC au
                // pilote automatique de rentrée (jets du CM).
                var separated = !vessel.Parts.Any(p => p.Id == "apollo_sm");
                _agc.WriteInput(24, separated ? 0 : 0x0002, 0x0002);
                FeedCsm(vessel, slice);
            }
            else
                FeedImu(vessel, slice);
            ClockRunning = true;
            TypeQueued(slice);
            if (_refsmmatPending && !Typing)
            {
                SetRefsmmatGood();
                _refsmmatPending = false;
            }
            if (_skipped > 0.0)
            {
                // Retour du temps accéléré : l'horloge de l'AGC rattrape le temps sauté.
                var cs = ClockCentiseconds + (long)(_skipped * 100.0);
                _agc.WriteErasable(0, 20, (int)(cs / 16384 & 0x3FFF));
                _agc.WriteErasable(0, 21, (int)(cs % 16384));
                _skipped = 0.0;
                ClockJumped = true;
            }
        }
        else
        {
            ClockRunning = false;
            _skipped += dt;
            _haveVelocity = false;
        }

        Decode();

        if (!Engaged)
            return;

        vessel.RcsOn = true;
        vessel.SasOn = false;
        vessel.UserControl = CommandModule ? CsmTorque(vessel, CsmJets) : Jets;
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

    // ------------------------------------------------------------------ CSM (Comanche055)
    //
    // Repère de référence de l'AGC (BRC) : X = X du jeu, Y = −Z, Z = Y (pôle). La plateforme
    // (« stable member ») est alignée sur ce repère : REFSMMAT = identité, chargée par le sol.
    // Axes du vaisseau (navigation base) : X vers l'apex (nez +Y du jeu), Y à droite (+X),
    // Z vers les pieds (−Z du jeu).

    public static DVec3 ToBrc(DVec3 g) => new(g.X, -g.Z, g.Y);

    private double _pipaX, _pipaY, _pipaZ;
    private DVec3 _lastVelocity;
    private bool _haveVelocity;

    /// <summary>
    /// Plateforme du CSM : angles de cardan absolus (CDUX extérieur, CDUY intérieur, CDUZ
    /// milieu), calculés comme CALCGA de Comanche ; accéléromètres (PIPA, 5,85 cm/s par
    /// impulsion) depuis la variation de vitesse non gravitationnelle.
    /// </summary>
    private void FeedCsm(Vessel vessel, double dt)
    {
        var xnb = ToBrc(vessel.Attitude.Rotate(DVec3.UnitY));
        var ynb = ToBrc(vessel.Attitude.Rotate(DVec3.UnitX));
        var znb = ToBrc(vessel.Attitude.Rotate(-DVec3.UnitZ));
        var (og, ig, mg) = GimbalAngles(xnb, ynb, znb);
        static int Counts(double a) => (int)Math.Round(a / (2.0 * Math.PI) * 32768.0) & 0x7FFF;
        _agc.WriteErasable(0, 26, Counts(og));
        _agc.WriteErasable(0, 27, Counts(ig));
        _agc.WriteErasable(0, 28, Counts(mg));

        // Accéléromètres : Δv mesuré = Δv total − gravité (repère de la plateforme).
        var v = vessel.Velocity;
        if (_haveVelocity && dt > 0.0)
        {
            var r = vessel.Position;
            var g = r * (-vessel.RefBody.Mu / Math.Pow(r.Length(), 3));
            var dv = ToBrc(v - _lastVelocity - g * dt);
            const double pulse = 0.0585;
            _pipaX += dv.X / pulse;
            _pipaY += dv.Y / pulse;
            _pipaZ += dv.Z / pulse;
            PipaPulses(31, ref _pipaX);
            PipaPulses(32, ref _pipaY);
            PipaPulses(33, ref _pipaZ);
        }
        (_lastVelocity, _haveVelocity) = (v, true);
    }

    private void PipaPulses(int counter, ref double pending)
    {
        var n = (int)pending;
        if (n == 0)
            return;
        pending -= n;
        for (var i = 0; i < Math.Min(Math.Abs(n), 2000); i++)
            _agc.PulseCounter(counter, n > 0 ? 0 : 2); // PINC / MINC
    }

    /// <summary>Angles de cardan (extérieur, intérieur, milieu) d'après CALCGA, plateforme = BRC.</summary>
    public static (double Outer, double Inner, double Middle) GimbalAngles(DVec3 xnb, DVec3 ynb, DVec3 znb)
    {
        DVec3 xsm = DVec3.UnitX, ysm = DVec3.UnitY, zsm = DVec3.UnitZ;
        var mga = xnb.Cross(ysm);
        mga = mga.LengthSquared() > 1e-12 ? mga.Normalized() : zsm;
        var og = Math.Atan2(mga.Dot(ynb), mga.Dot(znb));
        var mg = Math.Atan2(ysm.Dot(xnb), ysm.Dot(mga.Cross(xnb)));
        var ig = Math.Atan2(xsm.Dot(mga), zsm.Dot(mga));
        return (og, ig, mg);
    }

    /// <summary>
    /// Jets du CSM d'après les tables de Comanche (JET_SELECTION_LOGIC) : canal 5, bits 1 et 3
    /// tangage +, 2 et 4 tangage −, 5 et 7 lacet +, 6 et 8 lacet − ; canal 6, bits impairs roulis +,
    /// pairs roulis −. Couple du jeu : X tangage, Y roulis (axe du nez), Z = −lacet (Z du CSM vers le bas).
    /// </summary>
    public static DVec3 CsmJetsFrom(int pyjets, int rolljets)
    {
        static double Count(int v, int mask) => System.Numerics.BitOperations.PopCount((uint)(v & mask));
        var pitch = Count(pyjets, 0x05) - Count(pyjets, 0x0A);
        var yaw = Count(pyjets, 0x50) - Count(pyjets, 0xA0);
        var roll = Count(rolljets, 0x55) - Count(rolljets, 0xAA);
        return new DVec3(JetSigns.X * Math.Clamp(pitch, -1, 1), JetSigns.Y * Math.Clamp(roll, -1, 1), JetSigns.Z * Math.Clamp(yaw, -1, 1));
    }

    /// <summary>
    /// Jets du CSM dosés pour l'accélération angulaire réelle du vaisseau (~1°/s² en tangage et
    /// lacet, ~2°/s² en roulis) : le pilote automatique de Comanche est réglé pour elle ; le couple
    /// complet du jeu (roues de réaction et RCS) le ferait diverger.
    /// </summary>
    public static DVec3 CsmTorque(Vessel vessel, DVec3 jets)
    {
        var authority = vessel.TorqueAuthority();
        double Scale(double inertia, double torque, double accel) => torque > 1e-6 ? Math.Min(accel * inertia / torque, 1.0) : 1.0;
        return new DVec3(jets.X * Scale(vessel.Inertia.X, authority.X, 0.0175),
            jets.Y * Scale(vessel.Inertia.Y, authority.Y, 0.035),
            jets.Z * Scale(vessel.Inertia.Z, authority.Z, 0.0175));
    }

    /// <summary>Signes (tangage, roulis, lacet) des jets du CSM vers le couple du jeu.</summary>
    public static DVec3 JetSigns = new(1, 1, -1);   // vérifiés par une poussée P40 complète (AgcGuidanceTests)

    public DVec3 CsmJets => CsmJetsFrom(_outputs.GetValueOrDefault(ChannelPyjets), _outputs.GetValueOrDefault(ChannelRollJets));

    /// <summary>
    /// Commutateurs vers l'AGC (canal 031, actifs à 0) : bit 15 = SC CONT sur CMC, bit 13 = CMC
    /// MODE HOLD, bit 14 = FREE (AUTO : ni l'un ni l'autre).
    /// </summary>
    public void SetCmcSwitches(bool cmcControl, int mode)
    {
        var value = (cmcControl ? 0 : 0x4000) | (mode == 0 ? 0 : 0x1000) | (mode == -1 ? 0 : 0x2000);
        _agc.WriteInput(25, value, 0x7000);
    }

    /// <summary>Double précision AGC (deux mots de 14 bits + signe, compléments à un), en octal.</summary>
    public static string Dp(double fraction)
    {
        var a = Math.Min(Math.Abs(fraction), 1.0 - 1e-12);
        var hi = (int)(a * 16384.0);
        var lo = (int)((a * 16384.0 - hi) * 16384.0);
        if (fraction < 0.0)
            (hi, lo) = (~hi & 0x7FFF, ~lo & 0x7FFF);
        return $"{Convert.ToString(hi, 8).PadLeft(5, '0')}E{Convert.ToString(lo, 8).PadLeft(5, '0')}E";
    }

    /// <summary>
    /// Chargement du sol (P27) : état vecteur du CSM (V71, 21 composantes à UPSVFLAG, E3 1501) en
    /// repère BRC, mètres ×2⁻²⁹ et m/cs ×2⁻⁷ (Terre ; Lune : ×2⁻²⁷ et ×2⁻⁵), heure AGC ×2⁻²⁸, puis V33.
    /// </summary>
    public static string StateVectorKeys(DVec3 position, DVec3 velocity, bool moon, long agcCentiseconds)
    {
        var (rs, vs) = moon ? (Math.Pow(2, 27), Math.Pow(2, 5)) : (Math.Pow(2, 29), Math.Pow(2, 7));
        var r = ToBrc(position);
        var v = ToBrc(velocity) / 100.0; // m/cs
        var keys = $"V71E21E01501E{(moon ? "00002" : "00001")}E";
        foreach (var c in new[] { r.X / rs, r.Y / rs, r.Z / rs, v.X / vs, v.Y / vs, v.Z / vs })
            keys += Dp(c);
        return keys + Dp(agcCentiseconds / Math.Pow(2, 28)) + "V33E";
    }

    /// <summary>REFSMMAT = identité (plateforme alignée sur le BRC), éléments ×2⁻¹ ; V71 à E3 1735.</summary>
    public static string RefsmmatKeys()
    {
        var keys = "V71E24E01735E";
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
                keys += Dp(i == j ? 0.5 : 0.0);
        return keys + "V33E";
    }

    /// <summary>REFSMMAT déclarée bonne (FLAGWRD3 à 0077, bit 13 : REFSMFLG).</summary>
    public void SetRefsmmatGood() => _agc.WriteErasable(0, 63, _agc.ReadErasable(0, 63) | 0x1000);

    /// <summary>
    /// Mise à jour complète par le sol : P00, REFSMMAT, état vecteur, configuration du pilote
    /// automatique (V48 : CSM seul, roulis AC, 0,5°/s ; masse du vaisseau en livres ; V46 l'active).
    /// </summary>
    public void UplinkNavigation(Vessel vessel)
    {
        SetEarthModel();
        EntryTargetUt = null;
        var moon = vessel.RefBody.Id == "moon";
        var now = ClockCentiseconds + 300; // le temps de taper la séquence
        Queue("R_V37E00E_");
        Queue(RefsmmatKeys() + "_");
        // État à l'heure du repère (+3 s), propagé sur l'orbite (une extrapolation en ligne droite
        // fausserait l'angle de la vitesse et l'excentricité vue par l'ordinateur).
        var o = vessel.OsculatingOrbit;
        Queue(StateVectorKeys(o.PositionAt(vessel.Ut + 3.0), o.VelocityAt(vessel.Ut + 3.0), moon, now) + "_");
        var lbs = (int)Math.Min(vessel.Mass * 2.20462, 99999);
        Queue($"V48E_V21E11102EV22E01111E_P_V21E+{lbs:00000}E_P_P_V46E_");   // V46 : active le DAP choisi
        _refsmmatPending = true;
        UplinkedUt = vessel.Ut;
    }

    private bool _refsmmatPending;
    private double _skipped;

    /// <summary>L'horloge a sauté (accéléré) : l'état vecteur de l'AGC n'est plus à jour.</summary>
    public bool ClockJumped { get; set; }

    /// <summary>Heure (jeu) du dernier chargement de navigation, ou null.</summary>
    public double? UplinkedUt { get; private set; }

    /// <summary>Heure (UT) du dernier envoi de la cible d'amerrissage, null s'il n'y en a pas.</summary>
    public double? EntryTargetUt { get; private set; }

    /// <summary>Jour sidéral de Comanche (1/WIE), en centisecondes.</summary>
    public const double SiderealDayCs = 8616410.0;

    /// <summary>
    /// Modèle de la Terre chargé au pas de tir (E3 1706 et suivants) : TEPHEM = 0 et AZO = 0, la
    /// Terre de Comanche a donc tourné de t/jour sidéral depuis l'heure 0 de l'AGC ; UNITW = axe
    /// des pôles (+Z du BRC), qu'utilise la rentrée pour faire tourner la cible (AXO et AYO,
    /// superposés à UNITW, restent nuls).
    /// </summary>
    private void SetEarthModel()
    {
        for (var i = 198; i <= 208; i++)
            _agc.WriteErasable(3, i, 0);
        _agc.WriteErasable(3, 207, 0x3FFF);
        _agc.WriteErasable(3, 208, 0x3FFF);
    }

    /// <summary>
    /// Cible d'amerrissage (LAT(SPL), LNG(SPL) : E7 1400, révolutions, V71 à 3400) : le point
    /// visé (position par rapport à la Terre, repère inertiel du jeu, à l'heure AGC donnée)
    /// converti en latitude géodésique et en longitude de la Terre de Comanche.
    /// </summary>
    public static string EntryTargetKeys(DVec3 target, long agcCentiseconds)
    {
        var r = ToBrc(target);
        var geocentric = Math.Asin(Math.Clamp(r.Z / r.Length(), -1.0, 1.0));
        var lat = Math.Atan(Math.Tan(geocentric) / 0.99330562) / (2.0 * Math.PI); // b²/a² (WGS)
        var lng = Math.Atan2(r.Y, r.X) / (2.0 * Math.PI) - agcCentiseconds / SiderealDayCs;
        lng -= Math.Floor(lng + 0.5);
        return "V71E06E03400E" + Dp(lat) + Dp(lng) + "V33E";
    }

    /// <summary>Envoi de la cible d'amerrissage, atteinte dans <paramref name="secondsAhead"/> s.</summary>
    public void UplinkEntryTarget(DVec3 target, double secondsAhead, double ut)
    {
        Queue(EntryTargetKeys(target, ClockCentiseconds + (long)(secondsAhead * 100.0)) + "_");
        EntryTargetUt = ut;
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
                PressProKey();
            else if (k is { } key)
                PressKey(key);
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
