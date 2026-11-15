using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Difficulté d'une carrière : crédits de départ, prix, récompenses, pannes.</summary>
public enum Difficulty
{
    Easy,
    Normal,
    Hard,
}

/// <summary>
/// Triches du bac à sable (ressources sans fin, pas de pannes, pas d'événements, accéléré partout)
/// et économie de la carrière : difficulté, salaires des colons, entretien des gares et dépôts,
/// prêts, et but de la partie (une colonie autonome).
/// </summary>
public sealed partial class Game
{
    /// <summary>Triche : réserves des colonies toujours pleines (stockages, cuves, vivres).</summary>
    public bool CheatResources { get; set; }

    /// <summary>Triche : ni pannes, ni micrométéorites, ni usure des trains.</summary>
    public bool CheatNoBreakdowns { get; set; }

    /// <summary>Triche : ni éruptions solaires, ni tempêtes de poussière.</summary>
    public bool CheatNoEvents { get; set; }

    /// <summary>Triche : accéléré du temps aussi dans l'atmosphère et à pied.</summary>
    public bool CheatWarp { get; set; }

    /// <summary>La triche est active (jamais en carrière).</summary>
    private bool Cheat(bool flag) => !Career && flag;

    public bool InfiniteResources => Cheat(CheatResources);
    public bool NoBreakdowns => Cheat(CheatNoBreakdowns);
    public bool NoEvents => Cheat(CheatNoEvents);
    public bool FreeWarp => Cheat(CheatWarp);

    /// <summary>Tempête de poussière vue par la partie (aucune avec la triche).</summary>
    public double StormAt(CelestialBody body, double ut) => NoEvents ? 1.0 : DustStorm(body, ut);

    /// <summary>Fenêtre d'éruption vue par la partie (aucune avec la triche).</summary>
    public (double Start, double End)? FlareAt(double ut) => NoEvents ? null : FlareWindow(ut);

    public Difficulty Difficulty { get; set; } = Difficulty.Normal;

    public static readonly string[] DifficultyNames = ["Facile", "Normale", "Difficile"];

    /// <summary>Crédits de départ selon la difficulté.</summary>
    public static double StartFunds(Difficulty d) => d switch
    {
        Difficulty.Easy => 150_000.0,
        Difficulty.Hard => 60_000.0,
        _ => CareerStartFunds,
    };

    /// <summary>Prix des lancements (carrière).</summary>
    public double CostFactor => !Career ? 1.0 : Difficulty switch { Difficulty.Easy => 0.75, Difficulty.Hard => 1.3, _ => 1.0 };

    /// <summary>Récompenses des contrats (carrière).</summary>
    public double RewardFactor => !Career ? 1.0 : Difficulty switch { Difficulty.Easy => 1.3, Difficulty.Hard => 0.8, _ => 1.0 };

    /// <summary>Fréquence des pannes.</summary>
    public double BreakdownFactor => !Career ? 1.0 : Difficulty switch { Difficulty.Easy => 0.5, Difficulty.Hard => 2.0, _ => 1.0 };

    /// <summary>Salaire d'un colon (crédits par jour), entretien d'une gare et d'un dépôt (crédits par jour).</summary>
    public const double WagePerDay = 150.0, StationUpkeepPerDay = 60.0, DepotUpkeepPerDay = 200.0;

    /// <summary>Prêt : tranche (crédits), intérêts (par période de 30 jours), plafond de la dette.</summary>
    public const double LoanStep = 50_000.0, LoanInterest = 0.05, LoanPeriod = 30.0 * 86400.0, MaxDebt = 300_000.0;

    /// <summary>Dette envers la banque (crédits, intérêts compris).</summary>
    public double Debt { get; set; }

    /// <summary>Charges payées sur le dernier jour : salaires, entretien, intérêts.</summary>
    public (double Wages, double Upkeep, double Interest) LastCharges { get; private set; }

    /// <summary>But de la carrière atteint (date), ou NaN.</summary>
    public double GoalReached { get; set; } = double.NaN;

    /// <summary>Colons, moral et production vivrière demandés à une colonie autonome.</summary>
    public const int GoalColonists = 20;
    public const double GoalMorale = 0.7;

    private double _chargesClock = 86400.0;

    /// <summary>Nouvelle carrière avec sa difficulté (crédits de départ).</summary>
    public void StartCareer(Difficulty difficulty)
    {
        Difficulty = difficulty;
        StartCareer();
        Missions.Funds = StartFunds(difficulty);
        Debt = 0.0;
        GoalReached = double.NaN;
        Log($"Difficulté {DifficultyNames[(int)difficulty].ToLowerInvariant()} : {Missions.Funds:N0} crédits ; but : une colonie autonome de {GoalColonists} colons");
    }

    /// <summary>Emprunte une tranche (carrière) ; "" ou la raison du refus.</summary>
    public string Borrow()
    {
        if (!Career)
            return "Pas de banque en bac à sable.";
        if (Debt + LoanStep > MaxDebt)
            return $"La banque refuse : dette plafonnée à {MaxDebt:N0} crédits.";
        Debt += LoanStep;
        Missions.Funds += LoanStep;
        Log($"Prêt de {LoanStep:N0} crédits ({LoanInterest * 100.0:0} % tous les 30 jours)");
        return "";
    }

    /// <summary>Rembourse ce qu'on peut de la dette (au plus une tranche) ; "" ou la raison du refus.</summary>
    public string Repay()
    {
        var amount = Math.Min(Math.Min(Debt, LoanStep), Missions.Funds);
        if (Debt <= 0.0)
            return "Aucune dette.";
        if (amount <= 0.0)
            return "Pas de crédits pour rembourser.";
        Debt -= amount;
        Missions.Funds -= amount;
        Log($"Remboursé {amount:N0} crédits (reste {Debt:N0})");
        return "";
    }

    /// <summary>Charges d'une journée de carrière : salaires des colons, entretien des gares et dépôts, intérêts.</summary>
    public (double Wages, double Upkeep, double Interest) DailyCharges()
    {
        var colonists = Colonies.Sum(c => Life.TryGetValue(c.Id, out var l) ? l.Crew : LifeSupport.Crew(c));
        var stations = Fleet().Count(v => v.Landed && StationPart(v) is not null && !IsDepot(v));
        var depots = Fleet().Count(IsDepot);
        var interest = Debt * LoanInterest / 30.0;
        return (colonists * WagePerDay, stations * StationUpkeepPerDay + depots * DepotUpkeepPerDay, interest);
    }

    /// <summary>Colonie autonome : colons, moral, serre et courant (avancement 0 à 1 et détail).</summary>
    public (double Progress, string Detail) GoalProgress()
    {
        var best = (Progress: 0.0, Detail: "aucune colonie fondée");
        foreach (var colony in Colonies)
        {
            if (!Life.TryGetValue(colony.Id, out var life))
                continue;
            var group = NetworkOf(colony, LinkKind.Pipe).Union(NetworkOf(colony, LinkKind.Corridor)).ToList();
            var greenhouse = group.Any(v => v.Parts.Any(p => p.Id == "serre_s1"));
            var powered = MachinesPowered(colony);
            var crew = Math.Min(1.0, life.Crew / (double)GoalColonists);
            var morale = Math.Clamp(life.Morale / GoalMorale, 0.0, 1.0);
            var progress = 0.5 * crew + 0.3 * morale + (greenhouse ? 0.1 : 0.0) + (powered ? 0.1 : 0.0);
            if (progress > best.Progress)
                best = (progress, $"{colony.Name} : {life.Crew}/{GoalColonists} colons, moral {Math.Max(life.Morale, 0.0) * 100.0:0} %, "
                                  + $"serre {(greenhouse ? "oui" : "non")}, courant {(powered ? "oui" : "non")}");
        }
        return best;
    }

    /// <summary>Carrière : charges de chaque jour de jeu et but ; bac à sable : réserves pleines (triche).</summary>
    private void UpdateModes(double delta)
    {
        if (InfiniteResources)
            FillColonies();
        if (!Career)
            return;
        _chargesClock -= delta;
        if (_chargesClock > 0.0)
            return;
        _chargesClock += 86400.0;
        if (_chargesClock < 0.0)
            _chargesClock = 86400.0; // grand saut en accéléré : une seule journée comptée
        var charges = DailyCharges();
        LastCharges = charges;
        Debt += charges.Interest;
        var total = charges.Wages + charges.Upkeep;
        if (total > 0.0)
        {
            Missions.Funds -= total;
            if (Missions.Funds < 0.0)
                Log($"Crédits épuisés ({Missions.Funds:N0}) : les colons s'impatientent, emprunte ou vends.");
        }
        // Colons impayés : le moral baisse.
        if (Missions.Funds < 0.0)
            foreach (var life in Life.Values)
                life.Morale = Math.Max(0.0, life.Morale - 0.05);
        if (double.IsNaN(GoalReached) && GoalProgress().Progress >= 0.999)
        {
            GoalReached = System.Ut;
            Log("But de la carrière atteint : une colonie autonome ! La partie continue.");
            Say("but");
        }
    }

    /// <summary>Triche : stockages, cuves et réserves de vie des colonies remplis.</summary>
    private void FillColonies()
    {
        foreach (var v in Fleet().Where(v => v.Landed))
            foreach (var p in v.Parts)
            {
                if (p.Module<StorageModule>() is { } s)
                {
                    // Parts égales des ressources acceptées (le brut : glace, régolithe, métaux, hélium-3).
                    var accepted = Resources.All.Where(s.Accepts).ToList();
                    foreach (var r in accepted)
                        s.Contents[r] = s.Capacity / accepted.Count;
                }
                if (p.Module<TankModule>() is { } t)
                    t.Amount = t.Capacity;
            }
        foreach (var m in Fleet().Where(v => v.Landed).SelectMany(LifeSupport.Modules))
            (m.Oxygen, m.Water, m.Food, m.Co2) = (m.OxygenCapacity, m.WaterCapacity, m.FoodCapacity, 0.0);
    }
}
