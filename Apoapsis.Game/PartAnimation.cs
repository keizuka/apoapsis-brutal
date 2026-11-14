using System.Runtime.CompilerServices;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Animation des pièces mobiles des modules (<see cref="PartModel.Movings"/>) : activité de la
/// pièce (foreuse qui fore, usine qui produit, chantier), phase qui avance avec le temps du jeu
/// (figée en pause) et niveau lissé pour les glissements (la tarière descend, remonte).
/// </summary>
public static class PartAnimation
{
    private sealed class State
    {
        public double Ut = double.NaN;
        public double Phase;
        public double Level;
    }

    private static readonly ConditionalWeakTable<Part, State> States = new();

    /// <summary>
    /// Activité de la pièce, de 0 (à l'arrêt) à 1 (pleine marche) ; pour une voiture de chemin de
    /// fer, sa vitesse sur la voie (m/s), ce qui fait tourner les essieux à la bonne vitesse.
    /// </summary>
    public static double Activity(Vessel v, Part p)
    {
        if (p.Pattern is "locomotive" or "wagon")
            return (v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length();
        if (p.Module<DrillModule>() is { } drill)
            return drill.On && drill.LastRates.Values.Sum() > 0.0 ? 1.0 : 0.0;
        if (p.Module<ConverterModule>() is { } converter)
            return converter.On && converter.Load > 0.0 ? Math.Max(converter.Load, 0.3) : 0.0;
        if (p.Module("shipyard") is not null)
            return v.Landed || v.Parts.Any(q => q.Module<ColonyCoreModule>() is { Founded: true }) ? 1.0 : 0.0;
        return 0.0;
    }

    /// <summary>Avance la phase de la pièce jusqu'à l'heure du vaisseau ; renvoie (phase, niveau lissé).</summary>
    public static (double Phase, double Level) Advance(Vessel v, Part p)
    {
        var s = States.GetOrCreateValue(p);
        var dt = double.IsNaN(s.Ut) ? 0.0 : Math.Clamp(v.Ut - s.Ut, 0.0, 0.1); // accéléré : pas de saut visible
        s.Ut = v.Ut;
        var activity = Activity(v, p);
        s.Phase += dt * activity;
        // Le niveau suit l'activité en ~2 s (la tarière descend puis remonte doucement).
        s.Level += (Math.Min(activity, 1.0) - s.Level) * Math.Min(dt * 0.5, 1.0);
        return (s.Phase, s.Level);
    }

    /// <summary>Déplacement et rotation d'une pièce mobile pour cette phase et ce niveau.</summary>
    public static (DVec3 Offset, DQuat Turn) Pose(PartModel.Moving m, double phase, double level)
    {
        var angle = m.Spin != 0.0 ? phase * m.Spin
            : m.Sweep != 0.0 ? m.Sweep * Math.Sin(phase * 2.0 * Math.PI / m.Period) : 0.0;
        return (m.Slide * level, DQuat.FromAxisAngle(m.Axis, angle));
    }
}
