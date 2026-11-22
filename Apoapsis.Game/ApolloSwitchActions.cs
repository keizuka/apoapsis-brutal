using Apoapsis.Core;

namespace Apoapsis.Game;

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
/// Séparations (pyrotechnie armée : P8.SECS_PYRO_ARM_A ou B sur ARM) :
///   P2.TWR_JETT_1/2 (FIRE) et P1.LES_MOTOR_FIRE : largage de la tour ; P2.CM_SM_SEP_1/2 :
///   CM et SM ; P1.CSM_LV_SEP : CSM et lanceur ; P2.CSM_LM_FINAL_SEP_1/2 : désamarrage du LM ;
///   P1.APEX_COVER_JETT : calotte avant ; P1.DROGUE_DEPLOY, P1.MAIN_DEPLOY : parachutes
///   (calotte larguée) ; P2.MAIN_RELEASE : parachutes coupés ; P1.ELS_AUTO + P1.ELS_LOGIC :
///   séquence automatique (parachutes armés).
/// Énergie : P3.FC_REACTANTS_n et P3.FC_MAIN_BUS_A/B_n branchent les 3 piles à combustible
///   du SM (production au prorata) ; P3.AC_INVERTER_n et P3.AC_BUS_1/2_n alimentent les
///   bus alternatifs : sans eux, DSKY et billes FDAI s'éteignent et le poste ne consomme
///   plus que sa part continue.
/// Les leviers suivent aussi l'état du vaisseau (touches du clavier, AGC) : <see cref="Sync"/>.
/// </summary>
public static class ApolloSwitchActions
{
    private static readonly string[] AutoRcs =
        [.. "ABCD".SelectMany(q => Enumerable.Range(1, 4).Select(n => $"P8.AUTO_RCS_{q}{n}"))];

    private static readonly string[] GimbalMotors =
        ["P1.SPS_GIMBAL_MOTORS_PITCH_1", "P1.SPS_GIMBAL_MOTORS_PITCH_2", "P1.SPS_GIMBAL_MOTORS_YAW_1", "P1.SPS_GIMBAL_MOTORS_YAW_2"];

    /// <summary>Moteur principal du module de service (SPS), s'il est dans le vaisseau.</summary>
    public static EngineModule? Sps(Vessel v) =>
        v.Parts.FirstOrDefault(p => p.Id == "apollo_sm")?.Module<EngineModule>();

    /// <summary>Le SPS est armé (ΔV THRUST A ou B sur NORMAL).</summary>
    public static bool SpsArmed(CockpitInterior c) => c.SwitchState("P1.DV_THRUST_A") == 1 || c.SwitchState("P1.DV_THRUST_B") == 1;

    /// <summary>Part continue de la consommation du poste quand les bus alternatifs sont coupés.</summary>
    private const double DcShare = 0.35;

    /// <summary>La pyrotechnie est armée (SECS PYRO ARM A ou B).</summary>
    public static bool PyroArmed(CockpitInterior c) => c.SwitchState("P8.SECS_PYRO_ARM_A") == 1 || c.SwitchState("P8.SECS_PYRO_ARM_B") == 1;

    private static Part? Find(Vessel v, string id) => v.Parts.FirstOrDefault(p => p.Id == id);

    /// <summary>Détache <paramref name="part"/> et son sous-arbre (découpleur s'il en est un).</summary>
    private static bool Separate(Apoapsis.Game.Game game, Part? part, double impulse = 3000.0)
    {
        if (part is null || part.Parent is null)
            return false;
        if (part.Module<DecouplerModule>() is { Fired: false })
            return game.FirePart(part).Length > 0;
        if (game.Vessel.Decouple(part, impulse) is not { } debris)
            return false;
        game.Debris.Add(debris);
        game.Vessel.Rebuild();
        return true;
    }

    /// <summary>Événement pyrotechnique : refusé (message) si la pyrotechnie n'est pas armée.</summary>
    private static void Pyro(Apoapsis.Game.Game game, CockpitInterior c, string what, Func<bool> fire)
    {
        if (!PyroArmed(c))
            game.Log($"{what} : pyrotechnie non armée (SECS PYRO ARM)");
        else if (fire())
            game.Log(what);
    }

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
            case "P2.TWR_JETT_1" or "P2.TWR_JETT_2" when state == 1:
            case "P1.LES_MOTOR_FIRE" when state == 1:
                Pyro(game, c, "Tour de sauvetage larguée", () => Separate(game, Find(v, "apollo_les")));
                break;
            case "P2.CM_SM_SEP_1" or "P2.CM_SM_SEP_2" when state == 1:
                // Séparateur entre CM et SM s'il y en a un, sinon le SM lui-même. Puis le SM s'écarte à ses RCS (comme
                // sur le vrai, pour ne pas rattraper le CM freiné par l'atmosphère et le percuter).
                Pyro(game, c, "Séparation CM / SM", () =>
                {
                    var before = game.Debris.Count;
                    if (!Separate(game, Find(v, "apollo_separation") ?? Find(v, "apollo_sm")))
                        return false;
                    foreach (var sm in game.Debris.Skip(before).Where(d => d.Parts.Any(p => p.Id == "apollo_sm")))
                    {
                        var side = v.Velocity.Cross(v.Position);
                        sm.Velocity += (side.LengthSquared() > 1e-9 ? side.Normalized() : v.Attitude.Rotate(DVec3.UnitX)) * 8.0
                                       - v.Velocity.Normalized() * 4.0;
                    }
                    return true;
                });
                break;
            // Sonde d'amarrage : EXTD/REL la sort, RETRACT la rentre (verrous de capture).
            case "P2.DOCKING_PROBE_EXTD_REL":
                if (state != 0)
                    v.ProbeRetracted = state == 1 ? 0.0 : 1.0;
                break;
            case "P2.DOCKING_PROBE_RETRACT_PRIM" when state == 1:
                v.ProbeRetracted = 1.0;
                break;
            case "P1.CSM_LV_SEP" when state == 1:
                Pyro(game, c, "Séparation CSM / lanceur", () =>
                {
                    var joint = v.Parts.FirstOrDefault(p => p.Parent?.Id == "apollo_sm" && p.Module<DecouplerModule>() is not null);
                    // Séparation prévue comme l'étage suivant (Saturn V) : on passe par l'étagement, qui arme aussi le
                    // SPS ; sinon l'appui suivant sur Espace rejouerait cet étage au lieu de libérer le LM.
                    if (joint is not null && joint.Stage == v.CurrentStage - 1)
                    {
                        game.Stage();
                        return true;
                    }
                    return Separate(game, joint);
                });
                break;
            case "P2.CSM_LM_FINAL_SEP_1" or "P2.CSM_LM_FINAL_SEP_2" when state == 1:
                Pyro(game, c, "Séparation finale CSM / LM", () =>
                {
                    var docked = v.Ports.Any(p => p.DockedTo is not null);
                    game.UndockActive();
                    return docked;
                });
                break;
            case "P1.APEX_COVER_JETT" when state == 1:
                Pyro(game, c, "Calotte avant larguée", () => Separate(game, Find(v, "apollo_cm_cover"), 1500.0));
                break;
            case "P1.DROGUE_DEPLOY" or "P1.MAIN_DEPLOY" when state == 1:
            {
                var main = name == "P1.MAIN_DEPLOY";
                Pyro(game, c, main ? "Parachutes principaux" : "Parachutes pilotes", () =>
                {
                    if (Find(v, "apollo_cm_cover") is not null)
                    {
                        game.Log("Parachutes : la calotte avant est encore en place (APEX COVER JETT)");
                        return false;
                    }
                    if (v.Parts.Select(p => p.Module<ParachuteModule>()).FirstOrDefault(m => m is not null) is not { } chute
                        || chute.State is ParachuteState.Cut || (main ? chute.State == ParachuteState.Deployed : chute.IsOpen))
                        return false;
                    (chute.State, chute.Opening) = (main ? ParachuteState.Deployed : ParachuteState.Drogue, 0.0);
                    return true;
                });
                break;
            }
            case "P2.MAIN_RELEASE" when state == 1:
                Pyro(game, c, "Parachutes largués", () =>
                {
                    var cut = false;
                    foreach (var chute in v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>())
                        if (chute.IsOpen)
                            (chute.State, cut) = (ParachuteState.Cut, true);
                    return cut;
                });
                break;
            case "P1.ELS_AUTO" or "P1.ELS_LOGIC":
                if (c.SwitchState("P1.ELS_AUTO") == 1 && c.SwitchState("P1.ELS_LOGIC") == 1)
                    foreach (var chute in v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>())
                        if (chute.State == ParachuteState.Stowed)
                        {
                            chute.OnStage();
                            game.Log("Séquence d'atterrissage automatique armée (ELS)");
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
        Power(game, c);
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

    /// <summary>
    /// Énergie : piles à combustible branchées (réactifs ouverts, reliées à un bus principal)
    /// → part de la production du SM ; bus alternatifs alimentés (un onduleur et un bus) →
    /// instruments allumés et pleine consommation du poste.
    /// </summary>
    public static void Power(Apoapsis.Game.Game game, CockpitInterior c)
    {
        var v = game.Vessel;
        var cells = 0;
        for (var n = 1; n <= 3; n++)
            if (c.SwitchState($"P3.FC_REACTANTS_{n}") != -1
                && (c.SwitchState($"P3.FC_MAIN_BUS_A_{n}") != -1 || c.SwitchState($"P3.FC_MAIN_BUS_B_{n}") != -1))
                cells++;
        if (Find(v, "apollo_sm")?.Module<SolarModule>() is { Constant: true } fuelCells)
            fuelCells.Scale = cells / 3.0;

        var ac = false;
        for (var n = 1; n <= 3 && !ac; n++)
            ac = c.SwitchState($"P3.AC_INVERTER_{n}") == 1
                && (c.SwitchState($"P3.AC_BUS_1_{n}") == 1 || c.SwitchState($"P3.AC_BUS_2_{n}") == 1);
        if (c.Part.Module<CockpitModule>() is { } seat)
            seat.DrawFactor = ac ? 1.0 : DcShare;
        var powered = Electric.Powered(v);
        c.InstrumentsPowered = ac && powered;
        if (!powered && game.Apollo is { Engaged: true } apollo)
        {
            apollo.Engaged = false;
            game.Log("AGC hors tension : pilotage rendu");
        }
    }
}
