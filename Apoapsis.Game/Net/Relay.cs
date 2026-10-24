using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Apoapsis.Game.Net;

/// <summary>
/// Relais pour jouer par Internet sans ouvrir de port chez l'hôte : un petit serveur
/// placé sur une machine joignable (VPS…) où l'hôte et les invités se connectent en
/// sortie. Chaque connexion commence par une ligne de texte :
/// <list type="bullet">
/// <item><c>HOTE &lt;salon&gt;</c> : connexion de contrôle de l'hôte (réponse <c>OK</c>, puis
/// <c>INVITE &lt;n&gt;</c> à chaque invité) ;</item>
/// <item><c>REJOINDRE &lt;salon&gt;</c> : un invité, mis en attente ;</item>
/// <item><c>ACCEPTE &lt;salon&gt; &lt;n&gt;</c> : l'hôte ouvre une connexion par invité, que le
/// relais raccorde à l'invité n : ensuite les octets passent tels quels.</item>
/// </list>
/// Le relais ne lit rien du jeu ; lancement : <c>Apoapsis.Editor --relais [port]</c>.
/// </summary>
public sealed class Relay : IDisposable
{
    public const int DefaultPort = 27451;

    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<string, NetworkStream> _hosts = new();
    private readonly ConcurrentDictionary<(string Room, int Id), TcpClient> _waiting = new();
    private int _nextId;
    private volatile bool _disposed;

    public int Port { get; }

    public Relay(int port = DefaultPort)
    {
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        new Thread(AcceptLoop) { IsBackground = true, Name = "apoapsis-relais" }.Start();
    }

    private void AcceptLoop()
    {
        while (!_disposed)
        {
            try
            {
                var client = _listener.AcceptTcpClient();
                client.NoDelay = true;
                new Thread(() => Handle(client)) { IsBackground = true }.Start();
            }
            catch (Exception)
            {
                if (_disposed)
                    return;
            }
        }
    }

    /// <summary>Ligne d'en-tête lue octet par octet (rien de plus n'est consommé du flux).</summary>
    public static string? ReadLine(Stream s)
    {
        var bytes = new List<byte>();
        while (bytes.Count < 200)
        {
            var b = s.ReadByte();
            if (b < 0)
                return null;
            if (b == '\n')
                return Encoding.UTF8.GetString([.. bytes]).Trim();
            bytes.Add((byte)b);
        }
        return null;
    }

    public static void WriteLine(Stream s, string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        s.Write(bytes);
        s.Flush();
    }

    private void Handle(TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            var words = (ReadLine(stream) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (words)
            {
                case ["HOTE", var room]:
                    if (!_hosts.TryAdd(room, stream))
                    {
                        WriteLine(stream, "PRIS");
                        client.Close();
                        return;
                    }
                    WriteLine(stream, "OK");
                    Console.WriteLine($"[relais] salon {room} ouvert");
                    // Tant que la connexion de contrôle vit, le salon existe.
                    while (!_disposed && ReadLine(stream) is not null)
                    {
                    }
                    _hosts.TryRemove(room, out _);
                    Console.WriteLine($"[relais] salon {room} fermé");
                    client.Close();
                    break;
                case ["REJOINDRE", var room]:
                    if (!_hosts.TryGetValue(room, out var control))
                    {
                        client.Close();
                        return;
                    }
                    var next = Interlocked.Increment(ref _nextId);
                    _waiting[(room, next)] = client;
                    lock (control)
                        WriteLine(control, $"INVITE {next}");
                    break;
                case ["ACCEPTE", var room, var idText] when int.TryParse(idText, out var accepted):
                    if (!_waiting.TryRemove((room, accepted), out var guest))
                    {
                        client.Close();
                        return;
                    }
                    Pipe(client, guest);
                    break;
                default:
                    client.Close();
                    break;
            }
        }
        catch (Exception)
        {
            client.Close();
        }
    }

    private static void Pipe(TcpClient a, TcpClient b)
    {
        void Copy(TcpClient from, TcpClient to)
        {
            try
            {
                from.GetStream().CopyTo(to.GetStream());
            }
            catch (Exception)
            {
            }
            from.Close();
            to.Close();
        }
        new Thread(() => Copy(a, b)) { IsBackground = true }.Start();
        new Thread(() => Copy(b, a)) { IsBackground = true }.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _listener.Stop();
        foreach (var c in _waiting.Values)
            c.Close();
    }
}
