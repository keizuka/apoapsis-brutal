namespace Apoapsis.Core;

/// <summary>
/// Voie ferrée entre deux gares posées : vaisseaux et pièces « gare » de chaque bout, leurs
/// positions dans le repère du corps à la pose (la voie suit l'arc de grand cercle entre les
/// deux, posée sur le relief) et sa longueur.
/// </summary>
public sealed record Track(string Id, string Body, string A, int PartA, DVec3 EndA, string B, int PartB, DVec3 EndB)
{
    /// <summary>Longueur (m) : arc entre les deux bouts, au rayon moyen.</summary>
    public double Length
    {
        get
        {
            var angle = Math.Acos(Math.Clamp(EndA.Normalized().Dot(EndB.Normalized()), -1.0, 1.0));
            return angle * (EndA.Length() + EndB.Length()) * 0.5;
        }
    }

    /// <summary>L'autre bout de la voie (identifiant du vaisseau-gare).</summary>
    public string Other(string station) => station == A ? B : A;
}

/// <summary>Locomotive : vitesse de pointe (m/s) et accélération (m/s²) d'un train sur la voie.</summary>
public sealed class TrainModule : PartModule
{
    public override string Type => "train";
    public double MaxSpeed = 20.0;
    public double Acceleration = 0.5;
    public override PartModule Clone() => (TrainModule)MemberwiseClone();
}

/// <summary>Réseau ferré : chemins de gare à gare par les voies.</summary>
public static class RailNetwork
{
    /// <summary>Portée d'une voie (m).</summary>
    public const double MaxLength = 50_000.0;

    /// <summary>Matériaux par mètre de voie (kg), en carrière.</summary>
    public const double CostPerMeter = 20.0;

    /// <summary>Voies à suivre pour aller d'une gare à une autre (le plus court en longueur), null sans chemin.</summary>
    public static List<Track>? Path(IReadOnlyList<Track> tracks, string from, string to)
    {
        if (from == to)
            return [];
        var dist = new Dictionary<string, double> { [from] = 0.0 };
        var via = new Dictionary<string, Track>();
        var open = new PriorityQueue<string, double>();
        open.Enqueue(from, 0.0);
        while (open.TryDequeue(out var station, out var d))
        {
            if (station == to)
                break;
            if (d > dist[station])
                continue;
            foreach (var t in tracks.Where(t => t.A == station || t.B == station))
            {
                var next = t.Other(station);
                var nd = d + t.Length;
                if (nd < dist.GetValueOrDefault(next, double.PositiveInfinity))
                {
                    dist[next] = nd;
                    via[next] = t;
                    open.Enqueue(next, nd);
                }
            }
        }
        if (!via.ContainsKey(to))
            return null;
        var path = new List<Track>();
        for (var s = to; s != from; s = via[s].Other(s))
            path.Add(via[s]);
        path.Reverse();
        return path;
    }
}
