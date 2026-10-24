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
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var root = string.IsNullOrWhiteSpace(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
                : xdg;
            return Path.Combine(root, "apoapsis", "saves");
        }
    }

    public static string QuickSavePath => Path.Combine(SaveDir, "rapide.json");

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
            ["version"] = 1,
            ["ut"] = System.Ut,
            ["site"] = Site?.Id,
            ["mission_start"] = MissionStart,
            ["vessel"] = VesselSnapshot.ToJson(Vessel),
            ["others"] = new JsonArray([.. Others.Select(o => (JsonNode)VesselSnapshot.ToJson(o))]),
            ["debris"] = new JsonArray([.. Debris.Select(d => (JsonNode)VesselSnapshot.ToJson(d))]),
            // Multijoueur (hôte) : vaisseaux des autres joueurs, rendus à chacun quand il revient.
            ["remote"] = new JsonArray([.. Remote.Select(r => (JsonNode)VesselSnapshot.ToJson(r))]),
            ["scanned"] = new JsonArray([.. ScannedBodies.Select(b => (JsonNode)b)]),
            ["missions"] = new JsonObject
            {
                ["done"] = new JsonArray([.. Missions.Done.Select(d => (JsonNode)d)]),
                ["funds"] = Missions.Funds,
                ["career"] = Career,
                ["visits"] = new JsonArray([.. Missions.CrewedVisits.Select(d => (JsonNode)d)]),
                ["flags"] = new JsonArray([.. Missions.Flags.Select(d => (JsonNode)d)]),
                ["samples"] = new JsonArray([.. Missions.Samples.Select(d => (JsonNode)d)]),
                ["science"] = Missions.Science,
                ["science_done"] = new JsonArray([.. Missions.ScienceDone.Select(d => (JsonNode)d)]),
            },
            ["target"] = Target is null ? -1 : all.IndexOf(Target),
            ["nodes"] = new JsonArray([.. Maneuvers.Nodes.Select(n => (JsonNode)new JsonObject { ["ut"] = n.Ut, ["dv"] = VesselSnapshot.Vec(n.Dv) })]),
            ["terrain"] = bodies,
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, SaveState().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Log($"Partie sauvegardée ({Path.GetFileName(path)})");
    }

    /// <summary>Recharge une partie ; false (et l'état courant intact) si le fichier est illisible.</summary>
    public bool Load(string path)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o
                || o["vessel"] is not JsonObject activeJson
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
            ScannedBodies.Clear();
            foreach (var b in (o["scanned"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>())
                ScannedBodies.Add(b);
            Missions = new Missions { Funds = (double?)o["missions"]?["funds"] ?? 0.0 };
            Career = (bool?)o["missions"]?["career"] ?? false;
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

            var all = Others.Concat(Debris).ToList();
            var target = (int?)o["target"] ?? -1;
            Target = target >= 0 && target < all.Count ? all[target] : null;

            Maneuvers.Nodes.Clear();
            foreach (var n in (o["nodes"]?.AsArray() ?? []).OfType<JsonObject>())
                Maneuvers.Nodes.Add(new ManeuverNode { Ut = (double?)n["ut"] ?? 0.0, Dv = VesselSnapshot.ReadVec(n["dv"]) });
            Transfers.Clear();
            View = ViewMode.Flight;
            Log($"Partie chargée ({Path.GetFileName(path)})");
            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException)
        {
            Log($"Chargement impossible : {ex.Message}");
            return false;
        }
    }
}
