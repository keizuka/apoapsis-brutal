namespace Apoapsis.Core;

/// <summary>
/// Prix d'une pièce (crédits) et contrat qui la débloque, pour le mode carrière.
/// Sans « cost » dans son JSON, le prix découle de la pièce : masse sèche, poussée,
/// ergols, places, équipements. Le palier suit le prix : petites pièces d'emblée,
/// puis débloquées par les contrats « saut », « karman », « orbite » et « lune_survol ».
/// Les pièces perso (éditeurs) coûtent 25 % de plus et arrivent au plus tôt avec « saut ».
/// </summary>
public static class PartCost
{
    public static double Of(Part p)
    {
        if (p.Cost > 0.0)
            return p.Cost;
        var cost = 200.0 + p.DryMass * 1.5 + p.CrewCapacity * 6_000.0;
        foreach (var m in p.Modules)
            cost += m switch
            {
                EngineModule e => e.ThrustVac / 1000.0 * (e.Solid ? 12.0 : 35.0) + 1_500.0,
                TankModule t => t.Capacity * 0.4,
                CommandModule => 1_500.0,
                RcsModule r => 800.0 + r.Capacity * 2.0,
                HeatshieldModule => 1_200.0,
                ParachuteModule => 600.0,
                DockingPortModule => 2_500.0,
                AntennaModule a => 500.0 + Math.Log10(Math.Max(a.Power, 10.0)) * 400.0,
                BatteryModule b => b.Capacity * 0.05,
                SolarModule s => s.Power * 1.5,
                WheelModule => 700.0,
                DrillModule => 25_000.0,
                ConverterModule => 40_000.0,
                ColonyCoreModule => 150_000.0,
                FlagModule => 30_000.0,
                _ => 0.0,
            };
        // Pièce perso : un prototype, 25 % plus cher qu'une pièce de série.
        if (p.Custom)
            cost *= 1.25;
        return Math.Round(cost / 50.0) * 50.0;
    }

    /// <summary>Contrat qui débloque la pièce (null : disponible dès le départ).</summary>
    public static string? UnlockedBy(Part p)
    {
        var cost = Of(p);
        // Les pièces perso demandent un bureau d'études : au plus tôt après le premier saut.
        if (p.Custom && cost <= 60_000.0)
            return "saut";
        return cost <= 12_000.0 && p.CrewCapacity <= 1 ? null
            : cost <= 60_000.0 ? "saut"
            : cost <= 250_000.0 ? "karman"
            : cost <= 1_500_000.0 ? "orbite"
            : "lune_survol";
    }
}
