using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Ordinateur de bord de Gemini (OBC IBM, SEDR 300 vol. II § 8) et ses afficheurs : MDIU
/// (clavier MDK et lecture MDR du panneau du pilote) et IVI (indicateur de vitesse
/// incrémentale du panneau du commandant).
///
/// Sélecteur COMPUTER (piédestal) : PRE LN (autocontrôle de 20 s à la mise sous tension),
///   ASC (ΔV d'insertion en orbite circulaire, affiché en continu), CTCH UP (ΔV inséré au
///   MDIU par le sol, adresses 25-27 ; sans insertion : réglage d'altitude vers l'orbite de
///   la cible), RNDZ (interception de la cible par le radar : problème de Lambert sur
///   l'arc de transfert de l'adresse 28, 130° comme à la TPI de Gemini ; START de nouveau
///   pendant le transfert = correction à mi-parcours vers le même point), TD PRE (point
///   d'amerrissage pour une rétrofusée à l'heure TR de l'adresse 41), RE-ENT
///   (ΔV de rétrofusée de l'adresse 47, rétrograde). START lance le calcul (voyant
///   COMP) ; un calcul impossible (pas de cible) allume MALF jusqu'à RESET.
///
/// IVI : vitesse restant à gagner sur les axes du vaisseau (ft/s, 0-999) : avant/arrière
///   (nez, +Y), gauche/droite (+X à droite), haut/bas (+Z vers la tête de l'équipage) ;
///   le voyant donne le sens de la poussée à appliquer. Une valeur calculée est tenue en
///   inertiel et reprojetée sur les axes à chaque instant (tout passe sur FWD quand le nez
///   est dans la bonne direction) ; l'accéléromètre la décompte pendant la poussée, et un
///   dépassement fait remonter le compteur avec le voyant opposé. Leviers IVI : réglage
///   manuel (compteurs liés aux axes), 1 ft/s par seconde puis 10 après 2 s.
///
/// MDIU : CLEAR efface le registre (pas la mémoire) ; les deux premiers chiffres frappés
///   forment l'adresse, les cinq suivants le message (premier chiffre 9 = signe moins) ;
///   ENTER range le message, READ OUT affiche l'adresse (relue toutes les 0,5 s). Une
///   frappe refusée (adresse inconnue, en lecture seule, message incomplet) affiche des zéros.
///
/// Adresses (ESTIMÉES : la table réelle du programme de vol n'est pas dans nos références ;
///   unités choisies pour tenir sur cinq chiffres) :
///   10 altitude (0,1 nmi), 11 apogée (0,1 nmi), 12 périgée (0,1 nmi), 13 vitesse inertielle
///   (ft/s), 14 pente de la trajectoire (0,01°), 15 période (0,1 min) ;
///   20 distance de la cible (0,01 nmi), 21 vitesse radiale (0,1 ft/s, + = éloignement),
///   22 site de la cible au-dessus de l'horizon local (0,01°), 23 temps restant avant
///   l'interception (s) ;
///   25, 26, 27 ΔV avant / droite / bas dans le repère horizontal local (0,1 ft/s ; écrits
///   par les calculs, modifiables) ; 28 arc de transfert du rendez-vous (0,1°, 1300) ;
///   41 temps restant avant la rétrofusée, TR (s, modifiable, décompte) ; 42 latitude et
///   43 longitude d'amerrissage prédites (0,01° et 0,1°) ; 44 durée rétro → amerrissage (s) ;
///   47 ΔV de rétrofusée (0,1 ft/s, 3000) ; 99 état de l'ordinateur (00000 : GO).
///
/// Directeur de vol : aiguilles des FDAI selon FDI SOURCE (voir <see cref="FlightDirector"/>).
/// </summary>
public sealed class GeminiObc
{
    /// <summary>Crans du sélecteur COMPUTER de S/C 12 (fig. 3-5), dans le sens horaire.</summary>
    public static readonly string[] ModeNames = ["PRE LN", "ASC", "CTCH UP", "RNDZ", "TD PRE", "RE-ENT"];

    public enum ObcMode { PreLaunch, Ascent, CatchUp, Rendezvous, TouchdownPredict, Reentry }

    private const double Ft = 0.3048;
    private const double Nmi = 1852.0;
    private const double SelfTest = 20.0;
    private const double Computation = 1.5;

    private static readonly int[] Writable = [25, 26, 27, 28, 41, 47];
    private static readonly int[] Readable = [10, 11, 12, 13, 14, 15, 20, 21, 22, 23, 25, 26, 27, 28, 41, 42, 43, 44, 47, 99];

    /// <summary>Module de rentrée pour la prévision d'amerrissage (ESTIMÉ : ~4 400 lb, Cd·S du bouclier).</summary>
    private const double EntryMass = 1995.0;
    private const double EntryDragArea = 4.0;

    // — Entrées (commandes du poste) —
    public bool Power { get; private set; } = true;
    public ObcMode Mode { get; private set; } = ObcMode.Ascent;
    public bool MdiuPower { get; private set; } = true;

    // — Voyants —
    public bool CompLight => Power && (_clock < _compUntil || _clock < _selfTestUntil);
    public bool MalfLight => Power && _malf;

    // — IVI : ft/s restant à gagner, sur les axes (manuel) ou en inertiel (calculé) —
    private DVec3 _iviBody;
    private DVec3 _iviWorld;
    private bool _iviInertial;
    private double _slewTime;

    /// <summary>Dernier ΔV calculé par START (m/s, repère du corps de référence).</summary>
    public DVec3 LastDv { get; private set; }

    /// <summary>Compteurs de l'IVI (ft/s) : X droite, Y avant, Z haut.</summary>
    public DVec3 Ivi { get; private set; }

    // — MDIU —
    private readonly Dictionary<int, int> _memory = new() { [25] = 0, [26] = 0, [27] = 0, [28] = 1300, [47] = 3000 };
    private string _keyed = "";
    private int _readAddress = -1;
    private string _readMessage = "";
    private double _readTimer;
    private bool _mdiuError;

    private double _clock;
    private double _compUntil = -1.0;
    private double _selfTestUntil = -1.0;
    private bool _malf;
    private double _interceptUt = double.NaN;
    private double _retroUt = double.NaN;
    private (double Lat, double Lon, double Ut)? _touchdown;
    private Vessel? _vessel;

    /// <summary>Le vaisseau a un poste de Gemini (sinon l'OBC ne tourne pas).</summary>
    public static bool Aboard(Vessel v) => v.Parts.Any(p => p.Id == "gemini_capsule");

    /// <summary>Un pas : commandes lues sur le poste (valeurs de départ s'il n'est pas
    /// construit), accéléromètre intégré, calcul continu du mode ASC, réglage manuel.</summary>
    public void Update(Game game, double dt)
    {
        var v = game.Vessel;
        if (!ReferenceEquals(v, _vessel))
        {
            // nouveau vaisseau actif (lancement, désamarrage) : l'IVI garde ses compteurs
            // sur les axes, la référence inertielle n'a plus de sens
            if (_iviInertial && _vessel is not null)
                FreezeToBody(_vessel);
            _vessel = v;
        }
        _clock += dt;
        var deck = game.CockpitIfBuilt is { SwitchTableId: GeminiSwitchActions.Table } c ? c : null;
        if (deck is not null)
            ReadSwitches(deck);
        if (!Power)
            return;

        // Accéléromètres de la plate-forme : ΔV mesuré décompté de ce qui reste à gagner
        // (au sol, la réaction du sol n'est pas une poussée).
        if (!v.Landed)
        {
            var measured = v.ProperAcceleration * (dt / Ft);
            if (_iviInertial)
                _iviWorld -= measured;
            else
                _iviBody -= v.Attitude.RotateInverse(measured);
        }

        if (Mode == ObcMode.Ascent && _clock >= _selfTestUntil)
            LoadInertial(InsertionDv(v));

        // Leviers IVI (haut / bas) : AFT, L et DN en haut, réglage manuel sur les axes.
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

        // Lecture MDIU : rafraîchie toutes les 0,5 s.
        if (_readAddress >= 0 && (_readTimer -= dt) <= 0.0)
        {
            _readTimer = 0.5;
            _readMessage = Value(game, _readAddress) is { } value ? Encode(value) : "00000";
        }
    }

    private void ReadSwitches(CockpitInterior deck)
    {
        var power = deck.SwitchState("PEDESTAL.COMPUTER") == 1;
        if (power && !Power)
            PowerUp();
        Power = power;
        MdiuPower = deck.SwitchState("PLT.MDIU_PWR") == 1;
        var mode = (ObcMode)Math.Clamp(deck.SwitchState("PEDESTAL.COMPUTER_MODE"), 0, ModeNames.Length - 1);
        if (mode != Mode)
            _interceptUt = double.NaN;
        Mode = mode;
    }

    private void PowerUp()
    {
        _selfTestUntil = _clock + SelfTest;
        _malf = false;
        _interceptUt = double.NaN;
    }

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
                _readAddress = -1;
                _mdiuError = false;
                return true;
            case "PLT.MDIU_READ_OUT":
                if (!Power || !MdiuPower)
                    return true;
                if (_keyed.Length == 2 && int.Parse(_keyed) is var a && Readable.Contains(a))
                {
                    _readAddress = a;
                    _readTimer = 0.0;
                }
                else
                    _mdiuError = true;
                return true;
            case "PLT.MDIU_ENTER":
                if (!Power || !MdiuPower)
                    return true;
                if (_keyed.Length == 7 && int.Parse(_keyed[..2]) is var address && Writable.Contains(address))
                {
                    if (address == 41)
                        _retroUt = game.System.Ut + Decode(_keyed[2..]);
                    else
                        _memory[address] = Decode(_keyed[2..]);
                    if (address == 28)
                        _interceptUt = double.NaN;
                }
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

    /// <summary>START : calcul du mode choisi, ΔV chargé sur l'IVI et dans les adresses 25-27.</summary>
    private void Start(Game game)
    {
        if (!Power || _clock < _selfTestUntil)
            return;
        _compUntil = _clock + Computation;
        var v = game.Vessel;
        DVec3? dv = null;
        switch (Mode)
        {
            case ObcMode.CatchUp:
            {
                var inserted = new DVec3(_memory[25], _memory[26], _memory[27]) * 0.1;
                if (inserted.LengthSquared() > 0.0)
                    dv = FromLocal(v, inserted) * Ft;
                else if (Target(game, radar: false) is { } t)
                    dv = HeightAdjust(v, t.Position.Length());
                break;
            }
            case ObcMode.Rendezvous:
                if (Target(game, radar: true) is { } target)
                    dv = Intercept(v, target, game.System.Ut);
                break;
            case ObcMode.Reentry:
            {
                var vel = v.Velocity;
                if (vel.LengthSquared() > 1.0)
                    dv = -vel.Normalized() * (_memory[47] * 0.1 * Ft);
                break;
            }
            case ObcMode.Ascent:
                dv = InsertionDv(v);
                break;
            case ObcMode.TouchdownPredict:
                if (!PredictTouchdown(game))
                {
                    _malf = true;
                    game.Log("OBC TD PRE : pas de point d'amerrissage (la trajectoire reste en orbite)");
                }
                return;
            default:
                return;
        }
        if (dv is not { } d)
        {
            _malf = true;
            game.Log($"OBC {ModeNames[(int)Mode]} : calcul impossible (pas de cible)");
            return;
        }
        LoadInertial(d);
        LastDv = d;
        var local = ToLocal(v, d / Ft);
        if (Mode != ObcMode.CatchUp || new DVec3(_memory[25], _memory[26], _memory[27]).LengthSquared() == 0.0)
            (_memory[25], _memory[26], _memory[27]) = (Tenths(local.X), Tenths(local.Y), Tenths(local.Z));
        game.Log($"OBC {ModeNames[(int)Mode]} : ΔV {d.Length() / Ft:0} ft/s sur l'IVI");
    }

    private static int Tenths(double x) => (int)Math.Clamp(Math.Round(x * 10.0), -9999, 89999);

    private void LoadInertial(DVec3 dvMetres)
    {
        _iviWorld = dvMetres / Ft;
        _iviInertial = true;
    }

    private void FreezeToBody(Vessel v)
    {
        _iviBody = v.Attitude.RotateInverse(_iviWorld);
        _iviInertial = false;
    }

    /// <summary>Cible sur la même orbite de corps ; au radar, à moins de 250 nmi.</summary>
    private static Vessel? Target(Game game, bool radar) =>
        game.LiveTarget is { } t && t.RefBody == game.Vessel.RefBody
            && (!radar || (t.Position - game.Vessel.Position).Length() < 250.0 * Nmi) ? t : null;

    // — Repère horizontal local : X avant (vitesse horizontale), Y droite, Z bas —
    private static (DVec3 Fwd, DVec3 Right, DVec3 Down) Local(Vessel v)
    {
        var up = v.Position.Normalized();
        var h = v.Velocity - up * v.Velocity.Dot(up);
        var fwd = h.LengthSquared() > 1e-6 ? h.Normalized() : up.Cross(DVec3.UnitY).Normalized();
        return (fwd, fwd.Cross(up).Normalized(), -up);
    }

    private static DVec3 FromLocal(Vessel v, DVec3 l)
    {
        var (f, r, d) = Local(v);
        return f * l.X + r * l.Y + d * l.Z;
    }

    private static DVec3 ToLocal(Vessel v, DVec3 w)
    {
        var (f, r, d) = Local(v);
        return new DVec3(w.Dot(f), w.Dot(r), w.Dot(d));
    }

    /// <summary>Insertion : vitesse circulaire horizontale dans le plan de la trajectoire.</summary>
    private static DVec3 InsertionDv(Vessel v)
    {
        var r = v.Position.Length();
        var (fwd, _, _) = Local(v);
        return fwd * Math.Sqrt(v.RefBody.Mu / r) - v.Velocity;
    }

    /// <summary>Catch-up sans insertion du sol : poussée horizontale qui porte l'apside
    /// opposée au rayon de l'orbite de la cible (premier tir d'un transfert de Hohmann).</summary>
    private static DVec3 HeightAdjust(Vessel v, double targetRadius)
    {
        var r = v.Position.Length();
        var a = (r + targetRadius) / 2.0;
        var need = Math.Sqrt(v.RefBody.Mu * (2.0 / r - 1.0 / a));
        var (fwd, _, _) = Local(v);
        return fwd * (need - v.Velocity.Dot(fwd));
    }

    /// <summary>Rendez-vous : arrivée sur la cible au bout de l'arc de transfert (adresse 28)
    /// parcouru par la cible ; une seconde pression vise le même instant d'arrivée.</summary>
    private DVec3? Intercept(Vessel v, Vessel target, double ut)
    {
        var orbit = target.OsculatingOrbit;
        if (double.IsNaN(_interceptUt) || _interceptUt - ut < 60.0)
        {
            var period = orbit.Period();
            if (!double.IsFinite(period))
                return null;
            _interceptUt = ut + period * (_memory[28] * 0.1 / 360.0);
        }
        var tof = _interceptUt - ut;
        var aim = orbit.PositionAt(target.Ut + tof);
        var normal = v.Position.Cross(v.Velocity);
        return TransferPlanner.Lambert(v.Position, aim, tof, v.RefBody.Mu, normal) is { } sol
            ? sol.V1 - v.Velocity : null;
    }

    /// <summary>
    /// TD PRE : rétrofusée à l'heure TR (adresse 41 ; sans TR, tout de suite), ΔV de l'adresse 47
    /// à l'opposé de la vitesse, puis vol balistique du module de rentrée dans l'atmosphère
    /// jusqu'au sol (le vrai programme prédisait l'arrivée à demi-portance). Latitude et
    /// longitude aux adresses 42 et 43, durée rétro → amerrissage à la 44.
    /// </summary>
    private bool PredictTouchdown(Game game)
    {
        var v = game.Vessel;
        var ut = game.System.Ut;
        if (double.IsNaN(_retroUt) || _retroUt < ut)
            _retroUt = ut;
        var orbit = v.OsculatingOrbit;
        var r = orbit.PositionAt(v.Ut + (_retroUt - ut));
        var vel = orbit.VelocityAt(v.Ut + (_retroUt - ut));
        vel -= vel.Normalized() * (_memory[47] * 0.1 * Ft);
        var path = TrajectoryPredictor.Predict(v.RefBody, v.Ground, r, vel, _retroUt, EntryMass, EntryDragArea);
        if (path?.Impact is not { } hit)
        {
            _touchdown = null;
            return false;
        }
        _touchdown = (hit.Latitude, hit.Longitude, hit.Ut);
        game.Log($"OBC TD PRE : amerrissage {hit.Latitude:0.00}°, {hit.Longitude:0.0}°, {(hit.Ut - _retroUt) / 60.0:0} min après la rétrofusée");
        return true;
    }

    /// <summary>
    /// Directeur de vol (aiguilles de la FDAI), erreurs en radians « où aller » : tangage +
    /// = cabrer, lacet + = à droite, roulis + = à droite. Source (FDI SOURCE) : 0 RDR (ligne de
    /// visée de la cible au radar), 1 PLAT (attitude horizontale locale, petit bout en avant,
    /// tête vers le haut), 2 COMP (direction de poussée du ΔV de l'IVI).
    /// </summary>
    public (double Roll, double Pitch, double Yaw) FlightDirector(Vessel v, Vessel? target, int source)
    {
        static (double, double) Aim(DVec3 b) => (Math.Atan2(b.Z, b.Y), Math.Atan2(b.X, b.Y));
        switch (source)
        {
            case 0:
            {
                if (!Power || target is null || target.RefBody != v.RefBody)
                    return (0, 0, 0);
                var rel = target.Position - v.Position;
                if (rel.Length() > 250.0 * Nmi)
                    return (0, 0, 0);
                var (p, y) = Aim(v.Attitude.RotateInverse(rel));
                return (0, p, y);
            }
            case 1:
            {
                if (v.Position.LengthSquared() < 1.0)
                    return (0, 0, 0);
                var (fwd, _, down) = Local(v);
                var nose = v.Attitude.RotateInverse(fwd);
                var head = v.Attitude.RotateInverse(-down);
                var (p, y) = Aim(nose);
                return (Math.Atan2(head.X, head.Z), p, y);
            }
            default:
            {
                if (!Power || Ivi.Length() < 0.5)
                    return (0, 0, 0);
                var (p, y) = Aim(Ivi);
                return (0, p, y);
            }
        }
    }

    /// <summary>État pour la sauvegarde (mémoire, IVI, heures de rendez-vous et de rétrofusée).</summary>
    public System.Text.Json.Nodes.JsonObject ToJson()
    {
        static System.Text.Json.Nodes.JsonArray Vec(DVec3 d) => [d.X, d.Y, d.Z];
        var memory = new System.Text.Json.Nodes.JsonObject();
        foreach (var (k, value) in _memory)
            memory[k.ToString()] = value;
        return new System.Text.Json.Nodes.JsonObject
        {
            ["memory"] = memory,
            ["ivi_inertial"] = _iviInertial,
            ["ivi_world"] = Vec(_iviWorld),
            ["ivi_body"] = Vec(_iviBody),
            ["intercept_ut"] = double.IsNaN(_interceptUt) ? null : _interceptUt,
            ["retro_ut"] = double.IsNaN(_retroUt) ? null : _retroUt,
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
        _iviInertial = (bool?)o["ivi_inertial"] ?? false;
        _iviWorld = Vec(o["ivi_world"]);
        _iviBody = Vec(o["ivi_body"]);
        _interceptUt = (double?)o["intercept_ut"] ?? double.NaN;
        _retroUt = (double?)o["retro_ut"] ?? double.NaN;
        _malf = (bool?)o["malf"] ?? false;
        _touchdown = null;
        _keyed = "";
        _readAddress = -1;
        _mdiuError = false;
    }

    /// <summary>Valeur d'une adresse, dans l'unité de la table (null : inconnue).</summary>
    private double? Value(Game game, int address)
    {
        var v = game.Vessel;
        var r = v.Position.Length();
        var body = v.RefBody.Radius;
        var t = Target(game, radar: true);
        var rel = t is null ? DVec3.Zero : t.Position - v.Position;
        return address switch
        {
            10 => (r - body) / Nmi * 10.0,
            11 => (v.Apoapsis() - body) / Nmi * 10.0,
            12 => (v.Periapsis() - body) / Nmi * 10.0,
            13 => v.Velocity.Length() / Ft,
            14 when v.Velocity.LengthSquared() < 1e-6 => 0.0,
            14 => Math.Asin(Math.Clamp(v.Velocity.Normalized().Dot(v.Position.Normalized()), -1.0, 1.0)) * 18000.0 / Math.PI,
            15 => double.IsFinite(v.Period()) ? v.Period() / 6.0 : 0.0,
            20 or 21 or 22 when t is null || rel.LengthSquared() < 1e-6 => 0.0,
            20 => t is null ? 0.0 : rel.Length() / Nmi * 100.0,
            21 => t is null ? 0.0 : (t.Velocity - v.Velocity).Dot(rel.Normalized()) / Ft * 10.0,
            22 => t is null ? 0.0 : Math.Asin(Math.Clamp(rel.Normalized().Dot(v.Position.Normalized()), -1.0, 1.0)) * 18000.0 / Math.PI,
            23 => double.IsNaN(_interceptUt) ? 0.0 : Math.Max(_interceptUt - game.System.Ut, 0.0),
            25 or 26 or 27 or 28 or 47 => _memory[address],
            41 => double.IsNaN(_retroUt) ? 0.0 : Math.Max(_retroUt - game.System.Ut, 0.0),
            42 => _touchdown is { } td42 ? td42.Lat * 100.0 : 0.0,
            43 => _touchdown is { } td43 ? td43.Lon * 10.0 : 0.0,
            44 => _touchdown is { } td44 && !double.IsNaN(_retroUt) ? Math.Max(td44.Ut - _retroUt, 0.0) : 0.0,
            99 => _malf ? 1.0 : 0.0,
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
                return (_readAddress.ToString("00"), _readMessage);
            var k = _keyed.PadRight(7);
            return (k[..2], k[2..]);
        }
    }

    /// <summary>Compteur de l'IVI : « FWD_AFT », « L_R » ou « UP_DN » (trois chiffres).</summary>
    public string IviText(string axis)
    {
        if (!Power)
            return "";
        return ((int)Math.Round(Math.Abs(Axis(axis)))).ToString("000");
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
