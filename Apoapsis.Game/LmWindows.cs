using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Hublots du LM : le modèle de l'étage de remontée (d'un seul tenant, texture uniforme) a, à hauteur des yeux, deux
/// facettes inclinées vers l'avant, le bas et les côtés : les deux hublots triangulaires du vrai LM. Elles passent en verre
/// (<see cref="PartModel.Glass"/>, transparent) ; derrière, une cabine sombre et l'équipage debout.
/// </summary>
public static class LmWindows
{
    public const string PartId = "apollo_lm_remontee";

    /// <summary>APOAPSIS_LM_HUBLOTS=rouge : facettes retenues peintes en rouge (mise au point).</summary>
    private static readonly bool Debug = Environment.GetEnvironmentVariable("APOAPSIS_LM_HUBLOTS") == "rouge";

    /// <summary>APOAPSIS_LM_HUBLOTS=ouvert : pas de vitre du tout (mise au point de la cabine).</summary>
    private static readonly bool Open = Environment.GetEnvironmentVariable("APOAPSIS_LM_HUBLOTS") == "ouvert";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartModel, PartModel> Cache = new();

    /// <summary>Facette d'un hublot : normale vers l'avant (+X), un peu vers le bas, nettement de côté, à hauteur des yeux.</summary>
    private static bool Window(DVec3 n, DVec3 center) =>
        n.X > 0.75 && Math.Abs(n.Z) is > 0.3 and < 0.7 && n.Y is > -0.4 and < -0.05 && center.Y is > -0.3 and < 0.9 && center.X > 1.2;

    /// <summary>Hublots trouvés : centre et normale (vers le dehors, repère de la pièce), un par côté.</summary>
    public static List<(DVec3 Center, DVec3 Normal)> Panes(PartModel model)
    {
        Of(model);
        lock (PaneCache)
            return PaneCache.TryGetValue(model, out var p) ? p : [];
    }

    private static readonly Dictionary<PartModel, List<(DVec3, DVec3)>> PaneCache = [];
    private static readonly Dictionary<int, PartModel> Backings = [];

    /// <summary>Fond sombre derrière un hublot (repère du hublot : Z vers le dehors), pour ne pas voir à travers la coque.</summary>
    public static PartModel Backing
    {
        get
        {
            lock (Backings)
            {
                if (!Backings.TryGetValue(0, out var m))
                {
                    m = new PartModel { Material = PartModel.Mat.Plain };
                    m.Box(DVec3.Zero, PartModel.Axes, new DVec3(1.1, 1.1, 0.03), PartModel.Color(0.16, 0.17, 0.18, Finish.Matte));
                    Backings[0] = m;
                }
                return m;
            }
        }
    }

    /// <summary>Plafonnier (repère d'un hublot : Z vers le dehors) : un peu au-dessus et en retrait de la vitre.</summary>
    public static readonly DVec3 LampOffset = new(0.0, 0.35, -0.5);

    /// <summary>Modèle de l'étage de remontée avec ses hublots en verre (ou en rouge, mise au point).</summary>
    public static PartModel Of(PartModel model) => Cache.GetValue(model, Build);

    private static PartModel Build(PartModel model)
    {
        var glass = new bool[model.Indices.Count / 3];
        for (var t = 0; t + 2 < model.Indices.Count; t += 3)
        {
            var (a, b, c) = (model.Positions[model.Indices[t]], model.Positions[model.Indices[t + 1]], model.Positions[model.Indices[t + 2]]);
            var cr = (b - a).Cross(c - a);
            glass[t / 3] = cr.LengthSquared() > 1e-12 && Window(cr.Normalized(), (a + b + c) / 3.0);
        }
        var hull = new PartModel();
        var pane = new PartModel { Material = PartModel.Mat.Canopy };
        var (mapH, mapP) = (new Dictionary<int, int>(), new Dictionary<int, int>());
        int Copy(PartModel into, Dictionary<int, int> map, int i, uint? color)
        {
            if (map.TryGetValue(i, out var j))
                return j;
            var (u, v, layer) = model.Tex[i];
            // Verre : matière de verrière (passe transparente), sans texture.
            return map[i] = into == pane
                ? into.AddVertex(model.Positions[i], model.Normals[i], color ?? model.Colors[i], 0f, 0f, -1f, PartModel.Mat.Canopy)
                : into.AddVertex(model.Positions[i], model.Normals[i], color ?? model.Colors[i], u, v, layer, model.Materials[i]);
        }
        var red = PartModel.Color(1.0, 0.0, 0.0, Finish.Matte);
        var tint = PartModel.Color(0.7, 0.78, 0.85, Finish.Glass);
        for (var t = 0; t + 2 < model.Indices.Count; t += 3)
        {
            var isGlass = glass[t / 3];
            var (into, map) = isGlass && !Debug ? (pane, mapP) : (hull, mapH);
            uint? color = isGlass ? (Debug ? red : tint) : null;
            var (ia, ib, ic) = (Copy(into, map, model.Indices[t], color), Copy(into, map, model.Indices[t + 1], color), Copy(into, map, model.Indices[t + 2], color));
            into.AddTriangle(ia, ib, ic);
        }
        if (pane.Indices.Count > 0 && !Open)
            hull.Glass = pane;
        // Un hublot par côté (signe de Z) : centre moyen (pondéré par l'aire) et normale moyenne.
        var sides = new List<(DVec3, DVec3)>();
        foreach (var side in new[] { -1.0, 1.0 })
        {
            var (sum, nsum, area) = (DVec3.Zero, DVec3.Zero, 0.0);
            for (var t = 0; t + 2 < model.Indices.Count; t += 3)
            {
                if (!glass[t / 3])
                    continue;
                var (a, b, c) = (model.Positions[model.Indices[t]], model.Positions[model.Indices[t + 1]], model.Positions[model.Indices[t + 2]]);
                var cr = (b - a).Cross(c - a);
                if (Math.Sign(cr.Z) != Math.Sign(side))
                    continue;
                var w = cr.Length() * 0.5;
                (sum, nsum, area) = (sum + (a + b + c) / 3.0 * w, nsum + cr.Normalized() * w, area + w);
            }
            if (area > 1e-4)
                sides.Add((sum / area, nsum.Normalized()));
        }
        lock (PaneCache)
            PaneCache[model] = sides;
        Console.WriteLine($"[apoapsis] hublots du LM : {pane.Indices.Count / 3 + (Debug ? glass.Count(g => g) : 0)} triangles");
        return hull;
    }
}
