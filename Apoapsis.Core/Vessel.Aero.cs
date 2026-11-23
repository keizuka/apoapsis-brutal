namespace Apoapsis.Core;

/// <summary>
/// Vol atmosphérique (port de <c>part.gd</c> et <c>vessel.gd</c>) :
///
/// - traînée par pièce, axiale (Cd nez ou culot, sauf face couverte par une
///   pièce voisine) et latérale, avec le facteur transsonique ; sur un corps
///   émoussé (bouclier), la pression suit le vent et passe par le centre de
///   courbure, loin derrière la face : c'est ce qui rend la capsule stable (le
///   jeu Godot l'appliquait le long de l'axe, sans couple) ;
/// - échauffement de Sutton-Graves q = k √(ρ/rₙ) v³ sur la face exposée et un peu
///   sur le flanc, refroidissement radiatif, sillage protégé derrière une face
///   plus large (bouclier) ; un bouclier ablatif absorbe le flux ;
/// - une pièce trop chaude est détruite et ses sous-ensembles deviennent des débris.
///
/// L'air tourne avec le corps : le vent relatif se mesure contre ω × r.
/// </summary>
public sealed partial class Vessel
{
    private const double Sigma = 5.670e-8;
    private const double HeatCapacity = 800.0; // J/(kg·K)
    private const double Emissivity = 0.8;
    private const double SpaceTemperature = 250.0;

    private readonly HashSet<Part> _shadowed = [];
    private readonly List<(Part Part, string Cause)> _toDestroy = [];

    /// <summary>Vitesse par rapport à l'air (m/s).</summary>
    public double AirSpeed { get; private set; }

    /// <summary>Nombre de Mach.</summary>
    public double Mach { get; private set; }

    /// <summary>Pression dynamique ½ρv² (Pa).</summary>
    public double DynamicPressure { get; private set; }

    /// <summary>Force de traînée totale (N).</summary>
    public double DragForce { get; private set; }

    /// <summary>Finesse par défaut d'une capsule à bouclier émoussé en rentrée hypersonique
    /// (Apollo ≈ 0,3 ; chaque pièce peut donner la sienne, « lift_to_drag »).</summary>
    public const double CapsuleLiftToDrag = 0.3;

    /// <summary>
    /// Intensité du plasma de rentrée (0–1), d'après le flux thermique surfacique de la
    /// pièce la plus exposée : sensible au-delà de ~20 kW/m². Au-delà de
    /// <see cref="BlackoutPlasma"/>, la gaine ionisée coupe les liaisons radio.
    /// </summary>
    public double PlasmaIntensity
    {
        get
        {
            var flux = 0.0;
            foreach (var p in Parts)
                flux = Math.Max(flux, p.HeatFlux / Math.Max(p.SideArea() + p.FrontalArea(false), 1.0));
            return Math.Clamp((flux - 2e4) / 3e5, 0.0, 1.0);
        }
    }

    public const double BlackoutPlasma = 0.3;

    public bool RadioBlackout => PlasmaIntensity > BlackoutPlasma;

    /// <summary>Vent relatif (air vu depuis le vaisseau, repère inertiel), pour orienter les voiles.</summary>
    public DVec3 RelativeWind { get; private set; }

    /// <summary>Pièce la plus proche de sa température limite (rapport T / Tmax).</summary>
    public double HottestRatio { get; private set; }

    /// <summary>Messages de vol récents (pièces détruites…), à afficher puis vider.</summary>
    public List<string> Events { get; } = [];

    /// <summary>Débris créés par la destruction de pièces, que le jeu récupère.</summary>
    public List<Vessel> NewDebris { get; } = [];

    /// <summary>Faces couvertes : deux nœuds de pile confondus (pas de traînée frontale entre eux).</summary>
    private void ComputeCovered()
    {
        foreach (var p in Parts)
            p.TopCovered = p.BottomCovered = false;

        foreach (var p in Parts)
        {
            if (p.Radial)
                continue;
            var pt = p.Position + p.Rotation.Rotate(new DVec3(0.0, p.Height * 0.5, 0.0));
            var pb = p.Position + p.Rotation.Rotate(new DVec3(0.0, -p.Height * 0.5, 0.0));
            foreach (var q in Parts)
            {
                if (p == q || q.Radial)
                    continue;
                var qt = q.Position + q.Rotation.Rotate(new DVec3(0.0, q.Height * 0.5, 0.0));
                var qb = q.Position + q.Rotation.Rotate(new DVec3(0.0, -q.Height * 0.5, 0.0));
                if ((pb - qt).Length() < 0.05 || (pb - qb).Length() < 0.05)
                    p.BottomCovered = true;
                if ((pt - qb).Length() < 0.05 || (pt - qt).Length() < 0.05)
                    p.TopCovered = true;
            }
        }
    }

    /// <summary>Vitesse d'un point du vaisseau par rapport à l'air (qui tourne avec le corps).</summary>
    private DVec3 AirVelocityAt(DVec3 arm, DVec3 wWorld) =>
        Velocity + wWorld.Cross(arm) - SurfaceVelocity(RefBody, Position + arm) - WindVelocity;

    /// <summary>Vent au vaisseau (m/s, inertiel, en plus de l'air qui tourne avec l'astre) : <see cref="Wind"/>.</summary>
    public DVec3 WindVelocity { get; private set; }

    /// <summary>Traînée de toutes les pièces : force (inertiel) et couple (local).</summary>
    private (DVec3 Force, DVec3 TorqueLocal) AeroForces()
    {
        var atmosphere = RefBody.Atmosphere;
        var u0 = Velocity - SurfaceVelocity(RefBody, Position) - WindVelocity;
        RelativeWind = -u0;
        AirSpeed = u0.Length();
        Mach = atmosphere is null || Density <= 0.0 ? 0.0 : AirSpeed / atmosphere.SpeedOfSound; // pas de Mach dans le vide
        DynamicPressure = 0.5 * Density * AirSpeed * AirSpeed;
        DragForce = 0.0;
        if (Density <= 0.0 || AirSpeed < 0.01)
            return (DVec3.Zero, DVec3.Zero);

        var k = 0.5 * Density * Atmosphere.MachFactor(Mach);
        var wWorld = Attitude.Rotate(AngularVelocity);
        var force = DVec3.Zero;
        var torque = DVec3.Zero;

        foreach (var p in Parts)
        {
            if (p.Shielded)
                continue; // sous la coiffe
            var q = Attitude * p.Rotation;
            var axis = q.Rotate(DVec3.UnitY);
            var arm = Attitude.Rotate(p.Position - CenterOfMassLocal);

            // Vent relatif (air vu depuis la pièce), décomposé selon l'axe de la pièce.
            var wind = -AirVelocityAt(arm, wWorld);

            // Aile ou gouverne : portance de plaque mince à la place de la traînée générique.
            if (p.Module<AeroSurfaceModule>() is { } surface)
            {
                var lift = SurfaceForce(surface, q, wind, k);
                force += lift;
                torque += arm.Cross(lift);
                continue;
            }
            var along = wind.Dot(axis);
            var va = axis * along;
            var vn = wind - va;
            var fromTop = along < 0.0;
            var covered = fromTop ? p.TopCovered : p.BottomCovered;
            var cd = fromTop ? p.Drag : p.DragBase;
            var area = covered ? 0.0 : p.FrontalArea(fromTop);
            var sideArea = p.SideArea();

            // Base de coiffe : c'est l'ogive entière qui fend l'air.
            if (p.Module<FairingModule>() is { Deployed: false, Half: 0, MaxRadius: > 0.0 } fairing)
            {
                if (fromTop)
                    (area, cd) = (Math.PI * fairing.MaxRadius * fairing.MaxRadius, 0.18);
                sideArea += fairing.ShellArea / Math.PI;
            }

            var fN = vn * (vn.Length() * k * p.DragSide * sideArea);

            if (!fromTop && p.BluntOffset > 0.0 && area > 0.0)
            {
                // Corps émoussé (bouclier bombé) : la pression sur la calotte passe par
                // son centre de courbure, loin derrière la face, et suit le vent. Le
                // couple qui en résulte redresse la capsule ; mesurer le vent en ce
                // point (rotation comprise) amortit l'oscillation.
                var center = arm + axis * p.BluntOffset;
                var windAtCenter = -AirVelocityAt(center, wWorld);
                var fBlunt = windAtCenter * (windAtCenter.Length() * k * cd * area);
                // Centre de masse décalé (Apollo, Soyouz) : la capsule vole inclinée et
                // porte (finesse ≈ 0,3) du côté de son axe −Z (le +Z du repère de l'AGC
                // d'Apollo, où Comanche place la portance) ; on la dirige en roulis.
                // Au-delà de Mach 2 seulement : sous parachutes elle redescend droit.
                if (Mach > 2.0)
                {
                    var liftAxis = q.Rotate(-DVec3.UnitZ);
                    var w = windAtCenter.Normalized();
                    var dir = liftAxis - w * liftAxis.Dot(w);
                    if (dir.LengthSquared() > 1e-6)
                        force += dir.Normalized() * (fBlunt.Length() * p.LiftToDrag * Math.Clamp((Mach - 2.0) / 3.0, 0.0, 1.0));
                }
                force += fBlunt + fN;
                torque += center.Cross(fBlunt) + arm.Cross(fN);
                continue;
            }

            var fAx = va * (va.Length() * k * cd * area);
            force += fAx + fN;
            torque += arm.Cross(fAx + fN);
        }

        // Aérofrein : les deux volets de la gouverne écartés (≈ 2 × 4 m² à 50°, Cd ≈ 1).
        if (SpeedBrake > 0.0)
            foreach (var p in Parts)
                if (p.SpeedBrake)
                {
                    var arm = Attitude.Rotate(p.Position - CenterOfMassLocal);
                    var wind = -AirVelocityAt(arm, wWorld);
                    var f = wind * (wind.Length() * k * 1.0 * 8.0 * Math.Sin(SpeedBrake * 0.86));
                    force += f;
                    torque += arm.Cross(f);
                }

        DragForce = force.Length();
        return (force, Attitude.RotateInverse(torque));
    }

    /// <summary>
    /// Force d'une surface portante (plaque mince) : normale à la surface braquée,
    /// coefficient linéaire 2π·0,85·sin α jusqu'au décrochage (≈ 15°), puis plaque
    /// plane ; frottement le long du vent. <paramref name="k"/> = ½ρ·facteur de Mach.
    /// </summary>
    private static DVec3 SurfaceForce(AeroSurfaceModule surface, DQuat q, DVec3 wind, double k)
    {
        var speed = wind.Length();
        if (speed < 0.5)
            return DVec3.Zero;

        // Normale : Z de la pièce, tournée du braquage autour de l'envergure (X).
        var n = (q * DQuat.FromAxisAngle(DVec3.UnitX, surface.Deflection)).Rotate(DVec3.UnitZ);
        var sinA = Math.Clamp(wind.Dot(n) / speed, -1.0, 1.0);
        var alpha = Math.Asin(sinA);
        var linear = 2.0 * Math.PI * 0.85 * sinA;
        var plate = 2.0 * sinA * Math.Abs(sinA) + 0.6 * sinA;
        var t = Math.Clamp((Math.Abs(alpha) - 0.22) / 0.13, 0.0, 1.0);
        t = t * t * (3.0 - 2.0 * t);
        var cn = linear + (plate - linear) * t;

        var qs = k * speed * speed * surface.Area;
        return n * (qs * cn) + wind / speed * (qs * 0.012);
    }

    /// <summary>
    /// Gouvernes : braquage vers la commande, pondéré par l'efficacité de chaque
    /// gouverne sur chaque axe (signe et part du couple qu'un braquage positif
    /// produit autour de cet axe, d'après sa place par rapport au centre de masse).
    /// </summary>
    private void UpdateControlSurfaces(double h)
    {
        var wWorld = Attitude.Rotate(AngularVelocity);
        foreach (var p in Parts)
        {
            if (p.Module<AeroSurfaceModule>() is not { IsControl: true } surface)
                continue;

            var gain = ControlGain(p, surface, wWorld);
            var want = Math.Clamp((surface.PitchOn ? Control.X * Math.Clamp(gain.X * 2.0, -1.0, 1.0) : 0.0)
                                + (surface.RollOn ? Control.Y * Math.Clamp(gain.Y * 2.0, -1.0, 1.0) : 0.0)
                                + (surface.YawOn ? Control.Z * Math.Clamp(gain.Z * 2.0, -1.0, 1.0) : 0.0), -1.0, 1.0)
                       * surface.MaxDeflection * surface.Authority * (surface.Invert ? -1.0 : 1.0);
            // Volet : angle de déploiement fixe ajouté à la commande.
            if (surface.Deployed)
                want += surface.DeployAngle;
            var rate = 150.0 * Math.PI / 180.0 * h;
            surface.Deflection += Math.Clamp(want - surface.Deflection, -rate, rate);
        }
    }

    /// <summary>Efficacité d'une gouverne sur les axes du vaisseau (tangage X, roulis Y, lacet Z), dans −1..1.</summary>
    private DVec3 ControlGain(Part p, AeroSurfaceModule surface, DVec3 wWorld)
    {
        var q = Attitude * p.Rotation;
        var n = q.Rotate(DVec3.UnitZ);
        var s = q.Rotate(DVec3.UnitX);
        var arm = Attitude.Rotate(p.Position - CenterOfMassLocal);
        var lever = Math.Max(arm.Length(), 0.5);

        // Écoulement vu par la surface ; à l'arrêt, on suppose un vol nez en avant.
        var u = AirVelocityAt(arm, wWorld) * -1.0;
        u = u.Length() > 2.0 ? u.Normalized() : -Nose;
        var g = u.Dot(s.Cross(n));
        var t = Attitude.RotateInverse(arm.Cross(n) * (g / lever));
        return new DVec3(Math.Clamp(t.X, -1.0, 1.0), Math.Clamp(t.Y, -1.0, 1.0), Math.Clamp(t.Z, -1.0, 1.0));
    }

    /// <summary>Couple que les gouvernes peuvent fournir (N·m, par axe local) à la pression dynamique courante.</summary>
    private DVec3 AeroControlAuthority()
    {
        if (DynamicPressure <= 0.0)
            return DVec3.Zero;
        var wWorld = Attitude.Rotate(AngularVelocity);
        var total = DVec3.Zero;
        foreach (var p in Parts)
        {
            if (p.Module<AeroSurfaceModule>() is not { IsControl: true } surface)
                continue;
            var lever = Math.Max((p.Position - CenterOfMassLocal).Length(), 0.5);
            var gain = ControlGain(p, surface, wWorld);
            var full = DynamicPressure * surface.Area * 3.5 * surface.MaxDeflection * lever;
            total += new DVec3(Math.Abs(gain.X), Math.Abs(gain.Y), Math.Abs(gain.Z)) * full;
        }
        return total;
    }

    /// <summary>
    /// Parachutes : ouverture automatique (pilote dans l'air dense sous la vitesse
    /// limite, voile principale près du sol), traînée de la voile appliquée au point
    /// d'attache (le vaisseau pend dessous), largage une fois posé. Force (inertiel)
    /// et couple (local).
    /// </summary>
    private (DVec3 Force, DVec3 TorqueLocal) ParachuteForces(double h)
    {
        var force = DVec3.Zero;
        var torque = DVec3.Zero;
        var wind = RelativeWind;
        var speed = wind.Length();
        var radar = Ground is { } g ? g.Distance(Position, Ut) : double.PositiveInfinity;

        foreach (var part in Parts)
        {
            if (part.Module<ParachuteModule>() is not { } chute)
                continue;

            switch (chute.State)
            {
                case ParachuteState.Armed:
                    if (PressureAtm > chute.MinPressure && speed < chute.MaxSpeed)
                        (chute.State, chute.Opening) = (ParachuteState.Drogue, 0.0);
                    continue;
                case ParachuteState.Drogue when radar < chute.DeployAltitude:
                    (chute.State, chute.Opening) = (ParachuteState.Deployed, 0.0);
                    break;
                case ParachuteState.Stowed or ParachuteState.Cut:
                    continue;
            }

            // Au sol (posé, ou la coque qui touche et que la voile traîne au vent, comme la sphère de Vostok) : largage.
            var groundSpeed = (Velocity - SurfaceVelocity(RefBody, Position)).Length();
            if ((Landed && groundSpeed < 1.0) || (ContactCount > 0 && groundSpeed < 3.0))
            {
                chute.State = ParachuteState.Cut;
                Events.Add($"{part.Name} largué");
                continue;
            }

            chute.Opening = Math.Min(chute.Opening + h / (chute.State == ParachuteState.Drogue ? 1.5 : 4.0), 1.0);
            if (speed < 0.01)
                continue;

            var f = wind / speed * (0.5 * Density * speed * speed * chute.Cd * chute.CurrentArea);
            var arm = Attitude.Rotate(part.Position - CenterOfMassLocal);
            force += f;
            torque += arm.Cross(f);
        }

        return (force, Attitude.RotateInverse(torque));
    }

    /// <summary>Échauffement et refroidissement de chaque pièce sur <paramref name="h"/>.</summary>
    private void Thermal(double h)
    {
        var atmosphere = RefBody.Atmosphere;
        var heatK = atmosphere?.HeatK ?? 0.0;
        var wWorld = Attitude.Rotate(AngularVelocity);
        var heating = Density > 1e-9 && heatK > 0.0;

        if (heating)
            WakeShadow(-(Velocity - SurfaceVelocity(RefBody, Position) - WindVelocity));
        else
            _shadowed.Clear();

        var hottest = 0.0;
        foreach (var p in Parts)
        {
            var power = 0.0;
            if (heating && !p.Shielded)
            {
                var axis = (Attitude * p.Rotation).Rotate(DVec3.UnitY);
                var arm = Attitude.Rotate(p.Position - CenterOfMassLocal);
                var v = AirVelocityAt(arm, wWorld);
                var speed = v.Length();
                if (speed > 100.0)
                {
                    var rn = Math.Max(p.MaxRadius, 0.3);
                    var flux = heatK * Math.Sqrt(Density / rn) * speed * speed * speed; // W/m²
                    var c = v.Dot(axis) / speed; // < 0 : on avance par le bas
                    var fromBottom = c < 0.0;
                    var covered = fromBottom ? p.BottomCovered : p.TopCovered;
                    var face = covered ? 0.0 : p.FrontalArea(!fromBottom) * Math.Abs(c);
                    var side = p.SideArea() * 0.12 * Math.Sqrt(Math.Max(0.0, 1.0 - c * c));
                    power = flux * (face + side) * (_shadowed.Contains(p) ? 0.08 : 1.0);
                }
            }

            if (p.Module<HeatshieldModule>() is { } shield)
                power -= shield.Absorb(power, h);
            p.HeatFlux = power;

            var areaTotal = p.SideArea() + 2.0 * p.FrontalArea(false);
            var radiated = Emissivity * Sigma * areaTotal * (Math.Pow(p.Temperature, 4) - Math.Pow(SpaceTemperature, 4));
            p.Temperature += (power - radiated) * h / (p.ThermalMass() * HeatCapacity);
            p.Temperature = Math.Max(p.Temperature, SpaceTemperature);

            hottest = Math.Max(hottest, p.Temperature / p.MaxTemp);
            if (p.Temperature > p.MaxTemp && !_toDestroy.Any(d => d.Part == p))
                _toDestroy.Add((p, "surchauffe"));
        }
        HottestRatio = hottest;
    }

    /// <summary>Pièces dans le sillage d'une face exposée plus large (bouclier) : protégées.</summary>
    private void WakeShadow(DVec3 flow)
    {
        _shadowed.Clear();
        if (flow.LengthSquared() < 1.0)
            return;

        var d = flow.Normalized();
        var axis = Attitude.Rotate(DVec3.UnitY);
        var fromBottom = axis.Dot(d) > 0.0; // l'écoulement remonte le long de +Y : l'air arrive par le bas
        foreach (var s in Parts)
        {
            if (s.Radial)
                continue;
            if (fromBottom ? s.BottomCovered : s.TopCovered)
                continue;
            var face = fromBottom ? s.Radius : s.RadiusTop;
            if (face < 0.5)
                continue;

            var sp = Attitude.Rotate(s.Position);
            foreach (var p in Parts)
            {
                if (p == s)
                    continue;
                var rel = Attitude.Rotate(p.Position) - sp;
                var along = rel.Dot(d);
                if (along <= 0.0)
                    continue;
                var lateral = (rel - d * along).Length();
                var offset = p.Shape is "box" or "wing" ? p.SizeX * 0.5 : p.Radius;
                if (lateral + offset * 0.5 < face * 1.05)
                    _shadowed.Add(p);
            }
        }
    }

    /// <summary>Détruit les pièces marquées pendant le pas (surchauffe).</summary>
    private void ApplyDestructions()
    {
        foreach (var (part, cause) in _toDestroy)
            DestroyPart(part, cause);
        _toDestroy.Clear();
    }

    /// <summary>
    /// Détruit une pièce : ses sous-ensembles deviennent des débris (dans
    /// <see cref="NewDebris"/>). Si c'était la racine, le morceau qui garde un
    /// poste de commande (sinon le plus lourd) devient le vaisseau.
    /// </summary>
    public void DestroyPart(Part part, string cause)
    {
        if (!Parts.Contains(part))
            return;
        Events.Add($"{part.Name} détruite ({cause})");

        foreach (var child in part.Children.ToList())
            if (Decouple(child, 0.0) is { } debris)
                NewDebris.Add(debris);

        var comBefore = CenterOfMassLocal;
        part.Parent?.Children.Remove(part);
        Parts.Remove(part);

        if (Parts.Count == 0)
        {
            // Plus rien ici : le meilleur morceau détaché reprend le rôle du vaisseau.
            var best = NewDebris
                .Where(d => d.RefBody == RefBody && d.Parts.Count > 0)
                .OrderByDescending(d => d.Parts.Any(p => p.Module<CommandModule>() is not null))
                .ThenByDescending(d => d.Mass)
                .FirstOrDefault();
            if (best is null)
            {
                Events.Add("Vaisseau détruit");
                Crash(ImpactSpeed);
                return;
            }

            NewDebris.Remove(best);
            Parts.AddRange(best.Parts);
            Position = best.Position;
            Velocity = best.Velocity;
            Attitude = best.Attitude;
            AngularVelocity = best.AngularVelocity;
            Rebuild();
            return;
        }

        Rebuild();
        Position += Attitude.Rotate(CenterOfMassLocal - comBefore);
    }
}
