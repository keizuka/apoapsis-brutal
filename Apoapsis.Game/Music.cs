using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Choix du morceau (data/music/&lt;nom&gt;.ogg) selon la situation : menu, centre de
/// mission, puis en vol selon le corps autour duquel on se trouve.
/// </summary>
public static class Music
{
    public const string Menu = "main_music";
    public const string MissionControl = "mission_control";
    public const string Earth = "earth_to_space";
    public const string Moon = "space_to_moon";
    public const string DeepSpace = "deep_space";

    /// <summary>Au-delà de cette altitude au-dessus de la Terre, on est en route vers la Lune.</summary>
    public const double EarthNearSpaceM = 60_000e3;

    public static string? Track(Game game) => game.View switch
    {
        ViewMode.Menu => Menu,
        ViewMode.Flight or ViewMode.Map when game.ControlRoomPresence() > 0.5 => MissionControl,
        ViewMode.Vab => Menu,
        _ => game.Vessel is { } v ? ForVessel(v) : Menu,
    };

    public static string ForVessel(Vessel vessel) => vessel.RefBody?.Id switch
    {
        "earth" when vessel.AltitudeM < EarthNearSpaceM => Earth,
        "earth" or "moon" => Moon,
        _ => DeepSpace,
    };

    /// <summary>Fichier du morceau dans le premier dossier de données qui l'a, null sinon.</summary>
    public static string? PathOf(string track) =>
        DataPaths.Roots().Select(r => Path.Combine(r, "music", track + ".ogg")).FirstOrDefault(File.Exists);
}
