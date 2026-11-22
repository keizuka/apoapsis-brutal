using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Colons visibles : autour de chaque colonie fondée et habitée (600 m de la caméra au plus), jusqu'à six colons
/// en scaphandre font le tour des portes des bâtiments de son réseau (tuyaux, couloirs), à pied, avec une pause
/// devant chaque porte. Purement visuel : des astronautes transitoires (hors de la flotte) animés par
/// <see cref="SuitAnimation"/> et dessinés comme un astronaute à pied.
/// </summary>
public sealed partial class Game
{
    /// <summary>Colons affichés au plus par colonie.</summary>
    public const int MaxWalkers = 6;

    private const double WalkerSpeed = 1.1, WalkerPause = 5.0;

    private readonly Dictionary<string, List<Vessel>> _walkers = [];
    private double _walkersUt = double.NaN;

    /// <summary>Points de passage (repère du corps, au sol) des colons d'une colonie : devant les portes des bâtiments de son réseau.</summary>
    public List<DVec3> WalkerStops(Vessel colony)
    {
        var frame = BodyFrame.At(colony.RefBody, System.Ut);
        var stops = new List<DVec3>();
        foreach (var o in NetworkOf(colony, LinkKind.Pipe).Concat(NetworkOf(colony, LinkKind.Corridor)).Prepend(colony).Distinct())
        {
            if (!o.Landed || PartModel.BuildingOf(o, o.Parts[0]) is not { } building)
                continue;
            var part = o.Parts[0];
            var center = o.Position + o.Attitude.Rotate(part.Position - o.CenterOfMassLocal);
            var q = o.Attitude * part.Rotation;
            stops.AddRange(building.Doors.Select(d => frame.ToBody(center + q.Rotate(d))));
        }
        return stops;
    }

    /// <summary>
    /// Où en est le colon <paramref name="index"/> sur sa tournée à l'instant <paramref name="ut"/> : point (repère du
    /// corps, au sol, avant correction du relief), direction de marche et s'il marche (sinon : pause à une porte).
    /// Chaque colon part d'une porte différente ; la tournée boucle sur toutes les portes.
    /// </summary>
    public static (DVec3 At, DVec3 Facing, bool Walking) WalkerAt(IReadOnlyList<DVec3> stops, int index, double ut)
    {
        var n = stops.Count;
        var legs = new List<(DVec3 A, DVec3 B, double Length)>();
        for (var k = 0; k < n; k++)
        {
            var (a, b) = (stops[(index + k) % n], stops[(index + k + 1) % n]);
            legs.Add((a, b, (b - a).Length()));
        }
        var loop = legs.Sum(l => l.Length / WalkerSpeed + WalkerPause);
        var t = ((ut + index * 7.3) % loop + loop) % loop;
        foreach (var (a, b, length) in legs)
        {
            var dir = length > 1e-6 ? (b - a) / length : DVec3.UnitX;
            if (t < WalkerPause)
                return (a, dir, false);
            t -= WalkerPause;
            var walk = length / WalkerSpeed;
            if (t < walk)
                return (a + dir * (t * WalkerSpeed), dir, true);
            t -= walk;
        }
        return (stops[index % n], DVec3.UnitX, false);
    }

    /// <summary>Dessine les colons des colonies proches de la caméra.</summary>
    private void AppendWalkers(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        var dt = double.IsNaN(_walkersUt) ? 0.0 : Math.Clamp(ut - _walkersUt, 0.0, 0.1);
        _walkersUt = ut;
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        var field = GroundFor(body)?.Field;
        foreach (var colony in Structures())
        {
            if (!colony.Parts.Any(p => p.Module<ColonyCoreModule>() is { Founded: true }) || (bodyAbs + colony.Position - camPos).Length() > 600.0)
                continue;
            var crew = ColonyCrew(colony);
            if (crew <= 0)
                continue;
            var stops = WalkerStops(colony);
            if (stops.Count < 2)
                continue;
            var count = Math.Min(crew, MaxWalkers);
            if (!_walkers.TryGetValue(colony.Id, out var figures))
                _walkers[colony.Id] = figures = [];
            while (figures.Count < count && NewWalker(body) is { } walker)
                figures.Add(walker);
            for (var i = 0; i < Math.Min(count, figures.Count); i++)
            {
                var v = figures[i];
                var (at, facing, walking) = WalkerAt(stops, i, ut);
                var up = at.Normalized();
                var surface = field is null ? body.Radius : field.Radius + field.Height(up);
                var face = facing - up * facing.Dot(up);
                face = face.LengthSquared() < 1e-12 ? up.AnyPerpendicular().Normalized() : face.Normalized();
                var upI = frame.ToInertial(up);
                var faceI = frame.ToInertial(face);
                v.Ut = ut;
                v.Position = upI * (surface + 1.0);
                v.Velocity = Vessel.SurfaceVelocity(body, v.Position) + (walking ? faceI * WalkerSpeed : DVec3.Zero);
                v.Attitude = DQuat.FromBasis(upI.Cross(faceI), upI, faceI).Normalized();
                SuitAnimation.Step(v, dt);
                VesselMesh.Append(v, bodyAbs + v.Position, camPos, scene);
            }
        }
    }

    /// <summary>Équipage de la colonie : ses modules reliés par tuyaux ou couloirs (comme le calcul horaire du moral).</summary>
    public int ColonyCrew(Vessel colony) =>
        NetworkOf(colony, LinkKind.Pipe).Union(NetworkOf(colony, LinkKind.Corridor)).Sum(LifeSupport.Crew);

    private Vessel? NewWalker(CelestialBody body)
    {
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "astronaute");
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } walker)
            return null;
        walker.Name = "Colon";
        walker.RefBody = body;
        walker.CurrentStage = -1;
        walker.RestoreGroundState(landed: true, crashed: false);
        return walker;
    }
}
