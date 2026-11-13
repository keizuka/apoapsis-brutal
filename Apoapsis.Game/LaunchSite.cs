using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Site de lancement (données du jeu Godot, mods/core/mod.json) : le vaisseau part
/// posé debout sur un pas de tir aplani à cette latitude / longitude.
/// </summary>
public sealed record LaunchSite(string Id, string Name, string BodyId, double LatDeg, double LonDeg)
{
    /// <summary>Centre spatial d'un seul tenant posé sur ce site (data/models/centres/&lt;id&gt;),
    /// à la place du pas de tir et de la piste procéduraux ; null : complexe procédural.</summary>
    public string? Center { get; init; }

    public static readonly LaunchSite[] All =
    [
        new("kourou", "Centre spatial guyanais (Kourou)", "earth", 5.236, -52.775) { Center = "centre_principal" },
        new("canaveral", "Cap Canaveral (LC-39A)", "earth", 28.6082, -80.6041) { Center = "centre_principal" },
        new("baikonour", "Baïkonour (site 1)", "earth", 45.965, 63.305) { Center = "centre_principal" },
        new("vandenberg", "Vandenberg (SLC-4E)", "earth", 34.6321, -120.6106) { Center = "centre_principal" },
        new("starbase", "Starbase (Boca Chica)", "earth", 25.9972, -97.1566) { Center = "centre_principal" },
        new("wenchang", "Wenchang", "earth", 19.6145, 110.951) { Center = "centre_principal" },
        new("tanegashima", "Tanegashima (Yoshinobu)", "earth", 30.4009, 130.9749) { Center = "centre_principal" },
        new("sriharikota", "Satish Dhawan (Sriharikota)", "earth", 13.7199, 80.2304) { Center = "centre_principal" },
        new("tranquillite", "Mer de la Tranquillité (Apollo 11)", "moon", 0.674, 23.473),
        new("jezero", "Cratère Jezero (Mars)", "mars", 18.38, 77.58),
    ];

    public static LaunchSite? Find(string idOrName) =>
        All.FirstOrDefault(s => string.Equals(s.Id, idOrName, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(s.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Verticale du site dans le repère du corps (convention du relief : longitude = atan2(−z, x)).</summary>
    public DVec3 BodyDirection()
    {
        var lat = LatDeg * Math.PI / 180.0;
        var lon = LonDeg * Math.PI / 180.0;
        return new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
    }
}
