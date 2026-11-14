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
}
