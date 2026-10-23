using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Atelier (VAB simplifié) : catalogue de pièces en pile à gauche, plan et bilan
/// Δv/TWR à droite. Une pile se construit du haut vers le bas ; l'étagement est
/// automatique et les découpleurs séparent le sous-arbre inférieur au lancement.
/// </summary>
public static class VabUi
{
    private static readonly PartCatalog Catalog = PartCatalog.LoadEmbedded();
    private static Dictionary<string, List<Part>>? _groups;

    private static readonly ImInputString Name = new(64);
    private static string _shownName = "";
    private static double _shipHeight;
    private static double _dv;
    private static double _dvAsl;
    private static double _mass;
    private static int _stageCount;
    private static string _statsKey = "";

    private static Dictionary<string, List<Part>> Groups => _groups ??=
        Catalog.StackParts
            .GroupBy(p => p.Category)
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Name).ToList());

    public static void Build(Apoapsis.Game.Game game, CraftDesigner designer, out bool launch)
    {
        launch = false;

        if (_shownName != designer.Craft.Name)
        {
            Name.SetValue(designer.Craft.Name);
            _shownName = designer.Craft.Name;
        }

        BuildCatalog(designer);
        BuildPlan(game, designer, ref launch);
    }

    // ---------------------------------------------------------------- catalogue

    private static void BuildCatalog(CraftDesigner designer)
    {
        ImGui.SetNextWindowPos(new float2(12f, 12f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(390f, 780f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Catalogue"u8))
        {
            ImGui.End();
            return;
        }

        ImGui.Text("Pièces de pile (les radiales viendront plus tard)."u8);
        ImGui.Separator();

        foreach (var (category, parts) in Groups)
        {
            if (!ImGui.CollapsingHeader($"{category}  ({parts.Count})"))
                continue;

            foreach (var part in parts)
            {
                if (ImGui.Selectable($"{part.Name}##{part.Id}"))
                    designer.Add(part.Id);

                ImGui.SameLine(300f);
                ImGui.Text($"{part.DryMass / 1000.0:0.0} t");

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{part.Id}\n{part.Height:0.0} m de haut, diamètre {part.Radius * 2.0:0.0} m\n{part.Description}");
            }
        }

        ImGui.End();
    }

    // --------------------------------------------------------------------- plan

    private static void BuildPlan(Apoapsis.Game.Game game, CraftDesigner designer, ref bool launch)
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(new float2(io.DisplaySize.X - 430f, 12f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(418f, 780f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Plan"u8))
        {
            ImGui.End();
            return;
        }

        if (ImGui.InputText("Nom"u8, Name.Buffer, ImGuiInputTextFlags.None))
        {
            Name.EvaluateLength();
            designer.Craft.Name = System.Text.Encoding.UTF8.GetString(Name.ValueSpan);
            _shownName = designer.Craft.Name;
        }

        ImGui.SameLine();
        if (ImGui.Button("Enregistrer"u8))
            designer.Save();

        ImGui.Separator();

        // Pile, du nez (haut) vers les moteurs (bas).
        var listHeight = Math.Max(150f, ImGui.GetContentRegionAvail().Y - 300f);
        if (ImGui.BeginChild("##stack"u8, new float2(0f, listHeight)))
        {
            for (var i = 0; i < designer.Craft.Parts.Count; i++)
            {
                var cp = designer.Craft.Parts[i];
                var template = Catalog.Template(cp.PartId);
                var name = template?.Name ?? cp.PartId;
                var stage = cp.Stage >= 0 ? $"  [ét. {cp.Stage + 1}]" : "";

                if (ImGui.Selectable($"{i + 1,2}. {name}{stage}##p{i}"))
                    _ = 0;

                ImGui.SameLine(360f);
                if (ImGui.SmallButton($"X##del{i}"))
                {
                    designer.RemoveAt(i);
                    break;
                }
            }

            if (designer.Craft.Parts.Count == 0)
                ImGui.TextDisabled("Pile vide : choisis une pièce dans le catalogue."u8);

            ImGui.EndChild();
        }

        ImGui.Separator();
        UpdateStats(designer);

        ImGui.Text($"Masse au décollage  {_mass / 1000.0:0.0} t");
        ImGui.Text($"Hauteur  {_shipHeight:0.0} m      Étages  {_stageCount}");
        ImGui.Text($"Delta-v  {_dv / 1000.0:0.00} km/s (vide)");
        ImGui.Text($"         {_dvAsl / 1000.0:0.00} km/s (au niveau de la mer)");

        if (ImGui.Button("Vider"u8))
            designer.Clear();

        ImGui.SameLine();
        if (ImGui.Button("Charger Aurore"u8))
            designer.Load("aurore");

        ImGui.SameLine();
        // Départ : orbite basse ou pas de tir d'un site réel.
        var current = game.Site?.Name ?? "Orbite basse (200 km)";
        ImGui.SetNextItemWidth(300f);
        if (ImGui.BeginCombo("Départ"u8, current))
        {
            if (ImGui.Selectable("Orbite basse (200 km)"u8, game.Site is null))
                game.Site = null;
            foreach (var site in Apoapsis.Game.LaunchSite.All)
                if (ImGui.Selectable(site.Name, game.Site == site))
                    game.Site = site;
            ImGui.EndCombo();
        }

        if (designer.Craft.Parts.Count > 0 && ImGui.Button("Lancer"u8))
            launch = true;

        if (designer.Status.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(designer.Status);
        }

        if (designer.Craft.Parts.Count > 0 && ImGui.CollapsingHeader("Bilan par étage"u8))
        {
            var (stages, _, _) = designer.Stats();
            foreach (var s in stages)
                ImGui.Text($"Étage {s.Stage + 1} : {s.DvVac / 1000.0:0.00} km/s, TWR {s.TwrAsl:0.00}, {s.Mass0 / 1000.0:0.0} t");
        }

        ImGui.End();
    }

    /// <summary>Bilan recalculé uniquement quand la pile change.</summary>
    private static void UpdateStats(CraftDesigner designer)
    {
        var key = string.Join("|", designer.Craft.Parts.Select(p => p.PartId));
        if (key == _statsKey)
            return;

        _statsKey = key;
        if (designer.Craft.Parts.Count == 0)
        {
            _mass = _shipHeight = _dv = _dvAsl = 0.0;
            _stageCount = 0;
            return;
        }

        var v = designer.Preview();
        var (stages, dv, dvAsl) = StageStats.Compute(v.Parts);
        _mass = v.Mass;
        _shipHeight = v.TotalHeight;
        _dv = dv;
        _dvAsl = dvAsl;
        _stageCount = stages.Count;
    }
}
