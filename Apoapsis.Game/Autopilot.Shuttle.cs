using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Retour de la navette : rentrée guidée, TAEM, approche à 20°, arrondi et roulage (voir <see cref="ShuttleEntry"/>).</summary>
public sealed partial class Autopilot
{
    private const double Deg = Math.PI / 180.0;
    private double _alphaCmd = double.NaN, _lastGamma, _gammaRate, _sTurn, _climbAverage, _entryTimer, _lambda = 0.6, _bankSign, _ballistic = 1.0 / 7000.0, _liftToDrag = 2.1, _gammaIntegral;

    /// <summary>Rapport entre la portée réelle de l'orbiteur et celle de la loi du vol plané d'équilibre.</summary>
    public const double RangeGain = 1.5;

    /// <summary>Piste visée par le retour en cours.</summary>
    public string ShuttleRunwayName { get; private set; } = "";

    public void StartShuttleEntry(Game game)
    {
        Mode = AutopilotMode.ShuttleEntry;
        Phase = "désorbitée";
        (_entryTimer, _lambda, _bankSign, _gammaIntegral, _ballistic, _liftToDrag, _climbAverage) = (0.0, 0.6, 0.0, 0.0, 1.0 / 7000.0, 2.1, 0.0);
        game.Vessel.RcsOn = true;
    }

    private (string Name, DVec3 Threshold, DVec3 Axis, double Level) ShuttleRunway(Game game, Vessel v)
    {
        var list = ShuttleEntry.Runways(game, v.RefBody);
        var here = BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position);
        var chosen = list.FirstOrDefault(r => r.Name == ShuttleEntry.Target);
        if (chosen.Name is null)
            chosen = list.MinBy(r => ShuttleEntry.Arc(v.RefBody, here, r.Threshold));
        ShuttleRunwayName = chosen.Name;
        return chosen;
    }

    private void ShuttleReturn(Game game, Vessel v, double dt)
    {
        var body = v.RefBody;
        if (ShuttleEntry.Runways(game, body).Count == 0)
        {
            Stop(v);
            return;
        }
        var rw = ShuttleRunway(game, v);
        var frame = BodyFrame.At(body, game.System.Ut);
        var up = v.Position.Normalized();
        var u = v.Velocity - Vessel.SurfaceVelocity(body, v.Position);
        var speed = u.Length();
        var alt = v.Position.Length() - body.Radius;
        var height = alt - rw.Level;
        var threshold = frame.ToInertial(rw.Threshold);
        var axis = frame.ToInertial(rw.Axis);
        axis = (axis - up * axis.Dot(up)).Normalized();
        var side = axis.Cross(up);
        var track = u - up * u.Dot(up);
        track = track.LengthSquared() > 1.0 ? track.Normalized() : v.Nose;
        var right = track.Cross(up);
        double Toward(DVec3 target)
        {
            var d = target - v.Position;
            d -= up * d.Dot(up);
            return d.LengthSquared() > 1.0 ? Math.Atan2(d.Normalized().Dot(right), d.Normalized().Dot(track)) : 0.0;
        }
        var gamma = speed > 1.0 ? Math.Asin(Math.Clamp(u.Dot(up) / speed, -1.0, 1.0)) : 0.0;
        // Volet de corps et élevons : trim de l'incidence voulue, jusqu'au contact.
        v.PitchTrim = v.GroundedWheels > 0 || v.Landed ? 0.0 : 1.0;

        // Roulage : freins, parachute de freinage sous 105 m/s, nez dans l'axe.
        if (v.GroundedWheels > 0 || v.Landed)
        {
            if (Phase != "roulage")
            {
                game.Log($"Navette : contact à {speed:0} m/s sur {rw.Name}");
                Phase = "roulage";
                if (v.HoldRoll || v.SasOn)
                    v.ToggleSas();
            }
            v.Brakes = speed < 100.0;
            v.SpeedBrakeCommand = 1.0;
            if (speed < 105.0 && v.Parts.FirstOrDefault(p => p.Id == "navette_parachute")?.Module<ParachuteModule>() is { State: ParachuteState.Stowed } chute)
            {
                (chute.State, chute.Opening) = (ParachuteState.Drogue, 0.0);
                game.Log("Parachute de freinage sorti");
            }
            var lateralNow = -(threshold - v.Position).Dot(side);
            var err = Math.Atan2(axis.Dot(right), axis.Dot(track)) - Math.Clamp(lateralNow / 300.0, -0.1, 0.1);
            var yawRate = v.AngularVelocity.Z;
            v.UserControl = new DVec3(-0.3, 0.0, -Math.Clamp(err * 3.0 - yawRate * 2.0, -1.0, 1.0));
            if (speed < 1.0)
            {
                v.PitchTrim = 0.0;
                game.Log($"Navette : arrêt complet sur {rw.Name}");
                v.UserControl = DVec3.Zero;
                Stop(v);
            }
            return;
        }

        // Rentrée hypersonique : incidence 40°, inclinaison du prédicteur.
        if ((Phase.StartsWith("désorbitée") || Phase.StartsWith("rentrée")) && speed > ShuttleEntry.TaemSpeed && alt > 15_000.0)
        {
            var here = frame.ToBody(v.Position);
            var targetBody = ShuttleEntry.EntryTarget(rw.Threshold, rw.Axis);
            var toGo = ShuttleEntry.Arc(body, here, targetBody);
            var psi = Toward(frame.ToInertial(targetBody));
            if (_bankSign == 0.0)
                _bankSign = psi >= 0.0 ? 1.0 : -1.0;
            if (v.DynamicPressure < 100.0)
            {
                Phase = "désorbitée";
                v.HoldAttitude(ShuttleEntry.Attitude(v, 40.0 * Deg, 0.0));
                return;
            }
            Phase = $"rentrée, inclinaison {Math.Acos(Math.Clamp(_lambda, -1.0, 1.0)) / Deg * _bankSign:0}°, reste {toGo / 1000:0} km";
            // Masse balistique et finesse mesurées (accélération aérodynamique ressentie).
            var a = v.ProperAcceleration;
            var uh = u / Math.Max(speed, 1.0);
            var drag = -a.Dot(uh);
            var lift = (a + uh * drag).Length();
            if (v.DynamicPressure > 2000.0 && drag > 0.5)
            {
                var mach = body.Atmosphere is { } air ? speed / air.SpeedOfSound : 1.0;
                _ballistic += (drag / (0.5 * v.Density * speed * speed * Atmosphere.MachFactor(mach)) - _ballistic) * 0.05;
                _liftToDrag += (Math.Clamp(lift / drag, 0.5, 4.0) - _liftToDrag) * 0.01;
            }
            // Portée d'un vol plané d'équilibre de vitesse v à TaemSpeed : λ·finesse·(r/2)·ln[(1 − vT²/gr)/(1 − v²/gr)] ;
            // on en tire la part verticale de la portance λ qui couvre la distance restante (finesse lissée, bornée).
            var rr = v.Position.Length();
            var gr = body.Mu / rr;
            var ld = Math.Clamp(_liftToDrag, 1.2, 2.6);
            var log = Math.Log(Math.Max(1.0 - ShuttleEntry.TaemSpeed * ShuttleEntry.TaemSpeed / gr, 1e-3)
                               / Math.Max(1.0 - speed * speed / gr, 1e-3));
            var want = toGo - ShuttleEntry.TaemRange;
            // Calage : l'orbiteur du jeu porte plus loin que la loi d'équilibre (≈ 1,5 fois, mesuré sur des retours).
            var lambda = log > 1e-3 ? want / (RangeGain * ld * rr * 0.5 * log) : 1.0;
            // Amortissement des rebonds (phugoïde) : écart de la vitesse verticale à sa moyenne glissante (la descente
            // normale du vol plané n'est pas une plongée).
            var climb = u.Dot(up);
            _climbAverage += (climb - _climbAverage) * Math.Clamp(dt / 60.0, 0.0, 1.0);
            _lambda = Math.Clamp(lambda - (climb - _climbAverage) / 150.0, 0.1, 1.0);
            // Virages en S : l'inclinaison passe de l'autre côté quand la piste sort du couloir.
            var deadband = (speed > 4000.0 ? 14.0 : 8.0) * Deg;
            if (psi * _bankSign < 0.0 && Math.Abs(psi) > deadband)
            {
                _bankSign = -_bankSign;
                game.Log($"Navette : renversement de l'inclinaison ({speed:0} m/s)");
            }
            // Allègement de la charge : au-delà de 2,5 g, l'inclinaison se réduit (portance vers le haut, freinage plus haut).
            var load = v.ProperAcceleration.Length() / 9.81;
            var lambdaCmd = load > 2.5 ? Math.Max(_lambda, Math.Clamp((load - 2.5) / 1.0, 0.0, 1.0)) : _lambda;
            var bank = _bankSign * Math.Acos(Math.Clamp(lambdaCmd, -1.0, 1.0));
            // Incidence : 40° jusqu'à 2 500 m/s, puis vers 20° au TAEM (la navette freine haut, dans un air peu dense).
            var alpha = (20.0 + 20.0 * Math.Clamp((speed - ShuttleEntry.TaemSpeed) / (2500.0 - ShuttleEntry.TaemSpeed), 0.0, 1.0)) * Deg;
            // Charge bornée à 2,5 g : l'incidence baisse d'1° par dixième de g au-delà.
            if (load > 2.5)
                alpha = Math.Max(alpha - (load - 2.5) * 10.0 * Deg, 3.0 * Deg);
            v.HoldAttitude(ShuttleEntry.Attitude(v, alpha, bank));
            return;
        }

        // Approche : point visé 2 km avant le seuil, entrée 12 km plus loin sur l'axe à la hauteur de la pente de 20°.
        var aim = threshold - axis * ShuttleEntry.AimBefore;
        var gate = aim - axis * ShuttleEntry.GateDistance;
        var gateHeight = Math.Tan(ShuttleEntry.OuterGlide) * ShuttleEntry.GateDistance;
        var toAim = aim - v.Position;
        var along = toAim.Dot(axis);
        var lateral = -toAim.Dot(side);
        var lateralRate = u.Dot(side); // m/s vers la droite de l'axe
        if (Phase.StartsWith("désorbitée") || Phase.StartsWith("rentrée"))
        {
            Phase = "TAEM";
            _gammaIntegral = 0.0;
            _alphaCmd = double.NaN;
            game.Log($"Navette : TAEM, {(gate - v.Position).Length() / 1000:0} km de l'entrée de l'approche, {height / 1000:0.0} km");
        }
        // Séquence : TAEM (ralliement d'un point de l'axe 15 km avant l'entrée de l'approche), alignement (on rejoint
        // l'axe en descendant vers l'entrée), approche à 20° à partir de l'entrée.
        var waypoint = gate - axis * 15_000.0;
        var toWaypoint = Math.Max((waypoint - v.Position - up * (waypoint - v.Position).Dot(up)).Length(), 1.0);
        if (Phase.StartsWith("TAEM") && (toWaypoint < 4000.0
            || (along > ShuttleEntry.GateDistance + 3000.0 && along < ShuttleEntry.GateDistance + 25_000.0 && Math.Abs(lateral) < 4000.0
                && Math.Abs(Math.Atan2(axis.Dot(right), axis.Dot(track))) < 45.0 * Deg)))
            Phase = "alignement";
        if (Phase.StartsWith("alignement") && along < ShuttleEntry.GateDistance + 1000.0)
            Phase = "approche";

        double gammaWanted, bankWanted;
        if (Phase.StartsWith("TAEM"))
        {
            var dGate = toWaypoint + 15_000.0; // chemin jusqu'à l'entrée de l'approche
            var direct = Toward(waypoint);
            // Trop haut pour la distance (profil de 15° jusqu'à l'entrée) : virages en S, la route s'écarte de 75° de
            // part et d'autre de la direction directe pour allonger le chemin ; on y revient une fois sur le profil.
            var excess = height - (gateHeight + dGate * Math.Tan(15.0 * Deg));
            if (excess > 1500.0 && toWaypoint > 8000.0)
            {
                if (_sTurn == 0.0)
                    _sTurn = direct >= 0.0 ? -1.0 : 1.0;
                if (Math.Abs(direct) > 100.0 * Deg)
                    _sTurn = -_sTurn; // assez loin : on repart de l'autre côté
                direct += _sTurn * 75.0 * Deg;
            }
            else if (excess < 300.0)
                _sTurn = 0.0;
            bankWanted = Math.Clamp(Math.IEEERemainder(direct, 2.0 * Math.PI) * 1.2, -50.0 * Deg, 50.0 * Deg);
            gammaWanted = Math.Clamp(-Math.Atan2(height - gateHeight, dGate), -15.0 * Deg, -2.0 * Deg);
            // Jamais trop lent : sous 190 m/s on pique (on perd la piste plutôt que de décrocher).
            if (speed < 190.0)
                gammaWanted = Math.Min(gammaWanted, -(4.0 + (190.0 - speed) * 0.15) * Deg);
            v.SpeedBrakeCommand = speed < 350.0 ? Math.Clamp((speed - 250.0) / 50.0, 0.0, 1.0) : 0.0;
            Phase = $"TAEM, point d'alignement à {toWaypoint / 1000:0.0} km";
        }
        else if (Phase.StartsWith("alignement"))
        {
            // Sur l'axe (interception de 30° au plus), vers l'entrée de l'approche à la hauteur de la pente de 20°.
            // Écart prévu dans 15 s : on se redresse avant de couper l'axe.
            var intercept = Math.Clamp((lateral + lateralRate * 15.0) / 40.0 * Deg, -30.0 * Deg, 30.0 * Deg);
            var onto = axis * Math.Cos(intercept) - side * Math.Sin(intercept);
            bankWanted = Math.Clamp(Math.Atan2(onto.Dot(right), onto.Dot(track)) * 2.0, -45.0 * Deg, 45.0 * Deg);
            gammaWanted = Math.Clamp(-Math.Atan2(height - gateHeight, Math.Max(along - ShuttleEntry.GateDistance, 500.0)), -20.0 * Deg, -3.0 * Deg);
            if (speed < 170.0)
                gammaWanted = Math.Min(gammaWanted, -(4.0 + (170.0 - speed) * 0.15) * Deg);
            v.SpeedBrakeCommand = Math.Clamp((speed - 180.0) / 30.0, 0.0, 1.0);
            Phase = $"alignement {(along - ShuttleEntry.GateDistance) / 1000:0.0} km de l'entrée, écart {lateral:0} m";
        }
        else
        {
            // Pente de 20°, axe tenu par l'écart latéral, aérofrein pour 150 m/s ; arrondi sous 1 000 m.
            // Route qui rejoint l'axe : 1° de cap par 15 m d'écart (au plus 30°), puis inclinaison vers cette route.
            var correction = Math.Clamp((lateral + lateralRate * 8.0) / 15.0 * Deg, -30.0 * Deg, 30.0 * Deg);
            var wanted = axis * Math.Cos(correction) - side * Math.Sin(correction);
            bankWanted = Math.Clamp(Math.Atan2(wanted.Dot(right), wanted.Dot(track)) * 2.5, -35.0 * Deg, 35.0 * Deg);
            if (height > 1000.0)
            {
                Phase = $"approche {along / 1000:0.0} km, écart {lateral:0} m";
                gammaWanted = Math.Clamp(-Math.Atan2(height, Math.Max(along, 1.0)), -28.0 * Deg, -10.0 * Deg);
                v.SpeedBrakeCommand = Math.Clamp((speed - ShuttleEntry.ApproachSpeed) / 12.0, 0.0, 1.0);
            }
            else
            {
                Phase = "arrondi";
                // Aérofrein : vers 110 m/s au contact (la vraie navette se pose entre 95 et 105 m/s).
                v.SpeedBrakeCommand = Math.Clamp((speed - 110.0) / 20.0, 0.0, 1.0);
                // Pente intérieure de 3,5° (la vraie navette : 1,5°, mais celle du jeu freine plus) ; sous 150 m, vitesse
                // verticale qui décroît avec la hauteur, 1 m/s au contact.
                if (height > 150.0)
                    gammaWanted = -Math.Max(3.5, 20.0 * (height - 150.0) / 850.0) * Deg;
                else
                {
                    var sink = Math.Clamp(1.0 + height * 0.06, 1.0, speed * Math.Tan(3.5 * Deg));
                    gammaWanted = -Math.Asin(Math.Clamp(sink / Math.Max(speed, 1.0), 0.0, 0.5));
                }
                bankWanted = Math.Clamp(bankWanted, -(height > 50.0 ? 20.0 : 5.0) * Deg, (height > 50.0 ? 20.0 : 5.0) * Deg);
                Phase = $"arrondi écart {lateral:0} m";
            }
            if (height < 300.0)
                v.GearDown = true;
        }
        // Pente tenue par l'incidence : proportionnel, intégral lent, amorti par la variation de la pente (sans lui, la
        // boucle oscille de ±60 m/s en vitesse verticale à basse vitesse).
        var gammaRate = dt > 0.0 ? (gamma - _lastGamma) / dt : 0.0;
        _lastGamma = gamma;
        _gammaRate += (gammaRate - _gammaRate) * Math.Clamp(dt / 0.5, 0.0, 1.0);
        _gammaIntegral = Math.Clamp(_gammaIntegral + (gammaWanted - gamma) * dt * 0.1, -6.0 * Deg, 6.0 * Deg);
        // Incidence bornée à celle de la meilleure finesse en TAEM (au-delà, plus de traînée que de portance gagnée).
        var alphaWanted = Math.Clamp(6.0 * Deg + 0.8 * (gammaWanted - gamma) - 2.5 * _gammaRate + _gammaIntegral, 0.0,
            (Phase.StartsWith("TAEM") ? 12.0 : 18.0) * Deg);
        // Charge bornée à 2,5 g : on ne cabre pas plus que l'incidence du moment.
        if (v.ProperAcceleration.Length() / 9.81 > 2.5)
            alphaWanted = Math.Min(alphaWanted, Math.Acos(Math.Clamp(v.Nose.Dot(u / Math.Max(speed, 1.0)), -1.0, 1.0)) - 1.0 * Deg);
        // Incidence commandée qui varie de 2°/s au plus (au passage au TAEM, 15° → quelques degrés sans à-coup).
        var currentAlpha = Math.Acos(Math.Clamp(v.Nose.Dot(u / Math.Max(speed, 1.0)), -1.0, 1.0));
        if (double.IsNaN(_alphaCmd))
            _alphaCmd = currentAlpha;
        _alphaCmd += Math.Clamp(Math.Max(alphaWanted, 0.0) - _alphaCmd, -2.0 * Deg * dt, 2.0 * Deg * dt);
        v.HoldAttitude(ShuttleEntry.Attitude(v, _alphaCmd, bankWanted));
    }
}
