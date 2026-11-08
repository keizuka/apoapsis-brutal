using Apoapsis.Core;
using Apoapsis.Game;

namespace Apoapsis.Editor;

/// <summary>
/// Effets en vol des commandes du poste de Friendship 7 (table Data/switches/mercury_ma6.json,
/// noms des nœuds &lt;PANNEAU&gt;.&lt;commande&gt;).
///
/// Séquence (console gauche, voyants-poussoirs de secours et poignées en T qui les doublent) :
///   ABORT : capsule séparée du lanceur, fusée de la tour allumée ; JETT TOWER : tour larguée ;
///   SEP CAPSULE : capsule séparée ; RETRO SEQ / RETRO ATT : attitude de rétrofusée (bouclier
///   vers l'avant, SAS rétrograde inversé) ; FIRE RETRO : rétrofusées allumées ; JETT RETRO :
///   paquet largué ; DROGUE, MAIN, RESERVE : parachutes (squibs armés par SQUIB = ARM).
/// Pilotage : ASCS MODE SELECT (AUTO ou AUX DAMP : maintien d'attitude ; RATE COMD ou
///   FLY BY WIRE : pilotage manuel) ; poignée MANUAL (carburant du système manuel) : RCS.
/// Les commandes qui n'ont pas d'équivalent dans le jeu bougent sans effet.
/// </summary>
public static class MercurySwitchActions
{
    /// <summary>Poignées en T de la colonne : commande doublée (même rangée que le voyant).</summary>
    private static readonly Dictionary<string, string> Handles = new()
    {
        ["LEFT.T_HANDLE_1"] = "LEFT.JETT_TOWER", ["LEFT.T_HANDLE_2"] = "LEFT.SEP_CAPSULE",
        ["LEFT.T_HANDLE_3"] = "LEFT.FIRE_RETRO", ["LEFT.T_HANDLE_4"] = "LEFT.JETT_RETRO",
        ["LEFT.T_HANDLE_5"] = "LEFT.SNORKEL", ["LEFT.T_HANDLE_6"] = "LEFT.MAIN",
        ["LEFT.T_HANDLE_7"] = "LEFT.RESERVE",
    };

    private static Part? Find(Vessel v, string id) => v.Parts.FirstOrDefault(p => p.Id == id);

    private static bool Fire(Apoapsis.Game.Game game, string id) =>
        Find(game.Vessel, id) is { } part && game.FirePart(part).Length > 0;

    public static void Apply(Apoapsis.Game.Game game, CockpitInterior c, string name, int state)
    {
        var v = game.Vessel;
        if (Handles.TryGetValue(name, out var doubled))
        {
            if (state != 1)
                return;                                 // repousser la poignée ne fait rien
            name = doubled;
        }
        else if (state != 1 && c.ModelSwitches.FirstOrDefault(s => s.Name == name)?.Kind is "button")
            return;

        switch (name)
        {
            case "LEFT.ABORT":
                var separated = Fire(game, "mercury_decoupleur");
                if (Find(v, "mercury_tour")?.Module<EngineModule>() is { } escape)
                {
                    escape.Active = true;
                    v.Throttle = 1.0;
                }
                game.Log(separated ? "ABANDON : capsule séparée, fusée de sauvetage allumée" : "ABANDON");
                break;
            case "LEFT.JETT_TOWER":
                game.Log(Fire(game, "mercury_tour") ? "Tour de sauvetage larguée" : "JETT TOWER : pas de tour");
                break;
            case "LEFT.SEP_CAPSULE":
                game.Log(Fire(game, "mercury_decoupleur") ? "Capsule séparée du lanceur" : "SEP CAPSULE : déjà séparée");
                break;
            case "LEFT.RETRO_SEQ" or "LEFT.RETRO_ATT":
                // Rétrofusées au bouclier : il doit faire face au mouvement, nez en arrière.
                v.SetSas(SasMode.Retrograde);
                game.Log("Attitude de rétrofusée");
                break;
            case "LEFT.FIRE_RETRO":
                if (Find(v, "mercury_retro")?.Module<EngineModule>() is { } retro)
                {
                    retro.Active = true;
                    v.Throttle = 1.0;
                    game.Log("Rétrofusées allumées");
                }
                else
                    game.Log("FIRE RETRO : pas de rétrofusées");
                break;
            case "LEFT.JETT_RETRO":
                game.Log(Fire(game, "mercury_attache_retro") ? "Paquet de rétrofusées largué" : "JETT RETRO : déjà largué");
                break;
            case "LEFT.DROGUE" or "LEFT.MAIN" or "LEFT.RESERVE":
                if (c.SwitchState("LEFT.SQUIB") != 1)
                {
                    game.Log("Parachutes : squibs non armés (SQUIB sur ARM)");
                    break;
                }
                if (v.Parts.Select(p => p.Module<ParachuteModule>()).FirstOrDefault(m => m is not null) is { } chute
                    && chute.State is not ParachuteState.Cut)
                {
                    var main = name != "LEFT.DROGUE";
                    if (main ? chute.State != ParachuteState.Deployed : !chute.IsOpen)
                    {
                        (chute.State, chute.Opening) = (main ? ParachuteState.Deployed : ParachuteState.Drogue, 0.0);
                        game.Log(main ? "Parachute principal" : "Parachute stabilisateur");
                    }
                }
                break;
            case "LEFT.ASCS_MODE_AUTO" or "LEFT.ASCS_MODE_AUX_DAMP":
            {
                var hold = c.SwitchState("LEFT.ASCS_MODE_AUTO") == -1 || c.SwitchState("LEFT.ASCS_MODE_AUX_DAMP") == -1;
                if (hold != v.SasOn)
                    v.ToggleSas();
                if (hold)
                    v.SasMode = SasMode.Stability;
                v.RcsOn = hold || c.SwitchState("LEFT.MANUAL_FUEL") == 1;
                break;
            }
            case "LEFT.MANUAL_FUEL":
                v.RcsOn = state == 1 || v.SasOn;
                break;
        }
    }

    /// <summary>ASCS aligné sur le SAS quand il change ailleurs (touche T).</summary>
    public static void Sync(Apoapsis.Game.Game game, CockpitInterior c)
    {
        var hold = c.SwitchState("LEFT.ASCS_MODE_AUTO") == -1 || c.SwitchState("LEFT.ASCS_MODE_AUX_DAMP") == -1;
        if (game.Vessel.SasOn && !hold)
            c.SetSwitchState("LEFT.ASCS_MODE_AUTO", -1);
        else if (!game.Vessel.SasOn && hold)
        {
            c.SetSwitchState("LEFT.ASCS_MODE_AUTO", 1);
            c.SetSwitchState("LEFT.ASCS_MODE_AUX_DAMP", 1);
        }
    }
}
