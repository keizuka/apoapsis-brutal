using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Tutoriels guidés : chacun prépare son vol, et ses étapes avancent quand elles sont remplies.</summary>
public class TutorialTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static Tutorial Find(string id) => Tutorials.All.First(t => t.Id == id);

    [Fact]
    public void Every_Tutorial_Sets_Up_Its_Flight_And_Restores_Launch_Settings()
    {
        var game = new Apoapsis.Game.Game();
        var (site, body, height) = (game.Site, game.LaunchBody, game.LaunchHeight);

        Assert.True(game.Tutorial.Begin(game, Find("orbite")));
        Assert.Equal("earth", game.Vessel.RefBody.Id);
        Assert.True(game.Vessel.Altitude(game.System.Ut) < 1_000.0, "Aurore doit attendre sur le pas de tir");

        Assert.True(game.Tutorial.Begin(game, Find("amarrage")));
        Assert.NotNull(game.LiveTarget);
        Assert.InRange((game.LiveTarget!.Position - game.Vessel.Position).Length(), 1_000.0, 2_000.0);

        Assert.True(game.Tutorial.Begin(game, Find("alunissage")));
        Assert.Equal("moon", game.Vessel.RefBody.Id);
        Assert.Equal(0, game.Tutorial.Step);

        Assert.Equal((site, body, height), (game.Site, game.LaunchBody, game.LaunchHeight));
    }

    [Fact]
    public void Rendezvous_Steps_Advance_With_Distance_And_Relative_Speed()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("amarrage")));
        var station = game.LiveTarget!;
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(0, game.Tutorial.Step);

        // 300 m derrière la station, encore à 3 m/s : première étape seulement.
        var along = station.Velocity.Normalized();
        game.Vessel.Position = station.Position - along * 300.0;
        game.Vessel.Velocity = station.Velocity + along * 3.0;
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(1, game.Tutorial.Step);

        // 60 m, vitesses égalisées : on passe à l'approche finale.
        game.Vessel.Position = station.Position - along * 60.0;
        game.Vessel.Velocity = station.Velocity;
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(2, game.Tutorial.Step);
        Assert.False(game.Tutorial.Finished);
    }

    [Fact]
    public void Moon_Transfer_Steps_Follow_The_Node()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("lune")));
        Assert.Equal("earth", game.Vessel.RefBody.Id);
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(0, game.Tutorial.Step);

        // Nœud prograde de 3 150 m/s : on le fait glisser le long de l'orbite jusqu'à la rencontre.
        var node = game.Maneuvers.AddAt(game.System.Ut + 600.0);
        node.Dv = new DVec3(3_150.0, 0.0, 0.0);
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(1, game.Tutorial.Step);
        var period = game.Vessel.OsculatingOrbit.Period();
        for (var k = 0; k < 120 && game.Tutorial.Step == 1; k++)
        {
            node.Ut += period / 120.0;
            game.Tutorial.Update(game, 0.6);
        }
        output.WriteLine($"rencontre après {(node.Ut - game.System.Ut) / 60:0} min");
        Assert.Equal(2, game.Tutorial.Step);
    }

    [Fact]
    public void Reentry_Tutorial_Lands_The_Capsule()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("rentree")));
        var v = game.Vessel;
        var peri = v.Periapsis() - v.RefBody.Radius;
        output.WriteLine($"périapse {peri / 1000:0} km");
        Assert.InRange(peri, 0.0, 50_000.0);
        Assert.All(v.Parts.Select(p => p.Module<ParachuteModule>()).OfType<ParachuteModule>(), c => Assert.Equal(ParachuteState.Stowed, c.State));

        v.SetSas(SasMode.Retrograde);
        game.Stage();
        var watch = global::System.Diagnostics.Stopwatch.StartNew();
        var t = 0.0;
        for (; t < 3_600.0 && !v.Landed && !v.Crashed; t += 1.0 / 50.0)
        {
            game.Update(1.0 / 50.0);
            game.Tutorial.Update(game, 1.0 / 50.0);
        }
        output.WriteLine($"{t / 60:0.0} min simulées en {watch.Elapsed.TotalSeconds:0.0} s, posée {v.Landed}, écrasée {v.Crashed} ({v.ImpactSpeed:0.0} m/s), étape {game.Tutorial.Step}");
        game.Tutorial.Update(game, 0.6);
        Assert.True(v.Landed && !v.Crashed);
        Assert.True(game.Tutorial.Finished);
    }

    [Fact]
    public void Rover_Tutorial_Drives_Turns_And_Stops()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("rover")));
        var v = game.Vessel;
        Assert.Equal("moon", v.RefBody.Id);
        v.RcsOn = false;

        void Run(double seconds, double drive, double steer, bool brakes)
        {
            for (var t = 0.0; t < seconds; t += 1.0 / 50.0)
            {
                v.DriveInput = drive;
                v.UserControl = new DVec3(0.0, 0.0, steer);
                v.Brakes = brakes;
                game.Update(1.0 / 50.0);
                game.Tutorial.Update(game, 1.0 / 50.0);
            }
        }
        Run(3.0, 0.0, 0.0, false); // posé sur ses roues
        Assert.True(game.CanControl, "le LRV doit être relié à la Terre (face visible)");
        Run(8.0, 1.0, 0.0, false);
        Assert.True(game.Tutorial.Step >= 1, "le rover n'avance pas");
        for (var k = 0; k < 40 && game.Tutorial.Step == 1; k++)
            Run(1.0, 0.6, 0.6, false);
        Assert.True(game.Tutorial.Step >= 2, "le rover ne tourne pas");
        for (var k = 0; k < 120 && game.Tutorial.Step == 2; k++)
            Run(1.0, 1.0, 0.0, false);
        Assert.True(game.Tutorial.Step >= 3, "le rover ne s'éloigne pas");
        for (var k = 0; k < 30 && !game.Tutorial.Finished; k++)
            Run(1.0, 0.0, 0.0, true);
        output.WriteLine($"étape {game.Tutorial.Step}, renversé ? {v.Crashed}, roues au sol {v.GroundedWheels}");
        Assert.False(v.Crashed);
        Assert.True(game.Tutorial.Finished);
    }

    [Fact]
    public void Perseverance_Drives_On_Mars()
    {
        var game = new Apoapsis.Game.Game { LaunchBody = null };
        game.LaunchBody = game.System.GetBody("mars");
        game.LaunchHeight = 0.0;
        Assert.True(game.Launch("perseverance"));
        var v = game.Vessel;
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var start = BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position);
        for (var t = 0.0; t < 15.0; t += 1.0 / 50.0)
        {
            v.RcsOn = false;
            v.DriveInput = 1.0;
            game.Update(1.0 / 50.0);
        }
        var moved = (BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position) - start).Length();
        output.WriteLine($"Perseverance : {moved:0.0} m en 15 s, roues au sol {v.GroundedWheels}, commande {game.CanControl}");
        Assert.True(game.CanControl, "Perseverance doit joindre la Terre depuis Mars");
        Assert.False(v.Crashed);
        Assert.True(moved > 5.0);
    }

    /// <summary>
    /// Colonie : de jour à la Tranquillité avec le Mule, chaque pose, la fondation et chaque raccordement font
    /// avancer d'une étape, jusqu'à l'usine reliée par tuyau et par ligne.
    /// </summary>
    [Fact]
    public void Colony_Tutorial_Founds_And_Connects_A_Colony()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("colonie")));
        Assert.False(game.Career);
        Assert.False(game.PaysColonies);
        Assert.Equal("moon", game.Vessel.RefBody.Id);
        Assert.Empty(game.Structures());
        var sun = game.System.PositionBetween(game.System.GetBody("sun")!, game.Vessel.RefBody, game.System.Ut).Normalized();
        Assert.True(game.Vessel.Position.Normalized().Dot(sun) > 0.5, "le site doit être de jour");
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        Assert.True(game.Vessel.Landed);

        var frame = BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
        var here = frame.ToBody(game.Vessel.Position);
        var east = DVec3.UnitY.Cross(here.Normalized()).Normalized();
        var north = here.Normalized().Cross(east);
        DVec3 At(double e, double n) => here + east * e + north * n;
        Vessel Place(string id, double e, double n)
        {
            Assert.Equal("", game.PlaceStructure(game.Catalog.Templates[id], "", At(e, n), 0.0));
            for (var t = 0.0; t < 1.0; t += 0.02)
                game.Update(0.02);
            return game.Others.Last();
        }
        void Expect(int step)
        {
            game.Tutorial.Update(game, 0.6);
            output.WriteLine($"étape {game.Tutorial.Step} : {game.Tutorial.CurrentStep?.Text[..40]}");
            Assert.Equal(step, game.Tutorial.Step);
        }

        Expect(0);
        var anchor = Place("colonie_ancre", 0.0, 35.0);
        Expect(1);
        Assert.Equal("", game.Found("", anchor));
        Expect(2);
        var store = Place("conteneur_materiaux", 25.0, 35.0);
        Expect(3);
        Assert.Equal("", game.Link(store, anchor, LinkKind.Pipe));
        Expect(4);
        var reactor = Place("reacteur_kp10", -25.0, 35.0);
        Assert.Equal("", game.Link(reactor, anchor, LinkKind.Power));
        Expect(5);
        var plant = Place("usine_u1", 25.0, 60.0);
        Assert.Equal("", game.Link(plant, store, LinkKind.Pipe));
        Expect(5); // tuyau seul : il manque le courant
        Assert.Equal("", game.Link(plant, anchor, LinkKind.Power));
        game.Tutorial.Update(game, 0.6);
        Assert.True(game.Tutorial.Finished);
        Assert.False(game.Tutorial.Failed);
    }

    /// <summary>Extraction : le Prospecteur part miner, décharge à la colonie, et l'usine sort ses premiers matériaux.</summary>
    [Fact]
    public void Production_Tutorial_Mines_And_Produces()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("production")));
        Assert.Equal(4, game.Structures().Count(v => v.Parts[0].Id != "colonie_ancre") );
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        Assert.True(Apoapsis.Game.Game.CanMine(game.Vessel));
        var home = game.Structures().First(v => v.Parts[0].Id == "colonie_ancre");
        var materials = ColonyEconomy.Available(game.NetworkOf(home, LinkKind.Pipe), Resources.Materials);
        var raw = Resources.Raw.Sum(r => ColonyEconomy.Available(game.NetworkOf(home, LinkKind.Pipe), r));
        output.WriteLine($"au départ : {materials:0} kg de matériaux, {raw:0} kg de brut");
        Assert.True(materials < 500.0, "l'étape de production ne doit pas être remplie d'avance");
        var here = BodyFrame.At(game.Vessel.RefBody, game.System.Ut).ToBody(game.Vessel.Position);
        Assert.Equal("", game.StartRoverJob(game.Vessel, here));
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(1, game.Tutorial.Step);
        // Une journée de jeu par pas d'une minute : forage, retour, déchargement, usine.
        for (var minute = 0; minute < 3 * 24 * 60 && !game.Tutorial.Finished; minute++)
        {
            game.Update(60.0);
            game.Tutorial.Update(game, 0.6);
        }
        output.WriteLine($"étape {game.Tutorial.Step}, {game.RoverJobs.GetValueOrDefault(game.Vessel.Id)?.State}");
        Assert.True(game.Tutorial.Finished);
    }

    /// <summary>Rail : deux gares reliées, un dépôt sur la ligne, un train qui dessert les deux gares.</summary>
    [Fact]
    public void Rail_Tutorial_Links_Two_Colonies()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("rail")));
        for (var t = 0.0; t < 2.0; t += 0.02)
            game.Update(0.02);
        var colonies = game.Structures().Where(v => v.Parts[0].Id == "colonie_ancre").ToList();
        Assert.Equal(2, colonies.Count);
        var frame = BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
        DVec3 Beside(Vessel v, double east)
        {
            var at = frame.ToBody(v.Position);
            var e = DVec3.UnitY.Cross(at.Normalized()).Normalized();
            return at + e * east;
        }
        var gare = game.Catalog.Templates["gare_g1"];
        Assert.Equal("", game.BuildStation(gare, "Nord", Beside(colonies[0], -60.0), 0.0));
        var a = game.Others.Last();
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(1, game.Tutorial.Step);
        Assert.Equal("", game.BuildStation(gare, "Est", Beside(colonies[1], -60.0), 0.0, fromMap: true));
        var b = game.Others.Last();
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(2, game.Tutorial.Step);
        Assert.NotNull(game.PlanLink(a, b, out var why) is { } plan ? plan : throw new Xunit.Sdk.XunitException(why));
        Assert.Equal("", game.BuildLink(game.PlanLink(a, b, out _)!));
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(3, game.Tutorial.Step);
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["depot_ferroviaire_df1"], "Dépôt", Beside(colonies[0], -140.0), 0.0));
        var depot = game.Others.Last();
        Assert.Equal("", game.BuildLink(game.PlanLink(depot, a, out _)!));
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(4, game.Tutorial.Step);
        Assert.Equal("", game.BuildTrain(depot, "train_mixte"));
        var train = game.Trains.Values.Last();
        train.Stops.AddRange([a.Id, b.Id]);
        game.Tutorial.Update(game, 0.6);
        Assert.True(game.Tutorial.Finished);
    }

    /// <summary>
    /// Premier vol : décollage réel du Faucon à Canaveral (pilote simple), montée rapprochée à 3 km, approche dans
    /// l'axe, puis atterrissage par le pilote automatique jusqu'à l'arrêt sur la piste.
    /// </summary>
    [Fact]
    public void First_Flight_Takes_Off_Climbs_And_Lands()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Tutorial.Begin(game, Find("vol")));
        var v = game.Vessel;
        Assert.True(v.IsAircraft);
        v.Throttle = 1.0;
        for (var t = 0.0; t < 120.0 && game.Tutorial.Step < 2; t += 0.02)
        {
            var air = v.AirSpeed;
            var pitch = Math.Asin(Math.Clamp(v.Nose.Dot(v.Position.Normalized()), -1.0, 1.0)) * 180.0 / Math.PI;
            v.UserControl = new DVec3(air > 75.0 ? Math.Clamp((10.0 - pitch) * 0.08 - v.AngularVelocity.X * 2.0, -1.0, 1.0) : 0.0, 0.0, 0.0);
            game.Update(0.02);
            game.Tutorial.Update(game, 0.02);
        }
        output.WriteLine($"en l'air : étape {game.Tutorial.Step}, {game.RadarAltitude:0} m, {v.AirSpeed:0} m/s");
        Assert.Equal(2, game.Tutorial.Step);

        // Montée (abrégée) : à 3,2 km.
        v.Position = v.Position.Normalized() * (v.RefBody.Radius + 3200.0);
        game.Update(0.02);
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(3, game.Tutorial.Step);

        // Dans l'axe, 9 km avant la piste, sur la pente : le guide d'approche s'affiche.
        var runway = game.NearestRunway(v)!.Value;
        var up = runway.Threshold.Normalized();
        var axis = (runway.Axis - up * runway.Axis.Dot(up)).Normalized();
        var at = runway.Threshold + axis * 200.0 - axis * 9000.0;
        v.Position = at.Normalized() * (v.RefBody.Radius + runway.Level + 480.0);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + axis * 95.0;
        var right = axis.Cross(v.Position.Normalized());
        v.Attitude = DQuat.FromBasis(right, axis, v.Position.Normalized());
        v.AngularVelocity = DVec3.Zero;
        game.Update(0.02);
        game.Tutorial.Update(game, 0.6);
        Assert.Equal(4, game.Tutorial.Step);

        // Atterrissage par le pilote automatique.
        Assert.True(game.Autopilot.StartRunwayLanding(game, v));
        for (var t = 0.0; t < 300.0 && !game.Tutorial.Finished && !v.Crashed; t += 0.02)
        {
            game.Update(0.02);
            game.Tutorial.Update(game, 0.02);
        }
        output.WriteLine($"fin : étape {game.Tutorial.Step}, {game.Autopilot.Phase}, écrasé {v.Crashed}");
        Assert.False(v.Crashed);
        Assert.True(game.Tutorial.Finished);
    }
}
