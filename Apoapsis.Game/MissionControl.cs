using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Manœuvre transmise par le centre de mission (« PAD ») : nœuds, consigne, exécution automatique.</summary>
public sealed record Uplink(string VesselId, string VesselName, string From, double SentUt,
    IReadOnlyList<(double Ut, DVec3 Dv)> Nodes, string Note, bool Execute, bool LoadAgc = false);

/// <summary>Alarme d'un véhicule, pour un poste de la salle (Warning : rouge, sinon ambre).</summary>
public sealed record Alarm(string VesselId, string VesselName, string Code, string Role, string Text, bool Warning)
{
    public string Key => VesselId + "/" + Code;
}

/// <summary>Ligne d'une boucle radio : canal (« FLIGHT » entre contrôleurs, « AIR-SOL » avec l'équipage).</summary>
public sealed record LoopLine(string Channel, string From, string Text, double Ut);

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

    /// <summary>Point d'historique : heure, altitude (m), vitesse orbitale, apoapse et périapse (m).</summary>
    public readonly record struct HistoryPoint(double Ut, double Altitude, double Speed, double Apoapsis, double Periapsis);

    private readonly Dictionary<string, List<HistoryPoint>> _history = [];

    /// <summary>Historique de télémétrie d'un véhicule (un point toutes les 5 s de jeu tant qu'il est entendu).</summary>
    public IReadOnlyList<HistoryPoint> History(string vesselId) => _history.GetValueOrDefault(vesselId) ?? [];

    private void Record(Telemetry t, string id)
    {
        if (!_history.TryGetValue(id, out var list))
            _history[id] = list = [];
        // En accéléré, l'écart grandit avec le temps de jeu : on garde 720 points au plus.
        var step = list.Count > 0 ? Math.Max(5.0, (t.Ut - list[0].Ut) / 600.0) : 5.0;
        if (list.Count > 0 && t.Ut - list[^1].Ut < step)
            return;
        list.Add(new HistoryPoint(t.Ut, t.AltitudeM, t.Speed, t.Apoapsis, t.Periapsis));
        if (list.Count > 720)
            list.RemoveRange(0, list.Count - 720);
    }

    /// <summary>Accusés de réception des PAD (« Reçu, PAD lu ») : véhicule, équipage, heure.</summary>
    public List<(string Vessel, string From, double Ut)> Acks { get; } = [];

    /// <summary>Le pilote accuse réception du PAD affiché (au centre local, ou par le réseau à l'expéditeur).</summary>
    public void Acknowledge(Game game)
    {
        if (Pad is not { } pad)
            return;
        var me = game.Session?.PlayerName ?? "Équipage";
        if (game.Session is { } session && pad.From != session.PlayerName)
            session.SendAck(pad, me);
        else
            Acks.Add((pad.VesselName, me, game.System.Ut));
        game.Log($"PAD de {pad.From} : reçu, lu");
        PadAcknowledged = true;
    }

    /// <summary>Dernier PAD reçu pour le vaisseau piloté (affiché au pilote jusqu'à fermeture).</summary>
    public Uplink? Pad
    {
        get => _pad;
        set => (_pad, PadAcknowledged) = (value, false);
    }

    private Uplink? _pad;

    /// <summary>Le pilote a accusé réception du PAD affiché.</summary>
    public bool PadAcknowledged { get; private set; }

    // ------------------------------------------------------------------ alarmes

    /// <summary>Alarmes en cours sur tous les véhicules suivis (recalculées chaque frame).</summary>
    public List<Alarm> Alarms { get; } = [];

    private readonly HashSet<string> _acknowledged = [];

    public bool IsAcknowledged(Alarm a) => _acknowledged.Contains(a.Key);

    public void AcknowledgeAlarm(Alarm a) => _acknowledged.Add(a.Key);

    /// <summary>Alarme générale : une alarme au moins n'est pas acquittée.</summary>
    public bool MasterAlarm => Alarms.Any(a => !_acknowledged.Contains(a.Key));

    /// <summary>
    /// Surveillance à la manière des contrôleurs d'Apollo : chaque condition anormale allume le
    /// pupitre du poste qui en a la charge. BOOSTER : ergols bas ; EECOM : batteries, réserves de
    /// vie, surchauffe ; GNC : véhicule qui tourne sur lui-même ; FIDO : périapse dans
    /// l'atmosphère ; RETRO : trajectoire d'impact ; SURGEON : accélération dure pour l'équipage ;
    /// INCO : perte de signal. Une alarme qui disparaît redevient à acquitter si elle revient.
    /// </summary>
    public void Survey(Game game)
    {
        PublishDsky(game);
        Alarms.Clear();
        foreach (var v in Trackable(game))
        {
            void Add(string code, string role, string text, bool warning) =>
                Alarms.Add(new Alarm(v.Id, v.Name, code, role, text, warning));
            var (t, live) = Read(game, v);
            if (!live)
            {
                if (t is not null)
                    Add("LOS", "INCO", "Perte de signal", false);
                continue;
            }
            if (t is null || t.Landed)
                continue;
            if (t.FuelCapacity > 0.0 && t.Fuel / t.FuelCapacity < 0.10)
                Add("FUEL", "BOOSTER", t.Fuel <= 0.0 ? "Ergols épuisés" : $"Ergols bas ({t.Fuel / t.FuelCapacity * 100:0} %)", t.Fuel <= 0.0);
            if (t.Charge < 0.2)
                Add("BATT", "EECOM", $"Batteries faibles ({t.Charge * 100:0} %)", t.Charge < 0.05);
            if (t.MaxTempRatio > 0.85)
                Add("TEMP", "EECOM", $"Surchauffe ({t.MaxTempRatio * 100:0} % de la limite)", t.MaxTempRatio > 0.95);
            if (t.Crew > 0 && LifeSupport.DaysLeft(v) is var days && !double.IsInfinity(days) && days < 1.0)
                Add("LIFE", "EECOM", $"Réserves de vie : {days * 24.0:0} h", days < 0.25);
            if (t.Rates.Length() > 20.0)
                Add("RATES", "GNC", $"Rotation rapide ({t.Rates.Length():0} °/s)", t.Rates.Length() > 60.0);
            var air = v.RefBody.Atmosphere?.Height ?? 0.0;
            if (t.Periapsis < 0.0 && t.AltitudeM > 1000.0)
                Add("IMPACT", "RETRO", "Trajectoire d'impact", true);
            else if (air > 0.0 && t.Periapsis < air && t.AltitudeM > air && t.Apoapsis > air)
                Add("PE", "FIDO", $"Périapse dans l'atmosphère ({t.Periapsis / 1000:0} km)", false);
            // Ordinateur de bord (DSKY relayé) : alarmes de programme (1201, 1202…), redémarrage, blocage de cardan.
            if (Dsky.TryGetValue(v.Id, out var dsky))
            {
                if (dsky.ProgAlarm)
                    Add("PROG", "GUIDO", "PROG ALARM (code : V05N09E)", true);
                if (dsky.Restart)
                    Add("RESTART", "GUIDO", "Redémarrage de l'ordinateur", false);
                if (dsky.GimbalLock)
                    Add("GIMBAL", "GNC", "Blocage de cardan de l'IMU", true);
            }
            if (t.Crew > 0 && v.ProperAcceleration.Length() / 9.80665 > 6.0)
                Add("G", "SURGEON", $"Accélération {v.ProperAcceleration.Length() / 9.80665:0.0} g", v.ProperAcceleration.Length() / 9.80665 > 9.0);
        }
        // Une alarme disparue n'est plus acquittée : si elle revient, elle sonne de nouveau.
        _acknowledged.RemoveWhere(k => Alarms.All(a => a.Key != k));
    }

    /// <summary>Progression des procédures envoyées aux équipages : véhicule → (titre, étape, total).</summary>
    public Dictionary<string, (string Title, int Step, int Total)> CrewProgress { get; } = [];

    /// <summary>Le sol lance une procédure à bord (vaisseau piloté ici, ou celui d'un autre joueur).</summary>
    public string SendChecklist(Game game, Vessel v, string id)
    {
        var from = $"CAPCOM ({game.Session?.PlayerName ?? "sol"})";
        if (v == game.Vessel)
            return game.Checklist.Start(id, from) ? "Procédure affichée à bord" : "Procédure inconnue";
        if (game.Remote.Contains(v) && game.Session is { } s)
        {
            s.SendChecklist(v, id);
            return $"Procédure envoyée à {v.Owner}";
        }
        return "Pas d'équipage à bord pour la suivre";
    }

    // ------------------------------------------------------------------ DSKY au sol

    /// <summary>Répétiteur DSKY par véhicule (comme les écrans de télémétrie de l'AGC à Houston).</summary>
    public Dictionary<string, (string Text, bool ProgAlarm, bool Restart, bool GimbalLock)> Dsky { get; } = [];

    private double _dskySent;

    public static bool IsApollo(Vessel v) => v.Parts.Any(p => p.Id.StartsWith("apollo_", StringComparison.Ordinal));

    /// <summary>État du DSKY de notre vaisseau Apollo : ici, et aux autres joueurs deux fois par seconde.</summary>
    private void PublishDsky(Game game)
    {
        if (game.Apollo?.Computer.Dsky is not { } d || !IsApollo(game.Vessel))
            return;
        Dsky[game.Vessel.Id] = (d.ToString(), d.ProgAlarm, d.Restart, d.GimbalLock);
        if (game.Session is { } s && game.System.Ut - _dskySent > 0.5)
        {
            _dskySent = game.System.Ut;
            s.SendDsky(game.Vessel.Id, d.ToString(), d.ProgAlarm, d.Restart, d.GimbalLock);
        }
    }

    // ------------------------------------------------------------------ boucles radio

    /// <summary>Boucles radio entendues (les plus récentes à la fin).</summary>
    public List<LoopLine> Loops { get; } = [];

    /// <summary>Parle sur une boucle : ici, et chez les autres joueurs par le réseau.</summary>
    public void Say(Game game, string channel, string from, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        var line = new LoopLine(channel, from, text.Trim(), game.System.Ut);
        Hear(line);
        game.Session?.SendLoop(line);
    }

    public void Hear(LoopLine line)
    {
        Loops.Add(line);
        while (Loops.Count > 200)
            Loops.RemoveAt(0);
    }

    /// <summary>Véhicules qu'un centre de mission peut suivre : les nôtres (avec une case de commande) et ceux des autres.</summary>
    /// <summary>
    /// Véhicules suivis par le centre : le vaisseau piloté, sauf le visiteur à pied du centre
    /// spatial (le joueur assis au pupitre), puis les autres vaisseaux habitables et ceux des joueurs.
    /// </summary>
    public static IEnumerable<Vessel> Trackable(Game game) =>
        (game.Vessel.Avatar == Game.Civilian ? [] : new[] { game.Vessel })
            .Concat(game.Others.Where(o => !o.IsDebris && o.Avatar != Game.Civilian && o.Parts.Any(p => p.Module<CommandModule>() is not null)))
            .Concat(game.Remote);

    public Vessel Tracked(Game game) =>
        Trackable(game).FirstOrDefault(v => v.Id == TrackedId) ?? Trackable(game).FirstOrDefault() ?? game.Vessel;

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
        {
            _last[v.Id] = Sample(game, v);
            Record(_last[v.Id], v.Id);
        }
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
    public string Transmit(Game game, Vessel v, string note, bool execute, bool loadAgc = false)
    {
        var plan = PlanFor(game, v);
        var nodes = plan.Nodes.Where(n => n.Ut > game.System.Ut).Select(n => (n.Ut, n.Dv)).ToList();
        var from = game.Session?.PlayerName ?? "Centre";
        var up = new Uplink(v.Id, v.Name, from, game.System.Ut, nodes, note.Trim(), execute, loadAgc);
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
            // Chargement de l'ordinateur Apollo (comme l'uplink P27) : P30 rempli avec le premier nœud.
            if (up.LoadAgc && up.Nodes.Count > 0 && game.Apollo is { } agc)
            {
                var (ut, dv) = up.Nodes[0];
                agc.Queue(P30Keys(agc.ClockCentiseconds, ut - game.System.Ut, dv));
                return "PAD reçu, chargement de P30 dans l'ordinateur";
            }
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
        Survey(game);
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
    /// Frappe de P30 : V37E30E, N33 (heure d'allumage sur l'horloge de l'AGC : heures, minutes,
    /// secondes en centièmes) puis N81 (ΔV en repère local de l'AGC, pieds/s au dixième : X vers
    /// l'avant, Y opposé à la normale de l'orbite, Z vers le bas), PRO à chaque écran, PRO final.
    /// </summary>
    public static string P30Keys(long agcNowCs, double secondsToTig, DVec3 dv)
    {
        var (tig, lv) = P30Registers(agcNowCs, secondsToTig, dv);
        return $"V37E30E__V25E{tig[0]}E{tig[1]}E{tig[2]}E_P__V25E{lv[0]}E{lv[1]}E{lv[2]}E_P__P";
    }

    /// <summary>
    /// Registres à charger dans P30 : N33 (heures, minutes, centisecondes de l'horloge de
    /// l'ordinateur à l'allumage) et N81 (ΔV en dixièmes de pied/s, repère local : X vers
    /// l'avant, Y à l'opposé de la normale, Z vers le bas), chacun « +00000 ».
    /// </summary>
    public static (string[] Tig, string[] Dv) P30Registers(long agcNowCs, double secondsToTig, DVec3 dv)
    {
        var cs = agcNowCs + (long)Math.Round(Math.Max(secondsToTig, 0.0) * 100.0);
        static string F(double v)
        {
            var n = (long)Math.Clamp(Math.Round(Math.Abs(v)), 0, 99999);
            return (v < 0 ? "-" : "+") + n.ToString("00000");
        }
        const double ft = 3.28084;
        return ([F(cs / 360000), F(cs / 6000 % 60), F(cs % 6000)],
            [F(dv.X * ft * 10), F(-dv.Y * ft * 10), F(-dv.Z * ft * 10)]);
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
