using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Hublots du module de commande : le modèle (cm_bloc2_propre.glb) a ses cinq vitres dans un matériau de verre
/// (transmission glTF, gris clair sans texture) que le chargeur rend opaque. Elles passent en verre transparent
/// (<see cref="PartModel.Glass"/>) ; derrière chacune, un fond sombre (la cabine n'est pas dessinée vue du dehors) et,
/// derrière les trois plus proches de l'écoutille, le casque d'un astronaute allongé sur sa couchette.
/// </summary>
public static class CmWindows
{
    public const string PartId = "apollo_cm";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartModel, PartModel> Cache = new();
    private static readonly Dictionary<PartModel, List<(DVec3 Center, DVec3 Normal)>> PaneCache = [];

    /// <summary>Couleurs des sommets du verre du modèle : vitres (baseColorFactor 0,8, fini mat) et hublot de l'écoutille.</summary>
    private static readonly uint[] GlassColors =
    [
        PartModel.Color(0.800000011920929, 0.800000011920929, 0.800000011920929, Finish.Matte),
        PartModel.Color(0.035, 0.045, 0.06, Finish.Paint),
    ];

    private static bool IsGlass(PartModel model, int i) => GlassColors.Contains(model.Colors[i]) && model.Tex[i].Item3 < 0;

    /// <summary>Hublots trouvés : centre et normale vers le dehors (repère de la pièce), du plus haut au plus bas.</summary>
    public static List<(DVec3 Center, DVec3 Normal)> Panes(PartModel model)
    {
        Of(model);
        lock (PaneCache)
            return PaneCache.TryGetValue(model, out var p) ? p : [];
    }

    /// <summary>Fond sombre derrière une vitre (repère de la vitre : Z vers le dehors).</summary>
    public static PartModel Backing { get; } = MakeBacking();

    private static PartModel MakeBacking()
    {
        var m = new PartModel { Material = PartModel.Mat.Plain };
        m.Box(DVec3.Zero, PartModel.Axes, new DVec3(0.7, 0.7, 0.03), PartModel.Color(0.12, 0.13, 0.14, Finish.Matte));
        return m;
    }

    /// <summary>Modèle du CM avec ses vitres en verre transparent.</summary>
    public static PartModel Of(PartModel model) => Cache.GetValue(model, Build);

    private static PartModel Build(PartModel model)
    {
        var hull = new PartModel();
        var pane = new PartModel { Material = PartModel.Mat.Canopy };
        var (mapH, mapP) = (new Dictionary<int, int>(), new Dictionary<int, int>());
        var tint = PartModel.Color(0.62, 0.7, 0.78, Finish.Glass);
        var triangles = new List<(DVec3 Center, DVec3 Cross)>();
        for (var t = 0; t + 2 < model.Indices.Count; t += 3)
        {
            var (a, b, c) = (model.Indices[t], model.Indices[t + 1], model.Indices[t + 2]);
            var glass = IsGlass(model, a) && IsGlass(model, b) && IsGlass(model, c);
            var (into, map) = glass ? (pane, mapP) : (hull, mapH);
            int Copy(int i)
            {
                if (map.TryGetValue(i, out var j))
                    return j;
                var (u, v, layer) = model.Tex[i];
                return map[i] = glass
                    ? into.AddVertex(model.Positions[i], model.Normals[i], tint, 0f, 0f, -1f, PartModel.Mat.Canopy)
                    : into.AddVertex(model.Positions[i], model.Normals[i], model.Colors[i], u, v, layer, model.Materials[i]);
            }
            into.AddTriangle(Copy(a), Copy(b), Copy(c));
            if (glass)
            {
                var (pa, pb, pc) = (model.Positions[a], model.Positions[b], model.Positions[c]);
                triangles.Add(((pa + pb + pc) / 3.0, (pb - pa).Cross(pc - pa)));
            }
        }
        if (pane.Indices.Count > 0)
            hull.Glass = pane;

        // Vitres : triangles regroupés de proche en proche (moins de 25 cm), centre pondéré par l'aire, normale vers le
        // dehors (en s'éloignant de l'axe Y du cône).
        var groups = new List<List<int>>();
        var seen = new bool[triangles.Count];
        for (var i = 0; i < triangles.Count; i++)
        {
            if (seen[i])
                continue;
            var group = new List<int> { i };
            seen[i] = true;
            for (var k = 0; k < group.Count; k++)
                for (var j = 0; j < triangles.Count; j++)
                    if (!seen[j] && (triangles[j].Center - triangles[group[k]].Center).Length() < 0.25)
                    {
                        seen[j] = true;
                        group.Add(j);
                    }
            groups.Add(group);
        }
        var panes = new List<(DVec3, DVec3)>();
        foreach (var g in groups)
        {
            var (sum, normal, area) = (DVec3.Zero, DVec3.Zero, 0.0);
            foreach (var i in g)
            {
                var w = triangles[i].Cross.Length() * 0.5;
                var center = triangles[i].Center;
                var radial = new DVec3(center.X, 0.0, center.Z);
                var n = triangles[i].Cross.LengthSquared() > 1e-12 ? triangles[i].Cross.Normalized() : radial.Normalized();
                if (n.Dot(radial) < 0.0)
                    n = -n;
                (sum, normal, area) = (sum + center * w, normal + n * w, area + w);
            }
            if (area > 1e-3)
                panes.Add((sum / area, normal.Normalized()));
        }
        lock (PaneCache)
            PaneCache[model] = panes;
        Console.WriteLine($"[apoapsis] hublots du CM : {panes.Count} vitres, {pane.Indices.Count / 3} triangles");
        return hull;
    }
}
