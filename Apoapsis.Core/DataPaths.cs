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
    /// <see cref="UserData"/>/apoapsis-brutal/data (~/.local/share/apoapsis-brutal/data).
    /// </summary>
    public static string Shared
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("APOAPSIS_DONNEES");
            if (!string.IsNullOrWhiteSpace(env))
                return env;
            return Path.Combine(UserData, "apoapsis-brutal", "data");
        }
    }

    /// <summary>
    /// Données de l'utilisateur : $XDG_DATA_HOME, sinon ~/.local/share sous Linux,
    /// %LOCALAPPDATA% sous Windows.
    /// </summary>
    public static string UserData
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
                return xdg;
            return OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }
    }

    /// <summary>Réglages de l'utilisateur : $XDG_CONFIG_HOME, sinon ~/.config sous Linux, %APPDATA% sous Windows.</summary>
    public static string UserConfig
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdg))
                return xdg;
            return OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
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
