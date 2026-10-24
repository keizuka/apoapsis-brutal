using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Sortie extravéhiculaire : un astronaute (vaisseau d'une seule pièce, jetpack RCS)
/// sort à côté du poste habité ; il marche au sol (flèches, saut Page↑) et remonte à
/// bord d'un vaisseau habité à portée.
/// </summary>
public sealed partial class Game
{
    public const double BoardRange = 3.0;
    public const double WalkSpeed = 1.4;

    public bool IsEva => Vessel.Parts is [{ Id: "astronaute" }];

    /// <summary>Sort un astronaute du vaisseau actif (poste habité), qui reste là.</summary>
    public bool StartEva()
    {
        if (IsEva || IsPassenger || Vessel.Parts.FirstOrDefault(p => p.CrewCapacity > 0) is not { } cabin)
            return false;
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == "astronaute");
        if (entry.Craft is null || Vessel.FromCraft(entry.Craft, Catalog) is not { } eva)
            return false;

        var ship = Vessel;
        var cabinPos = ship.Position + ship.Attitude.Rotate(cabin.Position - ship.CenterOfMassLocal);
        var side = ship.Attitude.Rotate(DVec3.UnitX);
        eva.Name = "Astronaute";
        eva.RefBody = ship.RefBody;
        eva.Ground = ship.Ground;
        eva.Ut = ship.Ut;
        eva.CurrentStage = -1;
        eva.Velocity = ship.Velocity;
        eva.Position = cabinPos + side * (cabin.Radius + 1.0);
        if (ship.Landed && GroundFor(ship.RefBody) is { } ground)
        {
            // Au sol : debout à côté du vaisseau, les pieds sur le terrain.
            var up = eva.Position.Normalized();
            eva.Position -= up * (ground.HeightAbove(eva.Position, System.Ut) - 1.0);
            eva.Attitude = DQuat.FromTo(DVec3.UnitY, up);
        }
        else
            eva.Attitude = ship.Attitude;

        ship.Throttle = 0.0;
        ship.UserControl = DVec3.Zero;
        Others.Add(ship);
        Vessel = eva;
        Target = ship;
        Maneuvers.Nodes.Clear();
        Autopilot.Stop(ship);
        eva.RcsOn = true;
        eva.SetSas(SasMode.Stability);
        Log($"Sortie extravéhiculaire depuis {ship.Name}");
        return true;
    }

    /// <summary>Vaisseau habité dont une pièce est à portée de l'astronaute.</summary>
    public Vessel? BoardableShip()
    {
        if (!IsEva)
            return null;
        var p = Vessel.Position;
        return Others.Where(o => o.IsCrewed && o.RefBody == Vessel.RefBody).FirstOrDefault(o => o.Parts.Any(part =>
            (o.Position + o.Attitude.Rotate(part.Position - o.CenterOfMassLocal) - p).Length() < Math.Max(part.Radius, part.Height * 0.5) + BoardRange));
    }

    /// <summary>L'astronaute remonte à bord du vaisseau habité à portée.</summary>
    public bool Board()
    {
        if (BoardableShip() is not { } ship)
            return false;
        Others.Remove(ship);
        Vessel = ship;
        ship.Ground = GroundFor(ship.RefBody);
        Target = null;
        Log($"De retour à bord de {ship.Name}");
        return true;
    }

    /// <summary>Marche au sol (avant la physique) : flèches = direction, Page↑ = saut.</summary>
    private void Walk()
    {
        var v = Vessel;
        if (!IsEva || !(v.Landed || v.GroundedWheels > 0 || v.ContactCount > 0 || RadarAltitude < 0.3))
            return;
        var up = v.Position.Normalized();
        var ground = Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var forward = v.Attitude.Rotate(DVec3.UnitZ);
        var right = v.Attitude.Rotate(DVec3.UnitX);
        forward = (forward - up * forward.Dot(up)).Normalized();
        right = (right - up * right.Dot(up)).Normalized();
        var wish = forward * v.Translate.Y + right * v.Translate.X;
        if (wish.LengthSquared() > 1.0)
            wish = wish.Normalized();
        var vertical = (v.Velocity - ground).Dot(up);
        if (v.Translate.Z > 0.5 && vertical < 0.5)
            vertical = 2.0; // saut (1,2 m sur la Lune)
        if (wish.LengthSquared() > 1e-6 || v.Translate.Z > 0.5)
            v.Velocity = ground + wish * WalkSpeed + up * Math.Max(vertical, 0.0);
        // Debout : le nez suit la verticale.
        v.Attitude = DQuat.FromTo(v.Attitude.Rotate(DVec3.UnitY), up) * v.Attitude;
        v.AngularVelocity = DVec3.Zero;
    }
}
