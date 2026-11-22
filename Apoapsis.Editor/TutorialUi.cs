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
                Opened(tutorial);
            }
            ImGui.SetCursorPosX(left + 8f);
            ImGui.PushTextWrapPos(left + 330f);
            Safe.TextDisabled(tutorial.Summary);
            ImGui.PopTextWrapPos();
        }
        return started;
    }

    /// <summary>Tutoriels de colonie : on travaille depuis la fenêtre Surface, ouverte sur la bonne fiche ou le bon onglet.</summary>
    public static void Opened(Tutorial tutorial)
    {
        switch (tutorial.Id)
        {
            case "colonie": SurfaceUi.ShowPart("colonie_ancre"); break;
            case "production": SurfaceUi.Show(SurfaceUi.Tab.Colony); break;
            case "rail": SurfaceUi.ShowPart("gare_g1"); break;
        }
    }

    /// <summary>Panneau des consignes (vol et carte), en haut au centre.</summary>
    public static void Build(Apoapsis.Game.Game game)
    {
        var runner = game.Tutorial;
        if (runner.Current is not { } tutorial)
            return;
        var display = ImGui.GetIO().DisplaySize;
        // Colonies : à droite, pour laisser la fenêtre Surface (à gauche) visible ; sinon en haut au centre.
        var right = tutorial.Id is "colonie" or "production" or "rail";
        var width = Math.Min(560f * ImGui.GetStyle().FontScaleMain, display.X * (right ? 0.38f : 0.45f));
        // Replacé à chaque tutoriel (le colonie n'est pas au même endroit que les autres).
        ImGui.SetNextWindowPos(right ? new float2(display.X - 12f, 56f) : new float2(display.X * 0.5f, 56f), ImGuiCond.Appearing,
            new float2(right ? 1f : 0.5f, 0f));
        // Hauteur ajustée au texte de l'étape (pas de barre de défilement), largeur fixe.
        ImGui.SetNextWindowSizeConstraints(new float2(width, 0f), new float2(width, display.Y * 0.6f));
        if (ImGui.Begin($"Tutoriel : {tutorial.Title}###tutoriel", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - ImGui.GetStyle().WindowPadding.X * 2f);
            if (runner.Failed)
            {
                Safe.TextColored(new float4(1f, 0.4f, 0.35f, 1f), "Vaisseau perdu."u8);
                if (ImGui.Button("Recommencer"u8))
                    runner.Begin(game, tutorial);
                ImGui.SameLine();
            }
            else if (runner.Finished)
            {
                Safe.TextColored(new float4(0.5f, 1f, 0.6f, 1f), "Réussi !"u8);
                ImGui.Text(Keys(tutorial.Success));
            }
            else if (runner.CurrentStep is { } step)
            {
                Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"Étape {runner.Step + 1} / {tutorial.Steps.Length}");
                ImGui.Text(Keys(step.Text));
            }
            ImGui.PopTextWrapPos();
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
