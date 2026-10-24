using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Apoapsis.Game.Net;

/// <summary>
/// Une connexion TCP : messages JSON préfixés de leur longueur (4 octets, gros-boutiste).
/// La lecture tourne sur son propre fil et dépose les messages dans une file que le
/// jeu vide à chaque image ; l'écriture est protégée par un verrou.
/// </summary>
public sealed class Peer : IDisposable
{
    private const int MaxMessage = 8 << 20;

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly object _writeLock = new();
    private readonly ConcurrentQueue<(Peer From, JsonObject Message)> _inbox;
    private readonly Thread _reader;
    private volatile bool _closed;

    public Peer(TcpClient client, ConcurrentQueue<(Peer, JsonObject)> inbox)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
        _inbox = inbox;
        Endpoint = client.Client.RemoteEndPoint?.ToString() ?? "?";
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = $"apoapsis-net {Endpoint}" };
        _reader.Start();
    }

    public string Endpoint { get; }

    /// <summary>Nom du joueur (après « hello »).</summary>
    public string Name { get; set; } = "";

    /// <summary>Accéléré demandé par ce joueur (indice des rails).</summary>
    public int RequestedWarp { get; set; }

    public bool Closed => _closed;

    public void Send(JsonObject message)
    {
        if (_closed)
            return;
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        try
        {
            lock (_writeLock)
            {
                _stream.Write(header);
                _stream.Write(bytes);
            }
        }
        catch (Exception)
        {
            Close();
        }
    }

    private void ReadLoop()
    {
        var header = new byte[4];
        try
        {
            while (!_closed)
            {
                if (!ReadExactly(header))
                    break;
                var length = BinaryPrimitives.ReadInt32BigEndian(header);
                if (length <= 0 || length > MaxMessage)
                    break;
                var body = new byte[length];
                if (!ReadExactly(body))
                    break;
                if (JsonNode.Parse(body) is JsonObject message)
                    _inbox.Enqueue((this, message));
            }
        }
        catch (Exception)
        {
            // Connexion coupée ou message illisible : on ferme.
        }
        Close();
        _inbox.Enqueue((this, new JsonObject { ["type"] = "closed" }));
    }

    private bool ReadExactly(byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = _stream.Read(buffer, read, buffer.Length - read);
            if (n <= 0)
                return false;
            read += n;
        }
        return true;
    }

    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        try
        {
            _client.Close();
        }
        catch (Exception)
        {
        }
    }

    public void Dispose() => Close();
}
