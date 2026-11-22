namespace Apoapsis.Core;

/// <summary>
/// Vent des atmosphères (Terre, Mars) : un vent moyen dont la direction et la force changent lentement d'un jour
/// à l'autre, qui forcit avec l'altitude (couche limite près du sol, courant-jet vers 10 km sur Terre), et des
/// rafales près du sol. Déterministe (fonction de la position, de l'altitude et du temps), sans état.
/// </summary>
public static class Wind
{
    /// <summary>Vent coupé (tests qui demandent un air calme, captures).</summary>
    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("APOAPSIS_VENT") != "0";

    /// <summary>Vent moyen au sol (m/s à 10 m) et au courant-jet, par astre ; (0, 0) : pas de vent.</summary>
    private static (double Ground, double Jet, double JetHeight) Profile(string bodyId) => bodyId switch
    {
        "earth" => (5.0, 35.0, 10_500.0),
        "mars" => (7.0, 25.0, 20_000.0),
        _ => (0.0, 0.0, 0.0),
    };

    /// <summary>
    /// Vent (m/s, repère inertiel, à ajouter à la vitesse de l'air qui tourne avec l'astre) au point
    /// <paramref name="position"/> (relatif au centre de l'astre), à <paramref name="altitude"/> m, à l'instant
    /// <paramref name="ut"/>.
    /// </summary>
    public static DVec3 At(CelestialBody body, DVec3 position, double altitude, double ut)
    {
        var (ground, jet, jetHeight) = Profile(body.Id);
        if (!Enabled || ground <= 0.0 || body.Atmosphere is not { } air || altitude > air.Height * 0.5)
            return DVec3.Zero;
        var h = Math.Max(altitude, 1.0);

        // Le temps qu'il fait : force et direction qui dérivent sur quelques jours.
        var day = ut / 86_400.0;
        var strength = 0.55 + 0.45 * Math.Sin(day * 0.9 + 1.3) * Math.Sin(day * 0.37 + 0.4) + 0.2 * Math.Sin(day * 2.1);
        var direction = 4.2 + 1.1 * Math.Sin(day * 0.45) + 0.6 * Math.Sin(day * 1.7 + 2.0); // d'où il vient, rad depuis le nord

        // Profil : couche limite (loi en puissance) jusqu'à 1 km, montée vers le courant-jet, puis il retombe.
        var speed = h < 1000.0
            ? ground * Math.Pow(h / 10.0, 0.14)
            : h < jetHeight
                ? ground * Math.Pow(100.0, 0.14) + (jet - ground * Math.Pow(100.0, 0.14)) * (h - 1000.0) / (jetHeight - 1000.0)
                : jet * Math.Exp(-(h - jetHeight) / 12_000.0);
        speed *= Math.Max(strength, 0.1);
        // Le vent tourne un peu avec l'altitude (spirale d'Ekman).
        direction += 0.35 * Math.Min(h / 1000.0, 1.0);

        // Rafales près du sol (sous 400 m) : quelques sinusoïdes de périodes différentes.
        var gust = 0.0;
        if (h < 400.0)
        {
            var t = ut;
            gust = (0.5 * Math.Sin(t * 0.83) + 0.3 * Math.Sin(t * 2.1 + 1.0) + 0.2 * Math.Sin(t * 5.3 + 2.0)) * 0.3 * (1.0 - h / 400.0);
        }

        var up = position.Normalized();
        var north = DVec3.UnitY - up * DVec3.UnitY.Dot(up);
        north = north.LengthSquared() > 1e-9 ? north.Normalized() : up.AnyPerpendicular().Normalized();
        var east = north.Cross(up);
        // Il souffle vers l'opposé d'où il vient.
        var toward = -(north * Math.Cos(direction) + east * Math.Sin(direction));
        return toward * (speed * (1.0 + gust));
    }

    /// <summary>D'où vient le vent (°, 0 = nord) et sa force (m/s), pour l'affichage.</summary>
    public static (double From, double Speed) Describe(DVec3 wind, DVec3 position)
    {
        var up = position.Normalized();
        var north = DVec3.UnitY - up * DVec3.UnitY.Dot(up);
        north = north.LengthSquared() > 1e-9 ? north.Normalized() : up.AnyPerpendicular().Normalized();
        var east = north.Cross(up);
        var from = -wind;
        return ((Math.Atan2(from.Dot(east), from.Dot(north)) * 180.0 / Math.PI + 360.0) % 360.0, wind.Length());
    }
}
