using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Gares construites où l'on veut : point du sol sous la souris, fantôme de la gare qui suit le
/// curseur, construction (nom, orientation, coût en matériaux en carrière), gares dessinées par
/// le joueur ajoutées au catalogue de la partie.
/// </summary>
public sealed partial class Game
{
    /// <summary>Portée de construction d'une gare autour du vaisseau actif (m).</summary>
    public const double StationBuildRange = 10_000.0;

    /// <summary>Gare en cours de pose : pièce, point du sol visé (repère du corps), cap du quai (degrés).</summary>
    public (Part Part, DVec3 Ground, double Heading)? StationGhost { get; set; }

    /// <summary>Ajoute (ou remplace) une gare dessinée au catalogue de la partie et oublie son ancien modèle.</summary>
    public Part? RegisterStation(StationDesign design)
    {
        if (PartCatalog.ParsePart(design.ToJsonText()) is not { } part || !Catalog.Put(part))
            return null;
        PartModel.Forget(part.Id);
        return part;
    }

    /// <summary>
    /// Point du sol sous un rayon (<paramref name="camPos"/> absolu, <paramref name="ray"/> unitaire),
    /// dans le repère du corps du vaisseau actif ; null s'il ne touche pas le sol à moins de 20 km.
    /// </summary>
    public DVec3? PickGround(DVec3 camPos, DVec3 ray)
    {
        var body = Vessel.RefBody;
        if (GroundFor(body)?.Field is not { } field)
            return null;
        var frame = BodyFrame.At(body, System.Ut);
        var bodyAbs = System.AbsolutePosition(body, System.Ut);
        double Above(double t)
        {
            var p = frame.ToBody(camPos + ray * t - bodyAbs);
            var dir = p.Normalized();
            return p.Length() - (field.Radius + field.Height(dir));
        }
        var (t0, h0) = (0.0, Above(0.0));
        if (h0 <= 0.0)
            return null;
        for (var t = 0.5; t < 20_000.0;)
        {
            var h = Above(t);
            if (h <= 0.0)
            {
                // Dichotomie entre le dernier point au-dessus et celui-ci.
                var (lo, hi) = (t0, t);
                for (var i = 0; i < 30; i++)
                {
                    var mid = (lo + hi) * 0.5;
                    if (Above(mid) > 0.0)
                        lo = mid;
                    else
                        hi = mid;
                }
                var p = frame.ToBody(camPos + ray * hi - bodyAbs);
                var dir = p.Normalized();
                return dir * (field.Radius + field.Height(dir));
            }
            (t0, h0) = (t, h);
            t += Math.Clamp(h * 0.7, 0.5, 250.0);
        }
        return null;
    }

    /// <summary>Attitude d'une gare posée en <paramref name="dir"/> (repère du corps), quai au cap <paramref name="heading"/> (0 = est).</summary>
    public DQuat StationAttitude(CelestialBody body, DVec3 dir, double heading)
    {
        var frame = BodyFrame.At(body, System.Ut);
        var up = dir.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = up.Cross(east);
        var a = heading * Math.PI / 180.0;
        var x = frame.ToInertial(east * Math.Cos(a) + north * Math.Sin(a));
        var y = frame.ToInertial(up);
        return DQuat.FromBasis(x, y, x.Cross(y)).Normalized();
    }

    /// <summary>
    /// Construit une gare (pièce du catalogue avec un module « gare ») au point du sol visé ;
    /// renvoie "" ou la raison du refus. En carrière, payée en matériaux par le réseau du vaisseau actif.
    /// </summary>
    public string BuildStation(Part part, string name, DVec3 ground, double heading)
    {
        if (part.Module("rail_station") is null)
            return "Cette pièce n'est pas une gare.";
        var body = Vessel.RefBody;
        var here = BodyFrame.At(body, System.Ut).ToBody(Vessel.Position);
        var distance = Math.Acos(Math.Clamp(here.Normalized().Dot(ground.Normalized()), -1.0, 1.0)) * body.Radius;
        if (distance > StationBuildRange)
            return $"Trop loin : {distance / 1000.0:0.0} km (portée {StationBuildRange / 1000.0:0} km autour de {Vessel.Name}).";
        if (Career)
        {
            var group = NetworkOf(Vessel, LinkKind.Pipe);
            if (ColonyEconomy.Available(group, Resources.Materials) < part.DryMass)
                return $"Matériaux insuffisants : {part.DryMass / 1000.0:0.0} t requises.";
            ColonyEconomy.Take(group, Resources.Materials, part.DryMass);
        }
        var craft = Craft.ParseOrThrow($$"""
            {"id": "gare", "name": "Gare", "version": 2, "parts": [
              {"part": "{{part.Id}}", "pos": [0, 0, 0], "rot": [0, 0, 0, 1], "parent": -1, "stage": -1, "sym": -1}]}
            """);
        var station = Vessel.FromCraft(craft, Catalog) ?? throw new InvalidOperationException("gare introuvable au catalogue");
        station.Name = string.IsNullOrWhiteSpace(name) ? part.Name : name.Trim();
        station.RefBody = body;
        station.Ground = GroundFor(body);
        station.Ut = System.Ut;
        station.CurrentStage = -1;
        station.Attitude = StationAttitude(body, ground, heading);
        PlaceOnGround(station, ground);
        Others.Add(station);
        Log($"Gare construite : {station.Name} ({part.Name})");
        return "";
    }

    /// <summary>Fantôme de la gare en cours de pose, dessiné au point visé.</summary>
    private void AppendStationGhost(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        if (StationGhost is not { } ghost)
            return;
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        var q = StationAttitude(body, ghost.Ground, ghost.Heading);
        var up = frame.ToInertial(ghost.Ground.Normalized());
        var center = bodyAbs + frame.ToInertial(ghost.Ground) + up * (ghost.Part.SizeY * 0.5 + 0.2);
        VesselMesh.AddModel(scene, PartModel.For(ghost.Part), center - camPos, q, 0.0, ghost.Part.Rotation);
    }
}
