using System.Text.Json;

namespace Apoapsis.Core;

/// <summary>Ressources des colonies (identifiants et libellés).</summary>
public static class Resources
{
    public const string Ice = "glace", Regolith = "regolithe", Metals = "metaux", Helium3 = "helium3";
    public const string Propellant = "ergols", Materials = "materiaux";
    public const string Water = "eau", Oxygen = "oxygene", Food = "vivres";
    public const string Electronics = "electronique", Spares = "pieces";

    /// <summary>Ressources brutes extraites du sol par les foreuses.</summary>
    public static readonly string[] Raw = [Ice, Regolith, Metals, Helium3];

    /// <summary>Toutes, dans l'ordre d'affichage.</summary>
    public static readonly string[] All = [Ice, Regolith, Metals, Helium3, Propellant, Materials, Electronics, Spares, Water, Oxygen, Food];

    /// <summary>Produits manufacturés rangés avec les matériaux (conteneurs, soutes, wagons plats).</summary>
    public static readonly string[] Manufactured = [Materials, Electronics, Spares];

    public static string Label(string id) => id switch
    {
        Ice => "Glace d'eau",
        Regolith => "Régolithe",
        Metals => "Métaux",
        Helium3 => "Hélium-3",
        Propellant => "Ergols",
        Materials => "Matériaux",
        Water => "Eau",
        Oxygen => "Oxygène",
        Food => "Vivres",
        Electronics => "Électronique",
        Spares => "Pièces de rechange",
        _ => id,
    };

    public static bool IsRaw(string id) => Array.IndexOf(Raw, id) >= 0;
}

/// <summary>
/// Stockage : un conteneur de « brut » accepte toutes les ressources brutes dans sa
/// capacité commune ; sinon une seule ressource (matériaux…).
/// </summary>
public sealed class StorageModule : PartModule
{
    public override string Type => "storage";

    public string Kind = "brut";
    public double Capacity = 1000.0;
    public Dictionary<string, double> Contents = [];

    public double Total => Contents.Values.Sum();

    public bool Accepts(string resource) => Kind == "brut" ? Resources.IsRaw(resource)
        : Kind == Resources.Materials ? Array.IndexOf(Resources.Manufactured, resource) >= 0
        : Kind == "vie" ? resource is Resources.Water or Resources.Oxygen or Resources.Food
        : Kind == resource;

    public override double ExtraMass => Total;

    public override string Status() => $"{Total / 1000.0:0.0} / {Capacity / 1000.0:0.0} t";

    public override PartModule Clone()
    {
        var c = (StorageModule)MemberwiseClone();
        c.Contents = new Dictionary<string, double>(Contents);
        return c;
    }
}

/// <summary>Foreuse : extrait le mélange brut du sol sous elle quand le vaisseau est posé.</summary>
public sealed class DrillModule : PartModule
{
    public override string Type => "drill";

    /// <summary>Débit total de matière remuée (kg/s) ; la part utile dépend du gisement.</summary>
    public double Rate = 0.5;
    public bool On = true;

    /// <summary>Masse utile extraite depuis la pose (kg) et rayon du trou creusé (m).</summary>
    public double Extracted;
    public double HoleRadius;
    public double Dug;

    /// <summary>Débits du dernier pas (kg/s), par ressource.</summary>
    public Dictionary<string, double> LastRates = [];
    /// <summary>Heures de marche depuis le dernier entretien (voir <see cref="ColonyEconomy.ServiceHours"/>).</summary>
    public double Wear;
    /// <summary>En panne : arrêtée jusqu'à une réparation à pied (<see cref="ColonyEconomy.RepairSpares"/> kg de pièces).</summary>
    public bool Broken;
    public string State = "";

    public override string Status() => On ? State : "arrêtée";

    public override PartModule Clone()
    {
        var c = (DrillModule)MemberwiseClone();
        c.LastRates = [];
        return c;
    }
}

/// <summary>Convertisseur (raffinerie, usine) : entrées → sorties en kg/s.</summary>
public sealed class ConverterModule : PartModule
{
    public override string Type => "converter";

    public Dictionary<string, double> Inputs = [];
    public Dictionary<string, double> Outputs = [];
    public bool On = true;

    /// <summary>Fraction du débit nominal tenue au dernier pas (0 : à l'arrêt, faute d'entrée ou de place).</summary>
    public double Load;
    /// <summary>Puissance électrique fournie à plein régime (W) : réacteur à fusion, pile à combustible.</summary>
    public double PowerOutput;
    /// <summary>
    /// À la demande (pile à combustible) : démarre quand les batteries du réseau électrique passent
    /// sous 30 %, s'arrête au-dessus de 60 % (voir <see cref="Electric.Charge"/>).
    /// </summary>
    public bool OnDemand;
    /// <summary>Puise le CO₂ de l'air (processeur atmosphérique) : ne marche que posé sur Mars ou Vénus.</summary>
    public bool Air;
    public bool Running;
    /// <summary>Heures de marche depuis le dernier entretien (voir <see cref="ColonyEconomy.ServiceHours"/>).</summary>
    public double Wear;
    /// <summary>En panne : arrêtée jusqu'à une réparation à pied (<see cref="ColonyEconomy.RepairSpares"/> kg de pièces).</summary>
    public bool Broken;
    public string State = "";

    public override string Status() => On ? State : "arrêté";

    public override PartModule Clone()
    {
        var c = (ConverterModule)MemberwiseClone();
        c.Inputs = new Dictionary<string, double>(Inputs);
        c.Outputs = new Dictionary<string, double>(Outputs);
        return c;
    }
}

/// <summary>
/// Grue : soulève un module posé à portée (masse au plus <see cref="Capacity"/> kg), le
/// porte suspendu à son crochet (<see cref="Hook"/>, repère de la pièce) et le dépose au sol.
/// </summary>
public sealed class CraneModule : PartModule
{
    public override string Type => "crane";
    public double Capacity = 4000.0;
    public double Reach = 8.0;
    public DVec3 Hook = new(0.0, 0.0, 3.0);
    public override PartModule Clone() => (CraneModule)MemberwiseClone();
}

/// <summary>Catapulte électromagnétique : débit de fret vers l'orbite (kg/s) et puissance consommée en marche (W).</summary>
public sealed class MassDriverModule : PartModule
{
    public override string Type => "mass_driver";
    public double Rate = 1000.0 / 3600.0;
    public double Power = 50_000.0;
    public bool On = true;
    /// <summary>Vers le sol (lanceur de capsules de rentrée d'une station) plutôt que vers l'orbite.</summary>
    public bool Down;
    /// <summary>
    /// Ascenseur orbital : posé près de l'équateur, monte le fret vers la colonie orbitale ou,
    /// <see cref="Down"/> coché, le descend de la station vers le sol ; cabine en <see cref="Climber"/> (0 sol … 1 haut).
    /// </summary>
    public bool Elevator;
    public double Climber;
    /// <summary>En marche au dernier pas (consomme alors sa puissance).</summary>
    public bool Active;
    public double Sent;
    public string State = "";
    public override string Status() => On ? State : "arrêtée";
    public override PartModule Clone() => (MassDriverModule)MemberwiseClone();
}

/// <summary>Cœur de colonie : un vaisseau qui le porte peut être fondé en colonie (nom, date).</summary>
public sealed class ColonyCoreModule : PartModule
{
    public override string Type => "colony_core";

    public bool Founded;
    public string ColonyName = "";
    public double FoundedUt;

    public override string Status() => Founded ? ColonyName : "non fondée";

    public override PartModule Clone() => (ColonyCoreModule)MemberwiseClone();
}

/// <summary>Projecteur : faisceau de <see cref="Range"/> m de portée et de <see cref="Angle"/>° d'ouverture (angle total).</summary>
public sealed class LightModule(double range, double angle) : PartModule
{
    public override string Type => "light";
    public double Range { get; } = range;
    public double Angle { get; } = angle;

    public override PartModule Clone() => (LightModule)MemberwiseClone();
}

/// <summary>Module sans état : chantier (construction sur place), aire de lancement, spectromètre.</summary>
public sealed class FlagModule(string type) : PartModule
{
    public override string Type { get; } = type;

    public override PartModule Clone() => (FlagModule)MemberwiseClone();
}

/// <summary>
/// Économie d'un vaisseau : ses stocks (réservoirs = ergols, conteneurs = brut ou
/// matériaux), ses foreuses et ses convertisseurs. Marche aussi loin du joueur et en
/// accéléré (pas de 10 min au plus).
/// </summary>
public static class ColonyEconomy
{
    public const double MaxStep = 600.0;

    /// <summary>Entretien : toutes les 500 h de marche, une machine consomme 20 kg de pièces de rechange ; sans elles, demi-régime.</summary>
    public const double ServiceHours = 500.0, ServiceSpares = 20.0, RepairSpares = 10.0;

    /// <summary>
    /// Usure d'une machine qui a tourné <paramref name="h"/> s : à l'échéance, entretien avec des pièces
    /// du réseau (remise à zéro) ; renvoie le régime permis (1, ou 0,5 si usée faute de pièces).
    /// </summary>
    private static double Service(ref double wear, double h, IReadOnlyList<Vessel> group, double runFraction)
    {
        wear += h / 3600.0 * runFraction;
        if (wear < ServiceHours)
            return 1.0;
        if (Take(group, Resources.Spares, ServiceSpares) >= ServiceSpares - 1e-6)
        {
            wear = 0.0;
            return 1.0;
        }
        return 0.5;
    }

    public static double Available(Vessel v, string resource) => Available([v], resource);
    public static double Space(Vessel v, string resource) => Space([v], resource);
    public static double Add(Vessel v, string resource, double amount) => Add([v], resource, amount);
    public static double Take(Vessel v, string resource, double amount) => Take([v], resource, amount);

    private static IEnumerable<T> All<T>(IReadOnlyList<Vessel> group) where T : PartModule =>
        group.SelectMany(v => v.Parts).Select(p => p.Module<T>()).OfType<T>();

    /// <summary>Stock d'une ressource dans un groupe de vaisseaux reliés par des tuyaux.</summary>
    public static double Available(IReadOnlyList<Vessel> group, string resource)
    {
        if (resource == Resources.Propellant)
            return All<TankModule>(group).Sum(t => t.Amount);
        return All<StorageModule>(group).Sum(s => s.Contents.GetValueOrDefault(resource));
    }

    public static double Space(IReadOnlyList<Vessel> group, string resource)
    {
        if (resource == Resources.Propellant)
            return All<TankModule>(group).Sum(t => Math.Max(t.Capacity - t.Amount, 0.0));
        return All<StorageModule>(group).Where(s => s.Accepts(resource)).Sum(s => Math.Max(s.Capacity - s.Total, 0.0));
    }

    /// <summary>Range jusqu'à <paramref name="amount"/> kg ; renvoie ce qui a été rangé.</summary>
    public static double Add(IReadOnlyList<Vessel> group, string resource, double amount)
    {
        var left = amount;
        if (resource == Resources.Propellant)
        {
            foreach (var t in All<TankModule>(group))
            {
                var put = Math.Min(left, Math.Max(t.Capacity - t.Amount, 0.0));
                t.Amount += put;
                left -= put;
            }
            return amount - left;
        }
        foreach (var s in All<StorageModule>(group).Where(s => s.Accepts(resource)))
        {
            var put = Math.Min(left, Math.Max(s.Capacity - s.Total, 0.0));
            if (put <= 0.0)
                continue;
            s.Contents[resource] = s.Contents.GetValueOrDefault(resource) + put;
            left -= put;
        }
        return amount - left;
    }

    /// <summary>Prélève jusqu'à <paramref name="amount"/> kg ; renvoie ce qui a été pris.</summary>
    public static double Take(IReadOnlyList<Vessel> group, string resource, double amount)
    {
        var left = amount;
        if (resource == Resources.Propellant)
        {
            foreach (var t in All<TankModule>(group))
            {
                var take = Math.Min(left, t.Amount);
                t.Amount -= take;
                left -= take;
            }
            return amount - left;
        }
        foreach (var s in All<StorageModule>(group))
        {
            var have = s.Contents.GetValueOrDefault(resource);
            var take = Math.Min(left, have);
            if (take <= 0.0)
                continue;
            s.Contents[resource] = have - take;
            left -= take;
        }
        return amount - left;
    }

    /// <summary>
    /// Fait tourner foreuses et convertisseurs pendant <paramref name="dt"/> s.
    /// <paramref name="ground"/> : concentrations du sol sous le vaisseau (fraction
    /// massique par ressource brute), null s'il n'est pas posé.
    /// </summary>
    public static void Step(Vessel v, double dt, IReadOnlyDictionary<string, double>? ground) =>
        Step([v], dt, _ => ground, Electric.Powered, _ => 0.0);

    public static void Step(IReadOnlyList<Vessel> group, double dt, Func<Vessel, IReadOnlyDictionary<string, double>?> ground,
        Func<Vessel, bool> powered, Func<Vessel, double> pipeRate) => Step(group, dt, ground, powered, pipeRate, _ => 1.0);

    /// <summary>
    /// Fait tourner foreuses et convertisseurs d'un groupe de vaisseaux reliés par des tuyaux :
    /// chaque foreuse puise dans le sol sous son vaisseau (<paramref name="ground"/>), tout le
    /// groupe partage ses stocks ; <paramref name="powered"/> dit si un vaisseau a du courant.
    /// Une machine se sert d'abord dans son vaisseau, puis dans le reste du groupe à travers
    /// ses tuyaux : au plus <paramref name="pipeRate"/> kg/s (entrées et sorties confondues).
    /// </summary>
    /// <param name="efficiency">Rendement des machines d'un vaisseau (effectif et moral des colons), 1 par défaut.</param>
    public static void Step(IReadOnlyList<Vessel> group, double dt, Func<Vessel, IReadOnlyDictionary<string, double>?> ground,
        Func<Vessel, bool> powered, Func<Vessel, double> pipeRate, Func<Vessel, double> efficiency)
    {
        var budget = new Dictionary<Vessel, double>();
        IReadOnlyList<Vessel> Rest(Vessel v) => [.. group.Where(o => o != v)];
        // Prise et dépôt : le vaisseau d'abord, le reste du groupe dans la limite des tuyaux.
        double AvailableTo(Vessel v, string r) => Available([v], r) + Math.Min(Available(Rest(v), r), budget[v]);
        double SpaceFor(Vessel v, string r) => Space([v], r) + Math.Min(Space(Rest(v), r), budget[v]);
        double Put(Vessel v, string r, double amount)
        {
            var put = Add([v], r, amount);
            if (put < amount && budget[v] > 0.0)
            {
                var piped = Add(Rest(v), r, Math.Min(amount - put, budget[v]));
                budget[v] -= piped;
                put += piped;
            }
            return put;
        }
        void Draw(Vessel v, string r, double amount)
        {
            var took = Take([v], r, amount);
            if (took < amount && budget[v] > 0.0)
                budget[v] -= Take(Rest(v), r, Math.Min(amount - took, budget[v]));
        }

        var drills = group.SelectMany(v => v.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>()
            .Select(d => (Drill: d, Vessel: v, Ground: ground(v), Powered: powered(v), Efficiency: efficiency(v)))).ToList();
        var converters = group.SelectMany(v => v.Parts.Select(p => p.Module<ConverterModule>()).OfType<ConverterModule>()
            .Select(c => (Converter: c, Vessel: v, Powered: powered(v), Efficiency: efficiency(v)))).ToList();
        if (drills.Count == 0 && converters.Count == 0)
            return;

        var moved = false;
        for (var done = 0.0; done < dt - 1e-9;)
        {
            var h = Math.Min(MaxStep, dt - done);
            done += h;
            foreach (var v in group)
                budget[v] = group.Count > 1 ? pipeRate(v) * h : 0.0;

            foreach (var (d, home, under, on, eff) in drills)
            {
                d.LastRates.Clear();
                if (!d.On)
                    continue;
                if (d.Broken)
                {
                    d.State = "en panne : à réparer à pied";
                    continue;
                }
                if (under is null)
                {
                    d.State = "pas au sol";
                    continue;
                }
                if (!on)
                {
                    d.State = "pas de courant";
                    continue;
                }
                var worn = Service(ref d.Wear, h, group, 1.0);
                var health = worn * eff;
                var stored = 0.0;
                foreach (var (resource, concentration) in under)
                {
                    var put = Put(home, resource, d.Rate * health * concentration * h);
                    d.LastRates[resource] = put / h;
                    stored += put;
                }
                d.Extracted += stored;
                moved |= stored > 0.0;
                d.Dug += d.Rate * h; // matière remuée : elle creuse le trou
                d.State = stored > 0.0 ? $"{stored / h * 3600.0:0} kg/h{(worn < 1.0 ? " (usée : pièces de rechange)" : "")}{(eff < 0.99 ? $" (rendement {eff * 100.0:0} %)" : "")}"
                    : under.Keys.Any(r => Space(group, r) > 1.0) ? "tuyau saturé" : "stockage plein";
            }

            foreach (var (c, home, on, eff) in converters)
            {
                c.Load = 0.0;
                if (!c.On)
                    continue;
                if (c.Broken)
                {
                    c.State = "en panne : à réparer à pied";
                    continue;
                }
                if (c.OnDemand)
                {
                    var charge = Electric.Charge(group);
                    c.Running = c.Running ? charge < 0.6 : charge < 0.3;
                    if (!c.Running)
                    {
                        c.State = $"en attente (batteries {charge * 100.0:0} %)";
                        continue;
                    }
                }
                if (!on)
                {
                    c.State = "pas de courant";
                    continue;
                }
                if (c.Air && !(home.Landed && CarbonDioxideAir(home.RefBody)))
                {
                    c.State = "il faut une atmosphère de CO₂ (posé sur Mars ou Vénus)";
                    continue;
                }
                var f = 1.0;
                foreach (var (resource, rate) in c.Inputs)
                    f = Math.Min(f, AvailableTo(home, resource) / (rate * h));
                foreach (var (resource, rate) in c.Outputs)
                    f = Math.Min(f, SpaceFor(home, resource) / (rate * h));
                if (f <= 1e-6)
                {
                    c.State = c.Inputs.Keys.Any(r => AvailableTo(home, r) <= 1e-6) ? "en attente d'entrée" : "stockage plein";
                    continue;
                }
                var health = Service(ref c.Wear, h, group, f);
                f *= health * eff;
                var lowCrew = eff < 0.99;
                foreach (var (resource, rate) in c.Inputs)
                    Draw(home, resource, rate * h * f);
                foreach (var (resource, rate) in c.Outputs)
                    Put(home, resource, rate * h * f);
                c.Load = f;
                moved = true;
                c.State = $"{f * 100.0:0} %{(health < 1.0 ? " (usée : pièces de rechange)" : "")}{(lowCrew ? $" (rendement {eff * 100.0:0} %)" : "")}";
            }
        }
        if (moved)
            foreach (var v in group)
                v.Rebuild(); // les masses ont changé
    }

    /// <summary>Atmosphère riche en CO₂ (Mars, Vénus) : de quoi alimenter un processeur atmosphérique.</summary>
    public static bool CarbonDioxideAir(CelestialBody? body) => body?.Id is "mars" or "venus";

    /// <summary>Lecture d'une table « ressource : kg/h » du JSON, convertie en kg/s.</summary>
    public static Dictionary<string, double> PerHour(JsonElement m, string name)
    {
        var table = new Dictionary<string, double>();
        if (m.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Object)
            foreach (var prop in e.EnumerateObject())
                if (prop.Value.ValueKind == JsonValueKind.Number)
                    table[prop.Name] = prop.Value.GetDouble() / 3600.0;
        return table;
    }
}

/// <summary>
/// Antenne (réseau de type CommNet) : puissance en mètres — deux antennes se
/// joignent jusqu'à √(P₁·P₂) — et rôle de relais (fait passer le signal des autres).
/// </summary>
public sealed class AntennaModule : PartModule
{
    public override string Type => "antenna";

    public double Power = 2e6;

    /// <summary>Réglage : antenne en service.</summary>
    public bool On = true;
    public bool Relay;

    public override string Status() => Relay ? "relais" : "directe";

    public override PartModule Clone() => (AntennaModule)MemberwiseClone();
}

/// <summary>Batterie (Wh).</summary>
public sealed class BatteryModule : PartModule
{
    public override string Type => "battery";

    public double Capacity = 1000.0;
    public double Stored = 1000.0;

    public override string Status() => $"{Stored:0} / {Capacity:0} Wh";

    public override PartModule Clone() => (BatteryModule)MemberwiseClone();
}

/// <summary>Panneau solaire : puissance (W) face au Soleil, à 1 UA ; les deux faces captent (normale ±Z de la pièce).</summary>
public sealed class SolarModule : PartModule
{
    public override string Type => "solar";

    public double Power = 1000.0;
    public double Output;

    /// <summary>Source constante (réacteur à fission) : ni orientation ni ombre.</summary>
    public bool Constant;

    /// <summary>Part de la source en service (0..1) : piles à combustible déconnectées par le
    /// poste. Non sauvegardée : le poste la recalcule.</summary>
    public double Scale = 1.0;

    public override string Status() => $"{Output:0} W";

    public override PartModule Clone() => (SolarModule)MemberwiseClone();
}

/// <summary>
/// Électricité d'un vaisseau : production des panneaux (selon leur orientation, la
/// distance au Soleil et l'ombre des corps), consommation des modules de commande
/// sans équipage, des antennes, foreuses et usines ; batteries tampon. À sec, les
/// machines s'arrêtent, les antennes se taisent et une sonde ne répond plus.
/// </summary>
public static class Electric
{
    public const double ProbeDraw = 30.0, AntennaDraw = 15.0, DrillDraw = 5_000.0, ConverterDraw = 8_000.0, ScannerDraw = 40.0;

    public static double Capacity(Vessel v) => v.Parts.Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().Sum(b => b.Capacity);

    public static double Stored(Vessel v) => v.Parts.Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().Sum(b => b.Stored);

    /// <summary>Charge des batteries d'un groupe (0 à 1 ; 1 sans batterie).</summary>
    public static double Charge(IReadOnlyList<Vessel> group)
    {
        var batteries = group.SelectMany(v => v.Parts).Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().ToList();
        var capacity = batteries.Sum(b => b.Capacity);
        return capacity > 0.0 ? batteries.Sum(b => b.Stored) / capacity : 1.0;
    }

    /// <summary>Le vaisseau a du courant (ou n'en a pas besoin : aucune batterie ni consommateur).</summary>
    public static bool Powered(Vessel v) => Capacity(v) <= 0.0 || Stored(v) > 0.01;

    public static double Demand(Vessel v)
    {
        var w = 0.0;
        if (!v.IsCrewed && v.Parts.Any(p => p.Module<CommandModule>() is not null))
            w += ProbeDraw;
        foreach (var p in v.Parts)
        {
            if (p.Module<AntennaModule>() is { } a)
                w += AntennaDraw * (a.Power >= 1e10 ? 6.0 : a.Relay ? 3.0 : 1.0);
            if (p.Module<DrillModule>() is { On: true } drill)
                w += DrillDraw * drill.Rate / (2000.0 / 3600.0); // 5 kW pour une foreuse de 2 t/h
            if (p.Module("scanner") is not null)
                w += ScannerDraw;
            if (p.Module<MassDriverModule>() is { On: true, Active: true } md)
                w += md.Power;
            if (p.Module<TrainModule>() is { Power: > 0.0 } loco)
                w += loco.Power;
            if (p.Module<ConverterModule>() is { On: true, Load: > 0.0 })
                w += ConverterDraw;
            if (p.Module<RecyclerModule>() is { } r && v.IsCrewed)
                w += r.Power;
            if (p.Module<CockpitModule>() is { Draw: > 0.0 } c && v.IsCrewed)
                w += c.Draw * Math.Clamp(c.DrawFactor, 0.0, 1.0);
        }
        return w;
    }

    /// <summary>
    /// Avance de <paramref name="dt"/> s : <paramref name="toSun"/> direction du Soleil
    /// (repère inertiel), <paramref name="sunDistance"/> en m, <paramref name="lit"/> hors de l'ombre.
    /// Renvoie la production (W).
    /// </summary>
    public static double Step(Vessel v, double dt, DVec3 toSun, double sunDistance, bool lit)
    {
        var produced = Produce(v, toSun, sunDistance, lit);
        Settle([v], produced, dt);
        return produced;
    }

    /// <summary>Production (W) des panneaux et générateurs du vaisseau, à cet instant.</summary>
    public static double Produce(Vessel v, DVec3 toSun, double sunDistance, bool lit, double dust = 1.0)
    {
        const double au = 1.495978707e11;
        var flux = lit ? Math.Min(au * au / Math.Max(sunDistance * sunDistance, 1.0), 10.0) * dust : 0.0;
        var produced = 0.0;
        foreach (var p in v.Parts)
        {
            if (p.Module<SolarModule>() is not { } s)
                continue;
            var n = (v.Attitude * p.Rotation).Rotate(DVec3.UnitZ);
            s.Output = (s.Constant ? s.Power : s.Power * flux * Math.Abs(n.Dot(toSun))) * Math.Clamp(s.Scale, 0.0, 1.0);
            produced += s.Output;
        }
        // Réacteurs à fusion : leur puissance suit leur régime du dernier pas (hélium-3 disponible).
        foreach (var c in v.Parts.Select(p => p.Module<ConverterModule>()).OfType<ConverterModule>())
            if (c.On && c.PowerOutput > 0.0)
                produced += c.PowerOutput * c.Load;
        return produced;
    }

    /// <summary>
    /// Bilan d'un groupe relié par des lignes électriques pendant <paramref name="dt"/> s :
    /// production moins consommation, l'excédent charge les batteries, le déficit les vide.
    /// </summary>
    public static void Settle(IReadOnlyList<Vessel> group, double produced, double dt)
    {
        var net = (produced - group.Sum(Demand)) * dt / 3600.0; // Wh
        foreach (var b in group.SelectMany(v => v.Parts).Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>())
        {
            var room = net > 0.0 ? Math.Min(net, b.Capacity - b.Stored) : Math.Max(net, -b.Stored);
            b.Stored += room;
            net -= room;
            if (Math.Abs(net) < 1e-9)
                break;
        }
    }

    /// <summary>
    /// Le groupe a du courant pour ses machines : de l'énergie en batterie, ou une
    /// production qui couvre la consommation. Un module isolé sans l'un ni l'autre est à l'arrêt.
    /// </summary>
    public static bool GroupPowered(IReadOnlyList<Vessel> group, double produced) =>
        group.SelectMany(v => v.Parts).Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().Sum(b => b.Stored) > 0.01
        || (produced > 0.0 && produced >= group.Sum(Demand));
}
