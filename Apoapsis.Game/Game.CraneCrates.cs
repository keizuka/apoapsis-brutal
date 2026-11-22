using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Grue du rover et caisses : la grue prend une caisse posée au sol sous son crochet (à portée), la porte suspendue
/// sous le crochet pendant que le rover roule, et la repose au sol sous le crochet, où un astronaute peut la reprendre.
/// </summary>
public sealed partial class Game
{
    /// <summary>Caisse suspendue à la grue d'un rover (identifiant du rover → caisse).</summary>
    public Dictionary<string, GroundCrate> HookedCrates { get; } = [];

    /// <summary>Caisses posées à portée du crochet de la grue de <paramref name="rover"/> (et sa distance horizontale).</summary>
    public IEnumerable<(GroundCrate Crate, double Distance)> CrateCandidates(Vessel rover)
    {
        if (CraneOf(rover) is not { } crane || LoadOf(rover) is not null || HookedCrates.ContainsKey(rover.Id))
            yield break;
        var hook = HookPosition(rover, crane.Index, crane.Crane);
        var frame = BodyFrame.At(rover.RefBody, System.Ut);
        var up = hook.Normalized();
        foreach (var g in GroundCrates.Where(g => g.Body == rover.RefBody.Id))
        {
            var d = frame.ToInertial(g.At) - hook;
            var horizontal = (d - up * d.Dot(up)).Length();
            if (horizontal <= crane.Crane.Reach)
                yield return (g, horizontal);
        }
    }

    /// <summary>Accroche une caisse posée à la grue ; "" ou la raison du refus.</summary>
    public string HookCrate(Vessel rover, GroundCrate crate)
    {
        if (!CrateCandidates(rover).Any(c => c.Crate == crate))
            return "Caisse hors de portée du crochet.";
        GroundCrates.Remove(crate);
        HookedCrates[rover.Id] = crate;
        rover.CarriedMass += crate.Amount;
        rover.Rebuild();
        Log($"Grue : caisse de {Resources.Label(crate.Resource).ToLowerInvariant()} accrochée");
        return "";
    }

    /// <summary>Repose au sol, sous le crochet, la caisse suspendue ; "" ou la raison du refus.</summary>
    public string ReleaseCrate(Vessel rover)
    {
        if (!HookedCrates.Remove(rover.Id, out var crate) || CraneOf(rover) is not { } crane)
            return "La grue ne porte pas de caisse.";
        var hook = HookPosition(rover, crane.Index, crane.Crane);
        var frame = BodyFrame.At(rover.RefBody, System.Ut);
        var up = hook.Normalized();
        var ground = GroundFor(rover.RefBody) is { } g ? g.Field.Radius + g.Field.Height(frame.ToBody(up)) : rover.RefBody.Radius;
        GroundCrates.Add(crate with { At = frame.ToBody(up * ground) });
        rover.CarriedMass = Math.Max(0.0, rover.CarriedMass - crate.Amount);
        rover.Rebuild();
        Log($"Grue : caisse de {Resources.Label(crate.Resource).ToLowerInvariant()} déposée");
        return "";
    }

    /// <summary>Caisses suspendues aux grues : sous le crochet, au bout du câble.</summary>
    private void AppendHookedCrates(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        foreach (var (roverId, crate) in HookedCrates)
        {
            if (VesselById(roverId) is not { } rover || CraneOf(rover) is not { } crane)
                continue;
            var hook = HookPosition(rover, crane.Index, crane.Crane);
            var up = hook.Normalized();
            var abs = System.AbsolutePosition(rover.RefBody, ut) + hook - up * 1.2;
            VesselMesh.AddModel(scene, PartModel.CargoCrate(crate.Resource), abs - camPos, DQuat.FromTo(DVec3.UnitY, up).Normalized());
        }
    }
}
