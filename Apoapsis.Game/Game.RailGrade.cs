using System.Runtime.CompilerServices;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Voies nivelées (tracé automatique) : profil en long qui lisse le relief à <see cref="GradeLimit"/> au
/// plus, moitié remblai, moitié déblai. Au-dessus du sol, la voie passe sur un remblai puis sur un pont
/// à piles ; sous le sol, le terrain est creusé le long d'elle : tranchée, puis tunnel quand c'est profond.
/// </summary>
public sealed partial class Game
{
    /// <summary>Pente du profil en long d'une voie nivelée.</summary>
    public const double GradeLimit = 0.04;

    /// <summary>Pas d'échantillonnage du profil (m).</summary>
    public const double ProfileStep = 5.0;

    /// <summary>Rayon du tube creusé pour la voie (m) : tranchée arrondie, ou tunnel quand il est tout entier sous le sol.</summary>
    public const double BoreRadius = 8.0;

    /// <summary>Vide sous la voie (m) à partir duquel elle passe sur un pont plutôt que sur un remblai.</summary>
    public const double BridgeClearance = 1.5;

    /// <summary>Écart au sol (m) au-delà duquel la hauteur d'un nœud n'est pas celle d'un profil (jalon hors du relief).</summary>
    private const double MaxPinOffset = 60.0;

    /// <summary>Profil en long d'une voie nivelée : hauteur de la base du ballast et du sol tous les <see cref="Step"/> m.</summary>
    public sealed class TrackProfile
    {
        public double Radius;
        public double Step;
        public double[] Rail = [];
        public double[] Ground = [];

        public double RailAt(double s) => At(Rail, s);
        public double GroundAt(double s) => At(Ground, s);

        /// <summary>Vide sous la base du ballast (m) : positif sur remblai ou pont, négatif en tranchée.</summary>
        public double Clearance(double s) => RailAt(s) - GroundAt(s);

        private double At(double[] a, double s)
        {
            var x = Math.Clamp(s / Step, 0.0, a.Length - 1.0);
            var i = Math.Min((int)x, a.Length - 2);
            var f = x - i;
            return a[i] * (1.0 - f) + a[i + 1] * f;
        }
    }

    private static readonly ConditionalWeakTable<Track, TrackProfile> Profiles = new();

    /// <summary>Profil d'une voie nivelée (calculé une fois par voie), null pour une voie posée sur le relief.</summary>
    public TrackProfile? ProfileOf(Track t)
    {
        if (!t.Graded)
            return null;
        if (Profiles.TryGetValue(t, out var cached))
            return cached;
        if (System.GetBody(t.Body) is not { } body || GroundFor(body)?.Field is not { } field)
            return null;
        var length = t.Length;
        var n = Math.Max(2, (int)Math.Ceiling(length / ProfileStep) + 1);
        var step = length / (n - 1);
        var ground = new double[n];
        for (var i = 0; i < n; i++)
            ground[i] = field.Height(ArcPoint(t, i * step).Normalized());
        // Bouts : le sol en gare ; à un jalon, la hauteur où le tracé l'a mis ; à un aiguillage, le dessus de sa voie.
        double Pin(string id, DVec3 end, double g)
        {
            if (!IsJunction(id))
                return g;
            var switchEnd = Junctions.FirstOrDefault(j => j.Id == id) is { } j && !j.Name.StartsWith("Jalon", StringComparison.Ordinal);
            var h = end.Length() - field.Radius - (switchEnd ? RailTop : 0.0);
            // Un jalon posé hors du relief (essais, ancienne partie) : la voie y revient au sol.
            return Math.Abs(h - g) <= MaxPinOffset ? h : g;
        }
        var rail = Smooth(ground, step, GradeLimit, Pin(t.A, t.EndA, ground[0]), Pin(t.B, t.EndB, ground[^1]));
        var profile = new TrackProfile { Radius = field.Radius, Step = step, Rail = rail, Ground = ground };
        Profiles.AddOrUpdate(t, profile);
        return profile;
    }

    /// <summary>
    /// Profil lissé de <paramref name="ground"/> (pas <paramref name="step"/>) : milieu de l'enveloppe haute (on comble
    /// les creux) et basse (on rabote les bosses), toutes deux de pente ≤ <paramref name="grade"/> ; puis ramené
    /// linéairement aux hauteurs imposées aux deux bouts.
    /// </summary>
    public static double[] Smooth(double[] ground, double step, double grade, double start, double end)
    {
        var n = ground.Length;
        var rise = grade * step;
        var (fill, cut) = ((double[])ground.Clone(), (double[])ground.Clone());
        for (var i = 1; i < n; i++)
            (fill[i], cut[i]) = (Math.Max(fill[i], fill[i - 1] - rise), Math.Min(cut[i], cut[i - 1] + rise));
        for (var i = n - 2; i >= 0; i--)
            (fill[i], cut[i]) = (Math.Max(fill[i], fill[i + 1] - rise), Math.Min(cut[i], cut[i + 1] + rise));
        var rail = new double[n];
        var (d0, d1) = (start - (fill[0] + cut[0]) * 0.5, end - (fill[^1] + cut[^1]) * 0.5);
        for (var i = 0; i < n; i++)
        {
            var f = n > 1 ? (double)i / (n - 1) : 0.0;
            rail[i] = (fill[i] + cut[i]) * 0.5 + d0 * (1.0 - f) + d1 * f;
        }
        return rail;
    }

    /// <summary>
    /// Hauteurs des jalons d'un tracé automatique sur le profil lissé de toute la ligne (les voies entre eux
    /// se raccordent ainsi sans marche) : renvoie les jalons relevés ou abaissés.
    /// </summary>
    private List<DVec3> GradeWaypoints(Vessel from, Vessel to, List<DVec3> waypoints, TerrainField field)
    {
        if (waypoints.Count == 0 || StationPart(to) is not { } partTo)
            return waypoints;
        var route = PlanRoute(from, waypoints, to, PartOnBody(to, partTo), null);
        var ground = new List<double>();
        var at = new List<int>();
        foreach (var t in route)
        {
            var n = Math.Max(2, (int)Math.Ceiling(t.Length / ProfileStep) + 1);
            for (var i = ground.Count == 0 ? 0 : 1; i < n; i++)
                ground.Add(field.Height(ArcPoint(t, t.Length * i / (n - 1)).Normalized()));
            at.Add(ground.Count - 1);
        }
        var step = route.Sum(t => t.Length) / Math.Max(ground.Count - 1, 1);
        var rail = Smooth([.. ground], step, GradeLimit, ground[0], ground[^1]);
        // Les tronçons d'aperçu finissent aux jalons dans l'ordre : le bout du tronçon k est le jalon k.
        return [.. waypoints.Select((w, k) => w.Normalized() * (field.Radius + rail[at[Math.Min(k, at.Count - 1)]]))];
    }

    private static readonly ConditionalWeakTable<Track, List<DVec3>> TunnelLampCache = new();

    /// <summary>
    /// Lampes d'une voie en tunnel (repère du corps), aux mêmes places que celles du modèle de la voie
    /// (tous les <see cref="PartModel.TunnelLampSpacing"/> m, sol à plus de <see cref="PartModel.PortalDepth"/> au-dessus).
    /// </summary>
    public List<DVec3> TunnelLamps(Track t)
    {
        if (TunnelLampCache.TryGetValue(t, out var cached))
            return cached;
        var lamps = new List<DVec3>();
        if (ProfileOf(t) is { } profile)
            for (var s = 0.0; s <= t.Length; s += PartModel.TunnelLampSpacing)
                if (-profile.Clearance(s) > PartModel.PortalDepth)
                {
                    var p = TrackPoint(t, s);
                    var up = p.Normalized();
                    var side = TangentAt(t, s).Cross(up).Normalized();
                    lamps.Add(p + side * 3.15 + up * (5.4 - RailTop));
                }
        TunnelLampCache.AddOrUpdate(t, lamps);
        return lamps;
    }

    /// <summary>Voies nivelées déjà creusées, par terrain (un terrain neuf, après chargement, les recreuse).</summary>
    private static readonly ConditionalWeakTable<TerrainField, HashSet<Track>> Bored = new();

    /// <summary>Creuse tranchées et tunnels des voies nivelées qui ne le sont pas encore (nouvelles, retouchées, chargées).</summary>
    private void SyncCuttings()
    {
        foreach (var t in Tracks)
        {
            if (!t.Graded || System.GetBody(t.Body) is not { } body || GroundFor(body)?.Field is not { } field)
                continue;
            var done = Bored.GetOrCreateValue(field);
            // La caténaire ne change pas le profil : pas de nouveau creusement pour elle.
            if (done.Add(t with { Electrified = false }))
                Bore(t, field);
        }
    }

    /// <summary>Tubes le long des passages de la voie sous le sol (morceaux de 20 m au plus), fond juste sous le ballast.</summary>
    private void Bore(Track t, TerrainField field)
    {
        if (ProfileOf(t) is not { } profile)
            return;
        var length = t.Length;
        DVec3 Axis(double s)
        {
            var p = TrackPoint(t, s);
            return p + p.Normalized() * (BoreRadius - RailTop - 0.2);
        }
        var pieces = new List<(DVec3, DVec3)>();
        var start = double.NaN;
        for (var s = 0.0; s <= length + 1e-6; s += ProfileStep)
        {
            var under = profile.Clearance(Math.Min(s, length)) < -0.4;
            if (under && double.IsNaN(start))
                start = Math.Max(s - ProfileStep, 0.0);
            if ((!under || s + ProfileStep > length + 1e-6) && !double.IsNaN(start))
            {
                var end = Math.Min(s, length);
                for (var a = start; a < end - 1e-6; a += 20.0)
                    pieces.Add((Axis(a), Axis(Math.Min(a + 20.0, end))));
                start = double.NaN;
            }
        }
        field.Bore(pieces, BoreRadius);
    }
}
