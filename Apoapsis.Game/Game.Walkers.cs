using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Colons visibles : autour de chaque colonie fondée et habitée (600 m de la caméra au plus), jusqu'à six colons
/// en scaphandre font le tour des portes des bâtiments de son réseau (tuyaux, couloirs), à pied : ils entrent
/// par chaque porte et ressortent un moment plus tard ; ils passent aussi voir les véhicules et les chantiers à
/// moins de 150 m, où ils restent dehors quelques secondes. Purement visuel : des astronautes transitoires (hors de la flotte) animés par
/// <see cref="SuitAnimation"/> et dessinés comme un astronaute à pied.
/// </summary>
public sealed partial class Game
{
    /// <summary>Colons affichés au plus par colonie.</summary>
    public const int MaxWalkers = 6;

    private const double WalkerSpeed = 1.1;

    /// <summary>Temps passé à une porte (dont l'entrée et la sortie, une seconde et demie chacune, visibles) et près d'un véhicule ou d'un chantier.</summary>
    public const double DoorPause = 20.0, WorkPause = 12.0, DoorStep = 1.5;

    /// <summary>Portée (m) autour de la colonie où les colons vont voir véhicules et chantiers.</summary>
    private const double WalkerReach = 150.0;

    private readonly Dictionary<string, List<Vessel>> _walkers = [];
    private double _walkersUt = double.NaN;

    /// <summary>
    /// Points de passage (repère du corps, au sol) des colons d'une colonie : devant les portes des bâtiments de son
    /// réseau, puis à côté des véhicules et des chantiers proches. <c>Door</c> : le colon y entre (bâtiment, cabine
    /// d'un véhicule) ; sinon il travaille dehors.
    /// </summary>
    public List<(DVec3 At, bool Door)> WalkerStops(Vessel colony)
    {
        var frame = BodyFrame.At(colony.RefBody, System.Ut);
        var stops = new List<(DVec3 At, bool Door)>();
        foreach (var o in NetworkOf(colony, LinkKind.Pipe).Concat(NetworkOf(colony, LinkKind.Corridor)).Prepend(colony).Distinct())
        {
            if (!o.Landed || PartModel.BuildingOf(o, o.Parts[0]) is not { } building)
                continue;
            var part = o.Parts[0];
            var center = o.Position + o.Attitude.Rotate(part.Position - o.CenterOfMassLocal);
            var q = o.Attitude * part.Rotation;
            stops.AddRange(building.Doors.Select(d => (frame.ToBody(center + q.Rotate(d)), true)));
        }
        // Véhicules garés et chantiers proches : on passe à côté (4 m, côté colonie).
        foreach (var o in Others.Append(Vessel).Distinct())
        {
            if (o == colony || o.RefBody != colony.RefBody || !o.Landed || (o.Position - colony.Position).Length() > WalkerReach)
                continue;
            var vehicle = o.Parts.Count > 1 && o.Wheels.Any(w => w.Motor > 0.0);
            if (!vehicle && !UnderConstruction(o))
                continue;
            var toward = (colony.Position - o.Position).Normalized();
            // Véhicule à cabine : le colon y monte (il disparaît le temps de l'arrêt, comme derrière une porte) ;
            // chantier ou engin sans cabine : il travaille à côté.
            var cabin = vehicle && o.Parts.Any(p => p.CrewCapacity > 0);
            var near = o.Position + toward * (Math.Max(o.BoundingRadius, 2.0) + (cabin ? 0.5 : 2.0));
            stops.Add((frame.ToBody(near), cabin));
        }
        return stops;
    }

    /// <summary>
    /// Où en est le colon <paramref name="index"/> sur sa tournée à l'instant <paramref name="ut"/> : point (repère du
    /// corps, au sol, avant correction du relief), direction de marche, s'il marche, et s'il est à l'intérieur d'un
    /// bâtiment (pause à une porte, hors de la première et de la dernière seconde et demie : invisible). Chaque colon
    /// part d'un point différent ; la tournée boucle sur tous les points.
    /// </summary>
    public static (DVec3 At, DVec3 Facing, bool Walking, bool Inside) WalkerAt(IReadOnlyList<(DVec3 At, bool Door)> stops, int index, double ut)
    {
        var n = stops.Count;
        var legs = new List<(DVec3 A, bool Door, DVec3 B, double Length)>();
        for (var k = 0; k < n; k++)
        {
            var (a, b) = (stops[(index + k) % n], stops[(index + k + 1) % n]);
            legs.Add((a.At, a.Door, b.At, (b.At - a.At).Length()));
        }
        var loop = legs.Sum(l => l.Length / WalkerSpeed + (l.Door ? DoorPause : WorkPause));
        var t = ((ut + index * 7.3) % loop + loop) % loop;
        foreach (var (a, door, b, length) in legs)
        {
            var dir = length > 1e-6 ? (b - a) / length : DVec3.UnitX;
            var pause = door ? DoorPause : WorkPause;
            if (t < pause)
                return (a, dir, false, door && t > DoorStep && t < pause - DoorStep);
            t -= pause;
            var walk = length / WalkerSpeed;
            if (t < walk)
                return (a + dir * (t * WalkerSpeed), dir, true, false);
            t -= walk;
        }
        return (stops[index % n].At, DVec3.UnitX, false, false);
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
            var near = new List<DVec3>(); // colons au sol (repère du corps), pour ouvrir les portes
            for (var i = 0; i < Math.Min(count, figures.Count); i++)
            {
                var v = figures[i];
                var (at, facing, walking, inside) = WalkerAt(stops, i, ut);
                if (!inside)
                    near.Add(at); // dedans, la porte s'est refermée derrière lui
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
                // Arrêt près d'un véhicule ou d'un chantier : au travail.
                SuitAnimation.SetWork(v, !walking && stops.Any(s => !s.Door && (s.At - at).LengthSquared() < 1e-4));
                SuitAnimation.Step(v, dt);
                if (!inside) // entré dans le bâtiment : on ne le voit plus jusqu'à sa sortie
                    VesselMesh.Append(v, bodyAbs + v.Position, camPos, scene);
            }
            AppendOpenDoors(scene, colony, near, frame, bodyAbs, camPos);
        }
    }

    /// <summary>
    /// Portes de sas ouvertes d'une colonie : celles qu'un colon visible (<paramref name="walkers"/>, repère du corps)
    /// approche à moins de 2,5 m ; renvoie le bâtiment, la porte (indice) et sa position.
    /// </summary>
    public List<(Vessel Building, int Door)> DoorsNear(Vessel colony, IReadOnlyList<DVec3> walkers)
    {
        var open = new List<(Vessel, int)>();
        var frame = BodyFrame.At(colony.RefBody, System.Ut);
        foreach (var o in NetworkOf(colony, LinkKind.Pipe).Concat(NetworkOf(colony, LinkKind.Corridor)).Prepend(colony).Distinct())
        {
            if (!o.Landed || PartModel.BuildingOf(o, o.Parts[0]) is not { } building)
                continue;
            var part = o.Parts[0];
            var center = o.Position + o.Attitude.Rotate(part.Position - o.CenterOfMassLocal);
            var q = o.Attitude * part.Rotation;
            for (var k = 0; k < building.Doors.Count; k++)
            {
                var stop = frame.ToBody(center + q.Rotate(building.Doors[k]));
                if (walkers.Any(w => (w - stop).LengthSquared() < 2.5 * 2.5))
                    open.Add((o, k));
            }
        }
        return open;
    }

    /// <summary>Dessine les portes de sas ouvertes (baie sombre, vantail glissé) par-dessus les bâtiments.</summary>
    private void AppendOpenDoors(Apoapsis.Render.SceneView scene, Vessel colony, List<DVec3> walkers, BodyFrame frame, DVec3 bodyAbs, DVec3 camPos)
    {
        foreach (var (o, k) in DoorsNear(colony, walkers))
        {
            if (PartModel.BuildingOf(o, o.Parts[0]) is not { } building || k >= building.DoorFrames.Count)
                continue;
            var part = o.Parts[0];
            var center = o.Position + o.Attitude.Rotate(part.Position - o.CenterOfMassLocal);
            var q = o.Attitude * part.Rotation;
            var (doorAt, outward) = building.DoorFrames[k];
            var facade = DQuat.FromBasis(DVec3.UnitY.Cross(outward), DVec3.UnitY, outward);
            VesselMesh.AddModel(scene, PartModel.OpenDoor, bodyAbs + center + q.Rotate(doorAt) - camPos, q * facade);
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
