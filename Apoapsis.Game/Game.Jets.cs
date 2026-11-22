using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Réacteurs du vaisseau piloté : avertissement quand ils s'éteignent faute d'air, bascule des moteurs combinés.</summary>
public sealed partial class Game
{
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
