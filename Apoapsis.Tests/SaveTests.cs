using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Sauvegarde de partie : tout revient à l'identique après un aller-retour JSON.</summary>
public class SaveTests
{
    [Fact]
    public void Game_Round_Trips_Through_A_Save_File()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        game.Launch("aurore");
        for (var t = 0.0; t < 1.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);

        // État riche : station à côté (cible), ergols entamés, nœud de manœuvre.
        var station = game.SpawnStation(distance: 120.0)!;
        var tank = game.Vessel.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().First();
        tank.Amount *= 0.37;
        game.Vessel.Rebuild(); // masse à jour avant la comparaison
        game.Maneuvers.Nodes.Add(new ManeuverNode { Ut = game.System.Ut + 900.0, Dv = new DVec3(12.5, -3.0, 1.25) });

        var path = Path.Combine(Path.GetTempPath(), $"apoapsis-test-{Guid.NewGuid():N}.json");
        try
        {
            game.Save(path);
            var loaded = new Apoapsis.Game.Game();
            Assert.True(loaded.Load(path));

            var a = game.Vessel;
            var b = loaded.Vessel;
            Assert.Equal(game.System.Ut, loaded.System.Ut, 6);
            Assert.Equal("kourou", loaded.Site?.Id);
            Assert.Equal(a.Parts.Count, b.Parts.Count);
            Assert.True((a.Position - b.Position).Length() < 1e-6);
            Assert.True((a.Velocity - b.Velocity).Length() < 1e-9);
            Assert.True(Math.Abs(a.Attitude.W - b.Attitude.W) < 1e-9);
            Assert.Equal(a.Mass, b.Mass, 6);
            Assert.Equal(a.CurrentStage, b.CurrentStage);
            Assert.Equal(a.Landed, b.Landed);
            for (var i = 0; i < a.Parts.Count; i++)
            {
                Assert.Equal(a.Parts[i].Id, b.Parts[i].Id);
                Assert.True((a.Parts[i].Position - b.Parts[i].Position).Length() < 1e-9);
                Assert.Equal(a.Parts.IndexOf(a.Parts[i].Parent!), b.Parts.IndexOf(b.Parts[i].Parent!));
            }
            Assert.Equal(tank.Amount, b.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().First().Amount, 6);

            Assert.Single(loaded.Others);
            Assert.Equal(station.Parts.Count, loaded.Others[0].Parts.Count);
            Assert.Same(loaded.Others[0], loaded.Target);
            Assert.Single(loaded.Maneuvers.Nodes);
            Assert.Equal(12.5, loaded.Maneuvers.Nodes[0].Dv.X, 9);

            // Le pas de tir de Kourou est rejoué : la fusée reste posée après chargement.
            for (var t = 0.0; t < 2.0; t += 1.0 / 50.0)
                loaded.Update(1.0 / 50.0);
            Assert.False(b.Crashed);
            Assert.True(b.Landed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Corrupted_Save_Leaves_The_Game_Untouched()
    {
        var game = new Apoapsis.Game.Game();
        var vessel = game.Vessel;
        var path = Path.Combine(Path.GetTempPath(), $"apoapsis-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ pas du json");
        try
        {
            Assert.False(game.Load(path));
            Assert.Same(vessel, game.Vessel);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Quick_Saves_Keep_The_Previous_Ones()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"apoapsis-rapide-{Guid.NewGuid():N}");
        try
        {
            var game = new Apoapsis.Game.Game();
            var times = new List<double>();
            for (var k = 0; k < 4; k++)
            {
                game.System.Ut += 100.0;
                times.Add(game.System.Ut);
                game.QuickSave(dir);
            }
            // Les trois plus récentes : rapide (4e), rapide-1 (3e), rapide-2 (2e).
            Assert.Equal(3, Directory.GetFiles(dir, "rapide*.json").Length);
            foreach (var (file, ut) in new[] { ("rapide.json", times[3]), ("rapide-1.json", times[2]), ("rapide-2.json", times[1]) })
            {
                var loaded = new Apoapsis.Game.Game();
                Assert.True(loaded.Load(Path.Combine(dir, file)));
                Assert.Equal(ut, loaded.System.Ut, 6);
            }
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Revert_Returns_To_The_Launch_Moment()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("aurore"));
        var ut = game.System.Ut;
        var start = game.Vessel.Position;
        var parts = game.Vessel.Parts.Count;

        // Décollage puis écrasement simulé : on remet l'état du lancement.
        game.Vessel.Throttle = 1.0;
        for (var t = 0.0; t < 5.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.True(game.RevertToLaunch());
        Assert.Equal(ut, game.System.Ut, 6);
        Assert.Equal(parts, game.Vessel.Parts.Count);
        Assert.True((game.Vessel.Position - start).Length() < 1e-3);
        Assert.Equal(0.0, game.Vessel.Throttle);

        // Atelier : même état, vue atelier, plan gardé.
        Assert.True(game.RevertToEditor());
        Assert.Equal(ViewMode.Vab, game.View);
        Assert.NotNull(game.Craft);
    }

    /// <summary>Trois générations de sauvegarde automatique, les plus anciennes effacées.</summary>
    [Fact]
    public void AutoSave_Keeps_Three_Generations()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        game.Launch("aurore");
        var dir = Path.Combine(Path.GetTempPath(), $"apoapsis-auto-{Guid.NewGuid():N}");
        try
        {
            for (var i = 0; i < 5; i++)
                game.AutoSave(dir);
            Assert.True(File.Exists(Path.Combine(dir, "auto.json")));
            Assert.True(File.Exists(Path.Combine(dir, "auto-1.json")));
            Assert.True(File.Exists(Path.Combine(dir, "auto-2.json")));
            Assert.Equal(3, Directory.GetFiles(dir, "auto*.json").Length);
            Assert.True(new Apoapsis.Game.Game().Load(Path.Combine(dir, "auto.json")));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    /// <summary>Une sauvegarde d'une version plus récente est refusée sans toucher la partie.</summary>
    [Fact]
    public void A_Newer_Save_Format_Is_Refused()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        game.Launch("aurore");
        var path = Path.Combine(Path.GetTempPath(), $"apoapsis-test-{Guid.NewGuid():N}.json");
        try
        {
            game.Save(path);
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            json["version"] = Apoapsis.Game.Game.SaveVersion + 1;
            File.WriteAllText(path, json.ToJsonString());

            var other = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
            other.Launch("aurore");
            var position = other.Vessel.Position;
            Assert.False(other.Load(path));
            Assert.Equal(position, other.Vessel.Position); // rien n'a bougé

            // Sauvegarde d'avant le champ : lue comme la version 1.
            json.Remove("version");
            File.WriteAllText(path, json.ToJsonString());
            Assert.True(new Apoapsis.Game.Game().Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
