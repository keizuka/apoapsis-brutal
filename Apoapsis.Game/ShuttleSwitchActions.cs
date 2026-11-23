using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Effets en vol des commandes du poste de la navette (table Data/switches/navette_ov104.json,
/// nœuds &lt;PANNEAU&gt;.&lt;commande&gt;, d'après le SCOM).
///
///   F6/F8 LDG GEAR ARM puis DN : sortie du train (il ne remonte pas en vol, comme à bord).
///   F2/F4 PITCH et ROLL/YAW AUTO : pilote automatique (SAS) ; CSS : pilotage manuel.
///   F2/F4 SPD BK/THROT : aérofrein sorti ou rentré.
///   C3 et A6U DAP : AUTO (SAS), INRTL (attitude inertielle), LVLH (tenue sur l'orbite),
///   FREE (dérive libre) ; rangées de jets : RCS.
///   C3 OMS ENG LEFT/RIGHT : moteurs OMS (OFF les coupe) ; SRB SEP et ET SEP : séparation
///   manuelle, seulement avec le mode sur MAN.
///   R1 FC MAIN BUS A/B/C : les écrans s'éteignent si les trois bus sont coupés ;
///   O6 GPC POWER 1-5 : les pages DPS meurent sans ordinateur (« POLL FAIL »).
///   F2/F3/F4 DRAG CHUTE ARM, DPY, JETT : parachute de freinage (pièce navette_parachute).
///   R13L PL BAY DOOR OPEN/STOP/CLOSE : portes de soute (SYS 1/2 ENABLE et MECH PWR requis).
///   A8U bras robotique : AUTO SEQ PROCEED/STOP, BRAKES, SAFING, END EFF RIGID/DERIGID, PAYLOAD RELEASE,
///   DIRECT DRIVE et SINGLE DIRECT DRIVE (épaule).
///   Touches des écrans et des claviers C2 : <see cref="ShuttleMeds"/>.
/// Les commandes sans équivalent dans le jeu bougent sans effet.
/// </summary>
public static class ShuttleSwitchActions
{
    private static IEnumerable<Part> Find(Vessel v, string id) => v.Parts.Where(p => p.Id == id);

    public static void Apply(Apoapsis.Game.Game game, CockpitInterior c, string name, int state)
    {
        var v = game.Vessel;
        if (name.Contains(".Key", StringComparison.Ordinal) || name.EndsWith(".Power", StringComparison.Ordinal))
        {
            if (state == 1)
                c.Meds.Press(name);
            return;
        }
        if (state != 1 && c.ModelSwitches.FirstOrDefault(s => s.Name == name)?.Kind is "button")
            return;
        var id = name[(name.IndexOf('.') + 1)..];
        switch (id)
        {
            case "GEAR_ARM":
                c.Meds.GearArmed = true;
                game.Log("Train armé");
                break;
            case "GEAR_DN":
                if (!c.Meds.GearArmed)
                    game.Log("LDG GEAR : appuyer d'abord sur ARM");
                else if (!v.GearDown)
                {
                    v.GearDown = true;
                    game.Log("Train sorti");
                }
                break;
            case "PITCH_AUTO" or "ROLL_YAW_AUTO" or "DAP_AUTO":
                if (!v.SasOn)
                    v.SetSas(SasMode.Stability);
                break;
            case "PITCH_CSS" or "ROLL_YAW_CSS" or "DAP_FREE":
                if (v.SasOn)
                    v.ToggleSas();
                break;
            case "DAP_INRTL":
                v.SetSas(SasMode.Stability);
                break;
            case "DAP_LVLH":
                v.SetSas(SasMode.Prograde);
                break;
            // Bras robotique (A8U) : séquence automatique (vers la charge de la soute, puis levée), freins, sécurité,
            // pince rigide (saisie) ou relâchée, pilotage direct de l'épaule (lacet et tangage, 5° par appui).
            case "AUTO_SEQ" when state == 1:
                if (game.Rms is not { } arm)
                    break;
                game.Log(arm.Payload is null && game.RmsToCargo() ? "RMS : séquence automatique vers l'attache"
                    : game.RmsLift() ? "RMS : séquence automatique, bras levé" : "RMS : séquence impossible");
                break;
            case "AUTO_SEQ" or "BRAKES" when state == (id == "BRAKES" ? 1 : -1):
                game.RmsHold();
                game.Log("RMS : bras arrêté");
                break;
            case "SAFING" when state == 1:
                game.RmsStow();
                game.Log("RMS : bras en sécurité, rangé");
                break;
            case "END_EFF_MAN_CONTR" when state == 1:
                game.Log(game.RmsGrab() is { Length: > 0 } refusal ? $"RMS : {refusal}" : "RMS : pince rigide, charge saisie");
                break;
            case "END_EFF_MAN_CONTR" or "PAYLOAD_RELEASE" when state == (id == "PAYLOAD_RELEASE" ? 1 : -1):
                game.RmsRelease();
                break;
            case "SINGLE_DIRECT_DRIVE" when state != 0:
                game.RmsJog(0, state * 5.0 * Math.PI / 180.0);
                break;
            case "DIRECT_DRIVE" when state != 0:
                game.RmsJog(1, state * 5.0 * Math.PI / 180.0);
                break;
            case "SPD_BK_THROT":
                v.SpeedBrakeCommand = v.SpeedBrakeCommand > 0.0 ? 0.0 : 1.0;
                game.Log(v.SpeedBrakeCommand > 0.0 ? "Aérofrein sorti" : "Aérofrein rentré");
                break;
            case "OMS_ENG_LEFT" or "OMS_ENG_RIGHT":
            {
                // Moteur gauche (x < 0) ou droit : OFF le coupe, ARM ou ARM/PRESS l'autorise.
                var left = id == "OMS_ENG_LEFT";
                foreach (var p in Find(v, "navette_oms"))
                    if (p.Position.X < 0.0 == left && p.Module<EngineModule>() is { } oms)
                        oms.Active = state != -1;
                game.Log($"OMS {(left ? "gauche" : "droit")} : {(state == -1 ? "OFF" : "armé")}");
                break;
            }
            case "SRB_SEP" or "ET_SEP":
            {
                var srb = id == "SRB_SEP";
                if (c.SwitchState(srb ? "C3.SRB_SEP_MODE" : "C3.ET_SEP_MODE") != 1)
                {
                    game.Log($"{(srb ? "SRB" : "ET")} SEP : passer le mode sur MAN");
                    break;
                }
                var fired = Find(v, srb ? "decoupler_radial" : "navette_attache").ToList()
                    .Count(p => game.FirePart(p).Length > 0);
                game.Log(fired > 0 ? (srb ? "Boosters séparés" : "Réservoir externe séparé") : $"{(srb ? "SRB" : "ET")} SEP : rien à séparer");
                break;
            }
            case "DAP_ROW1_0" or "DAP_ROW1_1" or "DAP_ROW1_2" or "DAP_ROW1_3" or "DAP_ROW1_4" or "DAP_ROW1_5"
                or "DAP_ROW2_0" or "DAP_ROW2_1" or "DAP_ROW2_2" or "DAP_ROW2_3" or "DAP_ROW2_4" or "DAP_ROW2_5"
                or "DAP_ROW3_0" or "DAP_ROW3_1" or "DAP_ROW3_2" or "DAP_ROW3_3" or "DAP_ROW3_4" or "DAP_ROW3_5":
                v.RcsOn = true;
                break;
            case "FC_MAIN_BUS_A" or "FC_MAIN_BUS_B" or "FC_MAIN_BUS_C"
                or "GPC_POWER_1" or "GPC_POWER_2" or "GPC_POWER_3" or "GPC_POWER_4" or "GPC_POWER_5":
                Power(c);
                break;
            case "DRAG_CHUTE_ARM":
                c.Meds.ChuteArmed = true;
                game.Log("Parachute de freinage armé");
                break;
            case "DRAG_CHUTE_DPY":
            {
                if (DragChute(v) is not { State: ParachuteState.Stowed } chute)
                    break;
                if (!c.Meds.ChuteArmed)
                {
                    game.Log("DRAG CHUTE : appuyer d'abord sur ARM");
                    break;
                }
                // Sorti trop vite (au-delà de 230 nœuds), il est arraché.
                if (v.RelativeWind.Length() > chute.MaxSpeed)
                {
                    chute.State = ParachuteState.Cut;
                    game.Log("Parachute de freinage arraché (trop vite)");
                    break;
                }
                (chute.State, chute.Opening) = (ParachuteState.Drogue, 0.0);
                game.Log("Parachute de freinage sorti");
                break;
            }
            case "DRAG_CHUTE_JETT" or "DRAG_CHUTE_JETT_L":
                if (DragChute(v) is { IsOpen: true } open)
                {
                    open.State = ParachuteState.Cut;
                    game.Log("Parachute de freinage largué");
                }
                break;
            case "PL_BAY_DOOR":
            {
                // R13L : portes motorisées seulement avec un système activé et la puissance mécanique.
                var enabled = c.SwitchState("R13L.PL_BAY_DOOR_SYS_1") == 1 || c.SwitchState("R13L.PL_BAY_DOOR_SYS_2") == 1;
                var power = c.SwitchState("R13L.PL_BAY_MECH_PWR_SYS_1") == 1 || c.SwitchState("R13L.PL_BAY_MECH_PWR_SYS_2") == 1;
                if (state == 0)
                {
                    v.BayDoorsStopped = true;
                    break;
                }
                if (!enabled || !power)
                {
                    game.Log(!enabled ? "PL BAY DOOR : système désactivé (SYS 1/2 sur ENABLE)" : "PL BAY DOOR : pas de puissance mécanique");
                    break;
                }
                (v.BayDoorsOpen, v.BayDoorsStopped) = (state == 1, false);
                game.Log(state == 1 ? "Ouverture des portes de soute" : "Fermeture des portes de soute");
                break;
            }
            case "RADIATOR_CONTROL_SYS_A" or "RADIATOR_CONTROL_SYS_B" or "LATCH_CONTROL_SYS_A" or "LATCH_CONTROL_SYS_B"
                or "KU_ANTENNA" or "KU_ANTENNA_DIRECT_STOW":
                if (state != 0)
                    game.Log($"{id.Replace('_', ' ')} : pas de mécanisme modélisé");
                break;
        }
    }

    private static ParachuteModule? DragChute(Vessel v) =>
        v.Parts.FirstOrDefault(p => p.Id == "navette_parachute")?.Module<ParachuteModule>();

    /// <summary>Alimentation des écrans (bus principaux) et des ordinateurs (pages DPS).</summary>
    public static void Power(CockpitInterior c)
    {
        c.InstrumentsPowered = c.SwitchState("R1.FC_MAIN_BUS_A") != -1 || c.SwitchState("R1.FC_MAIN_BUS_B") != -1
                               || c.SwitchState("R1.FC_MAIN_BUS_C") != -1;
        var gpc = false;
        for (var i = 1; i <= 5; i++)
            gpc |= c.SwitchState($"O6.GPC_POWER_{i}") != -1;
        c.Meds.GpcOn = gpc;
    }

    /// <summary>Voyants du train (talkbacks) et DAP alignés sur le vaisseau quand il change ailleurs (touches).</summary>
    public static void Sync(Apoapsis.Game.Game game, CockpitInterior c)
    {
        var v = game.Vessel;
        if (v.GearDown)
            c.Meds.GearArmed = true;
        // R13L PL BAY DOOR : ramené sur STOP une fois la course finie (O au clavier compris).
        if (c.HasSwitch("R13L.PL_BAY_DOOR") && !v.BayDoorsStopped
            && (v.BayDoorsOpen ? v.BayDoors >= 1.0 : v.BayDoors <= 0.0))
            c.SetSwitchState("R13L.PL_BAY_DOOR", 0);
    }
}
