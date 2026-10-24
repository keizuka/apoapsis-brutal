using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Game.Net;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Multijoueur coop : un hôte et un client dans le même processus, sur la boucle locale.</summary>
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
}
