using System.Text.Json.Nodes;
using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Tuyaux et lignes électriques entre nos vaisseaux posés : pose (portée, coût en
/// matériaux en carrière), démontage, arrachage quand un module décolle ou s'éloigne,
/// points de raccordement pour le dessin.
/// </summary>
public sealed partial class Game
{
    /// <summary>Liaisons posées (tuyaux et lignes), toutes colonies confondues.</summary>
    public List<ColonyLink> Links { get; } = [];

    /// <summary>Liaisons des autres joueurs (multijoueur), par joueur : dessinées, pas simulées ici.</summary>
    public Dictionary<string, List<ColonyLink>> RemoteLinks { get; } = [];

    public static JsonObject LinkJson(ColonyLink l) => new()
    {
        ["kind"] = ColonyNetwork.Key(l.Kind),
        ["a"] = l.A, ["part_a"] = l.PartA, ["b"] = l.B, ["part_b"] = l.PartB, ["length"] = l.Length,
    };

    public static ColonyLink? LinkFromJson(JsonNode? node) =>
        node is JsonObject l && (string?)l["a"] is { } a && (string?)l["b"] is { } b
            ? new ColonyLink(ColonyNetwork.FromKey((string?)l["kind"]),
                a, (int?)l["part_a"] ?? 0, b, (int?)l["part_b"] ?? 0, (double?)l["length"] ?? 0.0)
            : null;

    /// <summary>Vaisseau d'un identifiant parmi les nôtres (actif ou sur rails).</summary>
    public Vessel? VesselById(string id)
    {
        if (Vessel.Id == id)
            return Vessel;
        // Dictionnaire reconstruit quand la flotte change (les trains et signaux y cherchent beaucoup).
        if (_byIdCount != Others.Count || _byIdFirst != (Others.Count > 0 ? Others[0] : null))
            RebuildById();
        if (_byId.TryGetValue(id, out var v) && v.Id == id)
            return v;
        // Absent ou périmé (vaisseau remplacé) : on refait le dictionnaire une fois.
        RebuildById();
        return _byId.GetValueOrDefault(id);
    }

    private void RebuildById()
    {
        _byId.Clear();
        foreach (var o in Others)
            _byId.TryAdd(o.Id, o);
        (_byIdCount, _byIdFirst) = (Others.Count, Others.Count > 0 ? Others[0] : null);
    }

    private readonly Dictionary<string, Vessel> _byId = [];
    private int _byIdCount = -1;
    private Vessel? _byIdFirst;

    /// <summary>Pièce raccordée (indice) dans le repère du corps : position par rapport au centre du corps.</summary>
    public DVec3 PartOnBody(Vessel v, int index)
    {
        var part = v.Parts[Math.Clamp(index, 0, v.Parts.Count - 1)];
        var inertial = v.Position + v.Attitude.Rotate(part.Position - v.CenterOfMassLocal);
        return BodyFrame.At(v.RefBody, System.Ut).ToBody(inertial);
    }

    /// <summary>Pièces les plus proches l'une de l'autre entre deux vaisseaux, et leur distance.</summary>
    public (int A, int B, double Distance) ClosestParts(Vessel a, Vessel b)
    {
        var best = (A: 0, B: 0, Distance: double.MaxValue);
        for (var i = 0; i < a.Parts.Count; i++)
        {
            var pa = PartOnBody(a, i);
            for (var j = 0; j < b.Parts.Count; j++)
            {
                var d = (PartOnBody(b, j) - pa).Length();
                if (d < best.Distance)
                    best = (i, j, d);
            }
        }
        return best;
    }

    /// <summary>Nos vaisseaux posés à portée de raccordement de <paramref name="v"/>.</summary>
    public IEnumerable<(Vessel Other, double Distance)> LinkCandidates(Vessel v)
    {
        if (!v.Landed || IsCarried(v) || OnTrack(v))
            yield break;
        foreach (var o in new[] { Vessel }.Concat(Others))
        {
            if (o == v || o.IsDebris || !o.Landed || IsCarried(o) || OnTrack(o) || o.RefBody != v.RefBody)
                continue;
            if ((o.Position - v.Position).Length() > ColonyNetwork.MaxLength + v.BoundingRadius + o.BoundingRadius)
                continue;
            var d = ClosestParts(v, o).Distance;
            if (d <= ColonyNetwork.MaxLength)
                yield return (o, d);
        }
    }

    public ColonyLink? LinkBetween(Vessel a, Vessel b, LinkKind kind) =>
        Links.FirstOrDefault(l => l.Kind == kind && ((l.A == a.Id && l.B == b.Id) || (l.A == b.Id && l.B == a.Id)));

    /// <summary>Pose un tuyau ou une ligne entre deux vaisseaux posés ; renvoie "" ou la raison du refus.</summary>
    public string Link(Vessel a, Vessel b, LinkKind kind)
    {
        if (a == b)
            return "Un module ne se raccorde pas à lui-même.";
        if (!a.Landed || !b.Landed || IsCarried(a) || IsCarried(b) || a.RefBody != b.RefBody)
            return "Les deux modules doivent être posés.";
        if (LinkBetween(a, b, kind) is not null)
            return $"Déjà relié par un{(kind == LinkKind.Power ? "e" : "")} {ColonyNetwork.Label(kind)}.";
        var (pa, pb, length) = ClosestParts(a, b);
        if (length > ColonyNetwork.MaxLength)
            return $"Trop loin : {length:0} m (portée {ColonyNetwork.MaxLength:0} m).";
        var cost = PaysColonies ? CostOf(kind, length) : 0.0;
        if (cost > 0.0)
        {
            var group = ColonyNetwork.Groups(Fleet(), Links, LinkKind.Pipe).First(g => g.Contains(a));
            if (ColonyEconomy.Available(group, Resources.Materials) < cost)
                return $"Matériaux insuffisants : {cost:0} kg requis.";
            ColonyEconomy.Take(group, Resources.Materials, cost);
        }
        Links.Add(new ColonyLink(kind, a.Id, pa, b.Id, pb, length));
        Log($"{ColonyNetwork.Title(kind)} posé{ColonyNetwork.Agree(kind)} : {a.Name} - {b.Name} ({length:0} m)");
        return "";
    }

    public static double CostOf(LinkKind kind, double length) => ColonyNetwork.CostPerMeter(kind) * length;

    public void Unlink(ColonyLink link)
    {
        if (Links.Remove(link))
            Log($"{ColonyNetwork.Title(link.Kind)} démonté{ColonyNetwork.Agree(link.Kind)}");
    }

    /// <summary>Arrache les liaisons d'un vaisseau disparu, qui a décollé ou qui s'est éloigné.</summary>
    private void PruneLinks()
    {
        for (var i = Links.Count - 1; i >= 0; i--)
        {
            var l = Links[i];
            var a = VesselById(l.A);
            var b = VesselById(l.B);
            var broken = a is null || b is null || a.RefBody != b.RefBody || (!a.Landed && !b.Landed);
            if (!broken && (!a!.Landed || !b!.Landed))
            {
                // Un module qui décolle (ou un rover qui part) tire sur la liaison.
                var stretch = (PartOnBody(a, l.PartA) - PartOnBody(b!, l.PartB)).Length();
                broken = stretch > l.Length + 2.0;
            }
            if (!broken)
                continue;
            Links.RemoveAt(i);
            Log($"{ColonyNetwork.Title(l.Kind)} arraché{ColonyNetwork.Agree(l.Kind)} ({a?.Name ?? "?"} - {b?.Name ?? "?"})");
        }
    }

    /// <summary>Vaisseaux reliés à <paramref name="v"/> par des liaisons de cette nature (lui compris).</summary>
    public List<Vessel> NetworkOf(Vessel v, LinkKind kind) =>
        ColonyNetwork.Groups(Fleet(), Links, kind).FirstOrDefault(g => g.Contains(v)) ?? [v];

    /// <summary>Nos vaisseaux posés ou pas, dans l'ordre (actif d'abord), pour les réseaux.</summary>
    private List<Vessel> Fleet() => [.. new[] { Vessel }.Concat(Others).Where(v => !v.IsDebris)];

    /// <summary>Modèles des liaisons, refaits quand un bout bouge de plus de 5 cm.</summary>
    private readonly Dictionary<ColonyLink, (DVec3 A, DVec3 B, PartModel Model)> _linkModels = [];

    /// <summary>Tuyaux et lignes du corps courant à moins de 5 km de la caméra.</summary>
    private void AppendLinks(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        var body = Vessel.RefBody;
        if (Links.Count == 0 || GroundFor(body)?.Field is not { } field)
            return;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        var turn = DQuat.FromAxisAngle(DVec3.UnitY, Math.Atan2(frame.Sin, frame.Cos));
        Vessel? Any(string id) => VesselById(id) ?? Remote.FirstOrDefault(r => r.Id == id);
        var all = Links.Concat(RemoteLinks.Values.SelectMany(l => l)).ToList();
        foreach (var link in all)
        {
            if (Any(link.A) is not { } a || Any(link.B) is not { } b || a.RefBody != body || b.RefBody != body)
                continue;
            var from = PartOnBody(a, link.PartA);
            var to = PartOnBody(b, link.PartB);
            if ((bodyAbs + frame.ToInertial(from) - camPos).Length() > 5e3)
                continue;
            if (!_linkModels.TryGetValue(link, out var cached) || (cached.A - from).Length() > 0.05 || (cached.B - to).Length() > 0.05)
            {
                // Chemin au ras du sol tous les 1,5 m, dans le repère du corps, relatif au bout A.
                var steps = Math.Max(2, (int)Math.Ceiling((to - from).Length() / 1.5));
                var ground = new List<DVec3>();
                for (var k = 0; k <= steps; k++)
                {
                    var dir = (from + (to - from) * ((double)k / steps)).Normalized();
                    ground.Add(dir * (field.Radius + field.Height(dir)) - from);
                }
                cached = (from, to, PartModel.Link(link.Kind, DVec3.Zero, to - from, ground, from.Normalized()));
                _linkModels[link] = cached;
            }
            VesselMesh.AddStatic(scene, cached.Model, bodyAbs + frame.ToInertial(from) - camPos, turn);
        }
        foreach (var gone in _linkModels.Keys.Where(l => !all.Contains(l)).ToList())
            _linkModels.Remove(gone);
    }

    /// <summary>Aperçu de pose sous le curseur : nature ("tuyau", "ligne", "voie"), départ et arrivée (repère du corps).</summary>
    public (string Kind, DVec3 From, DVec3 To)? LinkPreview { get; set; }

    private (string Kind, DVec3 From, DVec3 To, PartModel Model)? _previewModel;

    /// <summary>Même tronçon d'aperçu à 20 cm près (bouts et directions) : pas besoin de refaire son modèle.</summary>
    private static readonly IEqualityComparer<Track> TrackNear = EqualityComparer<Track>.Create(
        (x, y) => x is not null && y is not null && (x.EndA - y.EndA).Length() < 0.2 && (x.EndB - y.EndB).Length() < 0.2
                  && (x.TanA - y.TanA).Length() < 0.01 && (x.TanB - y.TanB).Length() < 0.01,
        t => 0);

    /// <summary>Aperçu d'une voie en cours de pose : son tracé en courbes (gare, jalons, curseur).</summary>
    public List<Track>? RailPreview { get; set; }

    private (List<Track> Route, List<(DVec3 Anchor, PartModel Model)> Models)? _railPreviewModels;

    /// <summary>Dessine l'aperçu de pose (refait quand un bout bouge de plus de 20 cm).</summary>
    private void AppendLinkPreview(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        // Aperçu d'une liaison automatique : quand aucune voie n'est en cours de pose à la souris.
        var planned = PlannedLink is { } plan && VesselById(plan.From)?.RefBody == Vessel.RefBody ? plan.Route : null;
        if ((RailPreview ?? planned) is { Count: > 0 } route)
        {
            var frame0 = BodyFrame.At(Vessel.RefBody, ut);
            var bodyAbs0 = System.AbsolutePosition(Vessel.RefBody, ut);
            if (_railPreviewModels is not { } kept || !kept.Route.SequenceEqual(route, TrackNear))
            {
                var models = new List<(DVec3, PartModel)>();
                foreach (var t in route)
                {
                    var length = t.Length;
                    var step = Math.Max(4.0, length / 400.0);
                    var anchor = TrackPoint(t, 0.0);
                    var points = new List<DVec3>();
                    var ups = new List<DVec3>();
                    var profile = ProfileOf(t);
                    var clearance = profile is null ? null : new List<double>();
                    for (var x = 0.0; x < length + step; x += step)
                    {
                        var on = TrackPoint(t, Math.Min(x, length));
                        points.Add(on - anchor);
                        ups.Add(on.Normalized());
                        clearance?.Add(profile!.Clearance(Math.Min(x, length)));
                    }
                    models.Add((anchor, PartModel.TrackChunk(points, ups, clearance)));
                }
                _railPreviewModels = kept = (route, models);
            }
            var spin = DQuat.FromAxisAngle(DVec3.UnitY, Math.Atan2(frame0.Sin, frame0.Cos));
            foreach (var (anchor, model) in kept.Models)
                VesselMesh.AddModel(scene, model, bodyAbs0 + frame0.ToInertial(anchor) - camPos, spin, 0.3);
            return;
        }
        if (LinkPreview is not { } p || GroundFor(Vessel.RefBody)?.Field is not { } field)
            return;
        var body = Vessel.RefBody;
        var frame = BodyFrame.At(body, ut);
        var bodyAbs = System.AbsolutePosition(body, ut);
        if (_previewModel is not { } cached || cached.Kind != p.Kind || (cached.From - p.From).Length() > 0.2 || (cached.To - p.To).Length() > 0.2)
        {
            var length = (p.To - p.From).Length();
            var step = p.Kind == "voie" ? Math.Max(4.0, length / 400.0) : 1.5;
            var steps = Math.Max(2, (int)Math.Ceiling(length / step));
            var ground = new List<DVec3>();
            var ups = new List<DVec3>();
            for (var k = 0; k <= steps; k++)
            {
                var dir = (p.From + (p.To - p.From) * ((double)k / steps)).Normalized();
                var at = dir * (field.Radius + field.Height(dir) + (p.Kind == "voie" ? RailTop : 0.0));
                ground.Add(at - p.From);
                ups.Add(dir);
            }
            var model = p.Kind == "voie"
                ? PartModel.TrackChunk(ground, ups)
                : PartModel.Link(ColonyNetwork.FromKey(p.Kind), DVec3.Zero, p.To - p.From, ground, p.From.Normalized());
            _previewModel = cached = (p.Kind, p.From, p.To, model);
        }
        var turn = DQuat.FromAxisAngle(DVec3.UnitY, Math.Atan2(frame.Sin, frame.Cos));
        VesselMesh.AddModel(scene, cached.Model, bodyAbs + frame.ToInertial(p.From) - camPos, turn, 0.3);
    }
}
