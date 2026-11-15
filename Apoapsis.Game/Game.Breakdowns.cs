using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Pannes : une machine qui tourne tombe parfois en panne, d'autant plus qu'elle est usée (0,2 %
/// par heure neuve, jusqu'à 1,2 % à l'échéance d'entretien) ; un astronaute à pied à moins de
/// 20 m la répare avec des pièces de rechange du réseau de la colonie.
/// </summary>
public sealed partial class Game
{
    /// <summary>Tirage des pannes (graine fixe : parties et essais reproductibles).</summary>
    private readonly Random _faults = new(1969);

    public const double RepairRange = 20.0;

    /// <summary>Pièces de rechange portées à la main par les astronautes (kg), par vaisseau.</summary>
    public Dictionary<string, double> CarriedSpares { get; } = [];

    /// <summary>Pièces portées par l'astronaute actif (kg).</summary>
    public double HeldSpares => IsEva ? CarriedSpares.GetValueOrDefault(Vessel.Id) : 0.0;

    /// <summary>
    /// Prend une caisse de pièces (10 kg) dans la colonie la plus proche (500 m) : payée par son
    /// réseau en carrière (ou sans la triche), gratuite sinon ; "" ou la raison du refus.
    /// </summary>
    public string TakeSparesCrate()
    {
        if (!IsEva || !OnFoot)
            return "Il faut être à pied.";
        if (HeldSpares > 0.0)
            return "Tu portes déjà une caisse.";
        var group = ConstructionSupply();
        if (group is [{ } only] && only == Vessel)
            return "Aucune colonie à moins de 500 m.";
        if (PaysColonies)
        {
            if (ColonyEconomy.Available(group, Resources.Spares) < ColonyEconomy.RepairSpares - 1e-6)
                return $"La colonie n'a pas {ColonyEconomy.RepairSpares:0} kg de pièces de rechange.";
            ColonyEconomy.Take(group, Resources.Spares, ColonyEconomy.RepairSpares);
        }
        CarriedSpares[Vessel.Id] = ColonyEconomy.RepairSpares;
        Log($"Caisse de pièces de rechange prise ({ColonyEconomy.RepairSpares:0} kg)");
        return "";
    }

    private void UpdateBreakdowns(double delta)
    {
        if (delta <= 0.0)
            return;
        foreach (var v in Fleet())
            foreach (var p in v.Parts)
            {
                var (running, wear) = p.Module<DrillModule>() is { On: true, Broken: false } d && d.LastRates.Count > 0 ? (true, d.Wear)
                    : p.Module<ConverterModule>() is { On: true, Broken: false, Load: > 0.0 } c ? (true, c.Wear)
                    : (false, 0.0);
                if (!running)
                    continue;
                var perHour = 0.002 * (1.0 + 5.0 * Math.Min(wear / ColonyEconomy.ServiceHours, 1.0));
                if (_faults.NextDouble() >= 1.0 - Math.Exp(-perHour * delta / 3600.0))
                    continue;
                if (p.Module<DrillModule>() is { } drill)
                    drill.Broken = true;
                if (p.Module<ConverterModule>() is { } converter)
                    converter.Broken = true;
                Log($"Panne : {p.Name} de {v.Name} (réparation à pied)");
            }
    }

    /// <summary>Machines en panne à portée de l'astronaute à pied : vaisseau et pièce.</summary>
    public IEnumerable<(Vessel Vessel, Part Part)> RepairCandidates()
    {
        if (!IsEva)
            yield break;
        foreach (var v in Others.Where(o => o.RefBody == Vessel.RefBody))
            foreach (var p in v.Parts.Where(p => p.Module<DrillModule>() is { Broken: true } || p.Module<ConverterModule>() is { Broken: true }
                                                 || p.Module<TrainModule>() is { Broken: true }))
            {
                var at = v.Position + v.Attitude.Rotate(p.Position - v.CenterOfMassLocal);
                if ((at - Vessel.Position).Length() <= RepairRange + p.MaxRadius)
                    yield return (v, p);
            }
    }

    /// <summary>Répare une machine en panne (à pied, pièces du réseau de son vaisseau) ; "" ou la raison du refus.</summary>
    public string Repair(Vessel v, Part p)
    {
        if (!RepairCandidates().Any(c => c.Part == p))
            return "Approche-toi à pied de la machine en panne (20 m).";
        var group = NetworkOf(v, LinkKind.Pipe);
        // 10 kg de pièces de rechange (carrière, ou bac à sable sans la triche) : la caisse portée
        // d'abord (réparation loin de tout réseau : train en ligne), sinon celles de la colonie.
        if (HeldSpares >= ColonyEconomy.RepairSpares - 1e-6)
            CarriedSpares.Remove(Vessel.Id);
        else if (PaysColonies)
        {
            if (ColonyEconomy.Available(group, Resources.Spares) < ColonyEconomy.RepairSpares - 1e-6)
                return $"Il faut {ColonyEconomy.RepairSpares:0} kg de pièces de rechange dans la colonie (ou une caisse à la main).";
            ColonyEconomy.Take(group, Resources.Spares, ColonyEconomy.RepairSpares);
        }
        if (p.Module<DrillModule>() is { } d)
            (d.Broken, d.Wear) = (false, 0.0);
        if (p.Module<ConverterModule>() is { } c)
            (c.Broken, c.Wear) = (false, 0.0);
        if (p.Module<TrainModule>() is { } t)
            (t.Broken, t.Wear, t.RescueUt) = (false, 0.0, double.NaN);
        Log($"{p.Name} réparée");
        return "";
    }
}
