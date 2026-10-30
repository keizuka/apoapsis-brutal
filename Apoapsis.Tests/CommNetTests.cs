using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Réseau : portée √(P₁P₂), masquage par les corps, relais, sonde coupée = commandes bloquées.</summary>
public class CommNetTests
{
    private static readonly PartCatalog Catalog = PartCatalog.LoadEmbedded();

    private static Vessel Probe(Apoapsis.Game.Game game, params string[] extra)
    {
        var craft = new Craft { Name = "Sonde" };
        craft.Parts.Add(new CraftPart { PartId = "probe_core", Pos = DVec3.Zero });
        foreach (var id in extra)
            craft.Parts.Add(new CraftPart { PartId = id, Pos = new DVec3(1.0, 0.0, 0.0), Parent = 0 });
        var v = Vessel.FromCraft(craft, Catalog);
        v.RefBody = game.System.GetBody("earth")!;
        v.Ut = game.System.Ut;
        return v;
    }

    /// <summary>Position (relative à la Terre) à <paramref name="altitude"/> m à la verticale d'une station.</summary>
    private static DVec3 Above(Apoapsis.Game.Game game, string station, double altitude)
    {
        var earth = game.System.GetBody("earth")!;
        var s = CommNetwork.Stations.First(x => x.Name == station);
        var up = BodyFrame.At(earth, game.System.Ut).ToInertial(s.BodyDirection());
        return up * (earth.Radius + altitude);
    }

    [Fact]
    public void Probe_Above_A_Station_Is_Connected_And_Loses_Control_Behind_The_Earth()
    {
        var game = new Apoapsis.Game.Game();
        var probe = Probe(game);
        typeof(Apoapsis.Game.Game).GetProperty("Vessel")!.SetValue(game, probe);

        probe.Position = Above(game, "Goldstone", 500e3);
        game.Network.Update(game, 0.0, force: true);
        var link = game.Network.ConnectionOf(probe);
        Assert.True(link.Connected);
        Assert.True(link.Strength > 0.9);
        Assert.True(game.CanControl);

        // Antipode de Goldstone (océan Indien) : aucune station en vue.
        probe.Position = -Above(game, "Goldstone", 500e3);
        game.Network.Update(game, 0.0, force: true);
        if (!game.Network.ConnectionOf(probe).Connected)
            Assert.False(game.CanControl, "une sonde coupée du sol ne répond plus");
    }

    [Fact]
    public void Signal_Map_Is_Linked_Above_A_Station_And_Dead_Far_Away()
    {
        var game = new Apoapsis.Game.Game();
        var probe = Probe(game);
        game.Network.Update(game, 0.0, force: true);
        var earth = game.System.GetBody("earth")!;
        var earthAbs = game.System.AbsolutePosition(earth, game.System.Ut);
        var power = CommNetwork.Power(probe, relayOnly: false);

        Assert.True(game.Network.SignalAt(game.System, game.System.Ut, earthAbs + Above(game, "Goldstone", 500e3), power, probe) > 0.9);
        Assert.Equal(0.0, game.Network.SignalAt(game.System, game.System.Ut, earthAbs + Above(game, "Goldstone", 200_000e3), power, probe));
        Assert.Contains(game.Network.Ranges(power, probe), r => r.Ground && Math.Abs(r.Radius - Math.Sqrt(power * 2.5e11)) < 1.0);
    }

    [Fact]
    public void Lunar_Distance_Needs_A_Real_Antenna()
    {
        var game = new Apoapsis.Game.Game();
        var bare = Probe(game);
        var equipped = Probe(game, "antenne_a1");
        var far = Above(game, "Canberra", 380_000e3);
        bare.Position = far;
        equipped.Position = far + new DVec3(0, 0, 50.0);
        game.Others.Add(bare);
        game.Others.Add(equipped);
        game.Network.Update(game, 0.0, force: true);
        Assert.False(game.Network.ConnectionOf(bare).Connected, "l'antenne intégrée ne porte qu'à ~35 000 km");
        Assert.True(game.Network.ConnectionOf(equipped).Connected);
    }

    [Fact]
    public void Relay_Carries_A_Probe_Out_Of_Direct_Reach()
    {
        var game = new Apoapsis.Game.Game();
        var earth = game.System.GetBody("earth")!;
        // Sonde à 1 000 km au-dessus du sud de l'océan Indien : aucune station en vue.
        var lat = -45.0 * Math.PI / 180.0;
        var lon = 70.0 * Math.PI / 180.0;
        var dir = new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
        var up = BodyFrame.At(earth, game.System.Ut).ToInertial(dir);
        var probe = Probe(game, "antenne_a1");
        probe.Position = up * (earth.Radius + 1_000e3);
        game.Others.Add(probe);
        game.Network.Update(game, 0.0, force: true);
        Assert.False(game.Network.ConnectionOf(probe).Connected);

        var relay = Probe(game, "antenne_relais_r1");
        relay.Name = "Relais";
        relay.Position = up * (earth.Radius + 20_000e3); // voit Canberra et la sonde
        game.Others.Add(relay);
        game.Network.Update(game, 0.0, force: true);
        var link = game.Network.ConnectionOf(probe);
        Assert.True(link.Connected);
        Assert.Equal("Relais", link.Path[0]);
        Assert.Contains("Canberra", link.Path);
    }
}
