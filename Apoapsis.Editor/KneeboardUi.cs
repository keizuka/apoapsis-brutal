using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Planchette de genou (touche I) : séquences DSKY utiles (« Montrer » met chaque touche en
/// évidence sur le DSKY du poste), programmes, verbes et noms du logiciel de vol, procédures à
/// lancer ; et la fenêtre de l'étape en cours d'une procédure (aussi lancée par le sol).
/// </summary>
public static class KneeboardUi
{
    // APOAPSIS_PLANCHETTE=1 : ouverte au départ (captures).
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_PLANCHETTE") == "1";

    private static readonly float4 Ink = new(0.12f, 0.1f, 0.08f, 1f);
    private static readonly float4 Red = new(0.6f, 0.08f, 0.05f, 1f);

    private static void T(float4 c, string s) => ImGui.TextColored(c, Latin(s));

    /// <summary>Texte pour la police ImGui (Latin-1 seulement) : Δ → D, œ → oe, « % » doublé.</summary>
    public static string Latin(string s) =>
        s.Replace("Δ", "D").Replace("œ", "oe").Replace("Œ", "OE").Replace("→", "->").Replace("’", "'").Replace("%", "%%");

    public static void Build(Apoapsis.Game.Game game)
    {
        Step(game);
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(430f, 560f), ImGuiCond.FirstUseEver);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new float4(0.93f, 0.9f, 0.8f, 0.97f));
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        PaperTitle();
        if (ImGui.Begin("Planchette"u8, ref Open))
        {
            var r = ChecklistRunner.ReferenceFor(game.Apollo?.CommandModule ?? false);
            if (ImGui.BeginTabBar("##planchette"u8))
            {
                if (ImGui.BeginTabItem("DSKY"u8))
                {
                    T(Red, $"Logiciel de vol : {r.Rope}");
                    foreach (var (title, keys, text) in r.Recipes)
                    {
                        ImGui.Separator();
                        T(Ink, title);
                        T(Red, "   " + string.Join(" ", keys.Select(Key)));
                        ImGui.SameLine();
                        if (ImGui.SmallButton($"Montrer##{keys}"))
                            game.Checklist.StartKeys(title, keys);
                        ImGui.TextWrapped(Latin(text));
                    }
                    ImGui.EndTabItem();
                }
                // Programmes : description, déroulé au DSKY et procédure à lancer.
                if (ImGui.BeginTabItem("Programmes"u8))
                {
                    var vehicle = game.Apollo?.CommandModule == true ? "CSM" : "LM";
                    foreach (var (code, name) in r.Programs)
                    {
                        if (!ImGui.CollapsingHeader($"{code}  {Latin(name)}##{code}"))
                            continue;
                        if (ChecklistRunner.ForProgram(code, vehicle) is not { } proc)
                            continue;
                        ImGui.TextWrapped(Latin(proc.Description));
                        for (var i = 0; i < proc.Steps.Count; i++)
                        {
                            var st = proc.Steps[i];
                            var how = st.Dsky is { } k ? "  [" + string.Join(" ", k.Select(Key)) + "]" : (st.Switch ?? st.Cover ?? st.Button) is { } sw ? $"  [{sw}]" : "";
                            ImGui.TextWrapped(Latin($"{i + 1}. {st.Text}{how}"));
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
                    var vehicle = game.Apollo?.CommandModule == true ? "CSM" : "LM";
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
            ImGui.TextWrapped(Latin(s.Text));
            var target = s.Switch ?? s.Cover ?? s.Button;
            if (target is not null)
                T(Red, $"> {target}{(s.Cover is not null ? " (cache)" : "")}{(s.Button is null ? s.State switch { 1 => " : haut", 0 => " : milieu", _ => " : bas" } : " : appuyer")}");
            if (s.Dsky is { } keys)
                T(Red, "> DSKY : " + string.Join(" ", keys.Select((k, i) => i < run.KeyIndex ? $"[{Key(k)}]" : Key(k))) + (s.Prog is { } p ? $"  (PROG {p})" : ""));
            if (run.Verified)
                T(new float4(0.1f, 0.45f, 0.1f, 1f), "Vérifié");
            if (ImGui.Button("Fait"u8))
                run.Next();
            ImGui.SameLine();
            if (ImGui.Button("Retour"u8))
                run.Back();
            ImGui.SameLine();
            if (ImGui.Button("Abandonner"u8))
                run.Abort();
        }
        ImGui.End();
        ImGui.PopStyleColor(4);
    }
}
