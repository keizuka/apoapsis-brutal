using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Carte du réseau ferré (vue de dessus, nord en haut) : voies (rouges quand un signal est fermé),
/// gares, aiguillages et jalons, trains en direct avec leur état, position du vaisseau actif.
/// Cliquable : une gare puis une autre les relie (aperçu du tracé automatique), un train le
/// sélectionne (commandes, dépôt) ; molette pour zoomer, glisser pour se déplacer.
/// </summary>
public static class RailMapUi
{
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_CARTE_RESEAU") == "1";

    private static double _zoom = 1.0;
    private static (double X, double Y) _pan;
    private static float _dragged;
    private static string? _station, _train;
    private static string _status = "";

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(560f, 560f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Réseau ferré"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        var body = game.Vessel.RefBody;
        var tracks = game.Tracks.Where(t => t.Body == body.Id).ToList();
        var stations = new[] { game.Vessel }.Concat(game.Others)
            .Where(v => v.RefBody == body && !v.IsDebris && v.Landed && Apoapsis.Game.Game.StationPart(v) is not null).ToList();
        if (tracks.Count == 0 && stations.Count == 0)
        {
            ImGui.TextDisabled($"Aucune gare sur {body.Name} : construis-en une depuis la fenêtre Colonie (F3).");
            ImGui.End();
            return;
        }
        DVec3 StationAt(Vessel st) => game.PartOnBody(st, Apoapsis.Game.Game.StationPart(st)!.Value);
        var plan = game.PlannedLink is { } p && game.VesselById(p.From)?.RefBody == body ? p : null;

        // Plan tangent au centre du réseau : x vers l'est, y vers le nord.
        var points = tracks.SelectMany(t => new[] { t.EndA, t.EndB }).Concat(stations.Select(StationAt))
            .Concat(plan?.Waypoints ?? []).ToList();
        var center = points.Aggregate(DVec3.Zero, (a, b) => a + b) / points.Count;
        var up = center.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = up.Cross(east);
        (double X, double Y) Plane(DVec3 q) => ((q - center).Dot(east), (q - center).Dot(north));
        var spread = Math.Max(200.0, points.Max(q => Math.Max(Math.Abs(Plane(q).X), Math.Abs(Plane(q).Y))) * 1.15) / _zoom;

        var origin = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        size.Y = Math.Max(size.Y - 70f, 120f);
        var scale = Math.Min(size.X, size.Y) * 0.5f / (float)spread;
        var mid = origin + size * 0.5f;
        float2 Screen(DVec3 q)
        {
            var (x, y) = Plane(q);
            return mid + new float2((float)(x - _pan.X) * scale, -(float)(y - _pan.Y) * scale);
        }

        // Zone de la carte : clic, glisser (déplacement), molette (zoom).
        var clicked = ImGui.InvisibleButton("##carte"u8, size);
        var io = ImGui.GetIO();
        if (ImGui.IsItemActive())
        {
            _dragged += Math.Abs(io.MouseDelta.X) + Math.Abs(io.MouseDelta.Y);
            _pan = (_pan.X - io.MouseDelta.X / scale, _pan.Y + io.MouseDelta.Y / scale);
        }
        if (ImGui.IsItemHovered() && io.MouseWheel != 0f)
            _zoom = Math.Clamp(_zoom * Math.Pow(1.2, io.MouseWheel), 0.5, 200.0);
        var mouse = ImGui.GetMousePos();
        var click = clicked && _dragged < 4f;
        if (!ImGui.IsItemActive())
            _dragged = 0f;

        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        dl.AddRectFilled(origin, origin + size, new ImColor8(14, 18, 24, 255), 4f);

        // Échelle : un trait d'une longueur ronde.
        var bar = Math.Pow(10.0, Math.Floor(Math.Log10(spread * 0.6)));
        var barStart = origin + new float2(12f, size.Y - 16f);
        dl.AddLine(barStart, barStart + new float2((float)bar * scale, 0f), new ImColor8(200, 200, 200, 255), 2f);
        dl.AddText(barStart + new float2(0f, -16f), new ImColor8(200, 200, 200, 255), bar >= 1000.0 ? $"{bar / 1000.0:0} km" : $"{bar:0} m");
        dl.AddText(origin + new float2(size.X - 22f, 6f), new ImColor8(255, 120, 100, 255), "N"u8);

        // Voies : traits suivant le tracé ; rouge si un signal d'entrée est fermé.
        foreach (var t in tracks)
        {
            var red = game.BlockedFrom(t, true) || game.BlockedFrom(t, false);
            var color = red ? new ImColor8(240, 90, 70, 255) : new ImColor8(150, 200, 150, 255);
            Polyline(dl, t, Screen, color, t.Offset != 0.0 || t.Platform > 0 ? 2f : 3f);
        }
        // Tracé automatique prévu : bleu clair.
        foreach (var t in plan?.Route ?? [])
            Polyline(dl, t, Screen, new ImColor8(120, 190, 255, 200), 2f);

        // Aiguillages et jalons.
        foreach (var j in game.Junctions.Where(j => j.Body == body.Id))
        {
            var q = Screen(j.Position);
            if (j.Name.StartsWith("Jalon", StringComparison.Ordinal))
                dl.AddCircleFilled(q, 2f, new ImColor8(150, 150, 150, 255));
            else
                dl.AddQuadFilled(q + new float2(0f, -5f), q + new float2(5f, 0f), q + new float2(0f, 5f), q + new float2(-5f, 0f), new ImColor8(240, 200, 60, 255));
        }

        // Gares (carré bleu et nom ; anneau autour de la gare choisie).
        string? hover = null;
        Vessel? clickedStation = null;
        foreach (var st in stations)
        {
            var q = Screen(StationAt(st));
            var depot = Apoapsis.Game.Game.IsDepot(st);
            dl.AddRectFilled(q - new float2(6f, 6f), q + new float2(6f, 6f), depot ? new ImColor8(160, 110, 220, 255) : new ImColor8(70, 130, 230, 255), 2f);
            dl.AddText(q + new float2(9f, -8f), new ImColor8(230, 235, 245, 255), st.Name);
            if (st.Id == _station)
                dl.AddCircle(q, 11f, new ImColor8(255, 230, 120, 255), 20, 2f);
            var d = mouse - q;
            if (d.X * d.X + d.Y * d.Y < 100f)
            {
                hover = $"{st.Name} ({(depot ? "dépôt" : "gare")}) : clic pour la choisir, puis clic sur une autre pour les relier";
                clickedStation = st;
            }
        }

        // Trains (rond orange), état au survol.
        Vessel? clickedTrain = null;
        foreach (var (id, state) in game.Trains)
        {
            if (game.VesselById(id) is not { } v || game.TrackById(state.Track) is not { } t || t.Body != body.Id)
                continue;
            var q = Screen(Apoapsis.Game.Game.ArcPoint(t, state.S));
            dl.AddCircleFilled(q, 6f, id == _train ? new ImColor8(255, 230, 120, 255) : new ImColor8(255, 150, 40, 255));
            dl.AddText(q + new float2(8f, 2f), new ImColor8(255, 200, 140, 255), v.Name);
            var d = mouse - q;
            if (d.X * d.X + d.Y * d.Y < 81f)
            {
                hover = $"{v.Name} : {state.State}";
                clickedTrain = v;
            }
        }

        // Vaisseau actif.
        var here = Screen(Apoapsis.Game.BodyFrame.At(body, game.System.Ut).ToBody(game.Vessel.Position));
        dl.AddCircle(here, 8f, new ImColor8(255, 255, 255, 255), 16, 2f);
        dl.PopClipRect();

        if (click)
            Click(game, clickedStation, clickedTrain);
        ImGui.TextDisabled(hover ?? "Vert : voie libre ; rouge : signal fermé ; jaune : aiguillage ; orange : train ; blanc : toi. Molette : zoom.");
        Selection(game);
        ImGui.End();
    }

    private static void Polyline(ImDrawListPtr dl, Track t, Func<DVec3, float2> screen, ImColor8 color, float width)
    {
        var steps = Math.Clamp((int)(t.Length / 50.0), 2, 120);
        var previous = screen(Apoapsis.Game.Game.ArcPoint(t, 0.0));
        for (var k = 1; k <= steps; k++)
        {
            var next = screen(Apoapsis.Game.Game.ArcPoint(t, t.Length * k / steps));
            dl.AddLine(previous, next, color, width);
            previous = next;
        }
    }

    /// <summary>Clic sur la carte : une gare (la choisir, ou relier la gare choisie à elle), un train, ou rien (désélectionne).</summary>
    private static void Click(Apoapsis.Game.Game game, Vessel? station, Vessel? train)
    {
        _status = "";
        if (train is not null)
        {
            (_train, _station) = (train.Id, null);
            return;
        }
        if (station is null)
        {
            (_station, _train) = (null, null);
            return;
        }
        if (_station is { } first && first != station.Id && game.VesselById(first) is { } from)
        {
            // Deuxième gare : aperçu du tracé automatique entre les deux.
            _status = ColonyUi.PlanLink(game, from, station) ?? "";
            _station = null;
            return;
        }
        (_station, _train) = (station.Id, null);
    }

    /// <summary>Sous la carte : la gare ou le train choisi et ses actions, le tracé prévu.</summary>
    private static void Selection(Apoapsis.Game.Game game)
    {
        if (game.PlannedLink is { } plan && game.VesselById(plan.From) is { } a && game.VesselById(plan.To) is { } b)
        {
            ImGui.Text($"{a.Name} - {b.Name}");
            ImGui.SameLine();
            if (ColonyUi.PlanControls(game, plan) is { } built)
                _status = built.Length == 0 ? $"Voie posée : {a.Name} - {b.Name}" : built;
        }
        if (_station is { } sid && game.VesselById(sid) is { } st)
        {
            ImGui.Text($"{st.Name} choisie : clique sur une autre gare pour les relier.");
        }
        if (_train is { } tid && game.VesselById(tid) is { } train && game.Trains.TryGetValue(tid, out var s))
        {
            ImGui.Text($"{train.Name} : {s.State}");
            if (train != game.Vessel && ImGui.SmallButton("Prendre les commandes"u8))
                game.SwitchTo(train);
            ImGui.SameLine();
            if (ImGui.SmallButton(s.Auto ? "Arrêter la navette"u8 : "Navette"u8))
                s.Auto = !s.Auto && s.Stops.Count > 0;
            ImGui.SameLine();
            if (ImGui.SmallButton("Au dépôt"u8))
                _status = game.SendToDepot(train);
            ImGui.SameLine();
            if (ImGui.SmallButton("Gares et trains"u8))
                TrainsUi.Open = true;
        }
        if (_status.Length > 0)
            ImGui.TextColored(new float4(1f, 0.8f, 0.45f, 1f), _status);
    }
}
