using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Séparations visibles : rétrofusées du S-IC qui l'écartent, moteurs de tassement (ullage) du S-II qui plaquent ses
/// ergols au fond des réservoirs, interétage qui tombe en tournant, tour de sauvetage qui s'en va sur son moteur.
/// Flammes passagères attachées à une pièce (repère de la pièce), poussée éventuelle sur leur vaisseau.
/// </summary>
public sealed partial class Game
{
    /// <summary>Flamme passagère : vaisseau et pièce porteurs, sortie et direction du jet (repère de la pièce), taille, fin.</summary>
    private sealed record TransientFlame(Vessel Host, Part Part, DVec3 Exit, DVec3 Direction, double Radius, double Length, uint Color,
        double Until, double Push, DVec3 PushDirection = default);

    private readonly List<TransientFlame> _flames = [];

    /// <summary>Flammes passagères allumées sur <paramref name="v"/> (rétrofusées, moteurs de tassement, tour).</summary>
    public int TransientFlames(Vessel v) => _flames.Count(f => f.Host == v);
    private readonly HashSet<Vessel> _seenDebris = [];

    /// <summary>Repère les débris apparus depuis la dernière image et leur donne leur effet de séparation.</summary>
    private void UpdateSeparations(double dt)
    {
        foreach (var d in Debris)
            if (_seenDebris.Add(d))
                OnSeparated(d);
        _seenDebris.RemoveWhere(d => !Debris.Contains(d));
        var ut = System.Ut;
        _flames.RemoveAll(f => ut >= f.Until || !f.Host.Parts.Contains(f.Part));
        // Moteur de la tour de sauvetage : il l'emmène loin du lanceur.
        foreach (var f in _flames.Where(f => f.Push > 0.0))
            f.Host.Velocity += f.PushDirection * (f.Push * dt);
    }

    private void OnSeparated(Vessel debris)
    {
        var ut = System.Ut;
        var flame = MeshVertex.Rgba(1f, 0.75f, 0.35f, 0f);
        if (debris.Parts.FirstOrDefault(p => p.Id == "saturn_s1c") is { } s1c)
        {
            // Huit rétrofusées dans la jupe avant du S-IC, tirées vers l'avant pendant une seconde.
            for (var k = 0; k < 8; k++)
            {
                var a = (k + 0.5) * Math.PI / 4.0;
                var ring = new DVec3(Math.Cos(a) * s1c.Radius * 0.9, s1c.Height * 0.5 - 1.5, Math.Sin(a) * s1c.Radius * 0.9);
                _flames.Add(new TransientFlame(debris, s1c, ring, DVec3.UnitY, 0.35, 9.0, flame, ut + 1.0, 0.0));
            }
            debris.Velocity -= debris.Nose * 3.0;
            // Moteurs de tassement du S-II : quatre petits jets vers l'arrière pendant trois secondes.
            if (Vessel.Parts.FirstOrDefault(p => p.Id == "saturn_s2") is { } s2)
                for (var k = 0; k < 4; k++)
                {
                    var a = k * Math.PI / 2.0 + Math.PI / 4.0;
                    var at = new DVec3(Math.Cos(a) * s2.Radius * 1.02, -s2.Height * 0.5 + 1.0, Math.Sin(a) * s2.Radius * 1.02);
                    _flames.Add(new TransientFlame(Vessel, s2, at, -DVec3.UnitY, 0.22, 5.0, MeshVertex.Rgba(1f, 0.92f, 0.85f, 0f), ut + 3.0, 0.0));
                }
        }
        // Interétage : il tombe en tournant sur lui-même.
        if (debris.Parts.Any(p => p.Id == "saturn_interetage") && !debris.Parts.Any(p => p.Id == "saturn_s1c"))
            debris.AngularVelocity = new DVec3(0.35, 0.15, -0.25);
        // Tour de sauvetage : son moteur s'allume trois secondes (quatre tuyères inclinées sous la tour).
        if (debris.Parts.FirstOrDefault(p => p.Id == "apollo_les") is { } les)
        {
            // Le « nez » d'un débris est celui de sa pièce racine : on pousse la tour à l'opposé du lanceur.
            var away = debris.Position - Vessel.Position;
            away = away.LengthSquared() > 1e-6 ? away.Normalized() : Vessel.Nose;
            for (var k = 0; k < 4; k++)
            {
                var a = k * Math.PI / 2.0;
                var dir = new DVec3(Math.Cos(a) * 0.55, -1.0, Math.Sin(a) * 0.55).Normalized();
                var at = new DVec3(Math.Cos(a) * 0.45, -les.Height * 0.5 + 2.4, Math.Sin(a) * 0.45);
                _flames.Add(new TransientFlame(debris, les, at, dir, 0.25, 7.0, MeshVertex.Rgba(1f, 0.93f, 0.72f, 0f), ut + 3.0, k == 0 ? 30.0 : 0.0, away));
            }
            debris.AngularVelocity = new DVec3(0.05, 0.0, 0.08);
        }
    }

    /// <summary>Dessine les flammes passagères (repère relatif à la caméra).</summary>
    private void AppendTransientFlames(SceneView scene, DVec3 camPos, double ut)
    {
        foreach (var f in _flames)
        {
            var v = f.Host;
            var abs = System.AbsolutePosition(v.RefBody, ut) + v.Position;
            if ((abs - camPos).Length() > 30e3)
                continue;
            var q = v.Attitude * f.Part.Rotation;
            var exit = abs - camPos + v.Attitude.Rotate(f.Part.Position - v.CenterOfMassLocal) + q.Rotate(f.Exit);
            // Flamme qui faiblit sur sa dernière demi-seconde.
            var fade = Math.Clamp((f.Until - ut) / 0.5, 0.2, 1.0);
            VesselMesh.AddFlame(scene, exit, q.Rotate(f.Direction), f.Radius, f.Length * fade, f.Color);
        }
    }
}
