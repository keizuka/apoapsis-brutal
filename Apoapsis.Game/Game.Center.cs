using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Centre spatial à pied (projet space_center) : visite depuis le hall d'entrée, halls qui
/// ouvrent l'atelier, le hangar, le centre de mission ou la carte du réseau.
/// </summary>
public sealed partial class Game
{
    /// <summary>
    /// Tenue de ville de l'astronaute qui visite le centre : personnage Mixamo (Ch33, squelette
    /// mixamorig comme le scaphandre), pieds à l'origine du fichier, 1,8 m. Pièce d'apparence
    /// seulement (hors catalogue) : la marche reste celle de la pièce « astronaute ».
    /// </summary>
    public static readonly Part Civilian = new()
    {
        Id = "pieton", Name = "Visiteur", ModelFile = "pieton.glb", ModelOffset = new DVec3(0.0, -0.95, 0.0),
    };

    /// <summary>Distance (m) à laquelle un hall s'ouvre devant l'astronaute.</summary>
    public const double EntryRange = 4.0;

    /// <summary>Centre spatial du site choisi (ou du premier site qui en a un), null sinon.</summary>
    public SpaceCenter? CenterOf(LaunchSite? site = null)
    {
        site ??= Site is { Center: not null } chosen ? chosen : LaunchSite.All.FirstOrDefault(s => s.Center is not null);
        return site is null ? null : ComplexFor(site)?.Center;
    }

    /// <summary>
    /// Visite du centre spatial : un astronaute posé à l'arrivée (ancre Spawn.Lobby) du centre
    /// du site, dans le hall d'entrée. False si le site n'a pas de centre.
    /// </summary>
    public bool VisitCenter(string spawn = "Spawn.Lobby")
    {
        var site = Site is { Center: not null } chosen ? chosen : LaunchSite.All.FirstOrDefault(s => s.Center is not null);
        if (site is null)
            return false;
        Site = site;
        if (CenterOf(site) is not { } center || !center.Anchors.TryGetValue(spawn, out var anchor))
            return false;
        if (!Launch("astronaute"))
            return false;
        Vessel.Avatar = Civilian; // au centre, en tenue de ville (sans scaphandre)
        PlaceOnFoot(center, anchor.Position, anchor.Forward);
        Log($"Centre spatial : {center.Name}, à pied depuis le hall d'entrée");
        return true;
    }

    /// <summary>
    /// Sortie à pied par les portes du centre de contrôle : le visiteur se retrouve dehors, devant
    /// l'entrée. Venu d'un vaisseau (fusée sur le pas de tir, en vol…), un visiteur est créé et le
    /// vaisseau reste dans la partie (on y revient en changeant de vaisseau). False sans centre.
    /// </summary>
    public bool WalkOutOfMissionControl()
    {
        var site = Site is { Center: not null } chosen ? chosen : LaunchSite.All.FirstOrDefault(s => s.Center is not null);
        if (site is null || CenterOf(site) is not { } center)
            return false;
        var door = center.Anchors.TryGetValue("Door.MCC", out var d) ? d : center.Anchors.GetValueOrDefault("Spawn.Lobby");
        if (!BecomeVisitor(site))
            return false;
        // Dehors : sur le parvis, 8 m devant la porte (son « avant » regarde vers l'intérieur), dos au bâtiment.
        var forward = door.Forward.LengthSquared() > 1e-9 ? door.Forward.Normalized() : new DVec3(0, 0, -1);
        PlaceOnFoot(center, door.Position - forward * 8.0, -forward);
        Log($"Sortie du centre de contrôle : à pied devant l'entrée ({center.Name})");
        return true;
    }

    /// <summary>
    /// Centre de mission : dans la salle vitrée du centre de contrôle du centre spatial, assis au
    /// poste <paramref name="role"/> (FLIGHT par défaut), ses consoles ouvertes ; H pour se lever
    /// et marcher. Venu d'un vaisseau, celui-ci reste dans la partie. False sans centre spatial.
    /// </summary>
    public bool EnterMissionControl(string role = "FLIGHT")
    {
        var site = Site is { Center: not null } chosen ? chosen : LaunchSite.All.FirstOrDefault(s => s.Center is not null);
        if (site is null || CenterOf(site) is not { } center)
            return false;
        var desks = MissionControlScene.Centre.Desks;
        if ((desks.FirstOrDefault(d => d.Role == role) ?? desks.FirstOrDefault()) is not { } desk || !BecomeVisitor(site))
            return false;
        // Debout derrière son fauteuil (repère de la salle : le pupitre regarde +Z), puis assis.
        PlaceOnFoot(center, MissionControlScene.ToCentre(desk.Center + new DVec3(0.0, 0.0, -1.1)),
            MissionControlScene.ToCentre(desk.Center) - MissionControlScene.ToCentre(desk.Center + new DVec3(0.0, 0.0, -1.0)));
        View = ViewMode.Flight;
        CentreSeat = MissionControlScene.Desks.FirstOrDefault(d => d.Role == desk.Role);
        Log($"Centre de mission : assis au poste {desk.Role} ({desk.Title}) — H pour se lever");
        return true;
    }

    /// <summary>
    /// Le joueur devient un visiteur à pied (tenue de ville) sur le site : déjà visiteur, rien ne
    /// change ; venu d'un vaisseau (fusée sur le pas de tir, en vol…), celui-ci reste dans la partie.
    /// </summary>
    private bool BecomeVisitor(LaunchSite site)
    {
        if (!(IsEva && Vessel.Avatar == Civilian && Vessel.RefBody.Id == site.BodyId))
        {
            var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "astronaute");
            if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } visitor
                || System.GetBody(site.BodyId) is not { } body)
                return false;
            Site = site;
            visitor.Name = "Visiteur";
            visitor.RefBody = body;
            visitor.Ground = GroundFor(body);
            visitor.Ut = System.Ut;
            visitor.CurrentStage = -1;
            visitor.Avatar = Civilian;
            var ship = Vessel;
            ship.Throttle = 0.0;
            ship.UserControl = DVec3.Zero;
            // Fusée lancée à l'instant, encore immobile sur son pas : posée d'office (laissée hors
            // physique sans cela, elle suivrait une trajectoire balistique et s'écraserait).
            if (!ship.Landed && !ship.Crashed && ship.Ground is { } ground && ground.Distance(ship.Position, ship.Ut) < 80.0
                && (ship.Velocity - Vessel.SurfaceVelocity(ship.RefBody, ship.Position)).Length() < 0.5)
                ship.RestoreGroundState(landed: true, crashed: false);
            Autopilot.Stop(ship);
            Others.Add(ship);
            Vessel = visitor;
            Maneuvers.Nodes.Clear();
            System.WarpIndex = 0;
        }
        Site = site;
        return true;
    }

    /// <summary>Pose l'astronaute actif debout en un point du centre, tourné vers forward.</summary>
    public void PlaceOnFoot(SpaceCenter center, DVec3 local, DVec3 forward)
    {
        var v = Vessel;
        StopWalking();
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        var feet = center.ToBody(local + new DVec3(0, 0.05, 0));
        var up = feet.Normalized();
        var fwd = center.DirectionToBody(new DVec3(forward.X, 0.0, forward.Z).LengthSquared() > 1e-9
            ? new DVec3(forward.X, 0.0, forward.Z).Normalized() : new DVec3(0, 0, -1));
        v.Position = frame.ToInertial(feet + up * (1.0 + 0.0));
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position);
        // astronaute : +Y = tête, +Z = devant (voir Walk)
        var right = fwd.Cross(up).Normalized();
        v.Attitude = DQuat.FromBasis(frame.ToInertial(-right), frame.ToInertial(up), frame.ToInertial(fwd));
        v.AngularVelocity = DVec3.Zero;
    }

    /// <summary>Hall du centre à portée de l'astronaute : ancre et scène, null sinon.</summary>
    public (string Anchor, string Scene)? NearbyEntry()
    {
        if (!IsEva || Site is not { Center: not null } || CenterOf(Site) is not { } center)
            return null;
        var frame = BodyFrame.At(Vessel.RefBody, System.Ut);
        var here = center.ToLocal(frame.ToBody(Vessel.Position));
        foreach (var (anchor, scene) in center.Entries)
        {
            if (scene == "centre")
                continue; // la salle vitrée a ses pupitres : on s'y assoit sur place (H devant un pupitre)
            if (!center.Anchors.TryGetValue(anchor, out var a))
                continue;
            var d = a.Position - here;
            if (Math.Sqrt(d.X * d.X + d.Z * d.Z) < EntryRange && Math.Abs(d.Y) < 3.0)
                return (anchor, scene);
        }
        return null;
    }

    /// <summary>Repères du centre à pied : ancre, nom affiché, nom court (boussole, plan), et s'il se voit de loin (bâtiment)
    /// ou seulement de près (escaliers, portes de service).</summary>
    public static readonly (string Anchor, string Name, string Short, bool Far)[] Landmarks =
    [
        ("Door.MCC", "Centre de contrôle", "Contrôle", true),
        ("Hall.ControlRoom", "Salle de contrôle (H)", "", false),
        ("Hall.VAB", "Atelier d'assemblage, VAB (H)", "VAB", true),
        ("Door.VAB.Rollout", "Grande porte du VAB", "", false),
        ("Hall.Hangar", "Hangar des avions (H)", "Hangar", true),
        ("Hall.Tracking", "Réseau d'antennes (H)", "Antennes", true),
        ("Pad", "Pas de tir 39", "Pas de tir", true),
        ("Runway.A", "Piste 09 / 27", "Piste", true),
        ("Lift.MCC.Core", "Escalier : salle de contrôle", "", false),
        ("Lift.VAB.StairTower", "Escalier : plateformes", "", false),
        ("Lift.Tracking.Core", "Escalier : salle des opérations", "", false),
        ("Hall.Hangar.Mezzanine", "Mezzanine : passerelle", "", false),
    ];

    /// <summary>Nom d'un modèle du centre, pour « Vous êtes : … ».</summary>
    public static string ZoneName(string model) => model switch
    {
        "mcc" => "centre de contrôle",
        "vab" => "atelier d'assemblage (VAB)",
        "hangar" => "hangar des avions",
        "antennes" => "réseau d'antennes",
        "pas_de_tir" => "pas de tir 39",
        "liens" => "couloirs et passerelles",
        _ => "",
    };

    /// <summary>
    /// Astronaute à pied dans le centre spatial du site : le centre, sa position et son cap
    /// (repère du centre : X est, Y haut, Z sud). Null ailleurs.
    /// </summary>
    public (SpaceCenter Center, DVec3 Local, DVec3 Forward)? CenterOnFoot()
    {
        if (!IsEva || Site is not { Center: not null } || CenterOf(Site) is not { } center)
            return null;
        var frame = BodyFrame.At(Vessel.RefBody, System.Ut);
        var body = frame.ToBody(Vessel.Position);
        var here = center.ToLocal(body);
        var (x0, z0, x1, z1) = center.Ground;
        if (here.X < x0 - 200 || here.X > x1 + 200 || here.Z < z0 - 200 || here.Z > z1 + 200 || here.Y > center.Top + 50)
            return null;
        var forward = center.ToLocal(body + frame.ToBody(Vessel.Attitude.Rotate(DVec3.UnitZ))) - here;
        return (center, here, forward);
    }

    /// <summary>Position absolue (inertielle, comme <see cref="VesselPosition"/>) d'un point du centre.</summary>
    public DVec3 CenterPoint(SpaceCenter center, DVec3 local) =>
        System.AbsolutePosition(Vessel.RefBody, System.Ut) + BodyFrame.At(Vessel.RefBody, System.Ut).ToInertial(center.ToBody(local));

    /// <summary>Zone où se trouve un point du centre (bâtiment dont il est dans les bornes), « extérieur » sinon.</summary>
    public static string ZoneOf(SpaceCenter center, DVec3 local)
    {
        foreach (var (name, min, max) in center.Footprints)
            if (name is not ("sol" or "abords" or "liens") && ZoneName(name).Length > 0
                && local.X > min.X && local.X < max.X && local.Z > min.Z && local.Z < max.Z && local.Y < max.Y)
                return ZoneName(name);
        return "extérieur";
    }

    /// <summary>Centre de mission meublé dans la salle vitrée du centre de contrôle (pupitres, écrans en direct).</summary>
    public MissionControlScene CentreRoom { get; } = new(MissionControlScene.Centre);

    /// <summary>Poste où l'astronaute s'est assis dans la salle du centre de contrôle (null : debout).</summary>
    public MissionDesk? CentreSeat { get; set; }

    /// <summary>Repère de la salle du centre de mission : centre spatial, rotation salle → inertiel, position absolue de son origine.</summary>
    private (SpaceCenter Centre, DQuat Turn, DVec3 Origin)? MissionRoomFrame(double ut)
    {
        if (Site is not { Center: not null } site || CenterOf(site) is not { } centre || Vessel.RefBody.Id != site.BodyId)
            return null;
        var frame = BodyFrame.At(Vessel.RefBody, ut);
        var origin = System.AbsolutePosition(Vessel.RefBody, ut) + frame.ToInertial(centre.ToBody(MissionControlScene.RoomOrigin));
        return (centre, (centre.Rotation(frame) * MissionControlScene.RoomTurn).Normalized(), origin);
    }

    /// <summary>Point absolu (inertiel) → repère de la salle du centre de mission.</summary>
    private DVec3 RoomPoint((SpaceCenter Centre, DQuat Turn, DVec3 Origin) room, DVec3 absolute) =>
        room.Turn.Conjugate().Rotate(absolute - room.Origin);

    /// <summary>Pupitres et écrans du centre de mission, quand la caméra est à moins de 400 m de la salle.</summary>
    private void AppendMissionRoom(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        if (MissionRoomFrame(ut) is not { } room)
            return;
        var camRoom = RoomPoint(room, camPos);
        if (camRoom.Length() > 400.0)
            return;
        // Porte vitrée : s'ouvre quand l'astronaute en est à moins de 3 m (0,6 s).
        var near = IsEva && (RoomPoint(room, VesselPosition()) - MissionControlScene.DoorCenter).Length() < 3.0;
        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = _doorClock == 0 ? 0.0 : Math.Min((now - _doorClock) / (double)global::System.Diagnostics.Stopwatch.Frequency, 0.1);
        _doorClock = now;
        CentreRoom.DoorOpen = Math.Clamp(CentreRoom.DoorOpen + (near ? 1.0 : -1.0) * dt / 0.6, 0.0, 1.0);
        CentreRoom.AppendTo(this, scene, camRoom, room.Turn);
    }

    private long _doorClock;

    /// <summary>Pupitre devant lequel se tient l'astronaute à pied dans la salle du centre de contrôle, ou null.</summary>
    public MissionDesk? CentreDeskInFront()
    {
        if (!IsEva || CentreSeat is not null || MissionRoomFrame(System.Ut) is not { } room)
            return null;
        var feet = VesselPosition() - Vessel.Position.Normalized() * 0.95;
        var eye = RoomPoint(room, feet) + new DVec3(0.0, 1.65, 0.0);
        if (eye.Length() > 40.0)
            return null;
        var forward = room.Turn.Conjugate().Rotate(Vessel.Attitude.Rotate(DVec3.UnitZ));
        return CentreRoom.DeskFacing(eye, forward);
    }

    /// <summary>Œil de l'astronaute assis au poste (absolu, inertiel), regard vers ses écrans, et la verticale.</summary>
    public (DVec3 Eye, DVec3 Forward, DVec3 Up)? CentreSeatView()
    {
        if (CentreSeat is not { } seat || MissionRoomFrame(System.Ut) is not { } room
            || MissionControlScene.Centre.Desks.FirstOrDefault(d => d.Role == seat.Role) is not { } desk)
            return null;
        var eye = desk.Center + new DVec3(0.0, 1.22, -0.95);
        var look = (desk.Center + new DVec3(0.0, 1.05, 0.1) - eye).Normalized();
        return (room.Origin + room.Turn.Rotate(eye), room.Turn.Rotate(look), room.Turn.Rotate(DVec3.UnitY));
    }

    /// <summary>S'assoit au pupitre visé (H) : les consoles de ce poste s'ouvrent ; false sans pupitre devant soi.</summary>
    public bool SitAtCentreDesk()
    {
        if (CentreDeskInFront() is not { } desk)
            return false;
        // Le poste de la salle d'origine du même rôle : c'est lui que les consoles connaissent.
        CentreSeat = MissionControlScene.Desks.First(d => d.Role == desk.Role);
        Log($"Assis au poste {desk.Role} ({desk.Title})");
        return true;
    }

    public void StandUpFromCentreDesk()
    {
        if (CentreSeat is null)
            return;
        CentreSeat = null;
        Log("Debout dans la salle de contrôle");
    }

    /// <summary>
    /// Présence dans la salle du centre de mission (0 … 1) : 1 dedans ou assis, puis décroît
    /// sur 10 m hors de la salle (couloir, escalier) ; pour l'ambiance sonore.
    /// </summary>
    public double ControlRoomPresence()
    {
        if (CentreSeat is not null)
            return 1.0;
        if (!IsEva || MissionRoomFrame(System.Ut) is not { } room)
            return 0.0;
        var p = RoomPoint(room, VesselPosition());
        var dx = Math.Max(Math.Abs(p.X) - 22.0, 0.0);
        var dy = Math.Max(Math.Max(-1.0 - p.Y, p.Y - 8.0), 0.0);
        var dz = Math.Max(Math.Max(-7.1 - p.Z, p.Z - 14.9), 0.0);
        return Math.Clamp(1.0 - Math.Sqrt(dx * dx + dy * dy + dz * dz) / 10.0, 0.0, 1.0);
    }

    /// <summary>
    /// Ascenseur du noyau du centre de contrôle : paliers (repère du centre, cap) devant la porte
    /// sud du noyau à chaque niveau de bureaux, et dans la salle de contrôle, juste après sa porte.
    /// </summary>
    public static readonly (string Name, DVec3 Local, DVec3 Forward)[] LiftStops =
    [
        ("Rez-de-chaussée", new DVec3(0.0, 0.2, -1.0), new DVec3(0.0, 0.0, 1.0)),
        ("Niveau 1", new DVec3(0.0, 4.7, -1.0), new DVec3(0.0, 0.0, 1.0)),
        ("Niveau 2", new DVec3(0.0, 9.2, -1.0), new DVec3(0.0, 0.0, 1.0)),
        ("Salle de contrôle", new DVec3(-2.6, 13.9, -9.6), new DVec3(0.0, 0.0, -1.0)),
    ];

    /// <summary>Palier d'ascenseur où se tient l'astronaute (moins de 2,5 m), ou −1.</summary>
    public int NearbyLift()
    {
        if (!IsEva || CentreSeat is not null || CenterOnFoot() is not { } onFoot || !onFoot.Center.Anchors.ContainsKey("Lift.MCC.Core"))
            return -1;
        for (var i = 0; i < LiftStops.Length; i++)
        {
            var d = LiftStops[i].Local - onFoot.Local;
            if (Math.Sqrt(d.X * d.X + d.Z * d.Z) < 2.5 && Math.Abs(d.Y + 0.9) < 1.5)
                return i;
        }
        return -1;
    }

    /// <summary>Prend l'ascenseur jusqu'au palier <paramref name="stop"/> ; false hors d'un palier.</summary>
    public bool TakeLift(int stop)
    {
        if (NearbyLift() < 0 || stop < 0 || stop >= LiftStops.Length || CenterOnFoot() is not { } onFoot)
            return false;
        var (name, local, forward) = LiftStops[stop];
        PlaceOnFoot(onFoot.Center, local, forward);
        Log($"Ascenseur : {name}");
        return true;
    }
}
