using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre « Fenêtres de tir » (carte) : choix de la planète cible, diagramme porkchop
/// (départ en abscisse, durée du trajet en ordonnée, couleur = Δv injection + capture),
/// clic sur une case pour la choisir, puis création du nœud d'injection.
/// </summary>
public static class TransferUi
{
    public static bool Open;

    private static readonly TransferPlanner Planner = new();
    private static string? _destination;
    private static (int I, int J)? _selected;
    private static bool _debugDone;

    private const float Cell = 5f;

    public static void Build(Apoapsis.Game.Game game)
    {
        // APOAPSIS_TRANSFERT=mars : fenêtre ouverte et diagramme calculé (mise au point).
        if (Environment.GetEnvironmentVariable("APOAPSIS_TRANSFERT") is { Length: > 0 } debug && !_debugDone
            && TransferPlanner.OriginFor(game.Vessel) is { } debugOrigin
            && TransferPlanner.Destinations(debugOrigin).FirstOrDefault(b => b.Id == debug) is { } debugTarget)
        {
            _debugDone = Open = true;
            _destination = debugTarget.Id;
            Planner.Compute(debugOrigin, debugTarget, game.System.Ut, game.Vessel.OsculatingOrbit.A);
            _selected = Planner.Best;
        }
        if (!Open)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X - 560f, 80f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(540f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Fenêtres de tir"u8, ref Open))
        {
            ImGui.End();
            return;
        }

        var v = game.Vessel;
        if (TransferPlanner.OriginFor(v) is not { } origin)
        {
            ImGui.TextWrapped("Il faut être en orbite autour d'une planète (Terre, Mars...) pour préparer un voyage vers une autre."u8);
            ImGui.End();
            return;
        }

        var destinations = TransferPlanner.Destinations(origin).ToList();
        _destination ??= destinations.FirstOrDefault(b => b.Id == "mars")?.Id ?? destinations.FirstOrDefault()?.Id;
        var destination = destinations.FirstOrDefault(b => b.Id == _destination);
        ImGui.TextWrapped($"Départ : orbite de {origin.Name}");
        ImGui.SetNextItemWidth(200f);
        if (ImGui.BeginCombo("Cible"u8, destination?.Name ?? "-"))
        {
            foreach (var b in destinations)
                if (ImGui.Selectable($"{b.Name}##dest{b.Id}", b == destination))
                    (_destination, _selected) = (b.Id, null);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (destination is not null && ImGui.Button("Calculer"u8))
        {
            var parking = v.OsculatingOrbit;
            Planner.Compute(origin, destination, game.System.Ut, parking.E < 1.0 ? parking.A : origin.Radius + 200e3);
            _selected = Planner.Best;
        }

        if (Planner.Grid is { } grid && Planner.Origin == origin && Planner.Destination == destination)
            Diagram(game, grid);
        else
            ImGui.TextDisabled("Choisis une cible puis Calculer."u8);
        ImGui.End();
    }

    private static void Diagram(Apoapsis.Game.Game game, TransferCell[,] grid)
    {
        var n = TransferPlanner.Size;
        var best = grid[Planner.Best.I, Planner.Best.J].Total;
        var origin = ImGui.GetCursorScreenPos() + new float2(44f, 4f);
        var dl = ImGui.GetWindowDrawList();

        // Couleur : du bleu (minimum) au rouge (deux fois le minimum), noir au-delà.
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                var t = (grid[i, j].Total - best) / best;
                var color = double.IsFinite(t) && t < 1.0
                    ? Ramp((float)t)
                    : new ImColor8(15, 15, 18, 255);
                var p = origin + new float2(i * Cell, (n - 1 - j) * Cell);
                dl.AddRectFilled(p, p + new float2(Cell, Cell), color);
            }
        var size = new float2(n * Cell, n * Cell);
        dl.AddRect(origin, origin + size, new ImColor8(200, 200, 200, 160));

        void Mark((int I, int J) c, ImColor8 color)
        {
            var p = origin + new float2((c.I + 0.5f) * Cell, (n - 1 - c.J + 0.5f) * Cell);
            dl.AddCircle(p, 5f, color, 12, 2f);
        }
        Mark(Planner.Best, new ImColor8(255, 255, 255, 255));
        if (_selected is { } sel)
            Mark(sel, new ImColor8(80, 255, 120, 255));

        // Axes : départ (jours depuis maintenant), durée du trajet (jours).
        var (tMin, tMax) = Planner.FlightTimes;
        dl.AddText(origin + new float2(-42f, -2f), new ImColor8(200, 200, 200, 255), $"{tMax / 86400:0} j");
        dl.AddText(origin + new float2(-42f, size.Y - 14f), new ImColor8(200, 200, 200, 255), $"{tMin / 86400:0} j");
        dl.AddText(origin + new float2(0f, size.Y + 2f), new ImColor8(200, 200, 200, 255), "maintenant"u8);
        var spanText = $"+{Planner.DepartureSpan / 86400:0} j";
        dl.AddText(origin + new float2(size.X - 8f * spanText.Length, size.Y + 2f), new ImColor8(200, 200, 200, 255), spanText);

        ImGui.SetCursorScreenPos(origin);
        var clicked = ImGui.InvisibleButton("##porkchop"u8, size);
        if (ImGui.IsItemHovered())
        {
            var m = ImGui.GetIO().MousePos - origin;
            var i = Math.Clamp((int)(m.X / Cell), 0, n - 1);
            var j = Math.Clamp(n - 1 - (int)(m.Y / Cell), 0, n - 1);
            var c = grid[i, j];
            if (double.IsFinite(c.Total))
                ImGui.SetTooltip($"Départ {SolarSystem.UtcDate(c.Departure):yyyy-MM-dd}\nTrajet {c.FlightTime / 86400:0} j\nInjection {c.DepartureDv:0} m/s\nCapture {c.CaptureDv:0} m/s");
            if (clicked)
                _selected = (i, j);
        }
        ImGui.Dummy(new float2(1f, 18f));

        if (_selected is not { } s || !double.IsFinite(grid[s.I, s.J].Total))
            return;
        var cell = grid[s.I, s.J];
        ImGui.Separator();
        ImGui.TextWrapped($"Départ le {SolarSystem.UtcDate(cell.Departure):yyyy-MM-dd} (dans {(cell.Departure - game.System.Ut) / 86400:0} j)");
        ImGui.TextWrapped($"Arrivée le {SolarSystem.UtcDate(cell.Departure + cell.FlightTime):yyyy-MM-dd}, trajet {cell.FlightTime / 86400:0} j");
        ImGui.TextWrapped($"Injection {cell.DepartureDv:0} m/s   Capture {cell.CaptureDv:0} m/s   Total {cell.Total:0} m/s");
        ImGui.TextDisabled($"Vitesse d'arrivée {cell.ArrivalVInf:0} m/s (aérocapture possible si la cible a de l'air)");
        if (ImGui.Button("Créer le noeud d'injection"u8))
        {
            var node = TransferPlanner.EjectionNode(game.Vessel.OsculatingOrbit, cell.Departure, cell.VInfinity, game.System.Ut);
            var added = game.Maneuvers.AddAt(node.Ut);
            added.Dv = node.Dv;
            game.Log($"Noeud d'injection vers {Planner.Destination!.Name} : {node.Total:0} m/s le {SolarSystem.UtcDate(node.Ut):yyyy-MM-dd HH:mm}");
        }
        ImGui.SameLine();
        if (cell.Departure - game.System.Ut > 3600.0 && ImGui.Button("Avancer le temps"u8))
            game.WarpTo(cell.Departure - game.Vessel.OsculatingOrbit.Period(), "fenêtre de tir");
        ImGui.TextDisabled("Le noeud peut coûter plus que l'injection idéale si l'orbite"u8);
        ImGui.TextDisabled("de parking n'est pas dans le bon plan."u8);
    }

    /// <summary>Bleu → cyan → jaune → rouge.</summary>
    private static ImColor8 Ramp(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float r, g, b;
        if (t < 0.33f) { var k = t / 0.33f; (r, g, b) = (0.1f, 0.3f + 0.6f * k, 0.9f - 0.2f * k); }
        else if (t < 0.66f) { var k = (t - 0.33f) / 0.33f; (r, g, b) = (0.1f + 0.85f * k, 0.9f, 0.7f - 0.6f * k); }
        else { var k = (t - 0.66f) / 0.34f; (r, g, b) = (0.95f, 0.9f - 0.7f * k, 0.1f); }
        return new ImColor8((byte)(r * 255), (byte)(g * 255), (byte)(b * 255), 255);
    }
}
