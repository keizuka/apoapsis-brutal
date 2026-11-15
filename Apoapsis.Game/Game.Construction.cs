using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Chantiers : un module ou une gare construit dans une colonie sort d'abord en échafaudage, puis
/// monte de bas en haut (20 s de jeu par tonne, 1 à 10 min ; quatre fois plus vite en bac à sable
/// sans coût). Tant que le chantier dure, ses machines ne tournent pas (hors des réseaux).
/// </summary>
public sealed partial class Game
{
    /// <summary>Chantiers en cours : début et durée (s de jeu), par vaisseau.</summary>
    public Dictionary<string, (double Start, double Duration)> Worksites { get; } = [];

    /// <summary>Ouvre le chantier d'un vaisseau posé (durée selon sa masse).</summary>
    public void StartWorksite(Vessel v)
    {
        var duration = Math.Clamp(v.Mass / 1000.0 * 20.0, 60.0, 600.0);
        if (!PaysColonies)
            duration *= 0.25;
        Worksites[v.Id] = (System.Ut, duration);
    }

    /// <summary>Avancement du chantier (0 à 1) ; 1 si le vaisseau n'est pas en chantier.</summary>
    public double BuildProgress(Vessel v) =>
        Worksites.TryGetValue(v.Id, out var w) ? Math.Clamp((System.Ut - w.Start) / w.Duration, 0.0, 1.0) : 1.0;

    public bool UnderConstruction(Vessel v) => Worksites.ContainsKey(v.Id);

    private void UpdateWorksites()
    {
        foreach (var (id, w) in Worksites.ToList())
            if (System.Ut >= w.Start + w.Duration)
            {
                Worksites.Remove(id);
                if (VesselById(id) is { } v)
                    Log($"Construction terminée : {v.Name}");
            }
    }

    private readonly Dictionary<string, (int Step, PartModel Built, PartModel Scaffold)> _worksiteModels = [];

    /// <summary>Dessine un vaisseau en chantier : la partie montée (par pas de 5 %) et l'échafaudage.</summary>
    private void AppendWorksite(Apoapsis.Render.SceneView scene, Vessel v, DVec3 abs, DVec3 camPos)
    {
        var up = v.Attitude.Conjugate().Rotate(v.Position.Normalized());
        var step = (int)Math.Floor(BuildProgress(v) * 20.0);
        if (!_worksiteModels.TryGetValue(v.Id, out var cached) || cached.Step != step)
        {
            var scaffold = cached.Scaffold ?? PartModel.Scaffold(v, up);
            cached = (step, PartModel.BuiltUpTo(v, up, Math.Max(step, 1) / 20.0), scaffold);
            _worksiteModels[v.Id] = cached;
        }
        VesselMesh.AddModel(scene, cached.Built, abs - camPos, v.Attitude);
        VesselMesh.AddModel(scene, cached.Scaffold, abs - camPos, v.Attitude);
        foreach (var gone in _worksiteModels.Keys.Where(k => !Worksites.ContainsKey(k)).ToList())
            _worksiteModels.Remove(gone);
    }
}
