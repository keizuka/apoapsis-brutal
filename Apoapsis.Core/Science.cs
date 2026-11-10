namespace Apoapsis.Core;

/// <summary>Instrument scientifique (thermomètre, baromètre, magnétomètre, caméra).</summary>
public sealed class ScienceModule : PartModule
{
    public override string Type => "science";

    public string Instrument = "thermometre";

    public override PartModule Clone() => (ScienceModule)MemberwiseClone();
}

/// <summary>
/// Science à la manière de KSP : une mesure vaut par instrument, par corps et par
/// situation (au sol, en vol dans l'atmosphère, espace proche, espace lointain), une
/// seule fois. Les données restent à bord jusqu'à leur transmission (réseau d'antennes)
/// ou la récupération du vaisseau.
/// </summary>
public static class Science
{
    public static readonly string[] Instruments =
        ["thermometre", "barometre", "magnetometre", "camera", "spectrometre", "gravimetre", "sismometre"];

    public static string Label(string instrument) => instrument switch
    {
        "thermometre" => "Thermomètre",
        "barometre" => "Baromètre",
        "magnetometre" => "Magnétomètre",
        "camera" => "Caméra",
        "spectrometre" => "Spectromètre",
        "gravimetre" => "Gravimètre",
        "sismometre" => "Sismomètre",
        _ => instrument,
    };

    public static string SituationLabel(string situation) => situation switch
    {
        "sol" => "au sol",
        "vol" => "en vol (atmosphère)",
        "proche" => "espace proche",
        _ => "espace lointain",
    };

    /// <summary>Situation du vaisseau : sol, vol (dans l'atmosphère), proche (sous l'altitude de référence), loin.</summary>
    public static string Situation(Vessel v)
    {
        if (v.Landed)
            return "sol";
        var body = v.RefBody;
        var altitude = v.Position.Length() - body.Radius;
        if (body.HasAtmosphere && altitude < body.AtmoHeight)
            return "vol";
        var near = body.HasAtmosphere ? body.AtmoHeight * 4.0 : Math.Max(body.Radius * 0.15, 50_000.0);
        return altitude < near ? "proche" : "loin";
    }

    /// <summary>L'instrument mesure-t-il quelque chose ici ? (baromètre : atmosphère ; magnétomètre : espace).</summary>
    public static bool Works(string instrument, CelestialBody body, string situation) => instrument switch
    {
        "barometre" => body.HasAtmosphere && situation is "sol" or "vol",
        "magnetometre" => situation is "proche" or "loin",
        "gravimetre" => situation is "proche" or "loin",
        "sismometre" => situation is "sol",
        _ => true,
    };

    public static double BodyFactor(CelestialBody body) => body.Id switch
    {
        "earth" => 1.0,
        "moon" => 4.0,
        "mars" => 8.0,
        "sun" => 10.0,
        _ => 6.0,
    };

    public static double Value(string instrument, CelestialBody body, string situation)
    {
        var base_ = instrument switch
        {
            "thermometre" => 4.0,
            "barometre" => 6.0,
            "magnetometre" => 8.0,
            "spectrometre" => 7.0,
            "gravimetre" => 9.0,
            "sismometre" => 12.0,
            _ => 10.0,
        };
        var where = situation switch { "sol" => 1.5, "vol" => 1.0, "proche" => 1.2, _ => 0.8 };
        return Math.Round(base_ * where * BodyFactor(body), 1);
    }

    public static string Id(string instrument, CelestialBody body, string situation) => $"{instrument}@{body.Id}:{situation}";

    /// <summary>Valeur d'une mesure enregistrée d'après son identifiant.</summary>
    public static double ValueOf(string id, Func<string, CelestialBody?> body)
    {
        var at = id.IndexOf('@');
        var colon = id.LastIndexOf(':');
        if (at < 0 || colon < at || body(id[(at + 1)..colon]) is not { } b)
            return 0.0;
        return Value(id[..at], b, id[(colon + 1)..]);
    }
}
