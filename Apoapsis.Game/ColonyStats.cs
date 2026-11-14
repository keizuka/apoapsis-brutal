using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Statistiques des colonies : stocks de chaque colonie fondée (et de son réseau de tuyaux)
/// relevés toutes les heures de jeu sur 7 jours, débits horaires de production et de
/// consommation par ressource.
/// </summary>
public sealed partial class Game
{
    public const double StatsPeriod = 3600.0;
    public const int StatsSamples = 7 * 24;

    /// <summary>Relevés horaires par colonie (identifiant du vaisseau) : heure du relevé et stocks (kg) par ressource.</summary>
    public Dictionary<string, List<(double Ut, Dictionary<string, double> Stocks)>> Stats { get; } = [];

    private double _nextSample = double.NegativeInfinity;

    private void SampleStats()
    {
        if (System.Ut < _nextSample)
            return;
        _nextSample = System.Ut + StatsPeriod;
        foreach (var colony in Colonies)
        {
            var group = NetworkOf(colony, LinkKind.Pipe);
            if (!Stats.TryGetValue(colony.Id, out var list))
                Stats[colony.Id] = list = [];
            list.Add((System.Ut, Resources.All.ToDictionary(r => r, r => ColonyEconomy.Available(group, r))));
            if (list.Count > StatsSamples)
                list.RemoveAt(0);
        }
    }

    /// <summary>Débits actuels du réseau de la colonie (kg/h) : production positive, consommation négative.</summary>
    public Dictionary<string, double> Rates(Vessel colony)
    {
        var rates = Resources.All.ToDictionary(r => r, _ => 0.0);
        foreach (var p in NetworkOf(colony, LinkKind.Pipe).SelectMany(v => v.Parts))
        {
            if (p.Module<DrillModule>() is { On: true } d)
                foreach (var (r, rate) in d.LastRates)
                    rates[r] = rates.GetValueOrDefault(r) + rate * 3600.0;
            if (p.Module<ConverterModule>() is { On: true, Load: > 0.0 } c)
            {
                foreach (var (r, rate) in c.Inputs)
                    rates[r] = rates.GetValueOrDefault(r) - rate * c.Load * 3600.0;
                foreach (var (r, rate) in c.Outputs)
                    rates[r] = rates.GetValueOrDefault(r) + rate * c.Load * 3600.0;
            }
        }
        return rates;
    }
}
