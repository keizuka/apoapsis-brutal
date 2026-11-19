using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;
using Xunit.Abstractions;

namespace Apoapsis.Tests;

/// <summary>Un nouveau lancement depuis l'atelier garde le monde : vaisseaux en vol, gares, voies et trains.</summary>
public class WorldPersistenceTests(ITestOutputHelper output)
{
    [Fact]
    public void Orbiting_Vessel_Stays_After_A_New_Launch()
    {
        var game = new Apoapsis.Game.Game();
        game.StartSandbox();
        Assert.True(game.Launch("aurore"));
        var first = game.Vessel;
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var orbit = first.Position.Length();

        // Retour à l'atelier puis nouveau lancement : le premier vaisseau reste en orbite.
        Assert.True(game.Launch("aurore"));
        Assert.NotSame(first, game.Vessel);
        Assert.Contains(first, game.Others);
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"premier vaisseau : {first.Position.Length() - first.RefBody.Radius:0} m d'altitude ({orbit - first.RefBody.Radius:0} m avant)");
        Assert.False(first.Landed || first.Crashed);
        Assert.InRange(first.Position.Length(), orbit - 5_000.0, orbit + 5_000.0);

        // Une nouvelle partie repart d'un monde vide.
        game.StartSandbox();
        Assert.True(game.Launch("aurore"));
        Assert.Empty(game.Others);
    }

    [Fact]
    public void Railway_Stays_After_A_New_Launch()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("tranquillite") };
        game.StartSandbox();
        Assert.True(game.Launch("base_selene"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var basis = game.Vessel;
        var field = game.GroundFor(basis.RefBody)!.Field;
        var here = BodyFrame.At(basis.RefBody, game.System.Ut).ToBody(basis.Position).Normalized();
        var east = DVec3.UnitY.Cross(here).Normalized();
        DVec3 Spot(double m)
        {
            var dir = (here + east * (m / basis.RefBody.Radius)).Normalized();
            return dir * (field.Radius + field.Height(dir));
        }
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["depot_ferroviaire_df1"], "Dépôt", Spot(300.0), 0.0));
        var depot = game.Others.Last();
        Assert.Equal("", game.BuildStation(game.Catalog.Templates["gare_g1"], "Terminus", Spot(1300.0), 0.0));
        var terminus = game.Others.Last();
        Assert.Equal("", game.LayTrack(depot, terminus));
        Assert.Equal("", game.BuildTrain(depot, game.ComposeTrain([])));
        var train = game.Others.Last();
        var tracks = game.Tracks.Count;

        // Nouveau lancement depuis l'atelier (une fusée sur le pas de tir) : gares, voies, train et base restent.
        Assert.True(game.Launch("aurore"));
        for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        output.WriteLine($"après le lancement : {game.Others.Count} vaisseaux, {game.Tracks.Count} voies, {game.Trains.Count} train(s)");
        Assert.Contains(depot, game.Others);
        Assert.Contains(terminus, game.Others);
        Assert.Contains(train, game.Others);
        Assert.Equal(tracks, game.Tracks.Count);
        Assert.True(game.OnTrack(train));
    }

    [Fact]
    public void Occupied_Pad_Is_Reported_And_The_Alternate_Pad_Keeps_It()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        game.StartSandbox();
        Assert.True(game.Launch("aurore"));
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var first = game.Vessel;
        Assert.Equal("posé", game.Status(first).State);
        var craft = Craft.Catalog().First(c => c.Id == "aurore").Craft;

        // La première fusée est encore sur le pas de tir : signalée ; l'aire de secours est libre.
        Assert.Contains(first, game.LaunchObstacles(craft));
        Assert.DoesNotContain(first, game.LaunchObstacles(craft, alternatePad: true));
        Assert.True(game.Launch(craft, alternatePad: true));
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var gap = (game.Vessel.Position - first.Position).Length();
        output.WriteLine($"aire de secours à {gap:0} m du pas de tir ; nouvelle fusée {game.Status(game.Vessel).State}, écrasée : {game.Vessel.Crashed}");
        Assert.Contains(first, game.Others);
        Assert.InRange(gap, 200.0, 400.0);
        Assert.False(game.Vessel.Crashed);

        // Lancer depuis le pas de tir occupé : la première fusée est retirée.
        Assert.True(game.Launch(craft));
        Assert.DoesNotContain(first, game.Others);
    }

    [Fact]
    public void Any_Landed_Vessel_On_Earth_Is_Recovered_For_Credits()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        game.StartCareer();
        game.Missions.Funds = 1e9;
        Assert.True(game.Launch("faucon"));
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var first = game.Vessel;
        var craft = Craft.Catalog().First(c => c.Id == "faucon").Craft;
        game.Site = null; // le suivant part en orbite : l'avion reste sur sa piste
        Assert.True(game.Launch(craft));
        Assert.Contains(first, game.Others);

        // Récupérer l'autre fusée (pas celle qu'on pilote) depuis la liste : crédits, elle quitte la partie.
        var funds = game.Missions.Funds;
        Assert.Equal(1.0, game.RecoveryFactor(first), 3);
        Assert.Equal("", game.Recover(first));
        output.WriteLine($"récupérée : +{game.Missions.Funds - funds:N0} crédits");
        Assert.True(game.Missions.Funds > funds);
        Assert.DoesNotContain(first, game.Others);

        // Pas récupérable en orbite ; le vaisseau actif posé, récupéré : on passe à l'autre, et il ne revient pas.
        var orbiter = game.Vessel;
        Assert.NotEqual("", game.RecoveryRefusal(orbiter));
        game.Site = LaunchSite.Find("kourou");
        Assert.True(game.Launch(craft));
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        var landed = game.Vessel;
        Assert.True(game.Recover());
        Assert.Same(orbiter, game.Vessel);
        Assert.True(game.Launch(craft));
        Assert.DoesNotContain(landed, game.Others);
        Assert.Contains(orbiter, game.Others);
    }
}
