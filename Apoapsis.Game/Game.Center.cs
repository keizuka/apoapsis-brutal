using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Centre spatial à pied (projet space_center) : visite depuis le hall d'entrée, halls qui
/// ouvrent l'atelier, le hangar, le centre de mission ou la carte du réseau.
/// </summary>
public sealed partial class Game
{
    /// <summary>Distance (m) à laquelle un hall s'ouvre devant l'astronaute.</summary>
    public const double EntryRange = 4.0;

    /// <summary>Centre spatial du site choisi (ou du premier site qui en a un), null sinon.</summary>
    public SpaceCenter? CenterOf(LaunchSite? site = null)
    {
        site ??= Site is { Center: not null } chosen ? chosen : LaunchSite.All.FirstOrDefault(s => s.Center is not null);
        return site is null ? null : ComplexFor(site)?.Center;
    }

    /// <summary>
    /// Visite du centre spatial : un astronaute posé à l'arrivée (ancre Spawn.Lobby) du centre
    /// du site, dans le hall d'entrée. False si le site n'a pas de centre.
    /// </summary>
    public bool VisitCenter(string spawn = "Spawn.Lobby")
    {
        var site = Site is { Center: not null } chosen ? chosen : LaunchSite.All.FirstOrDefault(s => s.Center is not null);
        if (site is null)
            return false;
        Site = site;
        if (CenterOf(site) is not { } center || !center.Anchors.TryGetValue(spawn, out var anchor))
            return false;
        if (!Launch("astronaute"))
            return false;
        PlaceOnFoot(center, anchor.Position, anchor.Forward);
        Log($"Centre spatial : {center.Name}, à pied depuis le hall d'entrée");
        return true;
    }

    /// <summary>Pose l'astronaute actif debout en un point du centre, tourné vers forward.</summary>
    public void PlaceOnFoot(SpaceCenter center, DVec3 local, DVec3 forward)
    {
        var v = Vessel;
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        var feet = center.ToBody(local + new DVec3(0, 0.05, 0));
        var up = feet.Normalized();
        var fwd = center.DirectionToBody(new DVec3(forward.X, 0.0, forward.Z).LengthSquared() > 1e-9
            ? new DVec3(forward.X, 0.0, forward.Z).Normalized() : new DVec3(0, 0, -1));
        v.Position = frame.ToInertial(feet + up * (1.0 + 0.0));
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position);
        // astronaute : +Y = tête, +Z = devant (voir Walk)
        var right = fwd.Cross(up).Normalized();
        v.Attitude = DQuat.FromBasis(frame.ToInertial(-right), frame.ToInertial(up), frame.ToInertial(fwd));
        v.AngularVelocity = DVec3.Zero;
    }

    /// <summary>Hall du centre à portée de l'astronaute : ancre et scène, null sinon.</summary>
    public (string Anchor, string Scene)? NearbyEntry()
    {
        if (!IsEva || Site is not { Center: not null } || CenterOf(Site) is not { } center)
            return null;
        var frame = BodyFrame.At(Vessel.RefBody, System.Ut);
        var here = center.ToLocal(frame.ToBody(Vessel.Position));
        foreach (var (anchor, scene) in center.Entries)
        {
            if (!center.Anchors.TryGetValue(anchor, out var a))
                continue;
            var d = a.Position - here;
            if (Math.Sqrt(d.X * d.X + d.Z * d.Z) < EntryRange && Math.Abs(d.Y) < 3.0)
                return (anchor, scene);
        }
        return null;
    }
}
