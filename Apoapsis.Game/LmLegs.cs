using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Jambes du LM : repliées contre l'étage de descente tant qu'il est dans l'adaptateur (SLA), elles se déploient en cinq
/// secondes une fois le LM extrait, comme sur le vrai. Le modèle (d'un seul tenant) est découpé à 2,65 m de l'axe : au-delà,
/// les jambes et leurs patins, regroupés en quatre par leur direction, pivotent vers le haut autour d'une charnière au
/// bord de la caisse.
/// </summary>
public static class LmLegs
{
    public const string PartId = "apollo_lm_descente";
    private const double Cut = 2.65, FoldDegrees = 70.0, Seconds = 5.0;

    /// <summary>APOAPSIS_JAMBES=0..1 : repli imposé (captures).</summary>
    private static readonly double? Forced = double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_JAMBES"),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : null;

    public sealed record Split(PartModel Body, (PartModel Model, DVec3 Hinge, DVec3 Axis)[] Legs);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartModel, Split> Splits = new();

    private sealed class State
    {
        public double Fold = 1.0;
        public long Ticks;
        public bool Seen;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Part, State> States = new();

    /// <summary>Repli des jambes (1 replié … 0 déployé), mené en temps réel : déploiement une fois le LM hors du SLA.</summary>
    public static double Fold(Vessel vessel, Part part)
    {
        var st = States.GetOrCreateValue(part);
        var now = global::System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = st.Ticks == 0 ? 0.0 : Math.Clamp((now - st.Ticks) / (double)global::System.Diagnostics.Stopwatch.Frequency, 0.0, 0.1);
        st.Ticks = now;
        var stowed = part.Shielded || vessel.Parts.Any(p => p.Id == "apollo_sla");
        // Premier dessin : la position du moment, sans animation (sauvegarde rechargée, LM déjà sorti).
        if (!st.Seen)
            (st.Fold, st.Seen) = (stowed ? 1.0 : 0.0, true);
        st.Fold = Math.Clamp(st.Fold + (stowed ? dt : -dt) / Seconds, 0.0, 1.0);
        return Forced ?? st.Fold;
    }

    /// <summary>Caisse et quatre jambes du modèle de l'étage de descente (repère de la pièce).</summary>
    public static Split Of(PartModel model) => Splits.GetValue(model, Build);

    private static Split Build(PartModel model)
    {
        bool Out(int i) => Math.Sqrt(model.Positions[i].X * model.Positions[i].X + model.Positions[i].Z * model.Positions[i].Z) > Cut;
        // Direction moyenne des jambes : on cale quatre secteurs de 90° sur le premier sommet au-delà de la coupe.
        var first = Enumerable.Range(0, model.Positions.Count).FirstOrDefault(Out);
        var a0 = Math.Atan2(model.Positions[first].Z, model.Positions[first].X);
        int Sector(DVec3 p)
        {
            var a = Math.Atan2(p.Z, p.X) - a0 + Math.PI / 4.0;
            return ((int)Math.Floor(a / (Math.PI / 2.0)) % 4 + 4) % 4;
        }
        var body = new bool[model.Positions.Count];
        var legs = new bool[4][];
        for (var k = 0; k < 4; k++)
            legs[k] = new bool[model.Positions.Count];
        for (var t = 0; t + 2 < model.Indices.Count; t += 3)
        {
            var (a, b, c) = (model.Indices[t], model.Indices[t + 1], model.Indices[t + 2]);
            if (Out(a) && Out(b) && Out(c))
            {
                var s = Sector((model.Positions[a] + model.Positions[b] + model.Positions[c]) / 3.0);
                legs[s][a] = legs[s][b] = legs[s][c] = true;
            }
            else
                body[a] = body[b] = body[c] = true;
        }
        var one = new DVec3(1.0, 1.0, 1.0);
        var parts = new (PartModel, DVec3, DVec3)[4];
        for (var k = 0; k < 4; k++)
        {
            var dir = new DVec3(Math.Cos(a0 + k * Math.PI / 2.0), 0.0, Math.Sin(a0 + k * Math.PI / 2.0));
            // Charnière au bord de la caisse, en haut du faisceau de la jambe ; axe tangent.
            var top = Enumerable.Range(0, model.Positions.Count).Where(i => legs[k][i]).Select(i => model.Positions[i].Y).DefaultIfEmpty(0.0).Max();
            parts[k] = (Models.ModelLibrary.Place(model, one, DQuat.Identity, DVec3.Zero, keep: legs[k]), dir * Cut + DVec3.UnitY * top, DVec3.UnitY.Cross(dir));
        }
        return new Split(Models.ModelLibrary.Place(model, one, DQuat.Identity, DVec3.Zero, keep: body), parts);
    }

    /// <summary>
    /// Échelle du LM, sur la jambe avant (celle des hublots et de l'écoutille, côté +X du modèle), le long de la jambe
    /// principale : du premier barreau, 80 cm au-dessus du patin, au porche sous l'écoutille, en haut de l'étage de
    /// descente ; et sa normale vers l'extérieur (repère de la pièce).
    /// </summary>
    public static (DVec3 Foot, DVec3 Top, DVec3 Out)? Ladder(PartModel model)
    {
        var split = Of(model);
        if (split.Legs.Length == 0 || split.Body.Positions.Count == 0)
            return null;
        var front = split.Legs.MaxBy(l => l.Hinge.X / Math.Max(l.Hinge.Length(), 1e-9));
        if (front.Model.Positions.Count == 0)
            return null;
        var dir = new DVec3(front.Hinge.X, 0.0, front.Hinge.Z).Normalized();
        var reach = front.Model.Positions.Max(p => Math.Sqrt(p.X * p.X + p.Z * p.Z));
        var pad = dir * reach + DVec3.UnitY * front.Model.Positions.Min(p => p.Y);
        var porch = dir * (Cut - 0.35) + DVec3.UnitY * (split.Body.Positions.Max(p => p.Y) - 0.15);
        var along = (porch - pad).Normalized();
        return (pad + along * 0.8, porch, dir);
    }

    /// <summary>Rotation d'une jambe pour un repli donné (autour de sa charnière, repère de la pièce) : le patin remonte.</summary>
    public static DQuat Turn(DVec3 axis, double fold)
    {
        var t = fold * fold * (3.0 - 2.0 * fold);
        return DQuat.FromAxisAngle(axis, -t * FoldDegrees * Math.PI / 180.0);
    }
}
