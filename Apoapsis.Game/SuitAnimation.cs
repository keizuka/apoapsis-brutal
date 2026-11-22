using Apoapsis.Core;
using Apoapsis.Game.Models;

namespace Apoapsis.Game;

/// <summary>
/// Animation procédurale du scaphandre et de la tenue de ville (squelettes Mixamo), avec un
/// balancement de marche proportionnel à la vitesse au sol. Aucune donnée d'animation n'est
/// embarquée : la pose est calculée à chaque frame à partir de l'état du vaisseau.
/// Axes des articulations (vérifiés sur les deux modèles, voir CharactersTests) : jambes autour
/// de X (cuisse vers l'avant en positif, genou plié en négatif) ; bras abaissés autour de X, portés
/// vers l'avant autour de Z (positif à gauche, négatif à droite), coudes pliés de même autour de Z.
/// </summary>
public static class SuitAnimation
{
    private sealed class State
    {
        public double Clock;
        public double Phase;
        public double Walk;
        /// <summary>Part de course (0 marche … 1 course franche), lissée.</summary>
        public double Run;
        public double Air;
        /// <summary>Réception d'un saut (1 au contact, décroît en 0,35 s) : genoux fléchis.</summary>
        public double Landing;
        /// <summary>Montée (escalier, rampe : 0 … 1, lissée) et distance au centre du corps à l'image précédente.</summary>
        public double Climb;
        public double LastRadius;
        /// <summary>Sur une échelle (0 … 1, lissé) et phase des échelons (mains et pieds alternés).</summary>
        public double Ladder;
        public double LadderPhase;
        public bool OnLadder;
        /// <summary>Geste en cours (« sample », « flag ») et son horloge ; caisse portée ; travail (colon à une machine).</summary>
        public string Gesture = "";
        public double GestureStart, GestureLength;
        public bool Carry, Work;
        public double CarryLevel, WorkLevel;
        /// <summary>Faible gravité (Lune) : allure sautillante, lissée.</summary>
        public double LowGravity;
    }

    /// <summary>Lance un geste : « sample » (accroupi, la main au sol), « flag » (planter le drapeau), pendant <paramref name="seconds"/> s.</summary>
    public static void Gesture(Vessel v, string kind, double seconds)
    {
        var st = States.GetOrCreateValue(v);
        (st.Gesture, st.GestureStart, st.GestureLength) = (kind, st.Clock, seconds);
    }

    /// <summary>Porte une caisse à deux mains (bras tendus devant soi).</summary>
    public static void SetCarry(Vessel v, bool carry) => States.GetOrCreateValue(v).Carry = carry;

    /// <summary>Travaille à une machine (colon) : bras devant soi qui s'activent.</summary>
    public static void SetWork(Vessel v, bool work) => States.GetOrCreateValue(v).Work = work;

    /// <summary>L'astronaute est sur une échelle (posé par la marche) : pose de grimpeur.</summary>
    public static void SetLadder(Vessel v, bool on) => States.GetOrCreateValue(v).OnLadder = on;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vessel, State> States = new();

    /// <summary>APOAPSIS_FOULEE=0,25 : foulée de course figée à cette fraction du cycle (captures stables).</summary>
    private static readonly double? FrozenStride =
        double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_FOULEE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : null;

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
        // Cycle (deux pas) : 1,5 m en marchant, 2,6 m en courant ; l'allure suit la vitesse.
        var run = Math.Clamp((speed - 1.9) / 1.4, 0.0, 1.0);
        st.Run += (run - st.Run) * Math.Min(dt * 5.0, 1.0);
        // À reculons (vitesse opposée au regard), le cycle se déroule à l'envers.
        var facing = v.Attitude.Rotate(DVec3.UnitZ);
        var sense = horizontal.Dot(facing) < -0.1 * speed ? -1.0 : 1.0;
        st.Phase += sense * speed * dt * (2.0 * Math.PI / (1.5 + 1.1 * st.Run));
        st.Walk += (Math.Clamp(speed / 1.2, 0.0, 1.0) - st.Walk) * Math.Min(dt * 8.0, 1.0);
        var grounded = v.Landed || v.ContactCount > 0 || v.GroundedWheels > 0;
        if (FrozenStride is { } stride)
        {
            (st.Phase, st.Walk, st.Run, st.Air, st.Landing, st.Clock) = (stride * 2.0 * Math.PI, 1.0, 1.0, 0.0, 0.0, 0.0);
            return;
        }
        // Montée : la distance au centre du corps croît en marchant (marches franchies d'un coup : lissé).
        var radius = v.Position.Length();
        // Échelle : phase suivant la montée ou la descente (un échelon tous les 30 cm).
        st.Ladder += ((st.OnLadder ? 1.0 : 0.0) - st.Ladder) * Math.Min(dt * 6.0, 1.0);
        if (st.OnLadder && st.LastRadius > 0.0)
            st.LadderPhase += (radius - st.LastRadius) / 0.6 * 2.0 * Math.PI;
        var rising = st.LastRadius > 0.0 && dt > 1e-6 && grounded && speed > 0.3 ? (radius - st.LastRadius) / dt : 0.0;
        st.LastRadius = radius;
        st.Climb += (Math.Clamp(rising / 0.5, 0.0, 1.0) - st.Climb) * Math.Min(dt * 4.0, 1.0);
        if (grounded && st.Air > 0.5)
            st.Landing = Math.Min(1.0, st.Air); // on retombe : amorti
        st.Landing = Math.Max(0.0, st.Landing - dt / 0.35);
        st.Air += ((grounded ? 0.0 : 1.0) - st.Air) * Math.Min(dt * 6.0, 1.0);
        var gravity = v.RefBody.Mu / Math.Max(v.Position.LengthSquared(), 1.0);
        st.LowGravity += ((gravity < 3.0 ? 1.0 : 0.0) - st.LowGravity) * Math.Min(dt * 2.0, 1.0);
        st.CarryLevel += ((st.Carry ? 1.0 : 0.0) - st.CarryLevel) * Math.Min(dt * 5.0, 1.0);
        st.WorkLevel += ((st.Work ? 1.0 : 0.0) - st.WorkLevel) * Math.Min(dt * 3.0, 1.0);
    }

    /// <summary>
    /// Balancement de la tête (m, vertical) pour la vue subjective à pied : deux creux par cycle
    /// (un par pas), plus marqués en courant, et l'amorti d'une réception de saut.
    /// </summary>
    public static double HeadBob(Vessel v)
    {
        if (!States.TryGetValue(v, out var st))
            return 0.0;
        var step = -Math.Abs(Math.Sin(st.Phase)) * (0.035 + 0.05 * st.Run) * st.Walk;
        return step - 0.12 * Math.Sin(st.Landing * Math.PI * 0.5);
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
        var run = st.Run * walk;
        var elbow = 12.0 + 6.0 * walk + 70.0 * run; // bras pliés en courant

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

        var breathe = Math.Sin(st.Clock * (1.8 + 1.6 * run)) * (1.5 + 1.0 * run);
        // Cuisses en opposition (plus amples en courant) ; le genou plie pendant que la jambe
        // repasse devant (phase de suspension, cos > 0 à gauche : la cuisse gauche, -swing = sin,
        // avance alors), à peine au contact du sol.
        var swing = -Math.Sin(phase) * (24.0 + 18.0 * run) * walk;
        // Faible gravité : les astronautes d'Apollo sautillaient, jambes presque ensemble, poussée des deux genoux à
        // chaque bond ; l'écart des cuisses se referme, les deux jambes balancent ensemble.
        var lope = st.LowGravity * walk;
        var hop = Math.Sin(phase * 2.0) * 18.0 * lope;
        swing *= 1.0 - 0.75 * st.LowGravity;
        double Knee(double c) => -(5.0 + (8.0 + 6.0 * run) * walk + (40.0 + 55.0 * run) * Math.Pow(Math.Max(0.0, c), 1.4) * walk);
        // Réception : genoux et hanches fléchis, puis on se relève.
        var land = Math.Sin(st.Landing * Math.PI * 0.5);
        // Escalier : la jambe qui repasse devant monte plus haut (genou et cuisse), buste penché.
        var climb = st.Climb * walk;
        var kneeL = Knee(Math.Cos(phase)) - 18.0 * air - 45.0 * land - 35.0 * climb * Math.Max(0.0, Math.Cos(phase));
        var kneeR = Knee(-Math.Cos(phase)) - 18.0 * air - 45.0 * land - 35.0 * climb * Math.Max(0.0, -Math.Cos(phase));

        // Torse : léger souffle au repos, inclinaison en marche (plus en course), buste relâché en vol.
        Add(suit.Bone("Spine_") >= 0 ? "Spine_" : ":Spine", x: 2.0 + breathe * idle + 4.0 * walk + 8.0 * run + 6.0 * air + 8.0 * climb);
        Add("Spine1", y: swing * (0.12 + 0.08 * run));

        // Bras : abaissés, balancement d'avant en arrière opposé à la jambe du même côté (le
        // gauche avance quand la cuisse gauche recule), un peu écartés en vol.
        var armSwing = swing * (0.55 + 0.35 * run);
        Add("LeftArm", x: armDown - 8.0 * air, z: armSwing);
        Add("RightArm", x: armDown - 8.0 * air, z: armSwing);
        Add("LeftForeArm", z: elbow);
        Add("RightForeArm", z: -(elbow + 4.0 * walk));

        // Jambes : cuisses en opposition, genoux qui se plient au retour.
        // En course et dans l'escalier, la cuisse qui repasse devant monte plus haut ; en l'air,
        // les jambes traînent un peu ; à la réception, hanches et genoux fléchis.
        Add("LeftUpLeg", x: -swing + (10.0 * run + 25.0 * climb) * Math.Max(0.0, Math.Cos(phase)) - 12.0 * air + 30.0 * land + hop);
        Add("RightUpLeg", x: swing + (10.0 * run + 25.0 * climb) * Math.Max(0.0, -Math.Cos(phase)) - 12.0 * air + 30.0 * land + hop);
        Add("LeftLeg", x: kneeL - 2.0 * Math.Abs(hop));
        Add("RightLeg", x: kneeR - 2.0 * Math.Abs(hop));
        Add("LeftFoot", x: -kneeL * 0.55 + swing * 0.15);
        Add("RightFoot", x: -kneeR * 0.55 - swing * 0.15);

        // Au repos, le regard balaie lentement les alentours.
        var look = Math.Sin(st.Clock * 0.35) * Math.Sin(st.Clock * 0.13 + 1.0) * 35.0 * idle * (1.0 - air);
        Add("Neck", x: -1.5 * air, y: look);

        // Caisse portée : bras tendus devant soi, coudes un peu pliés.
        if (st.CarryLevel > 0.01)
        {
            var c = st.CarryLevel;
            Add("LeftArm", x: armDown * (1.0 - 0.35 * c), z: 70.0 * c + armSwing * (1.0 - c));
            Add("RightArm", x: armDown * (1.0 - 0.35 * c), z: -70.0 * c + armSwing * (1.0 - c));
            Add("LeftForeArm", z: elbow + 35.0 * c);
            Add("RightForeArm", z: -(elbow + 4.0 * walk + 35.0 * c));
        }

        // Colon au travail : bras devant soi, mains qui s'activent, buste penché.
        if (st.WorkLevel > 0.01)
        {
            var w = st.WorkLevel * idle;
            var busy = Math.Sin(st.Clock * 4.0);
            Add(suit.Bone("Spine_") >= 0 ? "Spine_" : ":Spine", x: 2.0 + 18.0 * w);
            Add("LeftArm", x: armDown * (1.0 - 0.3 * w), z: (60.0 + 15.0 * busy) * w);
            Add("RightArm", x: armDown * (1.0 - 0.3 * w), z: -(60.0 - 15.0 * busy) * w);
            Add("LeftForeArm", z: elbow + 45.0 * w);
            Add("RightForeArm", z: -(elbow + 45.0 * w));
        }

        // Gestes : accroupi pour un échantillon, drapeau planté (deux mains sur la hampe qu'on enfonce).
        if (st.Gesture.Length > 0 && st.Clock - st.GestureStart is var g && g < st.GestureLength)
        {
            var k = Math.Sin(Math.Clamp(g / st.GestureLength, 0.0, 1.0) * Math.PI); // monte puis redescend
            if (st.Gesture == "sample")
            {
                Add(suit.Bone("Spine_") >= 0 ? "Spine_" : ":Spine", x: 2.0 + 35.0 * k);
                Add("LeftUpLeg", x: 70.0 * k);
                Add("RightUpLeg", x: 55.0 * k);
                Add("LeftLeg", x: -95.0 * k);
                Add("RightLeg", x: -80.0 * k);
                Add("LeftFoot", x: 30.0 * k);
                Add("RightFoot", x: 25.0 * k);
                Add("RightArm", x: armDown, z: -75.0 * k);
                Add("RightForeArm", z: -(elbow + 10.0 * k));
            }
            else if (st.Gesture == "flag")
            {
                var push = Math.Max(0.0, Math.Sin(g * 5.0)) * k; // coups pour enfoncer la hampe
                Add("LeftArm", x: armDown * (1.0 - 0.5 * k), z: (95.0 - 25.0 * push) * k);
                Add("RightArm", x: armDown * (1.0 - 0.5 * k), z: -(95.0 - 25.0 * push) * k);
                Add("LeftForeArm", z: elbow + 30.0 * k);
                Add("RightForeArm", z: -(elbow + 30.0 * k));
                Add(suit.Bone("Spine_") >= 0 ? "Spine_" : ":Spine", x: 2.0 + 10.0 * push);
            }
            else if (st.Gesture == "salute")
            {
                // Salut au drapeau : bras droit levé de côté, avant-bras replié, la main au bord du casque.
                var hold = Math.Clamp(Math.Min(g, st.GestureLength - g) / 0.6, 0.0, 1.0);
                Add("RightArm", x: armDown * (1.0 - 0.75 * hold), z: -55.0 * hold);
                Add("RightForeArm", z: -(elbow + 115.0 * hold));
                Add("Neck", x: -4.0 * hold);
            }
        }
        else if (st.Gesture == "flag")
            (st.Gesture, st.GestureStart, st.GestureLength) = ("salute", st.Clock, 3.0); // hampe plantée : on salue
        else if (st.Gesture.Length > 0)
            st.Gesture = "";

        // Échelle : bras levés vers les échelons, mains et genoux qui montent en alternance.
        if (st.Ladder > 0.01)
        {
            var k = st.Ladder;
            var reach = Math.Sin(st.LadderPhase);
            // Bras portés vers l'avant et le haut (échelons devant soi), coudes un peu pliés.
            Add("LeftArm", x: armDown, z: (130.0 + 20.0 * reach) * k + armSwing * (1.0 - k));
            Add("RightArm", x: armDown, z: -(130.0 - 20.0 * reach) * k + armSwing * (1.0 - k));
            Add("LeftForeArm", z: 35.0 * k + elbow * (1.0 - k));
            Add("RightForeArm", z: -(35.0 * k + (elbow + 4.0 * walk) * (1.0 - k)));
            Add("LeftUpLeg", x: (20.0 + 45.0 * Math.Max(0.0, reach)) * k);
            Add("RightUpLeg", x: (20.0 + 45.0 * Math.Max(0.0, -reach)) * k);
            Add("LeftLeg", x: -(25.0 + 60.0 * Math.Max(0.0, reach)) * k);
            Add("RightLeg", x: -(25.0 + 60.0 * Math.Max(0.0, -reach)) * k);
        }

        return q;
    }

    /// <summary>Angle (°) du bras gauche au repos sous l'horizontale, d'après le squelette du fichier (Y haut).</summary>
    internal static double RestArmDrop(SkinnedModel suit)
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
