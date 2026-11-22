using System.Text.Json;
using System.Text.Json.Nodes;
using Brutal.GlfwApi;

namespace Apoapsis.Editor;

/// <summary>Commandes de vol réglables (page Options), dans l'ordre d'affichage.</summary>
public enum Command
{
    PitchUp, PitchDown, YawLeft, YawRight, RollLeft, RollRight,
    ThrottleUp, ThrottleDown, ThrottleFull, ThrottleCut, Stage,
    Sas, Rcs, SasStability, SasPrograde, SasRetrograde, SasRadialOut, SasRadialIn, SasNormalPlus, SasNormalMinus,
    TranslateLeft, TranslateRight, TranslateForward, TranslateBack, TranslateUp, TranslateDown,
    Gear, Brakes, BayDoors, SpeedBrake, Eva, Flag, Sample, Rover, Lights, Afterburner,
    Cockpit, Seat, CameraReset, Map, MissionControl, Kneeboard, CommNet, Dsky, WarpDown, WarpUp, StepDone,
}

/// <summary>
/// Touches des commandes de vol. Les codes sont ceux de GLFW (place physique, disposition
/// QWERTY) ; le nom affiché suit la disposition du clavier. Les réglages du joueur sont
/// dans <c>~/.config/apoapsis-brutal/touches.json</c> (les touches absentes gardent leur
/// valeur par défaut). Les modificateurs (Maj+B atelier, Maj+Tab, Alt+B frein de parc)
/// et les touches de fonction restent fixes.
/// </summary>
public static class Controls
{
    private static readonly (Command Command, string Label, int Key)[] Table =
    [
        (Command.PitchUp, "Tangage (piquer)", Glfw.Constants.GLFW_KEY_W),
        (Command.PitchDown, "Tangage (cabrer)", Glfw.Constants.GLFW_KEY_S),
        (Command.YawLeft, "Lacet gauche", Glfw.Constants.GLFW_KEY_A),
        (Command.YawRight, "Lacet droite", Glfw.Constants.GLFW_KEY_D),
        (Command.RollLeft, "Roulis gauche", Glfw.Constants.GLFW_KEY_Q),
        (Command.RollRight, "Roulis droite", Glfw.Constants.GLFW_KEY_E),
        (Command.ThrottleUp, "Gaz +", Glfw.Constants.GLFW_KEY_LEFT_SHIFT),
        (Command.ThrottleDown, "Gaz -", Glfw.Constants.GLFW_KEY_LEFT_CONTROL),
        (Command.ThrottleFull, "Pleins gaz", Glfw.Constants.GLFW_KEY_Z),
        (Command.ThrottleCut, "Couper les gaz", Glfw.Constants.GLFW_KEY_X),
        (Command.Stage, "Étage suivant", Glfw.Constants.GLFW_KEY_SPACE),
        (Command.Sas, "SAS", Glfw.Constants.GLFW_KEY_T),
        (Command.Rcs, "RCS", Glfw.Constants.GLFW_KEY_R),
        (Command.SasStability, "SAS stabilité", Glfw.Constants.GLFW_KEY_1),
        (Command.SasPrograde, "SAS prograde", Glfw.Constants.GLFW_KEY_2),
        (Command.SasRetrograde, "SAS rétrograde", Glfw.Constants.GLFW_KEY_3),
        (Command.SasRadialOut, "SAS radial +", Glfw.Constants.GLFW_KEY_4),
        (Command.SasRadialIn, "SAS radial -", Glfw.Constants.GLFW_KEY_5),
        (Command.SasNormalPlus, "SAS normal +", Glfw.Constants.GLFW_KEY_6),
        (Command.SasNormalMinus, "SAS normal -", Glfw.Constants.GLFW_KEY_7),
        (Command.TranslateLeft, "RCS gauche", Glfw.Constants.GLFW_KEY_LEFT),
        (Command.TranslateRight, "RCS droite", Glfw.Constants.GLFW_KEY_RIGHT),
        (Command.TranslateForward, "RCS avant / rouler", Glfw.Constants.GLFW_KEY_UP),
        (Command.TranslateBack, "RCS arrière / reculer", Glfw.Constants.GLFW_KEY_DOWN),
        (Command.TranslateUp, "RCS haut", Glfw.Constants.GLFW_KEY_PAGE_UP),
        (Command.TranslateDown, "RCS bas", Glfw.Constants.GLFW_KEY_PAGE_DOWN),
        (Command.Gear, "Train", Glfw.Constants.GLFW_KEY_G),
        (Command.Brakes, "Freins", Glfw.Constants.GLFW_KEY_F),
        (Command.BayDoors, "Portes de soute", Glfw.Constants.GLFW_KEY_O),
        (Command.SpeedBrake, "Aérofrein", Glfw.Constants.GLFW_KEY_L),
        (Command.Afterburner, "Postcombustion", Glfw.Constants.GLFW_KEY_9),
        (Command.Eva, "Sortie / retour à bord", Glfw.Constants.GLFW_KEY_H),
        (Command.Flag, "Planter un drapeau", Glfw.Constants.GLFW_KEY_P),
        (Command.Sample, "Échantillon", Glfw.Constants.GLFW_KEY_K),
        (Command.Rover, "Déployer le rover", Glfw.Constants.GLFW_KEY_J),
        (Command.Lights, "Projecteurs (allumer / éteindre)", Glfw.Constants.GLFW_KEY_APOSTROPHE),
        (Command.Cockpit, "Vue cockpit", Glfw.Constants.GLFW_KEY_C),
        (Command.Seat, "Changer de place (poste biplace)", Glfw.Constants.GLFW_KEY_8),
        (Command.CameraReset, "Recentrer la caméra", Glfw.Constants.GLFW_KEY_V),
        (Command.Map, "Carte", Glfw.Constants.GLFW_KEY_M),
        (Command.MissionControl, "Centre de mission", Glfw.Constants.GLFW_KEY_U),
        (Command.Kneeboard, "Planchette (DSKY, procédures)", Glfw.Constants.GLFW_KEY_I),
        (Command.StepDone, "Procédure : étape faite (« Fait »)", Glfw.Constants.GLFW_KEY_ENTER),
        (Command.CommNet, "Réseau sur la carte", Glfw.Constants.GLFW_KEY_N),
        (Command.Dsky, "DSKY", Glfw.Constants.GLFW_KEY_Y),
        (Command.WarpDown, "Accéléré -", Glfw.Constants.GLFW_KEY_COMMA),
        (Command.WarpUp, "Accéléré +", Glfw.Constants.GLFW_KEY_PERIOD),
    ];

    private static readonly Dictionary<Command, int> Keys = Table.ToDictionary(t => t.Command, t => t.Key);
    private static readonly HashSet<int> Down = [];

    public static IEnumerable<(Command Command, string Label)> All => Table.Select(t => (t.Command, t.Label));

    public static int KeyOf(Command c) => Keys[c];

    public static int DefaultOf(Command c) => Table.First(t => t.Command == c).Key;

    /// <summary>Fichier des réglages : <see cref="Apoapsis.Core.DataPaths.UserConfig"/>/apoapsis-brutal/touches.json.</summary>
    public static string Path
    {
        get
        {
            return System.IO.Path.Combine(Apoapsis.Core.DataPaths.UserConfig, "apoapsis-brutal", "touches.json");
        }
    }

    public static void Load()
    {
        try
        {
            if (!File.Exists(Path) || JsonNode.Parse(File.ReadAllText(Path)) is not JsonObject json)
                return;
            foreach (var (name, value) in json)
                if (Enum.TryParse<Command>(name, out var c) && value?.GetValueKind() == JsonValueKind.Number)
                    Keys[c] = (int)value;
            Gamepad.InvertPitch = json["manette.inverser"]?.GetValueKind() == JsonValueKind.True;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[apoapsis] touches illisibles ({e.Message}) : valeurs par défaut");
        }
    }

    /// <summary>Enregistre les touches qui diffèrent des valeurs par défaut.</summary>
    public static void Save()
    {
        var json = new JsonObject();
        foreach (var (c, _, key) in Table)
            if (Keys[c] != key)
                json[c.ToString()] = Keys[c];
        if (Gamepad.InvertPitch)
            json["manette.inverser"] = true;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[apoapsis] touches non enregistrées : {e.Message}");
        }
    }

    /// <summary>Affecte une touche ; la commande qui l'avait prend l'ancienne touche de celle-ci (échange).</summary>
    public static void Bind(Command c, int key)
    {
        var old = Keys[c];
        foreach (var other in Keys.Where(k => k.Key != c && k.Value == key).Select(k => k.Key).ToList())
            Keys[other] = old;
        Keys[c] = key;
    }

    public static void ResetAll()
    {
        foreach (var (c, _, key) in Table)
            Keys[c] = key;
    }

    public static bool Held(GlfwWindow window, Command c) => KeyDown(window, Keys[c]);

    /// <summary>Touche enfoncée : clavier, ou appui simulé par <c>APOAPSIS_TOUCHES</c>.</summary>
    public static bool KeyDown(GlfwWindow window, int key) =>
        Glfw.PInvoke.GetKey(window, key) == Glfw.Constants.GLFW_PRESS || Simulated(key);

    /// <summary>
    /// APOAPSIS_TOUCHES=265:9-17,87:20-22 : touches GLFW tenues de t1 à t2 s après le lancement (captures et
    /// vérification des commandes sans toucher au vrai clavier).
    /// </summary>
    private static readonly (int Key, double From, double To)[] SimulatedKeys =
        (Environment.GetEnvironmentVariable("APOAPSIS_TOUCHES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(e => e.Split(':', '-'))
        .Where(f => f.Length == 3)
        .Select(f => (int.Parse(f[0]), double.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture),
            double.Parse(f[2], System.Globalization.CultureInfo.InvariantCulture)))
        .ToArray();

    private static readonly System.Diagnostics.Stopwatch Since = System.Diagnostics.Stopwatch.StartNew();

    private static bool Simulated(int key)
    {
        if (SimulatedKeys.Length == 0)
            return false;
        var t = Since.Elapsed.TotalSeconds;
        foreach (var (k, from, to) in SimulatedKeys)
            if (k == key && t >= from && t < to)
                return true;
        return false;
    }

    /// <summary>Front montant (une action par appui), suivi par commande.</summary>
    public static bool Edge(GlfwWindow window, Command c)
    {
        var down = Held(window, c);
        var key = (int)c;
        var was = Down.Contains(key);
        if (down)
            Down.Add(key);
        else
            Down.Remove(key);
        return down && !was;
    }

    /// <summary>Nom de touche affichable, selon la disposition du clavier.</summary>
    public static string Name(int key)
    {
        var special = key switch
        {
            Glfw.Constants.GLFW_KEY_SPACE => "Espace",
            Glfw.Constants.GLFW_KEY_LEFT_SHIFT => "Maj gauche",
            Glfw.Constants.GLFW_KEY_RIGHT_SHIFT => "Maj droite",
            Glfw.Constants.GLFW_KEY_LEFT_CONTROL => "Ctrl gauche",
            Glfw.Constants.GLFW_KEY_RIGHT_CONTROL => "Ctrl droit",
            Glfw.Constants.GLFW_KEY_LEFT_ALT => "Alt",
            Glfw.Constants.GLFW_KEY_RIGHT_ALT => "Alt Gr",
            Glfw.Constants.GLFW_KEY_LEFT => "Flèche gauche",
            Glfw.Constants.GLFW_KEY_RIGHT => "Flèche droite",
            Glfw.Constants.GLFW_KEY_UP => "Flèche haut",
            Glfw.Constants.GLFW_KEY_DOWN => "Flèche bas",
            Glfw.Constants.GLFW_KEY_PAGE_UP => "Page haut",
            Glfw.Constants.GLFW_KEY_PAGE_DOWN => "Page bas",
            Glfw.Constants.GLFW_KEY_HOME => "Début",
            Glfw.Constants.GLFW_KEY_END => "Fin",
            Glfw.Constants.GLFW_KEY_INSERT => "Inser",
            Glfw.Constants.GLFW_KEY_DELETE => "Suppr",
            Glfw.Constants.GLFW_KEY_ENTER => "Entrée",
            Glfw.Constants.GLFW_KEY_TAB => "Tab",
            Glfw.Constants.GLFW_KEY_BACKSPACE => "Retour arrière",
            >= Glfw.Constants.GLFW_KEY_KP_0 and <= Glfw.Constants.GLFW_KEY_KP_9 => $"Pavé {key - Glfw.Constants.GLFW_KEY_KP_0}",
            _ => null,
        };
        if (special is not null)
            return special;
        var name = Glfw.GetKeyName((GlfwKey)key, 0);
        return string.IsNullOrEmpty(name) ? $"#{key}" : name.ToUpperInvariant();
    }

    /// <summary>Nom de la touche actuelle de la commande dont la touche par défaut est <paramref name="defaultKey"/> (consignes des tutoriels).</summary>
    public static string NameForDefault(int defaultKey) =>
        Table.FirstOrDefault(t => t.Key == defaultKey) is { Label: not null } t ? Name(Keys[t.Command]) : Name(defaultKey);

    /// <summary>Commande en attente d'une nouvelle touche (page Options), null sinon.</summary>
    public static Command? Listening;

    /// <summary>Codes GLFW valides (les trous de la table font râler GLFW).</summary>
    private static readonly int[] ValidKeys =
    [
        32, 39, .. Enumerable.Range(44, 14), 59, 61, .. Enumerable.Range(65, 29), 96, 161, 162,
        .. Enumerable.Range(256, 14), .. Enumerable.Range(280, 5), .. Enumerable.Range(290, 25),
        .. Enumerable.Range(320, 17), .. Enumerable.Range(340, 8),
    ];

    /// <summary>
    /// En attente d'une touche : la première enfoncée devient celle de la commande
    /// (Échap annule). Renvoie vrai tant que l'attente avale le clavier.
    /// </summary>
    public static bool PollListening(GlfwWindow window)
    {
        if (Listening is not { } c)
            return false;
        if (Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_ESCAPE) == Glfw.Constants.GLFW_PRESS)
        {
            Listening = null;
            return true;
        }
        foreach (var k in ValidKeys)
            if (Glfw.PInvoke.GetKey(window, k) == Glfw.Constants.GLFW_PRESS)
            {
                Bind(c, k);
                Save();
                Listening = null;
                Down.Add((int)c); // pas de déclenchement au relâché du même appui
                break;
            }
        return true;
    }
}
