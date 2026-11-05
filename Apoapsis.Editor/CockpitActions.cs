using Apoapsis.Game;

namespace Apoapsis.Editor;

/// <summary>
/// Registre des actions de planche : un nom en clair (écrit dans
/// <c>Data/cockpit/*.json</c>) et son effet. C'est ce qui rend un contrôle
/// programmable sans recompiler : le fichier choisit le nom et son paramètre.
/// </summary>
public static class CockpitActions
{
    /// <summary>Actions proposées par l'éditeur de planche, dans l'ordre.</summary>
    public static readonly string[] Names =
        ["none", "sas", "rcs", "gear", "brakes", "ap", "stage", "abort", "mfd", "dsky", "transfer"];

    /// <summary>Exécute l'action ; un nom inconnu ne fait rien.</summary>
    /// <param name="param">Valeur numérique : page de MFD (0 = VOL … 6 = TRF).</param>
    /// <param name="arg">Argument texte, réservé aux actions à cible nommée.</param>
    public static void Apply(Apoapsis.Game.Game game, string action, double param, string arg = "")
    {
        switch (action)
        {
            case "sas":
                game.Vessel.ToggleSas();
                break;
            case "rcs":
                game.Vessel.RcsOn = !game.Vessel.RcsOn;
                break;
            case "gear":
                game.Vessel.GearDown = !game.Vessel.GearDown;
                break;
            case "brakes":
                game.Vessel.Brakes = !game.Vessel.Brakes;
                break;
            case "ap":
                if (game.Autopilot.Mode == AutopilotMode.Off)
                    game.Autopilot.StartAttitude(AttitudeMode.Prograde);
                else
                    game.Autopilot.Stop(game.Vessel);
                break;
            case "stage":
                game.Stage();
                break;
            case "abort":
                if (game.Vessel.Parts.FirstOrDefault(p => p.Id == "apollo_les") is { } les)
                    game.FirePart(les);
                break;
            case "mfd":
                MfdUi.ShowPage((int)Math.Round(param));
                break;
            case "dsky":
                DskyUi.Open = true;
                break;
            case "transfer":
                TransferUi.Open = true;
                break;
        }
    }
}
