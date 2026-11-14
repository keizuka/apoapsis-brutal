using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Colonies : production de tous les vaisseaux équipés (même loin, même en accéléré),
/// trous des foreuses dans le terrain, cartographie des gisements, fondation,
/// construction de vaisseaux sur place avec les matériaux et les ergols de la colonie.
/// </summary>
public sealed partial class Game
{
    /// <summary>Prospection de chaque corps survolé par un spectromètre (cases relevées et teneurs).</summary>
    public Dictionary<string, ResourceSurvey> Surveys { get; } = [];

    /// <summary>Lieu visé pour se poser (choisi sur la carte des gisements) : corps, latitude, longitude.</summary>
    public (string Body, double Lat, double Lon, string Label)? SurfaceTarget { get; set; }

    /// <summary>Gisements déjà annoncés au journal, par corps et ressource (directions dans le repère du corps).</summary>
    private readonly Dictionary<(string Body, string Resource), List<DVec3>> _announced = [];
    private readonly Dictionary<string, int> _hotspotVersion = [];

    public ResourceSurvey SurveyOf(CelestialBody body)
    {
        if (!Surveys.TryGetValue(body.Id, out var survey))
            Surveys[body.Id] = survey = new ResourceSurvey();
        return survey;
    }

    /// <summary>Distance au sol (m) et cap (degrés, 0 = nord) du vaisseau actif vers la cible de surface.</summary>
    public (double Distance, double Bearing)? TargetBearing()
    {
        if (SurfaceTarget is not { } target || target.Body != Vessel.RefBody.Id)
            return null;
        var frame = BodyFrame.At(Vessel.RefBody, System.Ut);
        var here = frame.ToBody(Vessel.Position).Normalized();
        var there = ResourceSurvey.Direction(target.Lat, target.Lon);
        var angle = Math.Acos(Math.Clamp(here.Dot(there), -1.0, 1.0));
        var north = (DVec3.UnitY - here * here.Y).Normalized();
        var east = north.Cross(here);
        var toward = there - here * here.Dot(there);
        var bearing = Math.Atan2(toward.Dot(east), toward.Dot(north)) * 180.0 / Math.PI;
        return (angle * Vessel.RefBody.Radius, (bearing + 360.0) % 360.0);
    }

    /// <summary>
    /// Spectromètres en orbite (tous nos vaisseaux, même loin et en accéléré) : la bande sous
    /// la trace au sol est relevée entre deux pas, échantillonnée le long de l'orbite.
    /// </summary>
    private void UpdateSurveys(double delta)
    {
        foreach (var v in new[] { Vessel }.Concat(Others))
        {
            if (v.IsDebris || v.Landed || !HasSurface(v.RefBody) || !v.Parts.Any(p => p.Module("scanner") is not null))
                continue;
            if (!Electric.Powered(v))
                continue;
            var body = v.RefBody;
            var floor = body.HasAtmosphere ? body.AtmoHeight : 10_000.0;
            var orbit = v.OsculatingOrbit;
            var period = orbit.Period();
            var survey = SurveyOf(body);
            var field = GroundFor(body)?.Field;
            var span = Math.Min(delta, double.IsFinite(period) ? period : delta);
            var altitudeNow = v.Position.Length() - body.Radius;
            var swathNow = ResourceSurvey.Swath(Math.Max(altitudeNow, floor), body.Radius);
            // Pas d'échantillonnage : la trace avance de moins d'une demi-bande.
            var step = double.IsFinite(period) ? Math.Max(period * swathNow / (2.0 * Math.PI) * 0.5, 0.5) : span;
            for (var t = System.Ut - span; t <= System.Ut + 1e-6; t += step)
            {
                var position = span > 1.0 ? orbit.PositionAt(t) : v.Position;
                var altitude = position.Length() - body.Radius;
                if (altitude <= floor || altitude >= body.Radius * 2.0)
                    continue;
                var dir = BodyFrame.At(body, t).ToBody(position);
                survey.Mark(body, dir, ResourceSurvey.Swath(altitude, body.Radius), field);
                if (span <= 1.0)
                    break;
            }
            AnnounceHotspots(body, survey);
        }
    }

    /// <summary>Annonce au journal les gisements remarquables nouvellement relevés.</summary>
    private void AnnounceHotspots(CelestialBody body, ResourceSurvey survey)
    {
        if (_hotspotVersion.GetValueOrDefault(body.Id, -1) == survey.Version)
            return;
        _hotspotVersion[body.Id] = survey.Version;
        var apart = Math.Cos(12.0 * Math.PI / 180.0);
        foreach (var h in survey.Hotspots(3))
        {
            if (!_announced.TryGetValue((body.Id, h.Resource), out var known))
                _announced[(body.Id, h.Resource)] = known = [];
            var dir = ResourceSurvey.Direction(h.Lat, h.Lon);
            if (known.Any(k => k.Dot(dir) > apart))
                continue; // même gisement, mieux cerné : déjà annoncé
            known.Add(dir);
            Log($"Prospection {body.Name} : {Resources.Label(h.Resource)} {Grade(h.Resource, h.Grade)} à {Place(h.Lat, h.Lon)}");
        }
    }

    public static string Grade(string resource, double fraction) =>
        resource == Resources.Helium3 ? $"{fraction * 1e6:0} ppm" : $"{fraction * 100.0:0.0} %";

    public static string Place(double lat, double lon) =>
        $"{Math.Abs(lat):0}° {(lat >= 0 ? "N" : "S")}, {Math.Abs(lon):0}° {(lon >= 0 ? "E" : "O")}";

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

    /// <summary>Vaisseaux qui ont eu du courant pour leurs machines au dernier pas (par identifiant).</summary>
    private readonly Dictionary<string, bool> _powered = [];

    /// <summary>Le vaisseau (ou son réseau électrique) a du courant pour ses foreuses et usines.</summary>
    public bool MachinesPowered(Vessel v) => _powered.GetValueOrDefault(v.Id, Electric.Powered(v));

    /// <summary>
    /// Électricité de tous nos vaisseaux : Soleil (distance, ombre des corps), panneaux,
    /// générateurs, batteries ; production et batteries mises en commun sur chaque réseau
    /// de lignes électriques.
    /// </summary>
    private void UpdatePower(double delta)
    {
        if (delta <= 0.0 || System.GetBody("sun") is not { } sun)
            return;
        var sunAbs = System.AbsolutePosition(sun, System.Ut);
        _powered.Clear();
        foreach (var group in ColonyNetwork.Groups(Fleet(), Links, LinkKind.Power))
        {
            var produced = 0.0;
            foreach (var v in group)
            {
                var abs = System.AbsolutePosition(v.RefBody, System.Ut) + v.Position;
                var toSun = sunAbs - abs;
                var distance = toSun.Length();
                var lit = CommNetwork.LineOfSight(System, System.Ut, abs, sunAbs - toSun / distance * (sun.Radius * 1.01));
                produced += Electric.Produce(v, toSun / distance, distance, lit);
            }
            Electric.Settle(group, produced, delta);
            var on = Electric.GroupPowered(group, produced);
            foreach (var v in group)
                _powered[v.Id] = on;
        }
    }

    private void UpdateColonies(double delta)
    {
        if (delta <= 0.0)
            return;
        PruneLinks();
        UpdatePower(delta);
        foreach (var group in ColonyNetwork.Groups(Fleet(), Links, LinkKind.Pipe))
        {
            if (!group.Any(v => v.Parts.Any(p => p.Module<DrillModule>() is not null || p.Module<ConverterModule>() is not null)))
                continue;
            ColonyEconomy.Step(group, delta, v => v.Landed && !IsCarried(v) ? Deposits.Under(v, System.Ut, GroundFor(v.RefBody)?.Field) : null,
                MachinesPowered, v => Links.Count(l => l.Kind == LinkKind.Pipe && (l.A == v.Id || l.B == v.Id)) * ColonyNetwork.PipeRate);
            foreach (var v in group)
                if (v.Landed && !IsCarried(v) && GroundFor(v.RefBody)?.Field is { } field)
                    Dig(v, field);
        }
        UpdateMassDrivers(delta);
        UpdateSurveys(delta);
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
            if (craft.Editor == "hangar")
            {
                // Rover, train : à plat sur ses roues (Z vers le haut), lâché de 1,5 m.
                var forward = spot.AnyPerpendicular().Normalized();
                vessel.Attitude = DQuat.FromBasis(forward.Cross(spot), forward, spot);
                vessel.Position = spot * (colony.RefBody.Radius + level + 1.5);
            }
            else
            {
                vessel.Attitude = DQuat.FromTo(DVec3.UnitY, spot);
                vessel.Position = spot * (colony.RefBody.Radius + level + 0.3 + vessel.CenterOfMassLocal.Y);
            }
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
