using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Grue de rover : soulève un module posé à portée, le porte suspendu au crochet pendant
/// que le rover roule, et le redépose debout au sol (pour rapprocher les modules à relier).
/// </summary>
public sealed partial class Game
{
    /// <summary>Modules suspendus : identifiant du module → vaisseau porteur, pièce grue, attitude relative au porteur.</summary>
    public Dictionary<string, (string Crane, int Part, DQuat Relative)> Carried { get; } = [];

    /// <summary>Longueur d'élingue entre le crochet et le haut du module (m).</summary>
    private const double Sling = 0.4;

    public static (int Index, CraneModule Crane)? CraneOf(Vessel v)
    {
        for (var i = 0; i < v.Parts.Count; i++)
            if (v.Parts[i].Module<CraneModule>() is { } c)
                return (i, c);
        return null;
    }

    public bool IsCarried(Vessel v) => Carried.ContainsKey(v.Id);

    /// <summary>Module que porte la grue de <paramref name="rover"/>, s'il y en a un.</summary>
    public Vessel? LoadOf(Vessel rover) =>
        Carried.Where(kv => kv.Value.Crane == rover.Id).Select(kv => VesselById(kv.Key)).FirstOrDefault(v => v is not null);

    /// <summary>Crochet de la grue (repère inertiel, par rapport au corps).</summary>
    public static DVec3 HookPosition(Vessel rover, int index, CraneModule crane)
    {
        var part = rover.Parts[index];
        return rover.Position + rover.Attitude.Rotate(part.Position + part.Rotation.Rotate(crane.Hook) - rover.CenterOfMassLocal);
    }

    /// <summary>Modules posés que la grue peut prendre : à portée du crochet et pas trop lourds.</summary>
    public IEnumerable<(Vessel Load, double Distance)> LiftCandidates(Vessel rover)
    {
        if (CraneOf(rover) is not { } crane || LoadOf(rover) is not null)
            yield break;
        var hook = HookPosition(rover, crane.Index, crane.Crane);
        foreach (var o in Others)
        {
            if (o.IsDebris || !o.Landed || IsCarried(o) || o.RefBody != rover.RefBody || o.Mass > crane.Crane.Capacity)
                continue;
            var flat = o.Position - hook;
            var up = hook.Normalized();
            var horizontal = (flat - up * flat.Dot(up)).Length();
            if (horizontal <= crane.Crane.Reach)
                yield return (o, horizontal);
        }
    }

    /// <summary>Soulève un module ; renvoie "" ou la raison du refus.</summary>
    public string Lift(Vessel rover, Vessel load)
    {
        if (CraneOf(rover) is not { } crane)
            return "Pas de grue à bord.";
        if (LoadOf(rover) is not null)
            return "La grue porte déjà un module.";
        if (load == Vessel)
            return "On ne soulève pas le vaisseau qu'on pilote.";
        if (!LiftCandidates(rover).Any(c => c.Load == load))
            return load.Mass > crane.Crane.Capacity
                ? $"Trop lourd : {load.Mass / 1000.0:0.0} t (grue : {crane.Crane.Capacity / 1000.0:0.0} t)."
                : $"Hors de portée (crochet : {crane.Crane.Reach:0} m).";
        foreach (var link in Links.Where(l => l.A == load.Id || l.B == load.Id).ToList())
            Unlink(link);
        Carried[load.Id] = (rover.Id, crane.Index, (rover.Attitude.Conjugate() * load.Attitude).Normalized());
        rover.CarriedMass = load.Mass; // la charge pèse sur le rover
        rover.Rebuild();
        UpdateCarried();
        Log($"Grue : prise de {load.Name}");
        return "";
    }

    /// <summary>Dépose le module porté, debout sur le sol sous le crochet.</summary>
    public string Drop(Vessel rover)
    {
        if (LoadOf(rover) is not { } load || CraneOf(rover) is not { } crane)
            return "La grue ne porte rien.";
        Carried.Remove(load.Id);
        rover.CarriedMass = 0.0;
        rover.Rebuild();
        var hook = HookPosition(rover, crane.Index, crane.Crane);
        PlaceOnGround(load, BodyFrame.At(load.RefBody, System.Ut).ToBody(hook));
        Log($"Grue : dépose de {load.Name}");
        return "";
    }

    /// <summary>
    /// Pose un vaisseau au sol à cette direction (repère du corps), dans son attitude actuelle
    /// redressée sur la verticale locale, son point le plus bas 20 cm au-dessus du terrain.
    /// </summary>
    public void PlaceOnGround(Vessel v, DVec3 bodyDirection)
    {
        var frame = BodyFrame.At(v.RefBody, System.Ut);
        var dir = bodyDirection.Normalized();
        var up = frame.ToInertial(dir);
        var field = GroundFor(v.RefBody)?.Field;
        var surface = field is null ? v.RefBody.Radius : field.Radius + field.Height(dir);
        // Garde le cap : l'axe local le plus proche de la verticale devient la verticale.
        var localUp = v.Attitude.RotateInverse(up);
        var axis = new[] { DVec3.UnitX, -DVec3.UnitX, DVec3.UnitY, -DVec3.UnitY, DVec3.UnitZ, -DVec3.UnitZ }.MaxBy(a => a.Dot(localUp));
        v.Attitude = (DQuat.FromTo(v.Attitude.Rotate(axis), up) * v.Attitude).Normalized();
        var (bottom, _) = Extent(v, axis);
        v.Position = up * (surface + 0.2 - bottom);
        v.Velocity = Vessel.SurfaceVelocity(v.RefBody, v.Position);
        v.AngularVelocity = DVec3.Zero;
        v.RestoreGroundState(landed: true, crashed: false);
    }

    /// <summary>Modules suspendus : suivent le crochet de leur porteur (après la physique du pas).</summary>
    private void UpdateCarried()
    {
        foreach (var (id, (craneId, index, relative)) in Carried.ToList())
        {
            var load = VesselById(id);
            var rover = VesselById(craneId);
            if (load is null || rover is null || index >= rover.Parts.Count || rover.Parts[index].Module<CraneModule>() is not { } crane)
            {
                Carried.Remove(id);
                continue;
            }
            if (Math.Abs(rover.CarriedMass - load.Mass) > 1.0)
            {
                rover.CarriedMass = load.Mass; // relu d'une sauvegarde, ou charge qui a changé
                rover.Rebuild();
            }
            var hook = HookPosition(rover, index, crane);
            var up = hook.Normalized();
            load.Attitude = (rover.Attitude * relative).Normalized();
            var (_, top) = Extent(load, load.Attitude.RotateInverse(up));
            load.Position = hook - up * (top + Sling);
            load.Velocity = rover.Velocity;
            load.AngularVelocity = DVec3.Zero;
            // Reste « posé » pour le moteur (il tourne avec le sol, pas d'orbite), mais ne fore ni ne se raccorde.
            load.RestoreGroundState(landed: true, crashed: false);
        }
    }

    /// <summary>Étendues déjà calculées : vaisseau, axe → nombre de pièces et masse au calcul, étendue.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vessel, Dictionary<DVec3, (int Parts, double Mass, double Min, double Max)>> Extents = new();

    /// <summary>Étendue du vaisseau le long d'un axe local, par rapport au centre de masse (coins des pièces ; en cache).</summary>
    private static (double Min, double Max) Extent(Vessel v, DVec3 localAxis)
    {
        var cache = Extents.GetOrCreateValue(v);
        if (cache.TryGetValue(localAxis, out var c) && c.Parts == v.Parts.Count && Math.Abs(c.Mass - v.Mass) < 1.0)
            return (c.Min, c.Max);
        var (min, max) = ComputeExtent(v, localAxis);
        cache[localAxis] = (v.Parts.Count, v.Mass, min, max);
        return (min, max);
    }

    private static (double Min, double Max) ComputeExtent(Vessel v, DVec3 localAxis)
    {
        var (min, max) = (double.MaxValue, double.MinValue);
        foreach (var p in v.Parts)
        {
            IEnumerable<DVec3> corners;
            if (p.Shape is "box" or "wing")
                corners = Enumerable.Range(0, 8).Select(i => new DVec3(
                    ((i & 1) == 0 ? -0.5 : 0.5) * p.SizeX, ((i & 2) == 0 ? -0.5 : 0.5) * p.SizeY, ((i & 4) == 0 ? -0.5 : 0.5) * p.SizeZ));
            else
                corners = Enumerable.Range(0, 16).Select(i =>
                {
                    var (s, c) = Math.SinCos(i % 8 * Math.PI / 4.0);
                    var r = i < 8 ? p.Radius : p.RadiusTop;
                    return new DVec3(c * r, (i < 8 ? -0.5 : 0.5) * p.Height, s * r);
                });
            foreach (var corner in corners)
            {
                var d = (p.Position + p.Rotation.Rotate(corner) - v.CenterOfMassLocal).Dot(localAxis);
                (min, max) = (Math.Min(min, d), Math.Max(max, d));
            }
        }
        return (min, max);
    }
}
