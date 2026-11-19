using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>
/// Arrêt au milieu du quai, gare de passage, quai choisi par arrêt, entretien automatique, bilan
/// des trains, lignes (mission copiée, départs espacés), noms de ligne à travers les jalons.
/// </summary>
public class RailFleetTests(ITestOutputHelper output)
{
    private static Apoapsis.Game.Game Moon()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        return game;
    }

    private static DVec3 Ground(Apoapsis.Game.Game game, double east, double north)
    {
        var basis = game.Vessel;
        var field = game.GroundFor(basis.RefBody)!.Field;
        var here = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        var e = DVec3.UnitY.Cross(here).Normalized();
        var n = here.Cross(e);
        var dir = (here + e * (east / basis.RefBody.Radius) + n * (north / basis.RefBody.Radius)).Normalized();
        return dir * (field.Radius + field.Height(dir));
    }

    private static Vessel Build(Apoapsis.Game.Game game, string part, string name, DVec3 ground, double heading)
    {
        Assert.Equal("", game.BuildStation(game.Catalog.Templates[part], name, ground, heading));
        return game.Others.Last();
    }

    private static DVec3 At(Apoapsis.Game.Game game, Vessel v) => BodyFrame.At(v.RefBody, game.System.Ut).ToBody(v.Position);

    /// <summary>Position le long du quai (m depuis le milieu) et écart latéral du centre d'un train.</summary>
    private static (double Along, double Side) OnPlatform(Apoapsis.Game.Game game, Vessel station, Vessel train)
    {
        var (center, axis, side, _, _) = game.StationFrame(station, Apoapsis.Game.Game.StationPart(station)!.Value);
        var d = At(game, train).Normalized() * center.Length() - center;
        return (d.Dot(axis), d.Dot(side));
    }

    /// <summary>Fait rouler jusqu'à ce que <paramref name="done"/> soit vrai (accéléré), au plus <paramref name="seconds"/> s de jeu.</summary>
    private static void Run(Apoapsis.Game.Game game, Func<bool> done, double seconds = 20_000.0)
    {
        for (var t = 0.0; t < seconds && !done(); t += 2.0)
            game.Update(2.0);
    }

    /// <summary>Ligne Dépôt - Petite - Centrale (3 quais) - Est, et une locomotive seule sortie du dépôt.</summary>
    private static (Vessel Depot, Vessel Small, Vessel Central, Vessel East, Vessel Train) Line(Apoapsis.Game.Game game)
    {
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 200.0, 300.0), 90.0);
        var small = Build(game, "gare_g1", "Petite", Ground(game, 200.0, -100.0), 0.0);
        var central = Build(game, "gare_voyageurs", "Centrale", Ground(game, 1400.0, -100.0), 0.0);
        var east = Build(game, "gare_g1", "Est", Ground(game, 2700.0, -100.0), 0.0);
        Assert.Equal("", game.LayTrack(depot, small));
        Assert.Equal("", game.LayTrack(small, central));
        Assert.Equal("", game.LayTrack(central, east));
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain([])));
        return (depot, small, central, east, game.Others.Last());
    }

    [Fact]
    public void Train_Stops_In_The_Middle_Of_A_Long_Platform_And_Runs_Through()
    {
        var game = Moon();
        var (_, small, central, east, train) = Line(game);
        var s = game.Trains[train.Id];
        (s.Auto, s.Stops, s.WaitConnections) = (true, [central.Id, east.Id], false);
        Run(game, () => game.StationAt(train) == central && s.Arrived);
        Assert.Same(central, game.StationAt(train));
        var (along, _) = OnPlatform(game, central, train);
        output.WriteLine($"à quai à {along:0.0} m du milieu du quai de 30 m");
        Assert.InRange(along, -1.0, 1.0);

        // Départ vers Est : la voie suivante longe le même quai, le train repart d'où il est (pas de saut).
        var before = At(game, train);
        var platform = game.TrackById(s.Track)!.Platform;
        Run(game, () => game.TrackById(s.Track)!.B != central.Id && game.TrackById(s.Track)!.A == central.Id || !s.Arrived);
        game.Update(0.5);
        var jump = (At(game, train) - before).Length();
        output.WriteLine($"départ : {jump:0.0} m d'écart, quai {platform} puis {game.TrackById(s.Track)!.Platform}");
        Assert.True(jump < 6.0, $"le train a sauté de {jump:0.0} m");
        Assert.Equal(platform, game.TrackById(s.Track)!.Platform);
    }

    [Fact]
    public void Train_Goes_To_The_Platform_Chosen_For_A_Stop()
    {
        var game = Moon();
        var (_, small, central, _, train) = Line(game);
        var s = game.Trains[train.Id];
        (s.Auto, s.Stops, s.WaitConnections) = (true, [central.Id, small.Id], false);
        s.Platform[central.Id] = 2;
        Run(game, () => game.StationAt(train) == central && s.Arrived);
        Assert.Same(central, game.StationAt(train));
        Assert.Equal(2, game.TrackById(s.Track)!.Platform);
        var (_, side) = OnPlatform(game, central, train);
        output.WriteLine($"quai 3 : train à {side:0.0} m du milieu de la dalle");
        Assert.Equal(game.Catalog.Templates["gare_voyageurs"].SizeZ * 0.5 + Apoapsis.Game.Game.PlatformTrack + 2 * Apoapsis.Game.Game.LoopSpacing, side, 0);

        // Sauvegarde : le quai choisi reste.
        var copy = new Apoapsis.Game.Game();
        copy.LoadState(game.SaveState());
        Assert.Equal(2, copy.Trains[train.Id].Platform[central.Id]);
    }

    [Fact]
    public void Worn_Train_Goes_To_The_Depot_Then_Back_To_Its_Line()
    {
        var game = Moon();
        var (depot, small, central, _, train) = Line(game);
        var s = game.Trains[train.Id];
        (s.Auto, s.Stops, s.WaitConnections) = (true, [small.Id, central.Id], false);
        Run(game, () => game.StationAt(train) == small && s.Arrived);
        var loco = Apoapsis.Game.Game.Locomotive(train)!;
        loco.Wear = TrainModule.ServiceHours * 0.9;
        Run(game, () => s.Service is not null);
        Assert.Equal(depot.Id, s.Service);
        Run(game, () => s.Service is null);
        output.WriteLine($"après révision : usure {loco.Wear:0.0} h, {s.State}");
        Assert.Null(s.Service);
        Assert.True(loco.Wear < 1.0);
        Run(game, () => game.StationAt(train) == central && s.Arrived);
        Assert.Same(central, game.StationAt(train));

        // Bilan : distance et heures de marche.
        output.WriteLine($"bilan : {s.Trips} arrêts, {s.Odometer:0} m, {s.Hours:0.00} h");
        Assert.True(s.Odometer > 1000.0 && s.Hours > 0.0 && s.Trips >= 2);
    }

    [Fact]
    public void Trains_Share_A_Line_With_Spaced_Departures()
    {
        var game = Moon();
        var (depot, small, central, _, first) = Line(game);
        var a = game.Trains[first.Id];
        (a.Auto, a.Stops) = (true, [small.Id, central.Id]);
        Run(game, () => game.TrackById(a.Track) is { } on && on.A != depot.Id && on.B != depot.Id, 1200.0);
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain([])));
        var second = game.Others.Last();
        Assert.Equal("", game.CopyMission(first, second));
        var b = game.Trains[second.Id];
        Assert.Equal(a.Stops, b.Stops);
        Assert.True(b.Auto);
        var line = Assert.Single(game.Lines());
        Assert.Equal(2, line.Trains.Count);

        Assert.Equal("", game.SpaceLine(line.Trains, 20.0));
        var departures = line.Trains.Select(t => game.Trains[t.Id]).Select(x => x.LastDeparture + x.Interval * 60.0).OrderBy(x => x).ToList();
        Assert.Equal(20.0 * 60.0, departures[1] - departures[0], 3);
        Assert.All(line.Trains, t => Assert.Equal(40.0, game.Trains[t.Id].Interval));
    }

    [Fact]
    public void Line_Names_Skip_Waypoints()
    {
        var game = Moon();
        var near = Build(game, "gare_g1", "Base", Ground(game, 300.0, 0.0), 0.0);
        var far = Build(game, "gare_g1", "Lointaine", Ground(game, 5_000.0, 4_000.0), 0.0);
        Assert.Equal("", game.LinkStations(near, far));
        var first = game.Tracks.Single(t => t.A == near.Id || t.B == near.Id);
        var (end, length, jalons) = game.LineEnd(first, near.Id);
        output.WriteLine($"{game.NodeName(end)} à {length:0} m par {jalons} jalons");
        Assert.Equal(far.Id, end);
        Assert.Equal(game.Tracks.Sum(t => t.Length), length, 0);
        Assert.Equal(game.Junctions.Count, jalons);
    }

    [Fact]
    public void Graded_Line_Bridges_Hollows_And_Cuts_Through_Bumps()
    {
        var game = Moon();
        var near = Build(game, "gare_g1", "Base", Ground(game, 300.0, 0.0), 0.0);
        var far = Build(game, "gare_g1", "Lointaine", Ground(game, 7_000.0, 6_000.0), 0.0);
        var plan = game.PlanLink(near, far, out var why);
        Assert.NotNull(plan);
        output.WriteLine($"aperçu : {plan!.Length:0} m, {plan.Waypoints.Count} jalons, pente maxi {plan.MaxGrade * 100.0:0.0} %");
        Assert.Empty(game.Tracks); // l'aperçu ne construit rien
        Assert.Equal("", game.BuildLink(plan));
        var line = game.Tracks.Where(t => t.Graded).ToList();
        Assert.NotEmpty(line);

        // Profil : pente sur 200 m bornée, ponts et tranchées là où le relief s'écarte.
        var (grade, bridge, cut) = (0.0, 0.0, 0.0);
        foreach (var t in line)
        {
            var profile = game.ProfileOf(t)!;
            for (var x = 0.0; x + 200.0 <= t.Length; x += 50.0)
                grade = Math.Max(grade, Math.Abs(profile.RailAt(x + 200.0) - profile.RailAt(x)) / 200.0);
            for (var x = 0.0; x <= t.Length; x += 5.0)
                (bridge, cut) = (Math.Max(bridge, profile.Clearance(x)), Math.Min(cut, profile.Clearance(x)));
        }
        output.WriteLine($"voie nivelée : pente {grade * 100.0:0.0} %, pont jusqu'à {bridge:0.0} m, tranchée jusqu'à {-cut:0.0} m");
        Assert.True(grade <= Apoapsis.Game.Game.GradeLimit + 0.01, $"pente {grade * 100.0:0.0} %");
        Assert.True(plan.MaxGrade <= Apoapsis.Game.Game.GradeLimit + 0.01);

        // Le terrain est creusé au-dessus de la voie en tranchée : de l'air 2 m au-dessus des rails.
        game.Update(1.0);
        var field = game.GroundFor(near.RefBody)!.Field;
        var checkedCut = 0;
        foreach (var t in line)
        {
            var profile = game.ProfileOf(t)!;
            for (var x = 0.0; x <= t.Length; x += 25.0)
                if (profile.Clearance(x) < -1.0)
                {
                    var p = game.TrackPoint(t, x);
                    Assert.True(field.Distance(p + p.Normalized() * 2.0) > 0.0, $"rocher au-dessus de la voie à {x:0} m");
                    checkedCut++;
                }
        }
        output.WriteLine($"{checkedCut} points en tranchée vérifiés");

        // Sauvegarde : la voie reste nivelée.
        Assert.True(Apoapsis.Game.Game.TrackFromJson(Apoapsis.Game.Game.TrackJson(line[0]))!.Graded);
    }

    [Fact]
    public void Electrified_Line_Feeds_Trains_From_The_Colony_Grid()
    {
        var game = Moon();
        // Dépôt tout près de la base, relié à son réseau électrique par une ligne.
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 0.0, 45.0), 90.0);
        var central = Build(game, "gare_voyageurs", "Centrale", Ground(game, 1400.0, -100.0), 0.0);
        Assert.Equal("", game.LayTrack(depot, central));
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain([])));
        var train = game.Others.Last();
        Assert.Equal("", game.Link(game.Vessel, depot, LinkKind.Power));
        var line = game.LineTracks(depot, central);
        Assert.NotEmpty(line);
        Assert.Equal("", game.Electrify(line));
        Assert.All(game.LineTracks(depot, central), t => Assert.True(t.Electrified));
        Assert.NotEqual("", game.Electrify(game.LineTracks(depot, central))); // déjà fait

        // Batterie du train vide : sous caténaire, la colonie la recharge et le train roule.
        var batteries = train.Parts.Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().ToList();
        Assert.NotEmpty(batteries);
        foreach (var b in batteries)
            b.Stored = 0.0;
        Assert.True(game.UnderCatenary(train));
        var s = game.Trains[train.Id];
        (s.Auto, s.Stops, s.WaitConnections) = (true, [central.Id], false);
        Run(game, () => game.StationAt(train) == central && s.Arrived, 3000.0);
        var stored = batteries.Sum(b => b.Stored);
        output.WriteLine($"à {game.StationAt(train)?.Name} : batterie {stored:0} Wh sur {batteries.Sum(b => b.Capacity):0}");
        Assert.Same(central, game.StationAt(train));
        Assert.True(stored > 0.0, "la caténaire a rechargé la batterie");

        // Sauvegarde : la caténaire reste.
        var copy = new Apoapsis.Game.Game();
        copy.LoadState(game.SaveState());
        Assert.Contains(copy.Tracks, t => t.Electrified);
    }

    /// <summary>
    /// APOAPSIS_EXPORT_VOIES=fichier : partie de démonstration pour les captures : ligne nivelée et électrifiée
    /// dont la direction est choisie pour passer sur le plus haut pont (ou la plus profonde tranchée avec
    /// APOAPSIS_SCENE_TRANCHEE=1), un train arrêté dessus.
    /// </summary>
    [Fact]
    public void Export_Graded_Line_Scene()
    {
        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_VOIES") is not { Length: > 0 } export)
            return;
        var cutting = Environment.GetEnvironmentVariable("APOAPSIS_SCENE_TRANCHEE") is "1" or "portail";
        var game = Moon();
        var depot = Build(game, "depot_ferroviaire_df1", "Dépôt", Ground(game, 0.0, 45.0), 90.0);
        // Gare d'arrivée : celle des directions et distances essayées qui donne le plus haut pont (ou la plus profonde tranchée).
        var (bestScore, bestAngle, bestRange) = (double.NegativeInfinity, 0.0, 0.0);
        for (var a = 0.0; a < 360.0; a += 15.0)
            foreach (var range in new[] { 1500.0, 2500.0, 4000.0 })
            {
                var rad = a * Math.PI / 180.0;
                var probe = Build(game, "gare_voyageurs", "Essai", Ground(game, Math.Cos(rad) * range, 45.0 + Math.Sin(rad) * range), a);
                if (game.LayTrack(depot, probe) == "")
                {
                    var score = game.Tracks.Where(t => t.Graded).Max(t => Enumerable.Range(0, (int)(t.Length / 5.0))
                        .Select(k => game.ProfileOf(t)!.Clearance(k * 5.0)).Select(c => cutting ? -c : c).Max());
                    if (score > bestScore)
                        (bestScore, bestAngle, bestRange) = (score, a, range);
                }
                foreach (var t in game.Tracks.ToList())
                    game.RemoveTrack(t);
                game.Others.Remove(probe);
            }
        var angle = bestAngle * Math.PI / 180.0;
        var far = Build(game, "gare_voyageurs", "Terminus", Ground(game, Math.Cos(angle) * bestRange, 45.0 + Math.Sin(angle) * bestRange), bestAngle);
        output.WriteLine($"direction {bestAngle:0}° à {bestRange:0} m : {(cutting ? "tranchée" : "pont")} de {bestScore:0.0} m attendu");
        Assert.Equal("", game.LayTrack(depot, far));
        Assert.Equal("", game.Link(game.Vessel, depot, LinkKind.Power));
        Assert.Equal("", game.Electrify(game.LineTracks(depot, far)));
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain(["voiture_passagers", "wagon_minerai"])));
        var train = game.Others.Last();

        // Le train arrêté là où la voie est le plus haut (ou le plus bas) sur le relief.
        var line = game.Tracks.Where(t => t.Graded).OrderByDescending(t => t.Length).First();
        var p = game.ProfileOf(line)!;
        // En tranchée : là où elle est ouverte (6 m sous le sol), à l'entrée du tunnel.
        // APOAPSIS_SCENE_TRANCHEE=portail : juste avant l'entrée du tunnel (le portail devant le train).
        var depth = Environment.GetEnvironmentVariable("APOAPSIS_SCENE_TRANCHEE") == "portail" ? PartModel.PortalDepth - 5.0 : 6.0;
        var at = Enumerable.Range(0, (int)(line.Length / 5.0)).Select(k => k * 5.0).MaxBy(x => cutting ? -Math.Abs(p.Clearance(x) + depth) : p.Clearance(x));
        var s = game.Trains[train.Id];
        (s.Track, s.S, s.Facing, s.Speed) = (line.Id, at, 1, 0.0);
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"{train.Name} sur la voie à {at:0} m : vide {p.Clearance(at):0.0} m, caténaire {game.UnderCatenary(train)}");
        game.SwitchTo(train);
        File.WriteAllText(export, game.SaveState().ToJsonString());
    }

    [Fact]
    public void Locomotive_Has_A_Cab_And_Old_Trains_Sit_On_The_Rails()
    {
        var game = Moon();
        var (_, _, _, _, train) = Line(game);
        // Aux commandes de la locomotive : une cabine de conduite (pupitre, sièges, vitres), pas de DSKY.
        game.SwitchTo(train);
        var cab = game.Cockpit;
        Assert.NotNull(cab);
        Assert.Equal("train", cab!.Config.Style);
        Assert.Equal("locomotive_l1", cab.Part.Id);

        // Train d'une ancienne partie (voitures plus basses) : elles sont recalées sur le bas de la locomotive.
        var craft = Craft.Catalog().First(c => c.Id == "train_mixte").Craft;
        var old = Vessel.FromCraft(craft, game.Catalog)!;
        foreach (var car in Apoapsis.Game.Game.Cars(old).Where(p => p.Pattern == "wagon"))
            car.Position = new DVec3(car.Position.X, car.Position.Y, -0.3);
        Apoapsis.Game.Game.AlignRailCars(old);
        var bottoms = Apoapsis.Game.Game.Cars(old).Select(p => p.Position.Z - p.SizeZ * 0.5).ToList();
        output.WriteLine($"bas des voitures : {string.Join(", ", bottoms.Select(b => b.ToString("0.00")))}");
        Assert.All(bottoms, b => Assert.Equal(bottoms[0], b, 3));
    }

    [Fact]
    public void Station_Board_Shows_Departures_With_Destination_Platform_And_Delay()
    {
        var game = Moon();
        var (_, small, central, _, train) = Line(game);
        var s = game.Trains[train.Id];
        (s.Auto, s.Stops, s.WaitConnections) = (true, [small.Id, central.Id], false);
        s.Platform[central.Id] = 1;
        Run(game, () => game.StationAt(train) == small && s.Arrived);
        var here = Assert.Single(game.Board(small), r => r.Train == train);
        output.WriteLine($"à quai : départ {SolarSystem.UtcDate(here.Departure):HH:mm:ss} vers {here.Destination}, quai {here.Platform}, {here.Status}");
        Assert.Equal("Centrale", here.Destination);
        Assert.Equal("à quai", here.Status);
        Assert.InRange(here.Departure, game.System.Ut, game.System.Ut + Apoapsis.Game.Game.DwellTime + 1.0);

        // En route : la gare suivante l'annonce (quai choisi, destination d'après), le tableau lumineux aussi.
        Run(game, () => game.StationAt(train) is null);
        var coming = Assert.Single(game.Board(central), r => r.Train == train);
        output.WriteLine($"à Centrale : {coming.Status}, quai {coming.Platform}, puis vers {coming.Destination} ; tableau : {string.Join(" / ", game.Departures(central))}");
        Assert.StartsWith("arrive dans", coming.Status);
        Assert.Equal(2, coming.Platform);
        Assert.Equal("Petite", coming.Destination);
        Assert.Contains(game.Departures(central), l => l.Contains("PETITE") && l.Contains("Q2"));
    }

    [Fact]
    public void Deep_Track_Gets_Portals_And_Lamps_And_High_Bridge_Gets_Arches()
    {
        // Voie droite de 200 m : la moitié en tunnel profond, puis un viaduc de 30 m.
        var points = Enumerable.Range(0, 101).Select(k => new DVec3(0.0, k * 2.0, 0.0)).ToList();
        var ups = points.Select(_ => DVec3.UnitZ).ToList();
        var flat = PartModel.TrackChunk(points, ups, points.Select(_ => 0.0).ToList());
        var tunnel = PartModel.TrackChunk(points, ups, points.Select((_, k) => k < 50 ? -25.0 : 0.0).ToList());
        var low = PartModel.TrackChunk(points, ups, points.Select(_ => 5.0).ToList());
        var high = PartModel.TrackChunk(points, ups, points.Select(_ => 30.0).ToList());
        output.WriteLine($"sommets : à plat {flat.Positions.Count}, tunnel {tunnel.Positions.Count}, pont bas {low.Positions.Count}, viaduc {high.Positions.Count}");
        Assert.True(tunnel.Positions.Count > flat.Positions.Count + 8 * 24, "portail et lampes");
        Assert.True(high.Positions.Count > low.Positions.Count, "semelles et chapiteaux des hautes piles");
        // Les lampes du modèle ont leur lumière : même pas de 25 m.
        Assert.Equal(25.0, PartModel.TunnelLampSpacing);
        Assert.NotNull(PartModel.LightSignal(true));
        Assert.NotSame(PartModel.LightSignal(true), PartModel.LightSignal(false));
    }
}
