namespace Apoapsis.Core;

/// <summary>
/// Amarrage (port de <c>docking.gd</c>) : géométrie des ports, forces externes
/// (attraction magnétique entre ports proches), fusion de deux vaisseaux en un
/// seul et désamarrage.
/// </summary>
public sealed partial class Vessel
{
    private DVec3 _externalForce;
    private DVec3 _externalTorque; // repère inertiel

    /// <summary>Ports d'amarrage du vaisseau.</summary>
    public IEnumerable<DockingPortModule> Ports =>
        Parts.Select(p => p.Module<DockingPortModule>()).OfType<DockingPortModule>();

    /// <summary>Centre de la face d'accostage, repère du vaisseau (origine en bas de pile).</summary>
    public static DVec3 PortFaceLocal(DockingPortModule port) =>
        port.Part.Position + port.Part.Rotation.Rotate(new DVec3(0.0, port.Part.Height * 0.5, 0.0));

    /// <summary>Centre de la face d'accostage, relatif au corps de référence (m).</summary>
    public DVec3 PortFace(DockingPortModule port) => Position + Attitude.Rotate(PortFaceLocal(port) - CenterOfMassLocal);

    /// <summary>Axe sortant du port (repère inertiel).</summary>
    public DVec3 PortAxis(DockingPortModule port) => (Attitude * port.Part.Rotation).Rotate(DVec3.UnitY);

    /// <summary>Vitesse de la face du port (rotation comprise).</summary>
    public DVec3 PortVelocity(DockingPortModule port) =>
        Velocity + Attitude.Rotate(AngularVelocity).Cross(Attitude.Rotate(PortFaceLocal(port) - CenterOfMassLocal));

    /// <summary>Applique une force (N, inertiel) au point donné (relatif au corps) pendant le prochain pas.</summary>
    public void AddForceAt(DVec3 force, DVec3 point)
    {
        _externalForce += force;
        _externalTorque += (point - Position).Cross(force);
    }

    /// <summary>Applique un couple (N·m, inertiel) pendant le prochain pas.</summary>
    public void AddTorque(DVec3 torque) => _externalTorque += torque;

    /// <summary>Forces externes de ce pas : force inertielle et couple local.</summary>
    private (DVec3 Force, DVec3 TorqueLocal) ExternalForces() => (_externalForce, Attitude.RotateInverse(_externalTorque));

    private void ClearExternalForces(double dt)
    {
        _externalForce = DVec3.Zero;
        _externalTorque = DVec3.Zero;
        foreach (var port in Ports)
            port.Cooldown = Math.Max(port.Cooldown - dt, 0.0);
    }

    /// <summary>
    /// Fusionne <paramref name="other"/> dans ce vaisseau par les ports
    /// <paramref name="mine"/> et <paramref name="theirs"/> : l'autre vaisseau est
    /// aligné exactement (axes opposés, faces confondues), son arbre de pièces est
    /// réenraciné sur son port puis accroché au nôtre ; la quantité de mouvement
    /// est conservée. <paramref name="other"/> se retrouve vide.
    /// </summary>
    public void Merge(DockingPortModule mine, Vessel other, DockingPortModule theirs)
    {
        var mA = Mass;
        var mB = other.Mass;
        var velocity = (Velocity * mA + other.Velocity * mB) / (mA + mB);

        // 1) Pose de chaque pièce de B dans le monde, après l'alignement exact des ports.
        var faceA = PortFace(mine);
        var axisA = PortAxis(mine);
        var faceB = other.PortFace(theirs);
        var snap = DQuat.FromTo(other.PortAxis(theirs), -axisA);
        if (mine.Align && theirs.Align)
        {
            // Roulis : la part de (notre attitude × la leur après calage⁻¹) qui tourne autour
            // de l'axe du port (décomposition « swing-twist »).
            var d = Attitude * (snap * other.Attitude).Conjugate();
            var along = new DVec3(d.X, d.Y, d.Z).Dot(axisA);
            var twist = new DQuat(d.W, axisA.X * along, axisA.Y * along, axisA.Z * along);
            var norm = Math.Sqrt(twist.W * twist.W + along * along);
            if (norm > 1e-9)
                snap = new DQuat(twist.W / norm, twist.X / norm, twist.Y / norm, twist.Z / norm) * snap;
        }
        var oldCom = CenterOfMassLocal;
        var sameLaunch = other.LineageId == LineageId;
        foreach (var q in other.Parts)
        {
            var world = other.Position + other.Attitude.Rotate(q.Position - other.CenterOfMassLocal);
            world = faceA + snap.Rotate(world - faceB);
            var rotation = snap * other.Attitude * q.Rotation;

            // … puis dans le repère de nos pièces.
            q.Position = oldCom + Attitude.RotateInverse(world - Position);
            q.Rotation = (Attitude.Conjugate() * rotation).Normalized();
            // Un morceau du même lanceur (LM resté dans le SLA du S-IVB) garde les étages qui
            // restent à venir chez nous : la libération du LM suit l'amarrage. Ailleurs, les
            // numéros d'étage de l'autre vaisseau ne veulent rien dire ici.
            if (q.Module<EngineModule>() is not { Active: true } && !(sameLaunch && q.Stage >= 0 && q.Stage < CurrentStage))
                q.Stage = -1;
        }

        // 2) Réenracine l'arbre de B sur son port et l'accroche au nôtre.
        var chain = new List<Part>();
        for (var c = theirs.Part; c is not null && other.Parts.Contains(c); c = c.Parent)
            chain.Add(c);
        for (var i = 0; i < chain.Count - 1; i++)
        {
            var child = chain[i];
            var parent = chain[i + 1];
            parent.Children.Remove(child);
            child.Children.Add(parent);
            parent.Parent = child;
        }
        theirs.Part.Parent = mine.Part;
        mine.Part.Children.Add(theirs.Part);

        // 3) Les pièces passent chez nous.
        Parts.AddRange(other.Parts);
        other.Parts.Clear();
        // Échantillons et mesures passent à bord du vaisseau combiné (LM remonté de la Lune).
        Samples.AddRange(other.Samples);
        other.Samples.Clear();
        ScienceData.AddRange(other.ScienceData);
        other.ScienceData.Clear();
        mine.DockedTo = theirs.Part;
        theirs.DockedTo = mine.Part;

        Rebuild();
        Position += Attitude.Rotate(CenterOfMassLocal - oldCom);
        Velocity = velocity;
        AngularVelocity *= mA / (mA + mB);
        Events.Add($"Amarré à {other.Name}");
    }

    /// <summary>
    /// Désamarre <paramref name="port"/> : la moitié « enfant » repart seule, avec
    /// une impulsion qui sépare les deux à 0,3 m/s. Renvoie ce nouveau vaisseau.
    /// </summary>
    public Vessel? Undock(DockingPortModule port)
    {
        if (port.DockedTo?.Module<DockingPortModule>() is not { } other)
            return null;

        // Le port qui a son parent dans l'autre moitié est l'enfant de l'amarrage.
        var child = other.Part.Parent == port.Part ? other : port;
        var childMass = Part.Subtree(child.Part).Sum(p => p.TotalMass);
        var restMass = Math.Max(Mass - childMass, 1.0);
        var impulse = 0.3 / (1.0 / Math.Max(childMass, 1.0) + 1.0 / restMass);

        port.DockedTo = null;
        other.DockedTo = null;
        port.Cooldown = other.Cooldown = 10.0;

        var separated = Decouple(child.Part, impulse);
        if (separated is null)
            return null;
        separated.IsDebris = false;
        separated.Name = separated.Parts.Any(p => p.Module<CommandModule>() is not null) ? $"{Name} (séparé)" : $"{Name} (module)";
        Events.Add("Désamarré");
        return separated;
    }
}
