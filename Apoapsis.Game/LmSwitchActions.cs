using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Effets en vol des commandes du poste du LM (table Data/switches/apollo_lm.json, noms des
/// nœuds &lt;panneau&gt;.&lt;commande&gt;, projet lm_cockpit).
///
/// Pilotage : P3.PGNS_MODE (AUTO / ATT HOLD / OFF) : AUTO donne la main à l'AGC émulé
///   (Luminary099), ATT HOLD maintient l'attitude (SAS), OFF laisse libre. P3.AGS_MODE fait de
///   même côté AGS : en l'absence d'AGS émulé, AUTO et ATT HOLD maintiennent l'attitude.
/// Moteurs : P1.ENG_ARM (ASC / OFF / DES) arme le moteur de remontée ou de descente ; OFF
///   coupe la poussée. P1.ABORT : moteur de descente plein gaz, AGC désengagé (le jeu n'a pas
///   les programmes d'abandon P70/P71). P1.ABORT_STAGE : séparation des étages, moteur de
///   remontée allumé plein gaz.
/// RCS : P2.MAIN_SOV_A / B (OPEN / CLOSE) : RCS en service tant qu'une vanne est ouverte.
/// P1.MASTER_ALARM / P2.MASTER_ALARM : alarme acquittée.
/// Les leviers suivent aussi l'état du vaisseau (touches du clavier, AGC) : <see cref="Sync"/>.
/// Les autres commandes bougent sans effet.
/// </summary>
public static class LmSwitchActions
{
    private static Part? Find(Vessel v, string id) => v.Parts.FirstOrDefault(p => p.Id == id);

    private static EngineModule? Engine(Vessel v, string id) => Find(v, id)?.Module<EngineModule>();

    /// <summary>Arme un étage (moteur actif) et désarme l'autre ; null : les deux coupés.</summary>
    private static void Arm(Vessel v, string? stage)
    {
        foreach (var id in new[] { "apollo_lm_descente", "apollo_lm_remontee" })
            if (Engine(v, id) is { } e)
                e.Active = id == stage;
        if (stage is null)
            v.Throttle = 0.0;
    }

    public static void Apply(Apoapsis.Game.Game game, CockpitInterior c, string name, int state)
    {
        var v = game.Vessel;
        switch (name)
        {
            case "P3.PGNS_MODE" or "P3.AGS_MODE":
            {
                var pgns = c.SwitchState("P3.PGNS_MODE");
                var ags = c.SwitchState("P3.AGS_MODE");
                var agc = pgns == 1 && game.Apollo is not null;
                if (agc && game.Autopilot.Mode != AutopilotMode.Off)
                    game.Autopilot.Stop(v);
                if (game.Apollo is { } apollo)
                    apollo.Engaged = agc;
                var hold = !agc && (pgns == 0 || ags >= 0);
                if (hold != v.SasOn)
                    v.ToggleSas();
                if (hold)
                    v.SasMode = SasMode.Stability;
                break;
            }
            case "P1.ENG_ARM":
                Arm(v, state switch { 1 => "apollo_lm_remontee", -1 => "apollo_lm_descente", _ => null });
                game.Log(state switch { 1 => "ENG ARM : moteur de remontée armé", -1 => "ENG ARM : moteur de descente armé", _ => "ENG ARM : OFF" });
                break;
            case "P1.ABORT" when state == 1:
                if (game.Apollo is { } a1)
                    a1.Engaged = false;
                if (Engine(v, "apollo_lm_descente") is { } des)
                {
                    Arm(v, "apollo_lm_descente");
                    v.Throttle = 1.0;
                    game.Log("ABORT : moteur de descente plein gaz");
                }
                else
                    game.Log("ABORT : plus d'étage de descente, utiliser ABORT STAGE");
                break;
            case "P1.ABORT_STAGE" when state == 1:
            {
                if (game.Apollo is { } a2)
                    a2.Engaged = false;
                var separated = Find(v, "apollo_lm_separation") is { } sep && game.FirePart(sep).Length > 0;
                if (Engine(v, "apollo_lm_remontee") is not null)
                {
                    Arm(v, "apollo_lm_remontee");
                    v.Throttle = 1.0;
                }
                game.Log(separated ? "ABORT STAGE : étages séparés, moteur de remontée allumé" : "ABORT STAGE : moteur de remontée allumé");
                break;
            }
            case "P2.MAIN_SOV_A" or "P2.MAIN_SOV_B":
                v.RcsOn = c.SwitchState("P2.MAIN_SOV_A") == 1 || c.SwitchState("P2.MAIN_SOV_B") == 1;
                break;
            case "P1.MASTER_ALARM" or "P2.MASTER_ALARM" when state == 1:
                game.Log("MASTER ALARM acquittée");
                break;
        }
    }

    /// <summary>Leviers alignés sur l'état du vaisseau (SAS, RCS, AGC changés au clavier).</summary>
    public static void Sync(Apoapsis.Game.Game game, CockpitInterior c)
    {
        if (c.ModelSwitches.Count == 0)
            return;
        var v = game.Vessel;
        if (game.Apollo is { Engaged: true })
            c.SetSwitchState("P3.PGNS_MODE", 1);
        else if (v.SasOn)
        {
            if (c.SwitchState("P3.PGNS_MODE") == 1)
                c.SetSwitchState("P3.PGNS_MODE", 0);
        }
        else
        {
            c.SetSwitchState("P3.PGNS_MODE", -1);
            c.SetSwitchState("P3.AGS_MODE", -1);
        }
        var open = c.SwitchState("P2.MAIN_SOV_A") == 1 || c.SwitchState("P2.MAIN_SOV_B") == 1;
        if (v.RcsOn != open)
        {
            c.SetSwitchState("P2.MAIN_SOV_A", v.RcsOn ? 1 : -1);
            c.SetSwitchState("P2.MAIN_SOV_B", v.RcsOn ? 1 : -1);
        }
    }
}
