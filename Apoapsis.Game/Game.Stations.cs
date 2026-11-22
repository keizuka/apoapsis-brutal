using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Gares construites où l'on veut : point du sol sous la souris, fantôme de la gare qui suit le
/// curseur, construction (nom, orientation, coût en matériaux en carrière), gares dessinées par
/// le joueur ajoutées au catalogue de la partie.
/// </summary>
public sealed partial class Game
{
    /// <summary>Portée de construction d'une gare autour du vaisseau actif (m).</summary>
    public const double StationBuildRange = 10_000.0;

    /// <summary>Gare en cours de pose : pièce, point du sol visé (repère du corps), cap du quai (degrés).</summary>
    public (Part Part, DVec3 Ground, double Heading)? StationGhost { get; set; }

    /// <summary>Raison du refus de la pose sous le fantôme ("" : place libre) ; le fantôme est alors rouge.</summary>
    public string StationGhostProblem { get; set; } = "";

    /// <summary>Ajoute (ou remplace) une gare dessinée au catalogue de la partie et oublie son ancien modèle.</summary>
    public Part? RegisterStation(StationDesign design)
    {
        if (PartCatalog.ParsePart(design.ToJsonText()) is not { } part || !Catalog.Put(part))
            return null;
        PartModel.Forget(part.Id);
        return part;
    }

    /// <summary>
    /// Point du sol sous un rayon (<paramref name="camPos"/> absolu, <paramref name="ray"/> unitaire),
    /// dans le repère du corps du vaisseau actif ; null s'il ne touche pas le sol à moins de 20 km.
    /// </summary>
    public DVec3? PickGround(DVec3 camPos, DVec3 ray)
    {
        var body = Vessel.RefBody;
        if (GroundFor(body)?.Field is not { } field)
            return null;
        var frame = BodyFrame.At(body, System.Ut);
        var bodyAbs = System.AbsolutePosition(body, System.Ut);
        double Above(double t)
        {
            var p = frame.ToBody(camPos + ray * t - bodyAbs);
            var dir = p.Normalized();
            return p.Length() - (field.Radius + field.Height(dir));
        }
        var (t0, h0) = (0.0, Above(0.0));
        if (h0 <= 0.0)
            return null;
        for (var t = 0.5; t < 20_000.0;)
        {
            var h = Above(t);
            if (h <= 0.0)
            {
                // Dichotomie entre le dernier point au-dessus et celui-ci.
                var (lo, hi) = (t0, t);
                for (var i = 0; i < 30; i++)
                {
                    var mid = (lo + hi) * 0.5;
                    if (Above(mid) > 0.0)
                        lo = mid;
                    else
                        hi = mid;
                }
                var p = frame.ToBody(camPos + ray * hi - bodyAbs);
                var dir = p.Normalized();
                return dir * (field.Radius + field.Height(dir));
            }
            (t0, h0) = (t, h);
            t += Math.Clamp(h * 0.7, 0.5, 250.0);
        }
        return null;
    }

    /// <summary>Attitude d'une gare posée en <paramref name="dir"/> (repère du corps), quai au cap <paramref name="heading"/> (0 = est).</summary>
    public DQuat StationAttitude(CelestialBody body, DVec3 dir, double heading)
    {
        var frame = BodyFrame.At(body, System.Ut);
        var up = dir.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = up.Cross(east);
        var a = heading * Math.PI / 180.0;
        var x = frame.ToInertial(east * Math.Cos(a) + north * Math.Sin(a));
        var y = frame.ToInertial(up);
        return DQuat.FromBasis(x, y, x.Cross(y)).Normalized();
    }

    /// <summary>
    /// Construit une gare (pièce du catalogue avec un module « gare ») au point du sol visé ;
    /// renvoie "" ou la raison du refus. En carrière, payée en matériaux par le réseau du vaisseau actif.
    /// <paramref name="fromMap"/> : posée depuis la carte du réseau (portée de 300 km autour des gares et colonies,
    /// pas seulement 10 km autour du vaisseau).
    /// </summary>
    public string BuildStation(Part part, string name, DVec3 ground, double heading, bool fromMap = false)
    {
        if (part.Module("rail_station") is null)
            return "Cette pièce n'est pas une gare.";
        if (TechOf(part.Id) is { } tech && !Researched(tech.Id))
            return $"Il faut d'abord la recherche « {tech.Name} » (fenêtre Recherche).";
        if (!Unlocked(part))
            return $"{part.Name} n'est pas encore débloquée (contrat « {Missions.All.FirstOrDefault(c => c.Id == PartCost.UnlockedBy(part))?.Title} »).";
        var body = Vessel.RefBody;
        if ((fromMap ? OutOfMapReach(ground) : OutOfReach(ground)) is { Length: > 0 } far)
            return far;
        if (PaysColonies)
        {
            var group = ConstructionSupply();
            if (ColonyEconomy.Available(group, Resources.Materials) < part.DryMass)
                return $"Matériaux insuffisants : {part.DryMass / 1000.0:0.0} t requises.";
            ColonyEconomy.Take(group, Resources.Materials, part.DryMass);
        }
        var craft = Craft.ParseOrThrow($$"""
            {"id": "gare", "name": "Gare", "version": 2, "parts": [
              {"part": "{{part.Id}}", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1}]}
            """);
        var station = Vessel.FromCraft(craft, Catalog) ?? throw new InvalidOperationException("gare introuvable au catalogue");
        station.Name = string.IsNullOrWhiteSpace(name) ? part.Name : name.Trim();
        station.RefBody = body;
        station.Ground = GroundFor(body);
        station.Ut = System.Ut;
        station.CurrentStage = -1;
        station.Attitude = StationAttitude(body, ground, heading);
        PlaceOnGround(station, ground);
        Others.Add(station);
        StartWorksite(station);
        Log($"Gare construite : {station.Name} ({part.Name})");
        return "";
    }

    /// <summary>Fantôme de la gare en cours de pose, dessiné au point visé.</summary>
    private void AppendStationGhost(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        if (StationGhost is not { } ghost)
            return;
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        var q = StationAttitude(body, ghost.Ground, ghost.Heading);
        var up = frame.ToInertial(ghost.Ground.Normalized());
        var half = ghost.Part.Shape == "box" ? ghost.Part.SizeY * 0.5 : ghost.Part.Height * 0.5; // bas de la pièce au sol
        var center = bodyAbs + frame.ToInertial(ghost.Ground) + up * (half + 0.2);
        // Fantôme : le bâtiment tel qu'il sera posé (ou la pièce, si elle n'en a pas).
        var model = (Groundable(ghost.Part) ? PartModel.ForGround(ghost.Part, Vessel.RefBody.Id) : null) ?? PartModel.For(ghost.Part);
        VesselMesh.AddModel(scene, StationGhostProblem.Length > 0 ? model.Warning() : model, center - camPos, q, 0.0, ghost.Part.Rotation);
    }

    /// <summary>Panneaux des gares à moins de 1,5 km : nom en lettres lumineuses, à côté du quai, face à la voie.</summary>
    private void AppendStationSigns(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        foreach (var st in new[] { Vessel }.Concat(Others))
        {
            if (st.RefBody != Vessel.RefBody || !st.Landed || StationPart(st) is not { } index)
                continue;
            var part = st.Parts[index];
            var abs = (st == Vessel ? VesselPosition() : System.AbsolutePosition(st.RefBody, ut) + st.Position)
                      + st.Attitude.Rotate(part.Position - st.CenterOfMassLocal);
            if ((abs - camPos).Length() > 1_500.0)
                continue;
            // Repère du quai : X le long de la voie, Y en haut ; panneau sur le bord +Z, tourné vers la voie.
            var q = (st.Attitude * part.Rotation).Normalized();
            var foot = abs + q.Rotate(new DVec3(0.0, -part.SizeY * 0.5, part.SizeZ * 0.5 - 0.4));
            VesselMesh.AddModel(scene, PartModel.StationSign(st.Name), foot - camPos, q);
            if (CachedDepartures(st) is { Count: > 0 } lines)
                VesselMesh.AddModel(scene, PartModel.DepartureBoard(lines), foot - camPos, q);
        }
    }

    private readonly Dictionary<string, (long Stamp, List<string> Lines)> _departures = [];

    /// <summary>Tableau des départs recalculé une fois par seconde (temps réel) : les trajets coûtent.</summary>
    private List<string> CachedDepartures(Vessel station)
    {
        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
        if (_departures.TryGetValue(station.Id, out var c) && now - c.Stamp < global::System.Diagnostics.Stopwatch.Frequency)
            return c.Lines;
        var lines = Departures(station);
        _departures[station.Id] = (now, lines);
        return lines;
    }

    /// <summary>Ligne du tableau des départs : train, heure de départ (temps universel), destination, quai (0 : inconnu), retard (min), état.</summary>
    public sealed record BoardRow(Vessel Train, double Departure, string Destination, int Platform, double Delay, string Status);

    /// <summary>
    /// Départs d'une gare, du plus proche au plus lointain : les trains à quai (départ à la fin de leur arrêt),
    /// puis les navettes qui y vont ensuite (arrivée estimée par les voies, plus le temps d'arrêt), avec leur
    /// destination (l'arrêt suivant), leur quai et leur retard.
    /// </summary>
    public List<BoardRow> Board(Vessel station, int count = 5)
    {
        var rows = new List<BoardRow>();
        foreach (var (id, state) in Trains)
        {
            if (VesselById(id) is not { } train || TrackById(state.Track) is not { } track)
                continue;
            var n = state.Stops.Count;
            var delay = state.LastDelay >= 2.0 ? state.LastDelay : 0.0;
            if (StationAt(train) == station)
            {
                // À quai : vers l'arrêt suivant celui-ci (ou celui visé s'il n'y est pas arrêté pour la navette).
                var dest = !state.Auto || n == 0 ? "" : state.Stops[state.NextStop % n] == station.Id
                    ? state.Stops[(state.NextStop + 1) % n] : state.Stops[state.NextStop % n];
                // Sans navette, ou navette dont c'est le seul arrêt (retour au dépôt) : il reste là.
                var wait = state.Auto && dest != station.Id ? Math.Max(state.Dwell, 0.0) : double.PositiveInfinity;
                if (state.Auto && state.Interval > 0.0 && state.NextStop % Math.Max(n, 1) == 0)
                    wait = Math.Max(wait, state.LastDeparture + state.Interval * 60.0 - System.Ut);
                rows.Add(new BoardRow(train, System.Ut + wait, dest == station.Id ? "" : NodeName(dest), track.Platform + 1, delay,
                    state.Service is not null ? "révision" : "à quai"));
                continue;
            }
            if (!state.Auto || n == 0 || state.Service is not null || state.Stops[state.NextStop % n] != station.Id)
                continue;
            var eta = EtaTo(state, station);
            if (double.IsInfinity(eta))
                continue;
            var platform = state.Platform.TryGetValue(station.Id, out var q) ? q + 1
                : state.Route.Count > 0 && TrackById(state.Route[^1]) is { } last && (last.A == station.Id || last.B == station.Id) ? last.Platform + 1 : 0;
            var next = state.Stops[(state.NextStop + 1) % n];
            rows.Add(new BoardRow(train, System.Ut + eta + DwellTime, next == station.Id ? "" : NodeName(next), platform, delay,
                $"arrive dans {Math.Max(1.0, Math.Ceiling(eta / 60.0)):0} min"));
        }
        return [.. rows.OrderBy(r => r.Departure).Take(count)];
    }

    /// <summary>
    /// Tableau des départs en points lumineux (20 caractères) : « 14:32 CENTRALE  Q2 », ou le retard à la place
    /// du quai ; « A QUAI » pour un train arrêté sans navette. Quatre lignes au plus.
    /// </summary>
    public List<string> Departures(Vessel station)
    {
        var lines = new List<string>();
        foreach (var row in Board(station, 4))
        {
            var dest = (row.Destination.Length > 0 ? row.Destination : row.Train.Name).ToUpperInvariant();
            dest = dest.Length > 9 ? dest[..9] : dest;
            var tail = row.Delay >= 2.0 ? $"+{Math.Min(row.Delay, 99.0):0}" : row.Platform > 0 ? $"Q{row.Platform}" : "";
            lines.Add(double.IsInfinity(row.Departure)
                ? $"{(row.Train.Name.ToUpperInvariant() is var name && name.Length > 13 ? name[..13] : row.Train.Name.ToUpperInvariant()),-13} A QUAI"
                : $"{SolarSystem.UtcDate(row.Departure):HH:mm} {dest,-9} {tail}".TrimEnd());
        }
        return lines;
    }

    /// <summary>Hauteur dessinée du câble d'un ascenseur orbital (m) : au-delà, il se perd dans le ciel.</summary>
    private const double ElevatorDrawn = 20_000.0;

    /// <summary>Câble des ascenseurs orbitaux (à moins de 50 km) et leur cabine, qui grimpe ou descend avec le fret.</summary>
    private void AppendElevators(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        foreach (var v in new[] { Vessel }.Concat(Others))
        {
            if (v.RefBody != Vessel.RefBody || !v.Landed)
                continue;
            foreach (var p in v.Parts)
            {
                if (p.Module<MassDriverModule>() is not { Elevator: true } md)
                    continue;
                var abs = (v == Vessel ? VesselPosition() : System.AbsolutePosition(v.RefBody, ut) + v.Position)
                          + v.Attitude.Rotate(p.Position - v.CenterOfMassLocal);
                if ((abs - camPos).Length() > 50_000.0)
                    continue;
                var up = v.Position.Normalized();
                var q = DQuat.FromTo(DVec3.UnitY, up).Normalized();
                var top = abs + up * (p.Height * 0.5);
                VesselMesh.AddModel(scene, PartModel.ElevatorTether(ElevatorDrawn), top - camPos, q);
                VesselMesh.AddModel(scene, PartModel.ElevatorClimber(), top + up * (4.0 + md.Climber * ElevatorDrawn) - camPos, q, md.Active ? 0.4 : 0.0);
                // Cabine des passagers pendant un trajet.
                if (Trip is { } trip && trip.Anchor == v)
                    VesselMesh.AddModel(scene, PartModel.ElevatorClimber(), top + up * TripHeight(trip) - camPos, q, 0.4);
            }
        }
    }

    /// <summary>Ancrage d'ascenseur orbital posé sur le corps du vaisseau actif, et sa pièce.</summary>
    private IEnumerable<(Vessel Anchor, Part Part, MassDriverModule Lift)> ElevatorAnchors() =>
        new[] { Vessel }.Concat(Others)
            .Where(v => v.RefBody == Vessel.RefBody && v.Landed)
            .SelectMany(v => v.Parts.Select(p => (v, p, p.Module<MassDriverModule>())))
            .Where(t => t.Item3 is { Elevator: true })
            .Select(t => (t.v, t.p, t.Item3!));

    /// <summary>Colonie orbitale fondée autour du corps (le haut du câble).</summary>
    private Vessel? OrbitalColony(CelestialBody body) => Colonies.FirstOrDefault(c => !c.Landed && c.RefBody == body);

    /// <summary>
    /// Câbles des ascenseurs orbitaux vus de loin (jusqu'à 3 000 km, depuis l'orbite) : un trait
    /// jusqu'à l'altitude de la colonie orbitale (100 km sans elle), caché par la planète.
    /// </summary>
    private void AppendElevatorCables(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        foreach (var (v, p, md) in ElevatorAnchors())
        {
            var abs = (v == Vessel ? VesselPosition() : System.AbsolutePosition(v.RefBody, ut) + v.Position)
                      + v.Attitude.Rotate(p.Position - v.CenterOfMassLocal);
            if ((abs - camPos).Length() > 3_000_000.0)
                continue;
            if (scene.DepthLinesStart < 0)
                scene.DepthLinesStart = scene.LineVertexCount;
            var up = v.Position.Normalized();
            var height = OrbitalColony(v.RefBody) is { } top ? top.Position.Length() - v.Position.Length() : 100_000.0;
            var color = Apoapsis.Render.LineVertex.Rgb(200, 205, 215);
            AddSegment(abs + up * ElevatorDrawn - camPos, abs + up * height - camPos, color, scene);
            // Cabine vue de loin : une croix sur le câble.
            var cabin = abs + up * (md.Climber * height) - camPos;
            AddCross(cabin, Math.Max(200.0, (cabin).Length() * 0.004), Apoapsis.Render.LineVertex.Rgb(255, 200, 80), scene);
        }
    }

    /// <summary>Ancrage d'ascenseur à moins de 25 m de l'astronaute à pied, et la colonie orbitale où il mène.</summary>
    public (Vessel Anchor, Vessel Station)? NearbyElevator()
    {
        if (!IsEva || OrbitalColony(Vessel.RefBody) is not { } station)
            return null;
        foreach (var (v, p, _) in ElevatorAnchors())
        {
            var at = v.Position + v.Attitude.Rotate(p.Position - v.CenterOfMassLocal);
            if ((at - Vessel.Position).Length() < Math.Max(p.SizeX, p.SizeZ) * 0.5 + 25.0)
                return (v, station);
        }
        return null;
    }

    /// <summary>Trajet en cabine en cours : ancrage, colonie orbitale, sens, avancement (0 … 1).</summary>
    public sealed class CabinTrip(Vessel anchor, Vessel station, bool up)
    {
        public Vessel Anchor { get; } = anchor;
        public Vessel Station { get; } = station;
        public bool Up { get; } = up;
        public double Progress;
    }

    public CabinTrip? Trip { get; private set; }

    /// <summary>Durée d'un trajet en cabine (s de jeu à vitesse normale) : le voyage, en accéléré.</summary>
    public const double TripSeconds = 30.0;

    /// <summary>Monte en cabine jusqu'à la colonie orbitale (une place libre) : 30 s de trajet, puis à bord ; "" ou la raison.</summary>
    public string RideElevatorUp()
    {
        if (Trip is not null)
            return "Déjà en cabine.";
        if (NearbyElevator() is not { } ride)
            return "Approche-toi de l'ancrage d'un ascenseur orbital (25 m), avec une colonie orbitale fondée.";
        if (!ride.Station.Parts.Any(s => s.Crew < s.CrewCapacity))
            return $"Plus de place à bord de {ride.Station.Name}.";
        SaveBeforeRisk("la montée en cabine");
        Trip = new CabinTrip(ride.Anchor, ride.Station, up: true);
        Log($"En cabine : montée vers {ride.Station.Name}");
        return "";
    }

    /// <summary>Fait avancer le trajet en cabine ; à l'arrivée, à bord de la station ou au pied du câble.</summary>
    private void UpdateTrip(double dt)
    {
        if (Trip is not { } trip)
            return;
        trip.Progress = Math.Min(1.0, trip.Progress + dt / TripSeconds);
        if (trip.Progress < 1.0)
            return;
        Trip = null;
        var why = trip.Up ? ArriveUp(trip) : ArriveDown(trip);
        if (why.Length > 0)
            Log(why);
    }

    /// <summary>Hauteur de la cabine au-dessus du haut de l'ancrage (m) pendant le trajet (départ et arrivée en douceur).</summary>
    public double TripHeight(CabinTrip trip)
    {
        var height = trip.Station.Position.Length() - trip.Anchor.Position.Length();
        var p = trip.Progress * trip.Progress * (3.0 - 2.0 * trip.Progress);
        return 4.0 + (trip.Up ? p : 1.0 - p) * height;
    }

    /// <summary>Caméra pendant le trajet : à 9 m de la cabine, tournée vers elle et l'horizon.</summary>
    public (DVec3 Eye, DVec3 Forward, DVec3 Up)? TripView()
    {
        if (Trip is not { } trip || ElevatorAnchors().FirstOrDefault(a => a.Anchor == trip.Anchor) is not ({ } anchor, { } part, _))
            return null;
        var ut = System.Ut;
        var up = anchor.Position.Normalized();
        var abs = System.AbsolutePosition(anchor.RefBody, ut) + anchor.Position + anchor.Attitude.Rotate(part.Position - anchor.CenterOfMassLocal);
        var cabin = abs + up * (part.Height * 0.5 + TripHeight(trip));
        var side = up.AnyPerpendicular().Normalized();
        var eye = cabin + side * 9.0 + up * 2.0;
        var forward = (cabin - eye).Normalized();
        var camUp = (up - forward * up.Dot(forward)).Normalized();
        return (eye, forward, camUp);
    }

    private string ArriveUp(CabinTrip trip)
    {
        var ride = (Anchor: trip.Anchor, Station: trip.Station);
        if (ride.Station.Parts.FirstOrDefault(s => s.Crew < s.CrewCapacity) is not { } seat)
            return $"Plus de place à bord de {ride.Station.Name} : la cabine redescend.";
        seat.Crew++;
        Others.Remove(ride.Station);
        Vessel = ride.Station;
        Target = null;
        Log($"Montée en cabine le long du câble : arrivée à {ride.Station.Name} ({(ride.Station.Position.Length() - ride.Station.RefBody.Radius) / 1000.0:0} km)");
        return "";
    }

    /// <summary>Descend par le câble : 30 s de trajet, puis un astronaute de la colonie orbitale sort au pied de l'ancrage ; "" ou la raison.</summary>
    public string RideElevatorDown()
    {
        var station = Vessel;
        if (Trip is not null)
            return "Déjà en cabine.";
        if (IsEva || station.Landed || OrbitalColony(station.RefBody) != station)
            return "Il faut être à bord de la colonie orbitale.";
        if (ElevatorAnchors().FirstOrDefault() is not ({ } anchor, _, _))
            return "Aucun ascenseur orbital posé sous la station.";
        if (!station.Parts.Any(p => p.Crew > 0))
            return "Personne à bord pour descendre.";
        Trip = new CabinTrip(anchor, station, up: false);
        Log($"En cabine : descente vers {anchor.Name}");
        return "";
    }

    private string ArriveDown(CabinTrip trip)
    {
        var station = trip.Station;
        var anchor = trip.Anchor;
        if (ElevatorAnchors().FirstOrDefault(a => a.Anchor == anchor) is not (_, { } part, _))
            return "L'ancrage a disparu.";
        if (station.Parts.FirstOrDefault(p => p.Crew > 0) is not { } cabin)
            return "Personne à bord pour descendre.";
        if (Vessel != station)
        {
            Others.Remove(station);
            Others.Add(Vessel);
            Vessel = station;
        }
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "astronaute");
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } eva)
            return "Astronaute introuvable.";
        var at = anchor.Position + anchor.Attitude.Rotate(part.Position - anchor.CenterOfMassLocal);
        var up = anchor.Position.Normalized();
        var side = up.AnyPerpendicular().Normalized();
        (eva.Name, eva.RefBody, eva.Ground, eva.Ut, eva.CurrentStage) = ("Astronaute", anchor.RefBody, GroundFor(anchor.RefBody), anchor.Ut, -1);
        cabin.Crew--;
        Others.Add(station);
        Vessel = eva;
        PlaceOnGround(eva, BodyFrame.At(anchor.RefBody, System.Ut).ToBody(at + side * (Math.Max(part.SizeX, part.SizeZ) * 0.5 + 3.0)).Normalized());
        eva.Attitude = DQuat.FromTo(DVec3.UnitY, eva.Position.Normalized());
        Log($"Descente en cabine depuis {station.Name} : arrivée au pied de {anchor.Name}");
        return "";
    }

    /// <summary>Le vaisseau a des projecteurs : gare, cœur de colonie fondée, foreuse, usine, ou locomotive (phares).</summary>
    public static bool HasColonyLights(Vessel v) => v.Parts.Any(p =>
        p.Module("rail_station") is not null || p.Module<ColonyCoreModule>() is { Founded: true }
        || p.Module<DrillModule>() is not null || p.Module<ConverterModule>() is not null || p.Module<TrainModule>() is not null);

    /// <summary>
    /// Projecteurs des colonies la nuit : une lampe à 20 m au-dessus de chaque installation éclairée
    /// à moins de 3 km de la caméra (les plus proches d'abord, au plus <see cref="Apoapsis.Render.SceneView.MaxLights"/>) ;
    /// elles éclairent le sol et les modules en plus des projecteurs du pas de tir.
    /// </summary>
    private void ColonyLights(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut, double km)
    {
        // Lampe : distance (priorité), position, puissance, faisceau (axe × portée en m, cosinus du demi-angle ; nul : partout).
        var lamps = new List<(double Distance, DVec3 At, double Power, DVec3 Beam, double Cos)>();
        foreach (var v in new[] { Vessel }.Concat(Others))
        {
            if (v.RefBody != Vessel.RefBody || !v.Landed || !HasColonyLights(v))
                continue;
            var abs = System.AbsolutePosition(v.RefBody, ut) + v.Position;
            var distance = (abs - camPos).Length();
            if (distance > 3_000.0)
                continue;
            var up = v.Position.Normalized();
            var night = NightAt(up, abs);
            if (night <= 0.0)
                continue;
            lamps.Add((distance, abs + up * 20.0, 0.8 * night, DVec3.Zero, 0.0));
        }
        // Projecteurs (pièces « light ») allumés : un faisceau depuis chacun, dans son axe (+Y de la pièce), de la portée
        // et de l'ouverture de la pièce, sur tout vaisseau proche, posé ou en route (rover qui roule de nuit).
        foreach (var v in new[] { Vessel }.Concat(Others))
        {
            if (v.RefBody != Vessel.RefBody || !v.LightsOn)
                continue;
            var abs = v == Vessel ? VesselPosition() : System.AbsolutePosition(v.RefBody, ut) + v.Position;
            if ((abs - camPos).Length() > 3_000.0)
                continue;
            var night = NightAt(v.Position.Normalized(), abs);
            if (night <= 0.0)
                continue;
            foreach (var p in v.Parts)
            {
                if (p.Module<LightModule>() is not { } light)
                    continue;
                var at = abs + v.Attitude.Rotate(p.Position - v.CenterOfMassLocal);
                var beam = v.Attitude.Rotate(p.Rotation.Rotate(DVec3.UnitY));
                lamps.Add(((at - camPos).Length() - 50.0, at + beam * 0.4, 1.6 * night, beam * light.Range,
                    Math.Cos(light.Angle * 0.5 * Math.PI / 180.0))); // un peu prioritaires
            }
        }
        // Lampe frontale de l'astronaute à pied, la nuit : 2 m devant lui, à hauteur de poitrine (prioritaire).
        if (OnFoot)
        {
            var abs = VesselPosition();
            var up = Vessel.Position.Normalized();
            var night = NightAt(up, abs);
            if (night > 0.0)
            {
                var face = Vessel.Attitude.Rotate(DVec3.UnitZ);
                face = (face - up * face.Dot(up)).Normalized();
                lamps.Add((-1.0, abs + face * 2.0 + up * 0.4, 0.9 * night, DVec3.Zero, 0.0));
            }
        }
        // Lampes des tunnels proches de la caméra (allumées jour et nuit : il fait noir dedans).
        var frame = BodyFrame.At(Vessel.RefBody, ut);
        var bodyAbs = System.AbsolutePosition(Vessel.RefBody, ut);
        var camBody = frame.ToBody(camPos - bodyAbs);
        foreach (var t in Tracks.Where(t => t.Graded && t.Body == Vessel.RefBody.Id))
            foreach (var lamp in TunnelLamps(t))
                if ((lamp - camBody).Length() is var d && d < 120.0)
                    lamps.Add((d, bodyAbs + frame.ToInertial(lamp), 0.35, DVec3.Zero, 0.0));
        foreach (var (_, at, power, beam, cos) in lamps.OrderBy(l => l.Distance).Take(Apoapsis.Render.SceneView.MaxLights))
        {
            var lamp = (at - camPos) * km;
            var axis = beam * 0.001; // m → km
            scene.AddLight(new global::System.Numerics.Vector3((float)lamp.X, (float)lamp.Y, (float)lamp.Z), (float)power,
                new global::System.Numerics.Vector4((float)axis.X, (float)axis.Y, (float)axis.Z, (float)cos));
        }
    }

    /// <summary>
    /// Fenêtres des colonies la nuit (2 km autour de la caméra) : bâtiments au sol, modules habités et dômes
    /// éclairés en lumière chaude quand la colonie a du courant, en rouge de secours
    /// (qui palpite) quand il manque ; éteintes le jour, sans équipage ou en chantier.
    /// </summary>
    private void AppendColonyWindows(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        var bodyAbs = System.AbsolutePosition(Vessel.RefBody, ut);
        foreach (var v in new[] { Vessel }.Concat(Others))
        {
            if (v.RefBody != Vessel.RefBody || !v.Landed || v.IsDebris || UnderConstruction(v) || IsEva && v == Vessel)
                continue;
            var abs = bodyAbs + v.Position;
            if ((abs - camPos).Length() > 2_000.0)
                continue;
            var night = NightAt(v.Position.Normalized(), abs);
            if (night < 0.15)
                continue;
            var crewed = LifeSupport.Crew(v) > 0;
            var powered = MachinesPowered(v);
            // Courant coupé : secours rouge qui palpite (une seconde sur deux plus sombre).
            if (!powered && Environment.TickCount64 / 700 % 2 == 0)
                continue;
            var com = v.CenterOfMassLocal;
            foreach (var p in v.Parts)
            {
                // Bâtiment au sol : son éclairage (fenêtres, lampes) allumé, ou rouge de secours sans courant.
                if (PartModel.BuildingOf(v, p) is { } building)
                {
                    if ((powered ? building.Lit : building.LitRed) is { } lights)
                        VesselMesh.AddModel(scene, lights, abs + v.Attitude.Rotate(p.Position - com) - camPos, v.Attitude * p.Rotation);
                    continue;
                }
                if (!(crewed && p.CrewCapacity > 0) && p.Module("dome") is null || p.Module("rail_station") is not null)
                    continue;
                var box = p.Shape == "box";
                var model = PartModel.Windows(box ? p.SizeX * 0.5 : p.MaxRadius, box ? p.SizeZ * 0.5 : 0.0, box, powered ? 0 : 1);
                var center = abs + v.Attitude.Rotate(p.Position - com) - camPos;
                VesselMesh.AddModel(scene, model, center, v.Attitude * p.Rotation);
            }
        }
    }

    /// <summary>
    /// Réseau qui paie les constructions en carrière : celui du vaisseau actif, ou, pour un
    /// astronaute à pied, celui de la colonie posée la plus proche (500 m au plus).
    /// </summary>
    public IReadOnlyList<Vessel> ConstructionSupply()
    {
        if (!IsEva)
            return NetworkOf(Vessel, LinkKind.Pipe);
        var nearest = Others.Where(o => o.Landed && !o.IsDebris && o.RefBody == Vessel.RefBody
                                        && o.Parts.Any(p => p.Module<StorageModule>() is not null))
            .OrderBy(o => (o.Position - Vessel.Position).Length())
            .FirstOrDefault(o => (o.Position - Vessel.Position).Length() < 500.0);
        return nearest is null ? [Vessel] : NetworkOf(nearest, LinkKind.Pipe);
    }
}
