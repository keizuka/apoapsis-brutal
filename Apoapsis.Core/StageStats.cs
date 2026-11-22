namespace Apoapsis.Core;

/// <summary>Bilan d'un étage : Δv vide/au sol, TWR au décollage, masse, durée.</summary>
public readonly record struct StageInfo(
    int Stage,
    double DvVac,
    double DvAsl,
    double TwrAsl,
    double Mass0,
    double Burn);

/// <summary>
/// Étagement automatique et bilan Δv / TWR, port fidèle de
/// <c>core/vessel/stage_stats.gd</c> : les moteurs les plus profonds s'allument
/// d'abord, un découpleur en pile se déclenche avec le niveau supérieur, les
/// boosters radiaux sont largués juste après le cœur.
/// </summary>
public static class StageStats
{
    public const double G0 = 9.80665;

    /// <summary>Nombre de découpleurs entre la pièce et la racine (pièce comprise).</summary>
    public static int Depth(Part p)
    {
        var d = 0;
        for (var q = p; q is not null; q = q.Parent)
            if (q.Module("decoupler") is not null)
                d++;
        return d;
    }

    private static bool UnderRadial(Part p)
    {
        for (var q = p; q is not null; q = q.Parent)
            if (q.Module("decoupler") is { } dec)
                return q.IsRadial;
        return false;
    }

    /// <summary>Un découpleur coupe l'alimentation, sauf s'il laisse passer les ergols.</summary>
    public static bool Cuts(Part p) =>
        p.Module<DecouplerModule>() is { Crossfeed: false };

    /// <summary>
    /// Groupes d'alimentation : composantes connexes de l'arbre, coupées
    /// au-dessus de chaque découpleur (le découpleur reste avec le groupe du bas).
    /// </summary>
    public static void AssignSegments(IReadOnlyList<Part> parts)
    {
        foreach (var p in parts)
            p.Segment = -1;

        var seg = 0;
        foreach (var p in parts)
        {
            if (p.Segment >= 0)
                continue;
            var root = p;
            while (root.Parent is not null && parts.Contains(root.Parent) && !Cuts(root))
                root = root.Parent;
            Flood(root, seg, parts);
            seg++;
        }
    }

    private static void Flood(Part p, int seg, IReadOnlyList<Part> parts)
    {
        p.Segment = seg;
        foreach (var c in p.Children)
            if (parts.Contains(c) && c.Segment < 0 && !Cuts(c))
                Flood(c, seg, parts);
    }

    /// <summary>Étagement automatique (mêmes règles que le jeu Godot).</summary>
    public static void AutoStage(IReadOnlyList<Part> parts)
    {
        var keys = new SortedSet<double>();
        var keyOf = new Dictionary<Part, double>();

        foreach (var p in parts)
        {
            var isEngine = p.Module("engine") is not null;
            var isDecoupler = p.Module("decoupler") is not null;

            // Coiffe : larguée à son propre étage, après l'allumage de l'étage qui la
            // porte et avant la séparation de la charge.
            if (p.Module("fairing") is not null)
            {
                keyOf[p] = Depth(p) - 0.5;
                keys.Add(keyOf[p]);
                continue;
            }

            // Les parachutes et modules non propulsifs ne font pas d'étage.
            if (!isEngine && !isDecoupler)
            {
                p.Stage = -1;
                continue;
            }

            var d = Depth(p);
            double k;
            if (isDecoupler)
                k = p.IsRadial ? d - 1 - 0.5 : d - 1;
            else
                k = UnderRadial(p) ? d - 1 : d;

            keyOf[p] = k;
            keys.Add(k);
        }

        var sorted = keys.ToList();
        for (var i = 0; i < parts.Count; i++)
            if (keyOf.TryGetValue(parts[i], out var k))
                parts[i].Stage = sorted.IndexOf(k);
    }

    /// <summary>Nom lisible d'un type d'ergols (« kerolox » → « LOX / kérosène »).</summary>
    public static string FuelName(string fuel) =>
        PartDesign.Propellants.FirstOrDefault(p => p.Id == fuel).Name ?? fuel;

    /// <summary>
    /// Moteurs typés sans réservoir à leurs ergols dans leur segment d'alimentation, et réservoirs
    /// typés qu'aucun moteur du segment ne peut brûler (segments déjà calculés).
    /// </summary>
    public static List<string> FuelProblems(IReadOnlyList<Part> parts)
    {
        var problems = new List<string>();
        var engines = parts.Where(p => p.Module<EngineModule>() is { Solid: false }).ToList();
        var tanks = parts.Where(p => p.Module<TankModule>() is not null).ToList();
        foreach (var p in engines)
        {
            var e = p.Module<EngineModule>()!;
            foreach (var need in e.Combined ? new[] { e.Fuel, e.OtherFuel } : [e.Fuel])
                if (need.Length > 0 && !tanks.Any(t => t.Segment == p.Segment && t.Module<TankModule>()!.Feeds(need)))
                    problems.Add($"{p.Name} : aucun réservoir {FuelName(need)} relié");
        }
        // Réacteurs : surface d'entrée d'air contre leur besoin à plein régime.
        var jets = parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().Where(e => e.AirBreathing || e.Combined).ToList();
        if (jets.Count > 0)
        {
            var need = jets.Sum(e => e.IntakeNeed * e.ThrustLimit);
            var area = parts.Select(p => p.Module<IntakeModule>()).OfType<IntakeModule>().Sum(i => i.Area); // au décollage
            if (area <= 0.0)
                problems.Add("Réacteurs sans entrée d'air : ils ne pousseront pas");
            else if (area < need * 0.999)
                problems.Add($"Entrées d'air : {area:0.0#} m² pour {need:0.0#} m² demandés, poussée réduite à {area / need * 100.0:0} %");
        }
        foreach (var p in tanks)
        {
            var t = p.Module<TankModule>()!;
            var same = engines.Where(q => q.Segment == p.Segment).Select(q => q.Module<EngineModule>()!).ToList();
            if (t.Fuel.Length > 0 && same.Count > 0 && !same.Any(e => t.Feeds(e.Fuel) || (e.Combined && t.Feeds(e.OtherFuel))))
                problems.Add($"{p.Name} : {FuelName(t.Fuel)}, aucun moteur ne le brûle");
        }
        return problems;
    }

    /// <summary>
    /// Bilan par étage, du premier allumé (numéro le plus haut) au dernier.
    /// Les réservoirs sont consommés en simulation jusqu'à épuisement du groupe
    /// alimentant les moteurs allumés, puis les pièces larguées sont retirées.
    /// </summary>
    public static (List<StageInfo> Stages, double DvVac, double DvAsl) Compute(
        IReadOnlyList<Part> parts, double gSurface = G0)
    {
        var fuel = new Dictionary<Part, double>();
        var attached = new HashSet<Part>();
        var maxStage = -1;

        foreach (var p in parts)
        {
            attached.Add(p);
            if (p.Module<TankModule>() is { } t)
                fuel[p] = t.Amount;
            maxStage = Math.Max(maxStage, p.Stage);
        }

        var stages = new List<StageInfo>();
        var totalVac = 0.0;
        var totalAsl = 0.0;

        for (var s = maxStage; s >= 0; s--)
        {
            // Pièces larguées quand l'étage s-1 s'active.
            var dropping = new HashSet<Part>();
            foreach (var p in parts)
                if (attached.Contains(p) && p.Stage == s - 1 && p.Module("decoupler") is not null && p.Parent is not null)
                    foreach (var q in Part.Subtree(p))
                        dropping.Add(q);

            var mass0 = Mass(parts, attached, fuel);
            var info = new StageInfo(s, 0.0, 0.0, 0.0, mass0, 0.0);

            var thrustAsl0 = 0.0;
            foreach (var e in Engines(parts, attached, s))
                thrustAsl0 += e.ThrustVac * e.IspSl / e.IspVac; // réacteur : poussée au point fixe
            info = info with { TwrAsl = mass0 > 0.0 ? thrustAsl0 / (mass0 * gSurface) : 0.0 };

            for (var guard = 0; guard < 16; guard++)
            {
                // Δv dans le vide : les réacteurs n'y poussent pas.
                var active = Engines(parts, attached, s)
                    .Where(e => e.VacuumMode() is { } m && GroupFuel(parts, attached, fuel, e.Part.Segment, m.Fuel) > 0.0)
                    .ToList();
                if (active.Count == 0)
                    break;

                var dropHasFuel = dropping.Any(p => fuel.GetValueOrDefault(p) > 0.0);
                var anyDropEngine = active.Any(e => dropping.Contains(e.Part));
                if (dropping.Count > 0 && anyDropEngine && !dropHasFuel)
                    break;

                // Débit par segment et par ergols : un moteur ne vide que les réservoirs qui lui conviennent.
                var rate = new Dictionary<(int Seg, string Fuel), double>();
                var f = 0.0;
                var fAsl = 0.0;
                var mdot = 0.0;
                foreach (var e in active)
                {
                    var vac = e.VacuumMode()!.Value;
                    var md = vac.Thrust / (vac.IspVac * G0);
                    var key = (e.Part.Segment, vac.Fuel);
                    rate[key] = rate.GetValueOrDefault(key) + md;
                    mdot += md;
                    f += vac.Thrust;
                    fAsl += vac.Thrust * vac.IspSl / vac.IspVac;
                }

                var t = double.PositiveInfinity;
                foreach (var ((seg, type), r) in rate)
                    t = Math.Min(t, GroupFuel(parts, attached, fuel, seg, type) / r);

                var m0 = Mass(parts, attached, fuel);
                foreach (var ((seg, type), r) in rate)
                    Consume(parts, attached, fuel, seg, type, r * t);
                var m1 = Mass(parts, attached, fuel);
                if (m1 <= 0.0 || m0 <= m1 || !double.IsFinite(t))
                    break;

                info = info with
                {
                    DvVac = info.DvVac + f / mdot * Math.Log(m0 / m1),
                    DvAsl = info.DvAsl + fAsl / mdot * Math.Log(m0 / m1),
                    Burn = info.Burn + t,
                };

                if (anyDropEngine && dropping.Count > 0 && !dropping.Any(p => fuel.GetValueOrDefault(p) > 0.0))
                    break;
            }

            foreach (var p in dropping)
                attached.Remove(p);

            totalVac += info.DvVac;
            totalAsl += info.DvAsl;
            stages.Add(info);
        }

        return (stages, totalVac, totalAsl);
    }

    private static IEnumerable<EngineModule> Engines(IReadOnlyList<Part> parts, HashSet<Part> attached, int s)
    {
        foreach (var p in parts)
            if (attached.Contains(p) && p.Stage >= s && p.Module<EngineModule>() is { } e)
                yield return e;
    }

    private static double Mass(IReadOnlyList<Part> parts, HashSet<Part> attached, Dictionary<Part, double> fuel)
    {
        var m = 0.0;
        foreach (var p in parts)
            if (attached.Contains(p))
                m += p.DryMass + fuel.GetValueOrDefault(p);
        return m;
    }

    private static double GroupFuel(IReadOnlyList<Part> parts, HashSet<Part> attached, Dictionary<Part, double> fuel, int seg, string type)
    {
        var f = 0.0;
        foreach (var p in parts)
            if (attached.Contains(p) && p.Segment == seg && Feeds(p, type))
                f += fuel.GetValueOrDefault(p);
        return f;
    }

    private static bool Feeds(Part p, string type) => p.Module<TankModule>() is not { } t || t.Feeds(type);

    private static void Consume(IReadOnlyList<Part> parts, HashSet<Part> attached, Dictionary<Part, double> fuel, int seg, string type, double amount)
    {
        foreach (var p in parts)
        {
            if (amount <= 0.0)
                return;
            if (!attached.Contains(p) || p.Segment != seg || !Feeds(p, type))
                continue;
            var have = fuel.GetValueOrDefault(p);
            if (have <= 0.0)
                continue;
            var take = Math.Min(have, amount);
            fuel[p] = have - take;
            amount -= take;
        }
    }
}
