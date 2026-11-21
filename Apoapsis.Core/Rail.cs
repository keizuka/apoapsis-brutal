namespace Apoapsis.Core;

/// <summary>
/// Voie ferrée entre deux gares posées : vaisseaux et pièces « gare » de chaque bout, leurs
/// positions dans le repère du corps à la pose (la voie suit l'arc de grand cercle entre les
/// deux, posée sur le relief) et sa longueur. <paramref name="Offset"/> : décalage latéral (m,
/// côté de la normale du grand cercle A × B), nul aux deux bouts et atteint en 30 m (voie
/// d'évitement parallèle à la voie principale). <paramref name="Platform"/> : quai de la gare où la voie
/// aboutit (0 le long de la dalle, puis un quai de plus tous les 4,5 m). <paramref name="Graded"/> : voie nivelée
/// (tracé automatique) : son profil en long lisse le relief, sur ponts au-dessus des creux et en tranchée ou
/// en tunnel sous les bosses. <paramref name="Electrified"/> : poutre alimentée par le réseau électrique des gares.
/// <paramref name="HighSpeed"/> : ligne à grande vitesse (pas de plafond hors courbes, dévers plus fort) ; sinon
/// ligne normale limitée à <see cref="NormalSpeed"/>.
/// </summary>
public sealed record Track(string Id, string Body, string A, int PartA, DVec3 EndA, string B, int PartB, DVec3 EndB, double Offset = 0.0,
    bool OpenAtB = false, DVec3 TanA = default, DVec3 TanB = default, int Platform = 0, bool Graded = false, bool Electrified = false,
    bool HighSpeed = false)
{
    /// <summary>Vitesse plafond d'une ligne normale (m/s) : 120 km/h.</summary>
    public const double NormalSpeed = 120.0 / 3.6;

    /// <summary>Accélération latérale tenue en courbe (m/s²) : ligne normale, ligne à grande vitesse (dévers).</summary>
    public double CurveAccel => HighSpeed ? 2.0 : 1.2;

    /// <summary>
    /// Voie courbe : direction de départ en A et d'arrivée en B (repère du corps, horizontales, dans le
    /// sens A → B) ; la voie suit une courbe d'Hermite entre les deux (sinon l'arc de grand cercle).
    /// </summary>
    public bool Curved => TanA.LengthSquared() > 0.25 || TanB.LengthSquared() > 0.25;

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

    /// <summary>Longueur (m) : le long de la courbe, ou l'arc entre les deux bouts, au rayon moyen.</summary>
    public double Length
    {
        get
        {
            if (Curved)
                return TrackCurve.Of(this).Length;
            var angle = Math.Acos(Math.Clamp(EndA.Normalized().Dot(EndB.Normalized()), -1.0, 1.0));
            return angle * (EndA.Length() + EndB.Length()) * 0.5;
        }
    }

    /// <summary>L'autre bout de la voie (identifiant du vaisseau-gare).</summary>
    public string Other(string station) => station == A ? B : A;
}

/// <summary>
/// Tracé d'une voie courbe : courbe d'Hermite entre les deux bouts (tangentes de longueur égale à la
/// corde), échantillonnée tous les 2 m environ et ramenée sur la sphère, avec l'abscisse curviligne
/// et le rayon de courbure de chaque point. Calculé une fois par voie.
/// </summary>
public sealed class TrackCurve
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Track, TrackCurve> Cache = new();

    private readonly DVec3[] _dirs;
    private readonly double[] _s;
    private readonly double[] _radius;

    public double Length { get; }

    /// <summary>Rayon de courbure le plus serré (m).</summary>
    public double MinRadius { get; }

    public static TrackCurve Of(Track t) => Cache.GetValue(t, k => new TrackCurve(k));

    /// <summary>Tangente horizontale en <paramref name="at"/> (sur la sphère) : <paramref name="wanted"/> sans sa part verticale.</summary>
    public static DVec3 Horizontal(DVec3 at, DVec3 wanted)
    {
        var up = at.Normalized();
        var h = wanted - up * wanted.Dot(up);
        return h.LengthSquared() > 1e-18 ? h.Normalized() : DVec3.Zero;
    }

    private TrackCurve(Track t)
    {
        var radius = (t.EndA.Length() + t.EndB.Length()) * 0.5;
        var a = t.EndA.Normalized() * radius;
        var b = t.EndB.Normalized() * radius;
        var chord = (b - a).Length();
        var ta = t.TanA.LengthSquared() > 0.25 ? Horizontal(a, t.TanA) : Horizontal(a, b - a);
        var tb = t.TanB.LengthSquared() > 0.25 ? Horizontal(b, t.TanB) : Horizontal(b, b - a);
        var (m0, m1) = (ta * chord, tb * chord);
        var n = Math.Clamp((int)(chord / 2.0), 16, 4000);
        _dirs = new DVec3[n + 1];
        _s = new double[n + 1];
        _radius = new double[n + 1];
        for (var i = 0; i <= n; i++)
        {
            var u = (double)i / n;
            var (u2, u3) = (u * u, u * u * u);
            var p = a * (2 * u3 - 3 * u2 + 1) + m0 * (u3 - 2 * u2 + u) + b * (-2 * u3 + 3 * u2) + m1 * (u3 - u2);
            _dirs[i] = p.Normalized();
            if (i > 0)
                _s[i] = _s[i - 1] + Math.Acos(Math.Clamp(_dirs[i - 1].Dot(_dirs[i]), -1.0, 1.0)) * radius;
        }
        Length = _s[n];
        // Courbure : angle entre deux pas successifs sur leur longueur.
        var min = double.PositiveInfinity;
        for (var i = 1; i < n; i++)
        {
            var d0 = _dirs[i] - _dirs[i - 1];
            var d1 = _dirs[i + 1] - _dirs[i];
            var turn = Math.Acos(Math.Clamp(d0.Normalized().Dot(d1.Normalized()), -1.0, 1.0));
            var step = (_s[i + 1] - _s[i - 1]) * 0.5;
            _radius[i] = turn > 1e-9 ? step / turn : double.PositiveInfinity;
            min = Math.Min(min, _radius[i]);
        }
        (_radius[0], _radius[n]) = (_radius[Math.Min(1, n)], _radius[Math.Max(n - 1, 0)]);
        MinRadius = min;
    }

    private int Index(double s)
    {
        var i = Array.BinarySearch(_s, Math.Clamp(s, 0.0, Length));
        return Math.Clamp(i >= 0 ? i : ~i - 1, 0, _s.Length - 2);
    }

    /// <summary>Direction (unitaire, repère du corps) et tangente (sens A → B) à l'abscisse <paramref name="s"/>.</summary>
    public (DVec3 Direction, DVec3 Tangent) At(double s)
    {
        var i = Index(s);
        var span = Math.Max(_s[i + 1] - _s[i], 1e-9);
        var f = Math.Clamp((Math.Clamp(s, 0.0, Length) - _s[i]) / span, 0.0, 1.0);
        var dir = (_dirs[i] * (1.0 - f) + _dirs[i + 1] * f).Normalized();
        return (dir, Horizontal(dir, _dirs[i + 1] - _dirs[i]));
    }

    /// <summary>Rayon de courbure (m) à l'abscisse <paramref name="s"/>.</summary>
    public double RadiusAt(double s) => _radius[Index(s)];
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
