using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Échelles des grands modules posés (3 m de haut ou plus : habitats, réservoirs, tours) : une
/// échelle à crinoline sur le flanc tourné à l'opposé du centre du vaisseau. À pied, on avance
/// dedans pour s'y accrocher ; avancer monte, reculer descend, un pas de côté ou un saut lâche.
/// </summary>
public sealed partial class Game
{
    /// <summary>Échelle : vaisseau, pièce, pied et sommet, normale vers l'extérieur (repère du vaisseau, autour du centre de masse).</summary>
    public sealed record Ladder(string Vessel, int Part, DVec3 Foot, DVec3 Top, DVec3 Out)
    {
        public double Height => (Top - Foot).Length();
    }

    public const double LadderMinHeight = 3.0, ClimbSpeed = 0.7, LadderReach = 1.0;

    /// <summary>Échelle tenue par l'astronaute actif et hauteur atteinte (m depuis le pied), ou null.</summary>
    public (Ladder Ladder, double Height)? Climbing { get; private set; }

    private readonly Dictionary<string, (int Parts, List<Ladder> List)> _ladders = [];
    private string _climber = "";

    /// <summary>Échelles d'un vaisseau posé (gardées tant que ses pièces ne changent pas).</summary>
    public List<Ladder> LaddersOf(Vessel v)
    {
        if (!v.Landed || v.IsDebris || v.Parts is [{ Id: "astronaute" }] || StationPart(v) is not null || Trains.ContainsKey(v.Id))
            return [];
        if (_ladders.TryGetValue(v.Id, out var cached) && cached.Parts == v.Parts.Count)
            return cached.List;
        var list = new List<Ladder>();
        var com = v.CenterOfMassLocal;
        var up = v.Attitude.Conjugate().Rotate(v.Position.Normalized());
        for (var i = 0; i < v.Parts.Count; i++)
        {
            var p = v.Parts[i];
            var box = p.Shape == "box";
            var (height, radius) = box ? (p.SizeY, Math.Max(p.SizeX, p.SizeZ) * 0.5) : (p.Height, p.MaxRadius);
            // Pièce dressée (son axe Y suit la verticale) assez haute pour une échelle.
            if (height < LadderMinHeight || p.Rotation.Rotate(DVec3.UnitY).Dot(up) < 0.95 || p.Module<WheelModule>() is not null)
                continue;
            var center = p.Position - com;
            var away = center - up * center.Dot(up);
            var outward = away.LengthSquared() > 0.25 ? away.Normalized() : up.AnyPerpendicular().Normalized();
            var foot = center - up * (height * 0.5) + outward * (radius + 0.25);
            list.Add(new Ladder(v.Id, i, foot, foot + up * height, outward));
        }
        _ladders[v.Id] = (v.Parts.Count, list);
        return list;
    }

    /// <summary>Point d'une échelle dans le repère inertiel (relatif au corps), à <paramref name="h"/> m du pied.</summary>
    private DVec3 LadderPoint(Ladder l, Vessel owner, double h) =>
        owner.Position + owner.Attitude.Rotate(l.Foot + (l.Top - l.Foot).Normalized() * h);

    /// <summary>Échelle au pied de laquelle (ou le long de laquelle) se tient l'astronaute à pied (1 m), avec sa hauteur.</summary>
    public (Ladder Ladder, double Height)? NearbyLadder()
    {
        if (!IsEva || Climbing is not null)
            return null;
        var feet = Vessel.Position - Vessel.Position.Normalized() * 0.95;
        foreach (var o in Others.Where(o => o.RefBody == Vessel.RefBody && o.Landed && (o.Position - Vessel.Position).Length() < o.BoundingRadius + 20.0))
            foreach (var l in LaddersOf(o))
            {
                var foot = LadderPoint(l, o, 0.0);
                var axis = o.Attitude.Rotate((l.Top - l.Foot).Normalized());
                var along = (feet - foot).Dot(axis);
                var off = feet - foot - axis * along;
                if (along > -0.5 && along < l.Height - 0.5 && off.Length() < LadderReach + 0.45)
                    return (l, Math.Max(along, 0.0));
            }
        return null;
    }

    /// <summary>
    /// Échelle tenue : avancer monte, reculer descend (0,7 m/s ; plus vite en faible pesanteur),
    /// un pas de côté ou un saut lâche ; au pied, reculer pose les pieds. Vrai si l'astronaute est sur une échelle.
    /// </summary>
    private bool ClimbLadder(double dt)
    {
        var v = Vessel;
        if (_climber != v.Id)
            Climbing = null; // autre astronaute aux commandes : il n'est pas sur l'échelle
        if (Climbing is not { } c || VesselById(c.Ladder.Vessel) is not { } owner)
        {
            // S'accrocher : avancer vers l'échelle toute proche.
            if (v.Translate.Y > 0.5 && NearbyLadder() is { } near && VesselById(near.Ladder.Vessel) is { } holder)
            {
                var facing = v.Attitude.Rotate(DVec3.UnitZ);
                if (facing.Dot(-holder.Attitude.Rotate(near.Ladder.Out)) > 0.6)
                {
                    Climbing = (near.Ladder, near.Height);
                    _climber = v.Id;
                    Log($"Sur l'échelle de {holder.Name}");
                    SuitAnimation.SetLadder(v, true);
                    return true;
                }
            }
            return false;
        }
        var gravityScale = Math.Clamp(Math.Sqrt(9.81 / Math.Max(owner.RefBody.SurfaceGravity(), 0.5)), 1.0, 2.0);
        var height = c.Height + Math.Clamp(v.Translate.Y, -1.0, 1.0) * ClimbSpeed * gravityScale * dt;
        var leave = Math.Abs(v.Translate.X) > 0.5 || v.Translate.Z > 0.5 || height < -0.05;
        height = Math.Clamp(height, 0.0, c.Ladder.Height - 1.0);
        var outward = owner.Attitude.Rotate(c.Ladder.Out);
        var up = v.Position.Normalized();
        if (leave)
        {
            // Lâcher : un pas en arrière de l'échelle, les pieds retombent au sol.
            Climbing = null;
            SuitAnimation.SetLadder(v, false);
            v.Position += outward * 0.4;
            v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + outward * 0.3;
            return true;
        }
        Climbing = (c.Ladder, height);
        // Corps contre l'échelle, face à elle ; les pieds sur l'échelon atteint.
        var feet = LadderPoint(c.Ladder, owner, height) + outward * 0.35;
        v.Position = feet + up * 0.95;
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position) + up * (Math.Clamp(v.Translate.Y, -1.0, 1.0) * ClimbSpeed * gravityScale);
        var face = -(outward - up * outward.Dot(up)).Normalized();
        v.Attitude = DQuat.FromBasis(up.Cross(face), up, face).Normalized();
        v.AngularVelocity = DVec3.Zero;
        return true;
    }

    /// <summary>Échelles des modules à moins de 300 m de la caméra.</summary>
    private void AppendLadders(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        var bodyAbs = System.AbsolutePosition(Vessel.RefBody, ut);
        foreach (var o in Others.Append(Vessel))
        {
            if (o.RefBody != Vessel.RefBody || UnderConstruction(o) || (bodyAbs + o.Position - camPos).Length() > 300.0)
                continue;
            foreach (var l in LaddersOf(o))
            {
                var axis = (l.Top - l.Foot).Normalized();
                var side = axis.Cross(l.Out).Normalized();
                var q = o.Attitude * DQuat.FromBasis(side, axis, l.Out);
                VesselMesh.AddModel(scene, PartModel.LadderModel(l.Height), bodyAbs + o.Position + o.Attitude.Rotate(l.Foot) - camPos, q.Normalized());
            }
        }
    }
}
