using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Station au sol du réseau (antenne géante, relais de tout le monde).</summary>
public sealed record GroundStation(string Name, string BodyId, double LatDeg, double LonDeg, double Power)
{
    public DVec3 BodyDirection()
    {
        var lat = LatDeg * Math.PI / 180.0;
        var lon = LonDeg * Math.PI / 180.0;
        return new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
    }
}

/// <summary>Liaison du vaisseau avec le sol : force du signal (0..1), chemin, segments à dessiner.</summary>
public sealed record Connection(bool Connected, double Strength, IReadOnlyList<string> Path, IReadOnlyList<(DVec3 A, DVec3 B, double Strength)> Segments)
{
    public static readonly Connection None = new(false, 0.0, [], []);
}

/// <summary>
/// Réseau de communication (comme CommNet de KSP). Deux antennes de puissances P₁
/// et P₂ (m) se joignent jusqu'à √(P₁·P₂), si aucun corps ne s'interpose ; la force
/// du lien décroît avec la distance (x = 1 − d/portée, force = (3 − 2x)x²). Le signal
/// part des stations au sol (réseau de l'espace lointain) et ne passe que par les
/// antennes relais. Une sonde sans équipage n'obéit que si elle est reliée.
/// </summary>
public sealed class CommNetwork
{
    /// <summary>Antenne intégrée de tout module de commande (≈ 35 000 km d'une station).</summary>
    public const double InternalPower = 5e3;

    public static readonly GroundStation[] Stations =
    [
        new("Goldstone", "earth", 35.4267, -116.89, 2.5e11),
        new("Madrid", "earth", 40.4314, -4.2481, 2.5e11),
        new("Canberra", "earth", -35.4014, 148.9817, 2.5e11),
        new("Kourou", "earth", 5.2514, -52.8047, 1e11),
        new("Merritt Island (MILA)", "earth", 28.508, -80.693, 1e11),
    ];

    private sealed class Node
    {
        public required string Name;
        public required DVec3 Position;
        public required double Power;       // puissance pour ses propres liaisons
        public required double RelayPower;  // > 0 : fait passer le signal des autres
        public Vessel? Vessel;
        public string? BodyId;              // station au sol : son corps
        public double Strength;             // meilleure force depuis le sol
        public Node? From;
    }

    private readonly Dictionary<Vessel, Connection> _connections = [];
    private double _since = double.PositiveInfinity;

    /// <summary>Toutes les liaisons actives (pour la carte) : extrémités (repère racine) et force.</summary>
    public List<(DVec3 A, DVec3 B, double Strength)> Links { get; } = [];

    /// <summary>Positions des stations au sol (repère racine), pour la carte.</summary>
    public List<(string Name, DVec3 Position)> StationPositions { get; } = [];

    public Connection ConnectionOf(Vessel v) => _connections.GetValueOrDefault(v) ?? Connection.None;

    public static double Power(Vessel v, bool relayOnly)
    {
        var best = 0.0;
        foreach (var p in v.Parts)
        {
            if (p.Module<AntennaModule>() is { On: true } a && (!relayOnly || a.Relay))
                best = Math.Max(best, a.Power);
            else if (!relayOnly && p.Module<CommandModule>() is not null)
                best = Math.Max(best, InternalPower);
        }
        return best;
    }

    public static double LinkStrength(double distance, double range)
    {
        if (range <= 0.0 || distance >= range)
            return 0.0;
        var x = 1.0 - distance / range;
        return (3.0 - 2.0 * x) * x * x;
    }

    /// <summary>Recalcule le réseau (au plus deux fois par seconde de jeu réel, sauf <paramref name="force"/>).</summary>
    public void Update(Game game, double dt, bool force = false)
    {
        _since += dt;
        if (!force && _since < 0.5)
            return;
        _since = 0.0;

        var system = game.System;
        var ut = system.Ut;
        var nodes = new List<Node>();
        StationPositions.Clear();
        foreach (var s in Stations)
        {
            if (system.GetBody(s.BodyId) is not { } body)
                continue;
            var frame = BodyFrame.At(body, ut);
            var height = game.GroundFor(body)?.Field.Height(s.BodyDirection()) ?? 0.0;
            var pos = system.AbsolutePosition(body, ut) + frame.ToInertial(s.BodyDirection() * (body.Radius + Math.Max(height, 0.0) + 30.0));
            nodes.Add(new Node { Name = s.Name, Position = pos, Power = s.Power, RelayPower = s.Power, Strength = 1.0, BodyId = s.BodyId });
            StationPositions.Add((s.Name, pos));
        }
        var groundCount = nodes.Count;

        // Les relais des autres joueurs servent à tout le monde (réseau partagé en coop).
        foreach (var v in new[] { game.Vessel }.Concat(game.Others).Concat(game.Remote))
        {
            if (v.IsDebris || v.Crashed || !Electric.Powered(v) || v.RadioBlackout)
                continue; // sans courant, l'antenne se tait ; dans le plasma de rentrée, elle n'émet plus
            var power = Power(v, relayOnly: false);
            if (power <= 0.0)
                continue;
            nodes.Add(new Node
            {
                Name = Game.ColonyName(v) ?? v.Name,
                Position = system.AbsolutePosition(v.RefBody, ut) + v.Position,
                Power = power,
                RelayPower = Power(v, relayOnly: true),
                Vessel = v,
            });
        }

        // Dijkstra sur la force (produit des liens) : stations, puis relais.
        var open = new List<Node>(nodes.Take(groundCount));
        var done = new HashSet<Node>();
        while (open.Count > 0)
        {
            var u = open.MaxBy(n => n.Strength)!;
            open.Remove(u);
            if (!done.Add(u) || u.RelayPower <= 0.0)
                continue;
            foreach (var w in nodes)
            {
                if (done.Contains(w) || w.RelayPower <= 0.0 || w.Vessel is null)
                    continue;
                var s = u.Strength * Edge(system, ut, u, u.RelayPower, w, w.RelayPower);
                if (s > w.Strength)
                {
                    w.Strength = s;
                    w.From = u;
                    open.Add(w);
                }
            }
        }

        _relays = nodes.Where(n => n.RelayPower > 0.0 && n.Strength > 0.0).ToList();

        // Chaque vaisseau : meilleur relais (ou station) à portée de sa propre antenne.
        _connections.Clear();
        Links.Clear();
        foreach (var v in nodes.Where(n => n.Vessel is not null))
        {
            Node? via = null;
            var best = 0.0;
            foreach (var u in nodes)
            {
                if (u == v || u.RelayPower <= 0.0 || u.Strength <= 0.0 || (u.Vessel is not null && u.From is null && u.Strength <= 0.0))
                    continue;
                var s = u.Strength * Edge(system, ut, u, u.RelayPower, v, v.Power);
                if (s > best)
                    (best, via) = (s, u);
            }
            if (via is null)
            {
                _connections[v.Vessel!] = Connection.None;
                continue;
            }

            var path = new List<string>();
            var segments = new List<(DVec3, DVec3, double)> { (v.Position, via.Position, best) };
            for (var n = via; n is not null; n = n.From)
            {
                path.Add(n.Name);
                if (n.From is { } prev)
                    segments.Add((n.Position, prev.Position, n.Strength));
            }
            _connections[v.Vessel!] = new Connection(true, best, path, segments);
            Links.AddRange(segments);
        }
    }

    private static double Edge(SolarSystem system, double ut, Node a, double pa, Node b, double pb) =>
        Edge(system, ut, a.Position, pa, b.Position, pb);

    private static double Edge(SolarSystem system, double ut, DVec3 a, double pa, DVec3 b, double pb)
    {
        var d = (a - b).Length();
        var s = LinkStrength(d, Math.Sqrt(pa * pb));
        return s > 0.0 && LineOfSight(system, ut, a, b) ? s : 0.0;
    }

    // Stations et relais reliés au sol lors du dernier calcul (pour la carte).
    private List<Node> _relays = [];

    /// <summary>
    /// Force du signal qu'aurait une antenne de puissance <paramref name="power"/> au point
    /// <paramref name="position"/> (repère racine), relais figés à leur place actuelle ;
    /// 0 : pas de liaison. <paramref name="self"/> ne se relaie pas lui-même.
    /// </summary>
    public double SignalAt(SolarSystem system, double ut, DVec3 position, double power, Vessel? self)
    {
        var best = 0.0;
        if (power <= 0.0)
            return best;
        foreach (var u in _relays)
            if (u.Vessel != self || self is null)
                best = Math.Max(best, u.Strength * Edge(system, ut, u.Position, u.RelayPower, position, power));
        return best;
    }

    /// <summary>
    /// Portées d'une antenne de puissance <paramref name="power"/> : une sphère (centre, rayon)
    /// par station au sol et par relais relié au réseau.
    /// </summary>
    public List<(DVec3 Center, double Radius, bool Ground)> Ranges(double power, Vessel? self)
    {
        var ranges = new List<(DVec3, double, bool)>();
        if (power <= 0.0)
            return ranges;
        foreach (var u in _relays.Where(n => n.Vessel is null || n.Vessel != self))
            ranges.Add((u.Position, Math.Sqrt(power * u.RelayPower), u.BodyId is not null));
        return ranges;
    }

    /// <summary>Aucun corps entre <paramref name="a"/> et <paramref name="b"/> (repère racine).</summary>
    public static bool LineOfSight(SolarSystem system, double ut, DVec3 a, DVec3 b)
    {
        var ab = b - a;
        var length = ab.Length();
        if (length < 1e-6)
            return true;
        var dir = ab / length;
        foreach (var body in system.Bodies.Values)
        {
            if (body.Radius <= 0.0)
                continue;
            var c = system.AbsolutePosition(body, ut) - a;
            var t = Math.Clamp(c.Dot(dir), 0.0, length);
            // Un peu sous la surface : une station au sol ne se masque pas elle-même.
            if ((c - dir * t).Length() < body.Radius * 0.998)
                return false;
        }
        return true;
    }
}
