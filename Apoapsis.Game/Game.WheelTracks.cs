using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Traces de roues dans le régolithe (Lune, Mars, corps sans végétation) : sous chaque roue motrice au contact du
/// vaisseau piloté, une empreinte sombre tous les 40 cm, gardée dans le repère de l'astre (elle reste où elle a été
/// laissée). Les plus anciennes s'effacent au-delà de <see cref="MaxTracks"/>.
/// </summary>
public sealed partial class Game
{
    public const int MaxTracks = 5000;

    private readonly record struct TrackMark(CelestialBody Body, DVec3 At, DVec3 Along, double Width);

    private readonly List<TrackMark> _tracks = [];
    private readonly Dictionary<WheelModule, DVec3> _lastMark = [];

    /// <summary>Astres où les roues laissent une trace (sol meuble, sans herbe).</summary>
    private static bool Marks(CelestialBody body) => body.Id is "moon" or "mars" or "mercury";

    public int TrackCount => _tracks.Count;

    private void UpdateWheelTracks()
    {
        var v = Vessel;
        if (!Marks(v.RefBody) || v.GroundedWheels == 0)
            return;
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        foreach (var w in v.Wheels)
        {
            if (!w.Grounded || w.Motor <= 0.0)
                continue;
            var (mount, leg, fore, _) = Vessel.WheelFrame(w.Part, w);
            var contact = v.Position + v.Attitude.Rotate(mount + leg * (w.Reach - w.Compression) - v.CenterOfMassLocal);
            var at = frame.ToBody(contact);
            if (_lastMark.TryGetValue(w, out var last) && (at - last).Length() < 0.4)
                continue;
            var along = _lastMark.TryGetValue(w, out var prev) ? at - prev : frame.ToBody(v.Attitude.Rotate(fore));
            _lastMark[w] = at;
            if (along.LengthSquared() < 1e-6)
                continue;
            _tracks.Add(new TrackMark(v.RefBody, at, along.Normalized(), Math.Clamp(w.WheelRadius * 0.7, 0.12, 0.5)));
            if (_tracks.Count > MaxTracks)
                _tracks.RemoveRange(0, _tracks.Count - MaxTracks);
        }
    }

    private void AppendWheelTracks(SceneView scene, DVec3 camPos, double ut)
    {
        if (_tracks.Count == 0)
            return;
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        // Régolithe tassé : un peu plus sombre que le sol, mat.
        var color = MeshVertex.Rgba(body.Color.X * 0.3f, body.Color.Y * 0.3f, body.Color.Z * 0.3f, 0.66f);
        foreach (var t in _tracks)
        {
            if (t.Body != body)
                continue;
            var at = bodyAbs + frame.ToInertial(t.At);
            if ((at - camPos).LengthSquared() > 300.0 * 300.0)
                continue;
            var up = frame.ToInertial(t.At.Normalized());
            VesselMesh.AddPatch(scene, at - camPos + up * 0.03, up, frame.ToInertial(t.Along), 0.22, t.Width * 0.5, color);
        }
    }
}
