using Apoapsis.Core;
using Apoapsis.Game;

namespace Apoapsis.Editor;

/// <summary>
/// Effets en vol des commandes du poste Apollo modélisé (noms des nœuds de la console MDC).
///
/// Pilotage :
///   P1.SC_CONT (CMC / SCS) et P1.CMC_MODE (AUTO / HOLD / FREE) : CMC + AUTO donne la main
///   à l'AGC émulé ; HOLD, ou SCS, maintient l'attitude (SAS) ; FREE laisse libre.
///   P8.AUTO_RCS_* (16 jets, MNA / OFF / MNB) : RCS en service tant qu'un jet est sélectionné.
/// SPS :
///   P1.DV_THRUST_A / B (sous cache, NORMAL / OFF) : arment le moteur ; tous deux sur OFF,
///   la poussée tombe. P1.THRUST_ON : allume le SPS armé (moteur en service, plein gaz).
///   P1.SPS_GIMBAL_MOTORS_PITCH_1/2, YAW_1/2 : le cardan ne bouge que si un moteur de
///   tangage et un de lacet tournent.
/// Les leviers suivent aussi l'état du vaisseau (touches du clavier, AGC) : <see cref="Sync"/>.
/// </summary>
public static class ApolloSwitchActions
{
    private static readonly string[] AutoRcs =
        [.. "ABCD".SelectMany(q => Enumerable.Range(1, 4).Select(n => $"P8.AUTO_RCS_{q}{n}"))];

    private static readonly string[] GimbalMotors =
        ["P1.SPS_GIMBAL_MOTORS_PITCH_1", "P1.SPS_GIMBAL_MOTORS_PITCH_2", "P1.SPS_GIMBAL_MOTORS_YAW_1", "P1.SPS_GIMBAL_MOTORS_YAW_2"];

    /// <summary>Moteur principal du module de service (SPS), s'il est dans le vaisseau.</summary>
    private static EngineModule? Sps(Vessel v) =>
        v.Parts.FirstOrDefault(p => p.Id == "apollo_sm")?.Module<EngineModule>();

    /// <summary>Le SPS est armé (ΔV THRUST A ou B sur NORMAL).</summary>
    public static bool SpsArmed(CockpitInterior c) => c.SwitchState("P1.DV_THRUST_A") == 1 || c.SwitchState("P1.DV_THRUST_B") == 1;

    /// <summary>Applique la commande <paramref name="name"/> qui vient de passer à <paramref name="state"/>.</summary>
    public static void Apply(Apoapsis.Game.Game game, CockpitInterior c, string name, int state)
    {
        var v = game.Vessel;
        switch (name)
        {
            case "P1.SC_CONT" or "P1.CMC_MODE":
            {
                var cmc = c.SwitchState("P1.SC_CONT") == 1;
                var mode = c.SwitchState("P1.CMC_MODE");
                var agc = cmc && mode == 1 && game.Apollo is not null;
                if (agc && game.Autopilot.Mode != AutopilotMode.Off)
                    game.Autopilot.Stop(v);
                if (game.Apollo is { } apollo)
                    apollo.Engaged = agc;
                var hold = !agc && (!cmc || mode == 0);
                if (hold != v.SasOn)
                    v.ToggleSas();
                if (hold)
                    v.SasMode = SasMode.Stability;
                break;
            }
            case var rcs when rcs.StartsWith("P8.AUTO_RCS_", StringComparison.Ordinal):
                v.RcsOn = AutoRcs.Any(n => c.SwitchState(n) != 0);
                break;
            case "P1.DV_THRUST_A" or "P1.DV_THRUST_B":
                if (!SpsArmed(c) && Sps(v) is { Active: true })
                    v.Throttle = 0.0;
                break;
            case "P1.THRUST_ON" when state == 1:
                if (SpsArmed(c) && Sps(v) is { } sps)
                {
                    sps.Active = true;
                    v.Throttle = 1.0;
                }
                break;
            case var motor when GimbalMotors.Contains(motor):
                if (Sps(v) is { } engine)
                {
                    var pitch = c.SwitchState(GimbalMotors[0]) == 1 || c.SwitchState(GimbalMotors[1]) == 1;
                    var yaw = c.SwitchState(GimbalMotors[2]) == 1 || c.SwitchState(GimbalMotors[3]) == 1;
                    engine.GimbalLimit = pitch && yaw ? 1.0 : 0.0;
                }
                break;
        }
    }

    /// <summary>
    /// Leviers alignés sur l'état du vaisseau quand il a changé ailleurs (touche T, R, AGC
    /// coupé) : sans rien déclencher, pour que la console dise vrai.
    /// </summary>
    public static void Sync(Apoapsis.Game.Game game, CockpitInterior c)
    {
        if (c.ModelSwitches.Count == 0)
            return;
        var v = game.Vessel;
        if (game.Apollo is { Engaged: true })
        {
            c.SetSwitchState("P1.SC_CONT", 1);
            c.SetSwitchState("P1.CMC_MODE", 1);
        }
        else if (v.SasOn)
        {
            if (c.SwitchState("P1.SC_CONT") == 1)
                c.SetSwitchState("P1.CMC_MODE", 0);
        }
        else
        {
            c.SetSwitchState("P1.SC_CONT", 1);
            c.SetSwitchState("P1.CMC_MODE", -1);
        }

        var anyRcs = AutoRcs.Any(n => c.SwitchState(n) != 0);
        if (v.RcsOn && !anyRcs)
            foreach (var n in AutoRcs)
                c.SetSwitchState(n, 1);
        else if (!v.RcsOn && anyRcs)
            foreach (var n in AutoRcs)
                c.SetSwitchState(n, 0);
    }
}
