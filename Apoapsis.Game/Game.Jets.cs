using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Réacteurs du vaisseau piloté : avertissement quand ils s'éteignent faute d'air, bascule des moteurs combinés ;
/// plein de kérosène à l'arrêt sur une piste (aéroport ou centre spatial).
/// </summary>
public sealed partial class Game
{
    /// <summary>Débit de la pompe (kg/s) et prix du kérosène (crédits par kg, en carrière).</summary>
    public const double RefuelRate = 60.0, KerosenePrice = 2.0;

    /// <summary>Plein en cours (vaisseau ravitaillé).</summary>
    public Vessel? Refueling { get; private set; }

    private IEnumerable<TankModule> KeroseneTanks(Vessel v) =>
        v.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>().Where(t => t.Fuel == TankModule.Kerosene);

    /// <summary>Kérosène qui manque au vaisseau piloté (kg).</summary>
    public double KeroseneMissing => KeroseneTanks(Vessel).Sum(t => Math.Max(t.Capacity - t.Amount, 0.0));

    /// <summary>Le vaisseau piloté est arrêté sur une piste (ou tout près), avec des réservoirs de kérosène à remplir.</summary>
    public bool CanRefuel
    {
        get
        {
            var v = Vessel;
            if (!v.Landed || KeroseneMissing < 1.0 || (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length() > 1.0)
                return false;
            var up = v.Position.Normalized();
            return Runways(v.RefBody).Any(r =>
            {
                var axis = (r.Axis - up * r.Axis.Dot(up)).Normalized();
                var center = r.Threshold + axis * (LaunchComplex.RunwayHalfLength - 250.0);
                var d = v.Position - center;
                d -= up * d.Dot(up);
                return Math.Abs(d.Dot(axis)) < LaunchComplex.RunwayHalfLength + 300.0 && Math.Abs(d.Dot(axis.Cross(up))) < 400.0;
            });
        }
    }

    /// <summary>Lance (ou arrête) le plein du vaisseau piloté ; "" ou la raison du refus.</summary>
    public string ToggleRefuel()
    {
        if (Refueling is not null)
        {
            Refueling = null;
            Log("Plein interrompu");
            return "";
        }
        if (!CanRefuel)
            return "Plein possible à l'arrêt sur une piste, réservoirs de kérosène pas pleins.";
        if (Career && Missions.Funds < KerosenePrice)
            return "Pas assez de crédits.";
        Refueling = Vessel;
        Log($"Plein de kérosène : {KeroseneMissing:0} kg à pomper");
        return "";
    }

    /// <summary>Pompe le kérosène (débit <see cref="RefuelRate"/>) ; s'arrête plein, si le vaisseau bouge ou faute de crédits.</summary>
    private void UpdateRefuel(double dt)
    {
        if (Refueling is not { } v)
            return;
        if (v != Vessel || !CanRefuel)
        {
            Refueling = null;
            if (v == Vessel && KeroseneMissing < 1.0)
                Log("Plein fait");
            return;
        }
        var budget = RefuelRate * dt;
        if (Career)
            budget = Math.Min(budget, Missions.Funds / KerosenePrice);
        var pumped = 0.0;
        foreach (var tank in KeroseneTanks(v))
        {
            var add = Math.Min(Math.Max(tank.Capacity - tank.Amount, 0.0), budget - pumped);
            tank.Amount += add;
            pumped += add;
        }
        if (Career)
            Missions.Funds -= pumped * KerosenePrice;
        if (pumped <= 0.0)
            Refueling = null;
    }

    private bool _jetsStarved;
    private bool? _combinedRocket;

    /// <summary>Prévient une fois quand les réacteurs allumés du vaisseau piloté s'éteignent faute d'air (vide, Lune, Mars, haute altitude).</summary>
    private void WarnJetsWithoutAir()
    {
        var jets = Vessel.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().Where(e => e.AirBreathing && !e.Combined && e.Active).ToList();
        var starved = jets.Count > 0 && Vessel.Throttle > 0.0 && jets.All(e => e.NoAir);
        if (starved && !_jetsStarved)
            Log(Vessel.AirHasOxygen
                ? "Réacteurs éteints : air trop rare (plafond vers 26 km). Il faut un moteur-fusée pour monter plus haut."
                : "Réacteurs éteints : pas d'oxygène ici. Il faut un moteur-fusée.");
        _jetsStarved = starved;

        var combined = Vessel.Parts.Select(p => p.Module<EngineModule>()).OfType<EngineModule>().Where(e => e.Combined && e.Active).ToList();
        bool? rocket = combined.Count > 0 ? combined.Any(e => !e.AirBreathing) : null;
        if (rocket is { } now && _combinedRocket is { } before && now != before)
            Log(now ? "Moteurs combinés : passage en mode fusée (l'air ne suffit plus)" : "Moteurs combinés : retour en mode réacteur");
        _combinedRocket = rocket;
    }
}
