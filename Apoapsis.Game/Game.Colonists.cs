using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Colons des colonies fondées : moral (place, réserves de vie, loisirs, courant), métiers (un colon
/// par foreuse ou usine allumée, deux pour un réacteur à fusion), rendement des machines qui en
/// découle, et croissance (un colon arrive de la Terre tous les 7 jours quand tout va bien).
/// </summary>
public sealed partial class Game
{
    /// <summary>État d'une colonie : moral, effectif, métiers, détail du moral, dernière arrivée.</summary>
    public sealed class ColonyLife
    {
        public double Morale = -1.0;
        public double Staffing = 1.0;
        public int Crew, Seats, Miners, MinersNeeded, Engineers, EngineersNeeded;
        /// <summary>Dômes d'habitat de la colonie (reliés par tuyaux ou couloirs) ; deux ou plus : une ville.</summary>
        public int Domes;
        public bool City => Domes >= 2;
        public double LastArrival = double.NegativeInfinity;
        public string Detail = "";
        public double Efficiency => Staffing * (0.6 + 0.4 * Math.Max(Morale, 0.0));
    }

    public Dictionary<string, ColonyLife> Life { get; } = [];

    public const double ArrivalPeriod = 7.0 * 86400.0;

    /// <summary>Rendement des machines d'un vaisseau : celui de sa colonie fondée, 1 ailleurs (avant-postes automatisés).</summary>
    public double MachineEfficiency(Vessel v)
    {
        foreach (var (id, life) in Life)
            if (VesselById(id) is { } colony && (colony == v || NetworkOf(colony, LinkKind.Pipe).Contains(v)))
                return life.Efficiency;
        return 1.0;
    }

    private double _lifeClock;

    /// <summary>Moral, métiers et arrivées, recalculés toutes les heures de jeu.</summary>
    private void UpdateColonists(double delta)
    {
        _lifeClock -= delta;
        if (_lifeClock > 0.0)
            return;
        var elapsed = 3600.0 - _lifeClock;
        _lifeClock = 3600.0;
        foreach (var colony in Colonies.ToList())
        {
            if (!Life.TryGetValue(colony.Id, out var life))
                Life[colony.Id] = life = new ColonyLife();
            // La colonie : ses modules reliés par tuyaux, et ceux reliés par couloirs (une ville de dômes).
            var group = NetworkOf(colony, LinkKind.Pipe).Union(NetworkOf(colony, LinkKind.Corridor)).ToList();
            var parts = group.SelectMany(v => v.Parts).ToList();
            life.Domes = parts.Count(p => p.Module("dome") is not null);
            life.Crew = group.Sum(LifeSupport.Crew);
            life.Seats = group.Sum(v => v.Parts.Sum(p => p.CrewCapacity));

            // Métiers : mineurs aux foreuses, ingénieurs aux usines (deux au réacteur à fusion).
            life.MinersNeeded = parts.Count(p => p.Module<DrillModule>() is { On: true });
            life.EngineersNeeded = parts.Sum(p => p.Module<ConverterModule>() is { On: true } c ? (c.PowerOutput >= 1e6 ? 2 : 1) : 0);
            var needed = life.MinersNeeded + life.EngineersNeeded;
            life.Engineers = Math.Min(life.EngineersNeeded, life.Crew);
            life.Miners = Math.Min(life.MinersNeeded, life.Crew - life.Engineers);
            life.Staffing = needed == 0 ? 1.0 : (double)(life.Miners + life.Engineers) / needed;

            // Moral : place, réserves de vie, loisirs, courant.
            var crowding = life.Seats > 0 ? (double)life.Crew / life.Seats : 1.0;
            var space = crowding <= 0.8 ? 1.0 : Math.Max(0.0, 1.0 - (crowding - 0.8) * 2.5);
            var days = group.Where(v => LifeSupport.Crew(v) > 0).Select(LifeSupport.DaysLeft).DefaultIfEmpty(double.PositiveInfinity).Min();
            var supplies = Math.Clamp(days / 7.0, 0.0, 1.0);
            var greenhouse = parts.Any(p => p.Id == "serre_s1");
            var hall = parts.Any(p => p.Module("rail_station") is not null && p.Options.GetValueOrDefault("batiment") >= 2);
            var dome = parts.Any(p => p.Module("dome") is not null);
            var leisure = Math.Min(1.0, 0.5 + (greenhouse ? 0.25 : 0.0) + (hall ? 0.25 : 0.0) + (dome ? 0.5 : 0.0));
            // Éruption solaire : sans dôme, les colons restent confinés dans les modules.
            var shelter = parts.Any(p => p.Module("shelter") is not null);
            if (!dome && !shelter && Exposed(colony.RefBody) && FlareWindow(System.Ut) is { } flare && System.Ut >= flare.Start && System.Ut <= flare.End)
                leisure *= 0.3;
            var power = MachinesPowered(colony) ? 1.0 : 0.5;
            var target = 0.35 * space + 0.35 * supplies + 0.2 * leisure + 0.1 * power;
            life.Morale = life.Morale < 0.0 ? target : life.Morale + (target - life.Morale) * Math.Min(1.0, 0.1 * elapsed / 3600.0);
            life.Detail = $"place {space * 100.0:0} %, réserves {supplies * 100.0:0} %, loisirs {leisure * 100.0:0} %, courant {power * 100.0:0} %";

            // Arrivées : un colon de la Terre tous les 7 jours si le moral est bon et qu'il y a place et vivres.
            if (double.IsNegativeInfinity(life.LastArrival))
                life.LastArrival = System.Ut;
            var food = ColonyEconomy.Available(group, Resources.Food) + LifeSupport.Modules(colony).Sum(m => m.Food);
            if (life.Morale >= 0.7 && life.Seats > life.Crew && food >= (life.Crew + 1) * LifeSupport.FoodPerDay * 30.0
                && System.Ut - life.LastArrival >= (life.City ? ArrivalPeriod * 0.5 : ArrivalPeriod))
            {
                var seat = group.SelectMany(v => v.Parts).FirstOrDefault(p => p.CrewCapacity > p.Crew && p.Module<CommandModule>() is not null)
                           ?? group.SelectMany(v => v.Parts).FirstOrDefault(p => p.CrewCapacity > p.Crew);
                if (seat is not null)
                {
                    seat.Crew++;
                    life.LastArrival = System.Ut;
                    Log($"Un colon arrive à {colony.Name} ({life.Crew + 1} {(life.City ? "habitants" : "colons")})");
                }
            }
        }
    }
}
