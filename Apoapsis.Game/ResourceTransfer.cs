using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Ergols (réservoirs) ou monergol (blocs RCS).</summary>
public enum ResourceKind
{
    Fuel,
    Mono,
}

/// <summary>Transfert en cours entre deux groupes de réservoirs.</summary>
public sealed class Transfer
{
    public required ResourceKind Kind { get; init; }
    public required int Source { get; init; }
    public required int Destination { get; init; }
    public double Moved { get; set; }
}

/// <summary>
/// Transferts de ressources entre groupes de réservoirs d'un vaisseau (page TRF du
/// MFD, port de <c>resource_transfer.gd</c>). Un groupe est un segment
/// d'alimentation (pièces entre deux découpleurs) ; sans amarrage pour l'instant,
/// on vide l'étage du bas dans celui du haut, ou l'inverse.
/// </summary>
public static class ResourceTransfer
{
    /// <summary>Débits (kg/s).</summary>
    public const double FuelRate = 400.0;
    public const double MonoRate = 15.0;

    /// <summary>Segments qui portent des ergols ou du monergol, triés.</summary>
    public static List<int> Groups(Vessel vessel) =>
        vessel.Parts
            .Where(p => p.Module<TankModule>() is not null || p.Module<RcsModule>() is not null)
            .Select(p => p.Segment)
            .Distinct()
            .Order()
            .ToList();

    /// <summary>(quantité, capacité) en kg d'un groupe.</summary>
    public static (double Amount, double Capacity) Level(Vessel vessel, int group, ResourceKind kind)
    {
        double amount = 0.0, capacity = 0.0;
        foreach (var p in vessel.Parts.Where(p => p.Segment == group))
        {
            if (kind == ResourceKind.Fuel && p.Module<TankModule>() is { } t)
            {
                amount += t.Amount;
                capacity += t.Capacity;
            }
            else if (kind == ResourceKind.Mono && p.Module<RcsModule>() is { } r)
            {
                amount += r.Amount;
                capacity += r.Capacity;
            }
        }
        return (amount, capacity);
    }

    /// <summary>Avance un transfert de <paramref name="dt"/> secondes ; false quand il est terminé.</summary>
    public static bool Step(Vessel vessel, Transfer transfer, double dt)
    {
        var (srcAmount, _) = Level(vessel, transfer.Source, transfer.Kind);
        var (dstAmount, dstCapacity) = Level(vessel, transfer.Destination, transfer.Kind);
        var room = dstCapacity - dstAmount;
        var rate = transfer.Kind == ResourceKind.Fuel ? FuelRate : MonoRate;
        var move = Math.Min(Math.Min(srcAmount, room), rate * dt);
        if (move <= 1e-6)
            return false;

        Shift(vessel, transfer.Source, transfer.Kind, -move);
        Shift(vessel, transfer.Destination, transfer.Kind, move);
        transfer.Moved += move;
        return true;
    }

    /// <summary>Ajoute (ou retire) <paramref name="delta"/> kg au groupe, réparti selon la place / le contenu.</summary>
    private static void Shift(Vessel vessel, int group, ResourceKind kind, double delta)
    {
        foreach (var p in vessel.Parts.Where(p => p.Segment == group))
        {
            if (Math.Abs(delta) < 1e-9)
                return;

            if (kind == ResourceKind.Fuel && p.Module<TankModule>() is { } t)
            {
                var take = delta > 0.0 ? Math.Min(delta, t.Capacity - t.Amount) : Math.Max(delta, -t.Amount);
                t.Amount += take;
                delta -= take;
            }
            else if (kind == ResourceKind.Mono && p.Module<RcsModule>() is { } r)
            {
                var take = delta > 0.0 ? Math.Min(delta, r.Capacity - r.Amount) : Math.Max(delta, -r.Amount);
                r.Amount += take;
                delta -= take;
            }
        }
    }
}
