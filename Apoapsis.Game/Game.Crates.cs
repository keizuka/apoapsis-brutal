using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Objets portés à pied : caisse d'une ressource prise dans une colonie (25 kg ; 10 kg de pièces
/// de rechange), posée au sol puis ramassée, ou déposée dans un module ou un wagon qui l'accepte ;
/// échantillons de l'astronaute déposés dans un vaisseau proche.
/// </summary>
public sealed partial class Game
{
    /// <summary>Caisse portée : ressource et masse (kg).</summary>
    public sealed record Crate(string Resource, double Amount);

    /// <summary>Caisse posée au sol : identifiant, corps, position dans le repère du corps, contenu.</summary>
    public sealed record GroundCrate(string Id, string Body, DVec3 At, string Resource, double Amount);

    public const double CrateMass = 25.0, CrateReach = 3.0, DepositRange = 20.0;

    /// <summary>Caisses portées par les astronautes, par vaisseau.</summary>
    public Dictionary<string, Crate> Crates { get; } = [];

    /// <summary>Caisses posées au sol.</summary>
    public List<GroundCrate> GroundCrates { get; } = [];

    /// <summary>Caisse de l'astronaute actif (à pied), ou null.</summary>
    public Crate? HeldCrate => IsEva ? Crates.GetValueOrDefault(Vessel.Id) : null;

    /// <summary>Ressources qu'on peut prendre en caisse dans la colonie la plus proche (stock d'au moins une caisse).</summary>
    public IEnumerable<string> CrateResources()
    {
        if (!IsEva || !OnFoot || HeldCrate is not null)
            yield break;
        var group = ConstructionSupply();
        if (group is [{ } only] && only == Vessel)
            yield break;
        foreach (var r in Resources.All.Where(r => r != Resources.Spares && r != Resources.Propellant))
            if (ColonyEconomy.Available(group, r) >= CrateMass)
                yield return r;
    }

    /// <summary>Prend une caisse de 25 kg d'une ressource dans la colonie la plus proche ; "" ou la raison du refus.</summary>
    public string TakeCrate(string resource)
    {
        if (!IsEva || !OnFoot)
            return "Il faut être à pied.";
        if (HeldCrate is not null)
            return "Tu portes déjà une caisse.";
        if (resource == Resources.Spares)
            return TakeSparesCrate();
        var group = ConstructionSupply();
        if (group is [{ } only] && only == Vessel)
            return "Aucune colonie à moins de 500 m.";
        if (ColonyEconomy.Available(group, resource) < CrateMass)
            return $"La colonie n'a pas {CrateMass:0} kg de {Resources.Label(resource).ToLowerInvariant()}.";
        ColonyEconomy.Take(group, resource, CrateMass);
        Crates[Vessel.Id] = new Crate(resource, CrateMass);
        Log($"Caisse de {Resources.Label(resource).ToLowerInvariant()} prise ({CrateMass:0} kg)");
        return "";
    }

    /// <summary>Pose la caisse portée au sol, à ses pieds ; "" ou la raison du refus.</summary>
    public string DropCrate()
    {
        if (HeldCrate is not { } crate || !OnFoot)
            return "Tu ne portes pas de caisse.";
        var frame = BodyFrame.At(Vessel.RefBody, System.Ut);
        var feet = frame.ToBody(Vessel.Position);
        var field = GroundFor(Vessel.RefBody)?.Field;
        var dir = feet.Normalized();
        var ground = field is null ? feet.Length() - 1.0 : field.Radius + field.Height(dir);
        var face = frame.ToBody(Vessel.Position + Vessel.Attitude.Rotate(DVec3.UnitZ)) - feet;
        face = (face - dir * face.Dot(dir)).Normalized();
        GroundCrates.Add(new GroundCrate(Guid.NewGuid().ToString("N")[..12], Vessel.RefBody.Id, dir * ground + face * 0.6, crate.Resource, crate.Amount));
        Crates.Remove(Vessel.Id);
        Log($"Caisse de {CrateLabel(crate.Resource)} posée au sol");
        return "";
    }

    /// <summary>Caisse au sol à portée de main (3 m), la plus proche.</summary>
    public GroundCrate? CrateWithinReach()
    {
        if (!IsEva || HeldCrate is not null)
            return null;
        var feet = BodyFrame.At(Vessel.RefBody, System.Ut).ToBody(Vessel.Position);
        return GroundCrates.Where(g => g.Body == Vessel.RefBody.Id && (g.At - feet).Length() <= CrateReach)
            .MinBy(g => (g.At - feet).Length());
    }

    /// <summary>Ramasse la caisse au sol la plus proche ; "" ou la raison du refus.</summary>
    public string PickUpCrate()
    {
        if (CrateWithinReach() is not { } g)
            return "Aucune caisse à portée de main (3 m).";
        GroundCrates.Remove(g);
        Crates[Vessel.Id] = new Crate(g.Resource, g.Amount);
        Log($"Caisse de {CrateLabel(g.Resource)} ramassée");
        return "";
    }

    /// <summary>Module ou wagon à moins de 20 m qui accepte le contenu de la caisse portée.</summary>
    public Vessel? DepositTarget()
    {
        if (HeldCrate is not { } crate)
            return null;
        return Others.Where(o => o.RefBody == Vessel.RefBody && !o.IsDebris && (o.Position - Vessel.Position).Length() <= DepositRange + o.BoundingRadius)
            .Where(o => ColonyEconomy.Space(o, crate.Resource) >= crate.Amount)
            .MinBy(o => (o.Position - Vessel.Position).Length());
    }

    /// <summary>Dépose la caisse portée dans le module ou le wagon le plus proche qui l'accepte ; "" ou la raison du refus.</summary>
    public string DepositCrate()
    {
        if (HeldCrate is not { } crate)
            return "Tu ne portes pas de caisse.";
        if (DepositTarget() is not { } target)
            return $"Aucun module ni wagon à {DepositRange:0} m qui accepte {CrateLabel(crate.Resource)}.";
        ColonyEconomy.Add(target, crate.Resource, crate.Amount);
        Crates.Remove(Vessel.Id);
        Log($"Caisse de {CrateLabel(crate.Resource)} déposée dans {target.Name}");
        return "";
    }

    /// <summary>Vaisseau habitable à moins de 20 m où déposer les échantillons de l'astronaute.</summary>
    public Vessel? SampleTarget() =>
        !IsEva || Vessel.Samples.Count == 0 ? null
        : Others.Where(o => o.RefBody == Vessel.RefBody && !o.IsDebris && o.Parts.Any(p => p.CrewCapacity > 0)
                            && (o.Position - Vessel.Position).Length() <= DepositRange + o.BoundingRadius)
            .MinBy(o => (o.Position - Vessel.Position).Length());

    /// <summary>Dépose les échantillons de l'astronaute dans le vaisseau habitable le plus proche ; "" ou la raison du refus.</summary>
    public string DepositSamples()
    {
        if (SampleTarget() is not { } target)
            return "Aucun vaisseau habitable à 20 m.";
        var count = Vessel.Samples.Count;
        target.Samples.AddRange(Vessel.Samples);
        Vessel.Samples.Clear();
        Log($"{count} échantillon{(count > 1 ? "s" : "")} déposé{(count > 1 ? "s" : "")} dans {target.Name}");
        return "";
    }

    private static string CrateLabel(string resource) => Resources.Label(resource).ToLowerInvariant();
}
