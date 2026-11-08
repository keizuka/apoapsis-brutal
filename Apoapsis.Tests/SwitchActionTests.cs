using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>
/// Effets en vol des commandes des postes modélisés : séparations, rétrofusées, parachutes,
/// énergie. Les commandes sont appliquées comme après un clic (ApolloSwitchActions,
/// MercurySwitchActions), sans passer par la souris.
/// </summary>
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
}
