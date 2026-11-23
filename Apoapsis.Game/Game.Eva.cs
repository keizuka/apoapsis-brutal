using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Sortie extravéhiculaire : un astronaute (vaisseau d'une seule pièce, jetpack RCS)
/// sort à côté du poste habité ; il marche au sol (ZQSD en AZERTY, voir <see cref="WalkTurn"/>)
/// et remonte à
/// bord d'un vaisseau habité à portée.
/// </summary>
public sealed partial class Game
{
    public const double BoardRange = 3.0;
    public const double WalkSpeed = 1.4;

    public const double WalkTurnRate = 1.8;

    /// <summary>Course (Maj maintenue à pied) : en tenue de ville, et en scaphandre (pas bondissant).</summary>
    public const double RunSpeed = 4.2, SuitRunSpeed = 2.4;

    /// <summary>L'astronaute court (Maj maintenue à pied), mis à jour par les commandes.</summary>
    public bool Running { get; set; }

    /// <summary>
    /// Souffle (0 … 1) : la course le vide en 25 s (15 s en scaphandre), la marche et l'arrêt le
    /// rendent en 10 s ; à bout de souffle on marche jusqu'à 50 %.
    /// </summary>
    public double Stamina { get; private set; } = 1.0;
    private bool _winded;

    /// <summary>À bout de souffle : on ne peut plus courir avant d'avoir repris haleine.</summary>
    public bool Winded => _winded;

    /// <summary>On court vraiment : Maj, du souffle, et on avance.</summary>
    public bool Sprinting => Running && !_winded && Vessel.Translate.LengthSquared() > 0.01;

    /// <summary>Vitesse de marche du moment (m/s) : marche, ou course selon la tenue.</summary>
    /// <summary>Coefficient d'adhérence des semelles sur le sol (régolithe, béton).</summary>
    public const double SoleGrip = 0.7;

    /// <summary>Place de l'astronaute immobile (repère du corps).</summary>
    private DVec3 _rest;
    private string _restOf = "";

    private DVec3 _walkVelocity;
    private string _walkVelocityOf = "";

    /// <summary>Oublie l'élan de la marche (astronaute posé ailleurs) : il repart de l'arrêt.</summary>
    public void StopWalking() => (_walkVelocity, _walkVelocityOf) = (DVec3.Zero, "");

    /// <summary>Le dernier appui a relancé un bond (course en faible pesanteur).</summary>
    public bool Bounding { get; private set; }

    public double FootSpeed => !Sprinting ? WalkSpeed : Vessel.Avatar == Civilian ? RunSpeed : SuitRunSpeed;

    /// <summary>Souffle et oxygène : en scaphandre, courir consomme l'oxygène deux fois plus vite.</summary>
    private void UpdateStamina(double dt)
    {
        if (!IsEva)
        {
            (Stamina, _winded) = (1.0, false);
            return;
        }
        var suited = Vessel.Avatar != Civilian;
        if (Sprinting && OnFoot)
        {
            Stamina = Math.Max(0.0, Stamina - dt / (suited ? 15.0 : 25.0));
            if (suited && Vessel.Parts[0].Module<SuitModule>() is { } suit)
                suit.Oxygen = Math.Max(0.0, suit.Oxygen - dt); // en plus de la consommation normale
            if (Stamina <= 0.0)
            {
                _winded = true;
                Log("À bout de souffle : on marche un moment.");
            }
        }
        else
            Stamina = Math.Min(1.0, Stamina + dt / 10.0);
        if (_winded && Stamina >= 0.5)
            _winded = false;
    }

    public bool IsEva => Vessel.Parts is [{ Id: "astronaute" }];

    /// <summary>
    /// Astronaute à pied (posé, ou en l'air à moins de 3 m : saut, marche) : les touches de vol
    /// deviennent celles de la marche (Z/S avancer, Q/D tourner, A/E pas de côté, Espace sauter).
    /// </summary>
    public bool OnFoot => IsEva && (EvaGrounded || RadarAltitude < 3.0);

    /// <summary>L'astronaute glisse dans une pente trop raide (en courant).</summary>
    public bool Sliding { get; private set; }

    /// <summary>Rotation de l'astronaute à pied (+1 = à gauche), mise à jour par les commandes.</summary>
    public double WalkTurn { get; set; }

    /// <summary>Sort un astronaute du vaisseau actif (poste habité), qui reste là.</summary>
    public bool StartEva()
    {
        if (IsEva || IsPassenger || Vessel.Parts.FirstOrDefault(p => p.Crew > 0) is not { } cabin)
            return false;
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "astronaute");
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } eva)
            return false;

        SaveBeforeRisk("la sortie à pied");
        var ship = Vessel;
        var cabinPos = ship.Position + ship.Attitude.Rotate(cabin.Position - ship.CenterOfMassLocal);
        var side = ship.Attitude.Rotate(DVec3.UnitX);
        eva.Name = "Astronaute";
        eva.RefBody = ship.RefBody;
        eva.Ground = ship.Ground;
        eva.Ut = ship.Ut;
        eva.CurrentStage = -1;
        eva.Velocity = ship.Velocity;
        eva.Position = cabinPos + side * (cabin.Radius + 1.0);
        // Orbiteur en vol : sortie par le sas, à l'avant de la soute, avec le MMU (148 kg, 11,8 kg d'azote, 24 jets).
        if (!ship.Landed && ship.Parts.FirstOrDefault(p => p.Id == "navette_soute") is { } bay)
        {
            eva.Position = ship.Position + ship.Attitude.Rotate(bay.Position + new DVec3(0.0, bay.Height * 0.5 - 2.5, bay.Radius + 0.8) - ship.CenterOfMassLocal);
            eva.Mmu = true;
            if (eva.Parts[0].Module<RcsModule>() is { } jets)
            {
                jets.Thrust += 30.0;
                jets.Capacity += 11.8;
                jets.Amount += 11.8;
            }
            eva.NoContactWith.Add(ship);
            ship.NoContactWith.Add(eva);
        }
        if (ship.Landed && GroundFor(ship.RefBody) is { } ground)
        {
            // Au sol : debout à côté du vaisseau, les pieds sur le terrain.
            var up = eva.Position.Normalized();
            eva.Position -= up * (ground.HeightAbove(eva.Position, System.Ut) - 1.0);
            eva.Attitude = DQuat.FromTo(DVec3.UnitY, up);
        }
        else
            eva.Attitude = ship.Attitude;

        cabin.Crew--;
        ship.Throttle = 0.0;
        ship.UserControl = DVec3.Zero;
        Others.Add(ship);
        Vessel = eva;
        Target = ship;
        Maneuvers.Nodes.Clear();
        Autopilot.Stop(ship);
        eva.RcsOn = true;
        eva.SetSas(SasMode.Stability);
        // LM posé : on sort par l'écoutille, sur le porche, en haut de l'échelle (reculer pour descendre).
        if (ship.Landed && LaddersOf(ship).FirstOrDefault(l => l.Built) is { } ladder)
        {
            HoldLadderTop(ladder);
            ClimbLadder(0.0);
            Log($"Sortie par l'écoutille de {ship.Name} : reculer pour descendre l'échelle");
            return true;
        }
        Log(eva.Mmu ? $"Sortie par le sas de {ship.Name}, sur le MMU" : $"Sortie extravéhiculaire depuis {ship.Name}");
        return true;
    }

    /// <summary>Vaisseau habité dont une pièce est à portée de l'astronaute.</summary>
    public Vessel? BoardableShip()
    {
        if (!IsEva)
            return null;
        var p = Vessel.Position;
        return Others.Where(o => o.RefBody == Vessel.RefBody && o.Parts.Any(s => s.Crew < s.CrewCapacity && s.Id != "astronaute"))
            .FirstOrDefault(o => o.Parts.Any(part =>
            (o.Position + o.Attitude.Rotate(part.Position - o.CenterOfMassLocal) - p).Length() < Reach(part) + BoardRange));
    }

    /// <summary>Demi-taille d'une pièce pour la portée de montée à bord (boîtes : locomotive, voiture, cabine de rover).</summary>
    private static double Reach(Part part) => part.Shape is "box" or "wing"
        ? Math.Max(Math.Max(part.SizeX, part.SizeY), part.SizeZ) * 0.5
        : Math.Max(part.Radius, part.Height * 0.5);

    /// <summary>L'astronaute remonte à bord du vaisseau habité à portée.</summary>
    public bool Board()
    {
        if (BoardableShip() is not { } ship)
            return false;
        var seat = ship.Parts.First(s => s.Crew < s.CrewCapacity && s.Id != "astronaute");
        seat.Crew++;
        ship.Samples.AddRange(Vessel.Samples);
        if (Vessel.Samples.Count > 0)
            Log($"{Vessel.Samples.Count} échantillon(s) rangé(s) à bord");
        Others.Remove(ship);
        Vessel = ship;
        ship.Ground = GroundFor(ship.RefBody);
        Target = null;
        Log($"De retour à bord de {ship.Name}");
        return true;
    }

    /// <summary>Cap de l'astronaute à pied (repère du corps), et l'astronaute qu'il concerne.</summary>
    private DVec3? _footHeading;
    private string _footHeadingOf = "";

    /// <summary>
    /// Marche au sol (avant la physique) : Translate = direction (x droite, y devant), z &gt; 0,5
    /// = saut ; <see cref="WalkTurn"/> fait pivoter autour de la verticale.
    /// </summary>
    private void Walk(double dt)
    {
        var v = Vessel;
        if (IsEva && ClimbLadder(dt))
            return;
        if (!IsEva || !(v.Landed || v.GroundedWheels > 0 || v.ContactCount > 0 || RadarAltitude < 0.3))
            return;
        // À pied, les jets du sac dorsal ne servent pas (ils s'allumaient contre le sol pour tenir l'attitude).
        v.RcsOn = false;
        // APOAPSIS_MARCHE=1 : avance tout seul (captures de la foulée) ; =2 : en courant.
        if (Environment.GetEnvironmentVariable("APOAPSIS_MARCHE") is "1" or "2")
        {
            v.Translate = new DVec3(0, 1, 0);
            Running = Environment.GetEnvironmentVariable("APOAPSIS_MARCHE") == "2";
        }
        var up = v.Position.Normalized();
        var ground = Vessel.SurfaceVelocity(v.RefBody, v.Position);
        // Cap tenu : les contacts (marches, rambardes) faisaient pivoter le corps, et l'astronaute
        // déviait en marchant tout droit. Le cap, gardé dans le repère du corps (il tourne avec le
        // sol), ne change qu'avec les touches de rotation.
        var bodyFrame = BodyFrame.At(v.RefBody, v.Ut);
        if (_footHeading is { } held && _footHeadingOf == v.Id)
        {
            var face = bodyFrame.ToInertial(held);
            face -= up * face.Dot(up);
            var now = v.Attitude.Rotate(DVec3.UnitZ);
            now -= up * now.Dot(up);
            // Petite dérive (contacts) : corrigée ; grand écart : réorientation voulue (pose, scène).
            if (face.LengthSquared() > 1e-9 && now.LengthSquared() > 1e-9 && face.Normalized().Dot(now.Normalized()) > Math.Cos(0.2))
            {
                face = face.Normalized();
                v.Attitude = DQuat.FromBasis(up.Cross(face), up, face).Normalized();
            }
        }
        if (Math.Abs(WalkTurn) > 1e-6)
            v.Attitude = DQuat.FromAxisAngle(up, Math.Clamp(WalkTurn, -1.0, 1.0) * WalkTurnRate * dt) * v.Attitude;
        var heading = v.Attitude.Rotate(DVec3.UnitZ);
        (_footHeading, _footHeadingOf) = (bodyFrame.ToBody(heading - up * heading.Dot(up)), v.Id);
        var forward = v.Attitude.Rotate(DVec3.UnitZ);
        // +Y tête, +Z devant : +X est la gauche
        var right = -v.Attitude.Rotate(DVec3.UnitX);
        forward = (forward - up * forward.Dot(up)).Normalized();
        right = (right - up * right.Dot(up)).Normalized();
        var wish = forward * v.Translate.Y + right * v.Translate.X;
        if (wish.LengthSquared() > 1.0)
            wish = wish.Normalized();
        // Murs (centre spatial, gros rochers) : une sonde 35 cm devant, au genou et à la poitrine ;
        // si elle touche un obstacle, on glisse le long au lieu d'y entrer (la marche impose sa
        // vitesse, le ressort de contact ne suffirait pas contre un mur de 30 cm).
        if (wish.LengthSquared() > 1e-6 && v.Ground is { } g)
        {
            var feet = v.Position - up * 0.95;
            for (var pass = 0; pass < 2 && wish.LengthSquared() > 1e-6; pass++)
            {
                var dir = wish.Normalized();
                foreach (var h in new[] { 0.6, 1.4 })
                {
                    var probe = feet + up * h + dir * 0.35;
                    if (g.Distance(probe, v.Ut) > 0.02)
                        continue;
                    const double e = 0.08;
                    var tx = dir.Cross(up).Normalized();
                    var n = tx * (g.Distance(probe + tx * e, v.Ut) - g.Distance(probe - tx * e, v.Ut))
                            + dir * (g.Distance(probe + dir * e, v.Ut) - g.Distance(probe - dir * e, v.Ut));
                    n = n.LengthSquared() > 1e-12 ? n.Normalized() : -dir;
                    if (wish.Dot(n) < 0.0)
                        wish -= n * wish.Dot(n);
                    break;
                }
            }
        }
        // Pente raide (plus de 30°) en courant : on glisse vers le bas, le pas ne tient plus.
        Sliding = false;
        if (Sprinting && v.Ground is { } slope)
        {
            const double e = 0.5;
            var feet0 = v.Position - up * 0.95;
            var t1 = up.AnyPerpendicular().Normalized();
            var t2 = up.Cross(t1);
            var grad = t1 * (slope.Distance(feet0 + t1 * e, v.Ut) - slope.Distance(feet0 - t1 * e, v.Ut)) / (2 * e)
                       + t2 * (slope.Distance(feet0 + t2 * e, v.Ut) - slope.Distance(feet0 - t2 * e, v.Ut)) / (2 * e);
            // Pente : la distance au sol grandit vers l'aval ; tan(30°) ≈ 0,58.
            if (grad.Length() > 0.58)
            {
                Sliding = true;
                wish = wish * 0.4 + grad.Normalized() * 0.8;
            }
        }

        // Marches et rampes : les pieds sous la surface qui les porte (moins de 50 cm) montent
        // dessus d'un coup ; le ressort de contact serait trop lent à la vitesse de marche.
        // Debout, les pieds sont recalés sur le sol à chaque image dès qu'ils s'y enfoncent (même de
        // quelques millimètres) : sinon l'astronaute s'enfonçait puis remontait d'un coup d'un
        // centimètre, et la caméra qui le suit faisait sautiller toute l'image.
        var standing = false;
        if (v.Ground is { } floor)
        {
            var under = floor.Distance(v.Position - up * 0.95, v.Ut);
            if (under is < 0.0 and > -0.5)
                v.Position += up * -under;
            standing = under is <= 0.0 and > -0.5;
        }
        var relative = v.Velocity - ground;
        var vertical = relative.Dot(up);
        // Vitesse au sol : celle que les pieds imposaient à l'image d'avant (le ressort et le frottement
        // des contacts la rognent à chaque pas de physique ; on repart de la commande, pas de la mesure).
        var measured = relative - up * vertical;
        // Sans élan gardé (arrivée, changement d'astronaute, téléportation) : on part de l'arrêt, pas de la
        // vitesse mesurée (les contacts du dépôt sur le sol la faussent ; on glissait d'un gradin).
        var horizontal = _walkVelocityOf == v.Id ? _walkVelocity - up * _walkVelocity.Dot(up) : DVec3.Zero;
        if (measured.Length() < horizontal.Length() - 0.5)
            horizontal = measured; // arrêté par un mur ou un obstacle : on repart de là
        if (v.Translate.Z > 0.5 && vertical < 0.5)
            vertical = 2.0; // saut (1,2 m sur la Lune)
        // Adhérence : le pied ne pousse ni ne freine plus fort que μ·g. Sur Terre, on part et on
        // s'arrête presque d'un coup ; sur la Lune (1,6 m/s²), il faut deux secondes pour s'arrêter
        // et l'on glisse de quelques mètres.
        var gravity = v.RefBody.SurfaceGravity();
        var grip = Math.Clamp(SoleGrip * gravity, 0.8, 8.0) * dt;
        var target = wish * FootSpeed;
        var change = target - horizontal;
        if (change.Length() > grip)
            change = change.Normalized() * grip;
        horizontal += change;
        (_walkVelocity, _walkVelocityOf) = (horizontal, v.Id);
        // Course en faible pesanteur (moins de 0,4 g) : on avance par bonds, chaque appui relance
        // un petit saut (temps de vol 0,35 s × √(g Terre / g), 0,9 s sur la Lune).
        Bounding = false;
        if (Sprinting && standing && gravity < 0.4 * 9.81 && horizontal.Length() > 1.0 && vertical < 0.3)
        {
            var airtime = Math.Min(0.35 * Math.Sqrt(9.81 / gravity), 1.0);
            vertical = gravity * airtime * 0.5;
            Bounding = true;
        }
        if (wish.LengthSquared() > 1e-6 || v.Translate.Z > 0.5 || horizontal.Length() > 0.05)
            v.Velocity = ground + horizontal + up * Math.Max(vertical, 0.0);
        else if (standing && vertical < 0.5)
        {
            // À l'arrêt, les pieds touchant le sol : immobile, ni glissade sur les gradins ni rebond
            // (2 mm sous la surface : le contact reste établi, l'astronaute reste « posé »).
            v.Position -= up * 0.002;
            // Tenu à sa place dans le repère du corps : la vitesse du sol calculée et celle du plancher
            // différaient de quelques cm/s, l'astronaute immobile dérivait et finissait par tomber d'un gradin.
            // (Seulement sans aucune commande : une marche arrêtée par un mur ou une contremarche doit pouvoir repartir.)
            if (v.Translate.LengthSquared() > 1e-6)
                _restOf = "";
            else if (_restOf == v.Id && (bodyFrame.ToInertial(_rest) - v.Position).Length() < 0.05)
                v.Position = bodyFrame.ToInertial(_rest).Normalized() * v.Position.Length(); // à plat seulement : la hauteur suit le sol
            else
                (_rest, _restOf) = (bodyFrame.ToBody(v.Position), v.Id);
            v.Velocity = ground;
            _walkVelocity = DVec3.Zero;
        }
        else
            _restOf = "";
        // Debout : le nez suit la verticale.
        v.Attitude = DQuat.FromTo(v.Attitude.Rotate(DVec3.UnitY), up) * v.Attitude;
        v.AngularVelocity = DVec3.Zero;
    }

    /// <summary>L'astronaute est posé (au sol ou presque).</summary>
    private bool EvaGrounded => IsEva && (Vessel.Landed || Vessel.ContactCount > 0 || RadarAltitude < 0.5);

    /// <summary>Plante un drapeau à côté de l'astronaute posé.</summary>
    public bool PlantFlag()
    {
        if (!EvaGrounded || GroundFor(Vessel.RefBody) is not { } ground)
            return false;
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "drapeau");
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } flag)
            return false;
        var a = Vessel;
        var up = a.Position.Normalized();
        var forward = a.Attitude.Rotate(DVec3.UnitZ);
        forward = (forward - up * forward.Dot(up)).Normalized();
        var foot = a.Position + forward * 1.2;
        foot -= up * ground.HeightAbove(foot, System.Ut);
        flag.Name = $"Drapeau ({a.RefBody.Name})";
        flag.RefBody = a.RefBody;
        flag.Ground = a.Ground;
        flag.Ut = a.Ut;
        flag.CurrentStage = -1;
        flag.Attitude = DQuat.FromTo(DVec3.UnitY, up);
        flag.Position = foot + flag.Attitude.Rotate(flag.CenterOfMassLocal - new DVec3(0.0, -1.1, 0.0)) - up * 0.3;
        flag.Velocity = Vessel.SurfaceVelocity(a.RefBody, flag.Position);
        flag.RestoreGroundState(true, false);
        Others.Add(flag);
        Missions.Flags.Add(a.RefBody.Id);
        Log($"Drapeau planté sur {a.RefBody.Name}");
        SuitAnimation.Gesture(Vessel, "flag", 3.0);
        return true;
    }

    /// <summary>Prélève un échantillon du sol (un par cellule de 1° de latitude/longitude).</summary>
    public bool CollectSample()
    {
        if (!EvaGrounded)
            return false;
        var v = Vessel;
        var d = BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position.Normalized());
        var lat = Math.Floor(Math.Asin(Math.Clamp(d.Y, -1.0, 1.0)) * 180.0 / Math.PI);
        var lon = Math.Floor(Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI);
        var id = FormattableString.Invariant($"{v.RefBody.Id}:{lat}:{lon}");
        if (v.Samples.Contains(id) || Missions.Samples.Contains(id))
        {
            Log("Échantillon déjà prélevé ici (cellule de 1°)");
            return false;
        }
        v.Samples.Add(id);
        Log($"Échantillon prélevé ({v.RefBody.Name}, {lat:0}°, {lon:0}°)");
        SuitAnimation.Gesture(Vessel, "sample", 2.5);
        return true;
    }

    /// <summary>Valeur d'un échantillon ramené sur Terre (crédits).</summary>
    public static double SampleValue(string sample) => sample.Split(':')[0] switch
    {
        "earth" => 2_000.0,
        "moon" => 150_000.0,
        "mars" => 600_000.0,
        _ => 300_000.0,
    };

    private readonly HashSet<string> _pressurized = [];

    /// <summary>L'astronaute actif est sous un dôme ou dans un couloir pressurisé.</summary>
    public bool InPressurized => IsEva && _pressurized.Contains(Vessel.Id);

    /// <summary>
    /// Point dans un volume pressurisé : sous un dôme (demi-sphère de la pièce « dome ») ou dans
    /// un couloir (à moins de 1,6 m de l'axe du tube, posé à 1,4 m du sol) ; repère inertiel du corps.
    /// </summary>
    public bool Pressurized(Vessel astronaut)
    {
        // Debout ou presque (pieds à moins de 30 cm du sol) : pas en plein saut, ni en vol.
        var feet = astronaut.Position - astronaut.Position.Normalized() * 0.95;
        if (!astronaut.Landed && astronaut.ContactCount == 0
            && !(astronaut.Ground is { } support && support.Distance(feet, astronaut.Ut) < 0.3))
            return false;
        var at = astronaut.Position;
        foreach (var o in Others.Append(Vessel))
        {
            if (o == astronaut || !o.Landed || o.RefBody != astronaut.RefBody || (o.Position - at).LengthSquared() > 200.0 * 200.0)
                continue;
            foreach (var p in o.Parts)
            {
                if (p.Module("dome") is null && p.Module("shelter") is null)
                    continue;
                var center = o.Position + o.Attitude.Rotate(p.Position - o.CenterOfMassLocal);
                var floor = center - at.Normalized() * (p.Height * 0.5);
                if ((at - floor).Length() < p.Radius * 0.97)
                    return true;
            }
        }
        foreach (var l in Links)
        {
            if (l.Kind != LinkKind.Corridor || VesselById(l.A) is not { } a || VesselById(l.B) is not { } b || a.RefBody != astronaut.RefBody)
                continue;
            DVec3 End(Vessel v, int i) => v.Position + v.Attitude.Rotate(v.Parts[Math.Clamp(i, 0, v.Parts.Count - 1)].Position - v.CenterOfMassLocal);
            var (pa, pb) = (End(a, l.PartA), End(b, l.PartB));
            var up = at.Normalized();
            // Axe du tube au ras du sol + 1,4 m ; le corps de l'astronaute (centre à ~1 m du sol) y est.
            var ab = pb - pa;
            var t = Math.Clamp((at - pa).Dot(ab) / Math.Max(ab.LengthSquared(), 1e-9), 0.0, 1.0);
            var axis = pa + ab * t;
            var off = at - axis;
            var horizontal = off - up * off.Dot(up);
            if (horizontal.Length() < 1.6 && (a.Position - at).Length() < ColonyNetwork.MaxLength + 20.0)
                return true;
        }
        return false;
    }

    /// <summary>Oxygène des scaphandres (temps simulé) ; à zéro, l'astronaute meurt.</summary>
    private void UpdateSuits(double dt)
    {
        foreach (var v in Others.Append(Vessel))
        {
            if (v.Parts is not [{ Id: "astronaute", Crew: > 0 } part] || part.Module<SuitModule>() is not { } suit)
                continue;
            // Sous un dôme ou dans un couloir pressurisé : casque ouvert, le scaphandre se recharge.
            var inside = Pressurized(v);
            if (inside != _pressurized.Contains(v.Id))
            {
                if (inside)
                    _pressurized.Add(v.Id);
                else
                    _pressurized.Remove(v.Id);
                if (v == Vessel)
                    Log(inside ? "Sous pression : casque ouvert, scaphandre en recharge." : "Sortie dans le vide : casque fermé.");
            }
            if (inside)
            {
                suit.Oxygen = Math.Min(suit.Oxygen + dt * 20.0, suit.Capacity);
                continue;
            }
            var before = suit.Oxygen;
            suit.Oxygen = Math.Max(suit.Oxygen - dt, 0.0);
            if (before > 1800.0 && suit.Oxygen <= 1800.0)
                Log("Oxygène du scaphandre : 30 minutes !");
            if (suit.Oxygen <= 0.0)
            {
                part.Crew = 0;
                Log("L'astronaute n'a plus d'oxygène...");
            }
        }
    }

    /// <summary>Distance (m) à une colonie pour s'y ravitailler en eau, oxygène et vivres.</summary>
    public const double ResupplyRange = 500.0;

    /// <summary>Support de vie de tous les vaisseaux habités ; ravitaillement au sol près d'une colonie.</summary>
    private void UpdateLifeSupport(double dt)
    {
        var colonies = Colonies.ToList();
        // Réseaux de tuyaux calculés une fois pour toute la flotte (pas une fois par vaisseau habité).
        var pipes = new Dictionary<string, List<Vessel>>();
        foreach (var g in ColonyNetwork.Groups(Fleet(), Links, LinkKind.Pipe))
            foreach (var x in g)
                pipes[x.Id] = g;
        IReadOnlyList<Vessel> Pipes(Vessel x) => pipes.TryGetValue(x.Id, out var g) ? g : [x];
        foreach (var v in Others.Append(Vessel).ToList())
        {
            var crew = LifeSupport.Crew(v);
            if (crew == 0 || IsPassenger && v == Vessel)
                continue;
            // Ravitaillement : par une colonie proche, sinon par ses propres stocks (réseau de tuyaux) quand il est posé.
            IReadOnlyList<Vessel>? source = null;
            if (v.Landed && colonies.FirstOrDefault(c => c != v && c.RefBody == v.RefBody
                    && (c.Position - v.Position).Length() < ResupplyRange) is { } colony)
                source = Pipes(colony);
            else if (v.Landed)
                source = Pipes(v);
            if (source is not null)
                foreach (var m in LifeSupport.Modules(v))
                {
                    m.Oxygen += ColonyEconomy.Take(source, Resources.Oxygen, Math.Max(m.OxygenCapacity - m.Oxygen, 0.0));
                    m.Water += ColonyEconomy.Take(source, Resources.Water, Math.Max(m.WaterCapacity - m.Water, 0.0));
                    m.Food += ColonyEconomy.Take(source, Resources.Food, Math.Max(m.FoodCapacity - m.Food, 0.0));
                }
            var before = v.NoOxygenTime + v.NoWaterTime + v.NoFoodTime;
            LifeSupport.Step(v, dt);
            if (LifeSupport.Crew(v) == 0)
                Log(v.Events.Count > 0 ? v.Events[^1] : $"L'équipage de {v.Name} est mort");
            else if (before == 0.0 && v.NoOxygenTime + v.NoWaterTime + v.NoFoodTime > 0.0)
                Log($"{v.Name} : réserves de vie épuisées !");
        }
    }

    /// <summary>Le vaisseau actif, posé, porte un LRV replié.</summary>
    public bool CanDeployRover => Vessel.Landed && Vessel.Parts.Any(p => p.Id == "lrv_replie");

    /// <summary>Déploie le LRV replié à côté du vaisseau posé (roues au sol, avant vers l'extérieur).</summary>
    public Vessel? DeployRover()
    {
        if (!CanDeployRover || GroundFor(Vessel.RefBody) is not { } ground)
            return null;
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "lrv");
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } rover)
            return null;
        var ship = Vessel;
        var stowed = ship.Parts.First(p => p.Id == "lrv_replie");
        var up = ship.Position.Normalized();
        var where = ship.Position + ship.Attitude.Rotate(stowed.Position - ship.CenterOfMassLocal);
        var outward = where - ship.Position;
        outward -= up * outward.Dot(up);
        outward = outward.LengthSquared() > 1e-6 ? outward.Normalized() : up.AnyPerpendicular().Normalized();
        var spot = where + outward * 3.0;
        spot -= up * ground.HeightAbove(spot, System.Ut);

        // Le pli quitte l'étage de descente.
        stowed.Parent?.Children.Remove(stowed);
        ship.Parts.Remove(stowed);
        ship.Rebuild();

        rover.Name = "LRV";
        rover.RefBody = ship.RefBody;
        rover.Ground = ship.Ground;
        rover.Ut = ship.Ut;
        rover.CurrentStage = -1;
        rover.Attitude = DQuat.FromBasis(outward.Cross(up), outward, up); // X droite, Y avant, Z haut
        rover.Position = spot + up * 0.9;
        rover.Velocity = Vessel.SurfaceVelocity(ship.RefBody, rover.Position);
        rover.GearDown = true;
        Others.Add(rover);
        Log("LRV déployé : un astronaute peut y monter (H), ou le piloter depuis la Terre");
        return rover;
    }
}
