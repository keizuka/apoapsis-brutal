using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Game.Net;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Multijoueur coop : un hôte et un client dans le même processus, sur la boucle locale.</summary>
[Collection("XDG_DATA_HOME")]
public class MultiplayerTests
{
    private static void Pump(Apoapsis.Game.Game a, Multiplayer ma, Apoapsis.Game.Game b, Multiplayer mb, double seconds, Func<bool>? until = null)
    {
        const double dt = 1.0 / 30.0;
        for (var t = 0.0; t < seconds; t += dt)
        {
            ma.Update(a, dt);
            a.Update(dt);
            mb.Update(b, dt);
            b.Update(dt);
            Thread.Sleep(5);
            if (until?.Invoke() == true)
                return;
        }
    }

    [Fact]
    public void Host_And_Client_Share_Vessels_Time_Warp_And_Chat()
    {
        var host = new Apoapsis.Game.Game();
        host.Launch("aurore");
        var client = new Apoapsis.Game.Game();
        client.Launch("faucon");
        client.Vessel.Name = "Faucon de Bob";

        using var server = Multiplayer.Host("Alice", port: 0);
        using var joiner = Multiplayer.Join("Bob", "127.0.0.1", server.Port);
        Pump(host, server, client, joiner, 5.0, () => client.Remote.Count > 0 && host.Remote.Count > 0);

        Assert.True(joiner.Welcomed);
        // Chacun voit le vaisseau actif de l'autre, avec le bon propriétaire.
        var aurore = Assert.Single(client.Remote, r => r.Id == host.Vessel.Id);
        Assert.Equal("Alice", aurore.Owner);
        var faucon = Assert.Single(host.Remote, r => r.Id == client.Vessel.Id);
        Assert.Equal("Bob", faucon.Owner);
        Assert.Equal("Faucon de Bob", faucon.Name);

        // Heure : le client suit l'hôte ; positions cohérentes (même orbite extrapolée).
        Pump(host, server, client, joiner, 1.0);
        Assert.InRange(client.System.Ut - host.System.Ut, -0.5, 0.5);
        Assert.True((aurore.Position - host.Vessel.Position).Length() < 2_000.0, $"écart {(aurore.Position - host.Vessel.Position).Length():0} m");

        // Accéléré : le plus lent l'emporte.
        host.System.WarpIndex = 3;
        Pump(host, server, client, joiner, 0.5);
        Assert.Equal(0, host.System.WarpIndex);
        client.System.WarpIndex = 2;
        Pump(host, server, client, joiner, 2.0, () => host.System.WarpIndex == 2 && client.System.WarpIndex == 2);
        Assert.Equal(2, host.System.WarpIndex);
        Assert.Equal(2, client.System.WarpIndex);

        // Chat dans les deux sens.
        joiner.SendChat(client, "salut");
        Pump(host, server, client, joiner, 2.0, () => server.Chat.Any(c => c.Text == "salut"));
        Assert.Contains(server.Chat, c => c.From == "Bob" && c.Text == "salut");
        Assert.Contains(server.Players, p => p.Name == "Bob");
    }

    private static Vessel Load(string id, CelestialBody body)
    {
        var entry = Craft.Catalog().First(c => c.Id == id);
        var v = Vessel.FromCraft(entry.Craft, PartCatalog.LoadEmbedded());
        v.RefBody = body;
        v.Name = entry.Craft.Name;
        return v;
    }

    private static void SetActive(Apoapsis.Game.Game game, Vessel v) =>
        typeof(Apoapsis.Game.Game).GetProperty("Vessel")!.SetValue(game, v);

    [Fact]
    public void Players_Dock_Swap_Control_And_Undock_On_Request()
    {
        var alice = new Apoapsis.Game.Game();
        var bob = new Apoapsis.Game.Game();
        alice.System.Ut = 0.0;
        bob.System.Ut = 0.0;
        var earth = alice.System.GetBody("earth")!;

        // Bob pilote la station ; Alice arrive en capsule à 3 m de son port, à 0,15 m/s.
        var orbit = Orbit.FromElements(earth.Mu, earth.Radius + 400e3, 0.0, 0.5, 0.0, 0.0, 0.0, 0.0);
        var station = Load("station_heliade", bob.System.GetBody("earth")!);
        station.Position = orbit.PositionAt(0.0);
        station.Velocity = orbit.VelocityAt(0.0);
        station.Attitude = DQuat.FromTo(DVec3.UnitY, -station.Velocity.Normalized());
        SetActive(bob, station);
        var stationParts = station.Parts.Count;

        var capsule = Load("mistral_amarrage", earth);
        var port = station.Ports.First(p => p.Part.Parent is null);
        var face = station.PortFace(port);
        var axis = station.PortAxis(port);
        capsule.Attitude = DQuat.FromTo(DVec3.UnitY, -axis);
        var capsulePort = capsule.Ports.First();
        capsule.Position = face + axis * 3.0 - capsule.Attitude.Rotate(Vessel.PortFaceLocal(capsulePort) - capsule.CenterOfMassLocal);
        capsule.Velocity = station.Velocity - axis * 0.15;
        SetActive(alice, capsule);
        var capsuleParts = capsule.Parts.Count;

        using var host = Multiplayer.Host("Alice", port: 0);
        alice.Session = host;
        using var client = Multiplayer.Join("Bob", "127.0.0.1", host.Port);
        bob.Session = client;

        Pump(alice, host, bob, client, 40.0, () => bob.IsPassenger);
        Assert.Equal(capsuleParts + stationParts, alice.Vessel.Parts.Count);
        Assert.True(bob.IsPassenger, "Bob doit être passager du vaisseau combiné");
        Assert.Equal(alice.Vessel.Id, bob.Vessel.Id);
        Assert.False(bob.CanControl);

        // Bob demande les commandes : il pilote le vaisseau combiné, Alice devient passagère.
        client.Request(bob, "control");
        Pump(alice, host, bob, client, 5.0, () => !bob.IsPassenger && alice.IsPassenger);
        Assert.False(bob.IsPassenger);
        Assert.True(alice.IsPassenger);
        Assert.Equal(capsuleParts + stationParts, bob.Vessel.Parts.Count);
        Assert.DoesNotContain(bob.Remote, r => r.Id == bob.Vessel.Id);

        // Alice demande le désamarrage : la station reste à Bob,
        // la capsule revient à Alice.
        host.Request(alice, "undock");
        Pump(alice, host, bob, client, 5.0, () => !alice.IsPassenger);
        Assert.False(alice.IsPassenger);
        Assert.Equal(capsuleParts, alice.Vessel.Parts.Count);
        Assert.Equal(stationParts, bob.Vessel.Parts.Count);

        Assert.Contains(alice.Remote, r => r.Owner == "Bob");
    }

    [Fact]
    public void Host_Save_Keeps_Other_Players_Vessels_And_Gives_Them_Back()
    {
        var host = new Apoapsis.Game.Game();
        host.Launch("aurore");
        var bob = new Apoapsis.Game.Game();
        bob.Launch("faucon");
        var faucon = bob.Vessel.Id;

        var path = Path.Combine(Path.GetTempPath(), $"apoapsis-mj-{Guid.NewGuid():N}.json");
        try
        {
            using (var server = Multiplayer.Host("Alice", port: 0))
            using (var client = Multiplayer.Join("Bob", "127.0.0.1", server.Port))
            {
                Pump(host, server, bob, client, 5.0, () => host.Remote.Any(r => r.Id == faucon));
                Assert.Contains(host.Remote, r => r.Id == faucon);
                host.Save(path);
            }

            // Partie relancée par l'hôte : le Faucon de Bob est là, à Bob.
            var reloaded = new Apoapsis.Game.Game();
            Assert.True(reloaded.Load(path));
            var kept = Assert.Single(reloaded.Remote, r => r.Id == faucon);
            Assert.Equal("Bob", kept.Owner);

            // Bob revient (nouvelle partie de son côté) : il retrouve son Faucon (Tab).
            var bobAgain = new Apoapsis.Game.Game();
            bobAgain.Launch("aurore");
            using var server2 = Multiplayer.Host("Alice", port: 0);
            using var client2 = Multiplayer.Join("Bob", "127.0.0.1", server2.Port);
            Pump(reloaded, server2, bobAgain, client2, 5.0, () => bobAgain.Others.Any(o => o.Id == faucon));
            var back = Assert.Single(bobAgain.Others, o => o.Id == faucon);
            Assert.Null(back.Owner);
            Assert.DoesNotContain(bobAgain.Remote, r => r.Id == faucon);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Guest_Save_Restores_Own_Vessels_On_Rejoin()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"apoapsis-invite-{Guid.NewGuid():N}");
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir);
        try
        {
            var bob = new Apoapsis.Game.Game();
            bob.Launch("faucon");
            var faucon = bob.Vessel.Id;

            // Nouvel hôte qui ne connaît pas le Faucon ; Bob revient avec une autre fusée.
            var host = new Apoapsis.Game.Game();
            host.Launch("aurore");
            var bobAgain = new Apoapsis.Game.Game();
            bobAgain.Launch("aurore");
            using var server = Multiplayer.Host("Alice", port: 0);
            using var client = Multiplayer.Join("Bob", "127.0.0.1", server.Port);
            Assert.True(bob.SaveGuest(Apoapsis.Game.Game.GuestSavePath(client.HostAddress)));
            Pump(host, server, bobAgain, client, 5.0, () => bobAgain.Others.Any(o => o.Id == faucon));
            var back = Assert.Single(bobAgain.Others, o => o.Id == faucon);
            Assert.Null(back.Owner);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Players_Meet_Through_A_Relay_Without_Inbound_Connections()
    {
        using var relay = new Relay(port: 0);
        var alice = new Apoapsis.Game.Game();
        alice.Launch("aurore");
        var bob = new Apoapsis.Game.Game();
        bob.Launch("faucon");
        var faucon = bob.Vessel.Id;

        using var host = Multiplayer.HostViaRelay("Alice", $"127.0.0.1:{relay.Port}");
        for (var i = 0; i < 200 && !host.Status.StartsWith("Salon ouvert"); i++)
            Thread.Sleep(10);
        Assert.StartsWith("Salon ouvert", host.Status);

        using var client = Multiplayer.Join("Bob", $"{host.RoomCode.ToLowerInvariant()}@127.0.0.1:{relay.Port}");
        Pump(alice, host, bob, client, 5.0, () => client.Welcomed && alice.Remote.Any(r => r.Id == faucon));
        Assert.True(client.Welcomed);
        Assert.Contains(alice.Remote, r => r.Id == faucon);
        Assert.Contains(bob.Remote, r => r.Owner == "Alice");
    }

    [Fact]
    public void Dedicated_Server_Keeps_Departed_Players_Vessels()
    {
        var server = new Apoapsis.Game.Game();
        var bob = new Apoapsis.Game.Game();
        bob.Launch("faucon");
        var faucon = bob.Vessel.Id;
        using var host = Multiplayer.Host("Serveur", port: 0);
        host.Dedicated = true;
        var client = Multiplayer.Join("Bob", "127.0.0.1", host.Port);
        Pump(server, host, bob, client, 5.0, () => server.Remote.Any(r => r.Id == faucon));
        Assert.Contains(server.Remote, r => r.Id == faucon);
        Assert.DoesNotContain(bob.Remote, r => r.Id == server.Vessel.Id); // le serveur n'a pas de vaisseau à lui

        client.Dispose();
        for (var i = 0; i < 100; i++)
        {
            host.Update(server, 1.0 / 30.0);
            server.Update(1.0 / 30.0);
            Thread.Sleep(5);
        }
        Assert.Contains(server.Remote, r => r.Id == faucon && r.Owner == "Bob");
    }

    [Fact]
    public void Colony_Links_Reach_The_Other_Players()
    {
        var host = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(host.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            host.Update(1.0 / 50.0);
        var basis = host.Vessel;
        ColonyEconomy.Add(basis, Resources.Materials, 10_000.0);
        Assert.Equal("", host.Found("Tranquillité"));
        Assert.Equal("", host.BuildAt(basis, Craft.Catalog().First(c => c.Id == "rover_prospecteur").Craft));
        for (var t = 0.0; t < 5.0; t += 1.0 / 50.0)
            host.Update(1.0 / 50.0);
        Assert.Equal("", host.Link(host.Vessel, basis, LinkKind.Power));

        var client = new Apoapsis.Game.Game();
        client.Launch("faucon");
        using var server = Multiplayer.Host("Alice", port: 0);
        using var joiner = Multiplayer.Join("Bob", "127.0.0.1", server.Port);
        Pump(host, server, client, joiner, 6.0, () => client.RemoteLinks.TryGetValue("Alice", out var l) && l.Count == 1);
        var link = Assert.Single(client.RemoteLinks["Alice"]);
        Assert.Equal(LinkKind.Power, link.Kind);
        Assert.Contains(client.Remote, r => r.Id == link.B);

        // Démontée chez Alice : la liste vide part aussi.
        host.Unlink(host.Links[0]);
        Pump(host, server, client, joiner, 3.0, () => client.RemoteLinks["Alice"].Count == 0);
        Assert.Empty(client.RemoteLinks["Alice"]);
    }
}
