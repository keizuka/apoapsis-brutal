namespace Apoapsis.Core;

/// <summary>
/// Trains d'atterrissage (port de wheel_module.gd) : chaque roue lance un rayon le
/// long de sa jambe vers le sol ; l'enfoncement donne un ressort-amortisseur réglé
/// sur la masse portée (≈ 20 cm au repos). La roue roule librement selon son axe,
/// adhère latéralement (plafonné par le frottement), freine sur demande et peut
/// être motorisée (rover). La roue avant s'oriente avec le lacet.
/// </summary>
public sealed partial class Vessel
{
    private const double StaticSag = 0.2;  // m d'enfoncement au repos
    private const double SlipRamp = 0.3;   // m/s de glissement pour l'adhérence complète

    /// <summary>Train sorti (G).</summary>
    public bool GearDown { get; set; } = true;

    /// <summary>Projecteurs (pièces à module « light ») allumés : ils éclairent la nuit (touche Ù).</summary>
    public bool LightsOn { get; set; } = true;

    /// <summary>Portes de soute commandées ouvertes (orbiteur).</summary>
    public bool BayDoorsOpen { get; set; }

    /// <summary>Portes de soute arrêtées en cours de course (R13L PL BAY DOOR sur STOP).</summary>
    public bool BayDoorsStopped { get; set; }

    /// <summary>Ouverture des portes de soute (0 fermées, 1 ouvertes ; gauche puis droite).</summary>
    public double BayDoors { get; set; }

    /// <summary>Aérofrein commandé (0..1) et ouverture courante des volets.</summary>
    public double SpeedBrakeCommand { get; set; }
    public double SpeedBrake { get; set; }

    /// <summary>
    /// Mécanismes à chaque pas, au sol comme en vol : sortie ou rentrée des jambes (2,5 s),
    /// portes de soute (20 s pour les deux), volets d'aérofrein (2 s pour la course).
    /// </summary>
    private void UpdateMechanisms(double h)
    {
        var target = GearDown ? 1.0 : 0.0;
        foreach (var wheel in Wheels)
            wheel.Extension += Math.Clamp(target - wheel.Extension, -h / 2.5, h / 2.5);
        if (!BayDoorsStopped)
            BayDoors += Math.Clamp((BayDoorsOpen ? 1.0 : 0.0) - BayDoors, -h / 20.0, h / 20.0);
        SpeedBrake += Math.Clamp(Math.Clamp(SpeedBrakeCommand, 0.0, 1.0) - SpeedBrake, -h / 2.0, h / 2.0);
        // Volets et becs d'un avion : sortis en grand train sorti et lent (approche, décollage), à moitié sous
        // 140 m/s près du sol, rentrés au-delà ; ils bougent en cinq secondes.
        var flaps = !IsAircraft ? 0.0
            : GearDown && AirSpeed < 110.0 ? 1.0
            : AirSpeed < 140.0 && AltitudeM < 3000.0 ? 0.4 : 0.0;
        Flaps += Math.Clamp(flaps - Flaps, -h / 5.0, h / 5.0);
    }

    /// <summary>Sortie des volets et des becs des ailes d'un avion (0 rentrés … 1 en grand), dessinée seulement.</summary>
    public double Flaps { get; set; }

    /// <summary>Sortie moyenne du train (0 rentré, 1 sorti) : trappes et jambes dessinées.</summary>
    public double GearExtension
    {
        get
        {
            var (sum, n) = (0.0, 0);
            foreach (var w in Wheels)
                (sum, n) = (sum + w.Extension, n + 1);
            return n > 0 ? sum / n : 0.0;
        }
    }

    /// <summary>Freins des roues (F maintenu).</summary>
    public bool Brakes { get; set; }

    /// <summary>Commande des roues motrices (−1 recule … 1 avance).</summary>
    public double DriveInput { get; set; }

    /// <summary>Part de la vitesse de pointe des roues permise (tempête de poussière : on n'y voit rien).</summary>
    public double DriveSpeedFactor { get; set; } = 1.0;

    /// <summary>Demi-largeur de la roue (ou des roues jumelées) le long de l'essieu (m).</summary>
    public static double TireHalfWidth(WheelModule w)
    {
        var width = Math.Clamp(w.WheelRadius * 0.6, 0.12, 0.45);
        return w.WheelRadius > 0.42 ? width * 1.15 : width * 0.5;
    }

    /// <summary>
    /// Géométrie d'une roue dans le repère du vaisseau : haut de la jambe, sens de la jambe
    /// (suspension), sens de roulement. Jambe selon le +X de la pièce, sauf quand ce +X est
    /// presque à l'horizontale (roue posée sur le flanc d'un châssis, dessus = +Z comme au
    /// hangar) : la roue sort alors sur le côté au bout d'un essieu et sa jambe descend
    /// selon −Z. Sans cela, le rayon de suspension partait de côté et ne touchait jamais le sol.
    /// </summary>
    public static (DVec3 Mount, DVec3 Leg, DVec3 Fore, bool Side) WheelFrame(Part part, WheelModule w) =>
        WheelFrame(part.Position, part.Rotation, part.SizeX, w);

    /// <summary><see cref="WheelFrame(Part, WheelModule)"/> pour une pièce en (<paramref name="position"/>, <paramref name="rotation"/>) (atelier).</summary>
    public static (DVec3 Mount, DVec3 Leg, DVec3 Fore, bool Side) WheelFrame(DVec3 position, DQuat rotation, double sizeX, WheelModule w)
    {
        var x = rotation.Rotate(DVec3.UnitX);
        var y = rotation.Rotate(DVec3.UnitY);
        if (Math.Abs(x.Z) >= 0.5)
            return (position, x, y, false);
        var leg = -DVec3.UnitZ;
        var fore = new DVec3(y.X, y.Y, 0.0);
        if (fore.LengthSquared() < 0.25 || Math.Abs(fore.Normalized().Dot(new DVec3(x.X, x.Y, 0.0).Normalized())) > 0.7)
            fore = DVec3.UnitY;   // roue tournée sur sa face : on roule vers le nez
        var outward = new DVec3(x.X, x.Y, 0.0).Normalized();
        return (position + outward * (sizeX * 0.5 + TireHalfWidth(w)), leg, fore.Normalized(), true);
    }

    public IEnumerable<WheelModule> Wheels => Parts.Select(p => p.Module<WheelModule>()).OfType<WheelModule>();

    /// <summary>Roues au sol au dernier pas.</summary>
    public int GroundedWheels { get; private set; }

    private (DVec3 Force, DVec3 TorqueLocal) WheelForces(double h)
    {
        GroundedWheels = 0;
        var wheels = Wheels.ToList();
        if (wheels.Count == 0)
            return (DVec3.Zero, DVec3.Zero);

        var force = DVec3.Zero;
        var torque = DVec3.Zero;
        var wWorld = Attitude.Rotate(AngularVelocity);
        var gravity = RefBody.Mu / Position.LengthSquared();
        var share = Mass / wheels.Count;
        var k = share * gravity / StaticSag;
        var c = 2.0 * Math.Sqrt(k * share) * 0.7;

        // Direction : chaque roue directrice braque selon sa place le long du véhicule (avant
        // dans le sens de la commande, arrière à l'inverse, milieu presque pas) ; braquer toutes
        // les roues du même côté ferait glisser le véhicule en crabe sans le faire tourner.
        var (front, rear) = (0.0, 0.0);
        var (left, right, height) = (0.0, 0.0, 0.0);
        var steerFront = false;
        var steerRear = false;
        foreach (var wheel in wheels)
        {
            var (m, l, f, _) = WheelFrame(wheel.Part, wheel);
            var along = (m - CenterOfMassLocal).Dot(f);
            var across = (m - CenterOfMassLocal).Dot(f.Cross(l));
            (front, rear) = (Math.Max(front, along), Math.Min(rear, along));
            (left, right) = (Math.Max(left, across), Math.Min(right, across));
            height += ((m - CenterOfMassLocal).Dot(l) + wheel.Reach - StaticSag) / wheels.Count;   // centre de masse au-dessus du sol
            if (wheel.Steer > 0.0 && wheel.SteerOn)
                (steerFront, steerRear) = (steerFront || along > 0.0, steerRear || along < 0.0);
        }
        var reachFront = Math.Max(front, -rear);
        var driven = wheels.Any(w => w.Motor > 0.0);
        // Empattement utile (deux trains directeurs : moitié) et accélération latérale permise.
        var wheelbase = Math.Max((front - rear) * (steerFront && steerRear ? 0.5 : 1.0), 0.5);
        // Seuil de renversement ≈ demi-voie / hauteur du centre de masse : on reste à 60 % (g/2 au plus).
        var tipping = 0.5 * (left - right) / Math.Max(height, 0.3);
        var lateral = Math.Clamp(0.6 * tipping, 0.1, 0.5) * gravity;

        foreach (var wheel in wheels)
        {
            wheel.Grounded = false;
            wheel.Compression = 0.0;
            wheel.Load = 0.0;
            if (wheel.Extension < 0.999 || Ground is not { } ground)
                continue;

            var part = wheel.Part;
            var (mount, leg, fore, _) = WheelFrame(part, wheel);
            var origin = Position + Attitude.Rotate(mount - CenterOfMassLocal);
            var dir = Attitude.Rotate(leg);
            var reach = wheel.Reach;

            // Rayon le long de la jambe, par pas guidés par la distance au sol.
            var t = 0.0;
            var hit = false;
            for (var i = 0; i < 24; i++)
            {
                var d = ground.Distance(origin + dir * t, Ut);
                if (d < 0.005)
                {
                    hit = true;
                    break;
                }
                t += Math.Max(d * 0.9, 0.01);
                if (t > reach)
                    break;
            }
            if (!hit)
                continue;

            var contact = origin + dir * t;
            var n = ground.Normal(contact, Ut);
            var arm = contact - Position;
            var v = Velocity + wWorld.Cross(arm) - SurfaceVelocity(RefBody, contact);
            var compression = reach - t;
            var vn = v.Dot(n);
            var fn = Math.Max(k * compression - c * vn, 0.0);
            if (fn <= 0.0)
                continue;

            // Direction de roulement : l'axe de la pièce porteuse, dans le plan du sol,
            // tournée par le lacet pour une roue directrice.
            var roll = Attitude.Rotate(fore);
            roll = (roll - n * roll.Dot(n)).Normalized();
            if (wheel.Steer > 0.0 && wheel.SteerOn && Math.Abs(Control.Z) > 1e-3)
            {
                var along = (mount - CenterOfMassLocal).Dot(fore);
                var place = reachFront > 1e-6 ? Math.Clamp(along / reachFront, -1.0, 1.0) : 1.0;
                // Un seul train directeur (roulette avant d'avion, ou arrière) : braquage complet.
                if (!(steerFront && steerRear))
                    place = along >= 0.0 ? 1.0 : -1.0;
                var angle = wheel.Steer * Control.Z * place * (wheel.SteerInvert ? -1.0 : 1.0); // même sens que la gouverne de direction
                // En vitesse, braquage limité pour ne pas dépasser ≈ g/2 en virage (renversement).
                // Véhicules à roues motrices seulement : au roulage, un avion garde toute sa
                // roulette avant (l'adhérence la limite déjà) pour tenir l'axe de piste.
                var speed = Math.Abs(v.Dot(roll));
                if (driven && speed > 1.0)
                {
                    var limit = Math.Atan(lateral * wheelbase / (speed * speed));
                    angle = Math.Clamp(angle, -limit, limit);
                }
                roll = DQuat.FromAxisAngle(n, angle).Rotate(roll);
            }
            var side = n.Cross(roll);

            var vRoll = v.Dot(roll);
            // Roue qui roule sans glisser : l'angle suit la distance parcourue.
            wheel.Spin = (wheel.Spin + vRoll * h / Math.Max(wheel.WheelRadius, 0.05)) % (2.0 * Math.PI);
            var vSide = v.Dot(side);
            var grip = wheel.Friction * fn;
            var fSide = -Math.Clamp(vSide / SlipRamp, -1.0, 1.0) * grip;
            var fRoll = Brakes && wheel.Brake
                ? -Math.Clamp(vRoll / SlipRamp, -1.0, 1.0) * grip * 0.55 * wheel.BrakeForce
                : -Math.Clamp(vRoll / SlipRamp, -1.0, 1.0) * fn * 0.02; // roulement
            if (wheel.Motor > 0.0 && wheel.MotorOn && Math.Abs(DriveInput) > 1e-3 && Math.Abs(vRoll) < wheel.MaxDriveSpeed * DriveSpeedFactor)
                fRoll += Math.Clamp(wheel.Motor * DriveInput, -grip, grip);

            var f = n * fn + roll * fRoll + side * fSide;
            force += f;
            torque += arm.Cross(f);
            wheel.Grounded = true;
            wheel.Compression = compression;
            wheel.Load = fn;
            GroundedWheels++;
        }

        return (force, Attitude.RotateInverse(torque));
    }
}
