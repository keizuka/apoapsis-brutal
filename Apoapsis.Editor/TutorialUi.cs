using System.Text.RegularExpressions;
using Apoapsis.Game;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Tutoriels guidés : page du menu principal pour en choisir un, puis panneau de
/// consignes en vol (étape courante, réussite ou échec).
/// </summary>
public static partial class TutorialUi
{
    /// <summary>Page du menu : un bouton par tutoriel, avec son résumé. Renvoie vrai si un vol a démarré.</summary>
    public static bool MenuPage(Apoapsis.Game.Game game, float left)
    {
        var started = false;
        foreach (var tutorial in Tutorials.All)
        {
            ImGui.SetCursorPosX(left);
            if (ImGui.Button(tutorial.Title, new float2(330f, 46f)) && game.Tutorial.Begin(game, tutorial))
            {
                started = true;
                // Tutoriel qui commence dans l'éditeur de pièces (première capsule).
                if (game.View == Apoapsis.Game.ViewMode.PartEditor)
                    PartEditor.Show(game, engines: false);
            }
            ImGui.SetCursorPosX(left + 8f);
            ImGui.PushTextWrapPos(left + 330f);
            ImGui.TextDisabled(tutorial.Summary);
            ImGui.PopTextWrapPos();
        }
        return started;
    }

    /// <summary>Panneau des consignes (vol et carte), en haut au centre.</summary>
    public static void Build(Apoapsis.Game.Game game)
    {
        var runner = game.Tutorial;
        if (runner.Current is not { } tutorial)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, 56f), ImGuiCond.FirstUseEver, new float2(0.5f, 0f));
        ImGui.SetNextWindowSize(new float2(Math.Min(560f, display.X * 0.45f), 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin($"Tutoriel : {tutorial.Title}###tutoriel"))
        {
            if (runner.Failed)
            {
                ImGui.TextColored(new float4(1f, 0.4f, 0.35f, 1f), "Vaisseau perdu."u8);
                if (ImGui.Button("Recommencer"u8))
                    runner.Begin(game, tutorial);
                ImGui.SameLine();
            }
            else if (runner.Finished)
            {
                ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), "Réussi !"u8);
                ImGui.TextWrapped(Keys(tutorial.Success));
            }
            else if (runner.CurrentStep is { } step)
            {
                ImGui.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"Étape {runner.Step + 1} / {tutorial.Steps.Length}");
                ImGui.TextWrapped(Keys(step.Text));
            }
            if (ImGui.Button(runner.Finished ? "Fermer"u8 : "Quitter le tutoriel"u8))
                runner.Stop();
        }
        ImGui.End();
    }

    /// <summary>
    /// {W}, {.}… → la touche que le joueur a choisie pour la commande qui est par défaut à
    /// cette place (GLFW nomme les touches par leur place QWERTY ; le nom affiché suit la
    /// disposition du clavier).
    /// </summary>
    private static string Keys(string text) => KeyPattern().Replace(text, m =>
    {
        var c = m.Groups[1].Value[0];
        var key = c switch
        {
            '.' => Glfw.Constants.GLFW_KEY_PERIOD,
            ',' => Glfw.Constants.GLFW_KEY_COMMA,
            >= '0' and <= '9' => Glfw.Constants.GLFW_KEY_0 + (c - '0'),
            _ => Glfw.Constants.GLFW_KEY_A + (char.ToUpperInvariant(c) - 'A'),
        };
        return Controls.NameForDefault(key);
    });

    [GeneratedRegex(@"\{([A-Za-z0-9.,])\}")]
    private static partial Regex KeyPattern();
}
