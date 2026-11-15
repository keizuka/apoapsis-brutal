using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Colonies : gisements, extraction, conversion, trou dans le terrain, fondation, chantier.</summary>
public class ColonyTests(ITestOutputHelper output)
{
    [Fact]
    public void Deposits_Follow_Latitude_And_Body()
    {
        var game = new Apoapsis.Game.Game();
        var moon = game.System.GetBody("moon")!;
        var mars = game.System.GetBody("mars")!;
        var equator = Deposits.At(moon, new DVec3(1, 0, 0), null);
        var pole = Deposits.At(moon, new DVec3(0.05, -1, 0.05), null);
        Assert.Equal(0.0, equator[Resources.Ice]);
        Assert.True(equator[Resources.Regolith] > 0.3);
        Assert.True(Deposits.At(mars, new DVec3(0, 1, 0), null)[Resources.Ice] > 0.5, "calotte polaire martienne");
        Assert.True(pole[Resources.Helium3] < 1e-4);
        output.WriteLine($"pôle sud lunaire : glace {pole[Resources.Ice] * 100:0.0} %");
    }

    [Fact]
    public void Lunar_Base_Mines_Converts_Digs_And_Builds()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.FreeColonies = false; // bac à sable sans la triche : la colonie paie (matériaux, pièces)
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 4.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var v = game.Vessel;
        Assert.True(v.Landed, "la base doit être posée");
        Assert.Equal("", game.Found("Tranquillité"));
        Assert.Single(game.Colonies);

        // Dix heures en accéléré : extraction, fonderie, trou sous les foreuses.
        var field = game.GroundFor(v.RefBody)!.Field;
        var editsBefore = field.Edits().Count();
        game.System.WarpIndex = 3;
        for (var i = 0; i < 400 && game.System.Ut < 10.0 * 3600.0 + 4.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;

        var regolith = ColonyEconomy.Available(v, Resources.Regolith);
        var materials = ColonyEconomy.Available(v, Resources.Materials);
        output.WriteLine($"régolithe {regolith:0} kg, métaux {ColonyEconomy.Available(v, Resources.Metals):0} kg, matériaux {materials:0} kg, glace {ColonyEconomy.Available(v, Resources.Ice):0} kg");
        Assert.True(regolith + materials > 1000.0, "les foreuses doivent remplir les stocks");
        Assert.True(materials > 100.0, "l'usine doit produire des matériaux");
        Assert.True(field.Edits().Count() > editsBefore, "les foreuses doivent creuser le terrain");
        Assert.True(v.Landed, "la base reste posée");

        // Statistiques : relevés horaires des stocks, débits de production.
        Assert.True(game.Stats[v.Id].Count >= 2, "un relevé par heure de jeu");
        Assert.True(game.Rates(v)[Resources.Regolith] > 0.0 || game.Rates(v)[Resources.Materials] > 0.0, "débits de production");

        // Animations : foreuses et fonderie au travail, tarière qui descend et tourne.
        var drillPart = v.Parts.First(p => p.Module<DrillModule>() is not null);
        var foundry = v.Parts.First(p => p.Id == "usine_u1");
        Assert.Equal(2, PartModel.For(drillPart).Movings.Count);
        Assert.Single(PartModel.For(foundry).Movings);
        Assert.Equal(1.0, PartAnimation.Activity(v, drillPart));
        Assert.True(PartAnimation.Activity(v, foundry) > 0.0, "la fonderie produit");
        PartAnimation.Advance(v, drillPart);
        for (var t = 0.0; t < 5.0; t += 1.0 / 50.0)
        {
            game.Update(1.0 / 50.0);
            PartAnimation.Advance(v, drillPart); // comme le rendu, à chaque image
        }
        var (phase, level) = PartAnimation.Advance(v, drillPart);
        output.WriteLine($"tarière : phase {phase:0.00} s, descente {level:0.00}");
        Assert.True(phase > 4.0, "la tarière tourne pendant les 5 s");
        Assert.True(level > 0.8, "la tarière est descendue");

        // Chantier : un petit atterrisseur, payé en matériaux, posé à côté.
        ColonyEconomy.Add(v, Resources.Materials, 10_000.0);
        var lander = Craft.Catalog().First(c => c.Id == "selene_lm").Craft;
        var stock = ColonyEconomy.Available(v, Resources.Materials);
        Assert.Equal("", game.BuildAt(v, lander));
        Assert.NotEqual(v, game.Vessel);
        Assert.Contains(v, game.Others);
        Assert.True(ColonyEconomy.Available(v, Resources.Materials) < stock);
        Assert.True((game.Vessel.Position - v.Position).Length() < 200.0);
    }

    [Fact]
    public void Orbital_Station_Holds_Orbit_And_Builds()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("colonie_orbitale"));
        var v = game.Vessel;
        var moon = game.System.GetBody("moon")!;
        var orbit = Orbit.FromElements(moon.Mu, moon.Radius + 100e3, 0.0, 0.2, 0.0, 0.0, 0.0, game.System.Ut);
        v.RefBody = moon;
        v.Ground = game.GroundFor(moon);
        v.Position = orbit.PositionAt(game.System.Ut);
        v.Velocity = orbit.VelocityAt(game.System.Ut);
        Assert.Equal("", game.Found("Éole"));
        for (var t = 0.0; t < 10.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var altitude = v.Position.Length() - moon.Radius;
        output.WriteLine($"altitude {altitude / 1000.0:0.0} km, {v.Parts.Count} pièces");
        Assert.False(v.Crashed);
        Assert.InRange(altitude, 95e3, 105e3);
        Assert.Contains(v.Parts, p => p.Id == "solar_panel");

        ColonyEconomy.Add(v, Resources.Materials, 10_000.0);
        var lander = Craft.Catalog().First(c => c.Id == "selene_lm").Craft;
        Assert.Equal("", game.BuildAt(v, lander));
        Assert.Contains(v, game.Others);
    }

    [Fact]
    public void Prospecting_Probe_Surveys_Its_Ground_Track_And_Finds_Polar_Ice()
    {
        var game = new Apoapsis.Game.Game();
        Assert.True(game.Launch("sonde_prospection"));
        var v = game.Vessel;
        var moon = game.System.GetBody("moon")!;
        var orbit = Orbit.FromElements(moon.Mu, moon.Radius + 100e3, 0.0, Math.PI / 2.0, 0.0, 0.0, 0.0, game.System.Ut);
        v.RefBody = moon;
        v.Ground = game.GroundFor(moon);
        v.Position = orbit.PositionAt(game.System.Ut);
        v.Velocity = orbit.VelocityAt(game.System.Ut);
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var survey = game.SurveyOf(moon);
        Assert.True(survey.Count > 0, "le spectromètre relève dès le premier passage");
        Assert.True(survey.Fraction < 0.01, "pas toute la surface d'un coup");

        // Deux jours en accéléré : bandes successives sous la trace, glace aux pôles.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        game.System.WarpIndex = 6;
        for (var i = 0; i < 20_000 && game.System.Ut < 2.0 * 86400.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        var fraction = survey.Fraction;
        var hotspots = survey.Hotspots();
        output.WriteLine($"relevé {fraction * 100.0:0.0} % en 2 jours ({watch.Elapsed.TotalSeconds:0.0} s), gisements : " +
                         string.Join(", ", hotspots.Select(h => $"{h.Resource} {h.Grade:0.000} à {h.Lat:0}/{h.Lon:0}")));
        Assert.InRange(fraction, 0.03, 0.5);
        Assert.True(survey.Has(89.0, 10.0) && survey.Has(-89.0, 10.0), "une orbite polaire passe sur les deux pôles");
        Assert.Contains(hotspots, h => h.Resource == Resources.Ice && Math.Abs(h.Lat) > 75.0);
        Assert.Contains(game.FlightLog, line => line.Text.Contains("Prospection"));

        // Sauvegarde : les cases relevées et la cible reviennent.
        var ice = hotspots.First(h => h.Resource == Resources.Ice);
        game.SurfaceTarget = (moon.Id, ice.Lat, ice.Lon, "glace");
        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Equal(survey.Count, copy.SurveyOf(copy.System.GetBody("moon")!).Count);
        Assert.Equal(ice.Lat, copy.SurfaceTarget!.Value.Lat, 6);
    }

    /// <summary>Foreuse posée seule à côté de la base : rien sans tuyau ni courant, puis raccordée.</summary>
    [Fact]
    public void Separate_Drill_Needs_A_Pipe_And_A_Power_Line()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 4.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        foreach (var d in basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>())
            d.On = false; // seules les foreuses du module séparé travaillent
        ColonyEconomy.Add(basis, Resources.Materials, 10_000.0);

        // Module de forage sans stockage ni générateur, construit à côté par le chantier.
        var rig = Craft.ParseOrThrow("""
            {"id": "plateforme_forage", "name": "Plateforme de forage", "version": 2, "parts": [
              {"part": "cylindre_m", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1},
              {"part": "foreuse_fm1", "pos": [1.4, 0, 0], "rot": [0, 0, 0, 1], "parent": 0, "stage": -1, "sym": 0},
              {"part": "foreuse_fm1", "pos": [-1.4, 0, 0], "rot": [0, 1, 0, 0], "parent": 0, "stage": -1, "sym": 0}]}
            """);
        Assert.Equal("", game.BuildAt(basis, rig));
        var drill = game.Vessel;
        for (var t = 0.0; t < 6.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(drill.Landed, "la plateforme doit être posée");
        var drillModule = drill.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().First();

        double Raw() => Resources.Raw.Sum(r => ColonyEconomy.Available(basis, r));
        var start = 0.0;
        void Hour()
        {
            game.System.WarpIndex = 3;
            for (var i = 0; i < 200 && game.System.Ut < start + 3600.0; i++)
                game.Update(0.5);
            game.System.WarpIndex = 0;
        }

        // Ni tuyau ni ligne : pas de courant (pas de batterie ni de générateur), rien n'arrive à la base.
        var before = Raw();
        start = game.System.Ut;
        Hour();
        output.WriteLine($"isolée : {drillModule.State}, base +{Raw() - before:0} kg");
        Assert.Equal("pas de courant", drillModule.State);
        Assert.True(Raw() - before < 1.0);

        // Ligne électrique seule : la foreuse tourne mais n'a nulle part où ranger.
        Assert.True(game.LinkCandidates(drill).Any(c => c.Other == basis), "la base est à portée");
        Assert.Equal("", game.Link(drill, basis, LinkKind.Power));
        start = game.System.Ut;
        Hour();
        output.WriteLine($"ligne : {drillModule.State}");
        Assert.Equal("stockage plein", drillModule.State);

        // Tuyau : la matière remonte jusqu'aux conteneurs de la base.
        Assert.Equal("", game.Link(drill, basis, LinkKind.Pipe));
        Assert.NotEqual("", game.Link(drill, basis, LinkKind.Pipe));
        before = Raw();
        start = game.System.Ut;
        Hour();
        output.WriteLine($"tuyau : {drillModule.State}, base +{Raw() - before:0} kg, liaisons {game.Links.Count}");
        Assert.True(Raw() - before > 100.0, "les foreuses remplissent la base par le tuyau");

        // Débit du tuyau : des foreuses quatre fois plus rapides n'en passent pas plus de 3 t/h.
        foreach (var d in drill.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>())
            d.Rate *= 4.0;
        before = Raw();
        start = game.System.Ut;
        Hour();
        var hours = (game.System.Ut - start) / 3600.0;
        output.WriteLine($"tuyau saturé : base +{Raw() - before:0} kg en {hours:0.00} h ({drillModule.State})");
        Assert.InRange((Raw() - before) / hours, 2000.0, ColonyNetwork.PipeRate * 3600.0 * 1.02);

        // APOAPSIS_EXPORT_PARTIE=fichier : garde cette partie (captures avec APOAPSIS_PARTIE).
        if (Environment.GetEnvironmentVariable("APOAPSIS_EXPORT_PARTIE") is { Length: > 0 } export)
            File.WriteAllText(export, game.SaveState().ToJsonString());

        // Sauvegarde : les liaisons reviennent ; démontage.
        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Equal(2, copy.Links.Count);
        game.Unlink(game.Links[0]);
        Assert.Single(game.Links);
    }

    /// <summary>Chaînes de production : fusion à l'hélium-3, électronique, pièces de rechange, usure et entretien.</summary>
    [Fact]
    public void Fusion_Electronics_Spares_And_Wear()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var craft = Craft.ParseOrThrow("""
            {"id": "usine", "name": "Usine", "version": 2, "parts": [
              {"part": "conteneur_minerai", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1},
              {"part": "reacteur_fusion_rf1", "pos": [0, 2.75, 0], "rot": [0, 0, 0, 1], "parent": 0, "stage": -1, "sym": -1},
              {"part": "conteneur_materiaux", "pos": [0, -2.5, 0], "rot": [0, 0, 0, 1], "parent": 0, "stage": -1, "sym": -1},
              {"part": "usine_electronique_ue1", "pos": [0, -5.0, 0], "rot": [0, 0, 0, 1], "parent": 2, "stage": -1, "sym": -1},
              {"part": "atelier_pieces_ap1", "pos": [0, -7.5, 0], "rot": [0, 0, 0, 1], "parent": 3, "stage": -1, "sym": -1},
              {"part": "batterie_b4", "pos": [1.2, 0, 0], "rot": [0, 0, 0, 1], "parent": 0, "stage": -1, "sym": -1}]}
            """);
        var v = Vessel.FromCraft(craft, catalog)!;
        ColonyEconomy.Add(v, Resources.Helium3, 1.0);
        ColonyEconomy.Add(v, Resources.Metals, 3000.0);
        ColonyEconomy.Add(v, Resources.Ice, 1000.0);
        ColonyEconomy.Step(v, 3600.0, null);
        var fusion = v.Parts.Single(p => p.Id == "reacteur_fusion_rf1").Module<ConverterModule>()!;
        var produced = Electric.Produce(v, DVec3.UnitX, 1.5e11, lit: false);
        output.WriteLine($"fusion : régime {fusion.Load:0.00}, {produced / 1e6:0.00} MW ; électronique {ColonyEconomy.Available(v, Resources.Electronics):0.0} kg, pièces {ColonyEconomy.Available(v, Resources.Spares):0.0} kg");
        Assert.True(produced >= 1.9e6, "le réacteur à fusion fournit ses 2 MW");
        Assert.True(ColonyEconomy.Available(v, Resources.Helium3) < 1.0, "il brûle de l'hélium-3");
        Assert.True(ColonyEconomy.Available(v, Resources.Electronics) + ColonyEconomy.Available(v, Resources.Spares) > 0.0);

        // Usure : à 500 h, sans pièces, demi-régime ; avec des pièces, entretien et plein régime.
        var workshop = v.Parts.Single(p => p.Id == "atelier_pieces_ap1").Module<ConverterModule>()!;
        var plant = v.Parts.Single(p => p.Id == "usine_electronique_ue1").Module<ConverterModule>()!;
        plant.Wear = ColonyEconomy.ServiceHours;
        workshop.On = false;
        ColonyEconomy.Take(v, Resources.Spares, 1e9);
        ColonyEconomy.Step(v, 600.0, null);
        output.WriteLine($"usée : {plant.State}");
        Assert.Contains("usée", plant.State);
        ColonyEconomy.Add(v, Resources.Spares, 50.0);
        ColonyEconomy.Step(v, 600.0, null);
        Assert.DoesNotContain("usée", plant.State);
        Assert.True(plant.Wear < 1.0, "entretenue");
        Assert.Equal(30.0, ColonyEconomy.Available(v, Resources.Spares), 1);
    }

    /// <summary>Catapulte électromagnétique : la base ravitaille la colonie orbitale Éole en matériaux.</summary>
    [Fact]
    public void Mass_Driver_Supplies_The_Orbital_Colony()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));

        // Colonie orbitale fondée en orbite lunaire.
        var moon = basis.RefBody;
        var station = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "colonie_orbitale").Craft, game.Catalog)!;
        station.Name = "Éole";
        station.RefBody = moon;
        station.Ut = game.System.Ut;
        var orbit = Orbit.FromElements(moon.Mu, moon.Radius + 100e3, 0.0, 0.2, 0.0, 0.0, 0.0, game.System.Ut);
        (station.Position, station.Velocity) = (orbit.PositionAt(game.System.Ut), orbit.VelocityAt(game.System.Ut));
        station.Parts.Select(p => p.Module<ColonyCoreModule>()).First(c => c is not null)!.Founded = true;
        foreach (var rack in station.Parts.Select(p => p.Module<MassDriverModule>()).OfType<MassDriverModule>())
            rack.On = false; // capsules de rentrée coupées : on mesure la seule catapulte
        game.Others.Add(station);
        double Stock() => Resources.All.Sum(r => ColonyEconomy.Available(station, r));
        var before = Stock();

        // Catapulte posée à 60 m, reliée à la base par tuyau et ligne.
        var craft = Craft.Catalog().First(c => c.Id == "catapulte").Craft;
        var driver = Vessel.FromCraft(craft, game.Catalog)!;
        (driver.Name, driver.RefBody, driver.Ground, driver.Ut) = ("Catapulte", moon, basis.Ground, game.System.Ut);
        var frame = BodyFrame.At(moon, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        game.PlaceOnGround(driver, (here + DVec3.UnitY.Cross(here).Normalized() * (40.0 / moon.Radius)).Normalized());
        game.Others.Add(driver);
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Equal("", game.Link(driver, basis, LinkKind.Pipe));
        Assert.Equal("", game.Link(driver, basis, LinkKind.Power));

        game.System.WarpIndex = 3;
        for (var i = 0; i < 400 && game.System.Ut < 3.0 * 3600.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        var md = driver.Parts.Select(p => p.Module<MassDriverModule>()).OfType<MassDriverModule>().First();
        var after = Stock();
        output.WriteLine($"catapulte : {md.State}, {md.Sent:0} kg envoyés ; Éole : stocks {before:0} -> {after:0} kg (dont matériaux {ColonyEconomy.Available(station, Resources.Materials):0}, ergols {ColonyEconomy.Available(station, Resources.Propellant):0})");
        Assert.True(md.Sent > 1000.0, "la catapulte lance du fret");
        Assert.Equal(md.Sent, after - before, 1.0); // tout ce qui part arrive à la station
    }

    /// <summary>Énergie stockée : la pile à combustible ne tourne que quand l'accumulateur est bas.</summary>
    [Fact]
    public void Fuel_Cell_Runs_Only_When_The_Batteries_Are_Low()
    {
        var catalog = PartCatalog.LoadEmbedded();
        var craft = Craft.ParseOrThrow("""
            {"id": "energie", "name": "Énergie", "version": 2, "parts": [
              {"part": "accumulateur_ac1", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1},
              {"part": "pile_combustible_pc1", "pos": [0, 2.25, 0], "rot": [0, 0, 0, 1], "parent": 0, "stage": -1, "sym": -1},
              {"part": "reserve_vie_rv1", "pos": [0, -2.5, 0], "rot": [0, 0, 0, 1], "parent": 0, "stage": -1, "sym": -1, "stock": 3000},
              {"part": "tank_t16", "pos": [0, -6.25, 0], "rot": [0, 0, 0, 1], "parent": 2, "stage": -1, "sym": -1, "fuel": 4000}]}
            """);
        var v = Vessel.FromCraft(craft, catalog)!;
        var battery = v.Parts.Select(p => p.Module<BatteryModule>()).OfType<BatteryModule>().First();
        var cell = v.Parts.Select(p => p.Module<ConverterModule>()).OfType<ConverterModule>().First();
        battery.Stored = battery.Capacity * 0.1;
        var fuel = ColonyEconomy.Available(v, Resources.Propellant);
        ColonyEconomy.Step(v, 600.0, null);
        var produced = Electric.Produce(v, DVec3.UnitX, 1.5e11, lit: false);
        output.WriteLine($"batteries 10 % : {cell.State}, {produced / 1000.0:0} kW, ergols {fuel:0} -> {ColonyEconomy.Available(v, Resources.Propellant):0} kg");
        Assert.True(cell.Running && produced >= 149_000.0);
        Assert.True(ColonyEconomy.Available(v, Resources.Propellant) < fuel);

        battery.Stored = battery.Capacity * 0.7;
        ColonyEconomy.Step(v, 600.0, null);
        output.WriteLine($"batteries 70 % : {cell.State}");
        Assert.False(cell.Running);
        Assert.Equal(0.0, cell.Load);
    }

    /// <summary>Panne d'une foreuse : arrêtée, réparée à pied par un astronaute avec des pièces de rechange.</summary>
    [Fact]
    public void Broken_Drill_Is_Repaired_On_Foot()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.FreeColonies = false; // bac à sable sans la triche : la colonie paie (matériaux, pièces)
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var drill = basis.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().First();
        var part = basis.Parts.First(p => p.Module<DrillModule>() == drill);
        drill.Broken = true;
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.StartsWith("en panne", drill.State);

        Assert.True(game.StartEva());
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Contains(game.RepairCandidates(), c => c.Part == part);
        Assert.StartsWith("Il faut", game.Repair(basis, part));
        ColonyEconomy.Add(basis, Resources.Spares, 30.0);
        Assert.Equal("", game.Repair(basis, part));
        Assert.False(drill.Broken);
        Assert.Equal(20.0, ColonyEconomy.Available(basis, Resources.Spares), 1);
    }

    /// <summary>Commerce : vendre (le cours baisse), acheter livré, contrat d'approvisionnement entre deux colonies.</summary>
    [Fact]
    public void Market_And_Supply_Contracts()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        game.Career = true;
        game.Missions.Funds = 1_000_000.0;

        // Vente : crédits gagnés, cours en baisse.
        var price = game.Price(Resources.Materials);
        var funds = game.Missions.Funds;
        Assert.Equal("", game.Sell(basis, Resources.Materials, 2000.0));
        Assert.True(game.Missions.Funds > funds);
        Assert.True(game.Price(Resources.Materials) < price);
        // Achat livré dans la colonie.
        var food = ColonyEconomy.Available(basis, Resources.Food);
        Assert.Equal("", game.Buy(basis, Resources.Food, 500.0));
        Assert.Equal(food + 500.0, ColonyEconomy.Available(basis, Resources.Food), 1);

        // Seconde colonie fondée à 2 km : des contrats d'approvisionnement sont offerts.
        var craft = Craft.Catalog().First(c => c.Id == "base_selene").Craft;
        var other = Vessel.FromCraft(craft, game.Catalog)!;
        (other.Name, other.RefBody, other.Ground, other.Ut) = ("Mare Nord", basis.RefBody, basis.Ground, game.System.Ut);
        var here = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        game.PlaceOnGround(other, (here + DVec3.UnitY.Cross(here).Normalized() * (2000.0 / basis.RefBody.Radius)).Normalized());
        other.Parts.Select(p => p.Module<ColonyCoreModule>()).First(c => c is not null)!.Founded = true;
        game.Others.Add(other);
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine(string.Join("\n", game.SupplyContracts.Select(c => $"{c.Amount / 1000.0:0} t {c.Resource} pour {game.VesselById(c.Colony)?.Name} : {c.Reward:N0}")));
        var contract = game.SupplyContracts.First();
        contract.Accepted = true;
        var target = game.VesselById(contract.Colony)!;
        game.Delivered(game.NetworkOf(target, LinkKind.Pipe), contract.Resource, contract.Amount);
        funds = game.Missions.Funds;
        game.Update(1.0 / 50.0);
        Assert.Equal("rempli", contract.Outcome);
        Assert.Equal(funds + contract.Reward, game.Missions.Funds, 1);

        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Equal(game.SupplyContracts.Count, copy.SupplyContracts.Count);
        Assert.True(copy.Price(Resources.Materials) < price);
    }

    /// <summary>Colons : moral, métiers (rendement), arrivée d'un colon quand il y a de la place.</summary>
    [Fact]
    public void Colonists_Morale_Jobs_And_Growth()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        void Hours(double h)
        {
            game.System.WarpIndex = 4;
            var end = game.System.Ut + h * 3600.0;
            for (var i = 0; i < 100_000 && game.System.Ut < end; i++)
                game.Update(0.5);
            game.System.WarpIndex = 0;
        }
        Hours(2.0);
        var life = game.Life[basis.Id];
        output.WriteLine($"au départ : {life.Crew}/{life.Seats} colons, moral {life.Morale:0.00} ({life.Detail}), mineurs {life.Miners}/{life.MinersNeeded}, ingénieurs {life.Engineers}/{life.EngineersNeeded}, rendement {life.Efficiency:0.00}");
        Assert.InRange(life.Morale, 0.3, 1.0);
        var fullStaff = life.Efficiency;

        // Deux colons de moins que de machines : le rendement chute.
        var habitat = basis.Parts.First(p => p.Id == "colonie_ancre");
        habitat.Crew = Math.Max(0, life.MinersNeeded + life.EngineersNeeded - 2);
        Hours(1.5);
        output.WriteLine($"sous-effectif : {life.Crew} colons, rendement {life.Efficiency:0.00}");
        Assert.True(life.Efficiency < fullStaff * 0.8);

        // De la place et des loisirs (gare voyageurs reliée) : le moral monte, un colon arrive.
        var here = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        var spot = (here + DVec3.UnitY.Cross(here).Normalized() * (40.0 / basis.RefBody.Radius)).Normalized();
        var field = game.GroundFor(basis.RefBody)!.Field;
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_voyageurs"], "Gare", spot * (field.Radius + field.Height(spot)), 0.0));
        var station = game.Others.Last();
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Equal("", game.Link(station, basis, LinkKind.Pipe));
        var crew = life.Crew;
        Hours(8.0 * 24.0);
        output.WriteLine($"après 8 jours : {life.Crew}/{life.Seats} colons, moral {life.Morale:0.00} ({life.Detail}) ; dernière arrivée {life.LastArrival / 86400.0:0.0} j, maintenant {game.System.Ut / 86400.0:0.0} j, vivres {ColonyEconomy.Available(game.NetworkOf(basis, LinkKind.Pipe), Resources.Food):0} kg");
        Assert.True(life.Morale >= 0.7);
        Assert.True(life.Crew > crew, "un colon est arrivé");

        var copy = new Apoapsis.Game.Game();
        Assert.True(copy.LoadState(game.SaveState()));
        Assert.Equal(life.Morale, copy.Life[basis.Id].Morale, 3);
    }

    /// <summary>Capsules de rentrée : la station Éole renvoie au sol les matériaux qu'elle produit.</summary>
    [Fact]
    public void Reentry_Capsules_Bring_Freight_Down()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        foreach (var r in Resources.Manufactured)
            ColonyEconomy.Take(basis, r, 1e9);
        var moon = basis.RefBody;
        var station = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "colonie_orbitale").Craft, game.Catalog)!;
        (station.Name, station.RefBody, station.Ut) = ("Éole", moon, game.System.Ut);
        var orbit = Orbit.FromElements(moon.Mu, moon.Radius + 100e3, 0.0, 0.2, 0.0, 0.0, 0.0, game.System.Ut);
        (station.Position, station.Velocity) = (orbit.PositionAt(game.System.Ut), orbit.VelocityAt(game.System.Ut));
        station.Parts.Select(p => p.Module<ColonyCoreModule>()).First(c => c is not null)!.Founded = true;
        game.Others.Add(station);
        game.System.WarpIndex = 3;
        for (var i = 0; i < 400 && game.System.Ut < 2.0 * 3600.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        var rack = station.Parts.Select(p => p.Module<MassDriverModule>()).OfType<MassDriverModule>().Single();
        output.WriteLine($"capsules : {rack.State}, {rack.Sent:0} kg ; matériaux de la base {ColonyEconomy.Available(basis, Resources.Materials):0} kg");
        Assert.True(rack.Sent > 500.0, "des capsules sont descendues");
        Assert.True(ColonyEconomy.Available(basis, Resources.Materials) > 500.0);
    }

    /// <summary>Mars : le processeur atmosphérique de la base Jezero tire ergols et oxygène de l'air ; sur la Lune il refuse.</summary>
    [Fact]
    public void Mars_Atmosphere_Processor_Makes_Propellant()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("jezero") };
        Assert.True(game.Launch("base_jezero"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("mars", basis.RefBody.Id);
        Assert.True(basis.Landed);
        // Glace de départ (Jezero en est pauvre) et place pour les ergols.
        var processor = basis.Parts.Select(p => p.Module<ConverterModule>()).OfType<ConverterModule>().Single(c => c.Air);
        foreach (var other in basis.Parts.Select(p => p.Module<ConverterModule>()).OfType<ConverterModule>().Where(c => c != processor))
            other.On = false; // seul le processeur fait des ergols
        ColonyEconomy.Add([basis], Resources.Ice, 200.0);
        ColonyEconomy.Take([basis], Resources.Propellant, 1e9);
        game.System.WarpIndex = 3;
        for (var i = 0; i < 400 && game.System.Ut < 3.0 * 3600.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        output.WriteLine($"processeur : {processor.State} ; ergols {ColonyEconomy.Available(basis, Resources.Propellant):0} kg");
        Assert.True(ColonyEconomy.Available(basis, Resources.Propellant) > 10.0);

        var moon = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(moon.Launch("base_jezero"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            moon.Update(1.0 / 50.0);
        var lunar = moon.Vessel.Parts.Select(p => p.Module<ConverterModule>()).OfType<ConverterModule>().Single(c => c.Air);
        output.WriteLine($"sur la Lune : {lunar.State}");
        Assert.Contains("CO₂", lunar.State);
    }

    /// <summary>Tempêtes de poussière martiennes : certaines saisons voilent le Soleil, jamais la Lune.</summary>
    [Fact]
    public void Mars_Dust_Storms_Dim_The_Sun()
    {
        var system = new SolarSystem();
        var mars = system.GetBody("mars")!;
        var samples = Enumerable.Range(0, 4000).Select(k => Apoapsis.Game.Game.DustStorm(mars, k * 0.25 * Apoapsis.Game.Game.MarsSol)).ToList();
        var stormy = samples.Count(f => f < 0.5) / (double)samples.Count;
        output.WriteLine($"sols en tempête : {stormy * 100.0:0.0} %, plus sombre {samples.Min() * 100.0:0} %");
        Assert.InRange(stormy, 0.03, 0.2);
        Assert.InRange(samples.Min(), 0.25, 0.5);
        Assert.Equal(1.0, Apoapsis.Game.Game.DustStorm(system.GetBody("moon")!, 30.0 * Apoapsis.Game.Game.MarsSol));
    }

    /// <summary>Dôme et couloir pressurisés : l'astronaute y marche casque ouvert, son scaphandre s'y recharge.</summary>
    [Fact]
    public void Dome_And_Corridor_Are_Pressurized()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var moon = basis.RefBody;
        var frame = BodyFrame.At(moon, game.System.Ut);
        var here = frame.ToBody(basis.Position).Normalized();
        var east = DVec3.UnitY.Cross(here).Normalized();
        DVec3 Spot(double meters) => (here + east * (meters / moon.Radius)).Normalized();

        var dome = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "dome_habitat").Craft, game.Catalog)!;
        (dome.Name, dome.RefBody, dome.Ground, dome.Ut) = ("Dôme", moon, basis.Ground, game.System.Ut);
        game.PlaceOnGround(dome, Spot(40.0));
        game.Others.Add(dome);
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Equal("", game.Link(basis, dome, LinkKind.Corridor));
        var corridor = game.Links.Single(l => l.Kind == LinkKind.Corridor);

        Assert.True(game.StartEva());
        var astronaut = game.Vessel;
        var suit = astronaut.Parts[0].Module<SuitModule>()!;
        bool InsideAt(double meters, DVec3? at = null)
        {
            game.PlaceOnGround(astronaut, at ?? Spot(meters));
            suit.Oxygen = suit.Capacity * 0.5;
            for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
                game.Update(1.0 / 50.0);
            output.WriteLine($"à {meters:0} m : {(game.InPressurized ? "sous pression" : "dans le vide")}, scaphandre {suit.Oxygen / suit.Capacity * 100.0:0.0} %");
            return game.InPressurized;
        }
        Assert.True(InsideAt(40.0), "au centre du dôme");
        Assert.True(suit.Oxygen > suit.Capacity * 0.5, "le scaphandre se recharge");
        var middle = ((game.PartOnBody(basis, corridor.PartA) + game.PartOnBody(dome, corridor.PartB)) * 0.5).Normalized();
        Assert.True(InsideAt(corridor.Length * 0.5, middle), $"au milieu du couloir ({corridor.Length:0} m)");
        Assert.False(InsideAt(-40.0), "dehors, de l'autre côté de la base");
        Assert.True(suit.Oxygen < suit.Capacity * 0.5);
        Assert.Contains("dome", game.Catalog.Templates["dome_habitat_dh1"].Modules.Select(m => m.Type));
    }

    /// <summary>Ascenseur orbital : monte du fret vers Éole, puis, « Descendre » coché, en ramène au sol.</summary>
    [Fact]
    public void Orbital_Elevator_Lifts_And_Lowers()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var moon = basis.RefBody;
        Assert.Equal("", game.Found("Tranquillité"));
        var station = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "colonie_orbitale").Craft, game.Catalog)!;
        (station.Name, station.RefBody, station.Ut) = ("Éole", moon, game.System.Ut);
        var orbit = Orbit.FromElements(moon.Mu, moon.Radius + 100e3, 0.0, 0.0, 0.0, 0.0, 0.0, game.System.Ut);
        (station.Position, station.Velocity) = (orbit.PositionAt(game.System.Ut), orbit.VelocityAt(game.System.Ut));
        station.Parts.Select(p => p.Module<ColonyCoreModule>()).First(c => c is not null)!.Founded = true;
        foreach (var r in station.Parts.Select(p => p.Module<MassDriverModule>()).OfType<MassDriverModule>())
            r.On = false; // pas de capsules : seul l'ascenseur déplace le fret
        game.Others.Add(station);

        var anchor = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "ascenseur_orbital").Craft, game.Catalog)!;
        (anchor.Name, anchor.RefBody, anchor.Ground, anchor.Ut) = ("Ascenseur", moon, basis.Ground, game.System.Ut);
        var here = BodyFrame.At(moon, game.System.Ut).ToBody(basis.Position).Normalized();
        game.PlaceOnGround(anchor, (here + DVec3.UnitY.Cross(here).Normalized() * (45.0 / moon.Radius)).Normalized());
        game.Others.Add(anchor);
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Equal("", game.Link(anchor, basis, LinkKind.Pipe));
        Assert.Equal("", game.Link(anchor, basis, LinkKind.Power));
        var lift = anchor.Parts.Select(p => p.Module<MassDriverModule>()).OfType<MassDriverModule>().Single();
        Assert.True(lift.Elevator);
        ColonyEconomy.Add(game.NetworkOf(basis, LinkKind.Pipe), Resources.Materials, 3000.0);

        // Fret total sur Éole (l'ascenseur partage son débit entre toutes les ressources exportées).
        double Up() => Resources.All.Sum(r => ColonyEconomy.Available(station, r));
        var before = Up();
        void Run(double hours)
        {
            game.System.WarpIndex = 3;
            var end = game.System.Ut + hours * 3600.0;
            for (var i = 0; i < 2000 && game.System.Ut < end; i++)
                game.Update(0.5);
            game.System.WarpIndex = 0;
        }
        Run(0.5);
        var lifted = Up() - before;
        output.WriteLine($"montée : {lift.State}, +{lifted:0} kg sur Éole, cabine à {lift.Climber * 100.0:0} %");
        Assert.True(lifted > 1500.0, "l'ascenseur monte du fret");
        Assert.True(lift.Climber > 0.2, "la cabine grimpe");

        lift.Down = true;
        var (top, sent) = (Up(), lift.Sent);
        Run(0.25);
        output.WriteLine($"descente : {lift.State}, Éole {top:0} -> {Up():0} kg, {lift.Sent - sent:0} kg descendus, cabine à {lift.Climber * 100.0:0} %");
        Assert.True(top - Up() > 500.0, "l'ascenseur ramène du fret");
        Assert.Equal(lift.Sent - sent, top - Up(), 1.0);

        // On monte soi-même en cabine depuis l'ancrage, puis on redescend.
        Assert.True(game.StartEva());
        var anchorDir = BodyFrame.At(moon, game.System.Ut).ToBody(anchor.Position).Normalized();
        game.PlaceOnGround(game.Vessel, (anchorDir + DVec3.UnitY.Cross(anchorDir).Normalized() * (12.0 / moon.Radius)).Normalized());
        for (var t = 0.0; t < 0.5; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Same(station, game.NearbyElevator()?.Station);
        var habitat = station.Parts.First(p => p.CrewCapacity > 0);
        habitat.Crew = habitat.CrewCapacity;
        Assert.StartsWith("Plus de place", game.RideElevatorUp());
        habitat.Crew--; // une place libre
        var crew = station.Parts.Sum(p => p.Crew);
        Assert.Equal("", game.RideElevatorUp());
        Assert.NotNull(game.Trip);
        var mid = 0.0;
        for (var t = 0.0; t < Apoapsis.Game.Game.TripSeconds + 1.0; t += 0.1)
        {
            game.Update(0.1);
            if (game.Trip is { Progress: > 0.45 and < 0.55 } trip)
                mid = game.TripHeight(trip);
        }
        output.WriteLine($"cabine à mi-trajet : {mid / 1000.0:0.0} km");
        Assert.True(mid > 20_000.0, "la cabine monte le long du câble");
        Assert.Same(station, game.Vessel);
        Assert.Equal(crew + 1, station.Parts.Sum(p => p.Crew));
        Assert.Equal("", game.RideElevatorDown());
        for (var t = 0.0; t < Apoapsis.Game.Game.TripSeconds + 1.0; t += 0.1)
            game.Update(0.1);
        Assert.True(game.IsEva);
        output.WriteLine($"redescendu à {(game.Vessel.Position - anchor.Position).Length():0} m de l'ancrage");
        Assert.True((game.Vessel.Position - anchor.Position).Length() < 30.0);
    }

    /// <summary>Deux dômes reliés à la base par des couloirs : une ville (places en commun, arrivées plus fréquentes).</summary>
    [Fact]
    public void Domes_Linked_By_Corridors_Make_A_City()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        Assert.Equal("", game.Found("Tranquillité"));
        var moon = basis.RefBody;
        var here = BodyFrame.At(moon, game.System.Ut).ToBody(basis.Position).Normalized();
        var east = DVec3.UnitY.Cross(here).Normalized();
        var north = here.Cross(east);
        Vessel Dome(DVec3 dir)
        {
            var d = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "dome_habitat").Craft, game.Catalog)!;
            (d.Name, d.RefBody, d.Ground, d.Ut) = ("Dôme", moon, basis.Ground, game.System.Ut);
            game.PlaceOnGround(d, (here + dir * (40.0 / moon.Radius)).Normalized());
            game.Others.Add(d);
            return d;
        }
        var a = Dome(east);
        var b = Dome(north);
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.Equal("", game.Link(basis, a, LinkKind.Corridor));
        Assert.Equal("", game.Link(basis, b, LinkKind.Corridor));
        game.System.WarpIndex = 3;
        for (var i = 0; i < 400 && game.System.Ut < 2.0 * 3600.0; i++)
            game.Update(0.5);
        game.System.WarpIndex = 0;
        var life = game.Life[basis.Id];
        output.WriteLine($"ville : {life.Domes} dômes, {life.Crew}/{life.Seats} habitants, moral {life.Morale:0.00} ({life.Detail})");
        Assert.True(life.City);
        Assert.True(life.Seats >= 24, "les places des dômes comptent");
    }

    /// <summary>Éruption solaire sur la Lune : dehors on prend une dose, sous un dôme on est à l'abri.</summary>
    [Fact]
    public void Solar_Flare_Doses_Astronauts_Outside_Only()
    {
        var start = 0.0;
        for (var ut = 0.0; ut < 200.0 * 86400.0; ut += 86400.0)
            if (Apoapsis.Game.Game.FlareWindow(ut) is { } w)
            {
                start = w.Start + 60.0;
                break;
            }
        Assert.True(start > 0.0, "une éruption dans les 200 premiers jours");
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.System.Ut = start;
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(game.FlareActive);
        var basis = game.Vessel;
        var moon = basis.RefBody;
        var here = BodyFrame.At(moon, game.System.Ut).ToBody(basis.Position).Normalized();
        var dome = Vessel.FromCraft(Craft.Catalog().First(c => c.Id == "dome_habitat").Craft, game.Catalog)!;
        (dome.Name, dome.RefBody, dome.Ground, dome.Ut) = ("Dôme", moon, basis.Ground, game.System.Ut);
        var domeDir = (here + DVec3.UnitY.Cross(here).Normalized() * (40.0 / moon.Radius)).Normalized();
        game.PlaceOnGround(dome, domeDir);
        game.Others.Add(dome);

        Assert.True(game.StartEva());
        var astronaut = game.Vessel;
        for (var t = 0.0; t < 300.0; t += 0.5)
            game.Update(0.5);
        var outside = game.Doses.GetValueOrDefault(astronaut.Id);
        output.WriteLine($"5 min dehors : {outside:0.0} mSv");
        Assert.InRange(outside, 25.0, 45.0);

        game.PlaceOnGround(astronaut, domeDir);
        for (var t = 0.0; t < 300.0; t += 0.5)
            game.Update(0.5);
        var sheltered = game.Doses.GetValueOrDefault(astronaut.Id) - outside;
        output.WriteLine($"5 min sous le dôme : +{sheltered:0.0} mSv");
        Assert.True(sheltered < 1.0, "à l'abri sous le dôme");
    }
}
