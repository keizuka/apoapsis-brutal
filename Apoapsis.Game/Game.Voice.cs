using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Annonces de la salle de contrôle (<see cref="Callouts"/>) déclenchées par le vol et les colonies :
/// GO, allumage, décollage, séparation, orbite, alarme générale, contact, éruption, tempête, panne,
/// train en gare, but de la carrière. L'interface les joue (voix entre deux bips Quindar).
/// </summary>
public sealed partial class Game
{
    /// <summary>Position de la caméra dans le repère du corps du vaisseau actif (mesure des à-coups).</summary>
    public DVec3 CameraInBody(DVec3 camPos) =>
        BodyFrame.At(Vessel.RefBody, System.Ut).ToBody(camPos - System.AbsolutePosition(Vessel.RefBody, System.Ut));

    /// <summary>Annonces à jouer (identifiants de <see cref="Callouts"/>), vidées par l'interface.</summary>
    public Queue<string> PendingCallouts { get; } = new();

    /// <summary>Annonces déjà faites (essais) : identifiants dans l'ordre.</summary>
    public List<string> CalloutLog { get; } = [];

    private readonly Dictionary<string, long> _lastCallout = [];
    private bool _liftoffCalled, _orbitCalled, _alarmCalled, _wasAirborne;

    /// <summary>Annonce (une même annonce au plus toutes les 20 s de temps réel).</summary>
    public void Say(string id)
    {
        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastCallout.TryGetValue(id, out var last) && now - last < 20 * global::System.Diagnostics.Stopwatch.Frequency)
            return;
        _lastCallout[id] = now;
        if (PendingCallouts.Count < 4)
            PendingCallouts.Enqueue(id);
        CalloutLog.Add(id);
    }

    /// <summary>Nouveau vol : décollage et orbite à annoncer de nouveau.</summary>
    private void ResetCallouts() => (_liftoffCalled, _orbitCalled, _wasAirborne) = (false, false, false);

    /// <summary>Annonces du vol actif, à chaque pas.</summary>
    private void UpdateCallouts()
    {
        var v = Vessel;
        if (IsEva || IsPassenger || v.Crashed || v.Parts.Count == 0)
            return;
        var flying = MissionStart >= 0.0;
        if (flying && !_liftoffCalled && !v.Landed && v.ContactCount == 0 && v.AltitudeM > 20.0)
        {
            _liftoffCalled = true;
            Say("decollage");
        }
        if (flying && !_orbitCalled && !v.Landed && v.Periapsis() - v.RefBody.Radius > v.RefBody.WarpFloor())
        {
            _orbitCalled = true;
            Say("orbite");
        }
        // Contact : posé ailleurs que sur Terre après un vol.
        if (_wasAirborne && v.Landed && v.RefBody.Id != "earth")
            Say("contact");
        _wasAirborne = flying && !v.Landed && v.AltitudeM > 50.0 || (_wasAirborne && !v.Landed);
        var alarm = Control.MasterAlarm;
        if (alarm != _alarmCalled)
        {
            _alarmCalled = alarm;
            Say(alarm ? "alarme" : "alarme_ok");
        }
    }
}
