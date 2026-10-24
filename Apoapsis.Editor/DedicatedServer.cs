using System.Diagnostics;
using Apoapsis.Game.Net;

namespace Apoapsis.Editor;

/// <summary>
/// Serveur dédié sans fenêtre : il fait tourner l'univers en continu (temps, orbites des
/// vaisseaux des joueurs, colonies), accueille les joueurs et sauvegarde le monde toutes
/// les minutes (et à l'arrêt). Les joueurs vont et viennent ; leurs vaisseaux restent.
///
///   Apoapsis.Editor --serveur [port] [--relais adresse[:port]] [--partie fichier.json]
/// </summary>
public static class DedicatedServer
{
    public static void Run(string[] args)
    {
        var port = args.Length > 0 && int.TryParse(args[0], out var p) ? p : Multiplayer.DefaultPort;
        string? relay = null;
        var savePath = Path.Combine(Apoapsis.Game.Game.SaveDir, "serveur.json");
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--relais")
                relay = args[i + 1];
            else if (args[i] == "--partie")
                savePath = args[i + 1];
        }

        var game = new Apoapsis.Game.Game();
        if (File.Exists(savePath) && game.Load(savePath))
            Console.WriteLine($"[serveur] monde repris de {savePath} ({game.Remote.Count} vaisseaux de joueurs)");
        else
            Console.WriteLine($"[serveur] nouveau monde ({savePath})");

        using var session = relay is null ? Multiplayer.Host("Serveur", port) : Multiplayer.HostViaRelay("Serveur", relay);
        session.Dedicated = true;
        Console.WriteLine($"[serveur] {session.Status}");

        var stop = false;
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop = true;
        };

        var clock = Stopwatch.StartNew();
        var last = clock.Elapsed.TotalSeconds;
        var nextSave = last + 60.0;
        var status = session.Status;
        var players = 0;
        while (!stop)
        {
            var now = clock.Elapsed.TotalSeconds;
            var dt = Math.Clamp(now - last, 0.0, 0.1);
            last = now;
            session.Update(game, dt);
            game.Update(dt);
            if (session.Status != status)
                Console.WriteLine($"[serveur] {status = session.Status}");
            if (session.Players.Count - 1 != players)
            {
                players = session.Players.Count - 1;
                Console.WriteLine($"[serveur] {players} joueur(s) : {string.Join(", ", session.Players.Skip(1).Select(x => x.Name))}");
            }
            if (now >= nextSave)
            {
                nextSave = now + 60.0;
                game.Save(savePath);
            }
            Thread.Sleep(30);
        }
        game.Save(savePath);
        Console.WriteLine($"[serveur] monde sauvegardé ({savePath}), arrêt");
    }
}
