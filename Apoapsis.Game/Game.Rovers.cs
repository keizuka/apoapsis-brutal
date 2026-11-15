using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Rovers automatiques : un rover à foreuse et benne part miner au point choisi sur la carte des
/// gisements, fore jusqu'à remplir sa benne (6 h au plus), rentre à la colonie la plus proche, y
/// décharge et recommence. Pendant la mission il roule sans physique (comme un train), au ras du
/// relief, même quand on ne le pilote pas.
/// </summary>
public sealed partial class Game
{
    public enum RoverPhase { Outbound, Mining, Returning, Unloading }

    /// <summary>Mission d'un rover : site de forage (repère du corps), colonie de retour, phase, début de la phase.</summary>
    public sealed class RoverJob
    {
        public DVec3 Site;
        public string Home = "";
        public RoverPhase Phase;
        public double Since;
        public int Loads;
        public string State = "";
    }

    /// <summary>Vitesse d'un rover en mission (m/s).</summary>
    public const double RoverSpeed = 6.0;

    public Dictionary<string, RoverJob> RoverJobs { get; } = [];

    public bool OnRoverJob(Vessel v) => RoverJobs.ContainsKey(v.Id);

    /// <summary>Le vaisseau peut miner seul : roues, foreuse et stockage de brut.</summary>
    public static bool CanMine(Vessel v) =>
        v.Parts.Any(p => p.Module<WheelModule>() is not null) && v.Parts.Any(p => p.Module<DrillModule>() is not null)
        && v.Parts.Any(p => p.Module<StorageModule>() is { Kind: "brut" });

    /// <summary>Lance la mission vers le point <paramref name="site"/> (repère du corps) ; "" ou la raison du refus.</summary>
    public string StartRoverJob(Vessel rover, DVec3 site)
    {
        if (!CanMine(rover))
            return "Il faut un rover à roues avec une foreuse et une benne.";
        if (!Researched("automatisation"))
            return "Il faut d'abord la recherche « Automatisation » (fenêtre Recherche).";
        if (!rover.Landed)
            return "Le rover doit être posé.";
        var here = BodyFrame.At(rover.RefBody, System.Ut).ToBody(rover.Position);
        var home = Colonies.Where(c => c != rover && c.RefBody == rover.RefBody && c.Landed)
            .OrderBy(c => (BodyFrame.At(c.RefBody, System.Ut).ToBody(c.Position) - here).Length()).FirstOrDefault();
        if (home is null)
            return "Il faut une colonie fondée posée où rapporter le minerai.";
        var distance = Math.Acos(Math.Clamp(here.Normalized().Dot(site.Normalized()), -1.0, 1.0)) * rover.RefBody.Radius;
        if (distance > 50_000.0)
            return $"Site trop loin : {distance / 1000.0:0} km (50 km au plus).";
        RoverJobs[rover.Id] = new RoverJob { Site = site, Home = home.Id, Phase = RoverPhase.Outbound, Since = System.Ut };
        Log($"{rover.Name} part miner à {distance / 1000.0:0.0} km ; retour à {home.Name}");
        return "";
    }

    public void StopRoverJob(Vessel rover)
    {
        if (RoverJobs.Remove(rover.Id))
            Log($"{rover.Name} : mission arrêtée");
    }

    /// <summary>Missions des rovers : trajets au ras du sol, forage, déchargement.</summary>
    private void UpdateRovers(double delta)
    {
        if (RoverJobs.Count == 0 || delta <= 0.0)
            return;
        foreach (var (id, job) in RoverJobs.ToList())
        {
            if (VesselById(id) is not { } rover || VesselById(job.Home) is not { } home)
            {
                RoverJobs.Remove(id);
                continue;
            }
            var frame = BodyFrame.At(rover.RefBody, System.Ut);
            var here = frame.ToBody(rover.Position);
            var homeAt = frame.ToBody(home.Position);
            switch (job.Phase)
            {
                case RoverPhase.Outbound:
                    if (Drive(rover, here, job.Site, delta, 15.0))
                        (job.Phase, job.Since) = (RoverPhase.Mining, System.Ut);
                    job.State = $"vers le site : {Arc(here, job.Site) / 1000.0:0.0} km";
                    break;
                case RoverPhase.Mining:
                    var full = ColonyEconomy.Space([rover], Resources.Regolith) < 50.0;
                    job.State = $"forage : benne {(1.0 - ColonyEconomy.Space([rover], Resources.Regolith) / Math.Max(Capacity(rover), 1.0)) * 100.0:0} %";
                    if (full || System.Ut - job.Since > 6.0 * 3600.0)
                        (job.Phase, job.Since) = (RoverPhase.Returning, System.Ut);
                    break;
                case RoverPhase.Returning:
                    if (Drive(rover, here, homeAt, delta, 40.0 + home.BoundingRadius))
                        (job.Phase, job.Since) = (RoverPhase.Unloading, System.Ut);
                    job.State = $"retour à {home.Name} : {Arc(here, homeAt) / 1000.0:0.0} km";
                    break;
                case RoverPhase.Unloading:
                    var group = NetworkOf(home, LinkKind.Pipe);
                    var unloaded = 0.0;
                    foreach (var r in Resources.Raw)
                    {
                        var put = ColonyEconomy.Add(group, r, ColonyEconomy.Available([rover], r));
                        ColonyEconomy.Take([rover], r, put);
                        Delivered(group, r, put);
                        unloaded += put;
                    }
                    rover.Rebuild();
                    foreach (var g in group)
                        g.Rebuild();
                    job.Loads++;
                    Log($"{rover.Name} : {unloaded / 1000.0:0.0} t déchargées à {home.Name}");
                    (job.Phase, job.Since) = (RoverPhase.Outbound, System.Ut);
                    break;
            }
        }
    }

    private double Arc(DVec3 a, DVec3 b) =>
        Math.Acos(Math.Clamp(a.Normalized().Dot(b.Normalized()), -1.0, 1.0)) * Vessel.RefBody.Radius;

    private static double Capacity(Vessel v) =>
        v.Parts.Select(p => p.Module<StorageModule>()).OfType<StorageModule>().Where(s => s.Kind == "brut").Sum(s => s.Capacity);

    /// <summary>
    /// Avance le rover vers <paramref name="goal"/> au ras du sol (avant vers le but, roues sur le
    /// terrain) ; vrai une fois à moins de <paramref name="arrive"/> m.
    /// </summary>
    private bool Drive(Vessel rover, DVec3 here, DVec3 goal, double delta, double arrive)
    {
        var distance = Arc(here, goal);
        var body = rover.RefBody;
        var frame = BodyFrame.At(body, System.Ut);
        var up = here.Normalized();
        var toward = goal.Normalized() - up * up.Dot(goal.Normalized());
        if (toward.LengthSquared() < 1e-18)
            return true;
        toward = toward.Normalized();
        var step = Math.Min(RoverSpeed * StormSpeedFactor(rover.RefBody) * delta, Math.Max(distance - arrive * 0.5, 0.0));
        var dir = (up + toward * (step / body.Radius)).Normalized();
        var field = GroundFor(body)?.Field;
        var ground = field is null ? body.Radius : field.Radius + field.Height(dir);
        // Rover du hangar : +Y vers l'avant, +Z vers le haut ; roues au sol.
        var forward = frame.ToInertial(toward);
        var upI = frame.ToInertial(dir);
        rover.Attitude = DQuat.FromBasis(forward.Cross(upI), forward, upI).Normalized();
        var (bottom, _) = Extent(rover, DVec3.UnitZ);
        rover.Position = upI * (ground - bottom + 0.6);
        rover.Velocity = Vessel.SurfaceVelocity(body, rover.Position) + forward * (step / Math.Max(delta, 1e-6));
        rover.AngularVelocity = DVec3.Zero;
        rover.RestoreGroundState(landed: true, crashed: false);
        return distance - step <= arrive;
    }
}

/// <summary>
/// Catapultes électromagnétiques : chaque pas, le fret produit au sol (sans y être consommé) part
/// vers la colonie orbitale fondée autour du même corps, dans la limite du débit et de la place.
/// </summary>
public sealed partial class Game
{
    /// <summary>Latitude maximale d'un ascenseur orbital (°) : le câble doit tenir à l'aplomb d'une orbite équatoriale.</summary>
    public const double ElevatorLatitude = 10.0;

    /// <summary>Durée d'un aller de la cabine de l'ascenseur (s) ; le dessin la fait grimper au fil du fret.</summary>
    public const double ElevatorTrip = 3600.0;

    private void UpdateMassDrivers(double delta)
    {
        foreach (var v in Fleet())
        {
            foreach (var md in v.Parts.Select(p => p.Module<MassDriverModule>()).OfType<MassDriverModule>())
            {
                md.Active = false;
                if (!md.On)
                    continue;
                if (md.Elevator)
                {
                    if (!v.Landed)
                    {
                        md.State = "doit être posé";
                        continue;
                    }
                    var latitude = Math.Asin(Math.Clamp(BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position).Normalized().Y, -1.0, 1.0)) * 180.0 / Math.PI;
                    if (Math.Abs(latitude) > ElevatorLatitude)
                    {
                        md.State = $"trop loin de l'équateur ({Math.Abs(latitude):0.0}°, {ElevatorLatitude:0}° au plus)";
                        continue;
                    }
                }
                else if (v.Landed == md.Down)
                {
                    md.State = md.Down ? "doit être en orbite" : "pas au sol";
                    continue;
                }
                // Autre bout : la colonie orbitale (catapulte, ascenseur) ou la colonie posée la plus proche (capsules de rentrée).
                var station = md.Down && !md.Elevator
                    ? Colonies.Where(c => c.Landed && c.RefBody == v.RefBody).OrderBy(c => (c.Position - v.Position).Length()).FirstOrDefault()
                    : Colonies.FirstOrDefault(c => !c.Landed && c.RefBody == v.RefBody);
                if (station is null)
                {
                    md.State = md.Down && !md.Elevator ? "aucune colonie fondée au sol" : "aucune colonie orbitale fondée";
                    continue;
                }
                if (!MachinesPowered(v))
                {
                    md.State = "pas de courant";
                    continue;
                }
                // Ascenseur qui descend : la station charge, le sol reçoit.
                var reversed = md.Elevator && md.Down;
                var ground = NetworkOf(reversed ? station : v, LinkKind.Pipe);
                var orbit = NetworkOf(reversed ? v : station, LinkKind.Pipe);
                var (_, load) = StationRoles(reversed ? station : v, null);
                var budget = md.Rate * delta;
                var sent = 0.0;
                foreach (var r in Resources.All.Where(load.Contains))
                {
                    var amount = Math.Min(budget - sent, Math.Min(ColonyEconomy.Available(ground, r), ColonyEconomy.Space(orbit, r)));
                    if (amount <= 0.01)
                        continue;
                    ColonyEconomy.Take(ground, r, amount);
                    ColonyEconomy.Add(orbit, r, amount);
                    Delivered(orbit, r, amount);
                    sent += amount;
                }
                md.Active = sent > 0.0;
                md.Sent += sent;
                if (md.Active && md.Elevator)
                    md.Climber = ((md.Climber + (md.Down ? -1.0 : 1.0) * delta / ElevatorTrip) % 1.0 + 1.0) % 1.0;
                var target = reversed ? v.Name : station.Name;
                md.State = sent > 0.0 ? $"{sent / delta * 3600.0:0} kg/h vers {target}" : reversed ? $"rien à descendre de {station.Name}" : $"rien à envoyer à {station.Name}";
                if (sent > 0.0)
                {
                    foreach (var g in ground.Concat(orbit))
                        g.Rebuild();
                }
            }
        }
    }
}
