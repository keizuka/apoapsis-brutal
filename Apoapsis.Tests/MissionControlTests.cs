using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Centre de mission : planification, télémétrie et liaisons montantes.</summary>
public class MissionControlTests
{
    [Fact]
    public void Hohmann_Plan_Reaches_The_Target_Circular_Orbit()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("orbiteur"));
        var v = game.Vessel;
        var plan = game.Control.PlanFor(game, v);
        Assert.True(MissionControl.Hohmann(v, plan, 400_000.0));
        Assert.Equal(2, plan.Nodes.Count);
        var o = v.OsculatingOrbit;
        foreach (var n in plan.Nodes)
            o = ManeuverPlanner.OrbitAfter(o, n);
        var r = v.RefBody.Radius;
        Assert.InRange(o.Apoapsis() - r, 395_000.0, 405_000.0);
        Assert.InRange(o.Periapsis() - r, 395_000.0, 405_000.0);
    }

    [Fact]
    public void Uplink_To_The_Flown_Vessel_Becomes_Its_Pad()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("orbiteur"));
        var v = game.Vessel;
        game.Control.PlanFor(game, v).AddAt(game.System.Ut + 600.0).Dv = new DVec3(25.0, 0.0, 0.0);
        var result = game.Control.Transmit(game, v, "Relever le périapse", execute: false);
        Assert.StartsWith("PAD reçu", result);
        Assert.NotNull(game.Control.Pad);
        Assert.Equal("Relever le périapse", game.Control.Pad!.Note);
        Assert.Single(game.Maneuvers.Nodes);
        v.StepPhysics(0.1);                        // altitude au-dessus du relief : mise à jour par la physique
        var (data, live) = game.Control.Read(game, v);
        Assert.True(live);                         // équipage à bord : le centre est sur place
        Assert.NotNull(data);
        Assert.InRange(data!.AltitudeM, 150_000.0, 250_000.0);
    }

    [Fact]
    public void Probe_Program_Burns_On_Rails_And_Uses_Propellant()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("aurore_sonde"));
        var probe = game.Vessel;
        foreach (var e in probe.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>())
            e.Active = true;
        Assert.True(game.Launch("orbiteur"));
        if (!game.Others.Contains(probe))
            game.Others.Add(probe);

        var ut = probe.Ut + 60.0;
        var up = new Uplink(probe.Id, probe.Name, "test", probe.Ut, [(ut, new DVec3(50.0, 0.0, 0.0))], "", true);
        Assert.StartsWith("Programme de bord", game.Control.Receive(game, up));
        var fuel = probe.RemainingFuel;
        var speed = probe.OsculatingOrbit.VelocityAt(ut + 1.0).Length();
        probe.PropagateRails(61.0);
        game.Control.Update(game);
        Assert.Empty(game.Control.Programs);
        Assert.True(probe.RemainingFuel < fuel);
        Assert.InRange(probe.Velocity.Length() - speed, 45.0, 55.0);
    }

    [Fact]
    public void Control_Room_Has_Tiered_Desks_And_Blocks_Walking_Through_Them()
    {
        Assert.Contains(MissionControlScene.Desks, d => d.Role == "FLIGHT");
        Assert.Contains(MissionControlScene.Desks, d => d.Role == "CAPCOM");
        var fido = MissionControlScene.Desks.Single(d => d.Role == "FIDO");
        var flight = MissionControlScene.Desks.Single(d => d.Role == "FLIGHT");
        Assert.True(flight.Center.Y > fido.Center.Y);                  // gradins
        Assert.Equal(flight.Center.Y, MissionControlScene.FloorAt(flight.Center.Z), 6);
        Assert.True(MissionControlScene.Blocked(fido.Center.X, fido.Center.Z));
        Assert.False(MissionControlScene.Blocked(fido.Center.X, fido.Center.Z - 1.2));
        // Debout derrière FIDO, regard vers son pupitre : c'est lui qu'on vise.
        var eye = new DVec3(fido.Center.X, fido.Center.Y + 1.65, fido.Center.Z - 1.2);
        Assert.Equal("FIDO", MissionControlScene.DeskInFront(eye, new DVec3(0.0, -0.4, 1.0).Normalized())?.Role);
    }

    [Fact]
    public void History_Is_Sampled_And_Pad_Can_Be_Acknowledged()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("orbiteur"));
        var v = game.Vessel;
        for (var i = 0; i < 4; i++)
        {
            v.PropagateRails(6.0);
            game.Control.Read(game, v);
        }
        Assert.True(game.Control.History(v.Id).Count >= 3);

        game.Control.PlanFor(game, v).AddAt(game.System.Ut + 600.0).Dv = new DVec3(10.0, 0.0, 0.0);
        game.Control.Transmit(game, v, "", execute: false);
        Assert.False(game.Control.PadAcknowledged);
        game.Control.Acknowledge(game);
        Assert.True(game.Control.PadAcknowledged);
        Assert.Single(game.Control.Acks);
    }

    [Fact]
    public void Alarms_Light_The_Right_Desk_And_Rearm_When_They_Return()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("orbiteur"));
        var v = game.Vessel;
        var tanks = v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().ToList();
        foreach (var t in tanks)
            t.Amount = t.Capacity * 0.05;
        game.Control.Survey(game);
        var fuel = Assert.Single(game.Control.Alarms, a => a.Code == "FUEL");
        Assert.Equal("BOOSTER", fuel.Role);
        Assert.True(game.Control.MasterAlarm);
        game.Control.AcknowledgeAlarm(fuel);
        Assert.False(game.Control.MasterAlarm);

        // Ergols refaits puis de nouveau bas : l'alarme sonne encore.
        foreach (var t in tanks)
            t.Amount = t.Capacity;
        game.Control.Survey(game);
        Assert.DoesNotContain(game.Control.Alarms, a => a.Code == "FUEL");
        foreach (var t in tanks)
            t.Amount = t.Capacity * 0.05;
        game.Control.Survey(game);
        Assert.True(game.Control.MasterAlarm);
    }

    [Fact]
    public void Voice_Loops_Keep_Their_Channels()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("orbiteur"));
        game.Control.Say(game, "FLIGHT", "FIDO", "Go pour le transfert");
        game.Control.Say(game, "AIR-SOL", "CAPCOM", "Vous êtes go");
        game.Control.Say(game, "AIR-SOL", "CAPCOM", "   ");
        Assert.Equal(2, game.Control.Loops.Count);
        Assert.Single(game.Control.Loops, l => l.Channel == "AIR-SOL");
    }

    [Fact]
    public void Entrance_Hall_Connects_To_The_Control_Room()
    {
        // Du hall à la porte de la salle par le couloir, sans obstacle ; la table bloque.
        var x = MissionControlScene.Entrance.X;
        for (var z = MissionControlScene.Entrance.Z; z < MissionControlScene.Back + 1.0; z += 0.1)
            Assert.False(MissionControlScene.Blocked(x, z), $"bloqué en z = {z:0.0}");
        Assert.True(MissionControlScene.Blocked(0.5, -21.0));
        Assert.True(MissionControlScene.Blocked(0.0, -12.0));          // derrière le mur du couloir
    }
}
