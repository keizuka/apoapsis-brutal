using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Colonies : production de tous les vaisseaux équipés (même loin, même en accéléré),
/// trous des foreuses dans le terrain, cartographie des gisements, fondation,
/// construction de vaisseaux sur place avec les matériaux et les ergols de la colonie.
/// </summary>
public sealed partial class Game
{
    /// <summary>Corps dont les gisements ont été cartographiés (spectromètre en orbite).</summary>
    public HashSet<string> ScannedBodies { get; } = [];

    /// <summary>Vaisseaux fondés en colonie (actif compris).</summary>
    public IEnumerable<Vessel> Colonies =>
        new[] { Vessel }.Concat(Others).Where(v => v.Parts.Any(p => p.Module<ColonyCoreModule>() is { Founded: true }));

    public static string? ColonyName(Vessel v) =>
        v.Parts.Select(p => p.Module<ColonyCoreModule>()).FirstOrDefault(c => c is { Founded: true })?.ColonyName;

    /// <summary>Contrats du programme spatial et crédits.</summary>
    public Missions Missions { get; private set; } = new();

    /// <summary>Fumée au décollage et traînées de condensation.</summary>
    public Smoke Smoke { get; } = new();

    /// <summary>Pilote automatique (ascension, atterrissage).</summary>
    public Autopilot Autopilot { get; } = new();

    /// <summary>Réseau de communication (antennes, relais, stations au sol).</summary>
    public CommNetwork Network { get; } = new();

    /// <summary>Le vaisseau actif obéit : équipage à bord, ou liaison avec le sol.</summary>
    public bool CanControl => !IsPassenger && (Vessel.IsCrewed || (Network.ConnectionOf(Vessel).Connected && Electric.Powered(Vessel)));

    /// <summary>Électricité de tous nos vaisseaux : Soleil (distance, ombre des corps), panneaux, batteries.</summary>
    private void UpdatePower(double delta)
    {
        if (delta <= 0.0 || System.GetBody("sun") is not { } sun)
            return;
        var sunAbs = System.AbsolutePosition(sun, System.Ut);
        foreach (var v in new[] { Vessel }.Concat(Others))
        {
            if (v.IsDebris)
                continue;
            var abs = System.AbsolutePosition(v.RefBody, System.Ut) + v.Position;
            var toSun = sunAbs - abs;
            var distance = toSun.Length();
            var lit = CommNetwork.LineOfSight(System, System.Ut, abs, sunAbs - toSun / distance * (sun.Radius * 1.01));
            Electric.Step(v, delta, toSun / distance, distance, lit);
        }
    }

    private void UpdateColonies(double delta)
    {
        if (delta <= 0.0)
            return;
        UpdatePower(delta);
        foreach (var v in new[] { Vessel }.Concat(Others))
        {
            if (v.IsDebris || !v.Parts.Any(p => p.Module<DrillModule>() is not null || p.Module<ConverterModule>() is not null))
                continue;
            var field = GroundFor(v.RefBody)?.Field;
            var ground = v.Landed ? Deposits.Under(v, System.Ut, field) : null;
            ColonyEconomy.Step(v, delta, ground);
            if (field is not null && v.Landed)
                Dig(v, field);
        }

        // Spectromètre en orbite (hors atmosphère, à moins de 3 rayons) : carte des gisements.
        if (!ScannedBodies.Contains(Vessel.RefBody.Id) && !Vessel.Landed
            && Vessel.Parts.Any(p => p.Module("scanner") is not null))
        {
            var altitude = Vessel.Position.Length() - Vessel.RefBody.Radius;
            var floor = Vessel.RefBody.HasAtmosphere ? Vessel.RefBody.AtmoHeight : 10_000.0;
            if (altitude > floor && altitude < Vessel.RefBody.Radius * 2.0 && HasSurface(Vessel.RefBody))
            {
                ScannedBodies.Add(Vessel.RefBody.Id);
                Log($"Gisements de {Vessel.RefBody.Name} cartographiés");
            }
        }
    }

    /// <summary>Les foreuses creusent : le trou sous chacune grandit avec la matière remuée.</summary>
    private void Dig(Vessel v, TerrainField field)
    {
        const double density = 1600.0; // kg/m³ de sol foisonné
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        foreach (var part in v.Parts)
        {
            if (part.Module<DrillModule>() is not { } drill || drill.Dug <= 0.0)
                continue;
            var radius = Math.Min(Math.Cbrt(3.0 * drill.Dug / density / (4.0 * Math.PI)), 3.0);
            if (radius < drill.HoleRadius + 0.3)
                continue;
            drill.HoleRadius = radius;

            var tip = v.Position + v.Attitude.Rotate(part.Position - v.CenterOfMassLocal
                                                     + part.Rotation.Rotate(-DVec3.UnitY * (part.Height * 0.5)));
            var dir = frame.ToBody(tip).Normalized();
            var ground = dir * (field.Radius + field.Height(dir));
            field.Excavate(ground - dir * (radius * 0.35), radius);
        }
    }

    /// <summary>Fonde une colonie avec le vaisseau actif (il doit porter un module de fondation).</summary>
    public string Found(string name)
    {
        if (Vessel.Parts.Select(p => p.Module<ColonyCoreModule>()).FirstOrDefault(c => c is not null) is not { } core)
            return "Il faut un module de fondation (Ancre).";
        if (core.Founded)
            return $"Déjà la colonie {core.ColonyName}.";
        if (!Vessel.Landed && Vessel.Position.Length() - Vessel.RefBody.Radius < (Vessel.RefBody.HasAtmosphere ? Vessel.RefBody.AtmoHeight : 10_000.0))
            return "Pose-toi, ou monte en orbite stable, pour fonder une colonie.";
        core.Founded = true;
        core.ColonyName = string.IsNullOrWhiteSpace(name) ? $"Colonie {Vessel.RefBody.Name}" : name.Trim();
        core.FoundedUt = System.Ut;
        Vessel.Name = core.ColonyName;
        Log($"Colonie fondée : {core.ColonyName}");
        return "";
    }

    /// <summary>Coût d'un plan construit sur place : matériaux = masse à vide, ergols = réservoirs pleins.</summary>
    public (double Materials, double Propellant) BuildCost(Craft craft)
    {
        var v = Vessel.FromCraft(craft, Catalog);
        var materials = v.Parts.Sum(p => p.DryMass);
        var propellant = v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().Sum(t => t.Capacity);
        return (materials, propellant);
    }

    /// <summary>
    /// Construit <paramref name="craft"/> à côté de la colonie (posé debout, ou en orbite
    /// à 200 m) en payant matériaux et ergols ; le nouveau vaisseau passe aux commandes.
    /// Renvoie un message d'erreur, ou "" si c'est fait.
    /// </summary>
    public string BuildAt(Vessel colony, Craft craft)
    {
        if (!colony.Parts.Any(p => p.Module("shipyard") is not null))
            return "La colonie n'a pas de chantier.";
        var (materials, propellant) = BuildCost(craft);
        var haveMaterials = ColonyEconomy.Available(colony, Resources.Materials);
        var haveProp = ColonyEconomy.Available(colony, Resources.Propellant);
        if (haveMaterials < materials)
            return $"Matériaux insuffisants : {materials / 1000.0:0.0} t requises, {haveMaterials / 1000.0:0.0} t en stock.";

        var vessel = Vessel.FromCraft(craft, Catalog) ?? throw new InvalidOperationException("plan vide");
        ColonyEconomy.Take(colony, Resources.Materials, materials);
        // Ergols : ce que la colonie peut fournir, réparti dans les réservoirs.
        var fuel = ColonyEconomy.Take(colony, Resources.Propellant, Math.Min(propellant, haveProp));
        var tanks = vessel.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().ToList();
        foreach (var t in tanks)
            t.Amount = propellant > 0.0 ? t.Capacity * fuel / propellant : 0.0;
        colony.Rebuild();

        vessel.RefBody = colony.RefBody;
        vessel.Ut = System.Ut;
        vessel.Ground = GroundFor(colony.RefBody);
        vessel.CurrentStage = vessel.MaxStage + 1;
        vessel.Rebuild();

        var up = colony.Position.Normalized();
        var side = up.AnyPerpendicular().Normalized();
        if (colony.Landed && GroundFor(colony.RefBody) is { } ground)
        {
            // Au sol : à côté de la colonie, hors de son emprise, debout sur une dalle aplanie.
            var spot = (colony.Position + side * (colony.BoundingRadius + vessel.BoundingRadius + 15.0)).Normalized();
            var frame = BodyFrame.At(colony.RefBody, System.Ut);
            var level = ground.Field.FlattenPad(frame.ToBody(spot), Math.Max(vessel.BoundingRadius * 1.5, 12.0));
            vessel.Attitude = DQuat.FromTo(DVec3.UnitY, spot);
            vessel.Position = spot * (colony.RefBody.Radius + level + 0.3 + vessel.CenterOfMassLocal.Y);
            vessel.Velocity = Vessel.SurfaceVelocity(colony.RefBody, vessel.Position);
        }
        else
        {
            vessel.Attitude = colony.Attitude;
            vessel.Position = colony.Position + side * (colony.BoundingRadius + vessel.BoundingRadius + 200.0);
            vessel.Velocity = colony.Velocity;
        }

        Others.Add(Vessel);
        Vessel = vessel;
        Craft = craft;
        Target = colony;
        Log($"{craft.Name} construit à {ColonyName(colony) ?? colony.Name} ({materials / 1000.0:0.0} t de matériaux, {fuel / 1000.0:0.0} t d'ergols)");
        return "";
    }
}
