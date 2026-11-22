using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Sauvegarde de partie (JSON) : temps, site, vaisseau actif, autres vaisseaux et
/// débris (instantanés complets), cible, nœuds de manœuvre et retouches du sol
/// (pas de tir, creusements) par corps. F5 / F9 : sauvegarde et chargement rapides.
/// </summary>
public sealed partial class Game
{
    /// <summary>Dossier des sauvegardes ($XDG_DATA_HOME/apoapsis/saves).</summary>
    public static string SaveDir
    {
        get
        {
            return Path.Combine(DataPaths.UserData, "apoapsis", "saves");
        }
    }

    public static string QuickSavePath => Path.Combine(SaveDir, "rapide.json");

    /// <summary>Sauvegardes rapides gardées : rapide.json, puis rapide-1.json, rapide-2.json (les plus anciennes).</summary>
    public const int QuickSaveDepth = 3;

    /// <summary>Sauvegarde rapide (F5) : les précédentes glissent d'un cran au lieu d'être écrasées.</summary>
    public void QuickSave() => QuickSave(SaveDir);

    /// <summary>Sauvegarde rapide dans <paramref name="dir"/> (rapide.json, rapide-1.json…).</summary>
    public void QuickSave(string dir)
    {
        try
        {
            for (var i = QuickSaveDepth - 1; i >= 1; i--)
            {
                var from = Path.Combine(dir, i == 1 ? "rapide.json" : $"rapide-{i - 1}.json");
                if (File.Exists(from))
                    File.Move(from, Path.Combine(dir, $"rapide-{i}.json"), overwrite: true);
            }
        }
        catch (IOException ex)
        {
            Log($"Rotation des sauvegardes rapides impossible : {ex.Message}");
        }
        Save(Path.Combine(dir, "rapide.json"));
    }

    // ---- Sauvegarde automatique -------------------------------------------------

    /// <summary>Sauvegarde automatique la plus récente (auto.json, à côté des rapides).</summary>
    public static string AutoSavePath => Path.Combine(SaveDir, "auto.json");

    /// <summary>Générations gardées : auto.json, puis auto-1.json, auto-2.json.</summary>
    public const int AutoSaveDepth = 3;

    /// <summary>Intervalle entre deux sauvegardes automatiques, en secondes de jeu réel.</summary>
    public const double AutoSaveInterval = 300.0;

    /// <summary>Horodatage (Stopwatch) de la dernière sauvegarde automatique : le rythme est
    /// celui du joueur, pas du temps simulé — ni un test ni un warp ne doit écrire sur le disque.</summary>
    private long _lastAutoSave = -1;

    /// <summary>Vrai quand la partie en cours mérite d'être gardée : en vol, hors invité multijoueur.</summary>
    public bool CanAutoSave =>
        View is ViewMode.Flight or ViewMode.Map
        && !Paused
        && Session is not { IsHost: false }
        && Vessel.Parts.Count > 0;

    /// <summary>Sauvegarde automatique : les générations précédentes glissent d'un cran.</summary>
    public void AutoSave() => AutoSave(SaveDir);

    /// <summary>Sauvegardes automatiques faites avant une action risquée (essais).</summary>
    public int RiskSaves { get; private set; }

    /// <summary>
    /// Sauvegarde automatique avant une action risquée (lancement, sortie à pied, trajet en cabine) :
    /// la partie en cours est gardée telle qu'avant l'action ; l'horloge des cinq minutes repart.
    /// </summary>
    public void SaveBeforeRisk(string what)
    {
        if (Replay is not null || Session is { IsHost: false } || Vessel.Parts.Count == 0 || Vessel.Crashed)
            return;
        RiskSaves++;
        _lastAutoSave = global::System.Diagnostics.Stopwatch.GetTimestamp();
        if (Environment.GetEnvironmentVariable("APOAPSIS_AUTOSAVE") == "0")
            return;
        AutoSave();
        Log($"Sauvegarde automatique avant {what}");
    }

    public void AutoSave(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            for (var i = AutoSaveDepth - 1; i >= 1; i--)
            {
                var from = Path.Combine(dir, i == 1 ? "auto.json" : $"auto-{i - 1}.json");
                if (File.Exists(from))
                    File.Move(from, Path.Combine(dir, $"auto-{i}.json"), overwrite: true);
                if (File.Exists(ThumbnailPath(from)))
                    File.Move(ThumbnailPath(from), ThumbnailPath(Path.Combine(dir, $"auto-{i}.json")), overwrite: true);
            }
        }
        catch (IOException ex)
        {
            Log($"Rotation des sauvegardes automatiques impossible : {ex.Message}");
        }
        Save(Path.Combine(dir, "auto.json"));
    }

    /// <summary>Emplacement d'une sauvegarde nommée (caractères sûrs seulement).</summary>
    public static string SlotPath(string name)
    {
        var safe = string.Concat(name.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_'));
        return Path.Combine(SaveDir, (safe.Length == 0 ? "partie" : safe) + ".json");
    }

    /// <summary>Sauvegardes du joueur (sans celles du multijoueur), les plus récentes d'abord.</summary>
    public static List<(string Name, string Path, DateTime Written)> Slots()
    {
        if (!Directory.Exists(SaveDir))
            return [];
        return [.. Directory.GetFiles(SaveDir, "*.json")
            .Where(f => Path.GetFileName(f) is var n && !n.StartsWith("invite-") && n != "serveur.json")
            .Select(f => (Path.GetFileNameWithoutExtension(f), f, File.GetLastWriteTime(f)))
            .OrderByDescending(s => s.Item3)];
    }

    /// <summary>Résumé d'une sauvegarde pour le menu : vaisseau piloté, astre, date du jeu, mode, nombre de vaisseaux et de trains.</summary>
    public sealed record SaveSummary(string Vessel, string Body, DateTime GameDate, bool Career, int Vessels, int Trains);

    private static readonly Dictionary<string, (DateTime Written, SaveSummary? Summary)> Summaries = [];

    /// <summary>Résumé lu dans le fichier (gardé tant qu'il n'a pas changé) ; null s'il est illisible.</summary>
    public static SaveSummary? Summary(string path)
    {
        var written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        lock (Summaries)
            if (Summaries.TryGetValue(path, out var cached) && cached.Written == written)
                return cached.Summary;
        SaveSummary? summary = null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject o)
            {
                var ut = (double?)o["ut"] ?? 0.0;
                summary = new SaveSummary((string?)o["vessel"]?["name"] ?? "?", (string?)o["vessel"]?["body"] ?? "?",
                    new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddSeconds(Math.Clamp(ut, -3e9, 3e9)),
                    (bool?)o["missions"]?["career"] ?? false, (o["others"] as JsonArray)?.Count ?? 0, (o["trains"] as JsonArray)?.Count ?? 0);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
        }
        lock (Summaries)
            Summaries[path] = (written, summary);
        return summary;
    }

    /// <summary>État gardé juste après le dernier lancement (retour au lancement ou à l'atelier).</summary>
    public JsonObject? LaunchState { get; private set; }

    /// <summary>Retour au moment du lancement (pas en multijoueur : le monde est partagé).</summary>
    public bool RevertToLaunch()
    {
        if (LaunchState is null || Session is not null || !LoadState((JsonObject)LaunchState.DeepClone()))
            return false;
        Recorder.Start(this);
        Log("Retour au lancement");
        return true;
    }

    /// <summary>Retour à l'atelier avant le lancement : état du lancement, plan remboursé en carrière.</summary>
    public bool RevertToEditor()
    {
        if (LaunchState is null || Session is not null || Craft is not { } craft || !LoadState((JsonObject)LaunchState.DeepClone()))
            return false;
        if (Career)
            Missions.Funds += CostOf(craft);
        Craft = craft;
        View = ViewMode.Vab;
        Log("Retour à l'atelier");
        return true;
    }

    public JsonObject SaveState()
    {
        var bodies = new JsonObject();
        foreach (var (body, ground) in _grounds)
        {
            if (ground is null)
                continue;
            var edits = new JsonArray();
            foreach (var (pad, center, radius) in ground.Field.Edits())
                edits.Add(new JsonObject { ["pad"] = pad, ["center"] = VesselSnapshot.Vec(center), ["radius"] = radius });
            if (edits.Count > 0)
                bodies[body.Id] = edits;
        }

        var all = Others.Concat(Debris).ToList();
        return new JsonObject
        {
            ["version"] = SaveVersion,
            ["ut"] = System.Ut,
            ["site"] = Site?.Id,
            ["mission_start"] = MissionStart,
            ["vessel"] = VesselSnapshot.ToJson(Vessel),
            ["others"] = new JsonArray([.. Others.Select(o => (JsonNode)VesselSnapshot.ToJson(o))]),
            ["debris"] = new JsonArray([.. Debris.Select(d => (JsonNode)VesselSnapshot.ToJson(d))]),
            // Multijoueur (hôte) : vaisseaux des autres joueurs, rendus à chacun quand il revient.
            ["remote"] = new JsonArray([.. Remote.Select(r => (JsonNode)VesselSnapshot.ToJson(r))]),
            ["links"] = new JsonArray([.. Links.Select(l => (JsonNode)LinkJson(l))]),
            ["carried"] = new JsonArray([.. Carried.Select(kv => (JsonNode)new JsonObject
            {
                ["load"] = kv.Key, ["crane"] = kv.Value.Crane, ["part"] = kv.Value.Part,
                ["rel"] = new JsonArray(kv.Value.Relative.W, kv.Value.Relative.X, kv.Value.Relative.Y, kv.Value.Relative.Z),
            })]),
            ["tracks"] = new JsonArray([.. Tracks.Select(t => (JsonNode)TrackJson(t))]),
            ["trains"] = new JsonArray([.. Trains.Select(kv => (JsonNode)new JsonObject
            {
                ["vessel"] = kv.Key, ["track"] = kv.Value.Track, ["s"] = kv.Value.S, ["speed"] = kv.Value.Speed,
                ["facing"] = kv.Value.Facing, ["auto"] = kv.Value.Auto, ["next"] = kv.Value.NextStop, ["dwell"] = kv.Value.Dwell,
                ["stops"] = new JsonArray([.. kv.Value.Stops.Select(x => (JsonNode)x)]),
                ["route"] = new JsonArray([.. kv.Value.Route.Select(x => (JsonNode)x)]),
                ["wait_full"] = kv.Value.WaitFull, ["interval"] = kv.Value.Interval,
                ["planned"] = new JsonArray([.. kv.Value.Planned.Select(x => (JsonNode)x)]), ["delay"] = kv.Value.LastDelay,
                ["connections"] = kv.Value.WaitConnections,
                ["trips"] = kv.Value.Trips, ["moved"] = kv.Value.Moved,
                ["riders"] = kv.Value.Riders, ["odometer"] = kv.Value.Odometer, ["hours"] = kv.Value.Hours, ["value"] = kv.Value.Value,
                ["auto_service"] = kv.Value.AutoService, ["service"] = kv.Value.Service,
                ["quais"] = new JsonObject([.. kv.Value.Platform.Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value))]),
                ["passengers"] = new JsonObject([.. kv.Value.Passengers.Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value))]),
                ["last_departure"] = double.IsFinite(kv.Value.LastDeparture) ? kv.Value.LastDeparture : null,
                ["arrived"] = kv.Value.Arrived, ["arrived_at"] = kv.Value.ArrivedAt,
                ["rules"] = new JsonObject([.. kv.Value.Rules.Select(r => KeyValuePair.Create(r.Key, (JsonNode?)new JsonObject
                {
                    ["unload"] = new JsonArray([.. r.Value.Unload.Select(x => (JsonNode)x)]),
                    ["load"] = new JsonArray([.. r.Value.Load.Select(x => (JsonNode)x)]),
                }))]),
            })]),
            ["junctions"] = new JsonArray([.. Junctions.Select(j => (JsonNode)new JsonObject
            {
                ["id"] = j.Id, ["body"] = j.Body, ["pos"] = VesselSnapshot.Vec(j.Position), ["name"] = j.Name,
                ["set"] = SwitchSet.TryGetValue(j.Id, out var set) ? set : null,
            })]),
            // Statistiques : relevés horaires par colonie (heure, puis stocks dans l'ordre de Resources.All).
            ["market"] = new JsonObject([.. MarketSold.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))]),
            ["supply_contracts"] = new JsonArray([.. SupplyContracts.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["colony"] = c.Colony, ["resource"] = c.Resource, ["amount"] = c.Amount, ["reward"] = c.Reward,
                ["deadline"] = c.Deadline, ["accepted"] = c.Accepted, ["delivered"] = c.Delivered, ["outcome"] = c.Outcome,
            })]),
            ["colony_life"] = new JsonObject([.. Life.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject
            {
                ["morale"] = kv.Value.Morale, ["last_arrival"] = double.IsFinite(kv.Value.LastArrival) ? kv.Value.LastArrival : null,
            }))]),
            ["research"] = new JsonArray([.. Research.Select(x => (JsonNode)x)]),
            ["stats"] = new JsonObject([.. Stats.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonArray([.. kv.Value.Select(x =>
                (JsonNode)new JsonArray([x.Ut, .. Resources.All.Select(r => (JsonNode)Math.Round(x.Stocks.GetValueOrDefault(r), 1))]))])))]),
            ["rover_jobs"] = new JsonArray([.. RoverJobs.Select(kv => (JsonNode)new JsonObject
            {
                ["rover"] = kv.Key, ["site"] = VesselSnapshot.Vec(kv.Value.Site), ["home"] = kv.Value.Home,
                ["phase"] = (int)kv.Value.Phase, ["since"] = kv.Value.Since, ["loads"] = kv.Value.Loads,
            })]),
            ["surface_target"] = SurfaceTarget is { } aim
                ? new JsonObject { ["body"] = aim.Body, ["lat"] = aim.Lat, ["lon"] = aim.Lon, ["label"] = aim.Label }
                : null,
            ["surveys"] = new JsonObject([.. Surveys.Where(kv => kv.Value.Count > 0)
                .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value.Encode()))]),
            ["missions"] = new JsonObject
            {
                ["done"] = new JsonArray([.. Missions.Done.Select(d => (JsonNode)d)]),
                ["funds"] = Missions.Funds,
                ["career"] = Career,
                ["free_colonies"] = FreeColonies,
                ["panel_dust"] = new JsonObject([.. PanelDust.Where(kv => kv.Value > 0.0).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)Math.Round(kv.Value, 4)))]),
                ["crates"] = new JsonObject([.. Crates.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonArray(kv.Value.Resource, kv.Value.Amount)))]),
                // Caisse suspendue à une grue : sauvée comme posée (là où elle a été prise).
                ["ground_crates"] = new JsonArray([.. GroundCrates.Concat(HookedCrates.Values).Select(g => (JsonNode)new JsonObject
                {
                    ["id"] = g.Id, ["body"] = g.Body, ["at"] = VesselSnapshot.Vec(g.At), ["resource"] = g.Resource, ["amount"] = g.Amount,
                })]),
                ["worksites"] = new JsonObject([.. Worksites.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonArray(kv.Value.Start, kv.Value.Duration)))]),
                ["cheats"] = new JsonArray([.. new[] { ("ressources", CheatResources), ("pannes", CheatNoBreakdowns), ("evenements", CheatNoEvents), ("accelere", CheatWarp) }
                    .Where(c => c.Item2).Select(c => (JsonNode)c.Item1)]),
                ["difficulty"] = (int)Difficulty,
                ["debt"] = Debt,
                ["goal"] = double.IsNaN(GoalReached) ? null : GoalReached,
                ["visits"] = new JsonArray([.. Missions.CrewedVisits.Select(d => (JsonNode)d)]),
                ["flags"] = new JsonArray([.. Missions.Flags.Select(d => (JsonNode)d)]),
                ["samples"] = new JsonArray([.. Missions.Samples.Select(d => (JsonNode)d)]),
                ["science"] = Missions.Science,
                ["science_done"] = new JsonArray([.. Missions.ScienceDone.Select(d => (JsonNode)d)]),
            },
            ["target"] = Target is null ? -1 : all.IndexOf(Target),
            ["nodes"] = new JsonArray([.. Maneuvers.Nodes.Select(n => (JsonNode)new JsonObject { ["ut"] = n.Ut, ["dv"] = VesselSnapshot.Vec(n.Dv) })]),
            ["terrain"] = bodies,
            // Poste du vaisseau actif : interrupteurs locaux basculés (repris au chargement).
            ["gemini_obc"] = GeminiObc.Aboard(Vessel) ? Obc.ToJson() : null,
            ["cockpit"] = CockpitIfBuilt is { } cockpit
                ? new JsonObject
                {
                    ["part"] = cockpit.Part.Id,
                    ["switches"] = new JsonArray([.. cockpit.PressedSwitches.Select(i => (JsonNode)i)]),
                }
                : null,
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, SaveState().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Log($"Partie sauvegardée ({Path.GetFileName(path)})");
        Saved?.Invoke(path);
    }

    /// <summary>Après chaque sauvegarde écrite (son chemin) : l'interface en prend la vignette.</summary>
    public event Action<string>? Saved;

    /// <summary>Vignette d'une sauvegarde (image de la partie au moment de sauvegarder) : même nom, en PNG.</summary>
    public static string ThumbnailPath(string save) => Path.ChangeExtension(save, ".png");

    /// <summary>Recharge une partie ; false (et l'état courant intact) si le fichier est illisible.</summary>
    public bool Load(string path)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o)
                return false;
            if (!LoadState(o))
                return false;
            Recorder.Start(this);
            Log($"Partie chargée ({Path.GetFileNameWithoutExtension(path)})");
            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log($"Chargement impossible : {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Version du format de sauvegarde. À incrémenter dès qu'un champ change de sens ou
    /// disparaît ; les sauvegardes plus anciennes restent lisibles (les champs ajoutés ont
    /// une valeur par défaut), les plus récentes sont refusées en le disant.
    /// </summary>
    public const int SaveVersion = 1;

    /// <summary>Remet la partie dans un état sauvegardé (fichier, ou état gardé au lancement).</summary>
    public bool LoadState(JsonObject o)
    {
        // Version AVANT toute modification d'état : une sauvegarde d'un jeu plus récent
        // ne doit pas laisser la partie à moitié chargée.
        var version = o["version"]?.GetValueKind() == global::System.Text.Json.JsonValueKind.Number
            ? (int)o["version"]!
            : 1;
        if (version > SaveVersion)
        {
            Log($"Sauvegarde en version {version} : ce jeu lit jusqu'à la version {SaveVersion}. Mise à jour nécessaire.");
            return false;
        }
        if (version < SaveVersion)
            Log($"Sauvegarde en version {version} : reprise avec la version {SaveVersion}.");
        Replay = null; // une partie chargée arrête la lecture d'un vol
        _lastAutoSave = global::System.Diagnostics.Stopwatch.GetTimestamp(); // pas de sauvegarde juste après un chargement
        try
        {
            if (o["vessel"] is not JsonObject activeJson
                || VesselSnapshot.FromJson(activeJson, Catalog, System) is not { } active)
                return false;

            var others = (o["others"]?.AsArray() ?? []).OfType<JsonObject>()
                .Select(j => VesselSnapshot.FromJson(j, Catalog, System)).OfType<Vessel>().ToList();
            var debris = (o["debris"]?.AsArray() ?? []).OfType<JsonObject>()
                .Select(j => VesselSnapshot.FromJson(j, Catalog, System)).OfType<Vessel>().ToList();
            var remote = (o["remote"]?.AsArray() ?? []).OfType<JsonObject>()
                .Select(j => VesselSnapshot.FromJson(j, Catalog, System)).OfType<Vessel>().Where(r => r.Owner is not null).ToList();

            // Le sol : champs neufs, retouches rejouées ; le terrain affiché sera recréé.
            Terrain?.Release(_scene);
            Terrain = null;
            _grounds.Clear();
            if (o["terrain"] is JsonObject terrain)
            {
                foreach (var (id, node) in terrain)
                {
                    if (System.GetBody(id) is not { } body || GroundFor(body) is not { } ground || node is not JsonArray edits)
                        continue;
                    ground.Field.Apply(edits.OfType<JsonObject>().Select(e =>
                        ((bool?)e["pad"] ?? false, VesselSnapshot.ReadVec(e["center"]), (double?)e["radius"] ?? 0.0)));
                }
            }

            System.Ut = (double?)o["ut"] ?? System.Ut;
            System.WarpIndex = 0;
            WarpTarget = null;
            Site = (string?)o["site"] is { } siteId ? LaunchSite.Find(siteId) : null;
            MissionStart = (double?)o["mission_start"] ?? -1.0;
            Surveys.Clear();
            foreach (var (id, node) in o["surveys"]?.AsObject() ?? [])
                if (System.GetBody(id) is { } body && (string?)node is { } bits)
                    Surveys[id] = ResourceSurvey.Decode(bits, body, GroundFor(body)?.Field);
            Links.Clear();
            foreach (var node in o["links"]?.AsArray() ?? [])
                if (LinkFromJson(node) is { } link)
                    Links.Add(link);
            Carried.Clear();
            foreach (var c in (o["carried"]?.AsArray() ?? []).OfType<JsonObject>())
                if ((string?)c["load"] is { } load && (string?)c["crane"] is { } crane && c["rel"] is JsonArray q && q.Count == 4)
                    Carried[load] = (crane, (int?)c["part"] ?? 0,
                        new DQuat((double?)q[0] ?? 1.0, (double?)q[1] ?? 0.0, (double?)q[2] ?? 0.0, (double?)q[3] ?? 0.0));
            Tracks.Clear();
            foreach (var node in o["tracks"]?.AsArray() ?? [])
                if (TrackFromJson(node) is { } track)
                    Tracks.Add(track);
            Trains.Clear();
            foreach (var t in (o["trains"]?.AsArray() ?? []).OfType<JsonObject>())
                if ((string?)t["vessel"] is { } trainId)
                    Trains[trainId] = new TrainState
                    {
                        Track = (string?)t["track"] ?? "", S = (double?)t["s"] ?? 0.0, Speed = (double?)t["speed"] ?? 0.0,
                        Facing = (int?)t["facing"] ?? 1, Auto = (bool?)t["auto"] ?? false, NextStop = (int?)t["next"] ?? 0,
                        Dwell = (double?)t["dwell"] ?? 0.0,
                        Stops = [.. (t["stops"]?.AsArray() ?? []).Select(x => (string?)x).OfType<string>()],
                        Route = [.. (t["route"]?.AsArray() ?? []).Select(x => (string?)x).OfType<string>()],
                        WaitFull = (bool?)t["wait_full"] ?? false,
                        Planned = [.. (t["planned"]?.AsArray() ?? []).Select(x => (double?)x ?? 0.0)],
                        LastDelay = (double?)t["delay"] ?? 0.0,
                        WaitConnections = (bool?)t["connections"] ?? true,
                        Passengers = (t["passengers"]?.AsObject() ?? []).ToDictionary(x => x.Key, x => (int?)x.Value ?? 0),
                        Trips = (int?)t["trips"] ?? 0,
                        Moved = (double?)t["moved"] ?? 0.0,
                        Riders = (int?)t["riders"] ?? 0,
                        Odometer = (double?)t["odometer"] ?? 0.0,
                        Hours = (double?)t["hours"] ?? 0.0,
                        Value = (double?)t["value"] ?? 0.0,
                        AutoService = (bool?)t["auto_service"] ?? true,
                        Service = (string?)t["service"],
                        Platform = (t["quais"]?.AsObject() ?? []).ToDictionary(x => x.Key, x => (int?)x.Value ?? 0),
                        Interval = (double?)t["interval"] ?? 0.0,
                        LastDeparture = (double?)t["last_departure"] ?? double.NegativeInfinity,
                        Arrived = (bool?)t["arrived"] ?? false,
                        ArrivedAt = (double?)t["arrived_at"] ?? 0.0,
                        Rules = (t["rules"]?.AsObject() ?? []).Where(r => r.Value is JsonObject).ToDictionary(r => r.Key, r => new StopRule
                        {
                            Unload = [.. (r.Value!["unload"]?.AsArray() ?? []).Select(x => (string?)x).OfType<string>()],
                            Load = [.. (r.Value!["load"]?.AsArray() ?? []).Select(x => (string?)x).OfType<string>()],
                        }),
                    };
            Junctions.Clear();
            SwitchSet.Clear();
            foreach (var j in (o["junctions"]?.AsArray() ?? []).OfType<JsonObject>())
                if ((string?)j["id"] is { } jid && j["pos"] is JsonArray jp && jp.Count >= 3)
                {
                    Junctions.Add(new Junction(jid, (string?)j["body"] ?? "moon",
                        new DVec3((double?)jp[0] ?? 0.0, (double?)jp[1] ?? 0.0, (double?)jp[2] ?? 0.0), (string?)j["name"] ?? "Aiguillage"));
                    if ((string?)j["set"] is { } jset)
                        SwitchSet[jid] = jset;
                }
            MarketSold.Clear();
            foreach (var (r, sold) in o["market"]?.AsObject() ?? [])
                MarketSold[r] = (double?)sold ?? 0.0;
            SupplyContracts.Clear();
            foreach (var c in (o["supply_contracts"]?.AsArray() ?? []).OfType<JsonObject>())
                SupplyContracts.Add(new SupplyContract
                {
                    Id = (string?)c["id"] ?? Guid.NewGuid().ToString("N"), Colony = (string?)c["colony"] ?? "", Resource = (string?)c["resource"] ?? "",
                    Amount = (double?)c["amount"] ?? 0.0, Reward = (double?)c["reward"] ?? 0.0, Deadline = (double?)c["deadline"] ?? 0.0,
                    Accepted = (bool?)c["accepted"] ?? false, Delivered = (double?)c["delivered"] ?? 0.0, Outcome = (string?)c["outcome"] ?? "",
                });
            Life.Clear();
            foreach (var (id, node) in o["colony_life"]?.AsObject() ?? [])
                Life[id] = new ColonyLife
                {
                    Morale = (double?)node?["morale"] ?? -1.0,
                    LastArrival = (double?)node?["last_arrival"] ?? double.NegativeInfinity,
                };
            Research.Clear();
            foreach (var r in (o["research"]?.AsArray() ?? []).Select(x => (string?)x).OfType<string>())
                Research.Add(r);
            Stats.Clear();
            foreach (var (colonyId, samples) in o["stats"]?.AsObject() ?? [])
                Stats[colonyId] = [.. (samples?.AsArray() ?? []).OfType<JsonArray>().Where(x => x.Count >= 1)
                    .Select(x => ((double?)x[0] ?? 0.0, Resources.All.Select((r, i) => (r, (double?)(i + 1 < x.Count ? x[i + 1] : null) ?? 0.0))
                        .ToDictionary(p => p.r, p => p.Item2)))];
            RoverJobs.Clear();
            foreach (var j in (o["rover_jobs"]?.AsArray() ?? []).OfType<JsonObject>())
                if ((string?)j["rover"] is { } rid && j["site"] is JsonArray js && js.Count >= 3)
                    RoverJobs[rid] = new RoverJob
                    {
                        Site = new DVec3((double?)js[0] ?? 0.0, (double?)js[1] ?? 0.0, (double?)js[2] ?? 0.0),
                        Home = (string?)j["home"] ?? "", Phase = (RoverPhase)((int?)j["phase"] ?? 0),
                        Since = (double?)j["since"] ?? 0.0, Loads = (int?)j["loads"] ?? 0,
                    };
            SurfaceTarget = o["surface_target"] is JsonObject aim && (string?)aim["body"] is { } aimBody
                ? (aimBody, (double?)aim["lat"] ?? 0.0, (double?)aim["lon"] ?? 0.0, (string?)aim["label"] ?? "cible")
                : null;
            // Anciennes sauvegardes : corps cartographié d'un coup.
            foreach (var id in (o["scanned"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>())
                if (System.GetBody(id) is { } body && !Surveys.ContainsKey(id))
                    SurveyOf(body).MarkAll(body, GroundFor(body)?.Field);
            Missions = new Missions { Funds = (double?)o["missions"]?["funds"] ?? 0.0 };
            Career = (bool?)o["missions"]?["career"] ?? false;
            FreeColonies = (bool?)o["missions"]?["free_colonies"] ?? true;
            var cheats = (o["missions"]?["cheats"]?.AsArray() ?? []).Select(n => (string?)n).ToHashSet();
            (CheatResources, CheatNoBreakdowns, CheatNoEvents, CheatWarp) =
                (cheats.Contains("ressources"), cheats.Contains("pannes"), cheats.Contains("evenements"), cheats.Contains("accelere"));
            Difficulty = (Difficulty)Math.Clamp((int?)o["missions"]?["difficulty"] ?? 1, 0, 2);
            Debt = (double?)o["missions"]?["debt"] ?? 0.0;
            GoalReached = (double?)o["missions"]?["goal"] ?? double.NaN;
            PanelDust.Clear();
            foreach (var (id, d) in o["missions"]?["panel_dust"]?.AsObject() ?? [])
                PanelDust[id] = (double?)d ?? 0.0;
            Crates.Clear();
            foreach (var (id, c) in o["missions"]?["crates"]?.AsObject() ?? [])
                if (c is JsonArray { Count: 2 } pair && (string?)pair[0] is { } res)
                    Crates[id] = new Crate(res, (double?)pair[1] ?? 0.0);
            GroundCrates.Clear();
            foreach (var g in (o["missions"]?["ground_crates"]?.AsArray() ?? []).OfType<JsonObject>())
                if (g["at"] is JsonArray at && at.Count >= 3)
                    GroundCrates.Add(new GroundCrate((string?)g["id"] ?? "", (string?)g["body"] ?? "", new DVec3((double?)at[0] ?? 0.0, (double?)at[1] ?? 0.0, (double?)at[2] ?? 0.0),
                        (string?)g["resource"] ?? Resources.Spares, (double?)g["amount"] ?? 0.0));
            Worksites.Clear();
            foreach (var (id, w) in o["missions"]?["worksites"]?.AsObject() ?? [])
                if (w is JsonArray { Count: 2 } pair)
                    Worksites[id] = ((double?)pair[0] ?? 0.0, (double?)pair[1] ?? 0.0);
            foreach (var d in (o["missions"]?["done"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>())
                Missions.Done.Add(d);
            foreach (var d in (o["missions"]?["visits"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>())
                Missions.CrewedVisits.Add(d);
            foreach (var d in (o["missions"]?["flags"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>())
                Missions.Flags.Add(d);
            foreach (var d in (o["missions"]?["samples"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>())
                Missions.Samples.Add(d);
            Missions.Science = (double?)o["missions"]?["science"] ?? 0.0;
            foreach (var d in (o["missions"]?["science_done"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>())
                Missions.ScienceDone.Add(d);

            Vessel = active;
            Others.Clear();
            Others.AddRange(others);
            Debris.Clear();
            Debris.AddRange(debris);
            Remote.Clear();
            Remote.AddRange(remote);
            foreach (var v in others.Concat(debris).Concat(remote).Append(active))
                v.Ground = GroundFor(v.RefBody);
            foreach (var v in others.Append(active))
                AlignRailCars(v);
            WorldStarted = true;

            var all = Others.Concat(Debris).ToList();
            var target = (int?)o["target"] ?? -1;
            Target = target >= 0 && target < all.Count ? all[target] : null;

            Maneuvers.Nodes.Clear();
            foreach (var n in (o["nodes"]?.AsArray() ?? []).OfType<JsonObject>())
                Maneuvers.Nodes.Add(new ManeuverNode { Ut = (double?)n["ut"] ?? 0.0, Dv = VesselSnapshot.ReadVec(n["dv"]) });
            Transfers.Clear();
            if (o["gemini_obc"] is JsonObject obc)
                Obc.FromJson(obc);
            // Poste : l'état des interrupteurs suit la partie chargée.
            if (o["cockpit"] is JsonObject cockpitState
                && (string?)cockpitState["part"] is { } partId
                && CockpitIfBuilt is { } cockpit && cockpit.Part.Id == partId
                && cockpitState["switches"] is JsonArray switches)
                cockpit.SetPressedSwitches(switches.Select(n => (int?)n ?? -1).Where(i => i >= 0));
            View = ViewMode.Flight;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            Log($"Chargement impossible : {ex.Message}");
            return false;
        }
    }
}
