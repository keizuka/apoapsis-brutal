namespace Apoapsis.Core;

/// <summary>
/// Où chercher les données du jeu (éphémérides, cordes AGC, relief, textures, modèles) :
/// d'abord un dossier <c>data</c> à côté de l'exécutable ou au-dessus (dépôt de dev,
/// archive complète), puis le paquet de données partagé entre les versions, téléchargé
/// au premier lancement dans <see cref="Shared"/>.
/// </summary>
public static class DataPaths
{
    /// <summary>
    /// Paquet de données partagé : $APOAPSIS_DONNEES, sinon
    /// $XDG_DATA_HOME/apoapsis-brutal/data (~/.local/share/apoapsis-brutal/data).
    /// </summary>
    public static string Shared
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("APOAPSIS_DONNEES");
            if (!string.IsNullOrWhiteSpace(env))
                return env;
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var root = string.IsNullOrWhiteSpace(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
                : xdg;
            return Path.Combine(root, "apoapsis-brutal", "data");
        }
    }

    /// <summary>Dossiers <c>data</c> candidats, du plus proche de l'exécutable au paquet partagé.</summary>
    public static IEnumerable<string> Roots()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "data");
        yield return Shared;
    }
}
