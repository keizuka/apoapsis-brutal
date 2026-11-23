using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Effets en vol des commandes du poste de Gemini 12 (table Data/switches/gemini12.json,
/// nœuds &lt;PANNEAU&gt;.&lt;commande&gt; du projet gemini_cockpit, SEDR 300 fig. 3-5).
///
/// Séquence (voyants-interrupteurs de la console centrale) : SEP SPCFT : vaisseau séparé du
///   lanceur ; SEP ADAPT : section d'équipement larguée ; IND RETRO ATT / ARM AUTO RETRO :
///   attitude de rétrofusée ; MAN FIRE RETRO : rétrofusées ; JETT RETRO : section rétro
///   larguée. Piédestal : HI ALT DROGUE, PARA, PARA JETT (parachutes), CNTL PWR (OAMS :
///   RCS ; RCS A/B : ACME = maintien d'attitude, DIRECT = pilotage manuel). Poignée
///   d'abandon : séparation du lanceur et rétrofusées. TDA : UNDOCK désamarre ; ENGINE ARM
///   (panneau droit) arme le moteur de l'Agena amarré. Ordinateur de bord, MDIU et IVI :
///   <see cref="GeminiObc"/>. Les autres commandes bougent sans effet.
/// </summary>
public static class GeminiSwitchActions
{
    public const string Table = "gemini12";

    private static Part? Find(Vessel v, string id) => v.Parts.FirstOrDefault(p => p.Id == id);

    private static bool Fire(Game game, string id) =>
        Find(game.Vessel, id) is { } part && game.FirePart(part).Length > 0;

    private static ParachuteModule? Chute(Vessel v) =>
        v.Parts.Select(p => p.Module<ParachuteModule>()).FirstOrDefault(m => m is not null);

    public static void Apply(Game game, CockpitInterior c, string name, int state)
    {
        var v = game.Vessel;
        if (state != 1 && c.ModelSwitches.FirstOrDefault(s => s.Name == name)?.Kind is "button" or "handle")
            return;
        if (state == 1 && game.Obc.Press(game, name))
            return;

        switch (name)
        {
            case "ABORT.ABORT_HANDLE":
            {
                var separated = Fire(game, "titan_decoupleur_gemini");
                if (Find(v, "gemini_retro")?.Module<EngineModule>() is { } retro && separated)
                {
                    retro.Active = true;
                    v.Throttle = 1.0;
                }
                game.Log(separated ? "ABANDON : vaisseau séparé du lanceur, rétrofusées allumées" : "ABANDON");
                break;
            }
            case "CENTER.SEP_SPCFT":
                game.Log(Fire(game, "titan_decoupleur_gemini") ? "Vaisseau séparé du lanceur" : "SEP SPCFT : déjà séparé");
                break;
            case "CENTER.JETT_FAIRING":
                game.Log("Coiffe de nez larguée : radar de rendez-vous dégagé");
                break;
            case "CENTER.SEP_OAMS_LINE" or "CENTER.SEP_ELEC":
                game.Log(name == "CENTER.SEP_ELEC" ? "Liaisons électriques de l'adaptateur coupées"
                    : "Conduites OAMS de l'adaptateur coupées");
                break;
            case "CENTER.SEP_ADAPT":
                game.Log(Fire(game, "gemini_attache_equipement") ? "Section d'équipement larguée" : "SEP ADAPT : déjà larguée");
                break;
            case "CENTER.IND_RETRO_ATT" or "CENTER.ARM_AUTO_RETRO":
                v.SetSas(SasMode.Retrograde);
                game.Log("Attitude de rétrofusée");
                if (name == "CENTER.ARM_AUTO_RETRO")
                    game.Obc.ArmAutoRetro(game);
                break;
            case "CENTER.MAN_FIRE_RETRO":
                if (Find(v, "gemini_retro")?.Module<EngineModule>() is { } r)
                {
                    r.Active = true;
                    v.Throttle = 1.0;
                    game.Log("Rétrofusées allumées");
                    game.Obc.RetroFiredManually(game);
                }
                else
                    game.Log("MAN FIRE RETRO : pas de rétrofusées");
                break;
            case "CENTER.JETT_RETRO":
                game.Log(Fire(game, "gemini_attache_retro") ? "Section rétro larguée" : "JETT RETRO : déjà larguée");
                break;
            case "CENTER.RCS":
                v.RcsOn = true;
                game.Log("RCS de rentrée activé");
                break;
            case "CENTER.TDA_UNDOCK":
                if (state == 1 && v.Ports.Any(p => p.DockedTo is not null))
                {
                    game.UndockActive();
                    game.Log("Désamarrage de l'Agena");
                }
                break;
            case "PEDESTAL.HI_ALT_DROGUE" or "PEDESTAL.PARA":
                if (Chute(v) is { } chute && chute.State is not ParachuteState.Cut)
                {
                    var main = name == "PEDESTAL.PARA";
                    if (main ? chute.State != ParachuteState.Deployed : !chute.IsOpen)
                    {
                        (chute.State, chute.Opening) = (main ? ParachuteState.Deployed : ParachuteState.Drogue, 0.0);
                        game.Log(main ? "Parachute principal" : "Parachute stabilisateur");
                    }
                }
                break;
            case "PEDESTAL.PARA_JETT":
                if (Chute(v) is { IsOpen: true } open)
                {
                    open.State = ParachuteState.Cut;
                    game.Log("Parachute largué");
                }
                break;
            case "PEDESTAL.LDG_ATT":
                game.Log("Attitude d'amerrissage (capsule suspendue à deux points)");
                break;
            case "PEDESTAL.CNTL_PWR_OAMS":
                // OAMS : propulseurs d'attitude et de translation, et les deux propulseurs arrière de manœuvre.
                v.RcsOn = state == 1;
                if (Find(v, "gemini_equipement")?.Module<EngineModule>() is { } oams)
                    oams.Active = state == 1;
                break;
            case "PEDESTAL.CNTL_PWR_RCS_A" or "PEDESTAL.CNTL_PWR_RCS_B":
            {
                var hold = state == 1;
                if (hold != v.SasOn && state != 0)
                    v.ToggleSas();
                if (hold)
                    v.SasMode = SasMode.Stability;
                if (state != 0)
                    v.RcsOn = true;
                break;
            }
            case "RIGHT.ENGINE_ARM":
                if (Find(v, "agena_moteur")?.Module<EngineModule>() is { } agena)
                {
                    agena.Active = state == 1;
                    game.Log(state == 1 ? "Moteur de l'Agena armé" : "Moteur de l'Agena arrêté");
                }
                else if (state == 1)
                    game.Log("ENGINE ARM : pas d'Agena amarrée");
                break;
        }
    }

    /// <summary>CNTL PWR RCS A aligné sur le SAS quand il change ailleurs (touche T).</summary>
    public static void Sync(Game game, CockpitInterior c)
    {
        var hold = c.SwitchState("PEDESTAL.CNTL_PWR_RCS_A") == 1;
        if (game.Vessel.SasOn && !hold)
            c.SetSwitchState("PEDESTAL.CNTL_PWR_RCS_A", 1);
        else if (!game.Vessel.SasOn && hold)
            c.SetSwitchState("PEDESTAL.CNTL_PWR_RCS_A", -1);
    }

    /// <summary>Voyants de l'OBC (COMP vert, MALF ambre), de sens de l'IVI (verts) et LOCK ON du
    /// radar, ou null (éteint : verre du modèle). Teintes : Operations Handbook § 2.5.2/2.5.7.</summary>
    public static uint? ObcLamp(string name, GeminiObc? obc, bool radarLock = false)
    {
        if (obc is null)
            return null;
        var lit = name switch
        {
            "PEDESTAL.COMP_LT" => obc.CompLight,
            "PEDESTAL.MALF_LT" => obc.MalfLight,
            "PEDESTAL.RADAR_LOCK_ON" => radarLock,
            _ when name.StartsWith("CDR.IVI_", StringComparison.Ordinal) => obc.IviLamp(name[8..]),
            _ => false,
        };
        if (!lit)
            return null;
        return name switch
        {
            "PEDESTAL.COMP_LT" => Apoapsis.Render.MeshVertex.Rgba(0.25f, 0.95f, 0.35f),
            "PEDESTAL.MALF_LT" => Apoapsis.Render.MeshVertex.Rgba(1.0f, 0.7f, 0.12f),
            "PEDESTAL.RADAR_LOCK_ON" => Apoapsis.Render.MeshVertex.Rgba(0.95f, 0.93f, 0.85f),
            _ => Apoapsis.Render.MeshVertex.Rgba(0.3f, 0.95f, 0.4f),
        };
    }

    /// <summary>Voyant de séquence allumé (vert : étape faite), ou null.</summary>
    public static uint? Lamp(string name, Vessel v)
    {
        bool Has(string id) => v.Parts.Any(p => p.Id == id);
        var chute = Chute(v);
        var retroOn = v.Parts.FirstOrDefault(p => p.Id == "gemini_retro")?.Module<EngineModule>() is { Active: true };
        var done = name switch
        {
            "CENTER.SEP_SPCFT" or "CENTER.JETT_FAIRING" => !Has("titan_s2"),
            "CENTER.SEP_OAMS_LINE" or "CENTER.SEP_ELEC" or "CENTER.SEP_ADAPT" => !Has("gemini_equipement"),
            "CENTER.IND_RETRO_ATT" or "CENTER.ARM_AUTO_RETRO" => v.SasOn && v.SasMode == SasMode.Retrograde,
            "CENTER.MAN_FIRE_RETRO" => retroOn,
            "CENTER.JETT_RETRO" => !Has("gemini_retro"),
            "CENTER.RCS" => v.RcsOn,
            "PEDESTAL.HI_ALT_DROGUE" => chute is { State: ParachuteState.Drogue or ParachuteState.Deployed },
            "PEDESTAL.PARA" => chute is { State: ParachuteState.Deployed },
            _ => false,
        };
        return done ? Apoapsis.Render.MeshVertex.Rgba(0.25f, 0.95f, 0.35f) : null;
    }
}
