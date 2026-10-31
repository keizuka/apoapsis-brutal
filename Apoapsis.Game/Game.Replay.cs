using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Lecture d'un vol enregistré : heure de lecture, vitesse, pause.</summary>
public sealed class ReplayPlayer(FlightRecorder flight, JsonObject before)
{
    public FlightRecorder Flight { get; } = flight;
    public double Time { get; set; } = flight.Frames[0].Ut;
    public double Speed { get; set; } = 1.0;
    public bool Playing { get; set; } = true;
    internal JsonObject Before { get; } = before;
    internal Vessel?[] Puppets { get; } = new Vessel?[flight.Snapshots.Count];
    internal int Shown = -1;
}

public sealed partial class Game
{
    /// <summary>Vol en cours d'enregistrement (repart à chaque lancement ou chargement).</summary>
    public FlightRecorder Recorder { get; } = new();

    /// <summary>Lecture d'un vol enregistré en cours, null sinon : la simulation est suspendue.</summary>
    public ReplayPlayer? Replay { get; private set; }

    /// <summary>Garde le vol en cours sous un nom.</summary>
    public string? KeepFlight(string name)
    {
        if (Recorder.Frames.Count < 2)
            return null;
        var safe = string.Concat(name.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_'));
        var path = Path.Combine(FlightRecorder.Directory, (safe.Length == 0 ? "vol" : safe) + ".json");
        Recorder.Save(path);
        Log($"Vol gardé ({Path.GetFileNameWithoutExtension(path)})");
        return path;
    }

    /// <summary>Rejoue un vol : la partie est mise de côté et revient à la fin (pas en multijoueur).</summary>
    public bool StartReplay(FlightRecorder flight)
    {
        if (Session is not null || flight.Frames.Count < 2)
            return false;
        Replay = new ReplayPlayer(flight, SaveState());
        System.WarpIndex = 0;
        WarpTarget = null;
        Maneuvers.Nodes.Clear();
        Target = null;
        View = ViewMode.Flight;
        StepReplay(0.0);
        return true;
    }

    public void StopReplay()
    {
        if (Replay is not { } replay)
            return;
        Replay = null;
        LoadState(replay.Before);
    }

    /// <summary>Avance la lecture et place la maquette du vaisseau (pas de physique).</summary>
    private void StepReplay(double dt)
    {
        var r = Replay!;
        var flight = r.Flight;
        if (r.Playing)
            r.Time = Math.Min(r.Time + dt * r.Speed, flight.Frames[^1].Ut);
        if (r.Time >= flight.Frames[^1].Ut)
            r.Playing = false;

        var f = flight.At(r.Time);
        if (System.GetBody(flight.Bodies[f.Body]) is not { } body)
            return;
        if (r.Shown != f.Snapshot || r.Puppets[f.Snapshot] is null)
        {
            r.Puppets[f.Snapshot] ??= VesselSnapshot.FromJson((JsonObject)flight.Snapshots[f.Snapshot].DeepClone(), Catalog, System);
            if (r.Puppets[f.Snapshot] is { } puppet)
            {
                Vessel = puppet;
                r.Shown = f.Snapshot;
            }
        }
        var v = Vessel;
        System.Ut = r.Time;
        v.RefBody = body;
        v.Ground = GroundFor(body);
        v.Position = f.Position;
        v.Velocity = f.Velocity;
        v.Attitude = f.Attitude;
        v.AngularVelocity = DVec3.Zero;
        v.Throttle = f.Throttle;
        v.Ut = r.Time;
        v.AltitudeM = f.Position.Length() - body.Radius; // la physique ne tourne pas : altitude du tableau de bord
        Others.Clear();
        Debris.Clear();
    }
}
