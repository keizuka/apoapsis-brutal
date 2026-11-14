using Apoapsis.Core;
using Apoapsis.Game.Models;

namespace Apoapsis.Game;

/// <summary>
/// Animation procédurale du scaphandre (Rust Space Suit, squelette Mixamo) : les
/// articulations tournent autour de leur axe local X pour fléchir, avec un balancement
/// de marche proportionnel à la vitesse au sol. Aucune donnée d'animation n'est
/// embarquée : la pose est calculée à chaque frame à partir de l'état du vaisseau.
/// </summary>
public static class SuitAnimation
{
    private sealed class State
    {
        public double Clock;
        public double Phase;
        public double Walk;
        public double Air;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vessel, State> States = new();

    /// <summary>Avance l'horloge et la phase de marche d'un astronaute (une fois par frame).</summary>
    public static void Step(Vessel v, double dt)
    {
        if (v.Parts is not [{ Id: "astronaute" }])
            return;
        var st = States.GetOrCreateValue(v);
        st.Clock += dt;
        var up = v.Position.Normalized();
        var ground = Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var rel = v.Velocity - ground;
        var horizontal = rel - up * rel.Dot(up);
        var speed = horizontal.Length();
        st.Phase += speed * dt * (2.0 * Math.PI / 1.5);
        st.Walk = Math.Clamp(speed / 1.4, 0.0, 1.0);
        var grounded = v.Landed || v.ContactCount > 0 || v.GroundedWheels > 0;
        st.Air += ((grounded ? 0.0 : 1.0) - st.Air) * Math.Min(dt * 6.0, 1.0);
    }

    /// <summary>Rotations locales des articulations pour la frame courante.</summary>
    public static DQuat[] Rotations(Vessel v, SkinnedModel suit)
    {
        var bones = suit.Rig.Names.Length;
        var q = new DQuat[bones];
        Array.Fill(q, DQuat.Identity);
        var st = States.TryGetValue(v, out var s) ? s : new State { Walk = 0.0, Air = 0.0 };
        var walk = st.Walk;
        var air = st.Air;
        var phase = st.Phase;
        var idle = 1.0 - walk;

        // Repos : bras le long du corps. Le scaphandre est en A-pose (bras à 46° sous
        // l'horizontale, 52° de plus les abaissent) ; un personnage en T-pose en demande 46 de plus.
        var armDown = Environment.GetEnvironmentVariable("APOAPSIS_SUIT_ARMS") is { } armText
            && double.TryParse(armText, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var armValue)
            ? armValue
            : 98.0 - RestArmDrop(suit) - 34.0 * air;
        var elbow = 12.0 + 6.0 * walk;

        void Add(string fragment, double x = 0.0, double y = 0.0, double z = 0.0)
        {
            var i = suit.Bone(fragment);
            if (i < 0)
                return;
            var r = DQuat.Identity;
            if (Math.Abs(x) > 1e-6)
                r *= DQuat.FromAxisAngle(DVec3.UnitX, x * Math.PI / 180.0);
            if (Math.Abs(y) > 1e-6)
                r *= DQuat.FromAxisAngle(DVec3.UnitY, y * Math.PI / 180.0);
            if (Math.Abs(z) > 1e-6)
                r *= DQuat.FromAxisAngle(DVec3.UnitZ, z * Math.PI / 180.0);
            q[i] = r;
        }

        var breathe = Math.Sin(st.Clock * 1.8) * 1.5;
        var swing = Math.Sin(phase) * 26.0 * walk;
        var kneeL = -(6.0 + 30.0 * Math.Max(0.0, Math.Sin(phase)) * walk) - 18.0 * air;
        var kneeR = -(6.0 + 30.0 * Math.Max(0.0, -Math.Sin(phase)) * walk) - 18.0 * air;

        // Torse : léger souffle au repos, inclinaison en marche, buste relâché en vol.
        Add(suit.Bone("Spine_") >= 0 ? "Spine_" : ":Spine", x: 2.0 + breathe * idle + 4.0 * walk + 6.0 * air);
        Add("Spine1", y: swing * 0.12);
        Add("Neck", x: -1.5 * air);

        // Bras : abaissés, balancement opposé aux jambes.
        Add("LeftArm", x: armDown + swing * 0.55 + 8.0 * air, z: -6.0 * air);
        Add("RightArm", x: armDown - swing * 0.55 + 8.0 * air, z: 6.0 * air);
        Add("LeftForeArm", x: elbow);
        Add("RightForeArm", x: elbow + 4.0 * walk);

        // Jambes : cuisses en opposition, genoux qui se plient au retour.
        Add("LeftUpLeg", x: -swing + 12.0 * air);
        Add("RightUpLeg", x: swing + 12.0 * air);
        Add("LeftLeg", x: kneeL);
        Add("RightLeg", x: kneeR);
        Add("LeftFoot", x: -kneeL * 0.55 + swing * 0.15);
        Add("RightFoot", x: -kneeR * 0.55 - swing * 0.15);

        return q;
    }

    /// <summary>Angle (°) du bras gauche au repos sous l'horizontale, d'après le squelette du fichier (Y haut).</summary>
    private static double RestArmDrop(SkinnedModel suit)
    {
        var arm = suit.Bone("LeftArm");
        var fore = suit.Bone("LeftForeArm");
        if (arm < 0 || fore < 0)
            return 46.0;
        var a = suit.Rig.RestWorld[arm];
        var b = suit.Rig.RestWorld[fore];
        var (dx, dy, dz) = (b[12] - a[12], b[13] - a[13], b[14] - a[14]);
        return Math.Atan2(-dy, Math.Sqrt(dx * dx + dz * dz)) * 180.0 / Math.PI;
    }
}
