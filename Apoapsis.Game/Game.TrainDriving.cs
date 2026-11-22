using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Conduite des trains : autorisation de mouvement jusqu'au prochain signal fermé, conduite à la main
/// (freinage automatique), navette (arrêts, horaires, itinéraires, dégagement en cas d'interblocage).
/// </summary>
public sealed partial class Game
{
    /// <summary>Demi-longueur du train (m).</summary>
    private static double HalfLength(Vessel v) => Margin(v) - 8.0;

    /// <summary>Place libre devant le train sur sa voie, jusqu'à 10 m de l'arrière du train qui précède.</summary>
    private double GapAhead(Vessel v, TrainState s, int motion)
    {
        var gap = double.PositiveInfinity;
        foreach (var (id, other) in TrainsOn(s.Track))
        {
            if (id == v.Id || other.Track != s.Track || VesselById(id) is not { } o)
                continue;
            var d = (other.S - s.S) * motion;
            if (d > 0.0)
                gap = Math.Min(gap, d - HalfLength(v) - HalfLength(o) - 10.0);
        }
        return gap;
    }

    /// <summary>
    /// Autorisation de mouvement (m) dans le sens <paramref name="motion"/> : jusqu'au bout de la
    /// voie suivante si son canton est libre, sinon jusqu'au signal (le train s'arrête la tête à
    /// 8 m du nœud) ; jamais plus près que 10 m du train qui précède.
    /// </summary>
    private (double Authority, Track? Next, bool Red) Authority(Vessel v, TrainState s, Track track, int motion, Track? next)
    {
        var toNode = motion > 0 ? track.Length - s.S : s.S;
        var node = motion > 0 ? track.B : track.A;
        var red = next is not null && Blocked(next.Id, node, v);
        // Au bout : en gare, au milieu du quai ; à un signal fermé, la tête à 8 m du nœud.
        var authority = next is not null && !red ? toNode + next.Length - StopDistance(v, next, next.Other(node))
            : red ? toNode - Margin(v) : toNode - StopDistance(v, track, node);
        return (Math.Min(authority, GapAhead(v, s, motion)), red ? null : next, red);
    }

    /// <summary>
    /// Avance le train de <paramref name="speed"/> (m/s, ≥ 0) dans le sens <paramref name="motion"/>
    /// pendant <paramref name="h"/> s sans dépasser l'autorisation ; passe sur la voie suivante au
    /// nœud. Renvoie vrai si le train a pris une nouvelle voie.
    /// </summary>
    private bool Move(Vessel v, TrainState s, Track track, int motion, double speed, double h, double authority, Track? next)
    {
        var move = Math.Min(speed * h, Math.Max(authority, 0.0));
        s.S += move * motion;
        var stopped = authority - move <= 0.05;
        s.Speed = stopped ? 0.0 : speed * motion;
        var overshoot = motion > 0 ? s.S - track.Length : -s.S;
        if (overshoot <= 0.0 || next is null)
        {
            s.S = Math.Clamp(s.S, 0.0, track.Length);
            return false;
        }
        // Au nœud : sur la voie suivante, dans le même sens de marche par rapport au train.
        var node = motion > 0 ? track.B : track.A;
        var enter = next.A == node ? 1 : -1;
        var forward = motion == s.Facing;
        s.Track = next.Id;
        s.S = enter > 0 ? overshoot : next.Length - overshoot;
        s.Facing = forward ? enter : -enter;
        s.Speed = stopped ? 0.0 : speed * enter;
        return true;
    }

    /// <summary>Un pas de conduite : navette automatique ou commandes du conducteur, sous la protection des signaux.</summary>
    private void Drive(Vessel v, TrainState s, TrainModule loco, double h)
    {
        var track = TrackById(s.Track)!;
        var before = s.Track;
        s.Odometer += Math.Abs(s.Speed) * h;
        if (Math.Abs(s.Speed) > 0.5)
            s.Hours += h / 3600.0;
        // Le conducteur touche aux commandes d'un train en navette automatique : il reprend la main.
        if (s.Auto && v == Vessel && !Paused && Math.Abs(v.DriveInput) > 0.1)
        {
            s.Auto = false;
            Log($"{v.Name} : conduite manuelle (navette automatique coupée)");
        }
        if (s.Auto)
            DriveAuto(v, s, loco, track, h);
        else
            DriveManual(v, s, loco, track, h);
        // Index des trains par voie : le train qui a changé de voie y change aussitôt de liste.
        if (_byTrack is { } index && s.Track != before)
        {
            index.GetValueOrDefault(before)?.RemoveAll(kv => kv.Key == v.Id);
            if (!index.TryGetValue(s.Track, out var list))
                index[s.Track] = list = [];
            list.Add(new KeyValuePair<string, TrainState>(v.Id, s));
        }
    }

    private void DriveManual(Vessel v, TrainState s, TrainModule loco, Track track, double h)
    {
        s.Slowing = "";
        var input = v == Vessel && !Paused ? Math.Clamp(v.DriveInput, -1.0, 1.0) : 0.0;
        var speed = s.Speed;
        var brake = TrainBraking(v, loco);
        loco.Power = 0.0;

        // Protection d'abord (sens de marche actuel) : signal, train devant, aiguillage en déviation.
        // Quand elle freine, la manette ne compte plus (sinon la traction mangerait la moitié du freinage).
        var protect = false;
        var red = false;
        var node = "";
        var motion = Math.Abs(speed) > 0.01 ? Math.Sign(speed) : 0;
        double authority = double.PositiveInfinity;
        Track? next = null;
        if (motion != 0)
        {
            node = motion > 0 ? track.B : track.A;
            (authority, next, red) = Authority(v, s, track, motion, SwitchRoute(node, track));
            var vabs = Math.Abs(speed);
            var limit = NodeSpeedLimit(track, next, node);
            var toNode = motion > 0 ? track.Length - s.S : s.S;
            if (authority <= vabs * vabs / (2.0 * brake) + 0.5)
            {
                protect = true;
                speed = motion * Math.Max(vabs - brake * h, Math.Min(1.0, Math.Max(authority, 0.0)));
            }
            else if (vabs > limit && toNode <= (vabs * vabs - limit * limit) / (2.0 * brake) + 2.0)
            {
                protect = true;
                speed = motion * Math.Max(vabs - brake * h, limit);
            }
            else if (AheadLimit(track, s.S, motion, vabs, brake) is var (line, why) && vabs > line + 0.05)
            {
                // Limite de la ligne (gare, courbe) : le contrôle de vitesse ralentit le train.
                protect = true;
                speed = motion * Math.Max(vabs - brake * h, line);
                s.Slowing = why;
            }
        }
        if (!protect)
        {
            if (v.Brakes || v != Vessel)
                speed = Toward(speed, 0.0, brake * h);
            else if (Math.Abs(input) < 1e-3)
                speed = Toward(speed, 0.0, 0.02 * h); // roulement
            else
                speed = Math.Clamp(speed + Math.Sign(input) * Traction(v, loco, speed, Math.Abs(input) * loco.Acceleration) * s.Facing * h,
                    -loco.MaxSpeed, loco.MaxSpeed);
            // Pente : la pesanteur le long de la voie (freine en montée, pousse en descente).
            if (Math.Abs(speed) > 0.01)
                speed -= Math.Sign(speed) * SurfaceGravity(track) * Grade(track, s.S, Math.Sign(speed)) * h;
        }
        s.Braking = Math.Abs(speed) > 1.0 && Math.Abs(speed) < Math.Abs(s.Speed) - 0.5 * brake * h;
        motion = Math.Sign(speed);
        if (motion == 0)
        {
            s.Speed = 0.0;
            s.State = StationAt(v) is { } st ? $"à quai : {st.Name}" : "à l'arrêt";
            return;
        }
        if (node.Length == 0 || motion != Math.Sign(s.Speed))
        {
            node = motion > 0 ? track.B : track.A;
            (authority, next, red) = Authority(v, s, track, motion, SwitchRoute(node, track));
        }
        Move(v, s, track, motion, Math.Abs(speed), h, authority, next);
        s.State = red ? $"signal fermé : {NodeName(node)}, voie suivante occupée"
            : protect && Math.Abs(s.Speed) < 0.05 ? (StationAt(v) is { } here ? $"à quai : {here.Name}" : "arrêt au signal")
            : s.Slowing.Length > 0 && s.Braking ? $"{Math.Abs(s.Speed) * 3.6:0} km/h, ralentit ({s.Slowing})"
            : $"{Math.Abs(s.Speed) * 3.6:0} km/h";
    }

    private void DriveAuto(Vessel v, TrainState s, TrainModule loco, Track track, double h)
    {
        // Une gare seule : le train y va et y reste (retour au dépôt) ; deux ou plus : navette.
        if (s.Stops.Count == 0)
        {
            s.State = "navette : choisis au moins une gare";
            s.Speed = 0.0;
            return;
        }
        if (s.Dwell > 0.0)
        {
            s.Dwell -= h;
            return;
        }
        s.NextStop %= s.Stops.Count;
        // Détour par le dépôt pour une révision, puis l'arrêt suivant de la navette.
        if (s.Service is { } depotId && VesselById(depotId) is null)
            s.Service = null;
        var stop = s.Service ?? s.Stops[s.NextStop];

        // À quai : arrêt de la navette (échange), puis itinéraire vers la gare suivante.
        if (Math.Abs(s.Speed) < 1e-3 && StationAt(v) is { } station)
        {
            if (s.Service == station.Id)
            {
                // Au dépôt : la révision (UpdateDepots) remet l'usure à zéro, puis on reprend la navette.
                if (loco.Wear > 1.0)
                {
                    s.State = $"révision au dépôt {station.Name}";
                    return;
                }
                (s.Service, stop) = (null, s.Stops[s.NextStop]);
                s.Route.Clear();
                Log($"{v.Name} révisée : reprend sa navette vers {NodeName(stop)}");
            }
            if (stop == station.Id)
            {
                var rule = s.Rules.GetValueOrDefault(station.Id);
                if (!s.Arrived)
                {
                    // Arrivée : échange, temps d'arrêt.
                    var summary = Exchange(v, station, out var moved, rule);
                    (s.Trips, s.Moved) = (s.Trips + 1, s.Moved + moved);
                    if (moved >= 500.0)
                        Log($"{v.Name} - {summary}");
                    // Passagers : descente (tous) ou montée (autant que de places, la gare garde un colon).
                    var mode = s.Passengers.GetValueOrDefault(station.Id);
                    var people = mode == Alighting ? MoveCrew(v, station, int.MaxValue)
                        : mode == Boarding ? MoveCrew(station, v, int.MaxValue, keepOne: true) : 0;
                    if (mode == Boarding)
                        s.Riders += people;
                    s.Value += _lastExchangeValue;
                    if (people > 0)
                        Log($"{v.Name} - {station.Name} : {people} passager{(people > 1 ? "s" : "")} {(mode == Alighting ? "descendu" : "monté")}{(people > 1 ? "s" : "")}");
                    (s.Arrived, s.ArrivedAt, s.Dwell) = (true, System.Ut, DwellTime);
                    if ((station.Position - Vessel.Position).Length() < 300.0 && station.RefBody == Vessel.RefBody)
                        Say("train"); // en gare près de l'astronaute
                    if (DelayAt(s, s.NextStop, System.Ut) is { } late)
                    {
                        // Au journal quand un train à l'heure (moins d'une minute) prend du retard, pas à chaque arrêt.
                        if (late > 300.0 && s.LastDelay < 1.0)
                            Log($"{v.Name} arrive à {station.Name} avec {late / 60.0:0} min de retard");
                        s.LastDelay = late / 60.0;
                    }
                    s.State = $"à quai : {station.Name}";
                    return;
                }
                var loaded = StationRoles(station, rule).Load;
                if (s.WaitFull && loaded.Count > 0 && LoadFraction(v, loaded) < 0.9 && System.Ut - s.ArrivedAt < 7200.0)
                {
                    // Attendre le plein : on recharge ce qui a été produit entre-temps.
                    Exchange(v, station, out _, rule);
                    s.Dwell = 60.0;
                    s.State = $"à quai : {station.Name}, attend le plein ({LoadFraction(v, loaded) * 100.0:0} %)";
                    return;
                }
                if (s.Interval > 0.0 && s.NextStop == 0 && System.Ut < s.LastDeparture + s.Interval * 60.0)
                {
                    var wait = s.LastDeparture + s.Interval * 60.0 - System.Ut;
                    s.Dwell = Math.Min(60.0, wait);
                    s.State = $"à quai : {station.Name}, départ dans {wait / 60.0:0} min";
                    return;
                }
                // Correspondance : un autre train arrive dans les 3 minutes, on l'attend (5 minutes au plus).
                if (s.WaitConnections && IncomingConnection(station, v) is { } connection
                    && (double.IsNaN(s.ConnectionSince) || System.Ut - s.ConnectionSince < ConnectionMaxWait))
                {
                    if (double.IsNaN(s.ConnectionSince))
                        s.ConnectionSince = System.Ut;
                    s.Dwell = Math.Min(15.0, connection.Eta);
                    s.State = $"à quai : {station.Name}, attend la correspondance {connection.Train.Name} ({Math.Max(connection.Eta / 60.0, 0.1):0.#} min)";
                    return;
                }
                s.ConnectionSince = double.NaN;
                if (s.NextStop == 0)
                {
                    s.LastDeparture = System.Ut;
                    PlanRound(s, loco);
                }
                s.Arrived = false;
                s.NextStop = (s.NextStop + 1) % s.Stops.Count;
                s.Route.Clear();
                stop = s.Stops[s.NextStop];
                // Entretien automatique : usé, il passe au dépôt le plus proche avant l'arrêt suivant.
                if (s.AutoService && loco.Wear > TrainModule.ServiceHours * ServiceDue && !s.Stops.Any(id => VesselById(id) is { } x && IsDepot(x))
                    && NearestDepot(v) is { } depot)
                {
                    (s.Service, stop) = (depot.Id, depot.Id);
                    Log($"{v.Name} ({loco.Wear:0} h de roulage) passe se faire réviser au dépôt {depot.Name}");
                }
                if (stop == station.Id)
                    return;
            }
            var leaving = s.Facing > 0 ? track.A == station.Id : track.B == station.Id;
            if (s.Route.Count == 0 || !leaving)
            {
                var path = RailNetwork.Path(Tracks, station.Id, stop);
                if (path is null || path.Count == 0)
                {
                    s.State = $"pas de voie vers {NodeName(stop)}";
                    return;
                }
                var pinned = PinPlatform(path, s, stop);
                // Gare de passage : on repart par le quai où l'on est (voies parallèles de chaque côté de la gare).
                if ((path.Count > 1 || !pinned) && path[0].Id != track.Id
                    && Tracks.FirstOrDefault(t => (t.Id == path[0].Id || t.Parallel(path[0])) && t.Platform == track.Platform) is { } same
                    && !Blocked(same.Id, station.Id, v))
                    path[0] = same;
                if ((path.Count > 1 || !pinned) && Blocked(path[0].Id, station.Id, v) && FreeParallel(path[0], station.Id, v) is { } freeStart)
                    path[0] = freeStart;
                if (path[0].Id != track.Id || !leaving)
                {
                    if (Blocked(path[0].Id, station.Id, v))
                    {
                        s.State = $"signal fermé en gare : voie vers {NodeName(path[0].Other(station.Id))} occupée";
                        return;
                    }
                    TakeTrack(v, path[0]); // demi-tour ou changement de voie à quai
                    track = path[0];
                }
                s.Route = [.. path.Skip(1).Select(t => t.Id)];
            }
        }

        // Garé sur une voie de dégagement : une fois dégagé du nœud, on s'arrête et on se retourne vers lui.
        if (s.Parking is { } parking && s.Track == parking)
        {
            var fromA = track.A == s.ParkingFrom;
            var cleared = (fromA ? s.S : track.Length - s.S) >= 2.0 * HalfLength(v) + 20.0;
            if (cleared || (fromA ? s.S >= track.Length - Margin(v) : s.S <= Margin(v)))
            {
                (s.Speed, s.Parking, s.Route) = (0.0, null, []);
                s.Facing = fromA ? -1 : 1;
                s.State = "garé : laisse passer l'autre train";
                return;
            }
        }

        // En ligne sans itinéraire (après un dégagement) : on le recalcule depuis le nœud devant soi.
        if (s.Route.Count == 0 && s.Parking is null && StationAt(v) is null)
        {
            var front = s.Facing > 0 ? track.B : track.A;
            if (front != stop && RailNetwork.Path(Tracks, front, stop) is { Count: > 0 } replan)
            {
                PinPlatform(replan, s, stop);
                s.Route = [.. replan.Select(t => t.Id)];
            }
            else if (front != stop && RailNetwork.Path(Tracks, s.Facing > 0 ? track.A : track.B, stop) is { Count: > 0 } back
                     && Math.Abs(s.Speed) < 0.05)
            {
                // Le chemin repart dans l'autre sens : demi-tour sur place.
                s.Facing = -s.Facing;
                s.Route = [.. back.Skip(back[0].Id == track.Id ? 1 : 0).Select(t => t.Id)];
            }
        }

        // En ligne : vitesse de pointe, freinage pour s'arrêter au signal ou au bout de l'itinéraire.
        var next = s.Route.Count > 0 ? TrackById(s.Route[0]) : null;
        var ahead = s.Facing > 0 ? track.B : track.A;
        // Signal d'entrée : voie occupée, ou quai réservé par un autre train qui arrive → un quai parallèle libre.
        var pinnedLast = s.Route.Count == 1 && s.Platform.ContainsKey(stop) && VesselById(stop) is { } pinStation && Platforms(pinStation) > 1;
        if (next is not null && !pinnedLast && (Blocked(next.Id, ahead, v) || Reserved(next.Id, v)) && FreeParallel(next, ahead, v) is { } free)
        {
            next = free; // voie d'évitement libre : l'aiguillage y envoie le train
            s.Route[0] = free.Id;
        }
        var (authority, allowed, red) = Authority(v, s, track, s.Facing, next);
        var speed = Math.Abs(s.Speed);
        var braking = TrainBraking(v, loco);
        var limit = NodeSpeedLimit(track, allowed, s.Facing > 0 ? track.B : track.A);
        var toNode = s.Facing > 0 ? track.Length - s.S : s.S;
        var slope = SurfaceGravity(track) * Grade(track, s.S, s.Facing);
        // Limites de la ligne devant soi (gare, raccord en courbe) : plafond de la vitesse.
        var (line, why) = AheadLimit(track, s.S, s.Facing, speed, braking, s.Route);
        var top = Math.Min(loco.MaxSpeed, line);
        var before = speed;
        s.Slowing = "";
        loco.Power = 0.0;
        if (authority <= speed * speed / (2.0 * braking) + 0.5)
            speed = Math.Max(speed - braking * h, Math.Min(1.0, Math.Max(authority, 0.0)));
        else if (speed > limit && toNode <= (speed * speed - limit * limit) / (2.0 * braking) + 2.0)
            speed = Math.Max(speed - braking * h, limit); // aiguillage en déviation
        else if (speed > top + 0.05)
        {
            speed = Math.Max(speed - braking * h, top);
            s.Slowing = why;
        }
        else if (speed < top)
            speed = Math.Clamp(speed + (Traction(v, loco, speed, loco.Acceleration + Math.Max(slope, 0.0)) - slope) * h, 0.0, top);
        else
            speed = Math.Clamp(speed - slope * h, 0.0, loco.MaxSpeed); // en palier à la vitesse de pointe
        s.Braking = speed > 1.0 && speed < before - 0.5 * braking * h;
        if (Move(v, s, track, s.Facing, speed, h, authority, allowed))
            s.Route.RemoveAt(0);
        DetectDeadlock(v, s, red && Math.Abs(s.Speed) < 0.05 ? next : null, h);
        // Rampe : la pente ralentit le train chargé en montée (traction limitée) et le pousse en descente.
        var climb = slope / Math.Max(SurfaceGravity(track), 1e-6);
        var ramp = Math.Abs(climb) >= 0.02 ? $", {(climb > 0.0 ? "montée" : "descente")} {Math.Abs(climb) * 100.0:0} %" : "";
        s.State = red && Math.Abs(s.Speed) < 0.05
            ? $"signal fermé : {NodeName(s.Facing > 0 ? track.B : track.A)}, voie suivante occupée"
            : s.Slowing.Length > 0 ? $"vers {NodeName(stop)} : {Math.Abs(s.Speed) * 3.6:0} km/h, ralentit ({s.Slowing})"
            : $"vers {NodeName(stop)} : {Math.Abs(s.Speed) * 3.6:0} km/h{ramp}";
    }

    /// <summary>Part des heures de service à partir de laquelle l'entretien automatique envoie le train au dépôt.</summary>
    public const double ServiceDue = 0.85;

    /// <summary>
    /// Quai choisi pour l'arrêt <paramref name="stop"/> : la dernière voie du chemin devient celle de ce quai
    /// (voies parallèles de la gorge au quai). Vrai si un quai est imposé.
    /// </summary>
    private bool PinPlatform(List<Track> path, TrainState s, string stop)
    {
        if (path.Count == 0 || !s.Platform.TryGetValue(stop, out var q))
            return false;
        var last = path[^1];
        if (Tracks.FirstOrDefault(t => (t.Id == last.Id || t.Parallel(last)) && t.Platform == q && (t.A == stop || t.B == stop)) is not { } chosen)
            return false;
        path[^1] = chosen;
        return true;
    }

    /// <summary>Accélération du train (m/s²) : effort de traction sur sa masse, au plus celle de la locomotive.</summary>
    public static double TrainAccel(Vessel v, TrainModule loco) => Math.Min(loco.Acceleration, loco.EffectiveForce / Math.Max(v.Mass, 1.0));

    /// <summary>Décélération de freinage du train (m/s²) : effort de freinage sur sa masse, au plus 1 m/s².</summary>
    public static double TrainBraking(Vessel v, TrainModule loco) => Math.Min(TrainBrake, loco.BrakeForce / Math.Max(v.Mass, 1.0));

    /// <summary>Pente de la voie à l'abscisse <paramref name="s"/> dans le sens <paramref name="motion"/> (montée positive).</summary>
    private double Grade(Track t, double s, int motion)
    {
        var (s0, s1) = (Math.Max(s - 10.0, 0.0), Math.Min(s + 10.0, t.Length));
        if (s1 - s0 < 1.0)
            return 0.0;
        var rise = TrackPoint(t, s1).Length() - TrackPoint(t, s0).Length();
        return motion * rise / (s1 - s0);
    }

    /// <summary>Pesanteur à la surface du corps de la voie (m/s²).</summary>
    private double SurfaceGravity(Track t) => System.GetBody(t.Body) is { } body ? body.Mu / (body.Radius * body.Radius) : 1.62;

    /// <summary>
    /// Vitesse limite pour passer du tronçon <paramref name="from"/> au suivant par le nœud : selon
    /// l'angle entre les deux voies (aiguillage pris en déviation) ; sans limite en ligne droite.
    /// </summary>
    /// <summary>Vitesse en gare (m/s) sur les <see cref="StationZone"/> derniers mètres avant un quai ; accélération latérale tenue en courbe (m/s²).</summary>
    public const double StationSpeed = 8.0, StationZone = 80.0, CurveAccel = 1.2;

    /// <summary>
    /// Vitesse permise à l'abscisse <paramref name="s"/> : 30 km/h près d'une gare, et dans les raccords
    /// en S des voies d'évitement selon leur courbure (au plus serré : 6 × décalage / rampe²).
    /// </summary>
    public double LineSpeedLimit(Track track, double s)
    {
        // Ligne normale : 120 km/h au plus ; grande vitesse : seulement les courbes et les gares.
        var limit = track.HighSpeed ? double.PositiveInfinity : Track.NormalSpeed;
        if (track.Offset != 0.0)
        {
            var ramp = Math.Min(30.0, track.Length / 3.0);
            if (s < ramp || (!track.OpenAtB && s > track.Length - ramp))
                limit = Math.Min(limit, Math.Sqrt(CurveAccel * ramp * ramp / (6.0 * Math.Abs(track.Offset))));
        }
        if ((s < StationZone && !IsJunction(track.A)) || (track.Length - s < StationZone && !IsJunction(track.B)))
            limit = Math.Min(limit, StationSpeed);
        // Voie courbe : vitesse tenue dans le virage (accélération latérale v²/R).
        if (track.Curved && TrackCurve.Of(track).RadiusAt(s) is var r && r < 20_000.0)
            limit = Math.Min(limit, Math.Max(Math.Sqrt(track.CurveAccel * r), 3.0));
        return limit;
    }

    /// <summary>
    /// Vitesse à ne pas dépasser maintenant pour tenir les limites devant soi (gare, courbe) en freinant
    /// à <paramref name="braking"/> : la plus basse des √(limite² + 2·b·d) sur la distance d'arrêt.
    /// </summary>
    public (double Limit, string Reason) AheadLimit(Track track, double s, int motion, double speed, double braking,
        IReadOnlyList<string>? route = null)
    {
        var target = LineSpeedLimit(track, s);
        var (atTrack, at) = (track, s);
        var reach = speed * speed / (2.0 * braking) + 10.0;
        // Pas de lecture : 5 m, plus long à grande vitesse (la distance de freinage dépasse alors 10 km).
        var step = Math.Max(5.0, reach / 400.0);
        // La voie courante, puis celles de l'itinéraire (un train lancé voit la courbe ou la gare d'après).
        var (t, x0, dir, covered) = (track, s, motion, 0.0);
        var next = 0;
        while (covered <= reach)
        {
            var left = dir > 0 ? t.Length - x0 : x0;
            for (var d = step; d <= Math.Min(left, reach - covered); d += step)
            {
                var x = x0 + dir * d;
                var limit = LineSpeedLimit(t, x);
                var total = covered + d;
                if (double.IsFinite(limit) && Math.Sqrt(limit * limit + 2.0 * braking * total) < target)
                    (target, atTrack, at) = (Math.Sqrt(limit * limit + 2.0 * braking * total), t, x);
            }
            covered += left;
            if (route is null || next >= route.Count || TrackById(route[next]) is not { } following)
                break;
            // Entrée dans la voie suivante par le nœud commun.
            var node = dir > 0 ? t.B : t.A;
            (t, next) = (following, next + 1);
            (x0, dir) = t.A == node ? (0.0, 1) : (t.Length, -1);
        }
        return (target, LineSpeedLimit(atTrack, at) <= StationSpeed + 1e-6 ? "gare" : "courbe");
    }

    private double NodeSpeedLimit(Track from, Track? next, string node)
    {
        if (next is null)
            return double.PositiveInfinity;
        var arriving = -Leaving(from, node);
        var leaving = Leaving(next, node);
        var angle = Math.Acos(Math.Clamp(arriving.Dot(leaving), -1.0, 1.0)) * 180.0 / Math.PI;
        return angle < 5.0 ? double.PositiveInfinity : angle < 30.0 ? 10.0 : 6.0;
    }

    /// <summary>
    /// Accélération de traction permise (m/s²) : effort de la locomotive, ou ce que fournit sa pile de
    /// secours quand la batterie est vide. Note la puissance demandée pour la consommation.
    /// </summary>
    private static double Traction(Vessel v, TrainModule loco, double speed, double wanted)
    {
        var accel = Math.Min(wanted, TrainAccel(v, loco));
        if (!Electric.Powered(v) || Electric.Stored(v) <= 0.01)
            accel = Math.Min(accel, loco.ReservePower / (Math.Max(v.Mass, 1.0) * Math.Max(Math.Abs(speed), 1.0)));
        loco.Power = Math.Max(accel, 0.0) * v.Mass * Math.Abs(speed) / 0.9; // rendement de 90 %
        return accel;
    }

    private static double Toward(double x, double target, double step) =>
        x > target ? Math.Max(x - step, target) : Math.Min(x + step, target);

    /// <summary>Temps d'attente au signal par train (s), et interblocages déjà signalés.</summary>
    private readonly Dictionary<string, double> _waiting = [];
    private readonly HashSet<(string, string)> _deadlocks = [];
    private readonly HashSet<(string, string)> _parkingLogged = [];

    /// <summary>
    /// Interblocage : deux trains arrêtés depuis plus de 2 min devant la voie de l'autre. Signalé
    /// une fois au journal (et dans l'état du train), avec le remède : une voie d'évitement.
    /// </summary>
    private void DetectDeadlock(Vessel v, TrainState s, Track? waitingFor, double h)
    {
        if (waitingFor is null)
        {
            _waiting.Remove(v.Id);
            return;
        }
        var waited = _waiting[v.Id] = _waiting.GetValueOrDefault(v.Id) + h;
        if (waited < 120.0)
            return;
        foreach (var (id, other) in Trains)
        {
            if (id == v.Id || other.Track != waitingFor.Id || _waiting.GetValueOrDefault(id) < 120.0 || other.Route.Count == 0 || other.Route[0] != s.Track)
                continue;
            // Le premier des deux (ordre des identifiants) cherche une voie de dégagement.
            var pair = string.CompareOrdinal(v.Id, id) < 0 ? (v.Id, id) : (id, v.Id);
            if (string.CompareOrdinal(v.Id, id) < 0 && TryBackOff(v, s, waitingFor, _parkingLogged.Add(pair)))
            {
                _waiting.Remove(v.Id);
                _waiting.Remove(id);
                return;
            }
            s.State = $"interblocage avec {VesselById(id)?.Name ?? "?"} : ajoute une voie d'évitement";
            if (_deadlocks.Add(pair))
                Log($"Interblocage : {v.Name} et {VesselById(id)?.Name} s'attendent ; pose une voie d'évitement entre eux");
        }
    }

    /// <summary>
    /// Interblocage : le train part se garer sur une voie libre qui part du nœud devant lui (autre que
    /// celle qu'il attend), sinon du nœud derrière lui ; il y laisse passer l'autre. Faux sans voie de dégagement.
    /// </summary>
    private bool TryBackOff(Vessel v, TrainState s, Track wanted, bool log)
    {
        if (TrackById(s.Track) is not { } track)
            return false;
        var need = 2.0 * HalfLength(v) + 40.0;
        foreach (var (node, forward) in new[] { (s.Facing > 0 ? track.B : track.A, true), (s.Facing > 0 ? track.A : track.B, false) })
        {
            var refuge = TracksAt(node).FirstOrDefault(t => t.Id != track.Id && t.Id != wanted.Id && t.Length >= need && !Blocked(t.Id, node, v));
            if (refuge is null)
                continue;
            if (!forward)
                s.Facing = -s.Facing;
            (s.Route, s.Parking, s.ParkingFrom) = ([refuge.Id], refuge.Id, node);
            s.State = $"se gare vers {NodeName(refuge.Other(node))} pour laisser passer";
            if (log)
                Log($"{v.Name} se gare sur la voie vers {NodeName(refuge.Other(node))} pour laisser passer l'autre train (et le refera)");
            return true;
        }
        return false;
    }
}
