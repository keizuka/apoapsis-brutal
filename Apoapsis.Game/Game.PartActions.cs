using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Actions du menu de la pièce (clic droit) : larguer, ouvrir le parachute.</summary>
public sealed partial class Game
{
    /// <summary>Déclenche la pièce du vaisseau actif hors étagement ; renvoie le message.</summary>
    public string FirePart(Part p)
    {
        var v = Vessel;
        if (!v.Parts.Contains(p) || v.Crashed)
            return "";
        if (p.Module<FairingModule>() is { Deployed: false, Half: 0 } fairing)
        {
            Debris.AddRange(v.Jettison(p, fairing));
            v.Rebuild();
            return "Coiffe larguée";
        }
        if (p.Module<DecouplerModule>() is { Fired: false } dec)
        {
            dec.Fired = true;
            if (v.Decouple(p, dec.Impulse) is { } debris)
                Debris.Add(debris);
            v.Rebuild();
            if (Debris.Count > 12)
                Debris.RemoveAt(0);
            return "Découpleur largué";
        }
        if (p.Module<ParachuteModule>() is { State: ParachuteState.Stowed } chute)
        {
            chute.OnStage();
            return "Parachute armé";
        }
        return "";
    }
}
