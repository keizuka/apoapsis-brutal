using System.IO.Compression;
using System.Net;
using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>Le test change APOAPSIS_DONNEES pour tout le processus : aucun autre test ne
/// doit tourner en même temps (ils chargeraient les données du faux paquet, ou le
/// contraire).</summary>
[CollectionDefinition("Données exclusives", DisableParallelization = true)]
public class ExclusiveDataCollection;

/// <summary>Paquet de données : téléchargé, extrait dans le dossier partagé, versionné.</summary>
[Collection("Données exclusives")]
public class DataPackTests
{
    [Fact]
    public async Task Pack_Is_Downloaded_Extracted_And_Marked_With_Its_Version()
    {
        var root = Path.Combine(Path.GetTempPath(), "apoapsis-datapack-" + Guid.NewGuid().ToString("N"));
        var shared = Path.Combine(root, "data");
        Directory.CreateDirectory(root);

        // Petit paquet : un noyau SPICE factice et une texture.
        var zip = Path.Combine(root, "paquet.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(archive.CreateEntry("spice/naif0012.tls").Open()))
                w.Write("noyau");
            using (var w = new StreamWriter(archive.CreateEntry("moon/albedo.jpg").Open()))
                w.Write("image");
        }

        var port = Random.Shared.Next(40_000, 60_000);
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            var bytes = await File.ReadAllBytesAsync(zip);
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        });

        Environment.SetEnvironmentVariable("APOAPSIS_DONNEES", shared);
        Environment.SetEnvironmentVariable("APOAPSIS_DONNEES_URL", $"http://127.0.0.1:{port}/paquet.zip");
        try
        {
            Assert.Equal(shared, DataPaths.Shared);
            Assert.Equal(shared, DataPaths.Roots().Last());

            DataPack.StartDownload();
            for (var i = 0; i < 200 && DataPack.Busy; i++)
                await Task.Delay(50);
            Assert.Null(DataPack.Error);
            Assert.True(DataPack.Done);
            Assert.Equal(DataPack.Total, DataPack.Received);
            Assert.Equal("noyau", File.ReadAllText(Path.Combine(shared, "spice", "naif0012.tls")));
            Assert.Equal(DataPack.Version.ToString(), File.ReadAllText(Path.Combine(shared, ".version")));
            Assert.False(File.Exists(Path.Combine(root, DataPack.FileName + ".part")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("APOAPSIS_DONNEES", null);
            Environment.SetEnvironmentVariable("APOAPSIS_DONNEES_URL", null);
            Directory.Delete(root, true);
        }
    }
}
