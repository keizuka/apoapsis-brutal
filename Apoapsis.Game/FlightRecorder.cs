using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Une image du vol : heure, corps, état du vaisseau, poussée, instantané de pièces en vigueur.</summary>
public readonly record struct FlightFrame(double Ut, int Body, DVec3 Position, DVec3 Velocity, DQuat Attitude, double Throttle, int Snapshot);

/// <summary>
/// Enregistreur de vol : une image toutes les 0,25 s de temps de jeu (une par image
/// rendue en accéléré), et un instantané complet du vaisseau à chaque changement de
/// pièces, de vaisseau ou d'état des parachutes. Le vol se garde dans
/// <c>~/.local/share/apoapsis/vols/</c> ; le précédent est gardé automatiquement
/// (« dernier vol ») au lancement suivant.
/// </summary>
public sealed class FlightRecorder
{
    private const double Interval = 0.25;
    private const int MaxFrames = 200_000;

    public string Name { get; private set; } = "";
    public List<FlightFrame> Frames { get; } = [];
    public List<JsonObject> Snapshots { get; } = [];
    public List<string> Bodies { get; } = [];
    private string _signature = "";

    public double Duration => Frames.Count < 2 ? 0.0 : Frames[^1].Ut - Frames[0].Ut;

    /// <summary>Garde le vol précédent (« dernier vol ») à chaque nouveau départ ; le jeu l'active, pas les tests.</summary>
    public bool AutoKeep { get; set; }

    public static string Directory => Path.Combine(Path.GetDirectoryName(Game.SaveDir)!, "vols");

    /// <summary>Nouveau vol ; le précédent (plus de 10 s) devient « dernier vol ».</summary>
    public void Start(Game game)
    {
        if (AutoKeep && Duration > 10.0)
        {
            try
            {
                Save(Path.Combine(Directory, "dernier vol.json"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[apoapsis] vol non gardé : {e.Message}");
            }
        }
        Frames.Clear();
        Snapshots.Clear();
        Bodies.Clear();
        _signature = "";
        Name = game.Vessel.Name;
    }

    private static string Signature(Vessel v) =>
        $"{v.Id}:{v.Parts.Count}:{string.Concat(v.Parts.Select(p => p.Module<ParachuteModule>() is { } c ? (char)('0' + (int)c.State) : '.'))}:{(v.GearDown ? 1 : 0)}";

    public void Record(Game game)
    {
        var v = game.Vessel;
        var ut = game.System.Ut;
        if (Frames.Count >= MaxFrames || (Frames.Count > 0 && ut - Frames[^1].Ut < Interval))
            return;
        var signature = Signature(v);
        if (signature != _signature || Snapshots.Count == 0)
        {
            Snapshots.Add(VesselSnapshot.ToJson(v));
            _signature = signature;
        }
        var body = Bodies.IndexOf(v.RefBody.Id);
        if (body < 0)
        {
            Bodies.Add(v.RefBody.Id);
            body = Bodies.Count - 1;
        }
        Frames.Add(new FlightFrame(ut, body, v.Position, v.Velocity, v.Attitude, v.Throttle, Snapshots.Count - 1));
    }

    public void Save(string path)
    {
        var frames = new JsonArray();
        foreach (var f in Frames)
            frames.Add(new JsonArray(f.Ut, f.Body, f.Position.X, f.Position.Y, f.Position.Z, f.Velocity.X, f.Velocity.Y, f.Velocity.Z,
                f.Attitude.W, f.Attitude.X, f.Attitude.Y, f.Attitude.Z, f.Throttle, f.Snapshot));
        var json = new JsonObject
        {
            ["version"] = 1,
            ["name"] = Name,
            ["bodies"] = new JsonArray([.. Bodies.Select(b => (JsonNode)b)]),
            ["snapshots"] = new JsonArray([.. Snapshots.Select(s => s.DeepClone())]),
            ["frames"] = frames,
        };
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json.ToJsonString());
    }

    public static FlightRecorder? Load(string path)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject o)
                return null;
            var r = new FlightRecorder { Name = (string?)o["name"] ?? Path.GetFileNameWithoutExtension(path) };
            r.Bodies.AddRange((o["bodies"]?.AsArray() ?? []).Select(n => (string?)n ?? "earth"));
            r.Snapshots.AddRange((o["snapshots"]?.AsArray() ?? []).OfType<JsonObject>().Select(s => (JsonObject)s.DeepClone()));
            foreach (var f in (o["frames"]?.AsArray() ?? []).OfType<JsonArray>())
            {
                double D(int i) => (double?)f[i] ?? 0.0;
                r.Frames.Add(new FlightFrame(D(0), (int)D(1), new DVec3(D(2), D(3), D(4)), new DVec3(D(5), D(6), D(7)),
                    new DQuat(D(8), D(9), D(10), D(11)), D(12), (int)D(13)));
            }
            return r.Frames.Count >= 2 && r.Snapshots.Count > 0 ? r : null;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Vols gardés, les plus récents d'abord.</summary>
    public static List<(string Name, string Path, DateTime Written)> Saved()
    {
        if (!System.IO.Directory.Exists(Directory))
            return [];
        return [.. System.IO.Directory.GetFiles(Directory, "*.json")
            .Select(f => (Path.GetFileNameWithoutExtension(f), f, File.GetLastWriteTime(f)))
            .OrderByDescending(s => s.Item3)];
    }

    /// <summary>
    /// État à l'heure <paramref name="ut"/> : image d'avant et d'après, interpolées
    /// (position par Hermite avec les vitesses, orientation normalisée). Le corps et
    /// l'instantané sont ceux de l'image d'avant.
    /// </summary>
    public FlightFrame At(double ut)
    {
        if (ut <= Frames[0].Ut)
            return Frames[0];
        if (ut >= Frames[^1].Ut)
            return Frames[^1];
        int lo = 0, hi = Frames.Count - 1;
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (Frames[mid].Ut <= ut) lo = mid; else hi = mid;
        }
        var a = Frames[lo];
        var b = Frames[hi];
        if (a.Body != b.Body)
            return a;
        var h = b.Ut - a.Ut;
        var t = h > 0.0 ? (ut - a.Ut) / h : 0.0;
        var t2 = t * t;
        var t3 = t2 * t;
        var position = a.Position * (2 * t3 - 3 * t2 + 1) + a.Velocity * (h * (t3 - 2 * t2 + t))
                       + b.Position * (-2 * t3 + 3 * t2) + b.Velocity * (h * (t3 - t2));
        var velocity = a.Velocity + (b.Velocity - a.Velocity) * t;
        var qb = a.Attitude.W * b.Attitude.W + a.Attitude.X * b.Attitude.X + a.Attitude.Y * b.Attitude.Y + a.Attitude.Z * b.Attitude.Z < 0.0
            ? new DQuat(-b.Attitude.W, -b.Attitude.X, -b.Attitude.Y, -b.Attitude.Z)
            : b.Attitude;
        var attitude = new DQuat(
            a.Attitude.W + (qb.W - a.Attitude.W) * t, a.Attitude.X + (qb.X - a.Attitude.X) * t,
            a.Attitude.Y + (qb.Y - a.Attitude.Y) * t, a.Attitude.Z + (qb.Z - a.Attitude.Z) * t).Normalized();
        return new FlightFrame(ut, a.Body, position, velocity, attitude, a.Throttle + (b.Throttle - a.Throttle) * t, a.Snapshot);
    }
}
