using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Centre spatial d'un seul tenant (projet space_center) à Cap Canaveral : pas de tir et piste
/// du centre, astronaute à pied sur les planchers, arrêté par les murs, halls vers les scènes.
/// </summary>
[Collection("XDG_DATA_HOME")]
public class SpaceCenterTests(ITestOutputHelper output)
{
    private static bool Present => Apoapsis.Game.Models.ModelLibrary.PathOf($"{SpaceCenter.Folder}/centre_principal/center.json") is not null;

    private static Apoapsis.Game.Game AtCanaveral() => new() { Site = LaunchSite.Find("canaveral") };

    private static void Run(Apoapsis.Game.Game game, double seconds, Action? each = null)
    {
        for (var t = 0.0; t < seconds; t += 0.02)
        {
            each?.Invoke();
            game.Update(0.02);
        }
    }

    /// <summary>Position de l'astronaute dans le repère du centre.</summary>
    private static DVec3 Local(Apoapsis.Game.Game game, SpaceCenter c) =>
        c.ToLocal(BodyFrame.At(game.Vessel.RefBody, game.System.Ut).ToBody(game.Vessel.Position));

    [Fact]
    public void Center_Loads_And_Replaces_Pad_And_Runway()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        var c = game.CenterOf(LaunchSite.Find("canaveral"))!;
        Assert.NotNull(c);
        Assert.True(c.Anchors.Count >= 20);
        Assert.Contains(c.Entries, e => e.Scene == "atelier");
        var complex = game.ComplexFor(LaunchSite.Find("canaveral")!)!;
        // le pas de tir du centre est à la verticale du site, à la hauteur du socle (13 m)
        var (dir, level) = c.Vertical(c.Pad!.Value.Position);
        Assert.True((dir - LaunchSite.Find("canaveral")!.BodyDirection()).Length() < 1e-7);
        Assert.InRange(complex.PadLevel + TerrainField.DeckThickness - level, -0.01, 0.01);
        Assert.NotNull(complex.RunwayDirection);
        var near = game.NearestRunway(game.Vessel);
        output.WriteLine($"socle à {level:0.0} m, piste : {near?.Name}");
    }

    [Fact]
    public void Rocket_Stands_On_The_Center_Pad()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.Launch("gemini_titan"));
        var c = game.CenterOf()!;
        var start = Local(game, c);
        var parts = game.Vessel.Parts.Count;
        Run(game, 5.0);
        var end = Local(game, c);
        output.WriteLine($"lanceur : {start} → {end}");
        Assert.Equal(parts, game.Vessel.Parts.Count);
        Assert.False(game.Vessel.Crashed);
        Assert.InRange(end.Y - start.Y, -0.5, 0.5);
        Assert.InRange((end - c.Pad!.Value.Position with { Y = end.Y }).Length(), 0.0, 2.0);
    }

    [Fact]
    public void Astronaut_Walks_On_Floors_And_Is_Stopped_By_Walls()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        Assert.True(game.IsEva);
        var c = game.CenterOf()!;
        Run(game, 3.0);
        var lobby = Local(game, c);
        output.WriteLine($"hall : {lobby}");
        Assert.InRange(lobby.Y, 0.6, 1.6);                     // debout sur le plancher du hall (0,2 m)

        // dehors, face au mur sud du centre de contrôle (sans porte à x = −25) : il bute dessus
        game.PlaceOnFoot(c, new DVec3(-25.0, 0.0, 26.0), new DVec3(0, 0, -1));
        Run(game, 1.0);
        Run(game, 8.0, () => game.Vessel.Translate = new DVec3(0, 1, 0));
        var stop = Local(game, c);
        output.WriteLine($"devant le mur : {stop}");
        Assert.True(stop.Z > 22.0, $"traverse le mur : z = {stop.Z:0.00}");
        Assert.True(stop.Z < 25.0, $"n'a pas avancé : z = {stop.Z:0.00}");

        // à l'étage : posé sur le plancher du niveau 2, il y reste
        game.PlaceOnFoot(c, new DVec3(20.0, 9.2, 0.0), new DVec3(-1, 0, 0));
        Run(game, 3.0);
        var floor2 = Local(game, c);
        output.WriteLine($"niveau 2 : {floor2}");
        Assert.InRange(floor2.Y, 9.6, 10.6);
    }

    [Fact]
    public void Halls_Open_Their_Scenes()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        Assert.Null(game.NearbyEntry());
        foreach (var (anchor, scene) in c.Entries)
        {
            var a = c.Anchors[anchor];
            game.PlaceOnFoot(c, a.Position with { Y = a.Position.Y - 1.6 > 0 ? a.Position.Y - 1.6 : a.Position.Y }, a.Forward);
            Run(game, 0.5);
            // La salle de contrôle n'ouvre plus de scène : ses pupitres sont sur place.
            Assert.Equal(scene == "centre" ? null : scene, game.NearbyEntry()?.Scene);
        }
    }

    /// <summary>
    /// Centre de mission dans la salle vitrée du centre de contrôle : debout derrière le pupitre
    /// FLIGHT, face à la baie (nord), on s'y assoit ; le regard assis va vers le nord, les écrans.
    /// </summary>
    [Fact]
    public void Mission_Desks_Stand_In_The_Control_Room()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        var flight = MissionControlScene.Centre.Desks.First(d => d.Role == "FLIGHT");
        var behind = MissionControlScene.ToCentre(flight.Center + new DVec3(0.0, 0.0, -1.5));
        output.WriteLine($"pupitre FLIGHT : salle {flight.Center}, centre {MissionControlScene.ToCentre(flight.Center)}, debout en {behind}");
        game.PlaceOnFoot(c, behind, new DVec3(0.0, 0.0, -1.0)); // face au nord
        Run(game, 1.0);
        var desk = game.CentreDeskInFront();
        output.WriteLine($"pupitre visé : {desk?.Role}, astronaute en {Local(game, c)}");
        Assert.Equal("FLIGHT", desk?.Role);
        Assert.True(game.SitAtCentreDesk());
        var view = game.CentreSeatView()!.Value;
        var frame = BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
        var north = frame.ToInertial(c.DirectionToBody(new DVec3(0.0, 0.0, -1.0)));
        output.WriteLine($"regard assis · nord = {view.Forward.Dot(north):0.00}");
        Assert.True(view.Forward.Dot(north) > 0.7, "assis, on regarde les écrans (au nord)");
        game.StandUpFromCentreDesk();
        Assert.Null(game.CentreSeat);

        // Le pupitre est un obstacle : en marchant vers le nord, on s'arrête devant.
        Run(game, 3.0, () => game.Vessel.Translate = new DVec3(0, 1, 0));
        var stop = Local(game, c);
        output.WriteLine($"arrêté en {stop}");
        Assert.True(stop.Z > MissionControlScene.ToCentre(flight.Center).Z, "arrêté avant de traverser le pupitre");
    }

    [Fact]
    public void Plane_Starts_On_The_Center_Runway()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.Launch("faucon"));
        var c = game.CenterOf()!;
        Run(game, 3.0);
        var p = Local(game, c);
        output.WriteLine($"avion : {p}");
        var (a, b, w) = c.Runway!.Value;
        Assert.InRange(p.X, b.X, a.X);
        Assert.InRange(Math.Abs(p.Z - a.Z), 0.0, w / 2);
        Assert.InRange(p.Y, 0.0, 6.0);
        Assert.False(game.Vessel.Crashed);
    }

    /// <summary>Monter à pied : la rampe du pas de tir (6 m sur 72 m) et l'escalier droit du
    /// hangar (24 marches de 37,5 cm) jusqu'à la mezzanine.</summary>
    [Theory]
    [InlineData("rampe", 125.0, 0.0, -360.0, 70.0, 0.0, 5.5)]
    [InlineData("escalier", -95.2, 0.2, 30.5, 14.5, 4.0, 9.0)]
    public void Astronaut_Climbs(string what, double x, double y, double z, double seconds, double thenEast, double minHeight)
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        game.PlaceOnFoot(c, new DVec3(x, y, z), new DVec3(0, 0, -1));
        Run(game, 1.0);
        Run(game, seconds, () => game.Vessel.Translate = new DVec3(0, 1, 0));
        // en haut de l'escalier : à droite (est), sur la mezzanine
        if (thenEast > 0.0)
            Run(game, thenEast, () => game.Vessel.Translate = new DVec3(1, 0, 0));
        var p = Local(game, c);
        output.WriteLine($"{what} : arrivée {p}");
        Assert.True(p.Y - 0.95 >= minHeight, $"{what} : pieds à {p.Y - 0.95:0.00} m");
    }

    /// <summary>Marche au clavier : Q (WalkTurn +1) tourne à gauche, puis Z avance vers la gauche
    /// d'avant ; E (Translate.X +1) fait un pas à droite.</summary>
    [Fact]
    public void Astronaut_Turns_And_Strafes()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        game.PlaceOnFoot(c, new DVec3(125.0, 0.0, -360.0), new DVec3(0, 0, -1));   // face au nord
        Run(game, 1.0);
        Assert.True(game.OnFoot);
        var start = Local(game, c);
        Run(game, Math.PI / 2.0 / Apoapsis.Game.Game.WalkTurnRate, () => game.WalkTurn = 1.0);
        game.WalkTurn = 0.0;
        Run(game, 2.0, () => game.Vessel.Translate = new DVec3(0, 1, 0));
        var west = Local(game, c) - start;
        output.WriteLine($"après un quart de tour à gauche : {west}");
        Assert.True(west.X < -2.0 && Math.Abs(west.Z) < 0.8, $"devait aller à l'ouest : {west}");
        start = Local(game, c);
        Run(game, 2.0, () => game.Vessel.Translate = new DVec3(1, 0, 0));
        var north = Local(game, c) - start;
        output.WriteLine($"pas à droite (face à l'ouest) : {north}");
        Assert.True(north.Z < -2.0 && Math.Abs(north.X) < 0.8, $"devait aller au nord : {north}");
    }

    /// <summary>Ascenseur du noyau : du rez-de-chaussée à la salle de contrôle, puis retour.</summary>
    [Fact]
    public void Lift_Goes_Up_To_The_Control_Room()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        var ground = Apoapsis.Game.Game.LiftStops[0];
        game.PlaceOnFoot(c, ground.Local, ground.Forward);
        Run(game, 1.0);
        Assert.Equal(0, game.NearbyLift());
        Assert.True(game.TakeLift(3));
        Run(game, 1.5);
        var top = Local(game, c);
        output.WriteLine($"en haut : {top} ({Apoapsis.Game.Game.ZoneOf(c, top)}), présence salle {game.ControlRoomPresence():0.00}");
        Assert.InRange(top.Y, 14.0, 15.5);
        Assert.Equal(3, game.NearbyLift());
        Assert.True(game.ControlRoomPresence() > 0.9, "dans la salle de contrôle");
        Assert.True(game.TakeLift(0));
        Run(game, 1.5);
        Assert.InRange(Local(game, c).Y, 0.0, 1.5);
    }

    /// <summary>
    /// Debout, l'astronaute ne tremble pas : il s'enfonçait de quelques millimètres puis remontait
    /// d'un centimètre d'un coup (la caméra qui le suit faisait sautiller l'image) et glissait sur
    /// les gradins ; en marchant, sa hauteur reste lisse.
    /// </summary>
    [Fact]
    public void Astronaut_Stands_Still_Without_Jitter()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        foreach (var (name, p, walk) in new[] { ("gradin", new DVec3(-1.3, 14.8, -12.6), false), ("dehors", new DVec3(0.0, 0.2, 60.0), false), ("marche", new DVec3(0.0, 0.2, 60.0), true) })
        {
            game.PlaceOnFoot(c, p, new DVec3(0, 0, -1));
            Run(game, 2.0);
            var prev = Local(game, c);
            var (maxStep, maxRise) = (0.0, 0.0);
            for (var i = 0; i < 60; i++)
            {
                game.Vessel.Translate = walk ? new DVec3(0, 1, 0) : DVec3.Zero;
                game.Update(1.0 / 60.0);
                var now = Local(game, c);
                (maxStep, maxRise) = (Math.Max(maxStep, (now - prev).Length()), Math.Max(maxRise, Math.Abs(now.Y - prev.Y)));
                prev = now;
            }
            output.WriteLine($"{name} : pas max {maxStep * 1000.0:0.0} mm, saut vertical max {maxRise * 1000.0:0.0} mm");
            Assert.True(maxRise < 0.003, "la hauteur ne sautille pas");
            if (!walk)
                Assert.True(maxStep < 0.001, "immobile à l'arrêt");
        }
    }

    /// <summary>Course (Maj) : plus vite qu'en marchant, jusqu'à bout de souffle ; on récupère en marchant.</summary>
    [Fact]
    public void Running_Is_Faster_Until_Out_Of_Breath()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        game.PlaceOnFoot(c, new DVec3(125.0, 0.0, -360.0), new DVec3(0, 0, -1));
        Run(game, 1.0);
        var start = Local(game, c);
        Run(game, 3.0, () => { game.Vessel.Translate = new DVec3(0, 1, 0); game.Running = true; });
        var run = (Local(game, c) - start).Length() / 3.0;
        output.WriteLine($"course : {run:0.0} m/s, souffle {game.Stamina:0.00}");
        Assert.InRange(run, 3.3, 4.6);
        var walkedWinded = false;
        Run(game, 25.0, () =>
        {
            game.Vessel.Translate = new DVec3(0, 1, 0);
            game.Running = true;
            walkedWinded |= game.Winded && game.FootSpeed == Apoapsis.Game.Game.WalkSpeed;
        });
        output.WriteLine($"après 28 s : souffle {game.Stamina:0.00}, essoufflé {game.Winded}, vitesse {game.FootSpeed:0.0} m/s");
        Assert.True(walkedWinded, "à bout de souffle, on marche");
        Run(game, 6.0, () => { game.Vessel.Translate = DVec3.Zero; game.Running = false; });
        Assert.True(game.Stamina > 0.5, "on reprend son souffle à l'arrêt");
    }

    /// <summary>Arrivées à pied : debout et intact, les pieds au niveau de l'ancre.</summary>
    [Theory]
    [InlineData("Spawn.Lobby")]
    [InlineData("Spawn.Pad")]
    [InlineData("Spawn.Dishes")]
    public void Spawns_Stand(string spawn)
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter(spawn));
        var c = game.CenterOf()!;
        Run(game, 3.0);
        var p = Local(game, c);
        output.WriteLine($"{spawn} : {p}, ancre {c.Anchors[spawn].Position}");
        Assert.False(game.Vessel.Crashed);
        Assert.InRange(p.Y - 0.95 - c.Anchors[spawn].Position.Y, -0.5, 0.5);
    }

    /// <summary>Tous les sites terrestres ont leur centre : pas de tir à la verticale du site,
    /// lanceur posé, avion au seuil de la piste, et le sol du centre hors de la mer.</summary>
    [Theory]
    [InlineData("kourou")]
    [InlineData("canaveral")]
    [InlineData("baikonour")]
    [InlineData("vandenberg")]
    [InlineData("starbase")]
    [InlineData("wenchang")]
    [InlineData("tanegashima")]
    [InlineData("sriharikota")]
    public void Every_Earth_Site_Has_Its_Center(string siteId)
    {
        if (!Present)
            return;
        var site = LaunchSite.Find(siteId)!;
        var game = new Apoapsis.Game.Game { Site = site };
        var c = game.CenterOf(site)!;
        Assert.NotNull(c);
        var (dir, _) = c.Vertical(c.Pad!.Value.Position);
        Assert.True((dir - site.BodyDirection()).Length() < 1e-7);

        // mer sous le sol du centre (sur la grille de choix de l'orientation)
        var field = game.GroundFor(game.System.GetBody("earth")!)!.Field;
        var (x0, z0, x1, z1) = c.Ground;
        var wet = 0;
        for (var i = 0; i <= 12; i++)
            for (var j = 0; j <= 4; j++)
                if (field.RawHeight(c.ToBody(new DVec3(x0 + (x1 - x0) * i / 12.0, 0, z0 + (z1 - z0) * j / 4.0)).Normalized()) <= 0.0)
                    wet++;
        output.WriteLine($"{siteId} : orientation {c.Yaw:0}°, {wet}/65 points en mer, sol à {c.Vertical(new DVec3(0, 0, 0)).Level:0.0} m");
        Assert.True(c.Vertical(new DVec3(0, 0, 0)).Level >= SpaceCenter.MinLevel - 0.5, "centre sous le niveau minimal");

        Assert.True(game.Launch("gemini_titan"));
        var start = Local(game, c);
        Run(game, 3.0);
        var end = Local(game, c);
        Assert.False(game.Vessel.Crashed);
        Assert.InRange(end.Y - start.Y, -0.5, 0.5);

        Assert.True(game.Launch("faucon"));
        Run(game, 2.0);
        var p = Local(game, c);
        var (a, b, w) = c.Runway!.Value;
        Assert.InRange(p.X, b.X, a.X);
        Assert.InRange(Math.Abs(p.Z - a.Z), 0.0, w / 2);
        Assert.False(game.Vessel.Crashed);
    }

    /// <summary>Vitrages ôtés seulement dedans : la boîte des liaisons et celle des antennes couvrent
    /// des allées et le champ de paraboles, où couloirs et façades doivent garder leurs vitres.</summary>
    [Fact]
    public void Indoors_Is_Under_A_Roof_Not_In_A_Bounding_Box()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        Assert.True(c.IsIndoors(c.Anchors["Spawn.Lobby"].Position + new DVec3(0, 2.0, 0)));
        Assert.True(c.IsIndoors(c.Anchors["Hall.ControlRoom"].Position + new DVec3(0, 0.5, 0)));
        Assert.False(c.IsIndoors(new DVec3(0, 2.0, 70)));     // parvis du centre de contrôle
        Assert.False(c.IsIndoors(new DVec3(0, 2.0, 200)));    // champ d'antennes
        Assert.False(c.IsIndoors(new DVec3(-60, 2.0, 40)));   // allée sous la passerelle du hangar
        Assert.Equal("extérieur", Apoapsis.Game.Game.ZoneOf(c, new DVec3(0, 0, 70)));
        Assert.Equal("centre de contrôle", Apoapsis.Game.Game.ZoneOf(c, c.Anchors["Spawn.Lobby"].Position));
        game.PlaceOnFoot(c, new DVec3(0, 0, 70), new DVec3(0, 0, -1));
        Run(game, 0.5);
        Assert.NotNull(game.CenterOnFoot());
    }

    /// <summary>Au centre, l'astronaute est en tenue de ville : personnage articulé, bras le long du corps.</summary>
    [Fact]
    public void Visitor_Wears_Street_Clothes()
    {
        if (!Present || Apoapsis.Game.Models.ModelLibrary.PathOf("pieton.glb") is null)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        Assert.Same(Apoapsis.Game.Game.Civilian, game.Vessel.Avatar);
        Assert.True(game.IsEva);
        var model = Apoapsis.Game.Models.SkinnedModel.For(Apoapsis.Game.Game.Civilian);
        Assert.NotNull(model);
        Assert.True(model!.Bone("LeftUpLeg") >= 0 && model.Bone("RightArm") >= 0);
        // Pieds au bas de la pièce (1,9 m, centrée) : rien sous −1 m.
        Assert.InRange(model.Mesh.Positions.Min(p => p.Y), -1.0, -0.85);
    }

    /// <summary>Escalier du noyau du centre de contrôle, du rez-de-chaussée au dernier niveau (13,5 m) :
    /// deux volées par étage (nord jusqu'au palier, puis sud). La dalle du toit au-dessus de la
    /// dernière volée bloquait la tête (prise pour un sol à moins de 90 cm).</summary>
    [Fact]
    public void Astronaut_Climbs_The_Control_Center_Stairs_To_The_Top()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.VisitCenter());
        var c = game.CenterOf()!;
        game.PlaceOnFoot(c, new DVec3(-2.6, 0.2, -3.2), new DVec3(0, 0, -1));
        Run(game, 0.5);
        void Go(DVec3 heading, double seconds)
        {
            var feet = Local(game, c) - new DVec3(0, 0.95, 0);
            game.PlaceOnFoot(c, feet, heading);
            Run(game, seconds, () => game.Vessel.Translate = new DVec3(0, 1, 0));
        }
        for (var floor = 1; floor <= 3; floor++)
        {
            Go(new DVec3(0, 0, -1), 4.0);   // première volée, vers le nord, jusqu'au palier
            Go(new DVec3(1, 0, 0), 1.5);    // palier : vers l'est
            Go(new DVec3(0, 0, 1), 4.0);    // seconde volée, vers le sud
            var p = Local(game, c);
            output.WriteLine($"étage {floor} : {p}");
            Assert.True(p.Y - 0.95 > floor * 4.5 - 0.3, $"étage {floor} : pieds à {p.Y - 0.95:0.00} m");
            Go(new DVec3(-1, 0, 0), 1.6);   // retour au pied de la volée suivante
        }
    }

    /// <summary>Venu d'une fusée dans la salle de contrôle, on sort à pied par les portes : un visiteur
    /// debout devant l'entrée, dehors ; la fusée reste sur le pas de tir.</summary>
    [Fact]
    public void Walking_Out_Of_Mission_Control_From_A_Rocket()
    {
        if (!Present)
            return;
        var game = AtCanaveral();
        Assert.True(game.Launch("aurore"));
        var rocket = game.Vessel;
        Assert.True(game.WalkOutOfMissionControl());
        Assert.True(game.IsEva);
        Assert.Same(Apoapsis.Game.Game.Civilian, game.Vessel.Avatar);
        Assert.Contains(rocket, game.Others);
        Run(game, 2.0);
        var c = game.CenterOf()!;
        var p = Local(game, c);
        Assert.Equal("extérieur", Apoapsis.Game.Game.ZoneOf(c, p));
        Assert.InRange(p.Y - 0.95, -0.2, 0.6);   // debout sur le parvis
        Assert.False(game.Vessel.Crashed);
        // Déjà visiteur : il est seulement reposé devant l'entrée.
        var count = game.Others.Count;
        Assert.True(game.WalkOutOfMissionControl());
        Assert.Equal(count, game.Others.Count);
    }
}

