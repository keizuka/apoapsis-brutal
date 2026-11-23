namespace Apoapsis.Core;

/// <summary>Modes du SAS (asservissement d'attitude).</summary>
public enum SasMode
{
    /// <summary>Maintien de l'attitude au moment de l'activation.</summary>
    Stability,
    Prograde,
    Retrograde,
    RadialOut,
    RadialIn,
    NormalPlus,
    NormalMinus,

    /// <summary>Vise la poussée du nœud de manœuvre (<see cref="Vessel.ManeuverTarget"/>).</summary>
    Maneuver,
}

/// <summary>
/// Vaisseau : un corps rigide composé de pièces (pile et radiales), avec ses
/// systèmes — ergols, moteurs, RCS, roues de réaction, étagement — et un état
/// physique explicite (position/vitesse relatifs au corps de référence,
/// attitude, vitesse angulaire).
///
/// Deux modes de propagation :
/// <list type="bullet">
///   <item>physique (warp ×1) : gravité + poussée + couple, pas de temps ≤ 20 ms ;</item>
///   <item>rails (warp supérieur) : orbite képlérienne analytique, comme dans KSP
///   (la poussée est coupée pendant l'accélération du temps).</item>
/// </list>
/// Port de <c>core/vessel/vessel.gd</c>, sans atmosphère ni thermique ; le
/// contact avec le sol est dans <c>Vessel.Ground.cs</c>.
/// </summary>
public sealed partial class Vessel
{
    /// <summary>Astronaute équipé du MMU (fauteuil propulsé, sorties depuis la navette) : jets plus forts, réserve d'azote.</summary>
    public bool Mmu { get; set; }

    private const double G0 = 9.80665;

    public string Name { get; set; } = "Vaisseau";

    /// <summary>Identifiant stable (sauvegardes, multijoueur).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Multijoueur : nom du joueur qui pilote ce vaisseau ailleurs (null : à nous).</summary>
    public string? Owner { get; set; }

    /// <summary>Vaisseau d'origine d'une pièce séparée (identifiant du premier de la lignée), null
    /// pour un vaisseau lancé tel quel : deux morceaux du même lanceur partagent la même lignée.</summary>
    public string? Lineage { get; set; }

    /// <summary>Lignée du vaisseau : celle dont il est issu, ou lui-même.</summary>
    public string LineageId => Lineage ?? Id;

    /// <summary>Corps dont la sphère d'influence contient le vaisseau.</summary>
    public CelestialBody RefBody { get; set; } = null!;

    public List<Part> Parts { get; } = [];

    // — État physique (repère inertiel du corps de référence, mètres) —

    /// <summary>Position du centre de masse relative à <see cref="RefBody"/>.</summary>
    public DVec3 Position;

    /// <summary>Vitesse du centre de masse relative à <see cref="RefBody"/>.</summary>
    public DVec3 Velocity;

    /// <summary>Attitude local → monde (l'axe +Y local est le nez).</summary>
    public DQuat Attitude = DQuat.Identity;

    /// <summary>Vitesse angulaire dans le repère local (rad/s).</summary>
    public DVec3 AngularVelocity;

    /// <summary>Instant de validité de l'état (s depuis J2000).</summary>
    public double Ut;

    // — Commandes —
    public double Throttle;
    public DVec3 UserControl;   // couple voulu (x tangage, y roulis, z lacet), -1..1
    public DVec3 Control;       // couple effectivement appliqué (local)
    public DVec3 Translate;     // translation RCS voulue (x droite, y nez, z haut)
    public bool SasOn;
    public SasMode SasMode = SasMode.Stability;
    public bool RcsOn;

    // — Étagement —
    public int CurrentStage = -1;
    public bool IsDebris;

    /// <summary>Apparence d'un astronaute (modèle articulé d'une autre pièce, ex. tenue de ville
    /// au centre spatial) ; null : celle de sa pièce. Ne change ni la masse ni le comportement.</summary>
    public Part? Avatar;

    // — Masses / géométrie (recalculées par Rebuild) —
    public double Mass = 1.0;

    /// <summary>Masse portée hors des pièces (module suspendu à une grue), ajoutée à <see cref="Mass"/> au recalcul.</summary>
    public double CarriedMass;
    public double DryMass;
    public double FuelMass;
    public DVec3 CenterOfMassLocal;
    public DVec3 Inertia = new(1.0, 1.0, 1.0);
    public double TotalHeight;

    // — Environnement (renseigné par la physique) —
    public double AltitudeM;

    /// <summary>Accélération ressentie (m/s², tout sauf la gravité) : les « g » du MFD.</summary>
    public DVec3 ProperAcceleration { get; private set; }
    public double PressureAtm;
    public double Density;

    private readonly List<Part> _tankOrder = [];
    private DQuat _sasHold = DQuat.Identity;
    private DVec3 _sasBias;
    private bool _sasWasActive;

    public int MaxStage
    {
        get
        {
            var m = -1;
            foreach (var p in Parts)
                m = Math.Max(m, p.Stage);
            return m;
        }
    }

    /// <summary>Nez du vaisseau dans le repère du corps de référence.</summary>
    public DVec3 Nose => Attitude.Rotate(DVec3.UnitY);

    /// <summary>Orbite osculatrice courante (recalculée depuis l'état).</summary>
    public Orbit OsculatingOrbit => Orbit.FromState(Position, Velocity, RefBody.Mu, Ut);

    public double Altitude(double ut) => RelativePosition(ut).Length() - RefBody.Radius;

    public double Apoapsis() => OsculatingOrbit.Apoapsis();

    public double Periapsis() => OsculatingOrbit.Periapsis();

    public double Period() => OsculatingOrbit.Period();

    public DVec3 RelativePosition(double ut) =>
        ut == Ut ? Position : OsculatingOrbit.PositionAt(ut);

    public DVec3 RelativeVelocity(double ut) =>
        ut == Ut ? Velocity : OsculatingOrbit.VelocityAt(ut);

    public IEnumerable<EngineModule> ActiveEngines =>
        Parts.Select(p => p.Module("engine")).OfType<EngineModule>().Where(e => e.Active);

    public double RemainingFuel => Parts.Sum(p => p.Module<TankModule>()?.Amount ?? 0.0);

    public double RemainingMonopropellant => Parts.Sum(p => p.Module<RcsModule>()?.Amount ?? 0.0);

    /// <summary>Position locale du poste de pilotage (sommet du plus haut module de commande).</summary>
    public DVec3 CockpitLocal
    {
        get
        {
            Part? best = null;
            foreach (var p in Parts)
                if (p.Module<CommandModule>() is not null && (best is null || p.Position.Y > best.Position.Y))
                    best = p;
            if (best is null)
                return new DVec3(0.0, TotalHeight, 0.0);
            return new DVec3(best.Position.X, best.Position.Y + best.Height * 0.35, best.Position.Z);
        }
    }

    /// <summary>Numéro du prochain étage à allumer, ou -1 s'il n'y en a plus.</summary>
    public int NextStage => CurrentStage > 0 ? CurrentStage - 1 : -1;

    // — Construction -----------------------------------------------------------

    /// <summary>Construit le vaisseau depuis un plan ; les pièces inconnues sont remplacées.</summary>
    public static Vessel FromCraft(Craft craft, PartCatalog catalog)
    {
        catalog.Embed(new System.Text.Json.Nodes.JsonArray([.. craft.CustomParts.Select(c => (System.Text.Json.Nodes.JsonNode)c.DeepClone())]));
        craft.Normalize(catalog);
        var v = new Vessel
        {
            Name = craft.Name,
            CurrentStage = -1,
            IsDebris = craft.Editor == "debris",
            GearDown = craft.GearDown,
        };

        foreach (var entry in craft.Parts)
        {
            var part = catalog.Create(entry.PartId);
            if (part is null)
            {
                part = new Part
                {
                    Id = entry.PartId,
                    Name = entry.PartId,
                    Category = "Divers",
                    DryMass = 100.0,
                    Height = 1.0,
                    Radius = 0.5,
                    RadiusTop = 0.5,
                    Cr = 0.6f, Cg = 0.6f, Cb = 0.6f,
                };
            }

            part.Stage = entry.Stage;
            part.Position = entry.Pos;
            part.Rotation = entry.Rot;
            if (part.Module<TankModule>() is { } tank && entry.Fuel is { } fuel)
                tank.Amount = Math.Clamp(fuel, 0.0, tank.Capacity);
            if (part.Module<RcsModule>() is { } rcs && entry.Mono is { } mono)
                rcs.Amount = Math.Clamp(mono, 0.0, rcs.Capacity);
            if (part.Module<StorageModule>() is { } storage && entry.Stock is { } stock && stock > 0.0)
            {
                var amount = Math.Min(stock, storage.Capacity);
                string[] kinds = storage.Kind switch
                {
                    "brut" => [Resources.Regolith],
                    "vie" => [Resources.Water, Resources.Oxygen, Resources.Food],
                    _ => [storage.Kind],
                };
                storage.Contents = kinds.ToDictionary(k => k, _ => amount / kinds.Length);
            }
            if (part.Module<EngineModule>() is { } engine && entry.Active)
                engine.Active = true;
            if (!craft.GearDown && part.Module<WheelModule>() is { } wheel)
                wheel.Extension = 0.0; // train rentré dès le lancement
            foreach (var (key, value) in entry.Settings)
                Tweaks.Set(part, key, value);

            v.Parts.Add(part);
        }

        // Liens d'arbre.
        for (var i = 0; i < craft.Parts.Count && i < v.Parts.Count; i++)
        {
            var pi = craft.Parts[i].Parent;
            if (pi >= 0 && pi < v.Parts.Count)
            {
                v.Parts[i].Parent = v.Parts[pi];
                v.Parts[i].ParentIndex = pi;
                v.Parts[pi].Children.Add(v.Parts[i]);
            }
        }

        // Origine = point le plus bas (comme le jeu Godot).
        var low = double.PositiveInfinity;
        foreach (var p in v.Parts)
            low = Math.Min(low, p.Position.Y - p.Height * 0.5);
        if (double.IsFinite(low))
            foreach (var p in v.Parts)
                p.Position = new DVec3(p.Position.X, p.Position.Y - low, p.Position.Z);

        v.Rebuild();
        // Un plan sans étagement (nouvelle pile de l'atelier) est étagé automatiquement.
        if (v.Parts.All(p => p.Stage < 0))
            StageStats.AutoStage(v.Parts);
        if (v.CurrentStage < 0)
            v.CurrentStage = v.MaxStage + 1;
        return v;
    }

    /// <summary>Recalcule segments d'alimentation, masses, centre de masse et inertie.</summary>
    /// <summary>Au moins une place d'équipage : pilotable sans liaison avec le sol.</summary>
    public bool IsCrewed => Parts.Any(p => p.Crew > 0);

    /// <summary>Avion : poste de pilotage « avion », ou des ailes et des roues.</summary>
    public bool IsAircraft =>
        Parts.Any(p => p.Module<CockpitModule>() is { Style: "avion" })
        || Parts.Any(p => p.Shape == "wing") && Parts.Any(p => p.Module<WheelModule>() is not null);

    /// <summary>Échantillons de sol à bord (« corps:lat:lon », cellules de 1°).</summary>
    public List<string> Samples { get; } = [];

    /// <summary>Mesures scientifiques à bord, pas encore transmises (<see cref="Science.Id"/>).</summary>
    public List<string> ScienceData { get; } = [];

    /// <summary>Durées passées sans oxygène, sans eau, sans vivres (s, <see cref="LifeSupport"/>).</summary>
    public double NoOxygenTime, NoWaterTime, NoFoodTime;

    public void Rebuild()
    {
        StageStats.AssignSegments(Parts);
        ComputeFairings();

        var total = 0.0;
        var com = DVec3.Zero;
        foreach (var p in Parts)
        {
            var m = p.TotalMass;
            total += m;
            com += p.Position * m;
        }
        if (total <= 0.0)
            total = 1.0;
        com /= total;

        var inertia = DVec3.Zero;
        foreach (var p in Parts)
        {
            var m = p.TotalMass;
            var r = Math.Max(p.MaxRadius, 0.05);
            var d = p.Position - com;
            var ia = 0.5 * m * r * r;
            var it = m * (3.0 * r * r + p.Height * p.Height) / 12.0;
            inertia += new DVec3(
                it + m * (d.Y * d.Y + d.Z * d.Z),
                ia + m * (d.X * d.X + d.Z * d.Z),
                it + m * (d.X * d.X + d.Y * d.Y));
        }

        Mass = total + CarriedMass;
        DryMass = Parts.Sum(p => p.DryMass);
        FuelMass = Parts.Sum(p => p.Module("tank")?.ExtraMass ?? 0.0);
        CenterOfMassLocal = com;
        Inertia = new DVec3(Math.Max(inertia.X, 1.0), Math.Max(inertia.Y, 1.0), Math.Max(inertia.Z, 1.0));
        TotalHeight = Parts.Count == 0 ? 0.0 : Parts.Max(p => p.Position.Y + p.Height * 0.5);

        _tankOrder.Clear();
        _tankOrder.AddRange(Parts.OrderByDescending(StageStats.Depth));
        ComputeCovered();
        BuildContactPoints();
    }

    // — Position/vitesse absolues ----------------------------------------------

    public DVec3 AbsolutePosition(SolarSystem sys) =>
        sys.AbsolutePosition(RefBody, Ut) + Position;

    public DVec3 AbsoluteVelocity(SolarSystem sys) =>
        sys.AbsoluteVelocity(RefBody, Ut) + Velocity;

    /// <summary>Changement de sphère d'influence à partir des vecteurs d'état absolus.</summary>
    public void ChangeSoi(SolarSystem sys, CelestialBody newBody, double ut)
    {
        if (newBody == RefBody)
            return;
        var abs = sys.AbsolutePosition(RefBody, ut) + RelativePosition(ut);
        var absVel = sys.AbsoluteVelocity(RefBody, ut) + RelativeVelocity(ut);
        RefBody = newBody;
        Position = abs - sys.AbsolutePosition(newBody, ut);
        Velocity = absVel - sys.AbsoluteVelocity(newBody, ut);
        Ut = ut;
    }

    // — Ergols ----------------------------------------------------------------

    /// <summary>
    /// Prélève dans les réservoirs du segment, les plus extérieurs d'abord, seulement ceux dont
    /// les ergols conviennent (<paramref name="fuel"/> vide : tous).
    /// </summary>
    public double DrawPropellant(int segment, double amount, string fuel = "")
    {
        var got = 0.0;
        foreach (var p in _tankOrder)
        {
            if (p.Segment != segment || p.Module<TankModule>() is not { } t || t.Amount <= 0.0 || t.Locked || !t.Feeds(fuel))
                continue;
            var take = Math.Min(t.Amount, amount - got);
            t.Amount -= take;
            got += take;
            if (got >= amount)
                break;
        }
        return got;
    }

    public (double Amount, double Capacity) PropellantIn(int segment, string fuel = "")
    {
        var amount = 0.0;
        var capacity = 0.0;
        foreach (var p in Parts)
            if (p.Segment == segment && p.Module<TankModule>() is { } t && t.Feeds(fuel))
            {
                amount += t.Amount;
                capacity += t.Capacity;
            }
        return (amount, capacity);
    }

    /// <summary>Prélève du monergol RCS proportionnellement aux blocs.</summary>
    private double DrawMonopropellant(double amount)
    {
        var modules = Parts.Select(p => p.Module<RcsModule>()).OfType<RcsModule>()
            .Where(r => r.Amount > 0.0).ToList();
        var total = modules.Sum(r => r.Amount);
        if (amount <= 0.0 || total <= 0.0)
            return 0.0;
        var used = Math.Min(amount, total);
        foreach (var r in modules)
            r.Amount = Math.Max(0.0, r.Amount - used * (r.Amount / total));
        return used;
    }

    /// <summary>Poussée disponible (N) avec la pression atmosphérique courante.</summary>
    public double AvailableThrust()
    {
        var t = 0.0;
        var intake = IntakeShare();
        foreach (var e in ActiveEngines)
            if (PropellantIn(e.Part.Segment, e.Fuel).Amount > 0.0)
                t += e.ThrustVac * e.ThrustLimit * e.IspAt(PressureAtm) / e.IspVac
                     * (e.AirBreathing ? e.AirFactor(Density, Mach, AirHasOxygen) * intake : 1.0);
        return t;
    }

    // — Étagement --------------------------------------------------------------

    /// <summary>
    /// Active l'étage suivant : allume ses moteurs et déclenche ses découpleurs.
    /// Renvoie les vaisseaux-débris créés par les séparations.
    /// </summary>
    public List<Vessel> ActivateNextStage()
    {
        var debris = new List<Vessel>();
        if (CurrentStage <= 0)
            return debris;

        CurrentStage--;
        foreach (var p in Parts.ToList())
        {
            if (p.Stage != CurrentStage)
                continue;

            if (p.Module<FairingModule>() is { Deployed: false, Half: 0 } fairing)
            {
                debris.AddRange(Jettison(p, fairing));
                continue;
            }

            if (p.Module<DecouplerModule>() is { Fired: false } dec)
            {
                dec.Fired = true;
                var d = Decouple(p, dec.Impulse);
                if (d is not null)
                    debris.Add(d);
                continue;
            }

            foreach (var m in p.Modules)
                m.OnStage();
        }

        Rebuild();
        return debris;
    }

    /// <summary>Sépare <paramref name="at"/> et son sous-arbre en un nouveau vaisseau.</summary>
    public Vessel? Decouple(Part at, double impulse)
    {
        if (at.Parent is null || !Parts.Contains(at))
            return null;

        var lower = Part.Subtree(at);
        var parent = at.Parent;
        parent.Children.Remove(at);
        at.Parent = null;

        var comBefore = CenterOfMassLocal;
        foreach (var p in lower)
            Parts.Remove(p);

        var debris = new Vessel
        {
            Name = Name + " (débris)",
            RefBody = RefBody,
            IsDebris = true,
            CurrentStage = -1,
            Lineage = LineageId,
            Ut = Ut,
            Attitude = Attitude,
            AngularVelocity = AngularVelocity,
            Position = Position,
            Velocity = Velocity,
            Ground = Ground,
        };
        debris.Parts.AddRange(lower);
        debris.Rebuild();

        // Le repère local des pièces n'a pas bougé : le centre de masse du débris
        // diffère de celui du vaisseau, on replace son état au bon endroit.
        var offset = Attitude.Rotate(debris.CenterOfMassLocal - comBefore);
        debris.Position = Position + offset;

        // De même pour ce qui reste : son centre de masse s'est déplacé dans le repère des pièces
        // (35 m vers le haut quand la Saturn V lâche son S-IC). Sans ce recalage, le reste du
        // vaisseau sautait d'autant, droit dans l'étage qu'il venait de larguer.
        Rebuild();
        Position += Attitude.Rotate(CenterOfMassLocal - comBefore);

        // Impulsion de séparation : chaque moitié part à l'opposé de l'autre, le long
        // de la ligne qui joint les deux centres de masse. Le sens ne doit pas se lire
        // depuis la position du découpleur : avec un gros premier étage, le centre de
        // masse du vaisseau est *sous* le découpleur, et l'ancien calcul poussait le
        // débris vers le haut et l'étage supérieur vers le bas (les deux se rentraient
        // dedans). Ici le débris va du côté de son propre centre de masse.
        var ecart = debris.CenterOfMassLocal - CenterOfMassLocal;
        var dir = ecart.LengthSquared() > 1e-9 ? Attitude.Rotate(ecart).Normalized() : -Attitude.Rotate(DVec3.UnitY);
        Velocity -= dir * (impulse / Math.Max(Mass, 1.0));
        debris.Velocity += dir * (impulse / Math.Max(debris.Mass, 1.0));
        // Étage laissé au sol dans lequel l'autre s'emboîte (étage de remontée du LM dans celui de descente) : pas de
        // contact entre eux tant qu'ils ne se sont pas dégagés, sinon les coques qui se recouvrent se retiennent l'une
        // l'autre. En vol, les séparations gardent leurs contacts (jupe de l'Atlas qui glisse le long du corps).
        if (Landed && Embedded(debris))
        {
            NoContactWith.Add(debris);
            debris.NoContactWith.Add(this);
        }

        return debris;
    }

    // — Physique ---------------------------------------------------------------

    /// <summary>Propagation analytique (rails) : aucune poussée n'est appliquée.</summary>
    public void PropagateRails(double dt)
    {
        if (dt <= 0.0)
            return;
        var target = Ut + dt;
        var o = OsculatingOrbit;
        Position = o.PositionAt(target);
        Velocity = o.VelocityAt(target);
        Ut = target;
        // Ports qui viennent d'être désamarrés : le délai court aussi sur rails (CSM qui attend le LM en orbite lunaire).
        foreach (var port in Ports)
            port.Cooldown = Math.Max(port.Cooldown - dt, 0.0);
    }

    /// <summary>Intègre la physique libre (gravité, poussée, couple) sur <paramref name="dt"/>.</summary>
    public void StepPhysics(double dt)
    {
        if (dt <= 0.0 || Parts.Count == 0)
            return;

        // L'épave reste où elle est tombée, emportée par la rotation du corps.
        if (Crashed)
        {
            PropagateLanded(dt);
            return;
        }

        // Près du sol, pas courts : les ressorts de contact sont raides.
        var near = NearGround(dt);
        var nearVessel = NearVessel(dt);
        VesselContacts = 0;
        var maxStep = near || nearVessel ? ContactStep : 0.02;
        var steps = Math.Clamp((int)Math.Ceiling(dt / maxStep), 1, 256);
        var h = dt / steps;
        for (var i = 0; i < steps && !Crashed; i++)
        {
            Step(h, near, nearVessel);
            Ut += h;
        }

        ApplyDestructions();
        ClearExternalForces(dt);

        if (near)
            UpdateLanded();
        else
        {
            Landed = false;
            ContactCount = 0;
            GroundClearance = double.PositiveInfinity;
        }
        Rebuild();
    }

    private void Step(double h, bool near, bool nearVessel = false)
    {
        UpdateEnvironment();

        var r = Position.Length();
        var gravity = r > 1e-6 ? Position * (-RefBody.Mu / (r * r * r)) : DVec3.Zero;

        UpdateSas(h);
        UpdateMechanisms(h);

        UpdateControlSurfaces(h);
        var throttle = Math.Clamp(Throttle, 0.0, 1.0);
        var thrust = 0.0;
        var wheels = ReactionWheelTorque();
        var torqueLocal = new DVec3(Control.X * wheels.X, Control.Y * wheels.Y, Control.Z * wheels.Z);

        // Moteurs : poussée le long du nez, débit tiré du segment d'alimentation.
        SwitchCombinedEngines();
        var intakeShare = IntakeShare();
        foreach (var e in Parts.Select(p => p.Module("engine")).OfType<EngineModule>())
        {
            e.CurrentThrust = 0.0;
            e.NoAir = false;
            if (!e.Active)
            {
                e.Rpm = 0.0;
                continue;
            }
            if (e.BurnTime > 0.0 && e.Burned >= e.BurnTime)
            {
                e.Active = false; // arrêt programmé
                e.Cutoff = true;
                continue;
            }

            // Manette à zéro : moteur éteint ; allumé, il ne descend pas sous son régime minimal (DPS : 10 %).
            var th = e.Solid ? 1.0 : throttle <= 0.0 ? 0.0 : Math.Max(throttle, e.MinThrottle);
            // Réacteur : il lui faut de l'air oxygéné, et son régime suit la manette avec retard.
            var air = e.AirFactor(Density, Mach, AirHasOxygen);
            if (e.AirBreathing)
            {
                e.IntakeShare = intakeShare;
                air *= intakeShare;
                e.NoAir = air <= 0.0;
                var target = e.NoAir ? 0.0 : th;
                e.Rpm += Math.Clamp(target - e.Rpm, -e.Spool * 2.0 * h, e.Spool * h);
                th = e.Rpm;
            }
            if (th <= 0.0 || air <= 0.0)
                continue;

            var isp = e.IspAt(PressureAtm);
            var t = e.ThrustVac * e.ThrustLimit * th * isp / e.IspVac * air;
            // Postcombustion : plus de poussée, bien plus de débit (Isp plus faible).
            if (e.AirBreathing && AfterburnerOn && e.AfterburnerThrust > 1.0)
            {
                t *= e.AfterburnerThrust;
                isp = e.AfterburnerIsp;
            }
            var mdot = t / (isp * G0);
            var got = DrawPropellant(e.Part.Segment, mdot * h, e.Fuel);
            e.Flameout = got < mdot * h * 0.999;
            if (got <= 0.0)
                continue;

            e.CurrentThrust = t * (got / Math.Max(mdot * h, 1e-12));
            // Inverseurs de poussée (avion au sol, aérofrein demandé) : le flux des réacteurs repart vers l'avant.
            thrust += e.AirBreathing && ThrustReversed ? -0.45 * e.CurrentThrust : e.CurrentThrust;
            e.Burned += h;

            // Cardan : la poussée inclinée sous le centre de masse crée un couple. La tuyère
            // s'oriente pour donner le couple demandé sur chaque axe (tangage X, lacet Z) ;
            // l'ancien code croisait les axes et faisait basculer la fusée au décollage.
            var lever = (e.Part.Position - CenterOfMassLocal).Length();
            var g = e.CurrentThrust * Math.Sin(e.Gimbal * e.GimbalLimit) * lever;
            torqueLocal += new DVec3(Control.X * g, 0.0, Control.Z * g);
        }

        // RCS : translation et appoint de couple, monergol interne.
        var rcsForceLocal = DVec3.Zero;
        // Les jets s'éteignent quand la demande tombe à zéro : sans remise à zéro, le
        // dernier régime restait affiché (jets figés dans le vide).
        var rcsAll = Parts.Select(p => p.Module<RcsModule>()).OfType<RcsModule>().ToList();
        foreach (var jet in rcsAll)
            jet.Firing = 0.0;
        if (RcsOn)
        {
            var tr = Translate;
            var trLen = tr.Length();
            if (trLen > 1.0)
                tr /= trLen;

            var rcsModules = rcsAll.Where(r => r.Amount > 0.0 && r.Thrust > 0.0).ToList();
            var perModule = rcsModules.Sum(r => r.Thrust * r.ThrustLimit);
            var demand = tr.Length() + Control.Length() * 0.5;
            if (perModule > 0.0 && demand > 0.0)
            {
                var mdot = perModule * demand / (230.0 * G0);
                var need = mdot * h;
                var use = DrawMonopropellant(need);
                var k = need > 1e-12 ? use / need : 0.0;
                foreach (var rcs in rcsModules)
                    rcs.Firing = k;
                rcsForceLocal = tr * (perModule * k);
                var lever = rcsModules.Average(r => Math.Max((r.Part.Position - CenterOfMassLocal).Length(), 0.5));
                torqueLocal += Control * (perModule * k * lever * 0.25);
            }
        }

        // Sol : ressorts amortis et frottement aux points de contact, puis les roues.
        var contact = DVec3.Zero;
        if (near)
        {
            (contact, var contactTorque) = ContactForces();
            if (Crashed)
                return;
            torqueLocal += contactTorque;
            var (wheelForce, wheelTorque) = WheelForces(h);
            contact += wheelForce;
            torqueLocal += wheelTorque;
        }

        // Air : traînée des pièces (et leur couple). Externes : attraction des ports.
        var (aero, aeroTorque) = AeroForces();
        // Trim (volet de corps et élevons de la navette) : le couple de tangage de l'air est compensé, l'avion tient
        // l'incidence de rentrée (40°) que ses gouvernes seules ne tiendraient pas.
        if (PitchTrim > 0.0)
            aeroTorque = new DVec3(aeroTorque.X * (1.0 - Math.Clamp(PitchTrim, 0.0, 1.0)), aeroTorque.Y, aeroTorque.Z);
        torqueLocal += aeroTorque;
        var (chutes, chuteTorque) = ParachuteForces(h);
        aero += chutes;
        torqueLocal += chuteTorque;
        var (external, externalTorque) = ExternalForces();
        aero += external;
        torqueLocal += externalTorque;
        if (nearVessel)
        {
            var (bump, bumpTorque) = VesselContactForces(h);
            aero += bump;
            torqueLocal += bumpTorque;
        }

        var acc = gravity + Attitude.Rotate(new DVec3(0.0, thrust / Mass, 0.0)) +
                  Attitude.Rotate(rcsForceLocal / Mass) + (contact + aero) / Mass;
        ProperAcceleration = acc - gravity;
        Position += Velocity * h + acc * (0.5 * h * h);
        Velocity += acc * h;

        // Dynamique d'attitude : couple local / inertie.
        var alpha = new DVec3(
            torqueLocal.X / Inertia.X,
            torqueLocal.Y / Inertia.Y,
            torqueLocal.Z / Inertia.Z);
        AngularVelocity += alpha * h;
        var wWorld = Attitude.Rotate(AngularVelocity);
        var wl = wWorld.Length();
        if (wl > 1e-12)
            Attitude = (DQuat.FromAxisAngle(wWorld / wl, wl * h) * Attitude).Normalized();

        Thermal(h);
    }

    /// <summary>
    /// Part du besoin en air des réacteurs allumés que couvrent les entrées d'air du vaisseau : surface
    /// totale des prises d'air sur surface demandée (0 sans prise d'air, 1 au plus).
    /// </summary>
    public double IntakeShare()
    {
        var need = 0.0;
        var area = 0.0;
        foreach (var p in Parts)
        {
            if (p.Module<EngineModule>() is { AirBreathing: true, Active: true } e)
                need += e.IntakeNeed * e.ThrustLimit * (AfterburnerOn && e.AfterburnerThrust > 1.0 ? e.AfterburnerThrust : 1.0);
            if (p.Module<IntakeModule>() is { } i)
                area += i.AreaAt(Mach);
        }
        return need <= 0.0 ? 1.0 : Math.Clamp(area / need, 0.0, 1.0);
    }

    /// <summary>Inverseurs de poussée ouverts : avion sur ses roues, aérofrein demandé (touche de l'aérofrein au sol).</summary>
    public bool ThrustReversed => IsAircraft && (GroundedWheels > 0 || Landed) && SpeedBrakeCommand > 0.0;

    /// <summary>Sonde d'amarrage du CM rentrée (1) ou sortie (0) : leviers DOCKING PROBE du poste.</summary>
    public double ProbeRetracted { get; set; }

    /// <summary>Postcombustion des réacteurs qui en ont une (touche dédiée).</summary>
    public bool AfterburnerOn { get; set; }

    /// <summary>
    /// Moteurs combinés allumés : passent en fusée quand l'air ne donne plus que 15 % de la poussée du réacteur
    /// (altitude, vitesse, entrées d'air), reviennent en réacteur au-dessus de 35 % (l'écart évite de battre).
    /// </summary>
    private void SwitchCombinedEngines()
    {
        var share = -1.0;
        foreach (var p in Parts)
        {
            if (p.Module<EngineModule>() is not { Combined: true, Active: true } e)
                continue;
            if (share < 0.0)
                share = IntakeShareIgnoringMode();
            var air = e.AirModeFactor(Density, Mach, AirHasOxygen) * share;
            if (e.AirBreathing ? air < 0.15 : air > 0.35)
                e.SwapMode();
        }
    }

    /// <summary>Comme <see cref="IntakeShare"/>, en comptant les moteurs combinés comme s'ils étaient en mode réacteur.</summary>
    private double IntakeShareIgnoringMode()
    {
        var need = 0.0;
        var area = 0.0;
        foreach (var p in Parts)
        {
            if (p.Module<EngineModule>() is { Active: true } e && (e.AirBreathing || e.Combined))
                need += e.IntakeNeed * e.ThrustLimit;
            if (p.Module<IntakeModule>() is { } i)
                area += i.AreaAt(Mach);
        }
        return need <= 0.0 ? 1.0 : Math.Clamp(area / need, 0.0, 1.0);
    }

    /// <summary>L'air autour du vaisseau contient de l'oxygène (réacteurs) : atmosphère terrestre.</summary>
    public bool AirHasOxygen => RefBody?.Atmosphere is { Oxygen: true };

    private void UpdateEnvironment()
    {
        var r = Position.Length();
        AltitudeM = r - RefBody.Radius;
        PressureAtm = 0.0;
        Density = 0.0;
        if (RefBody.Atmosphere is { } atmosphere)
        {
            Density = atmosphere.DensityAt(AltitudeM);
            PressureAtm = atmosphere.PressureAtmAt(AltitudeM);
        }
        WindVelocity = Density > 0.0 ? Wind.At(RefBody, Position, AltitudeM, Ut) : DVec3.Zero;
    }

    // — SAS --------------------------------------------------------------------

    public void ToggleSas()
    {
        HoldRoll = false;
        SasOn = !SasOn;
        _sasHold = Attitude;
        _sasBias = DVec3.Zero;
        _sasWasActive = false;
    }

    /// <summary>Sélectionne un mode SAS et l'active (recapture la consigne).</summary>
    /// <summary>Trim en tangage (0 … 1) : part du couple de tangage aérodynamique compensée (volet de corps de la navette).</summary>
    public double PitchTrim { get; set; }

    /// <summary>Attitude tenue en entier, roulis compris (pilote automatique de rentrée de la navette).</summary>
    public bool HoldRoll { get; private set; }

    /// <summary>Tient l'attitude <paramref name="target"/> (SAS en stabilité, roulis compris) ; à rappeler à chaque pas.</summary>
    public void HoldAttitude(DQuat target)
    {
        if (!SasOn || SasMode != SasMode.Stability || !HoldRoll)
        {
            (SasMode, SasOn, _sasBias) = (SasMode.Stability, true, DVec3.Zero);
            HoldRoll = true;
        }
        _sasHold = target.Normalized();
        _sasWasActive = true;
    }

    public void SetSas(SasMode mode)
    {
        HoldRoll = false;
        SasMode = mode;
        SasOn = true;
        _sasHold = Attitude;
        _sasBias = DVec3.Zero;
        _sasWasActive = false;
    }

    private DVec3 TargetDirection() => SasMode switch
    {
        SasMode.Prograde => Velocity.LengthSquared() > 1e-9 ? Velocity.Normalized() : Nose,
        SasMode.Retrograde => Velocity.LengthSquared() > 1e-9 ? -Velocity.Normalized() : -Nose,
        SasMode.RadialOut => Position.Normalized(),
        SasMode.RadialIn => -Position.Normalized(),
        SasMode.NormalPlus => TryNormal(),
        SasMode.NormalMinus => -TryNormal(),
        SasMode.Maneuver => ManeuverTarget is { } m && m.LengthSquared() > 1e-12 ? m.Normalized() : Nose,
        _ => Nose,
    };

    /// <summary>Direction de poussée du nœud de manœuvre courant (repère inertiel), pour le SAS.</summary>
    public DVec3? ManeuverTarget { get; set; }

    private DVec3 TryNormal()
    {
        var n = Position.Cross(Velocity);
        return n.LengthSquared() > 1e-9 ? n.Normalized() : DVec3.UnitY;
    }

    private void UpdateSas(double h)
    {
        var auto = UserControl.Length() < 0.01;
        if (SasOn && auto)
        {
            var torqueMax = TorqueAuthority();
            DVec3 errLocal;
            if (SasMode == SasMode.Stability)
            {
                if (!_sasWasActive)
                {
                    _sasHold = Attitude;
                    _sasBias = DVec3.Zero;
                }
                errLocal = Attitude.RotateInverse(DQuat.ErrorTo(Attitude, _sasHold));
            }
            else
            {
                var nose = Nose;
                var target = TargetDirection();
                var axis = nose.Cross(target);
                var angle = Math.Atan2(axis.Length(), Math.Clamp(nose.Dot(target), -1.0, 1.0));

                // Cible pile à l'opposé : le produit vectoriel est nul, on tourne en tangage.
                if (axis.Length() < 1e-6 && nose.Dot(target) < 0.0)
                    axis = Attitude.Rotate(DVec3.UnitX);

                var errWorld = axis.Length() > 1e-9 ? axis.Normalized() * angle : DVec3.Zero;
                errLocal = Attitude.RotateInverse(errWorld);
                errLocal = new DVec3(errLocal.X, 0.0, errLocal.Z); // roulis libre
            }

            var cmd = Pd(errLocal, AngularVelocity, torqueMax);
            if (!(SasMode == SasMode.Stability && HoldRoll))
                cmd = new DVec3(cmd.X, Pd(DVec3.Zero, new DVec3(0.0, AngularVelocity.Y, 0.0), torqueMax).Y, cmd.Z);

            if (SasMode == SasMode.Stability)
            {
                _sasBias = (_sasBias + cmd * (h * 0.5));
                _sasBias = new DVec3(
                    Math.Clamp(_sasBias.X, -0.8, 0.8),
                    Math.Clamp(_sasBias.Y, -0.8, 0.8),
                    Math.Clamp(_sasBias.Z, -0.8, 0.8));
                cmd += _sasBias;
            }

            Control = Clamp(cmd);
            _sasWasActive = true;
        }
        else
        {
            Control = Clamp(UserControl);
            if (SasOn)
                _sasHold = Attitude;
            _sasWasActive = false;
        }
    }

    private static DVec3 Clamp(DVec3 v) => new(
        Math.Clamp(v.X, -1.0, 1.0),
        Math.Clamp(v.Y, -1.0, 1.0),
        Math.Clamp(v.Z, -1.0, 1.0));

    /// <summary>Asservissement proportionnel-dérivé identique au jeu Godot.</summary>
    /// <summary>
    /// Asservissement d'attitude par axe, pensé pour un actionneur saturé :
    /// la vitesse angulaire de consigne est plafonnée par ce que le couple peut
    /// freiner (√(2·a·|erreur|), avec 40 % de marge), puis une boucle de vitesse
    /// la suit. La pulsation propre s'adapte à l'autorité réelle (couple / inertie) :
    /// une grande fusée tourne lentement mais sans dépasser, une capsule vite.
    /// (L'ancienne loi PD imposait un gain minimal : sur Aurore elle demandait
    /// 50 fois le couple disponible et oscillait en butée.)
    /// </summary>
    private DVec3 Pd(DVec3 err, DVec3 w, DVec3 torqueMax)
    {
        var output = DVec3.Zero;
        for (var i = 0; i < 3; i++)
        {
            var tm = Math.Max(torqueMax[i], 1.0);
            var amax = tm / Math.Max(Inertia[i], 1.0);
            var omega = Math.Clamp(Math.Sqrt(amax) * 1.5, 0.05, 3.0);
            var e = err[i];
            var brake = Math.Sqrt(2.0 * 0.6 * amax * Math.Abs(e));
            var wDesired = Math.Sign(e) * Math.Min(omega * Math.Abs(e), brake);
            var alpha = 4.0 * omega * (wDesired - w[i]);
            var c = Math.Clamp(alpha / amax, -1.0, 1.0);
            output = i switch
            {
                0 => output with { X = c },
                1 => output with { Y = c },
                _ => output with { Z = c },
            };
        }
        return output;
    }

    /// <summary>Couple maximal disponible (N·m) par axe.</summary>
    public DVec3 TorqueAuthority()
    {
        var t = ReactionWheelTorque();
        foreach (var p in Parts)
            if (RcsOn && p.Module<RcsModule>() is { Amount: > 0.0 } rcs)
                t += new DVec3(1.0, 1.0, 1.0) * (rcs.Thrust * rcs.ThrustLimit * Math.Max((p.Position - CenterOfMassLocal).Length(), 0.5));
        foreach (var e in ActiveEngines)
        {
            var lever = (e.Part.Position - CenterOfMassLocal).Length();
            var g = e.CurrentThrust * Math.Sin(e.Gimbal * e.GimbalLimit) * lever;
            t += new DVec3(g, 0.0, g);
        }
        return t + AeroControlAuthority();
    }

    /// <summary>Couple des roues de réaction et postes de commande (N·m, par axe).</summary>
    public DVec3 ReactionWheelTorque()
    {
        var t = DVec3.Zero;
        foreach (var p in Parts)
        {
            if (p.Module("command") is CommandModule c)
                t += new DVec3(c.Torque, c.Torque, c.Torque);
            if (p.Module("reaction_wheel") is CommandModule rw)
                t += new DVec3(rw.Torque, rw.Torque, rw.Torque);
        }
        return t;
    }
}
