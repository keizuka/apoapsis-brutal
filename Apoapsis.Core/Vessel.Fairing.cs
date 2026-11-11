namespace Apoapsis.Core;

/// <summary>
/// Coiffes : forme recalculée à chaque reconstruction (tout ce qui est posé au-dessus
/// de la base), charge marquée à l'abri, largage en deux demi-coques à l'étage de la coiffe.
/// </summary>
public sealed partial class Vessel
{
    /// <summary>Façonne les coiffes en place et marque les pièces qu'elles (ou une enveloppe) abritent.</summary>
    private void ComputeFairings()
    {
        foreach (var p in Parts)
            p.Shielded = false;

        foreach (var b in Parts)
        {
            if (b.Module<FairingModule>() is not { Deployed: false, Half: 0 } f)
                continue;
            var inv = b.Rotation.Conjugate();
            var payload = new List<(DVec3 Pos, DQuat Rot, Part Template)>();
            var enclosed = new List<Part>();
            foreach (var q in Parts)
            {
                if (q == b)
                    continue;
                var local = inv.Rotate(q.Position - b.Position);
                var lateral = new DVec3(local.X, 0.0, local.Z).Length();
                if (local.Y <= b.Height * 0.5 - 0.01 || lateral > b.RadiusTop * 4.0 + 1.0)
                    continue;
                payload.Add((local, inv * q.Rotation, q));
                enclosed.Add(q);
            }
            f.Shape(b, payload);
            foreach (var q in enclosed)
                q.Shielded = true;
        }

        // Enveloppe fixe (SLA) : tronc de cône qui abrite ce qui est logé dedans, jusqu'à l'ouverture.
        foreach (var b in Parts)
        {
            if (!b.Shroud || b.Module<DecouplerModule>() is { Fired: true })
                continue;
            var inv = b.Rotation.Conjugate();
            foreach (var q in Parts)
            {
                if (q == b)
                    continue;
                var local = inv.Rotate(q.Position - b.Position);
                var t = (local.Y + b.Height * 0.5) / Math.Max(b.Height, 1e-6);
                var lateral = new DVec3(local.X, 0.0, local.Z).Length();
                if (t > 0.0 && t < 1.0 && lateral < b.Radius + (b.RadiusTop - b.Radius) * t)
                    q.Shielded = true;
            }
        }
    }

    /// <summary>Ouvre une coiffe : deux demi-coques larguées de part et d'autre, la charge est à nu.</summary>
    public List<Vessel> Jettison(Part fairingBase, FairingModule f)
    {
        var debris = new List<Vessel>();
        if (f.Profile.Count < 2)
        {
            f.Deployed = true;
            return debris;
        }

        var comBefore = CenterOfMassLocal;
        f.Deployed = true;
        foreach (var side in new[] { -1, 1 })
        {
            var shell = MakeFairingShell(fairingBase, f.Profile, f.ShellMass * 0.5, side);
            var vessel = new Vessel
            {
                Name = Name + " (coiffe)",
                RefBody = RefBody,
                IsDebris = true,
                CurrentStage = -1,
                Ut = Ut,
                Attitude = Attitude,
                Position = Position,
                Velocity = Velocity,
                Ground = Ground,
            };
            vessel.Parts.Add(shell);
            vessel.Rebuild();
            vessel.Position = Position + Attitude.Rotate(vessel.CenterOfMassLocal - comBefore);

            // Écartées de 4 m/s et basculant vers l'extérieur.
            var outward = Attitude.Rotate(fairingBase.Rotation.Rotate(DVec3.UnitX * side));
            vessel.Velocity = Velocity + outward * 4.0;
            vessel.AngularVelocity = AngularVelocity + fairingBase.Rotation.Rotate(DVec3.UnitZ) * (-0.4 * side);
            debris.Add(vessel);
        }
        Rebuild();
        Position += Attitude.Rotate(CenterOfMassLocal - comBefore);
        Events.Add("coiffe larguée");
        return debris;
    }

    /// <summary>
    /// Demi-coque (côté <paramref name="side"/> = ±X de la base) : une pièce à part
    /// entière, centrée sur son centre de masse approché, dont le profil reste exprimé
    /// dans le repère de la base (décalé de <see cref="FairingModule.Origin"/>).
    /// </summary>
    public static Part MakeFairingShell(Part fairingBase, List<(double R, double Y)> profile, double mass, int side)
    {
        var top = profile.Max(p => p.Y);
        var bottom = profile.Min(p => p.Y);
        var rMax = profile.Max(p => p.R);
        // Centre de masse d'une demi-coque mince : à 2R/π de l'axe, à mi-hauteur.
        var centerLocal = new DVec3(side * 2.0 * rMax / Math.PI, (top + bottom) * 0.5, 0.0);
        var shell = new Part
        {
            Id = fairingBase.Id + "#coque",
            Name = "Demi-coiffe",
            Category = fairingBase.Category,
            Shape = "fairing_half",
            Height = top - bottom,
            Radius = rMax * 0.5,
            RadiusTop = rMax * 0.5,
            DryMass = 0.0,
            Drag = 0.6,
            DragBase = 0.9,
            Cr = fairingBase.Cr, Cg = fairingBase.Cg, Cb = fairingBase.Cb,
            Position = fairingBase.Position + fairingBase.Rotation.Rotate(centerLocal),
            Rotation = fairingBase.Rotation,
        };
        var f = new FairingModule
        {
            Profile = [.. profile],
            Half = side,
            Deployed = true,
            ShellMass = mass,
            MaxRadius = rMax,
            Origin = -centerLocal,
            Part = shell,
        };
        shell.Modules = [f];
        return shell;
    }
}
