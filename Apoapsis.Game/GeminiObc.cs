using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Ordinateur de bord de Gemini (OBC IBM) et ses afficheurs : MDIU (clavier MDK et lecture MDR
/// du panneau du pilote), IVI (panneau du commandant), aiguilles des FDAI, système de
/// référence de temps (TRS, compte à rebours TR de la rétrofusée).
///
/// Références : SEDR 300 vol. II § 8 ; Gemini Operations Handbook § 2.5.2 et 2.5.7
/// (S/C 7, Math Flow 6, 29 oct. 1965 : ibiblio.org/apollo, « Gemini Digital Computer
/// Manual »), d'où viennent les adresses, unités et formats de l'MDIU, la logique de chaque
/// mode et le comportement de l'IVI et des FDI.
///
/// Modes (sélecteur COMPUTER) :
///   PRE LN : rien en vol (autocontrôle). Mise sous tension : 12 s avant d'être prêt.
///   ASC : IVAR — à la fin de la propulsion du lanceur (second étage séparé), ΔV d'insertion
///     affiché sur l'IVI et aiguilles de pointage ; 52/97 et 73 calculés.
///   CTCH UP : START charge le ΔV des adresses 25-27 (repère plate-forme : X le long de la
///     vitesse, Y vers le bas, Z vers le pôle de l'orbite), inséré au MDIU ou envoyé par le sol
///     (DCS : à défaut, le nœud de manœuvre prévu par le centre de contrôle).
///   RNDZ : radar accroché (cible à moins de 250 nmi, RADAR sur ON) ; START calcule
///     l'impulsion d'interception sur l'arc de l'adresse 83 (130°), puis des corrections
///     « vernier » toutes les 93 (48°) d'arc parcouru, recalculées seules.
///   TD PRE (S/C 8+, module IV) : pour une rétrofusée à TR (adresse 02), conditions à la
///     rétrofusée (03-08) et point d'amerrissage à demi-portance, transféré au programme de
///     rentrée comme cible (10, 11).
///   RE-ENT : lancé par TR = 0, START ou MAN FIRE RETRO. 60 s : ΔV de la rétrofusée sur
///     l'IVI (axes du vaisseau, pas en boucle). Puis sous 400 000 ft : inclinaison commandée
///     sur l'aiguille de roulis (portance réglée pour tomber sur la cible), écart aval et
///     écart latéral / capacité latérale sur les aiguilles de tangage et de lacet (dès
///     1 ft/s² ressenti) ; renversement de l'inclinaison quand l'écart latéral l'exige ; à
///     80 000 ft, ordres à zéro. ATTITUDE CONTROL sur RE-ENT : l'ACME vole l'inclinaison.
///
/// TRS : TR (adresse 02, min/s) décompte ; TR − 256 s : phase rétrograde ; TR = 0 : si ARM
///   AUTO RETRO a été pressé, rétrofusées allumées, et le programme de rentrée démarre.
///
/// IVI : ΔV restant sur les axes du vaisseau (FWD/AFT nez +Y, L/R +X à droite, UP/DN +Z
///   vers la tête), arrondi « + 0,5 puis partie entière », 0-999 ; un ΔV du calculateur est
///   en boucle fermée avec l'attitude (plate-forme) et l'accéléromètre ; les molettes
///   manuelles ne le sont pas. Remis à zéro à la mise sous tension et à chaque changement
///   de mode. Voyants verts : sens de la poussée à donner.
///
/// FDI : FDI SOURCE (RDR, PLAT, COMP) et FDI MODE (RATE, MIX : roulis en attitude et
///   tangage/lacet en vitesse, ATT). Polarité « fly-to » ; erreurs d'attitude à fond à 6°,
///   écart aval à fond à 200 nmi (échelle HI) ; vitesses à fond à 10 °/s (ESTIMÉ).
///
/// MDIU : CLEAR, adresse (2 chiffres), message (5 ; 9 en tête = moins : de −9 999 à 89 999),
///   ENTER ou READ OUT (relue tant qu'on ne change pas). Erreur de procédure : zéros.
///   Les adresses 03-08 négatives s'affichent sous 63-68.
/// </summary>
public sealed class GeminiObc
{
    /// <summary>Crans du sélecteur COMPUTER de S/C 12 (fig. 3-5), dans le sens horaire.</summary>
    public static readonly string[] ModeNames = ["PRE LN", "ASC", "CTCH UP", "RNDZ", "TD PRE", "RE-ENT"];

    public enum ObcMode { PreLaunch, Ascent, CatchUp, Rendezvous, TouchdownPredict, Reentry }

    /// <summary>Cran RE-ENT du sélecteur ATTITUDE CONTROL (ACME : rentrée automatique).</summary>
    public const int AcmeReentry = 5;

    private const double Ft = 0.3048;
    private const double Nmi = 1852.0;
    private const double Yd = 0.9144;
    private const double G0 = 9.80665;
    private const double PowerUpTime = 12.0;
    private const double Computation = 1.5;
    private const double AttitudeFull = 6.0 * Math.PI / 180.0;
    private const double DownRangeFull = 200.0;
    private const double RateFull = 10.0 * Math.PI / 180.0;          // ESTIMÉ
    private const double RollCommandAltitude = 400000.0 * Ft;
    private const double EndGuidanceAltitude = 80000.0 * Ft;

    /// <summary>Adresses accessibles à l'insertion (MDU INSERT du manuel).</summary>
    private static readonly int[] Insertable = [2, 10, 11, 12, 23, 24, 25, 26, 27, 83, 92, 93];

    /// <summary>Adresses lisibles (MDU DISPLAY).</summary>
    private static readonly int[] Readable =
        [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 23, 24, 25, 26, 27, 52, 53, 54, 56, 57, 58, 59, 60, 61,
         63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 80, 81, 82, 83, 92, 93, 94, 97];

    // — Entrées (commandes du poste) —
    public bool Power { get; private set; } = true;
    public ObcMode Mode { get; private set; } = ObcMode.Ascent;
    public bool MdiuPower { get; private set; } = true;
    public bool RadarOn { get; private set; } = true;
    public int AttitudeControl { get; private set; } = 1;

    // — Voyants —
    public bool CompLight => Power && (_clock < _compUntil || !double.IsNaN(_entryUt) && Mode == ObcMode.Reentry);
    public bool MalfLight => Power && _malf;
    public bool Ready => Power && _clock >= _readyAt;

    // — IVI —
    private DVec3 _iviBody;
    private DVec3 _iviWorld;
    private bool _iviInertial;
    private bool _iviCountUp;
    private double _slewTime;

    /// <summary>Dernier ΔV chargé par le calculateur (m/s, repère du corps de référence).</summary>
    public DVec3 LastDv { get; private set; }

    /// <summary>Compteurs de l'IVI (ft/s) : X droite, Y avant, Z haut.</summary>
    public DVec3 Ivi { get; private set; }

    // — Mémoire (valeurs brutes du message : unités de la table) —
    private readonly Dictionary<int, int> _memory = new()
    {
        [10] = 0, [11] = 0, [12] = 100, [23] = 0, [24] = 12300, [25] = 0, [26] = 0, [27] = 0,
        [83] = 13000, [92] = 0, [93] = 4800,
    };
    private bool _targetSet;

    // — MDIU —
    private string _keyed = "";
    private int _readAddress = -1;
    private int _shownAddress = -1;
    private string _readMessage = "";
    private double _readTimer;
    private bool _mdiuError;

    private double _clock;
    private double _compUntil = -1.0;
    private double _readyAt = -1.0;
    private bool _malf;
    private Vessel? _vessel;

    // — TRS —
    private double _retroUt = double.NaN;
    private bool _autoRetroArmed;
    private bool _retroPhase;

    // — Ascension (IVAR) —
    private bool _ivarDone;
    private double _vgp, _vga, _tApogee, _outOfPlane;

    // — Rendez-vous —
    private double _interceptUt = double.NaN;
    private double _transferAngle;
    private int _verniers;
    private double _dvInitial, _dvTotal;

    // — Rentrée —
    private double _entryUt = double.NaN;
    private double _bankCmd = double.NaN;
    private double _downErr, _crossRatio;
    private int _crossSign;
    private bool _rangeShown;
    private double _guideTimer;
    private bool _acmeEngaged;

    /// <summary>Le vaisseau a un poste de Gemini (sinon l'OBC ne tourne pas).</summary>
    public static bool Aboard(Vessel v) => v.Parts.Any(p => p.Id == "gemini_capsule");

    /// <summary>Un pas : commandes lues sur le poste (valeurs de départ s'il n'est pas
    /// construit), TRS, accéléromètre, logique du mode, réglage manuel, lecture MDIU.</summary>
    public void Update(Game game, double dt)
    {
        var v = game.Vessel;
        if (!ReferenceEquals(v, _vessel))
        {
            if (_iviInertial && _vessel is not null)
                FreezeToBody(_vessel);
            _vessel = v;
        }
        _clock += dt;
        var deck = game.CockpitIfBuilt is { SwitchTableId: GeminiSwitchActions.Table } c ? c : null;
        if (deck is not null)
            ReadSwitches(deck);
        UpdateTrs(game);
        if (!Power)
            return;

        // Accéléromètres de la plate-forme (au sol, la réaction du sol n'est pas une poussée).
        if (!v.Landed)
        {
            var measured = v.ProperAcceleration * (dt / Ft);
            if (_iviInertial)
                _iviWorld -= measured;
            else if (_iviCountUp)
                _iviBody += v.Attitude.RotateInverse(measured);
            else
                _iviBody -= v.Attitude.RotateInverse(measured);
        }

        if (Ready)
        {
            switch (Mode)
            {
                case ObcMode.Ascent:
                    UpdateIvar(game);
                    break;
                case ObcMode.Rendezvous:
                    UpdateVerniers(game);
                    break;
                case ObcMode.Reentry when !double.IsNaN(_entryUt):
                    UpdateEntry(game, dt);
                    break;
            }
        }

        // Molettes de l'IVI (leviers) : réglage manuel, hors boucle.
        if (deck is not null)
        {
            var set = new DVec3(-deck.SwitchState("CDR.IVI_SET_L_R"), -deck.SwitchState("CDR.IVI_SET_FWD_AFT"),
                -deck.SwitchState("CDR.IVI_SET_UP_DN"));
            if (set.LengthSquared() > 0.0)
            {
                if (_iviInertial)
                    FreezeToBody(v);
                _slewTime += dt;
                _iviBody += set * ((_slewTime > 2.0 ? 10.0 : 1.0) * dt);
            }
            else
                _slewTime = 0.0;
        }
        var raw = _iviInertial ? v.Attitude.RotateInverse(_iviWorld) : _iviBody;
        Ivi = new DVec3(Math.Clamp(raw.X, -999.0, 999.0), Math.Clamp(raw.Y, -999.0, 999.0), Math.Clamp(raw.Z, -999.0, 999.0));

        if (_readAddress >= 0 && (_readTimer -= dt) <= 0.0)
        {
            _readTimer = 0.5;
            Refresh(game);
        }
    }

    private void ReadSwitches(CockpitInterior deck)
    {
        var power = deck.SwitchState("PEDESTAL.COMPUTER") == 1;
        if (power && !Power)
            PowerUp();
        Power = power;
        MdiuPower = deck.SwitchState("PLT.MDIU_PWR") == 1;
        RadarOn = deck.SwitchState("PEDESTAL.RADAR") == 1;
        AttitudeControl = deck.SwitchState("PEDESTAL.ATTITUDE_CONTROL");
        var mode = (ObcMode)Math.Clamp(deck.SwitchState("PEDESTAL.COMPUTER_MODE"), 0, ModeNames.Length - 1);
        if (mode != Mode)
            ModeChanged();
        Mode = mode;
    }

    private void PowerUp()
    {
        _readyAt = _clock + PowerUpTime;
        _malf = false;
        ModeChanged();
    }

    /// <summary>Changement de mode (et mise sous tension) : IVI à zéro, calculs abandonnés.</summary>
    private void ModeChanged()
    {
        ZeroIvi();
        _interceptUt = double.NaN;
        _ivarDone = false;
        _entryUt = double.NaN;
        _bankCmd = double.NaN;
        _rangeShown = false;
        _acmeEngaged = false;
    }

    private void ZeroIvi()
    {
        _iviBody = _iviWorld = DVec3.Zero;
        _iviInertial = _iviCountUp = false;
    }

    // — TRS : compte à rebours de la rétrofusée —

    /// <summary>Temps restant avant la rétrofusée (s), NaN si TR n'est pas chargé.</summary>
    public double TimeToRetro(Game game) => double.IsNaN(_retroUt) ? double.NaN : _retroUt - game.System.Ut;

    private void UpdateTrs(Game game)
    {
        if (double.IsNaN(_retroUt))
            return;
        var left = _retroUt - game.System.Ut;
        if (!_retroPhase && left <= 256.0 && left > 0.0)
        {
            _retroPhase = true;
            game.Log("TRS : TR − 256 s, phase rétrograde");
        }
        if (left > 0.0)
            return;
        // TR = 0 : discret du TRS
        _retroUt = double.NaN;
        _retroPhase = false;
        if (_autoRetroArmed)
        {
            _autoRetroArmed = false;
            game.Log(FireRetro(game.Vessel) ? "TRS : TR = 0, rétrofusées allumées (AUTO RETRO)" : "TRS : TR = 0, pas de rétrofusées");
        }
        else
            game.Log("TRS : TR = 0 (AUTO RETRO non armé)");
        if (Power && Ready && Mode == ObcMode.Reentry && double.IsNaN(_entryUt))
            StartEntry(game);
    }

    private static bool FireRetro(Vessel v)
    {
        if (v.Parts.FirstOrDefault(p => p.Id == "gemini_retro")?.Module<EngineModule>() is not { } retro)
            return false;
        retro.Active = true;
        v.Throttle = 1.0;
        return true;
    }

    /// <summary>ARM AUTO RETRO : la rétrofusée partira seule à TR = 0.</summary>
    public void ArmAutoRetro(Game game)
    {
        _autoRetroArmed = true;
        if (double.IsNaN(_retroUt))
            game.Log("AUTO RETRO armé (TR non chargé : adresse 02)");
    }

    /// <summary>MAN FIRE RETRO : démarre aussi le programme de rentrée (sélecteur sur RE-ENT).</summary>
    public void RetroFiredManually(Game game)
    {
        if (Power && Ready && Mode == ObcMode.Reentry && double.IsNaN(_entryUt))
            StartEntry(game);
    }

    // — Commandes du poste —

    /// <summary>Commande du poste qui concerne l'OBC, l'MDIU ou l'IVI (true : traitée).</summary>
    public bool Press(Game game, string name)
    {
        if (name.StartsWith("PLT.MDIU_KEYS.Key_", StringComparison.Ordinal))
            return Key(name[^1]);
        switch (name)
        {
            case "PLT.MDIU_ZERO":
                return Key('0');
            case "PLT.MDIU_CLEAR":
                _keyed = "";
                _readAddress = _shownAddress = -1;
                _mdiuError = false;
                return true;
            case "PLT.MDIU_READ_OUT":
                if (!Power || !MdiuPower)
                    return true;
                if (_readAddress >= 0)
                    Refresh(game);
                else if (_keyed.Length == 2 && int.Parse(_keyed) is var a && Readable.Contains(a))
                {
                    _readAddress = a is >= 63 and <= 68 ? a - 60 : a;
                    _readTimer = 0.5;
                    Refresh(game);
                }
                else
                    _mdiuError = true;
                return true;
            case "PLT.MDIU_ENTER":
                if (!Power || !MdiuPower)
                    return true;
                if (_keyed.Length == 7 && int.Parse(_keyed[..2]) is var address && Insertable.Contains(address)
                    && !(address == 24 && Mode == ObcMode.Rendezvous))
                    Insert(game, address, Decode(_keyed[2..]));
                else
                    _mdiuError = true;
                return true;
            case "PEDESTAL.COMP_START":
                Start(game);
                return true;
            case "PEDESTAL.COMP_RESET":
                _malf = false;
                return true;
        }
        return false;
    }

    private bool Key(char digit)
    {
        if (!Power || !MdiuPower || _mdiuError || _readAddress >= 0 || _keyed.Length >= 7)
            return true;
        _keyed += digit;
        return true;
    }

    private void Insert(Game game, int address, int message)
    {
        switch (address)
        {
            case 2:
                // TR en minutes et secondes : XXX XX
                var seconds = Math.Abs(message) / 100 * 60 + Math.Abs(message) % 100;
                _retroUt = game.System.Ut + seconds;
                _retroPhase = seconds <= 256;
                break;
            case 10 or 11:
                _memory[address] = message;
                _targetSet = true;
                break;
            default:
                _memory[address] = message;
                if (address == 83)
                    _interceptUt = double.NaN;
                break;
        }
    }

    /// <summary>START : calcul du mode choisi.</summary>
    private void Start(Game game)
    {
        if (!Ready)
            return;
        _compUntil = _clock + Computation;
        var v = game.Vessel;
        switch (Mode)
        {
            case ObcMode.CatchUp:
            {
                var inserted = new DVec3(_memory[25], _memory[26], _memory[27]) * 0.1;
                // Pas de ΔV inséré : le sol envoie le sien par DCS (nœud du centre de contrôle).
                if (inserted.LengthSquared() == 0.0 && game.Maneuvers.Nodes.Count > 0)
                {
                    var n = game.Maneuvers.Nodes[0].Dv / Ft;
                    inserted = new DVec3(n.X, -n.Z, n.Y);
                    (_memory[25], _memory[26], _memory[27]) = (Tenths(inserted.X), Tenths(inserted.Y), Tenths(inserted.Z));
                    game.Log("DCS : delta-V de la manœuvre prévue chargé aux adresses 25-27");
                }
                if (inserted.LengthSquared() == 0.0)
                {
                    Fail(game, "pas de ΔV aux adresses 25-27");
                    return;
                }
                Load(game, FromPlatform(v, inserted) * Ft);
                break;
            }
            case ObcMode.Rendezvous:
            {
                if (RadarTarget(game) is not { } target)
                {
                    Fail(game, RadarOn ? "radar non accroché (cible à plus de 250 nmi)" : "radar coupé");
                    return;
                }
                _interceptUt = double.NaN;
                if (Intercept(v, target, game.System.Ut) is not { } dv)
                {
                    Fail(game, "pas de solution d'interception");
                    return;
                }
                _verniers = 0;
                Load(game, dv);
                break;
            }
            case ObcMode.TouchdownPredict:
                PredictTouchdown(game);
                break;
            case ObcMode.Reentry:
                if (double.IsNaN(_entryUt))
                    StartEntry(game);
                break;
        }
    }

    private void Fail(Game game, string why)
    {
        _malf = true;
        game.Log($"OBC {ModeNames[(int)Mode]} : {why} (MALF)");
    }

    private void Load(Game game, DVec3 dvMetres)
    {
        _iviWorld = dvMetres / Ft;
        _iviInertial = true;
        _iviCountUp = false;
        LastDv = dvMetres;
        game.Log($"OBC {ModeNames[(int)Mode]} : delta-V {dvMetres.Length() / Ft:0} ft/s sur l'IVI");
    }

    private void FreezeToBody(Vessel v)
    {
        _iviBody = v.Attitude.RotateInverse(_iviWorld);
        _iviInertial = false;
    }

    private static int Tenths(double x) => (int)Math.Clamp(Math.Round(x * 10.0), -9999, 89999);

    // — Repère plate-forme de la poursuite : X le long de la vitesse (horizontale), Y vers le
    //   bas (verticale locale), Z vers le pôle de l'orbite (r × v) —
    private static (DVec3 X, DVec3 Y, DVec3 Z) Platform(Vessel v)
    {
        var up = v.Position.Normalized();
        var h = v.Velocity - up * v.Velocity.Dot(up);
        var x = h.LengthSquared() > 1e-6 ? h.Normalized() : up.Cross(DVec3.UnitY).Normalized();
        var y = -up;
        return (x, y, x.Cross(y).Normalized());
    }

    private static DVec3 FromPlatform(Vessel v, DVec3 p)
    {
        var (x, y, z) = Platform(v);
        return x * p.X + y * p.Y + z * p.Z;
    }

    private static DVec3 ToPlatform(Vessel v, DVec3 w)
    {
        var (x, y, z) = Platform(v);
        return new DVec3(w.Dot(x), w.Dot(y), w.Dot(z));
    }

    // — Radar de rendez-vous —

    /// <summary>Cible accrochée : radar sur ON, cible à moins de 250 nmi.</summary>
    public Vessel? RadarTarget(Game game) =>
        RadarOn && Power && game.LiveTarget is { } t && t.RefBody == game.Vessel.RefBody
            && (t.Position - game.Vessel.Position).Length() < 250.0 * Nmi ? t : null;

    // — ASC : IVAR —

    private void UpdateIvar(Game game)
    {
        var v = game.Vessel;
        if (_ivarDone || v.Landed || v.Parts.Any(p => p.Id == "titan_s2"))
            return;
        _ivarDone = true;
        var r = v.Position.Length();
        var (x, _, z) = Platform(v);
        var dv = x * Math.Sqrt(v.RefBody.Mu / r) - v.Velocity;
        _outOfPlane = dv.Dot(z) / Ft;
        var o = v.OsculatingOrbit;
        double Vis(double at, double a) => Math.Sqrt(v.RefBody.Mu * (2.0 / at - 1.0 / a));
        var (rp, ra) = (o.Periapsis(), o.Apoapsis());
        // 52 : à l'apogée pour remonter le périgée (cercle), 97 : au périgée pour l'apogée
        _vgp = double.IsFinite(ra) ? (Math.Sqrt(v.RefBody.Mu / ra) - Vis(ra, (rp + ra) / 2)) / Ft : 0.0;
        _vga = double.IsFinite(ra) ? (Math.Sqrt(v.RefBody.Mu / rp) - Vis(rp, (rp + ra) / 2)) / Ft : 0.0;
        _tApogee = double.IsFinite(ra) && game.MissionStart >= 0.0
            ? o.NextTimeAtTrue(Math.PI, game.System.Ut) - game.MissionStart : 0.0;
        _compUntil = _clock + Computation;
        Load(game, dv);
    }

    // — RNDZ : interception et corrections vernier —

    /// <summary>Lambert jusqu'à la position de la cible au bout de l'arc (adresse 83) qu'elle
    /// parcourt ; l'instant d'arrivée reste celui de la première impulsion.</summary>
    private DVec3? Intercept(Vessel v, Vessel target, double ut)
    {
        var orbit = target.OsculatingOrbit;
        var period = orbit.Period();
        if (!double.IsFinite(period))
            return null;
        if (double.IsNaN(_interceptUt))
        {
            _transferAngle = _memory[83] / 100.0;
            _interceptUt = ut + period * _transferAngle / 360.0;
        }
        var tof = _interceptUt - ut;
        if (tof < 30.0)
            return null;
        var aim = orbit.PositionAt(target.Ut + tof);
        if (TransferPlanner.Lambert(v.Position, aim, tof, v.RefBody.Mu, v.Position.Cross(v.Velocity)) is not { } sol)
            return null;
        var dv = sol.V1 - v.Velocity;
        if (_verniers == 0)
        {
            _dvInitial = dv.Length() / Ft;
            _dvTotal = _dvInitial + (orbit.VelocityAt(target.Ut + tof) - sol.V2).Length() / Ft;
        }
        return dv;
    }

    /// <summary>Angle d'orbite restant à parcourir par la cible jusqu'au rendez-vous (degrés).</summary>
    private double AngleToGo(Game game) =>
        double.IsNaN(_interceptUt) || game.LiveTarget is not { } t || !double.IsFinite(t.OsculatingOrbit.Period())
            ? 0.0 : Math.Max(_interceptUt - game.System.Ut, 0.0) / t.OsculatingOrbit.Period() * 360.0;

    private void UpdateVerniers(Game game)
    {
        if (double.IsNaN(_interceptUt))
            return;
        var step = _memory[93] / 100.0;
        if (step <= 0.0)
            return;
        var toGo = AngleToGo(game);
        var next = _transferAngle - (_verniers + 1) * step;
        if (toGo > next || next < 30.0)
            return;
        _verniers++;
        if (RadarTarget(game) is { } target && Intercept(game.Vessel, target, game.System.Ut) is { } dv)
        {
            _compUntil = _clock + Computation;
            Load(game, dv);
            game.Log($"OBC RNDZ : correction vernier n° {_verniers}, {toGo:0}° du rendez-vous");
        }
    }

    // — TD PRE —

    /// <summary>ΔV de la rétrofusée (m/s) : impulsion de la section rétro sur le vaisseau sans
    /// la section d'équipement (larguée avant), comme la vraie séquence.</summary>
    public static double RetroDv(Vessel v)
    {
        if (v.Parts.FirstOrDefault(p => p.Id == "gemini_retro") is not { } retro || retro.Module<EngineModule>() is not { } engine)
            return 0.0;
        var mass = v.Parts.Where(p => !p.Id.StartsWith("gemini_equipement", StringComparison.Ordinal)
                                      && !p.Id.StartsWith("gemini_attache_equipement", StringComparison.Ordinal)
                                      && (p.Id.StartsWith("gemini_", StringComparison.Ordinal))).Sum(p => p.TotalMass);
        var fuel = retro.FuelMass;
        return mass > fuel && fuel > 0.0 ? engine.IspVac * G0 * Math.Log(mass / (mass - fuel)) : 0.0;
    }

    /// <summary>État à TR sur l'orbite actuelle (repère du corps de référence).</summary>
    private static (DVec3 R, DVec3 V) AtRetro(Vessel v, double retroUt, double ut)
    {
        var o = v.OsculatingOrbit;
        return (o.PositionAt(v.Ut + (retroUt - ut)), o.VelocityAt(v.Ut + (retroUt - ut)));
    }

    private void PredictTouchdown(Game game)
    {
        var v = game.Vessel;
        var ut = game.System.Ut;
        if (double.IsNaN(_retroUt) || _retroUt <= ut)
        {
            Fail(game, "TR non chargé (adresse 02)");
            return;
        }
        var dvRetro = RetroDv(v);
        if (dvRetro <= 0.0)
        {
            Fail(game, "pas de section rétro");
            return;
        }
        var (r, vel) = AtRetro(v, _retroUt, ut);
        vel -= vel.Normalized() * dvRetro;
        var (mass, area, ld) = GeminiEntry.Module(v);
        if (GeminiEntry.Predict(v.RefBody, r, vel, _retroUt, mass, area, ld, 0.5, 0.0) is not { } hit)
        {
            Fail(game, "pas de retombée");
            return;
        }
        _memory[10] = (int)Math.Round(hit.Latitude * 100.0);
        _memory[11] = (int)Math.Round((hit.Longitude + 360.0) % 360.0 * 100.0);
        _targetSet = true;
        game.Log($"OBC TD PRE : amerrissage à demi-portance {hit.Latitude:0.00}°, {hit.Longitude:0.00}° "
                 + $"({(hit.Ut - _retroUt) / 60.0:0} min après TR, rétro {dvRetro / Ft:0} ft/s) ; cible de rentrée");
    }

    /// <summary>Conditions à la rétrofusée (03-08) : repère fixé à TR = 0, X par le méridien
    /// origine (adresse 09 = 0), Z vers le pôle nord ; positions en 100 yd, vitesses en yd/s.</summary>
    private double RetroCondition(Game game, int address)
    {
        if (double.IsNaN(_retroUt))
            return 0.0;
        var v = game.Vessel;
        var (r, vel) = AtRetro(v, _retroUt, game.System.Ut);
        var frame = BodyFrame.At(v.RefBody, _retroUt);
        var p = frame.ToBody(r);
        var w = frame.ToBody(vel);
        DVec3 Er(DVec3 a) => new(a.X, -a.Z, a.Y);
        var (pe, we) = (Er(p), Er(w));
        return address switch
        {
            3 => pe.X / Yd / 100.0, 4 => pe.Y / Yd / 100.0, 5 => pe.Z / Yd / 100.0,
            6 => we.X / Yd, 7 => we.Y / Yd, _ => we.Z / Yd,
        };
    }

    // — RE-ENT —

    private void StartEntry(Game game)
    {
        _entryUt = game.System.Ut;
        _iviBody = DVec3.Zero;
        _iviInertial = false;
        _iviCountUp = true;
        _bankCmd = double.NaN;
        _crossSign = 0;
        _rangeShown = false;
        _guideTimer = 0.0;
        game.Log("OBC RE-ENT : programme de rentrée lancé, delta-V de la rétrofusée sur l'IVI");
    }

    /// <summary>Inclinaison actuelle (rad, + à droite) : direction de la portance du bouclier
    /// (−Z du vaisseau) autour du vent relatif, depuis la verticale.</summary>
    public static double Bank(Vessel v)
    {
        var u = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        if (u.LengthSquared() < 1.0)
            return 0.0;
        var uh = u.Normalized();
        var up = v.Position.Normalized();
        var vert = up - uh * up.Dot(uh);
        if (vert.LengthSquared() < 1e-12)
            return 0.0;
        vert = vert.Normalized();
        var side = uh.Cross(vert);
        var lift = v.Attitude.Rotate(-DVec3.UnitZ);
        return Math.Atan2(lift.Dot(side), lift.Dot(vert));
    }

    private void UpdateEntry(Game game, double dt)
    {
        var v = game.Vessel;
        var t = game.System.Ut - _entryUt;
        if (t >= 60.0 && _iviCountUp)
            _iviCountUp = false;                       // fin de l'affichage du ΔV rétro (figé)
        var alt = v.Position.Length() - v.RefBody.Radius;
        if (t >= 60.0 && alt < EndGuidanceAltitude)
        {
            _bankCmd = 0.0;
            _downErr = _crossRatio = 0.0;
        }
        else if (t >= 60.0 && (_guideTimer -= dt) <= 0.0)
        {
            _guideTimer = 1.0;
            Guide(game);
        }
        if (!_rangeShown && v.ProperAcceleration.Length() >= Ft)
            _rangeShown = true;

        // ACME en RE-ENT : roulis vers l'inclinaison commandée, amortissement en tangage et lacet.
        if (AttitudeControl == AcmeReentry && !double.IsNaN(_bankCmd))
        {
            if (!_acmeEngaged)
            {
                _acmeEngaged = true;
                if (v.SasOn)
                    v.ToggleSas();
                game.Log("ACME RE-ENT : inclinaison tenue par le calculateur");
            }
            var u = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
            var along = u.LengthSquared() > 1.0 ? v.Nose.Dot(u.Normalized()) : 1.0;
            var err = Math.IEEERemainder(_bankCmd - Bank(v), 2.0 * Math.PI);
            var w = v.AngularVelocity;
            v.UserControl = new DVec3(Math.Clamp(-2.0 * w.X, -1.0, 1.0),
                Math.Clamp(2.0 * err * Math.Sign(along == 0.0 ? 1.0 : along) - 2.5 * w.Y, -1.0, 1.0),
                Math.Clamp(-2.0 * w.Z, -1.0, 1.0));
        }
    }

    /// <summary>
    /// Guidage de rentrée : au-dessus de 400 000 ft, rien (horizon) ; dessous, part verticale
    /// de la portance λ qui pose le module sur la cible (10, 11), trouvée par dichotomie sur la
    /// prévision ; inclinaison = ± arccos λ du côté de la cible (+ biais de l'adresse 23),
    /// renversée quand l'écart latéral passe de l'autre côté au-delà de la moitié de la capacité
    /// (et d'au moins 1,5 nmi).
    /// Écart aval = distance de la cible − distance du point sans portance (comme le vrai).
    /// </summary>
    private void Guide(Game game)
    {
        var v = game.Vessel;
        var body = v.RefBody;
        var alt = v.Position.Length() - body.Radius;
        if (alt > RollCommandAltitude)
        {
            _bankCmd = double.NaN;
            return;
        }
        var (mass, area, ld) = GeminiEntry.Module(v);
        if (mass <= 0.0)
            return;
        var ut = game.System.Ut;
        GeminiEntry.Landing? At(double lambda, double mu) =>
            GeminiEntry.Predict(body, v.Position, v.Velocity, ut, mass, area, ld, lambda, mu, 3600.0);
        var frame = BodyFrame.At(body, ut);
        var here = frame.ToBody(v.Position).Normalized();
        var u = frame.ToBody(v.Velocity - Vessel.SurfaceVelocity(body, v.Position));
        var right = u.LengthSquared() > 1.0 ? u.Normalized().Cross(here).Normalized() : DVec3.UnitX;
        double Range(DVec3 a, DVec3 b) => Math.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1.0, 1.0)) * body.Radius / Nmi;
        double Side(DVec3 a) => Math.Asin(Math.Clamp(a.Normalized().Dot(right), -1.0, 1.0)) * body.Radius / Nmi;

        double lambda;
        if (_targetSet)
        {
            var target = GeminiEntry.FixedDirection(_memory[10] / 100.0, _memory[11] / 100.0);
            var toTarget = Range(here, target);
            if (At(0.0, 0.0) is { } zero)
                _downErr = toTarget - Range(here, zero.Fixed);
            double Miss(double l) => At(l, 0.0) is { } p ? Range(here, p.Fixed) - toTarget : 1e9;
            if (Miss(1.0) <= 0.0)
                lambda = 1.0;
            else if (Miss(-1.0) >= 0.0)
                lambda = -1.0;
            else
            {
                var (lo, hi) = (-1.0, 1.0);
                for (var i = 0; i < 12; i++)
                {
                    var mid = (lo + hi) / 2;
                    if (Miss(mid) > 0.0)
                        hi = mid;
                    else
                        lo = mid;
                }
                lambda = (lo + hi) / 2;
            }
            var cross = Side(target);
            var straight = At(lambda, 0.0);
            var full = At(lambda, Math.Sqrt(Math.Max(1.0 - lambda * lambda, 0.0)));
            var capability = straight is { } s0 && full is { } s1 ? Math.Abs(Side(s1.Fixed) - Side(s0.Fixed)) : 0.0;
            _crossRatio = capability > 0.5 ? cross / capability : 0.0;
            if (_crossSign == 0)
                _crossSign = cross >= 0.0 ? 1 : -1;
            else if (cross * _crossSign < 0.0 && Math.Abs(cross) > Math.Max(0.5 * capability, 1.5))
            {
                _crossSign = -_crossSign;
                game.Log("OBC RE-ENT : renversement de l'inclinaison");
            }
        }
        else
        {
            lambda = 0.5;                              // pas de cible : demi-portance
            _downErr = _crossRatio = 0.0;
            if (_crossSign == 0)
                _crossSign = 1;
        }
        _bankCmd = _crossSign * Math.Acos(Math.Clamp(lambda, -1.0, 1.0)) + _memory[23] / 100.0 * Math.PI / 180.0;
    }

    // — Aiguilles —

    /// <summary>
    /// Aiguilles d'une FDAI, déviations −1..1 « fly-to » : roulis + = à droite, tangage + =
    /// cabrer, lacet + = à droite. <paramref name="source"/> : 0 RDR, 1 PLAT, 2 COMP ;
    /// <paramref name="fdiMode"/> : 0 RATE, 1 MIX, 2 ATT.
    /// </summary>
    public (double Roll, double Pitch, double Yaw) Needles(Vessel v, Vessel? target, int source, int fdiMode)
    {
        var w = v.AngularVelocity;
        var rates = (Roll: -w.Y / RateFull, Pitch: -w.X / RateFull, Yaw: -w.Z / RateFull);
        var att = Attitude(v, target, source);
        static double C(double x) => Math.Clamp(x, -1.0, 1.0);
        return fdiMode switch
        {
            0 => (C(rates.Roll), C(rates.Pitch), C(rates.Yaw)),
            1 => (C(att.Roll), C(rates.Pitch), C(rates.Yaw)),
            _ => (C(att.Roll), C(att.Pitch), C(att.Yaw)),
        };
    }

    private (double Roll, double Pitch, double Yaw) Attitude(Vessel v, Vessel? target, int source)
    {
        static (double, double) Aim(DVec3 b) => (Math.Atan2(b.Z, b.Y), Math.Atan2(b.X, b.Y));
        switch (source)
        {
            case 0:
            {
                if (!Power || !RadarOn || target is null || target.RefBody != v.RefBody)
                    return (0, 0, 0);
                var rel = target.Position - v.Position;
                if (rel.Length() > 250.0 * Nmi)
                    return (0, 0, 0);
                var (p, y) = Aim(v.Attitude.RotateInverse(rel));
                return (0, p / AttitudeFull, y / AttitudeFull);
            }
            case 1:
            {
                if (v.Position.LengthSquared() < 1.0)
                    return (0, 0, 0);
                var (x, down, _) = Platform(v);
                var (p, y) = Aim(v.Attitude.RotateInverse(x));
                var head = v.Attitude.RotateInverse(-down);
                return (Math.Atan2(head.X, head.Z) / AttitudeFull, p / AttitudeFull, y / AttitudeFull);
            }
            default:
            {
                if (!Power)
                    return (0, 0, 0);
                if (Mode == ObcMode.Reentry && !double.IsNaN(_entryUt))
                {
                    var roll = double.IsNaN(_bankCmd) ? 0.0 : Math.IEEERemainder(_bankCmd - Bank(v), 2.0 * Math.PI) / AttitudeFull;
                    return _rangeShown ? (roll, _downErr / DownRangeFull, _crossRatio) : (roll, 0.0, 0.0);
                }
                if (Ivi.Length() < 0.5 || !_iviInertial)
                    return (0, 0, 0);
                var (p, y) = Aim(Ivi);
                return (0, p / AttitudeFull, y / AttitudeFull);
            }
        }
    }

    // — Sauvegarde —

    /// <summary>État pour la sauvegarde (mémoire, IVI, TRS, rendez-vous, rentrée).</summary>
    public System.Text.Json.Nodes.JsonObject ToJson()
    {
        static System.Text.Json.Nodes.JsonArray Vec(DVec3 d) => [d.X, d.Y, d.Z];
        static System.Text.Json.Nodes.JsonNode? Num(double x) => double.IsNaN(x) ? null : x;
        var memory = new System.Text.Json.Nodes.JsonObject();
        foreach (var (k, value) in _memory)
            memory[k.ToString()] = value;
        return new System.Text.Json.Nodes.JsonObject
        {
            ["memory"] = memory,
            ["target_set"] = _targetSet,
            ["ivi_inertial"] = _iviInertial,
            ["ivi_count_up"] = _iviCountUp,
            ["ivi_world"] = Vec(_iviWorld),
            ["ivi_body"] = Vec(_iviBody),
            ["retro_ut"] = Num(_retroUt),
            ["auto_retro"] = _autoRetroArmed,
            ["intercept_ut"] = Num(_interceptUt),
            ["transfer_angle"] = _transferAngle,
            ["verniers"] = _verniers,
            ["entry_ut"] = Num(_entryUt),
            ["cross_sign"] = _crossSign,
            ["ivar_done"] = _ivarDone,
            ["malf"] = _malf,
        };
    }

    /// <summary>Reprend l'état d'une sauvegarde (registre de l'MDIU effacé).</summary>
    public void FromJson(System.Text.Json.Nodes.JsonObject o)
    {
        static DVec3 Vec(System.Text.Json.Nodes.JsonNode? n) => n is System.Text.Json.Nodes.JsonArray { Count: 3 } a
            ? new DVec3((double)a[0]!, (double)a[1]!, (double)a[2]!) : DVec3.Zero;
        if (o["memory"] is System.Text.Json.Nodes.JsonObject memory)
            foreach (var (k, value) in memory)
                if (int.TryParse(k, out var address) && _memory.ContainsKey(address) && value is not null)
                    _memory[address] = (int)value;
        _targetSet = (bool?)o["target_set"] ?? false;
        _iviInertial = (bool?)o["ivi_inertial"] ?? false;
        _iviCountUp = (bool?)o["ivi_count_up"] ?? false;
        _iviWorld = Vec(o["ivi_world"]);
        _iviBody = Vec(o["ivi_body"]);
        _retroUt = (double?)o["retro_ut"] ?? double.NaN;
        _autoRetroArmed = (bool?)o["auto_retro"] ?? false;
        _interceptUt = (double?)o["intercept_ut"] ?? double.NaN;
        _transferAngle = (double?)o["transfer_angle"] ?? 0.0;
        _verniers = (int?)o["verniers"] ?? 0;
        _entryUt = (double?)o["entry_ut"] ?? double.NaN;
        _crossSign = (int?)o["cross_sign"] ?? 0;
        _ivarDone = (bool?)o["ivar_done"] ?? false;
        _malf = (bool?)o["malf"] ?? false;
        _bankCmd = double.NaN;
        _retroPhase = false;
        _keyed = "";
        _readAddress = _shownAddress = -1;
        _mdiuError = false;
    }

    // — MDIU : lecture —

    private void Refresh(Game game)
    {
        var value = Value(game, _readAddress);
        _shownAddress = _readAddress;
        if (value is not { } x)
        {
            _readMessage = "00000";
            return;
        }
        // 03-08 négatives : l'ordinateur affiche l'adresse 63-68 et la valeur absolue.
        if (_readAddress is >= 3 and <= 8 && x < 0.0)
        {
            _shownAddress = _readAddress + 60;
            x = -x;
        }
        _readMessage = Encode(x);
    }

    /// <summary>Valeur brute d'une adresse (message de la table, avant signe), null : inconnue.</summary>
    private double? Value(Game game, int address)
    {
        var v = game.Vessel;
        var radar = RadarTarget(game);
        double Radial() => v.Position.LengthSquared() > 1.0 ? v.Velocity.Dot(v.Position.Normalized()) / Ft : 0.0;
        var (bx, by, bz) = (Ivi.Y, Ivi.X, -Ivi.Z);
        var ivi = _iviInertial ? ToPlatform(v, _iviWorld) : DVec3.Zero;
        return address switch
        {
            2 => TimeToRetro(game) is var tr && double.IsFinite(tr) && tr > 0.0 ? Math.Floor(tr / 60.0) * 100.0 + Math.Floor(tr % 60.0) : 0.0,
            >= 3 and <= 8 => RetroCondition(game, address),
            9 => 0.0,
            10 or 11 or 12 or 23 or 24 or 25 or 26 or 27 or 92 or 93 => _memory[address],
            52 => _vgp,
            53 => game.LiveTarget is { } t53 && double.IsFinite(t53.OsculatingOrbit.Period()) ? t53.OsculatingOrbit.Period() * 10.0 : 0.0,
            54 => game.LiveTarget is { } t54 ? t54.Position.Length() / Yd / 100.0 : 0.0,
            56 => ivi.LengthSquared() > 0.0 ? Math.Atan2(ivi.Z, Math.Sqrt(ivi.X * ivi.X + ivi.Y * ivi.Y)) * 10800.0 / Math.PI : 0.0,
            57 => ivi.LengthSquared() > 0.0 ? Math.Atan2(-ivi.Y, ivi.X) * 10800.0 / Math.PI : 0.0,
            58 => Needles(v, game.LiveTarget, 2, 2).Yaw * AttitudeFull * 1800.0 / Math.PI,
            59 => Needles(v, game.LiveTarget, 2, 2).Pitch * AttitudeFull * 1800.0 / Math.PI,
            60 => _outOfPlane,
            61 or 94 => Radial(),
            69 => radar is null ? 0.0 : (radar.Position - v.Position).Length() / Nmi * 100.0,
            70 => _dvTotal * 10.0,
            71 => _dvInitial * 10.0,
            72 => v.Velocity.Length() / Ft,
            73 => _tApogee,
            80 => bx * 10.0,
            81 => by * 10.0,
            82 => bz * 10.0,
            83 => double.IsNaN(_interceptUt) ? _memory[83] : AngleToGo(game) * 100.0,
            97 => _vga,
            _ => null,
        };
    }

    /// <summary>Message de cinq chiffres : 9 en tête = moins (quatre chiffres restent).</summary>
    public static string Encode(double value)
    {
        var n = (long)Math.Round(value);
        return n < 0 ? "9" + Math.Min(-n, 9999).ToString("0000") : Math.Min(n, 89999).ToString("00000");
    }

    public static int Decode(string message) =>
        message[0] == '9' ? -int.Parse(message[1..]) : int.Parse(message);

    /// <summary>Registre ADDRESS (2) et MESSAGE (5) : frappe en cours, lecture ou zéros
    /// d'erreur ; vide si l'MDIU ou l'ordinateur est hors tension.</summary>
    public (string Address, string Message) Mdiu
    {
        get
        {
            if (!Power || !MdiuPower)
                return ("", "");
            if (_mdiuError)
                return ("00", "00000");
            if (_readAddress >= 0)
                return (_shownAddress.ToString("00"), _readMessage);
            var k = _keyed.PadRight(7);
            return (k[..2], k[2..]);
        }
    }

    /// <summary>Compteur de l'IVI : « FWD_AFT », « L_R » ou « UP_DN » (trois chiffres, + 0,5
    /// puis partie entière comme le vrai).</summary>
    public string IviText(string axis)
    {
        if (!Power)
            return "";
        return ((int)Math.Floor(Math.Abs(Axis(axis)) + 0.5)).ToString("000");
    }

    private double Axis(string axis) => axis switch
    {
        "FWD_AFT" => Ivi.Y,
        "L_R" => Ivi.X,
        _ => Ivi.Z,
    };

    /// <summary>Voyant de sens de l'IVI (« FWD », « AFT », « L », « R », « UP », « DN »).</summary>
    public bool IviLamp(string lamp)
    {
        if (!Power)
            return false;
        return lamp switch
        {
            "FWD" => Ivi.Y >= 0.5,
            "AFT" => Ivi.Y <= -0.5,
            "R" => Ivi.X >= 0.5,
            "L" => Ivi.X <= -0.5,
            "UP" => Ivi.Z >= 0.5,
            "DN" => Ivi.Z <= -0.5,
            _ => false,
        };
    }
}
