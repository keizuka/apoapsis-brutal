namespace Apoapsis.Core;

/// <summary>
/// Réserves de vie d'un poste habité (kg) : oxygène, eau, vivres, et capacité des
/// cartouches de CO2 (hydroxyde de lithium). Ajoutées d'office aux pièces habitées
/// (« life_support_days » jours par place, 14 par défaut).
/// </summary>
public sealed class LifeSupportModule : PartModule
{
    public override string Type => "life_support";

    public double Oxygen, Water, Food, Co2;
    public double OxygenCapacity, WaterCapacity, FoodCapacity, Co2Capacity;

    public static LifeSupportModule ForDays(double personDays)
    {
        var m = new LifeSupportModule
        {
            OxygenCapacity = personDays * LifeSupport.OxygenPerDay,
            WaterCapacity = personDays * LifeSupport.WaterPerDay,
            FoodCapacity = personDays * LifeSupport.FoodPerDay,
            Co2Capacity = personDays * LifeSupport.Co2PerDay,
        };
        m.Oxygen = m.OxygenCapacity;
        m.Water = m.WaterCapacity;
        m.Food = m.FoodCapacity;
        return m;
    }

    public override double ExtraMass => Oxygen + Water + Food + Co2;

    public override string Status() => $"O2 {Oxygen:0} kg, eau {Water:0} kg, vivres {Food:0} kg, CO2 {Co2 / Math.Max(Co2Capacity, 1e-9) * 100.0:0} %";

    public override PartModule Clone() => (LifeSupportModule)MemberwiseClone();
}

/// <summary>
/// Recycleur (ECLSS de l'ISS) : récupère l'eau (urine, condensation) et refait de
/// l'oxygène à partir du CO2 ; il consomme du courant et ne tourne qu'alimenté.
/// </summary>
public sealed class RecyclerModule : PartModule
{
    public override string Type => "recycler";

    public double WaterRecovery = 0.9;
    public double OxygenRecovery = 0.5;
    public double Power = 1500.0;

    public override PartModule Clone() => (RecyclerModule)MemberwiseClone();
}

/// <summary>
/// Consommation de l'équipage (par astronaute et par jour, d'après la NASA) : 0,84 kg
/// d'oxygène, 3 kg d'eau, 1,5 kg de vivres ; 1 kg de CO2 rejeté. Un recycleur alimenté
/// réduit les besoins en eau et en oxygène et absorbe le CO2 ; sinon le CO2 remplit les
/// cartouches. Les réserves se complètent depuis les réservoirs du vaisseau (eau,
/// oxygène, vivres des colonies). Sans oxygène (ou CO2 saturé) l'équipage meurt en
/// 10 minutes, sans eau en 3 jours, sans vivres en 20 jours.
/// </summary>
public static class LifeSupport
{
    public const double OxygenPerDay = 0.84, WaterPerDay = 3.0, FoodPerDay = 1.5, Co2PerDay = 1.0;
    public const double OxygenLimit = 600.0, WaterLimit = 3.0 * 86400.0, FoodLimit = 20.0 * 86400.0;

    public static int Crew(Vessel v) => v.Parts.Where(p => p.Id != "astronaute").Sum(p => p.Crew);

    public static IEnumerable<LifeSupportModule> Modules(Vessel v) =>
        v.Parts.Select(p => p.Module<LifeSupportModule>()).OfType<LifeSupportModule>();

    public static bool Recycling(Vessel v) =>
        v.Parts.Any(p => p.Module<RecyclerModule>() is not null) && Electric.Powered(v);

    /// <summary>Jours de réserve restants (minimum d'oxygène, eau, vivres ; CO2 compris).</summary>
    public static double DaysLeft(Vessel v)
    {
        var crew = Crew(v);
        if (crew == 0)
            return double.PositiveInfinity;
        var (o2, water, food) = NetPerDay(v, crew);
        var mods = Modules(v).ToList();
        var days = Math.Min(Math.Min(Days(mods.Sum(m => m.Oxygen) + Stock(v, Resources.Oxygen), o2),
                Days(mods.Sum(m => m.Water) + Stock(v, Resources.Water), water)),
            Days(mods.Sum(m => m.Food) + Stock(v, Resources.Food), food));
        if (!Recycling(v))
            days = Math.Min(days, Days(mods.Sum(m => m.Co2Capacity - m.Co2), crew * Co2PerDay));
        return days;
    }

    private static double Days(double kg, double perDay) => perDay <= 0.0 ? double.PositiveInfinity : kg / perDay;

    private static double Stock(Vessel v, string resource) =>
        v.Parts.Select(p => p.Module<StorageModule>()).OfType<StorageModule>().Sum(s => s.Contents.GetValueOrDefault(resource));

    private static (double O2, double Water, double Food) NetPerDay(Vessel v, int crew)
    {
        var r = v.Parts.Select(p => p.Module<RecyclerModule>()).OfType<RecyclerModule>().FirstOrDefault();
        var on = r is not null && Electric.Powered(v);
        return (crew * OxygenPerDay * (on ? 1.0 - r!.OxygenRecovery : 1.0),
            crew * WaterPerDay * (on ? 1.0 - r!.WaterRecovery : 1.0),
            crew * FoodPerDay);
    }

    /// <summary>Avance de <paramref name="dt"/> s (temps simulé).</summary>
    public static void Step(Vessel v, double dt)
    {
        var crew = Crew(v);
        if (crew == 0 || dt <= 0.0)
            return;
        var mods = Modules(v).ToList();
        if (mods.Count == 0)
            return;
        var (o2, water, food) = NetPerDay(v, crew);
        var day = dt / 86400.0;

        // Les réservoirs du vaisseau complètent d'abord les réserves.
        foreach (var m in mods)
        {
            m.Oxygen += ColonyEconomy.Take(v, Resources.Oxygen, Math.Max(m.OxygenCapacity - m.Oxygen, 0.0));
            m.Water += ColonyEconomy.Take(v, Resources.Water, Math.Max(m.WaterCapacity - m.Water, 0.0));
            m.Food += ColonyEconomy.Take(v, Resources.Food, Math.Max(m.FoodCapacity - m.Food, 0.0));
        }

        var lackO2 = !Draw(mods, m => m.Oxygen, (m, x) => m.Oxygen = x, o2 * day);
        var lackWater = !Draw(mods, m => m.Water, (m, x) => m.Water = x, water * day);
        var lackFood = !Draw(mods, m => m.Food, (m, x) => m.Food = x, food * day);
        if (Recycling(v))
            foreach (var m in mods)
                m.Co2 = Math.Max(m.Co2 - Co2PerDay * crew * day, 0.0);
        else
        {
            var co2 = crew * Co2PerDay * day;
            foreach (var m in mods)
            {
                var put = Math.Min(co2, Math.Max(m.Co2Capacity - m.Co2, 0.0));
                m.Co2 += put;
                co2 -= put;
            }
            lackO2 |= co2 > 1e-9; // cartouches saturées : l'air devient toxique
        }

        v.NoOxygenTime = lackO2 ? v.NoOxygenTime + dt : 0.0;
        v.NoWaterTime = lackWater ? v.NoWaterTime + dt : 0.0;
        v.NoFoodTime = lackFood ? v.NoFoodTime + dt : 0.0;
        var cause = v.NoOxygenTime > OxygenLimit ? "plus d'air respirable"
            : v.NoWaterTime > WaterLimit ? "plus d'eau"
            : v.NoFoodTime > FoodLimit ? "plus de vivres" : null;
        if (cause is null)
            return;
        foreach (var p in v.Parts.Where(p => p.Id != "astronaute"))
            p.Crew = 0;
        v.Events.Add($"L'équipage de {v.Name} est mort : {cause}");
    }

    private static bool Draw(List<LifeSupportModule> mods, Func<LifeSupportModule, double> get, Action<LifeSupportModule, double> set, double amount)
    {
        foreach (var m in mods)
        {
            var take = Math.Min(amount, get(m));
            set(m, get(m) - take);
            amount -= take;
        }
        return amount <= 1e-12;
    }
}
