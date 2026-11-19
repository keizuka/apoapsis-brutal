using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Gestion des vaisseaux de la partie : état de chacun (en orbite, posé, en vol), récupération
/// d'un vaisseau posé sur Terre (remboursé en carrière selon la distance au centre spatial le plus
/// proche), pas de tir encombré (ce qui y est, aire de lancement de secours à côté).
/// </summary>
public sealed partial class Game
{
    /// <summary>État d'un vaisseau pour la liste : posé, en orbite, en vol, épave ; et son altitude (m).</summary>
    public (string State, double Altitude) Status(Vessel v)
    {
        var altitude = v.Position.Length() - v.RefBody.Radius;
        if (v.Crashed)
            return ("épave", altitude);
        if (Trains.ContainsKey(v.Id))
            return ("sur la voie", altitude);
        if (v.Landed)
            return (v.RefBody.Id == "earth" && altitude < 5.0 && GroundFor(v.RefBody)?.Field.IsWater(BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position)) == true
                ? "amerri" : "posé", altitude);
        var orbit = v.OsculatingOrbit;
        var floor = v.RefBody.Radius + v.RefBody.WarpFloor();
        if (orbit.E >= 1.0)
            return ("trajectoire d'évasion", altitude);
        return (orbit.Periapsis() > floor ? "en orbite" : "en vol", altitude);
    }

    /// <summary>Facteur de distance de la récupération : 1 à moins de 5 km d'un site terrestre, 0,3 au-delà de 5 000 km.</summary>
    public double RecoveryFactor(Vessel v)
    {
        var here = BodyFrame.At(v.RefBody, System.Ut).ToBody(v.Position).Normalized();
        var nearest = LaunchSite.All.Where(s => s.BodyId == v.RefBody.Id)
            .Select(s => Math.Acos(Math.Clamp(here.Dot(s.BodyDirection()), -1.0, 1.0)) * v.RefBody.Radius)
            .DefaultIfEmpty(double.PositiveInfinity).Min();
        return nearest <= 5_000.0 ? 1.0 : Math.Max(0.3, 1.0 - 0.7 * (nearest - 5_000.0) / 5_000_000.0);
    }

    /// <summary>Choisit la cible (null : aucune).</summary>
    public void SetTarget(Vessel? v) => Target = v == Vessel ? null : v;

    /// <summary>On peut récupérer ce vaisseau : posé ou amerri sur Terre, intact, pas un train ni une gare. "" ou la raison.</summary>
    public string RecoveryRefusal(Vessel v)
    {
        if (v.RefBody.Id != "earth")
            return "Seul un vaisseau revenu sur Terre se récupère.";
        if (!v.Landed || v.Crashed)
            return "Le vaisseau doit être posé (ou amerri) et intact.";
        if (Trains.ContainsKey(v.Id) || StationPart(v) is not null)
            return "Les trains et les gares ne se récupèrent pas.";
        if (v.Owner is not null)
            return "C'est le vaisseau d'un autre joueur.";
        return "";
    }

    /// <summary>Distance de l'aire de lancement de secours au pas de tir (m).</summary>
    public const double AlternatePadDistance = 300.0;

    private readonly Dictionary<string, (DVec3 Direction, double Level)> _alternatePads = [];

    /// <summary>
    /// Aire de lancement de secours d'un site (repère du corps) : à <see cref="AlternatePadDistance"/> m du pas
    /// de tir, dans la direction la plus dégagée (ni vaisseau à 80 m, ni mer, ni bâtiment, relief le plus plat).
    /// </summary>
    public DVec3 AlternatePadDirection(LaunchSite site)
    {
        if (_alternatePads.TryGetValue(site.Id, out var known))
            return known.Direction;
        var body = System.GetBody(site.BodyId)!;
        var field = GroundFor(body)?.Field;
        var center = site.BodyDirection();
        var east = DVec3.UnitY.Cross(center);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = center.Cross(east);
        var frame = BodyFrame.At(body, System.Ut);
        var (best, bestScore) = (center, double.PositiveInfinity);
        for (var k = 0; k < 16; k++)
        {
            var a = k * Math.PI / 8.0;
            var dir = (center + (east * Math.Cos(a) + north * Math.Sin(a)) * (AlternatePadDistance / body.Radius)).Normalized();
            if (field is not null && (field.IsWater(dir * body.Radius) ||
                                      field.GroundDistance(dir * (field.Radius + field.Height(dir) + 6.0)) < 5.0))
                continue; // mer, ou ouvrage du centre spatial
            var crowded = new[] { Vessel }.Concat(Others).Any(o => o.RefBody == body
                && (frame.ToBody(o.Position).Normalized() - dir).Length() * body.Radius < 80.0 + o.BoundingRadius);
            if (crowded)
                continue;
            // Relief : écart de hauteur sur 40 m autour.
            var rough = 0.0;
            if (field is not null)
            {
                var h = field.Height(dir);
                for (var j = 0; j < 4; j++)
                {
                    var b = j * Math.PI / 2.0;
                    var probe = (dir + (east * Math.Cos(b) + north * Math.Sin(b)) * (40.0 / body.Radius)).Normalized();
                    rough = Math.Max(rough, Math.Abs(field.Height(probe) - h));
                }
            }
            if (rough < bestScore)
                (best, bestScore) = (dir, rough);
        }
        return best;
    }

    /// <summary>Aire de secours aplanie (la première fois) : direction et altitude du plateau.</summary>
    private (DVec3 Direction, double Level) AlternatePad(LaunchSite site)
    {
        if (_alternatePads.TryGetValue(site.Id, out var known))
            return known;
        var dir = AlternatePadDirection(site);
        var body = System.GetBody(site.BodyId)!;
        var level = GroundFor(body) is { } ground ? ground.Field.FlattenPad(dir, PadRadius) : 0.0;
        return _alternatePads[site.Id] = (dir, level);
    }

    /// <summary>
    /// Vaisseaux qui encombrent le départ du plan <paramref name="craft"/> au site choisi (pas de tir, ou aire de
    /// secours) : ils seraient retirés au lancement. Vide pour un départ en orbite.
    /// </summary>
    public List<Vessel> LaunchObstacles(Craft craft, bool alternatePad = false)
    {
        if (Site is not { } site || craft.Editor == "hangar" || System.GetBody(site.BodyId) is not { } body)
            return [];
        var probe = Vessel.FromCraft(craft, Catalog);
        if (probe is null)
            return [];
        var dir = alternatePad ? AlternatePadDirection(site) : site.BodyDirection();
        var frame = BodyFrame.At(body, System.Ut);
        var height = probe.BoundingRadius;
        return [.. new[] { Vessel }.Concat(Others).Concat(Debris).Where(o => o.RefBody == body && o != _recovered
            && (frame.ToBody(o.Position).Normalized() - dir).Length() * body.Radius < o.BoundingRadius + probe.BoundingRadius + 2.0
            && Math.Abs(o.Position.Length() - body.Radius - (GroundFor(body)?.Field.Height(dir) ?? 0.0)) < height * 2.0 + 30.0)];
    }
}
