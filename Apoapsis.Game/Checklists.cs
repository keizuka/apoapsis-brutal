using System.Text.Json;
using Apoapsis.Agc;

namespace Apoapsis.Game;

/// <summary>
/// Étape d'une procédure : levier (Switch, State), cache (Cover), bouton, séquence DSKY (et PROG attendu) ou manuelle.
/// <paramref name="Condition"/> : état du vol qui valide aussi l'étape (« absent:saturn_s1c », « orbit:earth:150 »…, voir
/// <see cref="Game.ProcedureCondition"/>) ; seule, l'étape attend cet état (la commande éventuelle reste en surbrillance).
/// <paramref name="Plan"/> : étape de préparation (« node:tli:110 », « burn:loi », « checklist:lm_descent ») que le jeu exécute
/// en y arrivant (nœuds calculés, étapes de la poussée guidée insérées à la suite). <paramref name="Chapter"/> : titre de la
/// phase de vol qui commence à cette étape.
/// </summary>
public sealed record ChecklistStep(string Text, string? Switch, string? Cover, string? Button, int State, string? Dsky, string? Prog, bool Manual,
    string? Condition = null, string? Plan = null, string? Chapter = null, string? Say = null);

public sealed record Checklist(string Id, string Title, string Phase, IReadOnlyList<ChecklistStep> Steps, string Vehicle = "CSM",
    string Program = "", string Description = "");

/// <summary>Planchette du DSKY : séquences utiles, programmes, verbes, noms (Data/checklists/agc_*.json).</summary>
public sealed record AgcReference(string Rope, IReadOnlyList<(string Title, string Keys, string Text)> Recipes,
    IReadOnlyList<(string Code, string Name)> Programs, IReadOnlyList<(string Code, string Name)> Verbs, IReadOnlyList<(string Code, string Name)> Nouns);

/// <summary>
/// Procédures interactives (Data/checklists/apollo_cm.json) : l'étape en cours désigne la commande
/// à manœuvrer (surbrillance dans le poste) et se valide d'elle-même quand la commande est dans la
/// bonne position, la séquence DSKY tapée (et PROG affiché), ou par « Fait ». Une procédure peut être
/// lancée par l'équipage (planchette) ou par le sol (CAPCOM, réseau).
/// </summary>
public sealed class ChecklistRunner
{
    private static JsonDocument Load(string name)
    {
        var asm = typeof(Apoapsis.Core.SwitchTable).Assembly;
        var res = asm.GetManifestResourceNames().First(n => n.EndsWith(".checklists." + name + ".json", StringComparison.Ordinal));
        return JsonDocument.Parse(asm.GetManifestResourceStream(res)!);
    }

    public static readonly IReadOnlyList<Checklist> Library = LoadLibrary();
    private static readonly AgcReference Luminary = LoadReference("agc_luminary099");
    private static readonly AgcReference Comanche = LoadReference("agc_comanche055");

    /// <summary>Planchette du logiciel de vol chargé (Comanche055 au CSM, Luminary099 sinon).</summary>
    public static AgcReference ReferenceFor(bool commandModule) => commandModule ? Comanche : Luminary;

    private static List<Checklist> LoadLibrary() =>
        [.. LoadFile("apollo_cm"), .. LoadFile("apollo_lm"), .. LoadFile("apollo_programs_cm"), .. LoadFile("apollo_programs_lm"),
         .. LoadFile("navette_ov104"), .. LoadFile("apollo_mission"), .. LoadFile("navette_mission"),
         .. LoadFile("mercury_mission"), .. LoadFile("gemini_mission"), .. LoadFile("vostok_mission")];

    /// <summary>Planchette de l'orbiteur (GPC PASS) : recettes au clavier DPS, programmes OPS, pages SPEC, touches.</summary>
    public sealed record GpcReference(string Rope, IReadOnlyList<(string Title, string Keys, string Text)> Recipes,
        IReadOnlyList<(string Code, string Name)> Programs, IReadOnlyList<(string Code, string Name)> Specs,
        IReadOnlyList<(string Code, string Name)> Keys);

    public static readonly GpcReference Gpc = LoadGpc("gpc_ov104");

    private static GpcReference LoadGpc(string name)
    {
        using var doc = Load(name);
        var r = doc.RootElement;
        List<(string, string)> Pairs(string k) => [.. r.GetProperty(k).EnumerateArray()
            .Where(a => a[0].GetString() is { Length: > 0 })
            .Select(a => (a[0].GetString()!, a[1].GetString()!))];
        return new GpcReference(r.GetProperty("rope"u8).GetString()!,
            [.. r.GetProperty("recipes"u8).EnumerateArray().Select(e => (e.GetProperty("title"u8).GetString()!, e.GetProperty("keys"u8).GetString()!, e.GetProperty("text"u8).GetString()!))],
            Pairs("programs"), Pairs("specs"), Pairs("nouns"));
    }

    /// <summary>Procédure d'un programme (« P40 ») pour un véhicule (« CSM », « LM »), ou null.</summary>
    public static Checklist? ForProgram(string program, string vehicle) =>
        Library.FirstOrDefault(c => c.Program == program && c.Vehicle == vehicle);

    private static List<Checklist> LoadFile(string name)
    {
        using var doc = Load(name);
        static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) ? v.GetString() : null;
        return [.. doc.RootElement.GetProperty("checklists"u8).EnumerateArray().Select(c => new Checklist(S(c, "id")!, S(c, "title")!, S(c, "phase") ?? "",
            [.. c.GetProperty("steps"u8).EnumerateArray().Select(s => new ChecklistStep(S(s, "text")!, S(s, "switch"), S(s, "cover"), S(s, "button"),
                s.TryGetProperty("state"u8, out var st) ? st.GetInt32() : 1, S(s, "dsky"), S(s, "prog"),
                s.TryGetProperty("manual"u8, out var m) && m.GetBoolean(), S(s, "cond"), S(s, "plan"), S(s, "chapter"), S(s, "say")))], S(c, "vehicle") ?? "CSM",
            S(c, "program") ?? "", S(c, "desc") ?? ""))];
    }

    private static AgcReference LoadReference(string name)
    {
        using var doc = Load(name);
        var r = doc.RootElement;
        List<(string, string)> Pairs(string k) => [.. r.GetProperty(k).EnumerateArray().Select(a => (a[0].GetString()!, a[1].GetString()!))];
        return new AgcReference(r.GetProperty("rope"u8).GetString()!,
            [.. r.GetProperty("recipes"u8).EnumerateArray().Select(e => (e.GetProperty("title"u8).GetString()!, e.GetProperty("keys"u8).GetString()!, e.GetProperty("text"u8).GetString()!))],
            Pairs("programs"), Pairs("verbs"), Pairs("nouns"));
    }

    /// <summary>« V37E00E » → touches (V, N, E, P=PRO, C=CLR, R=RSET, K=KEY REL, + -, chiffres).</summary>
    public static DskyKey[] Parse(string keys) => [.. keys.Select(c => c switch
    {
        'V' => DskyKey.Verb, 'N' => DskyKey.Noun, 'E' => DskyKey.Enter, 'P' => DskyKey.Pro, 'C' => DskyKey.Clear,
        'R' => DskyKey.Reset, 'K' => DskyKey.KeyRel, '+' => DskyKey.Plus, '-' => DskyKey.Minus,
        '0' => DskyKey.D0, _ => (DskyKey)(c - '0'),
    })];

    public Checklist? Active { get; private set; }
    public int Index { get; private set; }
    public string From { get; private set; } = "";
    public ChecklistStep? Step => Active is { } a && Index < a.Steps.Count ? a.Steps[Index] : null;

    /// <summary>Progression de la séquence DSKY de l'étape (touches justes tapées).</summary>
    public int KeyIndex { get; private set; }
    private bool _pressed;

    /// <summary>Appelé à chaque changement d'étape (compte rendu au sol).</summary>
    public event Action<ChecklistRunner>? Progress;

    public bool Start(string id, string from = "")
    {
        if (Library.FirstOrDefault(c => c.Id == id) is not { } c)
            return false;
        Start(c, from);
        return true;
    }

    /// <summary>Lance une procédure construite à la volée (poussée guidée, par exemple).</summary>
    public void Start(Checklist c, string from = "")
    {
        (Active, Index, From, KeyIndex, _pressed) = (c, 0, from, 0, false);
        Progress?.Invoke(this);
    }

    /// <summary>Séquence DSKY de la planchette (« Montrer ») : procédure d'une étape.</summary>
    public void StartKeys(string title, string keys)
    {
        var c = new Checklist("dsky", title, "DSKY", [new ChecklistStep(title, null, null, null, 1, keys, null, false)]);
        (Active, Index, From, KeyIndex, _pressed) = (c, 0, "", 0, false);
    }

    public void Abort() => (Active, Index) = (null, 0);

    /// <summary>Dernière procédure menée jusqu'au bout (identifiant), null si aucune.</summary>
    public string? Completed { get; private set; }

    public void Next()
    {
        if (Active is null)
            return;
        (Index, KeyIndex, _pressed, _verifiedAt) = (Index + 1, 0, false, null);
        Progress?.Invoke(this);
        if (Index >= Active.Steps.Count)
        {
            Completed = Active.Id;
            Active = null;
        }
    }

    public void Back() => (Index, KeyIndex, _pressed) = (Math.Max(Index - 1, 0), 0, false);

    /// <summary>Insère <paramref name="steps"/> juste après l'étape en cours (poussée guidée calculée en vol).</summary>
    public void InsertAfterCurrent(IReadOnlyList<ChecklistStep> steps)
    {
        if (Active is not { } a || steps.Count == 0)
            return;
        var list = a.Steps.ToList();
        list.InsertRange(Math.Min(Index + 1, list.Count), steps);
        Active = a with { Steps = list };
    }

    /// <summary>Phase de vol de l'étape en cours : le dernier chapitre ouvert à cette étape ou avant.</summary>
    public string? Chapter => Active is { } a ? a.Steps.Take(Index + 1).LastOrDefault(s => s.Chapter is not null)?.Chapter : null;

    /// <summary>Prochaine touche DSKY à presser (surbrillance), ou null.</summary>
    public DskyKey? NextKey => Step?.Dsky is { } k && KeyIndex < k.Length ? Parse(k)[KeyIndex] : null;

    public void OnKey(DskyKey key)
    {
        if (Step?.Dsky is not { } keys)
            return;
        var seq = Parse(keys);
        KeyIndex = KeyIndex < seq.Length && seq[KeyIndex] == key ? KeyIndex + 1 : key == seq[0] ? 1 : 0;
    }

    public void OnSwitch(string name) => _pressed |= Step?.Button == name;

    /// <summary>Valide l'étape si la commande est en place (ou la séquence tapée et PROG affiché).</summary>
    public void Update(CockpitInterior? c, Dsky? dsky, Func<string, bool>? condition = null)
    {
        if (Step is not { } s || s.Manual || s.Plan is not null)
            return;
        var done = s.Condition is { } cond && condition?.Invoke(cond) == true || s switch
        {
            { Switch: { } sw } => c?.SwitchState(sw) == s.State,
            { Cover: { } cv } => c?.CoverState(cv) == s.State,
            { Button: not null } => _pressed,
            { Dsky: { } k } => KeyIndex >= Parse(k).Length && (s.Prog is null || dsky?.Prog == s.Prog),
            { Prog: { } p } => dsky?.Prog == p,
            _ => false,
        };
        // Étape validée : affichée « vérifié » 0,8 s, puis la suivante (rien ne passe en silence).
        var now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
        if (!done)
            _verifiedAt = null;
        else if (_verifiedAt is null)
            _verifiedAt = now;
        if (_verifiedAt is { } at && now - at >= VerifyDelay)
            Next();
    }

    private double? _verifiedAt;

    /// <summary>Durée d'affichage d'une étape vérifiée avant la suivante (s).</summary>
    public double VerifyDelay { get; set; } = 0.8;

    /// <summary>L'étape en cours est faite (affichage « vérifié » avant de passer).</summary>
    public bool Verified => _verifiedAt is not null;


}
