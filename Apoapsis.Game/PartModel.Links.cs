using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Tuyaux et lignes électriques posés entre deux modules (repère local, en mètres).</summary>
public sealed partial class PartModel
{
    /// <summary>
    /// Liaison de <paramref name="from"/> à <paramref name="to"/> (pièces raccordées) en suivant
    /// le sol (<paramref name="ground"/> : points au ras du terrain, de l'un à l'autre) ;
    /// <paramref name="up"/> : verticale locale. Tuyau : conduite sur supports, brides et
    /// remontées vers les modules. Ligne : poteaux à traverse et isolateurs, câble qui pend.
    /// </summary>
    public static PartModel Link(LinkKind kind, DVec3 from, DVec3 to, IReadOnlyList<DVec3> ground, DVec3 up)
    {
        var m = new PartModel { Material = Mat.Brushed };
        if (ground.Count < 2)
            return m;
        if (kind == LinkKind.Pipe)
            m.PipeRun(from, to, ground, up);
        else if (kind == LinkKind.Corridor)
            m.CorridorRun(from, to, ground, up);
        else
            m.PowerRun(from, to, ground, up);
        return m;
    }

    /// <summary>
    /// Couloir pressurisé : tube de 2,8 m posé au sol (on y marche debout), cerclages tous les
    /// 3 m, hublots allumés de chaque côté, sas aux deux bouts vers les modules.
    /// </summary>
    private void CorridorRun(DVec3 from, DVec3 to, IReadOnlyList<DVec3> ground, DVec3 up)
    {
        var shell = Color(0.86, 0.85, 0.82);
        var hoop = Color(0.45, 0.47, 0.5, Finish.Metal);
        var window = Color(1.0, 0.86, 0.55, Finish.Emissive);
        const double radius = 1.4;
        var path = ground.Select(g => g + up * radius).ToList();
        Material = Mat.Panels;
        Strut(from, path[0], radius * 0.75, shell, segs: 16);
        Strut(path[^1], to, radius * 0.75, shell, segs: 16);
        var run = 0.0;
        var nextHoop = 1.5;
        for (var i = 0; i + 1 < path.Count; i++)
        {
            var (a, b) = (path[i], path[i + 1]);
            Material = Mat.Panels;
            Strut(a, b, radius, shell, segs: 16);
            var segment = (b - a).Length();
            var dir = (b - a) / Math.Max(segment, 1e-6);
            var side = dir.Cross(up);
            side = side.LengthSquared() > 1e-9 ? side.Normalized() : DVec3.UnitX;
            Material = Mat.Brushed;
            while (nextHoop <= run + segment)
            {
                var at = a + dir * (nextHoop - run);
                Strut(at - dir * 0.08, at + dir * 0.08, radius * 1.06, hoop, segs: 16);
                Material = Mat.Plain;
                foreach (var s in new[] { -1.0, 1.0 })
                    Box(at + dir * 1.5 + side * (s * radius * 0.99) + up * 0.2, (dir, up, side), new DVec3(0.6, 0.35, 0.04), window);
                Material = Mat.Brushed;
                nextHoop += 3.0;
            }
            run += segment;
        }
        // Sas : collerettes aux deux bouts.
        foreach (var (end, toward) in new[] { (path[0], from), (path[^1], to) })
        {
            var d = (toward - end).LengthSquared() > 1e-6 ? (toward - end).Normalized() : up;
            Strut(end - d * 0.15, end + d * 0.15, radius * 1.12, hoop, segs: 16);
        }
    }

    private void PipeRun(DVec3 from, DVec3 to, IReadOnlyList<DVec3> ground, DVec3 up)
    {
        var pipe = Color(0.62, 0.64, 0.68, Finish.Metal);
        var flange = Color(0.3, 0.32, 0.35, Finish.Metal);
        var stripe = Color(0.25, 0.45, 0.8);
        const double lift = 0.35, radius = 0.09;
        var path = ground.Select(g => g + up * lift).ToList();

        // Remontées vers les deux modules, puis la conduite au ras du sol.
        Strut(from, path[0], radius, pipe, segs: 10);
        Strut(path[^1], to, radius, pipe, segs: 10);
        Sphere(path[0], radius * 1.25, flange, 10);
        Sphere(path[^1], radius * 1.25, flange, 10);
        var run = 0.0;
        var nextSupport = 1.5;
        var nextFlange = 6.0;
        for (var i = 0; i + 1 < path.Count; i++)
        {
            var (a, b) = (path[i], path[i + 1]);
            Strut(a, b, radius, pipe, segs: 10);
            var segment = (b - a).Length();
            var dir = (b - a) / Math.Max(segment, 1e-6);
            while (nextSupport <= run + segment)
            {
                var at = a + dir * (nextSupport - run);
                var foot = ground[i] + (ground[i + 1] - ground[i]) * ((nextSupport - run) / Math.Max(segment, 1e-6));
                Strut(foot, at, 0.03, flange, segs: 6);
                Box(foot + up * 0.02, (dir, up, dir.Cross(up)), new DVec3(0.25, 0.04, 0.25), flange);
                nextSupport += 3.0;
            }
            while (nextFlange <= run + segment)
            {
                var at = a + dir * (nextFlange - run);
                Strut(at - dir * 0.04, at + dir * 0.04, radius * 1.4, flange, segs: 10);
                Strut(at + dir * 0.1, at + dir * 0.3, radius * 1.05, stripe, segs: 10);
                nextFlange += 6.0;
            }
            run += segment;
        }
    }

    private void PowerRun(DVec3 from, DVec3 to, IReadOnlyList<DVec3> ground, DVec3 up)
    {
        var wood = Color(0.35, 0.33, 0.3, Finish.Metal);
        var cable = Color(0.08, 0.08, 0.09, Finish.Matte);
        var insulator = Color(0.75, 0.82, 0.88, Finish.Paint);
        const double height = 3.2;

        // Poteaux régulièrement espacés (au moins un au milieu), les deux bouts tenus par les modules.
        var length = 0.0;
        for (var i = 0; i + 1 < ground.Count; i++)
            length += (ground[i + 1] - ground[i]).Length();
        var poles = Math.Max(1, (int)Math.Ceiling(length / 12.0) - 1);
        var tops = new List<DVec3> { from };
        for (var k = 1; k <= poles; k++)
        {
            var foot = Along(ground, length * k / (poles + 1));
            var top = foot + up * height;
            Strut(foot - up * 0.2, top, 0.07, wood, segs: 8);
            var side = (Along(ground, Math.Min(length, length * k / (poles + 1) + 0.5)) - foot).Cross(up);
            side = side.LengthSquared() < 1e-9 ? up.Cross(DVec3.UnitX).Normalized() : side.Normalized();
            Strut(top - side * 0.5 - up * 0.15, top + side * 0.5 - up * 0.15, 0.04, wood, segs: 6);
            Strut(top - up * 0.15, top + up * 0.05, 0.05, insulator, segs: 8);
            Box(foot + up * 0.02, Axes, new DVec3(0.4, 0.04, 0.4), Color(0.3, 0.3, 0.3, Finish.Matte));
            tops.Add(top + up * 0.05);
        }
        tops.Add(to);

        // Câble : chaînette approchée (parabole) entre deux points d'accroche.
        for (var k = 0; k + 1 < tops.Count; k++)
        {
            var (a, b) = (tops[k], tops[k + 1]);
            var sag = Math.Min(0.6, (b - a).Length() * 0.03);
            var previous = a;
            for (var s = 1; s <= 10; s++)
            {
                var t = s / 10.0;
                var point = a + (b - a) * t - up * (4.0 * sag * t * (1.0 - t));
                Strut(previous, point, 0.018, cable, segs: 5);
                previous = point;
            }
        }
    }

    /// <summary>Point à l'abscisse <paramref name="distance"/> le long d'une polyligne.</summary>
    private static DVec3 Along(IReadOnlyList<DVec3> points, double distance)
    {
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var segment = (points[i + 1] - points[i]).Length();
            if (distance <= segment)
                return points[i] + (points[i + 1] - points[i]) * (distance / Math.Max(segment, 1e-9));
            distance -= segment;
        }
        return points[^1];
    }
}
