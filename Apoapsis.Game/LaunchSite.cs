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

    /// <summary>Aéroport : cap vrai de sa piste (°, 0 = nord) ; null pour un site de lancement (pas de tir).</summary>
    public double? RunwayHeading { get; init; }

    public bool IsAirport => RunwayHeading is not null;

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

    /// <summary>
    /// Aéroports réels (Terre) : une piste à l'emplacement et au cap de la principale, avec son balisage, ses feux
    /// d'approche, une aire, un hangar, une tour et une aérogare. Départ des avions du hangar, retour au pilote
    /// automatique (piste la plus proche).
    /// </summary>
    public static readonly LaunchSite[] Airports =
    [
        new("lfpg", "Paris-Charles-de-Gaulle (LFPG)", "earth", 49.0128, 2.5500) { RunwayHeading = 86.0 },
        new("lfbo", "Toulouse-Blagnac (LFBO)", "earth", 43.6290, 1.3678) { RunwayHeading = 143.0 },
        new("lfml", "Marseille-Provence (LFML)", "earth", 43.4367, 5.2150) { RunwayHeading = 135.0 },
        new("soca", "Cayenne-Félix-Éboué (SOCA)", "earth", 4.8198, -52.3600) { RunwayHeading = 80.0 },
        new("egll", "Londres-Heathrow (EGLL)", "earth", 51.4775, -0.4614) { RunwayHeading = 90.0 },
        new("eddf", "Francfort (EDDF)", "earth", 50.0333, 8.5706) { RunwayHeading = 69.0 },
        new("kjfk", "New York-JFK (KJFK)", "earth", 40.6413, -73.7781) { RunwayHeading = 121.0 },
        new("klax", "Los Angeles (KLAX)", "earth", 33.9425, -118.4081) { RunwayHeading = 83.0 },
        new("kedw", "Edwards (KEDW)", "earth", 34.9054, -117.8839) { RunwayHeading = 49.0 },
        new("ksla", "Shuttle Landing Facility (Kennedy)", "earth", 28.6150, -80.6945) { RunwayHeading = 150.0 },
        new("rjtt", "Tokyo-Haneda (RJTT)", "earth", 35.5494, 139.7798) { RunwayHeading = 157.0 },
        new("omdb", "Dubaï (OMDB)", "earth", 25.2532, 55.3657) { RunwayHeading = 121.0 },
        new("wsss", "Singapour-Changi (WSSS)", "earth", 1.3644, 103.9915) { RunwayHeading = 23.0 },
        new("yssy", "Sydney (YSSY)", "earth", -33.9461, 151.1772) { RunwayHeading = 155.0 },
        new("sbgr", "São Paulo-Guarulhos (SBGR)", "earth", -23.4356, -46.4731) { RunwayHeading = 95.0 },
        new("faor", "Johannesburg (FAOR)", "earth", -26.1367, 28.2411) { RunwayHeading = 34.0 },
        new("bikf", "Keflavík (BIKF)", "earth", 63.9850, -22.6056) { RunwayHeading = 14.0 },
        new("uuee", "Moscou-Cheremetievo (UUEE)", "earth", 55.9726, 37.4146) { RunwayHeading = 69.0 },
    ];

    /// <summary>Sites de lancement et aéroports.</summary>
    public static IEnumerable<LaunchSite> Everywhere => All.Concat(Airports);

    public static LaunchSite? Find(string idOrName) =>
        Everywhere.FirstOrDefault(s => string.Equals(s.Id, idOrName, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(s.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Verticale du site dans le repère du corps (convention du relief : longitude = atan2(−z, x)).</summary>
    public DVec3 BodyDirection()
    {
        var lat = LatDeg * Math.PI / 180.0;
        var lon = LonDeg * Math.PI / 180.0;
        return new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
    }
}
