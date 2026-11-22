using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Planchette de genou (touche I) : menu des manœuvres guidées, séquences DSKY utiles (« Montrer » met chaque touche en
/// évidence sur le DSKY du poste), programmes, verbes et noms du logiciel de vol, procédures à
/// lancer ; et la fenêtre de l'étape en cours d'une procédure (aussi lancée par le sol).
/// </summary>
public static class KneeboardUi
{
    // APOAPSIS_PLANCHETTE=1 : ouverte au départ (captures).
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_PLANCHETTE") == "1";

    private static readonly float4 Ink = new(0.12f, 0.1f, 0.08f, 1f);
    private static readonly float4 Red = new(0.6f, 0.08f, 0.05f, 1f);

    private static void T(float4 c, string s) => Safe.TextColored(c, Latin(s));

    /// <summary>Texte pour la police ImGui (Latin-1 seulement) : Δ → D, œ → oe, « % » doublé.</summary>
    public static string Latin(string s) =>
        s.Replace("Δ", "D").Replace("œ", "oe").Replace("Œ", "OE").Replace("→", "->").Replace("’", "'").Replace("%", "%%");

    /// <summary>Fenêtre « Lecture du DSKY » (affichage en clair et touche attendue).</summary>
    public static bool Help = Environment.GetEnvironmentVariable("APOAPSIS_AIDE_DSKY") != "0";

    public static void Build(Apoapsis.Game.Game game, bool cockpit = false)
    {
        Step(game);
        Summary(game);
        // Postes sans DSKY (Gemini, Friendship 7, navette) : pas de lecture en vue intérieure.
        var noDsky = cockpit && (game.CockpitIfBuilt?.SwitchTableId is Apoapsis.Game.GeminiSwitchActions.Table or "mercury_ma6" or "navette_ov104"
                                 || game.CockpitIfBuilt?.Config.Style == "train");
        if (Help && game.Apollo is not null && !noDsky && (cockpit || Open || DskyUi.Open || game.Checklist.Active is not null))
            Reading(game);
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(430f, 560f), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.93f, 0.9f, 0.8f, 0.97f));
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        PaperTitle();
        if (ImGui.Begin("Planchette"u8, ref Open))
        {
            // Orbiteur : la planchette remplace celle de l'Apollo (GPC et procédures OV).
            if (game.Cockpit is { HasMdus: true })
            {
                Orbiter(game);
                ImGui.End();
                ImGui.PopStyleColor(4);
                return;
            }
            var r = ChecklistRunner.ReferenceFor(game.Apollo?.CommandModule ?? false);
            ImGui.Checkbox("Lecture du DSKY en clair"u8, ref Help);
            if (ImGui.BeginTabBar("##planchette"u8))
            {
                if (ImGui.BeginTabItem("Manoeuvres"u8))
                {
                    Maneuvers(game);
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("DSKY"u8))
                {
                    T(Red, $"Logiciel de vol : {r.Rope}");
                    foreach (var (title, keys, text) in r.Recipes)
                    {
                        ImGui.Separator();
                        T(Ink, title);
                        T(Red, "   " + string.Join(" ", keys.Select(Key)));
                        Flow.Next($"Montrer##{keys}");
                        if (ImGui.SmallButton($"Montrer##{keys}"))
                            game.Checklist.StartKeys(title, keys);
                        Safe.TextWrapped(Latin(text));
                    }
                    ImGui.EndTabItem();
                }
                // Programmes : description, déroulé au DSKY et procédure à lancer.
                if (ImGui.BeginTabItem("Programmes"u8))
                {
                    // Mercury et Gemini : leurs missions guidées ; Apollo : CSM ou LM selon l'ordinateur.
                    var vehicle = game.CockpitIfBuilt?.SwitchTableId switch
                    {
                        "mercury_ma6" => "MA",
                        Apoapsis.Game.GeminiSwitchActions.Table => "GT",
                        _ => game.Apollo?.CommandModule == true ? "CSM" : "LM",
                    };
                    foreach (var (code, name) in r.Programs)
                    {
                        if (!ImGui.CollapsingHeader($"{code}  {Latin(name)}##{code}"))
                            continue;
                        if (ChecklistRunner.ForProgram(code, vehicle) is not { } proc)
                            continue;
                        Safe.TextWrapped(Latin(proc.Description));
                        for (var i = 0; i < proc.Steps.Count; i++)
                        {
                            var st = proc.Steps[i];
                            var how = st.Dsky is { } k ? "  [" + string.Join(" ", k.Select(Key)) + "]" : (st.Switch ?? st.Cover ?? st.Button) is { } sw ? $"  [{sw}]" : "";
                            Safe.TextWrapped(Latin($"{i + 1}. {st.Text}{how}"));
                        }
                        if (ImGui.Button($"Commencer la procédure {code}##go{code}"))
                            game.Checklist.Start(proc.Id);
                    }
                    ImGui.EndTabItem();
                }
                foreach (var (tab, list) in new[] { ("Verbes", r.Verbs), ("Noms", r.Nouns) })
                    if (ImGui.BeginTabItem(tab))
                    {
                        foreach (var (code, name) in list)
                            T(Ink, $"{code}  {name}");
                        ImGui.EndTabItem();
                    }
                if (ImGui.BeginTabItem("Procédures"u8))
                {
                    // Mercury et Gemini : leurs missions guidées ; Apollo : CSM ou LM selon l'ordinateur.
                    var vehicle = game.CockpitIfBuilt?.SwitchTableId switch
                    {
                        "mercury_ma6" => "MA",
                        Apoapsis.Game.GeminiSwitchActions.Table => "GT",
                        _ => game.Apollo?.CommandModule == true ? "CSM" : "LM",
                    };
                    foreach (var c in ChecklistRunner.Library.Where(c => c.Vehicle == vehicle && c.Program.Length == 0))
                    {
                        if (ImGui.Button($"Commencer##{c.Id}"))
                            game.Checklist.Start(c.Id);
                        ImGui.SameLine();
                        T(Ink, $"{c.Phase} - {c.Title} ({c.Steps.Count} étapes)");
                    }
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }
        ImGui.End();
        ImGui.PopStyleColor(4);
    }

    /// <summary>
    /// Planchette de l'orbiteur : procédures de vol OV, programmes OPS, pages SPEC et touches
    /// des claviers DPS (SCOM 2.7-2.8), à la place de la planchette Apollo.
    /// </summary>
    private static void Orbiter(Apoapsis.Game.Game game)
    {
        var g = ChecklistRunner.Gpc;
        T(Red, $"GPC : {g.Rope}");
        if (ImGui.BeginTabBar("##orbiteur"u8))
        {
            if (ImGui.BeginTabItem("Procédures"u8))
            {
                foreach (var c in ChecklistRunner.Library.Where(c => c.Vehicle == "OV"))
                {
                    if (ImGui.Button($"Commencer##{c.Id}"))
                        game.Checklist.Start(c.Id);
                    ImGui.SameLine();
                    T(Ink, $"{c.Phase} - {c.Title} ({c.Steps.Count} étapes)");
                    Safe.TextWrapped(Latin(c.Description));
                }
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Programmes"u8))
            {
                foreach (var (code, name) in g.Programs)
                    T(Ink, $"{code}  {name}");
                ImGui.Separator();
                Safe.TextWrapped(Latin("Charger : OPS nnn PRO sur le clavier DPS (C2) du siège concerné."));
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("SPEC"u8))
            {
                foreach (var (code, name) in g.Specs)
                    T(Ink, $"{code}  {name}");
                Safe.TextWrapped(Latin("Charger : SPEC nn PRO ; RESUME revient au mode majeur."));
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Touches"u8))
            {
                foreach (var (title, keys, text) in g.Recipes)
                {
                    ImGui.Separator();
                    T(Ink, title);
                    T(Red, "   " + keys);
                    Safe.TextWrapped(Latin(text));
                }
                ImGui.Separator();
                foreach (var (code, name) in g.Keys)
                    T(Ink, $"{code}  {name}");
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
    }

    private static int _kind;
    private static readonly Dictionary<string, int> _values = [];
    private static string _planned = "";
    private static readonly float4 Green = new(0.1f, 0.45f, 0.1f, 1f);

    /// <summary>
    /// Onglet « Manœuvres » : choisir une manœuvre (quand, pourquoi, réglage), la calculer, puis
    /// la poussée en mémoire en clair (moteur, durée, orbite après), les commandes du poste à
    /// placer, et l'exécution guidée (P30 pas à pas ou chargé par le sol, puis P40/P41/P42).
    /// </summary>
    private static void Maneuvers(Apoapsis.Game.Game game)
    {
        if (game.Apollo is not { } agc)
        {
            T(Red, "Pas d'ordinateur Apollo à bord.");
            return;
        }
        var v = game.Vessel;
        T(Ink, "Orbite actuelle");
        Safe.TextWrapped(Latin(ManeuverGuide.Describe(v.OsculatingOrbit, v.RefBody)));
        ImGui.Separator();

        // 1. Choisir et calculer.
        var kinds = ManeuverGuide.All.Where(k => k.Available(game)).ToList();
        T(Red, "1. Choisir la manœuvre");
        if (kinds.Count == 0)
            Safe.TextWrapped(Latin("Aucune manœuvre possible ici (posé, ou trajectoire sans orbite)."));
        else
        {
            _kind = Math.Clamp(_kind, 0, kinds.Count - 1);
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.BeginCombo("##manoeuvre"u8, Latin(kinds[_kind].Title)))
            {
                for (var i = 0; i < kinds.Count; i++)
                    if (ImGui.Selectable(Latin(kinds[i].Title), i == _kind))
                        (_kind, _planned) = (i, "");
                ImGui.EndCombo();
            }
            var k = kinds[_kind];
            Safe.TextWrapped(Latin("Quand : " + k.When));
            Safe.TextWrapped(Latin("Comment : " + k.Why));
            var value = 0.0;
            if (k.Unit is { } unit)
            {
                if (!_values.TryGetValue(k.Id, out var n))
                    n = (int)k.Default;
                ImGui.SetNextItemWidth(130f);
                ImGui.InputInt(Latin($"{unit}##val{k.Id}"), ref n);
                _values[k.Id] = n;
                value = n;
            }
            if (ImGui.Button("Calculer et poser le noeud"u8))
                _planned = k.Plan(game, value);
            if (_planned.Length > 0)
                Safe.TextWrapped(Latin(_planned));
        }
        ImGui.Separator();

        // 2. Poussée(s) en mémoire.
        T(Red, "2. Vérifier la poussée");
        var nodes = ManeuverGuide.Upcoming(game);
        if (nodes.Count == 0)
        {
            Safe.TextWrapped(Latin("Aucun nœud à venir : en calculer un ci-dessus, ou en poser un sur la carte (M) "
                + "ou la page MAN du MFD."));
            return;
        }
        var orbit = v.OsculatingOrbit;
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var lead = node.Ut - game.System.Ut;
            var (program, engine) = ManeuverGuide.EngineFor(game, node);
            T(Ink, $"{(nodes.Count > 1 ? $"Poussée {i + 1} : " : "")}{node.Total:0.0} m/s dans {ManeuverGuide.Clock(lead)}");
            T(Ink, $"   prograde {node.Dv.X:0.0}   normale {node.Dv.Y:0.0}   radiale {node.Dv.Z:0.0} m/s");
            Safe.TextWrapped(Latin($"   {program}, {engine}"
                + (ManeuverGuide.BurnSeconds(game, node) is { } sec ? $", durée {sec:0} s" : "")));
            orbit = ManeuverPlanner.OrbitAfter(orbit, node);
            Safe.TextWrapped(Latin("   Après : " + ManeuverGuide.Describe(orbit, v.RefBody)));
            if (i == 0)
            {
                var (tig, lv) = MissionControl.P30Registers(agc.ClockCentiseconds, lead, node.Dv);
                T(Red, $"   P30  N33 {string.Join(" ", tig)}");
                T(Red, $"        N81 {string.Join(" ", lv)}");
                if (lead < ManeuverGuide.MinLead)
                    T(Red, "   Moins de 5 min : trop juste pour charger P30 et orienter le vaisseau.");
            }
        }
        ImGui.Separator();

        // 3. Commandes du poste.
        var controls = ManeuverGuide.Controls(game, nodes[0]);
        if (controls.Count > 0)
        {
            T(Red, "3. Commandes du poste (panneau 1)");
            foreach (var c in controls)
            {
                Safe.TextColored(c.Ok ? Green : Red, c.Ok ? "  OK  "u8 : "  ->  "u8);
                ImGui.SameLine();
                Safe.TextWrapped(Latin($"{c.Name} sur {c.Position} : {c.Text}"));
            }
            Safe.TextWrapped(Latin("La procédure guidée met chaque commande en surbrillance au bon moment."));
            ImGui.Separator();
        }

        // 4. Exécuter.
        T(Red, $"{(controls.Count > 0 ? 4 : 3)}. Exécuter");
        if (ImGui.Button("Guide pas à pas (P30 puis la poussée)"u8) && ManeuverGuide.Procedure(game) is { } proc)
            game.Checklist.Start(proc);
        Safe.TextWrapped(Latin("Chaque touche à taper s'allume sur le DSKY, chaque commande dans le poste ; l'étape se valide d'elle-même."));
        if (ImGui.Button("Laisser le sol charger P30, puis guider la poussée"u8))
        {
            var lead = nodes[0].Ut - game.System.Ut;
            agc.Queue(MissionControl.P30Keys(agc.ClockCentiseconds, lead, nodes[0].Dv));
            if (ChecklistRunner.ForProgram(ManeuverGuide.EngineFor(game, nodes[0]).Program, agc.CommandModule ? "CSM" : "LM") is { } burn)
                game.Checklist.Start(burn.Id, "CAPCOM");
        }
        WarpButton(game, nodes[0]);
        if (ImGui.Button("Effacer le plan"u8))
            game.Maneuvers.Nodes.Clear();
    }

    /// <summary>« Accélérer jusqu'à TIG - 5 min », si l'allumage est encore loin.</summary>
    private static void WarpButton(Apoapsis.Game.Game game, ManeuverNode node)
    {
        var lead = node.Ut - game.System.Ut;
        if (lead <= ManeuverGuide.MinLead + 30.0)
            return;
        if (ImGui.Button(Latin($"Accélérer jusqu'à {ManeuverGuide.MinLead / 60.0:0} min avant l'allumage##warp")))
            game.WarpTo(node.Ut - ManeuverGuide.MinLead, "allumage dans 5 min");
    }

    /// <summary>
    /// Lecture du DSKY en clair : programme, verbe et nom, registres décodés avec leurs unités,
    /// voyants allumés et ce que l'ordinateur attend du joueur.
    /// </summary>
    private static void Reading(Apoapsis.Game.Game game)
    {
        var agc = game.Apollo!;
        var r = DskyGuide.Read(agc.Computer.Dsky, agc.CommandModule);
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X - 20f, 80f), ImGuiCond.FirstUseEver, new float2(1f, 0f));
        ImGui.SetNextWindowSize(new float2(430f, 0f), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.93f, 0.9f, 0.8f, 0.94f));
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        PaperTitle();
        if (ImGui.Begin("Lecture du DSKY"u8, ref Help))
        {
            T(Ink, r.Program);
            if (r.Display.Length > 0)
                Safe.TextWrapped(Latin(r.Display));
            foreach (var line in r.Registers)
                T(Ink, "   " + line);
            ImGui.Separator();
            Safe.TextColored(agc.Computer.Dsky.Flashing ? Red : Ink, "> "u8);
            ImGui.SameLine();
            Safe.TextWrapped(Latin(r.Action));
            foreach (var lamp in r.Lamps)
                Safe.TextWrapped(Latin("! " + lamp));
            if (!Open && ImGui.SmallButton("Menu des manoeuvres (planchette)"u8))
                Open = true;
        }
        ImGui.End();
        ImGui.PopStyleColor(4);
    }

    /// <summary>Barre de titre papier kraft (texte foncé lisible).</summary>
    private static void PaperTitle()
    {
        ImGui.PushStyleColor(ImGuiCol.TitleBg, new float4(0.78f, 0.7f, 0.52f, 1f));
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, new float4(0.85f, 0.74f, 0.5f, 1f));
    }

    private static string Key(char c) => c switch
    {
        'V' => "VERB", 'N' => "NOUN", 'E' => "ENTR", 'P' => "PRO", 'C' => "CLR", 'R' => "RSET", 'K' => "KEY REL", _ => c.ToString(),
    };

    /// <summary>Récapitulatif de fin de mission guidée : durée, Δv, accélération la plus forte, précision du posé.</summary>
    private static void Summary(Apoapsis.Game.Game game)
    {
        if (game.MissionSummary is not { } text)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y * 0.4f), ImGuiCond.Appearing, new float2(0.5f, 0.5f));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.93f, 0.9f, 0.8f, 0.97f));
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        PaperTitle();
        if (ImGui.Begin("Mission accomplie###bilan"u8, ImGuiWindowFlags.AlwaysAutoResize))
        {
            foreach (var line in text.Split('\n'))
                T(line.EndsWith("accomplie.") ? Red : Ink, Latin(line));
            if (ImGui.Button("Fermer"u8))
                game.MissionSummary = null;
        }
        ImGui.End();
        ImGui.PopStyleColor(4);
    }

    /// <summary>Fenêtre de l'étape en cours : texte, commande visée, Fait / Passer / Retour / Abandonner.</summary>
    private static void Step(Apoapsis.Game.Game game)
    {
        var run = game.Checklist;
        if (run.Active is not { } c || run.Step is not { } s)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y - 30f), ImGuiCond.FirstUseEver, new float2(0.5f, 1f));
        ImGui.SetNextWindowSize(new float2(520f, 0f), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.93f, 0.9f, 0.8f, 0.97f));
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        PaperTitle();
        if (ImGui.Begin($"{Latin(c.Title)}  -  étape {run.Index + 1}/{c.Steps.Count}###etape"))
        {
            if (run.From.Length > 0)
                T(Red, $"Demandée par {run.From}");
            ImGui.ProgressBar((float)run.Index / c.Steps.Count, new float2(-1f, 6f), ""u8);
            if (run.Chapter is { } chapter)
                T(Red, Latin(chapter).ToUpperInvariant());
            Safe.TextWrapped(Latin(s.Text));
            var target = s.Switch ?? s.Cover ?? s.Button;
            if (target is not null)
                T(Red, $"> {target}{(s.Cover is not null ? " (cache)" : "")}{(s.Button is null ? s.State switch { 1 => " : haut", 0 => " : milieu", _ => " : bas" } : " : appuyer")}");
            if (s.Dsky is not null && game.Apollo is { Typing: true })
                T(Red, "Attendre : le sol écrit dans l'ordinateur, ne rien taper.");
            else if (s.Dsky is { } keys)
                T(Red,"> DSKY : " + string.Join(" ", keys.Select((k, i) => i < run.KeyIndex ? $"[{Key(k)}]" : Key(k))) + (s.Prog is { } p ? $"  (PROG {p})" : ""));
            if (run.Verified)
                T(Green, "Vérifié");
            if (ManeuverGuide.Upcoming(game) is [var next, ..])
            {
                T(Ink, $"Allumage dans {ManeuverGuide.Clock(next.Ut - game.System.Ut)}");
                WarpButton(game, next);
                // Étape qui attend l'exécution du nœud (poussée du S-IVB, du LM) : le bouton la lance.
                if (s.Condition?.Contains("executing") == true && !game.Maneuvers.Executing)
                {
                    Flow.Next("Exécuter"u8);
                    if (ImGui.Button("Exécuter"u8))
                        game.Maneuvers.Execute(game.Vessel);
                }
            }
            else if (s.Condition is { } waiting && !run.Verified)
            {
                T(Ink, "En attente : l'étape se valide d'elle-même.");
                // Le temps seul y mène (altitude, sphère d'influence) : un bouton pour y aller en accéléré.
                if (game.WarpTarget is null && game.ProcedureEta(waiting) is { } eta)
                {
                    if (ImGui.Button(Latin($"Accélérer jusqu'à l'étape ({ManeuverGuide.Clock(eta - game.System.Ut)})##etape_warp")))
                        game.WarpToStep();
                }
            }
            if (ImGui.Button("Fait (Entrée)"u8))
                run.Next();
            Flow.Next("Retour"u8);
            if (ImGui.Button("Retour"u8))
                run.Back();
            Flow.Next("Abandonner"u8);
            if (ImGui.Button("Abandonner"u8))
                run.Abort();
        }
        ImGui.End();
        ImGui.PopStyleColor(4);
    }
}
