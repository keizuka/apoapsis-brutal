using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Composition des trains : dételer le dernier wagon (il reste garé sur la voie, en rame sans
/// locomotive) et atteler une rame garée juste devant ou derrière un train arrêté.
/// </summary>
public sealed partial class Game
{
    /// <summary>Motrice (régionale ou grande vitesse) ; voiture ou wagon.</summary>
    public static bool IsMotor(Part p) => p.Pattern is "locomotive" or "maglev_motrice";
    public static bool IsCar(Part p) => p.Pattern is "wagon" or "maglev_voiture";

    /// <summary>Voitures du train (motrices, voitures et wagons).</summary>
    public static List<Part> Cars(Vessel v) => [.. v.Parts.Where(p => IsMotor(p) || IsCar(p))];

    /// <summary>
    /// Cale le bas de chaque voiture du train sur celui de la locomotive (roues sur les rails) : un train
    /// d'une ancienne partie, dont les voitures ont changé de hauteur, retrouve ses roues sur la voie.
    /// </summary>
    public static void AlignRailCars(Vessel v)
    {
        var cars = Cars(v);
        if (cars.Count < 2)
            return;
        // Le bas de la locomotive s'il y en a une, sinon de la plus basse.
        var bottom = cars.FirstOrDefault(IsMotor) is { } loco ? loco.Position.Z - loco.SizeZ * 0.5
            : cars.Min(p => p.Position.Z - p.SizeZ * 0.5);
        var moved = false;
        foreach (var car in cars.Where(p => Math.Abs(p.Position.Z - p.SizeZ * 0.5 - bottom) > 0.01))
        {
            car.Position = new DVec3(car.Position.X, car.Position.Y, bottom + car.SizeZ * 0.5);
            moved = true;
        }
        if (moved)
            v.Rebuild();
    }

    /// <summary>Dernier wagon (le plus loin de la locomotive, à l'arrière dans le repère du train).</summary>
    private static Part? LastCar(Vessel v) =>
        Cars(v).Where(p => IsCar(p) && p.Parent is not null).OrderBy(p => p.Position.Y).FirstOrDefault();

    /// <summary>Dételle le dernier wagon du train arrêté : il devient une rame garée sur la voie. "" ou la raison du refus.</summary>
    public string Uncouple(Vessel train)
    {
        if (!Trains.TryGetValue(train.Id, out var s) || Locomotive(train) is null)
            return "Ce n'est pas un train sur la voie.";
        if (Math.Abs(s.Speed) > 0.05)
            return "Arrête le train pour dételer.";
        if (LastCar(train) is not { } car)
            return "Plus de wagon à dételer.";
        var comBefore = train.CenterOfMassLocal;
        var rake = train.Decouple(car, 0.0);
        if (rake is null)
            return "Ce wagon ne se détache pas.";
        rake.IsDebris = false;
        rake.Name = $"Rame ({car.Name})";
        rake.Velocity = train.Velocity = Vessel.SurfaceVelocity(train.RefBody, train.Position);
        // Les centres de masse ont bougé le long du train (+Y = avant, sens Facing sur la voie).
        Trains[rake.Id] = new TrainState
        {
            Track = s.Track, S = s.S + s.Facing * (rake.CenterOfMassLocal.Y - comBefore.Y), Facing = s.Facing, State = "rame garée",
        };
        s.S += s.Facing * (train.CenterOfMassLocal.Y - comBefore.Y);
        Others.Add(rake);
        PlaceTrain(rake, Trains[rake.Id]);
        PlaceTrain(train, s);
        Log($"{train.Name} : {car.Name} dételé");
        return "";
    }

    /// <summary>Rame garée sur la même voie à moins de 15 m (d'un bout à l'autre) du train, sinon null.</summary>
    public (Vessel Rake, double Gap)? RakeNear(Vessel train)
    {
        if (!Trains.TryGetValue(train.Id, out var s))
            return null;
        foreach (var (id, other) in Trains)
        {
            if (id == train.Id || other.Track != s.Track || VesselById(id) is not { } rake || Locomotive(rake) is not null)
                continue;
            var gap = Math.Abs(other.S - s.S) - HalfLength(train) - HalfLength(rake);
            if (gap <= 15.0)
                return (rake, Math.Max(gap, 0.0));
        }
        return null;
    }

    /// <summary>Attelle la rame voisine au train arrêté (ses wagons rejoignent le train). "" ou la raison du refus.</summary>
    public string Couple(Vessel train)
    {
        if (!Trains.TryGetValue(train.Id, out var s) || Locomotive(train) is null)
            return "Ce n'est pas un train sur la voie.";
        if (Math.Abs(s.Speed) > 0.05)
            return "Arrête le train pour atteler.";
        if (RakeNear(train) is not { } near)
            return "Aucune rame garée à moins de 15 m.";
        var rake = near.Rake;
        var rakeState = Trains[rake.Id];
        var behind = (rakeState.S - s.S) * s.Facing < 0.0;
        // Les wagons de la rame passent dans le repère du train, collés au bout le plus proche.
        var (min, max) = Extent(train, DVec3.UnitY);
        var (rMin, rMax) = Extent(rake, DVec3.UnitY);
        var sameWay = rakeState.Facing == s.Facing;
        var oldCom = train.CenterOfMassLocal;
        var anchor = behind ? Cars(train).OrderBy(p => p.Position.Y).First() : Cars(train).OrderByDescending(p => p.Position.Y).First();
        var root = rake.Parts.FirstOrDefault(p => p.Parent is null) ?? rake.Parts[0];
        foreach (var q in rake.Parts)
        {
            // Position le long du train : la rame bout à bout, retournée si elle regarde dans l'autre sens.
            var local = q.Position - rake.CenterOfMassLocal;
            if (!sameWay)
                local = new DVec3(-local.X, -local.Y, local.Z);
            var shift = behind ? min - (sameWay ? rMax : -rMin) - 0.5 : max + (sameWay ? -rMin : rMax) + 0.5;
            q.Position = oldCom + local + DVec3.UnitY * shift;
            if (!sameWay)
                q.Rotation = (DQuat.FromAxisAngle(DVec3.UnitZ, Math.PI) * q.Rotation).Normalized();
        }
        root.Parent = anchor;
        anchor.Children.Add(root);
        train.Parts.AddRange(rake.Parts);
        rake.Parts.Clear();
        train.Rebuild();
        s.S += s.Facing * (train.CenterOfMassLocal.Y - oldCom.Y);
        Trains.Remove(rake.Id);
        Others.Remove(rake);
        PlaceTrain(train, s);
        Log($"{train.Name} : rame attelée ({Cars(train).Count} voitures)");
        return "";
    }
}
