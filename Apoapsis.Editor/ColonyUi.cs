using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre Colonie (F3) : gisement sous le vaisseau, stocks, foreuses et
/// convertisseurs (marche / arrêt), fondation, chantier, et carte des gisements du
/// corps quand un spectromètre l'a cartographié.
/// </summary>
public static class ColonyUi
{
    /// <summary>Ouverte au départ avec APOAPSIS_COLONIE=1 (mise au point).</summary>
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_COLONIE") == "1";

    private static readonly ImInputString Name = new(48);
    private static string _status = "";
    private static string _mapResource = Resources.Ice;
    private static (string Body, string Resource, float[] Cells)? _map;
    private const int MapW = 120, MapH = 60;

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        var v = game.Vessel;
        ImGui.SetNextWindowSize(new float2(420f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Colonie (F3)"u8, ref Open))
        {
            ImGui.End();
            return;
        }

        var core = v.Parts.Select(p => p.Module<ColonyCoreModule>()).FirstOrDefault(c => c is not null);
        if (core is { Founded: true })
            ImGui.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"Colonie {core.ColonyName}  -  {v.RefBody.Name}");
        else if (core is not null)
        {
            ImGui.Text("Module de fondation à bord."u8);
            ImGui.SetNextItemWidth(220f);
            if (ImGui.InputTextWithHint("##nom"u8, "Nom de la colonie"u8, Name.Buffer, ImGuiInputTextFlags.None))
                Name.EvaluateLength();
            ImGui.SameLine();
            if (ImGui.Button("Fonder"u8))
                _status = game.Found(System.Text.Encoding.UTF8.GetString(Name.ValueSpan));
        }
        else
            ImGui.TextDisabled($"{v.Name} : pas de module de fondation.");

        // Gisement sous le vaisseau.
        ImGui.Separator();
        if (v.Landed)
        {
            ImGui.Text("Gisement sous le vaisseau :"u8);
            var ground = Deposits.Under(v, game.System.Ut, game.GroundFor(v.RefBody)?.Field);
            foreach (var r in Resources.Raw)
                ImGui.Text($"   {Resources.Label(r),-12} {Concentration(r, ground.GetValueOrDefault(r))}");
        }
        else
            ImGui.TextDisabled("Posé, le vaisseau lit le gisement sous lui."u8);

        // Stocks.
        var any = false;
        foreach (var r in Resources.All)
        {
            var have = ColonyEconomy.Available(v, r);
            var room = ColonyEconomy.Space(v, r);
            if (have + room <= 0.0)
                continue;
            if (!any)
            {
                ImGui.Separator();
                ImGui.Text("Stocks"u8);
                any = true;
            }
            ImGui.ProgressBar((float)(have / (have + room)), new float2(220f, 0f), $"{have / 1000.0:0.00} / {(have + room) / 1000.0:0.0} t");
            ImGui.SameLine();
            ImGui.Text(Resources.Label(r));
        }

        // Machines.
        var drills = v.Parts.Select(p => p.Module<DrillModule>()).OfType<DrillModule>().ToList();
        var converters = v.Parts.Where(p => p.Module<ConverterModule>() is not null).ToList();
        if (drills.Count + converters.Count > 0)
        {
            ImGui.Separator();
            ImGui.Text("Machines"u8);
            for (var i = 0; i < drills.Count; i++)
            {
                var d = drills[i];
                ImGui.Checkbox($"Foreuse {i + 1}##f{i}", ref d.On);
                ImGui.SameLine();
                ImGui.TextDisabled($"{d.State}   trou {d.HoleRadius:0.0} m");
            }
            for (var i = 0; i < converters.Count; i++)
            {
                var c = converters[i].Module<ConverterModule>()!;
                ImGui.Checkbox($"{converters[i].Name}##c{i}", ref c.On);
                ImGui.SameLine();
                ImGui.TextDisabled(c.State);
            }
        }

        if (v.Parts.Any(p => p.Module("shipyard") is not null) && core is { Founded: true })
        {
            ImGui.Separator();
            ImGui.TextWrapped("Chantier : au VAB, choisis cette colonie comme départ ; le vaisseau sera construit ici avec ses matériaux et ses ergols."u8);
        }

        // Carte des gisements du corps (après passage d'un spectromètre en orbite).
        ImGui.Separator();
        if (game.ScannedBodies.Contains(v.RefBody.Id))
            DrawMap(game, v);
        else
            ImGui.TextDisabled($"Gisements de {v.RefBody.Name} non cartographiés : survole-le en orbite avec un spectromètre.");

        if (_status.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(_status);
        }
        ImGui.End();
    }

    private static string Concentration(string resource, double fraction) =>
        resource == Resources.Helium3 ? $"{fraction * 1e6:0} ppm" : $"{fraction * 100.0:0.0} %";

    private static void DrawMap(Apoapsis.Game.Game game, Vessel v)
    {
        foreach (var r in Resources.Raw)
        {
            if (ImGui.RadioButton($"{Resources.Label(r)}##carte{r}", _mapResource == r))
                _mapResource = r;
            ImGui.SameLine();
        }
        ImGui.NewLine();

        var body = v.RefBody;
        if (_map is not { } map || map.Body != body.Id || map.Resource != _mapResource)
        {
            var field = game.GroundFor(body)?.Field;
            var cells = new float[MapW * MapH];
            for (var j = 0; j < MapH; j++)
            {
                var lat = (90.0 - (j + 0.5) * 180.0 / MapH) * Math.PI / 180.0;
                for (var i = 0; i < MapW; i++)
                {
                    var lon = (-180.0 + (i + 0.5) * 360.0 / MapW) * Math.PI / 180.0;
                    var dir = new DVec3(Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));
                    cells[j * MapW + i] = (float)Deposits.At(body, dir, field).GetValueOrDefault(_mapResource);
                }
            }
            map = (body.Id, _mapResource, cells);
            _map = map;
        }

        var max = Math.Max(map.Cells.Max(), 1e-9f);
        var origin = ImGui.GetCursorScreenPos();
        const float cell = 3.2f;
        var dl = ImGui.GetWindowDrawList();
        for (var j = 0; j < MapH; j++)
            for (var i = 0; i < MapW; i++)
            {
                var t = map.Cells[j * MapW + i] / max;
                var color = new ImColor8((byte)(20 + 235 * t), (byte)(30 + 170 * t * t), (byte)(60 + 40 * (1 - t)), 255);
                var p = origin + new float2(i * cell, j * cell);
                dl.AddRectFilled(p, p + new float2(cell, cell), color);
            }

        // Position du vaisseau et des colonies de ce corps.
        void Mark(Vessel x, ImColor8 color)
        {
            var d = BodyFrame.At(body, game.System.Ut).ToBody(x.Position).Normalized();
            var lat = Math.Asin(Math.Clamp(d.Y, -1.0, 1.0)) * 180.0 / Math.PI;
            var lon = Math.Atan2(-d.Z, d.X) * 180.0 / Math.PI;
            var p = origin + new float2((float)((lon + 180.0) / 360.0 * MapW * cell), (float)((90.0 - lat) / 180.0 * MapH * cell));
            dl.AddCircle(p, 5f, color, 12, 2f);
        }
        foreach (var colony in game.Colonies.Where(c => c.RefBody == body))
            Mark(colony, new ImColor8(90, 240, 120, 255));
        Mark(v, new ImColor8(255, 255, 255, 255));

        ImGui.Dummy(new float2(MapW * cell, MapH * cell));
        ImGui.TextDisabled($"Maximum : {Concentration(_mapResource, max)}   (blanc : toi, vert : colonies)");
    }
}
