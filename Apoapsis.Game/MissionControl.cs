using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Manœuvre transmise par le centre de mission (« PAD ») : nœuds, consigne, exécution automatique.</summary>
public sealed record Uplink(string VesselId, string VesselName, string From, double SentUt,
    IReadOnlyList<(double Ut, DVec3 Dv)> Nodes, string Note, bool Execute);

/// <summary>Télémétrie d'un véhicule à un instant (figée à la perte de signal).</summary>
public sealed record Telemetry(
    double Ut, string Body, double AltitudeM, double Speed, double SurfaceSpeed, double VerticalSpeed,
    double Apoapsis, double Periapsis, double Inclination, double Eccentricity, double Period,
    double TimeToAp, double TimeToPe, double Pitch, double Heading, DVec3 Rates,
    double Throttle, double Thrust, double Mass, double Fuel, double FuelCapacity, double Monoprop,
    double Charge, int Crew, double MaxTempRatio, double Mach, double DynamicPressure,
    bool Sas, SasMode SasMode, bool Rcs, bool Landed, double LinkStrength, string LinkPath);

/// <summary>
/// Centre de mission : suit n'importe quel véhicule (le sien, ses sondes en arrière-plan,
/// ceux des autres joueurs en multijoueur), lit sa télémétrie tant que CommNet le relie au
/// sol (dernières valeurs gardées en perte de signal), prépare des manœuvres sur son orbite
/// et les transmet :
/// <list type="bullet">
/// <item>vaisseau piloté ici : les nœuds remplacent ceux du planificateur et le pilote reçoit
/// le PAD (exécution automatique demandée : lancée tout de suite) ;</item>
/// <item>sonde en arrière-plan : programme de bord, exécuté sur rails à l'heure de chaque
/// nœud (impulsion, ergols consommés selon l'Isp des moteurs actifs) ;</item>
/// <item>vaisseau d'un autre joueur : message « uplink » par le réseau.</item>
/// </list>
/// Une liaison montante demande le signal (sauf vers son propre vaisseau habité : le
/// centre est alors le joueur lui-même, il n'y a rien à transmettre par radio).
/// </summary>
public sealed class MissionControl
{
    /// <summary>Véhicule suivi (identifiant), null : le vaisseau actif.</summary>
    public string? TrackedId { get; set; }

    private readonly Dictionary<string, ManeuverPlanner> _plans = [];
    private readonly Dictionary<string, Telemetry> _last = [];

    /// <summary>Programmes de bord des véhicules non pilotés ici (exécutés sur rails).</summary>
    public Dictionary<string, List<(double Ut, DVec3 Dv)>> Programs { get; } = [];

    /// <summary>Liaisons montantes envoyées (journal du CAPCOM, la plus récente à la fin).</summary>
    public List<(Uplink Uplink, string Result)> Sent { get; } = [];

    /// <summary>Dernier PAD reçu pour le vaisseau piloté (affiché au pilote jusqu'à fermeture).</summary>
    public Uplink? Pad { get; set; }

    /// <summary>Véhicules qu'un centre de mission peut suivre : les nôtres (avec une case de commande) et ceux des autres.</summary>
    public static IEnumerable<Vessel> Trackable(Game game) =>
        new[] { game.Vessel }.Concat(game.Others.Where(o => !o.IsDebris && o.Parts.Any(p => p.Module<CommandModule>() is not null)))
            .Concat(game.Remote);

    public Vessel Tracked(Game game) =>
        Trackable(game).FirstOrDefault(v => v.Id == TrackedId) ?? game.Vessel;

    /// <summary>Plan en préparation pour ce véhicule (le planificateur du vol pour le vaisseau piloté ici).</summary>
    public ManeuverPlanner PlanFor(Game game, Vessel v)
    {
        if (v == game.Vessel)
            return game.Maneuvers;
        if (!_plans.TryGetValue(v.Id, out var plan))
            _plans[v.Id] = plan = new ManeuverPlanner();
        return plan;
    }

    /// <summary>Le sol entend-il ce véhicule (signal CommNet) ?</summary>
    public static bool HasSignal(Game game, Vessel v) => game.Network.ConnectionOf(v).Connected;

    /// <summary>Télémétrie en direct, ou la dernière reçue avant la perte de signal (null : jamais reçue).</summary>
    public (Telemetry? Data, bool Live) Read(Game game, Vessel v)
    {
        // Son propre vaisseau habité : le centre est à bord, tout est lisible.
        var live = HasSignal(game, v) || (v == game.Vessel && v.IsCrewed);
        if (live)
            _last[v.Id] = Sample(game, v);
        return (_last.GetValueOrDefault(v.Id), live);
    }

    public static Telemetry Sample(Game game, Vessel v)
    {
        var o = v.OsculatingOrbit;
        var body = v.RefBody;
        var ut = v.Ut;
        var closed = o.E < 1.0;
        var up = v.Position.Normalized();
        var surface = v.Velocity - Vessel.SurfaceVelocity(body, v.Position);
        var north = DVec3.UnitY - up * up.Y;
        north = north.LengthSquared() > 1e-9 ? north.Normalized() : up.AnyPerpendicular();
        var east = north.Cross(up);
        var nose = v.Nose;
        var tanks = v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().ToList();
        var link = game.Network.ConnectionOf(v);
        var maxTemp = v.Parts.Count == 0 ? 0.0 : v.Parts.Max(p => p.MaxTemp > 0.0 ? p.Temperature / p.MaxTemp : 0.0);
        return new Telemetry(
            ut, body.Name, v.AltitudeM, v.Velocity.Length(), surface.Length(), surface.Dot(up),
            closed ? o.Apoapsis() - body.Radius : double.PositiveInfinity, o.Periapsis() - body.Radius,
            o.Inclination() * 180.0 / Math.PI, o.E, closed ? o.Period() : double.PositiveInfinity,
            closed ? o.NextTimeAtTrue(Math.PI, ut) - ut : double.NaN, o.NextTimeAtTrue(0.0, ut) - ut,
            Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0)) * 180.0 / Math.PI,
            (Math.Atan2(nose.Dot(east), nose.Dot(north)) * 180.0 / Math.PI + 360.0) % 360.0,
            v.AngularVelocity * (180.0 / Math.PI),
            v.Throttle, v.ActiveEngines.Sum(e => e.CurrentThrust), v.Mass,
            tanks.Sum(t => t.Amount), tanks.Sum(t => t.Capacity), v.RemainingMonopropellant,
            Electric.Capacity(v) > 0.0 ? Electric.Stored(v) / Electric.Capacity(v) : 1.0, v.Parts.Sum(p => p.Crew), maxTemp, v.Mach, v.DynamicPressure,
            v.SasOn, v.SasMode, v.RcsOn, v.Landed, link.Strength, string.Join(" > ", link.Path));
    }

    /// <summary>
    /// Transmet les nœuds du plan au véhicule. Retourne le compte rendu (aussi dans <see cref="Sent"/>).
    /// </summary>
    public string Transmit(Game game, Vessel v, string note, bool execute)
    {
        var plan = PlanFor(game, v);
        var nodes = plan.Nodes.Where(n => n.Ut > game.System.Ut).Select(n => (n.Ut, n.Dv)).ToList();
        var from = game.Session?.PlayerName ?? "Centre";
        var up = new Uplink(v.Id, v.Name, from, game.System.Ut, nodes, note.Trim(), execute);
        string result;
        if (nodes.Count == 0 && up.Note.Length == 0)
            result = "Rien à transmettre (aucun noeud à venir, pas de consigne)";
        else if (!HasSignal(game, v) && !(v == game.Vessel && v.IsCrewed))
            result = "Perte de signal : pas de liaison montante";
        else if (game.Remote.Contains(v))
        {
            game.Session?.SendUplink(game, v, up);
            result = $"Transmis à {v.Owner}";
        }
        else
            result = Receive(game, up);
        Sent.Add((up, result));
        while (Sent.Count > 50)
            Sent.RemoveAt(0);
        game.Log($"Centre de mission > {v.Name} : {result}");
        return result;
    }

    /// <summary>Réception d'une liaison montante (locale ou arrivée du réseau) par l'un de nos véhicules.</summary>
    public string Receive(Game game, Uplink up)
    {
        if (game.Vessel.Id == up.VesselId)
        {
            var v = game.Vessel;
            if (up.Nodes.Count > 0)
            {
                game.Maneuvers.Nodes.Clear();
                foreach (var (ut, dv) in up.Nodes)
                    game.Maneuvers.AddAt(ut).Dv = dv;
                game.Maneuvers.SelectFirst();
            }
            Pad = up;
            if (up.Execute && up.Nodes.Count > 0)
            {
                game.Maneuvers.Execute(v);
                return $"PAD reçu, exécution automatique ({up.Nodes.Count} noeud(s))";
            }
            return up.Nodes.Count > 0 ? $"PAD reçu ({up.Nodes.Count} noeud(s))" : "Consigne reçue";
        }
        if (game.Others.FirstOrDefault(o => o.Id == up.VesselId) is { } other)
        {
            if (up.Nodes.Count == 0)
                return "Consigne seule : pas d'équipage pour la lire";
            if (!other.ActiveEngines.Any() && !other.Parts.Any(p => p.Module<EngineModule>() is { Active: true }))
                return "Programme chargé, mais aucun moteur actif à bord";
            Programs[other.Id] = [.. up.Nodes.OrderBy(n => n.Ut)];
            return $"Programme de bord chargé ({up.Nodes.Count} combustion(s))";
        }
        return "Véhicule inconnu";
    }

    /// <summary>
    /// Programmes de bord : à l'heure d'un nœud, la sonde (sur rails) reçoit l'impulsion, dans
    /// la limite de ses ergols (Isp des moteurs actifs). Devenue le vaisseau piloté, son
    /// programme passe au planificateur du vol.
    /// </summary>
    public void Update(Game game)
    {
        if (Programs.Remove(game.Vessel.Id, out var mine) && game.Maneuvers.Nodes.Count == 0)
        {
            foreach (var (ut, dv) in mine.Where(n => n.Ut > game.System.Ut))
                game.Maneuvers.AddAt(ut).Dv = dv;
            game.Maneuvers.SelectFirst();
        }
        foreach (var id in Programs.Keys.ToList())
        {
            var v = game.Others.FirstOrDefault(o => o.Id == id);
            if (v is null)
            {
                Programs.Remove(id);
                continue;
            }
            var list = Programs[id];
            while (list.Count > 0 && list[0].Ut <= v.Ut)
            {
                var (ut, dv) = list[0];
                list.RemoveAt(0);
                game.Log($"{v.Name} : {Burn(v, new ManeuverNode { Ut = ut, Dv = dv })}");
            }
            if (list.Count == 0)
                Programs.Remove(id);
        }
    }

    /// <summary>
    /// Transfert de Hohmann vers une orbite circulaire d'altitude <paramref name="altitude"/> :
    /// premier allumage au prochain périapse (ou dans 2 min sur une orbite presque ronde),
    /// second à l'arrivée, une demi-ellipse plus tard. Les deux nœuds remplacent le plan.
    /// </summary>
    public static bool Hohmann(Vessel v, ManeuverPlanner plan, double altitude)
    {
        var o = v.OsculatingOrbit;
        if (o.E >= 1.0)
            return false;
        var mu = v.RefBody.Mu;
        var t1 = o.E < 0.01 ? v.Ut + 120.0 : o.NextTimeAtTrue(0.0, v.Ut);
        var r1 = o.PositionAt(t1).Length();
        var r2 = v.RefBody.Radius + altitude;
        var a = (r1 + r2) * 0.5;
        var dv1 = Math.Sqrt(mu * (2.0 / r1 - 1.0 / a)) - o.VelocityAt(t1).Length();
        var dv2 = Math.Sqrt(mu / r2) - Math.Sqrt(mu * (2.0 / r2 - 1.0 / a));
        plan.Nodes.Clear();
        plan.AddAt(t1).Dv = new DVec3(dv1, 0.0, 0.0);
        plan.AddAt(t1 + Math.PI * Math.Sqrt(a * a * a / mu)).Dv = new DVec3(dv2, 0.0, 0.0);
        plan.SelectFirst();
        return true;
    }

    /// <summary>Combustion impulsionnelle sur rails (sonde en arrière-plan). Retourne le compte rendu.</summary>
    public static string Burn(Vessel v, ManeuverNode node)
    {
        var engines = v.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().Where(e => e.Active).ToList();
        if (engines.Count == 0)
            return "combustion annulée (aucun moteur actif)";
        var isp = engines.Average(e => e.IspVac);
        var tanks = v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().Where(t => !t.Locked && t.Amount > 0.0).ToList();
        var fuel = tanks.Sum(t => t.Amount);
        var wanted = node.Total;
        var need = v.Mass * (1.0 - Math.Exp(-wanted / (isp * StageStats.G0)));
        var used = Math.Min(need, fuel);
        var dv = used >= need ? wanted : -isp * StageStats.G0 * Math.Log(1.0 - used / v.Mass);
        if (dv < 0.01)
            return "combustion annulée (plus d'ergols)";
        foreach (var t in tanks)
            t.Amount -= used * t.Amount / fuel;
        var world = ManeuverPlanner.WorldDv(v.OsculatingOrbit, node);
        v.Velocity += world.Normalized() * dv;
        v.Rebuild();
        return dv >= wanted - 0.01 ? $"combustion de {dv:0.0} m/s effectuée" : $"combustion écourtée : {dv:0.0} sur {wanted:0.0} m/s (ergols épuisés)";
    }
}
