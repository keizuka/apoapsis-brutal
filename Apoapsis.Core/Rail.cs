namespace Apoapsis.Core;

/// <summary>
/// Voie ferrée entre deux gares posées : vaisseaux et pièces « gare » de chaque bout, leurs
/// positions dans le repère du corps à la pose (la voie suit l'arc de grand cercle entre les
/// deux, posée sur le relief) et sa longueur. <paramref name="Offset"/> : décalage latéral (m,
/// côté de la normale du grand cercle A × B), nul aux deux bouts et atteint en 30 m (voie
/// d'évitement parallèle à la voie principale).
/// </summary>
public sealed record Track(string Id, string Body, string A, int PartA, DVec3 EndA, string B, int PartB, DVec3 EndB, double Offset = 0.0,
    bool OpenAtB = false)
{
    /// <summary>Décalage latéral à l'abscisse <paramref name="s"/> : raccords en S doux aux deux bouts.</summary>
    public double OffsetAt(double s)
    {
        if (Offset == 0.0)
            return 0.0;
        var length = Length;
        var ramp = Math.Min(30.0, length / 3.0);
        static double Smooth(double x) => x * x * (3.0 - 2.0 * x);
        // Voie à quai (OpenAtB) : le décalage reste jusqu'à la gare, chaque quai à sa place.
        return Offset * Smooth(Math.Clamp(s / ramp, 0.0, 1.0)) * (OpenAtB ? 1.0 : Smooth(Math.Clamp((length - s) / ramp, 0.0, 1.0)));
    }

    /// <summary>Même paire de nœuds (voies parallèles entre deux aiguillages).</summary>
    public bool Parallel(Track other) => Id != other.Id && ((A == other.A && B == other.B) || (A == other.B && B == other.A));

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
    /// <summary>Effort de traction et de freinage (N) : un train chargé accélère et freine moins fort.</summary>
    public double Force = 30_000.0;
    public double BrakeForce = 60_000.0;
    /// <summary>Puissance de traction demandée au dernier pas (W), comptée dans la consommation du vaisseau.</summary>
    public double Power;
    /// <summary>Puissance que la locomotive tire de sa pile à combustible quand la batterie est vide (W).</summary>
    public double ReservePower = 5_000.0;
    /// <summary>Heures de roulage depuis le dernier passage au dépôt ; au-delà de <see cref="ServiceHours"/>, traction réduite.</summary>
    public double Wear;
    public const double ServiceHours = 300.0;
    /// <summary>Effort de traction tenu : 60 % seulement pour une locomotive usée.</summary>
    public double EffectiveForce => Wear > ServiceHours ? Force * 0.6 : Force;
    /// <summary>En panne : arrêtée sur la voie jusqu'à la dépanneuse d'un dépôt (<see cref="RescueUt"/>) ou une réparation à pied.</summary>
    public bool Broken;
    /// <summary>Arrivée de la dépanneuse (temps universel), NaN sans dépôt relié.</summary>
    public double RescueUt = double.NaN;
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
