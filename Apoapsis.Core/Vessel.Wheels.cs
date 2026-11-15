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
    }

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

        foreach (var wheel in wheels)
        {
            wheel.Grounded = false;
            wheel.Compression = 0.0;
            wheel.Load = 0.0;
            if (wheel.Extension < 0.999 || Ground is not { } ground)
                continue;

            var part = wheel.Part;
            var q = Attitude * part.Rotation;
            var origin = Position + Attitude.Rotate(part.Position - CenterOfMassLocal);
            var dir = q.Rotate(DVec3.UnitX);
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
            var roll = q.Rotate(DVec3.UnitY);
            roll = (roll - n * roll.Dot(n)).Normalized();
            if (wheel.Steer > 0.0 && wheel.SteerOn && Math.Abs(Control.Z) > 1e-3)
                roll = DQuat.FromAxisAngle(n, wheel.Steer * Control.Z * (wheel.SteerInvert ? -1.0 : 1.0)).Rotate(roll); // même sens que la gouverne de direction
            var side = n.Cross(roll);

            var vRoll = v.Dot(roll);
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
