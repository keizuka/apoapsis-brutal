using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Commerce : bourse spatiale (une colonie fondée vend ses surplus ou achète ce qui lui manque ; les
/// prix baissent quand on vend beaucoup et remontent de 5 % par jour) et contrats d'approvisionnement
/// entre colonies (livrer X t d'une ressource avant une date ; livraisons des trains, rovers et catapulte).
/// </summary>
public sealed partial class Game
{
    /// <summary>Prix de référence (crédits par kg) sur le marché terrestre.</summary>
    public static readonly Dictionary<string, double> BasePrices = new()
    {
        [Resources.Ice] = 20, [Resources.Regolith] = 2, [Resources.Metals] = 15, [Resources.Helium3] = 50_000,
        [Resources.Propellant] = 12, [Resources.Materials] = 25, [Resources.Electronics] = 400, [Resources.Spares] = 150,
        [Resources.Water] = 30, [Resources.Oxygen] = 30, [Resources.Food] = 60,
    };

    /// <summary>Transport depuis la Terre (crédits par kg) et part prélevée sur une vente (fret retour).</summary>
    public const double ShippingPerKg = 50.0, SaleFreight = 0.3;

    /// <summary>Quantités vendues récemment (kg) par ressource : elles font baisser le cours.</summary>
    public Dictionary<string, double> MarketSold { get; } = [];

    /// <summary>Cours actuel de vente (crédits par kg).</summary>
    public double Price(string resource)
    {
        var sold = MarketSold.GetValueOrDefault(resource);
        return BasePrices.GetValueOrDefault(resource, 10.0) * 50_000.0 / (50_000.0 + sold);
    }

    /// <summary>Prix d'achat livré (crédits par kg) : cours de référence majoré, plus le transport.</summary>
    public static double BuyPrice(string resource) => BasePrices.GetValueOrDefault(resource, 10.0) * 1.4 + ShippingPerKg;

    /// <summary>Vend <paramref name="amount"/> kg des stocks de la colonie ; "" ou la raison du refus.</summary>
    public string Sell(Vessel colony, string resource, double amount)
    {
        var group = NetworkOf(colony, LinkKind.Pipe);
        var have = ColonyEconomy.Available(group, resource);
        if (have < 1.0)
            return $"Pas de {Resources.Label(resource).ToLowerInvariant()} en stock.";
        amount = Math.Min(amount, have);
        var income = 0.0;
        // Le cours baisse au fil de la vente : tranches de 100 kg.
        for (var done = 0.0; done < amount - 1e-6;)
        {
            var slice = Math.Min(100.0, amount - done);
            income += slice * Price(resource) * (1.0 - SaleFreight);
            MarketSold[resource] = MarketSold.GetValueOrDefault(resource) + slice;
            done += slice;
        }
        ColonyEconomy.Take(group, resource, amount);
        Missions.Funds += income;
        foreach (var g in group)
            g.Rebuild();
        Log($"{colony.Name} vend {amount / 1000.0:0.0} t de {Resources.Label(resource).ToLowerInvariant()} : {income:N0} crédits");
        return "";
    }

    /// <summary>Achète <paramref name="amount"/> kg livrés à la colonie (dans la limite de la place) ; "" ou la raison du refus.</summary>
    public string Buy(Vessel colony, string resource, double amount)
    {
        var group = NetworkOf(colony, LinkKind.Pipe);
        amount = Math.Min(amount, ColonyEconomy.Space(group, resource));
        if (amount < 1.0)
            return "Pas de place pour la ranger.";
        var cost = amount * BuyPrice(resource);
        if (Career && cost > Missions.Funds)
            return $"Il faut {cost:N0} crédits ({Missions.Funds:N0} disponibles).";
        if (Career)
            Missions.Funds -= cost;
        ColonyEconomy.Add(group, resource, amount);
        foreach (var g in group)
            g.Rebuild();
        Log($"{colony.Name} achète {amount / 1000.0:0.0} t de {Resources.Label(resource).ToLowerInvariant()} : {cost:N0} crédits");
        return "";
    }

    /// <summary>Contrat d'approvisionnement : livrer <see cref="Amount"/> kg d'une ressource à une colonie avant <see cref="Deadline"/>.</summary>
    public sealed class SupplyContract
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Colony = "";
        public string Resource = "";
        public double Amount;
        public double Reward;
        public double Deadline;
        public bool Accepted;
        public double Delivered;
        public string Outcome = "";
    }

    public List<SupplyContract> SupplyContracts { get; } = [];

    private double _nextMarketTick = double.NegativeInfinity;

    /// <summary>Livraison arrivée dans le réseau d'une colonie (train, rover, catapulte) : comptée pour ses contrats.</summary>
    public void Delivered(IReadOnlyList<Vessel> group, string resource, double amount)
    {
        if (amount <= 0.0)
            return;
        foreach (var c in SupplyContracts.Where(c => c.Accepted && c.Outcome.Length == 0 && c.Resource == resource))
            if (group.Any(v => v.Id == c.Colony))
                c.Delivered += amount;
    }

    /// <summary>Marché et contrats : cours qui remontent, nouveaux contrats offerts, échéances.</summary>
    private void UpdateTrade(double delta)
    {
        if (delta <= 0.0)
            return;
        foreach (var r in MarketSold.Keys.ToList())
            MarketSold[r] *= Math.Exp(-0.05 * delta / 86400.0);

        foreach (var c in SupplyContracts.Where(c => c.Accepted && c.Outcome.Length == 0))
        {
            if (c.Delivered >= c.Amount)
            {
                c.Outcome = "rempli";
                Missions.Funds += c.Reward * RewardFactor;
                Log($"Contrat rempli : {c.Amount / 1000.0:0} t de {Resources.Label(c.Resource).ToLowerInvariant()} livrées à {VesselById(c.Colony)?.Name} (+{c.Reward:N0} crédits)");
            }
            else if (System.Ut > c.Deadline)
            {
                c.Outcome = "échu";
                Log($"Contrat échu : {Resources.Label(c.Resource)} pour {VesselById(c.Colony)?.Name}");
            }
        }

        // Toutes les 12 h de jeu : jusqu'à 3 contrats offerts, vers les colonies qui consomment une ressource.
        if (System.Ut < _nextMarketTick)
            return;
        var colonies = Colonies.Where(c => c.Landed).ToList();
        if (colonies.Count < 2)
            return; // on attend la deuxième colonie (sans repousser l'échéance)
        _nextMarketTick = System.Ut + 12.0 * 3600.0;
        SupplyContracts.RemoveAll(c => !c.Accepted && System.Ut > c.Deadline);
        if (SupplyContracts.Count(c => !c.Accepted) >= 3)
            return;
        foreach (var colony in colonies)
        {
            if (SupplyContracts.Count(c => !c.Accepted) >= 3)
                break;
            var (_, load) = StationRoles(colony, null);
            var needs = Resources.All.Where(r => !load.Contains(r) && BasePrices.ContainsKey(r) && r != Resources.Helium3
                                                 && ColonyEconomy.Space(NetworkOf(colony, LinkKind.Pipe), r) > 5_000.0).ToList();
            if (needs.Count == 0)
                continue;
            var resource = needs[_faults.Next(needs.Count)];
            var amount = Math.Round(Math.Min(ColonyEconomy.Space(NetworkOf(colony, LinkKind.Pipe), resource) * 0.8, 10_000.0 + _faults.Next(20) * 1000.0) / 1000.0) * 1000.0;
            SupplyContracts.Add(new SupplyContract
            {
                Colony = colony.Id, Resource = resource, Amount = amount,
                Reward = Math.Round((amount * BasePrices[resource] * 1.5 + 50_000.0) / 1000.0) * 1000.0,
                Deadline = System.Ut + 10.0 * 86400.0,
            });
        }
    }
}
