using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Effets en vol des commandes des postes modélisés : séparations, rétrofusées, parachutes,
/// énergie. Les commandes sont appliquées comme après un clic (ApolloSwitchActions,
/// MercurySwitchActions), sans passer par la souris.
/// </summary>
[Collection("XDG_DATA_HOME")]
public class SwitchActionTests
{
    private static (Apoapsis.Game.Game Game, CockpitInterior Cockpit) Start(string craft, string interior)
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch(craft));
        var part = game.Vessel.Parts.First(p => p.Module<CockpitModule>()?.Interior == interior);
        return (game, new CockpitInterior(part, part.Module<CockpitModule>()!));
    }

    private static bool Has(Apoapsis.Game.Game game, string id) => game.Vessel.Parts.Any(p => p.Id == id);

    /// <summary>Poste du LM (lm_cockpit) : DSKY et commandes repérés, ENG ARM, ABORT STAGE, vannes RCS.</summary>
    [Fact]
    public void Lm_Cockpit_Has_Dsky_And_Its_Switches_Fly()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("apollo/lm_poste.glb") is null)
            return;
        var (game, c) = Start("apollo_lm", "apollo/lm_poste");
        Assert.Equal("apollo_lm", c.SwitchTableId);
        Assert.True(c.HasModeledInstruments, "DSKY du panneau 4 non repéré");
        Assert.False(c.HasCanvas);
        Assert.Equal(19, c.ModeledDskyKeys(game.Vessel, game.VesselPosition()).Count);
        Assert.True(c.ModelSwitches.Count > 60, $"{c.ModelSwitches.Count} commandes");
        Assert.Contains(c.ModelSwitches, s => s.Name == "P1.ABORT_STAGE" && s.Kind == "button");
        Assert.Contains(c.ModelSwitches, s => s.Name == "P3.PGNS_MODE" && s.Kind == "lever");

        var des = game.Vessel.Parts.First(p => p.Id == "apollo_lm_descente").Module<EngineModule>()!;
        var asc = game.Vessel.Parts.First(p => p.Id == "apollo_lm_remontee").Module<EngineModule>()!;
        LmSwitchActions.Apply(game, c, "P1.ENG_ARM", -1);
        Assert.True(des.Active);
        Assert.False(asc.Active);

        c.SetSwitchState("P2.MAIN_SOV_A", -1);
        c.SetSwitchState("P2.MAIN_SOV_B", -1);
        LmSwitchActions.Apply(game, c, "P2.MAIN_SOV_B", -1);
        Assert.False(game.Vessel.RcsOn);

        LmSwitchActions.Apply(game, c, "P1.ABORT_STAGE", 1);
        Assert.False(Has(game, "apollo_lm_descente"));
        Assert.True(asc.Active);
        Assert.Equal(1.0, game.Vessel.Throttle);
    }

    [Fact]
    public void Friendship7_Sequence_Jettisons_Separates_Fires_And_Opens_Chutes()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/friendship7.glb") is null)
            return;
        var (game, c) = Start("mercury_atlas", "capsules/friendship7");
        Assert.True(c.ModelSwitches.Count > 0);
        void Press(string name) => MercurySwitchActions.Apply(game, c, name, 1);

        Press("LEFT.JETT_TOWER");
        Assert.False(Has(game, "mercury_tour"));
        Press("LEFT.SEP_CAPSULE");
        Assert.False(Has(game, "mercury_adaptateur"));
        Assert.True(Has(game, "mercury_capsule"));

        Press("LEFT.RETRO_ATT");
        Assert.True(game.Vessel.SasOn);
        Assert.Equal(SasMode.Retrograde, game.Vessel.SasMode);
        Press("LEFT.FIRE_RETRO");
        Assert.True(game.Vessel.Parts.First(p => p.Id == "mercury_retro").Module<EngineModule>()!.Active);
        Press("LEFT.JETT_RETRO");
        Assert.False(Has(game, "mercury_retro"));

        var chute = game.Vessel.Parts.Select(p => p.Module<ParachuteModule>()).First(m => m is not null)!;
        c.SetSwitchState("LEFT.SQUIB", -1);                 // squibs désarmés : rien ne s'ouvre
        Press("LEFT.DROGUE");
        Assert.False(chute.IsOpen);
        c.SetSwitchState("LEFT.SQUIB", 1);
        Press("LEFT.DROGUE");
        Assert.Equal(ParachuteState.Drogue, chute.State);
        MercurySwitchActions.Apply(game, c, "LEFT.T_HANDLE_6", 1);   // poignée de secours MAIN
        Assert.Equal(ParachuteState.Deployed, chute.State);
    }

    [Fact]
    public void Friendship7_Abort_Separates_Capsule_And_Fires_Escape_Rocket()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("capsules/friendship7.glb") is null)
            return;
        var (game, c) = Start("mercury_atlas", "capsules/friendship7");
        MercurySwitchActions.Apply(game, c, "LEFT.ABORT", 1);
        Assert.False(Has(game, "mercury_adaptateur"));
        Assert.True(game.Vessel.Parts.First(p => p.Id == "mercury_tour").Module<EngineModule>()!.Active);
    }

    [Fact]
    public void Apollo_Pyros_Need_Arming_Then_Separate_And_Deploy()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("apollo/poste.glb") is null)
            return;
        var (game, c) = Start("csm_essai", "apollo/poste");
        void Press(string name) => ApolloSwitchActions.Apply(game, c, name, 1);

        c.SetSwitchState("P8.SECS_PYRO_ARM_A", -1);
        c.SetSwitchState("P8.SECS_PYRO_ARM_B", -1);
        Press("P1.APEX_COVER_JETT");
        Assert.True(Has(game, "apollo_cm_cover"));           // pyrotechnie non armée
        c.SetSwitchState("P8.SECS_PYRO_ARM_A", 1);
        Press("P2.CM_SM_SEP_1");
        Assert.False(Has(game, "apollo_sm"));
        Press("P1.DROGUE_DEPLOY");                            // calotte encore là : refusé
        var chute = game.Vessel.Parts.Select(p => p.Module<ParachuteModule>()).First(m => m is not null)!;
        Assert.False(chute.IsOpen);
        Press("P1.APEX_COVER_JETT");
        Assert.False(Has(game, "apollo_cm_cover"));
        Press("P1.DROGUE_DEPLOY");
        Assert.Equal(ParachuteState.Drogue, chute.State);
        Press("P1.MAIN_DEPLOY");
        Assert.Equal(ParachuteState.Deployed, chute.State);
        Press("P2.MAIN_RELEASE");
        Assert.Equal(ParachuteState.Cut, chute.State);
    }

    [Fact]
    public void Apollo_Fuel_Cells_And_Ac_Buses_Follow_The_Console()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("apollo/poste.glb") is null)
            return;
        var (game, c) = Start("csm_essai", "apollo/poste");
        var cells = game.Vessel.Parts.First(p => p.Id == "apollo_sm").Module<SolarModule>()!;
        ApolloSwitchActions.Power(game, c);
        Assert.Equal(1.0, cells.Scale, 6);
        Assert.True(c.InstrumentsPowered);

        c.SetSwitchState("P3.FC_REACTANTS_1", -1);
        c.SetSwitchState("P3.FC_REACTANTS_2", -1);
        ApolloSwitchActions.Power(game, c);
        Assert.Equal(1.0 / 3.0, cells.Scale, 6);
        for (var n = 1; n <= 3; n++)
            c.SetSwitchState($"P3.AC_INVERTER_{n}", -1);
        ApolloSwitchActions.Power(game, c);
        Assert.False(c.InstrumentsPowered);
    }

    [Fact]
    public void Shuttle_Gear_Separation_Keyboards_And_Screens()
    {
        if (Apoapsis.Game.Models.ModelLibrary.PathOf("navette/poste.glb") is null)
            return;
        // États des commandes lus et écrits dans un dossier jetable, pas dans celui du joueur.
        var dir = Path.Combine(Path.GetTempPath(), $"apoapsis-poste-{Guid.NewGuid():N}");
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir);
        try
        {
            var game = new Apoapsis.Game.Game();
            Assert.True(game.Launch("navette"));
            var part = game.Vessel.Parts.First(p => p.Id == "navette_nez");
            var c = new CockpitInterior(part, part.Module<CockpitModule>()!);
            Assert.Equal("navette_ov104", c.SwitchTableId);
            Assert.Equal(11, c.Mdus.Count);
            Assert.Contains(c.ModelSwitches, s => s.Name == "C2.KEYBOARD_PLT.Key_PRO");
            void Press(string name) => ShuttleSwitchActions.Apply(game, c, name, 1);

            // Train : DN sans ARM ne fait rien.
            Assert.False(game.Vessel.GearDown);
            Press("F6.GEAR_DN");
            Assert.False(game.Vessel.GearDown);
            Press("F6.GEAR_ARM");
            Press("F6.GEAR_DN");
            Assert.True(game.Vessel.GearDown);

            // Séparation du réservoir : seulement en mode MAN.
            c.SetSwitchState("C3.ET_SEP_MODE", -1);
            Press("C3.ET_SEP");
            Assert.True(Has(game, "navette_attache"));
            c.SetSwitchState("C3.ET_SEP_MODE", 1);
            Press("C3.ET_SEP");
            Assert.False(Has(game, "navette_reservoir"));

            // Clavier du commandant : SPEC 18 PRO, puis OPS 202 PRO ; erreurs signalées.
            foreach (var k in new[] { "SPEC", "1", "8", "PRO" })
                Press("C2.KEYBOARD_CDR.Key_" + k);
            Assert.Equal(18, c.Meds.Cdr.Spec);
            foreach (var k in new[] { "OPS", "2", "0", "2", "PRO" })
                Press("C2.KEYBOARD_CDR.Key_" + k);
            Assert.Equal((202, 0), (c.Meds.Cdr.Ops, c.Meds.Cdr.Spec));
            foreach (var k in new[] { "OPS", "9", "PRO" })
                Press("C2.KEYBOARD_PLT.Key_" + k);
            Assert.Equal("ILLEGAL ENTRY", c.Meds.Plt.Message);

            // Touches de bord : SUBSYS puis UP ; extinction.
            Press("F6.CDR1.Key3");
            Assert.Equal(MedsPage.OmsMps, c.Meds.Screens["F6.CDR1"].Page);
            Press("F6.CDR1.Key1");
            Assert.Equal(MedsPage.Pfd, c.Meds.Screens["F6.CDR1"].Page);
            Press("F6.CDR1.Power");
            Assert.False(c.Meds.Screens["F6.CDR1"].On);

            // R13L : portes de soute (systèmes activés et puissance mécanique au départ).
            ShuttleSwitchActions.Apply(game, c, "R13L.PL_BAY_DOOR", 1);
            Assert.True(game.Vessel.BayDoorsOpen);
            ShuttleSwitchActions.Apply(game, c, "R13L.PL_BAY_DOOR", 0);
            Assert.True(game.Vessel.BayDoorsStopped);
            c.SetSwitchState("R13L.PL_BAY_DOOR_SYS_1", -1);
            c.SetSwitchState("R13L.PL_BAY_DOOR_SYS_2", -1);
            ShuttleSwitchActions.Apply(game, c, "R13L.PL_BAY_DOOR", -1);
            Assert.True(game.Vessel.BayDoorsOpen);              // désactivé : rien ne bouge

            // Parachute de freinage : ARM requis ; sorti en orbite, il est arraché.
            var chute = game.Vessel.Parts.First(p => p.Id == "navette_parachute").Module<ParachuteModule>()!;
            game.Vessel.StepPhysics(0.1);
            Press("F2.DRAG_CHUTE_DPY");
            Assert.Equal(ParachuteState.Stowed, chute.State);
            Press("F2.DRAG_CHUTE_ARM");
            Press("F2.DRAG_CHUTE_DPY");
            Assert.Equal(ParachuteState.Cut, chute.State);

            // Bus principaux coupés : écrans noirs ; GPC coupés : plus de pages DPS.
            foreach (var bus in new[] { "A", "B", "C" })
                c.SetSwitchState("R1.FC_MAIN_BUS_" + bus, -1);
            ShuttleSwitchActions.Power(c);
            Assert.False(c.InstrumentsPowered);
            for (var i = 1; i <= 5; i++)
                c.SetSwitchState($"O6.GPC_POWER_{i}", -1);
            ShuttleSwitchActions.Power(c);
            Assert.False(c.Meds.GpcOn);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
