namespace Apoapsis.Game;

/// <summary>Format affiché par un écran MEDS de la navette.</summary>
public enum MedsPage { Pfd, OmsMps, HydApu, Spi, Dps, Cctv }

/// <summary>
/// Écrans du poste de la navette (MEDS : 11 écrans MDU) et claviers DPS (C2, commandant et
/// pilote), d'après le SCOM (2.7 DPS, 2.8 MEDS). Chaque écran a son format, choisi par ses
/// touches de bord (Key1 UP, Key2 FLT INST, Key3 SUBSYS, Key4 DPS, Key5 CCTV) et son
/// interrupteur (Power). Les pages DPS suivent le clavier de leur côté : OPS nnn PRO
/// (programme), SPEC nn PRO (page spécialisée), RESUME, CLEAR, SYS SUMM, FAULT SUMM.
/// État pur (sans dessin) : Apoapsis.Editor/ShuttleMedsUi le dessine dans la toile.
/// </summary>
public sealed class ShuttleMeds
{
    /// <summary>Clavier DPS : ligne de saisie, programme (OPS) et page spécialisée affichée.</summary>
    public sealed class Keyboard
    {
        public string Scratch = "";
        public int Ops = 201;          // OPS 2, mode majeur 201 (orbite : UNIV PTG)
        public int Spec;               // 0 : page du mode majeur
        public string Message = "";
    }

    public sealed class Screen
    {
        public MedsPage Page;
        public bool On = true;
        public string Side = "CDR";    // clavier qui commande ses pages DPS
    }

    /// <summary>Train armé (LDG GEAR ARM) ; au moins un GPC alimenté (pages DPS).</summary>
    public bool GearArmed;
    public bool ChuteArmed;
    public bool GpcOn = true;

    public readonly Keyboard Cdr = new();
    public readonly Keyboard Plt = new();
    public readonly Dictionary<string, Screen> Screens = [];

    /// <summary>Format initial des écrans, comme en orbite (SCOM 2.8, configuration nominale).</summary>
    public ShuttleMeds()
    {
        void Add(string name, MedsPage page, string side) => Screens[name] = new Screen { Page = page, Side = side };
        Add("F6.CDR1", MedsPage.Pfd, "CDR");
        Add("F6.CDR2", MedsPage.OmsMps, "CDR");
        Add("F7.CRT1", MedsPage.Dps, "CDR");
        Add("F7.CRT3", MedsPage.Dps, "CDR");
        Add("F7.MFD1", MedsPage.Spi, "CDR");
        Add("F7.CRT2", MedsPage.Dps, "PLT");
        Add("F7.MFD2", MedsPage.HydApu, "PLT");
        Add("F8.PLT1", MedsPage.OmsMps, "PLT");
        Add("F8.PLT2", MedsPage.Pfd, "PLT");
        Add("A3.MON1", MedsPage.Cctv, "CDR");
        Add("A3.MON2", MedsPage.Cctv, "CDR");
    }

    public Keyboard KeyboardOf(Screen s) => s.Side == "PLT" ? Plt : Cdr;

    /// <summary>Format initial d'un écran (touche UP).</summary>
    private static MedsPage Home(string name) => name switch
    {
        "F6.CDR1" or "F8.PLT2" => MedsPage.Pfd,
        "F6.CDR2" or "F8.PLT1" => MedsPage.OmsMps,
        "F7.MFD1" => MedsPage.Spi,
        "F7.MFD2" => MedsPage.HydApu,
        "A3.MON1" or "A3.MON2" => MedsPage.Cctv,
        _ => MedsPage.Dps,
    };

    /// <summary>
    /// Touche d'un écran (&lt;panneau&gt;.&lt;MDU&gt;.KeyN, .Power) ou d'un clavier
    /// (C2.KEYBOARD_CDR.Key_X). Vrai si la touche a été reconnue.
    /// </summary>
    public bool Press(string node)
    {
        var dot = node.LastIndexOf('.');
        if (dot < 0)
            return false;
        // « Key__.001 » : Blender a numéroté les touches « - », « + » et « . » homonymes.
        if (node.EndsWith(".001", StringComparison.Ordinal) || node.EndsWith(".002", StringComparison.Ordinal))
        {
            var key = node.EndsWith(".001", StringComparison.Ordinal) ? "+" : ".";
            node = node[..^4];
            return KeyboardKey(node[..node.LastIndexOf('.')], key);
        }
        var owner = node[..dot];
        var part = node[(dot + 1)..];
        if (owner.Contains(".KEYBOARD_", StringComparison.Ordinal) && part.StartsWith("Key_", StringComparison.Ordinal))
        {
            var label = part[4..];
            return KeyboardKey(owner, label == "_" ? "-" : label);
        }
        if (!Screens.TryGetValue(owner, out var screen))
            return false;
        switch (part)
        {
            case "Power":
                screen.On = !screen.On;
                return true;
            case "Key1":
                screen.Page = Home(owner);
                return true;
            case "Key2":
                screen.Page = MedsPage.Pfd;
                return true;
            case "Key3":
                // SUBSYS : OMS/MPS, puis HYD/APU, puis surfaces (SPI).
                screen.Page = screen.Page switch
                {
                    MedsPage.OmsMps => MedsPage.HydApu,
                    MedsPage.HydApu => MedsPage.Spi,
                    _ => MedsPage.OmsMps,
                };
                return true;
            case "Key4":
                screen.Page = MedsPage.Dps;
                return true;
            case "Key5":
                screen.Page = MedsPage.Cctv;
                return true;
            case "Key6":
                // GPC/CRT : l'écran passe sur le clavier de l'autre siège.
                screen.Side = screen.Side == "PLT" ? "CDR" : "PLT";
                return true;
        }
        return false;
    }

    /// <summary>Touche d'un clavier DPS (C2.KEYBOARD_CDR ou _PLT).</summary>
    public bool KeyboardKey(string keyboard, string key)
    {
        var k = keyboard.EndsWith("_PLT", StringComparison.Ordinal) ? Plt : Cdr;
        switch (key)
        {
            case "OPS" or "SPEC" or "ITEM":
                k.Scratch = key + " ";
                k.Message = "";
                break;
            case "CLEAR":
                // Comme à bord : efface d'abord le dernier caractère, puis la ligne.
                k.Scratch = k.Scratch.Length > 0 && !k.Scratch.EndsWith(' ') ? k.Scratch[..^1] : "";
                break;
            case "RESUME":
                k.Spec = 0;
                k.Scratch = "";
                break;
            case "SYS_SUMM":
                k.Spec = k.Spec == 18 ? 19 : 18;
                break;
            case "FAULT_SUMM":
                k.Spec = 99;
                break;
            case "MSG_RESET" or "ACK":
                k.Message = "";
                break;
            case "PRO" or "EXEC":
                Proceed(k);
                break;
            default:
                if (key.Length == 1 && (char.IsDigit(key[0]) || key is "-" or "+" or "."))
                    k.Scratch += key;
                else
                    return false;
                break;
        }
        return true;
    }

    /// <summary>Pages spécialisées connues (SPEC nn) et programmes (OPS nnn) du logiciel de vol.</summary>
    public static readonly int[] KnownSpecs = [18, 19, 20, 23, 50, 99];
    public static readonly int[] KnownOps = [101, 102, 103, 104, 105, 106, 201, 202, 301, 302, 303, 304, 305];

    private static void Proceed(Keyboard k)
    {
        var words = k.Scratch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 2 && int.TryParse(words[1], out var n))
        {
            if (words[0] == "OPS" && KnownOps.Contains(n))
                (k.Ops, k.Spec) = (n, 0);
            else if (words[0] == "SPEC" && KnownSpecs.Contains(n))
                k.Spec = n;
            else if (words[0] != "ITEM")
                k.Message = "ILLEGAL ENTRY";
        }
        else if (words.Length > 0)
            k.Message = "ILLEGAL ENTRY";
        k.Scratch = "";
    }

    /// <summary>Titre de la page DPS affichée par un clavier.</summary>
    public static string DpsTitle(Keyboard k) => k.Spec switch
    {
        18 => "GNC SYS SUMM 1",
        19 => "GNC SYS SUMM 2",
        20 => "DAP CONFIG",
        23 => "RCS",
        50 => "HORIZ SIT",
        99 => "FAULT",
        _ => k.Ops switch
        {
            101 => "LAUNCH TRAJ",
            102 => "LAUNCH TRAJ 2",
            103 => "MECO",
            104 or 105 => "OMS MNVR INSERT",
            106 => "OMS MNVR COAST",
            201 => "UNIV PTG",
            202 => "ORBIT MNVR EXEC",
            301 or 302 or 303 => "DEORB MNVR",
            304 => "ENTRY TRAJ",
            305 => "VERT SIT",
            _ => "",
        },
    };
}
