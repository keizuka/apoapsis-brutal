using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game.Net;

/// <summary>Joueur connecté (pour la liste et la carte).</summary>
public sealed record PlayerInfo(string Name, string Vessel, string Body);

/// <summary>Ligne du chat (temps réel local, auteur, texte).</summary>
public sealed record ChatLine(DateTime Time, string From, string Text);

/// <summary>
/// Multijoueur coopératif, un joueur héberge : univers partagé, chacun pilote ses
/// vaisseaux. Étoile autour de l'hôte, qui relaie tout. Chaque joueur simule ses propres
/// vaisseaux et les diffuse : état du vaisseau actif 10 fois par seconde, plan complet
/// quand ses pièces changent (et toutes les 2 s), autres vaisseaux (colonies, stations)
/// une fois par seconde. L'hôte tient l'heure de l'univers et l'accéléré : le plus petit
/// demandé par les joueurs (le plus lent l'emporte). Les vaisseaux des autres sont
/// extrapolés sur leur orbite (ou avec le sol) entre deux messages.
///
/// Messages (JSON, champ « type ») : hello, welcome, players, time, warp, state,
/// vessel, remove, chat, closed (local).
/// </summary>
public sealed class Multiplayer : IDisposable
{
    public const int DefaultPort = 27450;
    public const int ProtocolVersion = 1;

    private readonly ConcurrentQueue<(Peer From, JsonObject Message)> _inbox = new();
    private readonly List<Peer> _peers = [];
    private readonly object _peersLock = new();
    private TcpListener? _listener;
    private TcpClient? _relayControl;
    private Peer? _server;
    private volatile bool _disposed;

    private double _stateClock, _fullClock, _othersClock, _timeClock;
    private int _lastPartCount = -1;
    private string _lastActiveId = "";
    private readonly HashSet<string> _published = [];
    private int _requestedWarp, _lastAppliedWarp, _hostWarp, _sentWarp = -1;
    private double? _hostUt;

    private Multiplayer(string name, bool host)
    {
        PlayerName = name;
        IsHost = host;
    }

    public string PlayerName { get; }
    public bool IsHost { get; }

    /// <summary>
    /// Serveur dédié (sans joueur) : il ne diffuse pas son propre vaisseau, l'accéléré suit
    /// les seuls joueurs, et les vaisseaux d'un joueur qui part restent dans l'univers
    /// (monde persistant, gardé par la sauvegarde du serveur).
    /// </summary>
    public bool Dedicated { get; set; }
    public string Status { get; private set; } = "";
    public List<PlayerInfo> Players { get; } = [];
    public List<ChatLine> Chat { get; } = [];

    /// <summary>Client : la session avec l'hôte est ouverte et acceptée.</summary>
    public bool Connected => IsHost || (_server is { Closed: false } && Welcomed);
    public bool Welcomed { get; private set; }

    public int Port { get; private set; }

    /// <summary>Héberge une partie sur <paramref name="port"/> (toutes les interfaces).</summary>
    public static Multiplayer Host(string name, int port = DefaultPort)
    {
        var m = new Multiplayer(name, host: true);
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        m.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        m._listener = listener;
        new Thread(() => m.AcceptLoop(listener)) { IsBackground = true, Name = "apoapsis-net accept" }.Start();
        m.Status = $"Hôte sur le port {m.Port}";
        m.Players.Add(new PlayerInfo(name, "", ""));
        return m;
    }

    /// <summary>Code du salon sur le relais (hôte via relais), sinon vide.</summary>
    public string RoomCode { get; private set; } = "";

    private static (string Host, int Port) Split(string address, int port)
    {
        var host = address.Trim();
        var colon = host.LastIndexOf(':');
        if (colon > 0 && int.TryParse(host[(colon + 1)..], out var p))
            (host, port) = (host[..colon], p);
        return (host, port);
    }

    /// <summary>
    /// Héberge par un relais (<see cref="Relay"/>) : aucune connexion entrante chez nous.
    /// Les invités rejoignent avec « CODE@relais ».
    /// </summary>
    public static Multiplayer HostViaRelay(string name, string relayAddress)
    {
        var (host, port) = Split(relayAddress, Relay.DefaultPort);
        var m = new Multiplayer(name, host: true);
        m.RoomCode = string.Concat(Enumerable.Range(0, 6).Select(_ => "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"[Random.Shared.Next(32)]));
        var control = new TcpClient();
        control.Connect(host, port);
        control.NoDelay = true;
        m._relayControl = control;
        var stream = control.GetStream();
        Relay.WriteLine(stream, $"HOTE {m.RoomCode}");
        m.Port = port;
        m.Status = $"Connexion au relais {host}:{port}…";
        m.Players.Add(new PlayerInfo(name, "", ""));
        new Thread(() =>
        {
            try
            {
                while (!m._disposed && Relay.ReadLine(stream) is { } line)
                {
                    if (line == "OK")
                        m.Status = $"Salon ouvert : les invités rejoignent « {m.RoomCode}@{host}:{port} »";
                    else if (line == "PRIS")
                        m.Status = "Code de salon déjà pris sur ce relais : réessayer";
                    else if (line.StartsWith("INVITE ") && int.TryParse(line[7..], out var id))
                    {
                        // Une connexion sortante par invité, raccordée par le relais.
                        var guest = new TcpClient();
                        guest.Connect(host, port);
                        Relay.WriteLine(guest.GetStream(), $"ACCEPTE {m.RoomCode} {id}");
                        var peer = new Peer(guest, m._inbox);
                        lock (m._peersLock)
                            m._peers.Add(peer);
                    }
                }
            }
            catch (Exception)
            {
            }
            if (!m._disposed)
                m.Status = "Relais perdu : plus personne ne peut rejoindre";
        }) { IsBackground = true, Name = "apoapsis-net relais" }.Start();
        return m;
    }

    /// <summary>
    /// Rejoint l'hôte <paramref name="address"/> (nom ou IP, « hôte:port » accepté), ou
    /// par un relais avec « CODE@relais[:port] ».
    /// </summary>
    public static Multiplayer Join(string name, string address, int port = DefaultPort)
    {
        if (address.Split('@') is [var room, var relayAddress])
        {
            var (relayHost, relayPort) = Split(relayAddress, Relay.DefaultPort);
            var r = new Multiplayer(name, host: false);
            var relayClient = new TcpClient();
            relayClient.Connect(relayHost, relayPort);
            Relay.WriteLine(relayClient.GetStream(), $"REJOINDRE {room.Trim().ToUpperInvariant()}");
            r._server = new Peer(relayClient, r._inbox);
            r._server.Send(new JsonObject { ["type"] = "hello", ["name"] = name, ["version"] = ProtocolVersion });
            r.Port = relayPort;
            r.HostAddress = $"{room.Trim().ToUpperInvariant()}@{relayHost}:{relayPort}";
            r.Status = $"Connexion au salon {room} par le relais {relayHost}:{relayPort}…";
            return r;
        }
        var m = new Multiplayer(name, host: false);
        var host = address.Trim();
        var colon = host.LastIndexOf(':');
        if (colon > 0 && int.TryParse(host[(colon + 1)..], out var p))
            (host, port) = (host[..colon], p);
        var client = new TcpClient();
        client.Connect(host, port);
        m._server = new Peer(client, m._inbox);
        m._server.Send(new JsonObject { ["type"] = "hello", ["name"] = name, ["version"] = ProtocolVersion });
        m.Port = port;
        m.HostAddress = $"{host}:{port}";
        m.Status = $"Connexion à {host}:{port}…";
        return m;
    }

    private void AcceptLoop(TcpListener listener)
    {
        while (!_disposed)
        {
            try
            {
                var client = listener.AcceptTcpClient();
                var peer = new Peer(client, _inbox);
                lock (_peersLock)
                    _peers.Add(peer);
            }
            catch (Exception)
            {
                if (_disposed)
                    return;
            }
        }
    }

    private List<Peer> Peers()
    {
        lock (_peersLock)
            return [.. _peers.Where(p => !p.Closed && p.Name.Length > 0)];
    }

    private void Broadcast(JsonObject message, Peer? except = null)
    {
        if (IsHost)
        {
            foreach (var p in Peers())
                if (p != except)
                    p.Send((JsonObject)message.DeepClone());
        }
        else
            _server?.Send(message);
    }

    // ------------------------------------------------------------------ par image

    /// <summary>À appeler à chaque image (avant Game.Update) : messages reçus, heure, accéléré, diffusion.</summary>
    public void Update(Game game, double dt)
    {
        while (_inbox.TryDequeue(out var item))
            Handle(game, item.From, item.Message);

        SyncWarp(game);
        Publish(game, dt);
    }

    private void SyncWarp(Game game)
    {
        // Un changement local de l'accéléré est une demande ; l'hôte tranche.
        if (game.System.WarpIndex != _lastAppliedWarp)
            _requestedWarp = game.System.WarpIndex;

        if (IsHost)
        {
            var effective = Dedicated ? (Peers().Count > 0 ? int.MaxValue : 0) : _requestedWarp;
            foreach (var p in Peers())
                effective = Math.Min(effective, p.RequestedWarp);
            game.System.WarpIndex = effective;
            _lastAppliedWarp = effective;
        }
        else
        {
            if (_requestedWarp != _sentWarp && Connected)
            {
                _server!.Send(new JsonObject { ["type"] = "warp", ["index"] = _requestedWarp });
                _sentWarp = _requestedWarp;
            }
            game.System.WarpIndex = _hostWarp;
            _lastAppliedWarp = _hostWarp;
            if (_hostUt is { } ut)
            {
                // Heure de l'hôte : on recale fermement les grands écarts, doucement les petits.
                var error = ut - game.System.Ut;
                game.System.Ut += Math.Abs(error) > 2.0 * Math.Max(game.System.WarpRate(), 1.0) ? error : error * 0.2;
                _hostUt = null;
            }
        }
    }

    /// <summary>Nous avons des liaisons à diffuser (ou venons de démonter la dernière).</summary>
    private bool _sentLinks;

    private void Publish(Game game, double dt)
    {
        if (!Connected)
            return;
        _stateClock += dt;
        _fullClock += dt;
        _othersClock += dt;
        _timeClock += dt;

        if (IsHost && _timeClock >= 0.1)
        {
            _timeClock = 0.0;
            Broadcast(new JsonObject { ["type"] = "time", ["ut"] = game.System.Ut, ["warp"] = game.System.WarpIndex });
        }

        var active = game.Vessel;
        if (game.IsPassenger)
            goto others; // à bord du vaisseau d'un autre : c'est lui qui le diffuse
        if (Dedicated)
            goto others; // serveur : pas de vaisseau à lui
        var changed = active.Parts.Count != _lastPartCount || active.Id != _lastActiveId;
        if (changed || _fullClock >= 2.0)
        {
            _fullClock = 0.0;
            _lastPartCount = active.Parts.Count;
            _lastActiveId = active.Id;
            SendVessel(active, game);
        }
        else if (_stateClock >= 0.1)
        {
            _stateClock = 0.0;
            Broadcast(State(active, game));
        }

    others:
        if (_othersClock >= 1.0)
        {
            _othersClock = 0.0;
            var owned = game.Others.Where(o => o.Owner is null && !o.IsDebris).ToList();
            foreach (var o in owned)
                SendVessel(o, game);
            // Vaisseaux disparus chez nous (amarrés, détruits) : retirés chez les autres.
            var alive = owned.Select(o => o.Id).Append(active.Id).ToHashSet();
            foreach (var gone in _published.Where(id => !alive.Contains(id)).ToList())
            {
                _published.Remove(gone);
                Broadcast(new JsonObject { ["type"] = "remove", ["id"] = gone });
            }
            // Tuyaux et lignes de nos colonies : renvoyés chaque seconde (les arrivants les reçoivent aussi).
            if (!Dedicated && (game.Links.Count > 0 || game.Tracks.Count > 0 || _sentLinks))
            {
                _sentLinks = game.Links.Count > 0 || game.Tracks.Count > 0;
                Broadcast(new JsonObject
                {
                    ["type"] = "links", ["from"] = PlayerName,
                    ["list"] = new JsonArray([.. game.Links.Select(l => (JsonNode)Game.LinkJson(l))]),
                    ["tracks"] = new JsonArray([.. game.Tracks.Select(t => (JsonNode)Game.TrackJson(t))]),
                });
            }
        }
    }

    private void SendVessel(Vessel v, Game game)
    {
        _published.Add(v.Id);
        var snapshot = Outgoing(v);
        Broadcast(new JsonObject
        {
            ["type"] = "vessel",
            ["owner"] = v.Owner ?? PlayerName,
            ["active"] = v == game.Vessel,
            ["ut"] = v.Ut,
            ["vessel"] = snapshot,
        });
    }

    /// <summary>Plan à envoyer : l'origine des pièces devient absolue (nos pièces portent notre nom).</summary>
    private JsonObject Outgoing(Vessel v)
    {
        var json = VesselSnapshot.ToJson(v);
        foreach (var part in (json["parts"]?.AsArray() ?? []).OfType<JsonObject>())
            if ((string?)part["origin"] is null)
                part["origin"] = PlayerName;
        return json;
    }

    /// <summary>Plan reçu : nos propres pièces redeviennent « à nous » (origine nulle).</summary>
    private Vessel? Incoming(Game game, JsonObject json, string owner)
    {
        if (VesselSnapshot.FromJson(json, game.Catalog, game.System) is not { } v)
            return null;
        foreach (var p in v.Parts)
        {
            p.OriginOwner ??= owner;
            if (p.OriginOwner == PlayerName)
                p.OriginOwner = null;
        }
        return v;
    }

    /// <summary>
    /// Arbitrage de l'amarrage : deux joueurs qui pilotent chacun l'un des deux vaisseaux
    /// détectent le contact en même temps ; seul celui dont le nom vient en premier fusionne,
    /// l'autre attend son message « docked ». Un vaisseau qui n'est pas piloté par son
    /// propriétaire (station, colonie) peut toujours être absorbé.
    /// </summary>
    public bool MayAbsorb(Vessel remote) =>
        remote.Owner is not { } owner || _activeOf.GetValueOrDefault(owner) != remote.Id
        || string.CompareOrdinal(PlayerName, owner) < 0;

    /// <summary>Notre vaisseau actif vient d'absorber <paramref name="absorbedId"/> (un autre joueur) par amarrage.</summary>
    public void Docked(string absorbedId, string intoId)
    {
        _published.Remove(absorbedId);
        Broadcast(new JsonObject { ["type"] = "docked", ["absorbed"] = absorbedId, ["into"] = intoId, ["by"] = PlayerName });
        _fullClock = 99.0; // plan complet du vaisseau combiné tout de suite
    }

    /// <summary>Désamarrage : on rend à <paramref name="owner"/> la moitié qu'il avait construite.</summary>
    public void HandOver(Game game, Vessel vessel, string owner)
    {
        _published.Remove(vessel.Id);
        Broadcast(new JsonObject { ["type"] = "handover", ["to"] = owner, ["from"] = PlayerName, ["vessel"] = Outgoing(vessel) });
    }

    private string? _pendingPassenger;

    /// <summary>Invité : adresse de l'hôte (nom de la sauvegarde locale de nos vaisseaux).</summary>
    public string HostAddress { get; private set; } = "";

    /// <summary>Passager : demande au pilote de désamarrer (« undock ») ou de nous passer les commandes (« control »).</summary>
    public void Request(Game game, string what)
    {
        if (!game.IsPassenger)
            return;
        Broadcast(new JsonObject { ["type"] = "request", ["what"] = what, ["to"] = game.Vessel.Owner, ["from"] = PlayerName, ["vessel"] = game.Vessel.Id });
        game.Log(what == "undock" ? $"Désamarrage demandé à {game.Vessel.Owner}" : $"Commandes demandées à {game.Vessel.Owner}");
    }

    /// <summary>On passe les commandes de notre vaisseau actif à <paramref name="player"/> et on reste à bord en passager.</summary>
    public void GiveControl(Game game, string player)
    {
        var v = game.Vessel;
        foreach (var p in v.Parts)
            p.OriginOwner ??= PlayerName; // nos pièces nous reviendront au désamarrage
        HandOver(game, v, player);
        v.Owner = player;
        game.Autopilot.Stop(v);
        game.Log($"{player} prend les commandes de {v.Name} : tu es passager");
    }

    private JsonObject State(Vessel v, Game game) => new()
    {
        ["type"] = "state",
        ["id"] = v.Id,
        ["owner"] = v.Owner ?? PlayerName,
        ["body"] = v.RefBody.Id,
        ["ut"] = v.Ut, // l'heure propre du vaisseau : sa position correspond à elle
        ["pos"] = VesselSnapshot.Vec(v.Position),
        ["vel"] = VesselSnapshot.Vec(v.Velocity),
        ["att"] = new JsonArray(v.Attitude.W, v.Attitude.X, v.Attitude.Y, v.Attitude.Z),
        ["ang"] = VesselSnapshot.Vec(v.AngularVelocity),
        ["throttle"] = v.Throttle,
        ["landed"] = v.Landed,
    };

    // ------------------------------------------------------------------ réception

    private void Handle(Game game, Peer from, JsonObject m)
    {
        switch ((string?)m["type"])
        {
            case "hello" when IsHost:
            {
                var name = ((string?)m["name"] ?? "joueur").Trim();
                if ((int?)m["version"] != ProtocolVersion)
                {
                    from.Send(new JsonObject { ["type"] = "refused", ["reason"] = $"version {(int?)m["version"]} au lieu de {ProtocolVersion}" });
                    from.Close();
                    return;
                }
                if (name == PlayerName || Peers().Any(p => p.Name == name))
                    name += $" ({Random.Shared.Next(100, 999)})";
                from.Name = name;
                var vessels = new JsonArray();
                foreach (var v in (Dedicated ? [] : new[] { game.Vessel }).Concat(game.Others.Where(o => !o.IsDebris)).Concat(game.Remote))
                    vessels.Add(new JsonObject { ["owner"] = v.Owner ?? PlayerName, ["active"] = v == game.Vessel, ["vessel"] = VesselSnapshot.ToJson(v) });
                from.Send(new JsonObject
                {
                    ["type"] = "welcome",
                    ["name"] = name,
                    ["ut"] = game.System.Ut,
                    ["warp"] = game.System.WarpIndex,
                    ["vessels"] = vessels,
                });
                AddChat(game, "", $"{name} a rejoint la partie");
                BroadcastPlayers(game);
                break;
            }
            case "welcome":
                Welcomed = true;
                Status = $"Connecté à l'hôte ({(string?)m["name"]})";
                game.System.Ut = (double?)m["ut"] ?? game.System.Ut;
                _hostWarp = (int?)m["warp"] ?? 0;
                foreach (var e in (m["vessels"]?.AsArray() ?? []).OfType<JsonObject>())
                {
                    // Nos vaisseaux gardés par la sauvegarde de l'hôte : ils nous reviennent (Tab).
                    if ((string?)e["owner"] == PlayerName && e["vessel"] is JsonObject mine
                        && Incoming(game, mine, PlayerName) is { } back && back.Id != game.Vessel.Id)
                    {
                        back.Owner = null;
                        back.Ground = game.GroundFor(back.RefBody);
                        game.Others.RemoveAll(o => o.Id == back.Id);
                        game.Others.Add(back);
                        game.Log($"{back.Name} retrouvé dans la partie de l'hôte (Tab)");
                        continue;
                    }
                    ApplyVessel(game, e);
                }
                // Nos vaisseaux de la sauvegarde invité que l'hôte n'avait pas.
                foreach (var json in game.GuestVessels(Game.GuestSavePath(HostAddress)))
                    if (Incoming(game, json, PlayerName) is { } own)
                    {
                        own.Owner = null;
                        own.Ground = game.GroundFor(own.RefBody);
                        game.Others.Add(own);
                        game.Log($"{own.Name} repris de ta sauvegarde (Tab)");
                    }
                break;
            case "refused":
                Status = $"Refusé : {(string?)m["reason"]}";
                break;
            case "players":
                Players.Clear();
                foreach (var p in (m["list"]?.AsArray() ?? []).OfType<JsonObject>())
                    Players.Add(new PlayerInfo((string?)p["name"] ?? "?", (string?)p["vessel"] ?? "", (string?)p["body"] ?? ""));
                break;
            case "time" when !IsHost:
                _hostUt = (double?)m["ut"];
                _hostWarp = (int?)m["warp"] ?? 0;
                break;
            case "warp" when IsHost:
                from.RequestedWarp = Math.Max((int?)m["index"] ?? 0, 0);
                break;
            case "state":
                ApplyState(game, m);
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "vessel":
                ApplyVessel(game, m);
                if (IsHost)
                {
                    Broadcast(m, except: from);
                    BroadcastPlayers(game);
                }
                break;
            case "links":
                if ((string?)m["from"] is { } linker && linker != PlayerName)
                {
                    game.RemoteLinks[linker] = [.. (m["list"]?.AsArray() ?? []).Select(Game.LinkFromJson).OfType<ColonyLink>()];
                    game.RemoteTracks[linker] = [.. (m["tracks"]?.AsArray() ?? []).Select(Game.TrackFromJson).OfType<Track>()];
                }
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "docked":
            {
                var absorbed = (string?)m["absorbed"] ?? "";
                var into = (string?)m["into"] ?? "";
                game.Remote.RemoveAll(r => r.Id == absorbed);
                game.Others.RemoveAll(o => o.Id == absorbed);
                if (game.Vessel.Id == absorbed)
                {
                    if (game.Remote.FirstOrDefault(r => r.Id == into) is { } merged)
                        game.BecomePassenger(merged);
                    else
                        _pendingPassenger = into; // le plan combiné arrive juste après
                }
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            }
            case "handover":
            {
                var to = (string?)m["to"] ?? "";
                if (m["vessel"] is JsonObject json)
                {
                    if (to == PlayerName)
                    {
                        if (Incoming(game, json, (string?)m["from"] ?? "?") is { } back)
                        {
                            game.Remote.RemoveAll(r => r.Id == back.Id);
                            game.TakeBack(back, PlayerName);
                        }
                    }
                    else
                        ApplyVessel(game, new JsonObject { ["owner"] = to, ["vessel"] = json.DeepClone() });
                }
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            }
            case "request":
            {
                var who = (string?)m["from"] ?? "?";
                if ((string?)m["to"] == PlayerName && !game.IsPassenger && game.Vessel.Id == (string?)m["vessel"])
                {
                    if ((string?)m["what"] == "undock")
                    {
                        AddChat(game, "", $"{who} demande le désamarrage");
                        game.UndockActive();
                    }
                    else
                        GiveControl(game, who);
                }
                else if (IsHost)
                    Broadcast(m, except: from);
                break;
            }
            case "remove":
                game.Remote.RemoveAll(r => r.Id == (string?)m["id"]);
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "room":
                if ((string?)m["from"] is { } walker && walker != PlayerName && m["pos"] is JsonArray rp)
                    _room[walker] = (new DVec3((double)rp[0]!, (double)rp[1]!, (double)rp[2]!), (double?)m["yaw"] ?? 0.0,
                        (string?)m["seat"], DateTime.UtcNow);
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "loop":
                game.Control.Hear(new LoopLine((string?)m["channel"] ?? "FLIGHT", (string?)m["from"] ?? "?", (string?)m["text"] ?? "", game.System.Ut));
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "checklist" when (string?)m["to"] == PlayerName:
                if ((string?)m["vessel"] == game.Vessel.Id && game.Checklist.Start((string?)m["id"] ?? "", (string?)m["from"] ?? ""))
                    game.Log($"Procédure reçue du sol ({(string?)m["from"]}) : {game.Checklist.Active?.Title}");
                break;
            case "checkprog" when (string?)m["to"] == PlayerName:
                game.Control.CrewProgress[(string?)m["vessel"] ?? ""] = ((string?)m["title"] ?? "", (int?)m["step"] ?? 0, (int?)m["total"] ?? 0);
                break;
            case "checklist" or "checkprog":
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "dsky":
                game.Control.Dsky[(string?)m["vessel"] ?? ""] = ((string?)m["text"] ?? "", (bool?)m["prog"] ?? false,
                    (bool?)m["restart"] ?? false, (bool?)m["gimbal"] ?? false);
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "padack":
                if ((string?)m["to"] == PlayerName)
                {
                    game.Control.Acks.Add(((string?)m["vessel"] ?? "", (string?)m["from"] ?? "?", game.System.Ut));
                    game.Log($"{(string?)m["from"]} ({(string?)m["vessel"]}) : PAD reçu, lu");
                }
                else if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "uplink":
                if ((string?)m["to"] == PlayerName)
                {
                    var nodes = (m["nodes"] as JsonArray ?? []).OfType<JsonArray>()
                        .Select(n => ((double)n[0]!, new DVec3((double)n[1]!, (double)n[2]!, (double)n[3]!))).ToList();
                    var up = new Uplink((string?)m["vessel"] ?? "", (string?)m["name"] ?? "", (string?)m["from"] ?? "?",
                        (double?)m["ut"] ?? game.System.Ut, nodes, (string?)m["note"] ?? "", (bool?)m["execute"] ?? false, (bool?)m["agc"] ?? false);
                    var result = game.Control.Receive(game, up);
                    game.Log($"Centre de mission ({up.From}) > {up.VesselName} : {result}");
                    if (up.Note.Length > 0)
                        AddChat(game, up.From + " (CAPCOM)", up.Note);
                }
                else if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "chat":
                AddChat(game, (string?)m["from"] ?? "?", (string?)m["text"] ?? "");
                if (IsHost)
                    Broadcast(m, except: from);
                break;
            case "closed":
                if (IsHost)
                {
                    if (from.Name.Length > 0)
                    {
                        // Ses vaisseaux quittent l'univers des autres (sauf sur un serveur
                        // dédié : ils restent en orbite, il les retrouvera en revenant).
                        if (!Dedicated)
                        {
                            var gone = game.Remote.Where(r => r.Owner == from.Name).Select(r => r.Id).ToList();
                            game.Remote.RemoveAll(r => r.Owner == from.Name);
                            foreach (var id in gone)
                                Broadcast(new JsonObject { ["type"] = "remove", ["id"] = id });
                        }
                        AddChat(game, "", $"{from.Name} a quitté la partie");
                        from.Name = "";
                    }
                    lock (_peersLock)
                        _peers.Remove(from);
                    BroadcastPlayers(game);
                }
                else
                {
                    Status = "Connexion perdue avec l'hôte";
                    Welcomed = false;
                    game.Remote.Clear();
                }
                break;
        }
    }

    private void BroadcastPlayers(Game game)
    {
        var list = new JsonArray { Player(PlayerName, game.Vessel) };
        foreach (var p in Peers())
        {
            var vessel = game.Remote.FirstOrDefault(r => r.Owner == p.Name && r.Name.Length > 0 && _activeOf.GetValueOrDefault(p.Name) == r.Id);
            list.Add(Player(p.Name, vessel));
        }
        Players.Clear();
        foreach (var p in list.OfType<JsonObject>())
            Players.Add(new PlayerInfo((string?)p["name"] ?? "?", (string?)p["vessel"] ?? "", (string?)p["body"] ?? ""));
        Broadcast(new JsonObject { ["type"] = "players", ["list"] = list });
    }

    private static JsonObject Player(string name, Vessel? v) =>
        new() { ["name"] = name, ["vessel"] = v?.Name ?? "", ["body"] = v?.RefBody.Name ?? "" };

    /// <summary>Vaisseau actif de chaque joueur distant (identifiant), pour la liste des joueurs.</summary>
    private readonly Dictionary<string, string> _activeOf = [];

    private void ApplyVessel(Game game, JsonObject m)
    {
        if (m["vessel"] is not JsonObject json)
            return;
        var owner = (string?)m["owner"] ?? "?";
        if (owner == PlayerName)
            return; // notre propre vaisseau relayé
        if (Incoming(game, json, owner) is not { } v)
            return;
        v.Owner = owner;
        v.Ground = game.GroundFor(v.RefBody);
        if ((double?)m["ut"] is { } ut && ut < game.System.Ut && !v.Landed)
            v.PropagateRails(game.System.Ut - ut);
        if ((bool?)m["active"] == true)
            _activeOf[owner] = v.Id;

        // Mise à jour sur place : la cible, les étiquettes et le vaisseau où l'on est passager
        // gardent leur objet.
        var existing = game.Remote.FirstOrDefault(r => r.Id == v.Id)
                       ?? (game.IsPassenger && game.Vessel.Id == v.Id ? game.Vessel : null);
        if (existing is not null)
        {
            existing.Name = v.Name;
            existing.RefBody = v.RefBody;
            existing.Ground = v.Ground;
            existing.Parts.Clear();
            existing.Parts.AddRange(v.Parts);
            existing.Position = v.Position;
            existing.Velocity = v.Velocity;
            existing.Attitude = v.Attitude;
            existing.AngularVelocity = v.AngularVelocity;
            existing.Ut = v.Ut;
            existing.Throttle = v.Throttle;
            existing.CurrentStage = v.CurrentStage;
            existing.Rebuild();
            existing.RestoreGroundState(v.Landed, v.Crashed);
        }
        else
            game.Remote.Add(v);

        if (_pendingPassenger == v.Id && game.Remote.FirstOrDefault(r => r.Id == v.Id) is { } merged)
        {
            _pendingPassenger = null;
            game.BecomePassenger(merged);
        }
    }

    private static void ApplyState(Game game, JsonObject m)
    {
        var id = (string?)m["id"];
        var v = game.Remote.FirstOrDefault(r => r.Id == id) ?? (game.IsPassenger && game.Vessel.Id == id ? game.Vessel : null);
        if (v is null)
            return; // le plan complet arrivera
        if (game.System.GetBody((string?)m["body"] ?? "") is { } body && body != v.RefBody)
        {
            v.RefBody = body;
            v.Ground = game.GroundFor(body);
        }
        v.Position = VesselSnapshot.ReadVec(m["pos"]);
        v.Velocity = VesselSnapshot.ReadVec(m["vel"]);
        if (m["att"] is JsonArray a && a.Count == 4)
            v.Attitude = new DQuat((double)a[0]!, (double)a[1]!, (double)a[2]!, (double)a[3]!).Normalized();
        v.AngularVelocity = VesselSnapshot.ReadVec(m["ang"]);
        v.Throttle = (double?)m["throttle"] ?? 0.0;
        v.Ut = (double?)m["ut"] ?? game.System.Ut;
        v.RestoreGroundState((bool?)m["landed"] ?? false, false);
        var lag = game.System.Ut - v.Ut;
        if (lag > 0.0 && !v.Landed)
            v.PropagateRails(lag);
        else if (lag > 0.0)
            v.PropagateLanded(lag);
    }

    private void AddChat(Game game, string from, string text)
    {
        Chat.Add(new ChatLine(DateTime.Now, from, text));
        while (Chat.Count > 100)
            Chat.RemoveAt(0);
        if (from.Length == 0)
            game.Log(text);
    }

    private readonly Dictionary<string, (DVec3 Position, double Yaw, string? Seat, DateTime At)> _room = [];
    private DateTime _roomSent;

    /// <summary>Notre position dans la salle de contrôle, 5 fois par seconde (les autres nous y voient).</summary>
    public void SendRoom(DVec3 position, double yaw, string? seat)
    {
        if ((DateTime.UtcNow - _roomSent).TotalSeconds < 0.2)
            return;
        _roomSent = DateTime.UtcNow;
        Broadcast(new JsonObject { ["type"] = "room", ["from"] = PlayerName, ["pos"] = VesselSnapshot.Vec(position), ["yaw"] = yaw, ["seat"] = seat });
    }

    /// <summary>Joueurs présents dans la salle de contrôle (vus depuis moins de 2 s).</summary>
    public IReadOnlyList<RoomWalker> RoomWalkers(Game game) =>
        [.. _room.Where(kv => (DateTime.UtcNow - kv.Value.At).TotalSeconds < 2.0)
            .Select(kv => new RoomWalker(kv.Key, kv.Value.Position, kv.Value.Yaw, kv.Value.Seat))];

    /// <summary>Ligne d'une boucle radio (FLIGHT, AIR-SOL), pour tous les joueurs.</summary>
    public void SendLoop(LoopLine line) =>
        Broadcast(new JsonObject { ["type"] = "loop", ["channel"] = line.Channel, ["from"] = line.From, ["text"] = line.Text });

    /// <summary>Procédure lancée par le sol sur le vaisseau d'un autre joueur ; progression renvoyée.</summary>
    public void SendChecklist(Vessel v, string id) =>
        Broadcast(new JsonObject { ["type"] = "checklist", ["to"] = v.Owner, ["vessel"] = v.Id, ["id"] = id, ["from"] = PlayerName });

    public void SendChecklistProgress(string to, string vessel, string title, int step, int total) =>
        Broadcast(new JsonObject { ["type"] = "checkprog", ["to"] = to, ["vessel"] = vessel, ["title"] = title, ["step"] = step, ["total"] = total });

    /// <summary>Répétiteur DSKY : état de l'afficheur et des voyants d'alarme de notre ordinateur Apollo.</summary>
    public void SendDsky(string vessel, string text, bool progAlarm, bool restart, bool gimbalLock) =>
        Broadcast(new JsonObject { ["type"] = "dsky", ["vessel"] = vessel, ["text"] = text, ["prog"] = progAlarm, ["restart"] = restart, ["gimbal"] = gimbalLock });

    /// <summary>Accusé de réception d'un PAD, renvoyé au centre qui l'a transmis.</summary>
    public void SendAck(Uplink pad, string crew) =>
        Broadcast(new JsonObject { ["type"] = "padack", ["to"] = pad.From, ["vessel"] = pad.VesselName, ["from"] = crew });

    /// <summary>Liaison montante du centre de mission vers le vaisseau d'un autre joueur (relayée par l'hôte).</summary>
    public void SendUplink(Game game, Vessel v, Uplink up)
    {
        var nodes = new JsonArray();
        foreach (var (ut, dv) in up.Nodes)
            nodes.Add(new JsonArray(ut, dv.X, dv.Y, dv.Z));
        Broadcast(new JsonObject
        {
            ["type"] = "uplink", ["to"] = v.Owner, ["vessel"] = v.Id, ["name"] = v.Name, ["from"] = PlayerName,
            ["ut"] = up.SentUt, ["nodes"] = nodes, ["note"] = up.Note, ["execute"] = up.Execute, ["agc"] = up.LoadAgc,
        });
    }

    public void SendChat(Game game, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        AddChat(game, PlayerName, text.Trim());
        Broadcast(new JsonObject { ["type"] = "chat", ["from"] = PlayerName, ["text"] = text.Trim() });
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            _listener?.Stop();
            _relayControl?.Close();
        }
        catch (Exception)
        {
        }
        _server?.Close();
        foreach (var p in Peers())
            p.Close();
    }
}
