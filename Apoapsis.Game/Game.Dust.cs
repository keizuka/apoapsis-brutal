using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Poussière de Mars : elle se dépose sur les panneaux solaires des modules posés (un peu chaque
/// jour, beaucoup pendant une tempête) et leur coupe jusqu'à 90 % du courant ; un astronaute à
/// pied à moins de 20 m les nettoie. Pendant une tempête, les rovers roulent au ralenti.
/// </summary>
public sealed partial class Game
{
    /// <summary>Poussière sur les panneaux (0 propre, 0,9 au plus), par vaisseau.</summary>
    public Dictionary<string, double> PanelDust { get; } = [];

    /// <summary>Dépôt de poussière par heure : par beau temps, au plus fort d'une tempête.</summary>
    public const double DustPerHour = 0.0015, StormDustPerHour = 0.03;

    /// <summary>Corps où la poussière vole (atmosphère ténue et sol poussiéreux : Mars).</summary>
    public static bool Dusty(CelestialBody body) => body.Id == "mars";

    /// <summary>Vitesse permise aux rovers : jusqu'à 60 % de moins dans une tempête (visibilité).</summary>
    public double StormSpeedFactor(CelestialBody body) => 0.4 + 0.6 * StormAt(body, System.Ut);

    private void UpdateDust(double delta)
    {
        foreach (var v in Fleet())
        {
            if (!v.Landed || !Dusty(v.RefBody) || !v.Parts.Any(p => p.Module<SolarModule>() is not null))
                continue;
            var rate = DustPerHour + StormDustPerHour * (NoEvents ? 0.0 : DustLevel(v.RefBody, System.Ut));
            var before = PanelDust.GetValueOrDefault(v.Id);
            var dust = Math.Min(0.9, before + rate * delta / 3600.0);
            PanelDust[v.Id] = dust;
            if (before < 0.5 && dust >= 0.5)
                Log($"Panneaux de {v.Name} couverts de poussière ({dust * 100.0:0} %) : nettoyage à pied.");
        }
        // Rover conduit pendant une tempête : la vitesse de pointe baisse.
        Vessel.DriveSpeedFactor = Vessel.Landed || Vessel.GroundedWheels > 0 ? StormSpeedFactor(Vessel.RefBody) : 1.0;
    }

    /// <summary>Modules aux panneaux poussiéreux (plus de 5 %) à portée de l'astronaute à pied.</summary>
    public IEnumerable<(Vessel Vessel, double Dust)> DustyPanels()
    {
        if (!IsEva)
            yield break;
        foreach (var v in Others.Where(o => o.RefBody == Vessel.RefBody && PanelDust.GetValueOrDefault(o.Id) > 0.05))
            if ((v.Position - Vessel.Position).Length() <= RepairRange + v.BoundingRadius)
                yield return (v, PanelDust[v.Id]);
    }

    /// <summary>Nettoie les panneaux d'un module proche ; "" ou la raison du refus.</summary>
    public string CleanPanels(Vessel v)
    {
        if (!DustyPanels().Any(d => d.Vessel == v))
            return "Approche-toi à pied des panneaux (20 m).";
        PanelDust[v.Id] = 0.0;
        Log($"Panneaux de {v.Name} nettoyés");
        return "";
    }
}
