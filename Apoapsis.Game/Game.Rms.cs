using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Bras robotique de la navette (RMS, « Canadarm ») : épaule au bord gauche de la soute, à l'avant ; bras de 6,4 m
/// et avant-bras de 7,1 m, poignet et effecteur (1,8 m). Six articulations (épaule en lacet et en tangage, coude,
/// poignet en tangage, en lacet et en roulis) qui vont vers leur consigne à 4°/s au plus, comme le vrai (lent). Rangé,
/// il est allongé le long du longeron. Il ne sort que soute ouverte. La pince saisit un vaisseau libre à moins de 2 m
/// (satellite) : il suit alors l'effecteur, jusqu'à ce qu'on le libère (il s'écarte de l'orbiteur à 5 cm/s).
/// </summary>
public sealed partial class Game
{
    public const double RmsUpper = 6.4, RmsLower = 7.1, RmsWrist = 1.8, RmsRate = 4.0 * Math.PI / 180.0, RmsGrapple = 2.0;

    /// <summary>Articulations du bras (rad) : lacet d'épaule, tangage d'épaule, coude, poignet (tangage, lacet, roulis).</summary>
    public sealed class RmsArm
    {
        public readonly double[] Angles = new double[6];
        public readonly double[] Commands = new double[6];
        public Vessel? Payload;
        public DVec3 PayloadOffset;       // position de la charge dans le repère de l'effecteur
        public DQuat PayloadTurn = DQuat.Identity;
    }

    /// <summary>Charge tenue par les verrous de la soute (null : aucune) ; la pince la libère en la saisissant.</summary>
    public Vessel? BayCargo { get; private set; }

    /// <summary>Centre de la charge de la soute (repère du vaisseau) : au milieu, derrière le port d'amarrage, un peu haut.</summary>
    public DVec3 BayCargoLocal => Vessel.Parts.FirstOrDefault(p => p.Id == "navette_soute") is { } bay
        ? bay.Position + new DVec3(0.0, -0.5, 0.2) : DVec3.Zero;

    /// <summary>Arrime <paramref name="cargo"/> dans la soute (axe le long de l'orbiteur) ; pas de contact tant qu'ils se chevauchent.</summary>
    public void StowInBay(Vessel cargo)
    {
        BayCargo = cargo;
        cargo.NoContactWith.Add(Vessel);
        Vessel.NoContactWith.Add(cargo);
        HoldBayCargo();
    }

    private void HoldBayCargo()
    {
        if (BayCargo is not { } cargo)
            return;
        if (!Others.Contains(cargo) || Rms is null)
        {
            BayCargo = null;
            return;
        }
        cargo.Position = Vessel.Position + Vessel.Attitude.Rotate(BayCargoLocal - Vessel.CenterOfMassLocal);
        cargo.Attitude = Vessel.Attitude;
        cargo.Velocity = Vessel.Velocity;
        cargo.AngularVelocity = DVec3.Zero;
        cargo.Ut = System.Ut;
    }

    /// <summary>Bras de l'orbiteur piloté (null : pas d'orbiteur).</summary>
    public RmsArm? Rms => Vessel.Parts.Any(p => p.Id == "navette_soute") ? _rms ??= new RmsArm() : null;
    private RmsArm? _rms;

    /// <summary>Épaule du bras (repère du vaisseau, autour de son origine de pièces).</summary>
    private DVec3 RmsShoulder()
    {
        var bay = Vessel.Parts.First(p => p.Id == "navette_soute");
        return bay.Position + new DVec3(-(bay.Radius - 0.3), bay.Height * 0.5 - 1.0, bay.Radius * 0.8);
    }

    /// <summary>Repère et points du bras (repère du vaisseau) : épaule, coude, poignet, bout de l'effecteur, direction de l'effecteur.</summary>
    public (DVec3 Shoulder, DVec3 Elbow, DVec3 Wrist, DVec3 Tip, DVec3 Pointing) RmsPose(RmsArm arm)
    {
        var a = arm.Angles;
        var s = RmsShoulder();
        // Lacet 0 : vers l'arrière (−Y) ; positif vers le milieu de la soute (+X).
        var h = new DVec3(Math.Sin(a[0]), -Math.Cos(a[0]), 0.0);
        DVec3 Dir(double elevation) => h * Math.Cos(elevation) + DVec3.UnitZ * Math.Sin(elevation);
        var elbow = s + Dir(a[1]) * RmsUpper;
        var wrist = elbow + Dir(a[1] + a[2]) * RmsLower;
        var pointing = Dir(a[1] + a[2] + a[3]);
        var side = DVec3.UnitZ.Cross(h).Normalized();
        pointing = (pointing * Math.Cos(a[4]) + side * Math.Sin(a[4])).Normalized();
        return (s, elbow, wrist, wrist + pointing * RmsWrist, pointing);
    }

    /// <summary>Consignes qui amènent le bout de l'effecteur sur <paramref name="target"/> (repère du vaisseau), poignet dans le prolongement ; false hors de portée.</summary>
    public bool RmsReach(DVec3 target)
    {
        if (Rms is not { } arm)
            return false;
        var d = target - RmsShoulder();
        var yaw = Math.Atan2(d.X, -d.Y);
        var r = Math.Sqrt(d.X * d.X + d.Y * d.Y);
        var z = d.Z;
        var lb = RmsLower + RmsWrist;
        var dist = Math.Sqrt(r * r + z * z);
        if (dist > RmsUpper + lb - 0.05 || dist < Math.Abs(lb - RmsUpper) + 0.05)
            return false;
        // Deux segments, coude vers le haut : angle au coude par la loi des cosinus.
        var cosElbow = Math.Clamp((dist * dist - RmsUpper * RmsUpper - lb * lb) / (2.0 * RmsUpper * lb), -1.0, 1.0);
        var elbow = -Math.Acos(cosElbow);
        var shoulder = Math.Atan2(z, r) - Math.Atan2(lb * Math.Sin(elbow), RmsUpper + lb * Math.Cos(elbow));
        arm.Commands[0] = yaw;
        arm.Commands[1] = shoulder;
        arm.Commands[2] = elbow;
        arm.Commands[3] = 0.0;
        arm.Commands[4] = 0.0;
        return true;
    }

    /// <summary>Bras rangé le long du longeron (la charge saisie est d'abord libérée).</summary>
    /// <summary>Bras vers l'attache de la charge de la soute (pince 2,5 m au-dessus de son centre) ; false sans charge ou hors de portée.</summary>
    public bool RmsToCargo() => BayCargo is not null && RmsReach(BayCargoLocal + new DVec3(0.0, 0.0, 2.5));

    /// <summary>Bras levé : la pince 9 m au-dessus du milieu de la soute (charge sortie, ou bras prêt).</summary>
    public bool RmsLift() => Vessel.Parts.FirstOrDefault(p => p.Id == "navette_soute") is { } bay && RmsReach(bay.Position + new DVec3(0.0, -0.5, 9.0));

    /// <summary>Freins : chaque articulation s'arrête où elle est.</summary>
    public void RmsHold()
    {
        if (Rms is { } arm)
            Array.Copy(arm.Angles, arm.Commands, 6);
    }

    /// <summary>Pilotage direct d'une articulation : <paramref name="delta"/> rad de plus sur sa consigne.</summary>
    public void RmsJog(int joint, double delta)
    {
        if (Rms is { } arm)
            arm.Commands[joint] += delta;
    }

    public void RmsStow()
    {
        if (Rms is not { } arm)
            return;
        Array.Clear(arm.Commands);
    }

    /// <summary>Vaisseau libre à portée de la pince, ou null.</summary>
    public Vessel? RmsGrappleable()
    {
        if (Rms is not { Payload: null } arm || Vessel.BayDoors < 0.9)
            return null;
        var tip = Vessel.Position + Vessel.Attitude.Rotate(RmsPose(arm).Tip - Vessel.CenterOfMassLocal);
        return Others.Where(o => o.RefBody == Vessel.RefBody && !o.Landed)
            .MinBy(o => (o.Position - tip).Length()) is { } nearest && (nearest.Position - tip).Length() < RmsGrapple + nearest.BoundingRadius
            ? nearest : null;
    }

    /// <summary>Saisit le vaisseau à portée de la pince ; "" ou la raison du refus.</summary>
    public string RmsGrab()
    {
        if (Rms is not { } arm)
            return "Pas de bras robotique.";
        if (Vessel.BayDoors < 0.9)
            return "Ouvrir d'abord les portes de soute.";
        if (RmsGrappleable() is not { } target)
            return "Rien à portée de la pince (2 m).";
        var (frame, tip) = RmsEffector(arm);
        if (target == BayCargo)
        {
            BayCargo = null; // la pince la tient : verrous de soute ouverts
            Log($"Soute : verrous de {target.Name} ouverts");
        }
        arm.Payload = target;
        arm.PayloadOffset = frame.RotateInverse(target.Position - tip);
        arm.PayloadTurn = frame.Conjugate() * target.Attitude;
        Log($"Bras : {target.Name} saisi");
        return "";
    }

    /// <summary>Libère la charge : elle s'écarte doucement du bras.</summary>
    public void RmsRelease()
    {
        if (Rms is not { Payload: { } payload } arm)
            return;
        // Écartée de l'orbiteur (les ressorts de la pince la repoussent).
        var away = payload.Position - Vessel.Position;
        payload.Velocity = Vessel.Velocity + (away.LengthSquared() > 1e-6 ? away.Normalized() : Vessel.Attitude.Rotate(DVec3.UnitZ)) * 0.05;
        payload.AngularVelocity = DVec3.Zero;
        arm.Payload = null;
        Log($"Bras : {payload.Name} libéré");
    }

    /// <summary>Repère de l'effecteur (rotation, monde) et position de son bout (relatif au corps).</summary>
    private (DQuat Frame, DVec3 Tip) RmsEffector(RmsArm arm)
    {
        var pose = RmsPose(arm);
        var up = DVec3.UnitZ - pose.Pointing * pose.Pointing.Z;
        up = up.LengthSquared() > 1e-6 ? up.Normalized() : DVec3.UnitX;
        var local = DQuat.FromBasis(pose.Pointing.Cross(up), pose.Pointing, up) * DQuat.FromAxisAngle(DVec3.UnitY, arm.Angles[5]);
        return (Vessel.Attitude * local, Vessel.Position + Vessel.Attitude.Rotate(pose.Tip - Vessel.CenterOfMassLocal));
    }

    /// <summary>Articulations vers leurs consignes ; la charge saisie suit l'effecteur.</summary>
    private void UpdateRms(double dt)
    {
        HoldBayCargo();
        if (_rms is not { } arm || Rms is null)
            return;
        // Soute fermée : le bras reste rangé.
        if (Vessel.BayDoors < 0.9)
            Array.Clear(arm.Commands);
        for (var i = 0; i < 6; i++)
            arm.Angles[i] += Math.Clamp(arm.Commands[i] - arm.Angles[i], -RmsRate * dt, RmsRate * dt);
        if (arm.Payload is { } payload)
        {
            if (!Others.Contains(payload))
            {
                arm.Payload = null;
                return;
            }
            var (frame, tip) = RmsEffector(arm);
            payload.Position = tip + frame.Rotate(arm.PayloadOffset);
            payload.Attitude = (frame * arm.PayloadTurn).Normalized();
            payload.Velocity = Vessel.Velocity;
            payload.AngularVelocity = DVec3.Zero;
            payload.Ut = System.Ut;
        }
    }

    /// <summary>Dessine le bras (tubes blancs, articulations sombres) quand l'orbiteur est proche de la caméra.</summary>
    private void AppendRms(SceneView scene, DVec3 camPos, double ut)
    {
        if (_rms is not { } arm || Rms is null)
            return;
        var at = AbsoluteOf(Vessel) - camPos;
        if (at.Length() > 2000.0)
            return;
        var pose = RmsPose(arm);
        DVec3 W(DVec3 local) => at + Vessel.Attitude.Rotate(local - Vessel.CenterOfMassLocal);
        var white = MeshVertex.Rgba(0.92f, 0.92f, 0.9f, 1f);
        var dark = MeshVertex.Rgba(0.25f, 0.25f, 0.27f, 0.85f);
        VesselMesh.AddTube(scene, W(pose.Shoulder - DVec3.UnitZ * 0.4), W(pose.Shoulder), 0.25, dark);
        VesselMesh.AddTube(scene, W(pose.Shoulder), W(pose.Elbow), 0.19, white);
        VesselMesh.AddTube(scene, W(pose.Elbow), W(pose.Wrist), 0.17, white);
        VesselMesh.AddTube(scene, W(pose.Wrist), W(pose.Tip - pose.Pointing * 0.6), 0.16, dark);
        VesselMesh.AddTube(scene, W(pose.Tip - pose.Pointing * 0.6), W(pose.Tip), 0.22, white);
        foreach (var joint in new[] { pose.Shoulder, pose.Elbow, pose.Wrist })
            VesselMesh.AddTube(scene, W(joint) - Vessel.Attitude.Rotate(DVec3.UnitX) * 0.25, W(joint) + Vessel.Attitude.Rotate(DVec3.UnitX) * 0.25, 0.24, dark);
    }
}
