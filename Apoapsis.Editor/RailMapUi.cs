using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Carte du réseau ferré (vue de dessus, nord en haut) : voies (rouges quand un signal est fermé),
/// gares, aiguillages et jalons, trains en direct avec leur état, position du vaisseau actif.
/// </summary>
public static class RailMapUi
{
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_CARTE_RESEAU") == "1";

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(560f, 520f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Réseau ferré"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        var body = game.Vessel.RefBody;
        var tracks = game.Tracks.Where(t => t.Body == body.Id).ToList();
        if (tracks.Count == 0)
        {
            ImGui.TextDisabled($"Aucune voie sur {body.Name} : pose-en depuis la section « Gare » de la fenêtre Colonie (F3).");
            ImGui.End();
            return;
        }

        // Plan tangent au centre du réseau : x vers l'est, y vers le nord.
        var points = tracks.SelectMany(t => new[] { t.EndA, t.EndB }).ToList();
        var center = points.Aggregate(DVec3.Zero, (a, b) => a + b) / points.Count;
        var up = center.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
        var north = up.Cross(east);
        (double X, double Y) Plane(DVec3 p) => ((p - center).Dot(east), (p - center).Dot(north));
        var spread = Math.Max(200.0, points.Max(p => Math.Max(Math.Abs(Plane(p).X), Math.Abs(Plane(p).Y))) * 1.15);

        var origin = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        size.Y = Math.Max(size.Y - 24f, 120f);
        var scale = Math.Min(size.X, size.Y) * 0.5f / (float)spread;
        var mid = origin + size * 0.5f;
        float2 Screen(DVec3 p)
        {
            var (x, y) = Plane(p);
            return mid + new float2((float)x * scale, -(float)y * scale);
        }
        var dl = ImGui.GetWindowDrawList();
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
            var steps = Math.Clamp((int)(t.Length / 50.0), 2, 60);
            var previous = Screen(Apoapsis.Game.Game.ArcPoint(t, 0.0));
            for (var k = 1; k <= steps; k++)
            {
                var next = Screen(Apoapsis.Game.Game.ArcPoint(t, t.Length * k / steps));
                dl.AddLine(previous, next, color, t.Offset != 0.0 ? 2f : 3f);
                previous = next;
            }
        }

        // Aiguillages et jalons.
        foreach (var j in game.Junctions.Where(j => j.Body == body.Id))
        {
            var p = Screen(j.Position);
            if (j.Name.StartsWith("Jalon", StringComparison.Ordinal))
                dl.AddCircleFilled(p, 2.5f, new ImColor8(170, 170, 170, 255));
            else
                dl.AddQuadFilled(p + new float2(0f, -5f), p + new float2(5f, 0f), p + new float2(0f, 5f), p + new float2(-5f, 0f), new ImColor8(240, 200, 60, 255));
        }

        // Gares (carré bleu et nom).
        var stations = new[] { game.Vessel }.Concat(game.Others).Where(v => v.RefBody == body && Apoapsis.Game.Game.StationPart(v) is not null);
        foreach (var st in stations)
        {
            var p = Screen(game.PartOnBody(st, Apoapsis.Game.Game.StationPart(st)!.Value));
            dl.AddRectFilled(p - new float2(6f, 6f), p + new float2(6f, 6f), new ImColor8(70, 130, 230, 255), 2f);
            dl.AddText(p + new float2(9f, -8f), new ImColor8(230, 235, 245, 255), st.Name);
        }

        // Trains (rond orange), état au survol.
        var mouse = ImGui.GetMousePos();
        string? hover = null;
        foreach (var (id, state) in game.Trains)
        {
            if (game.VesselById(id) is not { } v || game.TrackById(state.Track) is not { } t || t.Body != body.Id)
                continue;
            var p = Screen(Apoapsis.Game.Game.ArcPoint(t, state.S));
            dl.AddCircleFilled(p, 6f, new ImColor8(255, 150, 40, 255));
            dl.AddText(p + new float2(8f, 2f), new ImColor8(255, 200, 140, 255), v.Name);
            var d = mouse - p;
            if (d.X * d.X + d.Y * d.Y < 81f)
                hover = $"{v.Name} : {state.State}";
        }

        // Vaisseau actif.
        var here = Screen(Apoapsis.Game.BodyFrame.At(body, game.System.Ut).ToBody(game.Vessel.Position));
        dl.AddCircle(here, 8f, new ImColor8(255, 255, 255, 255), 16, 2f);

        ImGui.Dummy(size);
        ImGui.TextDisabled(hover ?? "Vert : voie libre ; rouge : signal fermé ; jaune : aiguillage ; orange : train ; blanc : toi.");
        ImGui.End();
    }
}
