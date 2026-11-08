using System.IO.Compression;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Paquet de données du jeu (≈ 365 Mo : modèles 3D, relief, textures, éphémérides,
/// cordes AGC), publié une fois à part (release <see cref="Tag"/>) plutôt que dans
/// chaque version : le jeu le télécharge au premier lancement dans
/// <see cref="DataPaths.Shared"/>, où toutes les versions le retrouvent. On change
/// <see cref="Version"/> quand les données changent : le jeu propose alors la mise à jour.
/// </summary>
public static class DataPack
{
    public const int Version = 26;
    public const string Repository = "keizuka/launcher";

    public static string Tag => $"apoapsis-brutal-donnees-v{Version}";
    public static string FileName => $"apoapsis-brutal-donnees-{Version}.zip";
    /// <summary>Adresse du paquet ($APOAPSIS_DONNEES_URL la remplace, pour tester avec un serveur local).</summary>
    public static string Url => Environment.GetEnvironmentVariable("APOAPSIS_DONNEES_URL") is { Length: > 0 } url
        ? url
        : $"https://github.com/{Repository}/releases/download/{Tag}/{FileName}";

    private static string VersionFile => Path.Combine(DataPaths.Shared, ".version");

    /// <summary>Données présentes : dossier data local (dev, archive complète) ou paquet partagé à jour.</summary>
    public static bool Installed => LocalData || SharedUpToDate;

    private static bool SharedUpToDate =>
        File.Exists(VersionFile) && File.ReadAllText(VersionFile).Trim() == Version.ToString();

    private static bool LocalData =>
        DataPaths.Roots().Where(r => r != DataPaths.Shared).Any(r => Directory.Exists(Path.Combine(r, "spice")));

    /// <summary>Un paquet plus ancien est installé (mise à jour plutôt que premier téléchargement).</summary>
    public static bool Outdated => !Installed && File.Exists(VersionFile);

    // État du téléchargement, lu par l'interface.
    public static bool Busy { get; private set; }
    public static bool Done { get; private set; }
    public static string? Error { get; private set; }
    public static long Received { get; private set; }
    public static long Total { get; private set; }

    /// <summary>Télécharge et installe le paquet en arrière-plan (sans effet s'il est déjà en cours).</summary>
    public static void StartDownload()
    {
        if (Busy)
            return;
        (Busy, Done, Error, Received, Total) = (true, false, null, 0, 0);
        _ = Task.Run(async () =>
        {
            try
            {
                await Install();
                Done = true;
            }
            catch (Exception e)
            {
                Error = e.Message;
            }
            finally
            {
                Busy = false;
            }
        });
    }

    private static async Task Install()
    {
        var target = DataPaths.Shared;
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var archive = Path.Combine(parent, FileName + ".part");
        var staging = target + ".nouveau";

        using (var http = new HttpClient { Timeout = TimeSpan.FromHours(2) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("apoapsis-brutal");
            using var response = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            Total = response.Content.Headers.ContentLength ?? 0;
            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = File.Create(archive);
            var buffer = new byte[1 << 20];
            int n;
            while ((n = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n));
                Received += n;
            }
        }

        // Extraction à côté, puis échange : une installation interrompue ne laisse rien de bancal.
        if (Directory.Exists(staging))
            Directory.Delete(staging, true);
        ZipFile.ExtractToDirectory(archive, staging);
        File.WriteAllText(Path.Combine(staging, ".version"), Version.ToString());
        if (Directory.Exists(target))
            Directory.Delete(target, true);
        Directory.Move(staging, target);
        File.Delete(archive);
    }
}
