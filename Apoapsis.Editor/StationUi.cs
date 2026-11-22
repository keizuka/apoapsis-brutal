using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre « Construire une gare » : choix d'une gare du jeu ou dessinée, nom, orientation du
/// quai, pose à la souris (fantôme qui suit le curseur, clic pour construire), et éditeur de
/// gares (quai, abri, bâtiment, stockage, couleur) dont les dessins vont dans « Mes pièces ».
/// </summary>
public static class StationUi
{
    /// <summary>Ouverte au départ avec APOAPSIS_GARES=1 (mise au point).</summary>
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_GARES") == "1";

    /// <summary>Pose à la souris en cours (le clic gauche construit au point visé).</summary>
    public static bool Placing;

    private static readonly ImInputString Name = new(48);
    private static readonly ImInputString DesignName = new(48);
    private static string _selected = "gare_g1";
    private static double _heading;
    private static string _status = "";
    private static StationDesign? _editing;

    /// <summary>Gare ou dépôt en cours de déplacement (identifiant du vaisseau), sinon null.</summary>
    public static string? Moving;

    /// <summary>Déplacement d'une gare posée : fantôme à la souris, cap actuel du quai, clic pour la mettre là.</summary>
    public static void StartMove(Apoapsis.Game.Game game, Vessel station)
    {
        (Open, Placing, Moving, _editing, _status) = (true, true, station.Id, null, "");
        _heading = Math.Round(game.StationHeading(station));
    }

    /// <summary>Identifiant de la pièce d'aperçu de l'éditeur (jamais enregistrée).</summary>
    private const string PreviewId = "perso_gare_apercu";

    public static void Show(Apoapsis.Game.Game game)
    {
        Open = true;
        _status = "";
        if (Name.ValueSpan.Length == 0)
            Name.SetValue($"Gare {game.Others.Count(o => Apoapsis.Game.Game.StationPart(o) is not null) + 2}");
    }

    /// <summary>Arme la pose à la souris de la gare <paramref name="id"/> (essais, APOAPSIS_POSE).</summary>
    public static void Arm(string id) => (_selected, Placing, _editing) = (id, true, null);

    /// <summary>Pose ou déplacement armé depuis la fenêtre Surface (la fenêtre des gares peut rester fermée).</summary>
    public static bool External;

    /// <summary>Arme la pose à la souris de n'importe quelle pièce posable au sol (fenêtre Surface).</summary>
    public static void ArmPart(string id) => (_selected, Placing, _editing, Moving, External, Vehicle, _status) = (id, true, null, null, true, null, "");

    /// <summary>Dernière structure posée à la souris (proposition de raccordement dans la fenêtre Surface).</summary>
    public static string? LastPlaced;

    /// <summary>Aimantation : cap et position calés sur la structure voisine (case de la fiche de pose).</summary>
    public static bool Snap = true;

    /// <summary>
    /// Point et cap absolu effectifs d'une pose ou d'un déplacement au point visé (aimantés s'il y a lieu). Pour une
    /// structure déplacée, <see cref="_heading"/> est la rotation ajoutée à son cap actuel.
    /// </summary>
    private static (DVec3 Ground, double Heading) Aimed(Apoapsis.Game.Game game, DVec3 ground)
    {
        var moving = game.VesselById(Moving ?? "");
        var wanted = moving is null ? _heading : game.HeadingOf(moving) + _heading;
        if (!Snap || Vehicle is not null || _editing is not null || moving is not null && Apoapsis.Game.Game.StationPart(moving) is not null)
            return (ground, wanted);
        var (at, heading, _) = game.Snap(ground, wanted, moving);
        return (at, heading);
    }

    /// <summary>Véhicule à faire apparaître au prochain clic sur le sol (bac à sable, fenêtre Surface).</summary>
    public static Craft? Vehicle;

    /// <summary>Arme l'apparition à la souris d'un véhicule du catalogue (bac à sable).</summary>
    public static void ArmVehicle(Craft craft) => (Vehicle, Placing, _editing, Moving, External, _status) = (craft, true, null, null, true, "");

    /// <summary>Déplacement à la souris d'une structure posée (fenêtre Surface) : une gare garde son cap, le reste tourne de l'orientation choisie.</summary>
    public static void StartMoveExternal(Apoapsis.Game.Game game, Vessel v)
    {
        (Placing, Moving, External, _editing, Vehicle, _status) = (true, v.Id, true, null, null, "");
        _heading = Apoapsis.Game.Game.StationPart(v) is not null && v.Parts.Count == 1 ? Math.Round(game.StationHeading(v)) : 0.0;
    }

    /// <summary>Arrête la pose ou le déplacement en cours.</summary>
    public static void Cancel(Apoapsis.Game.Game game) => (Placing, Moving, External, Vehicle, game.StationGhost) = (false, null, false, null, null);

    /// <summary>Cap du quai ou de la pièce (°, 0 = est) ; pour une structure déplacée, rotation ajoutée.</summary>
    public static double Heading
    {
        get => _heading;
        set => _heading = (value % 360.0 + 360.0) % 360.0;
    }

    /// <summary>Dernier message de la pose (construite, refusée…).</summary>
    public static string Status => _status;

    /// <summary>Pièce choisie pour la pose (identifiant du catalogue).</summary>
    public static string Selected => _selected;

    /// <summary>Pièce choisie pour la pose : l'aperçu de l'éditeur s'il est ouvert, sinon la gare choisie.</summary>
    private static Part? Chosen(Apoapsis.Game.Game game) =>
        MovingStation(game) is { } m ? m.Parts[Apoapsis.Game.Game.StationPart(m) ?? 0]
        : _editing is { } d ? Preview(game, d) : game.Catalog.Templates.GetValueOrDefault(_selected);

    private static Vessel? MovingStation(Apoapsis.Game.Game game) =>
        Moving is { } id && game.VesselById(id) is { } v && v.Landed ? v : null;

    private static Part? _preview;

    private static Part? Preview(Apoapsis.Game.Game game, StationDesign d)
    {
        var copy = d.Copy();
        copy.Id = PreviewId;
        var json = copy.ToJsonText();
        if (_preview is null || _previewJson != json)
        {
            _preview = PartCatalog.ParsePart(json);
            _previewJson = json;
            PartModel.Forget(PreviewId);
        }
        return _preview;
    }

    private static string _previewJson = "";

    /// <summary>Clic dans la scène pendant la pose : construit la gare au point visé.</summary>
    public static void Place(Apoapsis.Game.Game game, DVec3 ground)
    {
        if (!Placing)
            return;
        if (External)
            SurfaceUi.Checkpoint(game); // annulable depuis la fenêtre Surface
        if (Vehicle is { } craft)
        {
            // Un véhicule à la fois : la pose se désarme une fois qu'il est apparu.
            _status = game.SpawnVehicle(craft, ground, _heading);
            if (_status.Length == 0)
                (Placing, External, Vehicle, game.StationGhost, _status) = (false, false, null, null, $"{craft.Name} est apparu.");
            return;
        }
        var (aimed, aimedHeading) = Aimed(game, ground);
        if (MovingStation(game) is { } moving)
        {
            // Gare seule : au cap choisi, ses voies suivent ; autre structure : cap visé (aimanté), rotation ajoutée à l'actuelle.
            _status = Apoapsis.Game.Game.StationPart(moving) is not null && moving.Parts.Count == 1
                ? game.MoveStation(moving, ground, _heading)
                : game.MoveStructure(moving, aimed, aimedHeading - game.HeadingOf(moving));
            if (_status.Length == 0)
                (Placing, Moving, External, game.StationGhost, _status) = (false, null, false, null, $"{moving.Name} déplacé.");
            return;
        }
        if (_editing is { } d)
        {
            // Une gare dessinée s'enregistre avant d'être construite (elle doit être au catalogue).
            if (d.Id.Length == 0 || d.Id == PreviewId)
                d.Id = "";
            d.Save();
            if (game.RegisterStation(d) is not { } saved)
            {
                _status = "Gare dessinée invalide.";
                return;
            }
            _selected = saved.Id;
            _editing = null;
        }
        if (game.Catalog.Templates.GetValueOrDefault(_selected) is not { } part)
        {
            _status = "Gare introuvable.";
            return;
        }
        var station = part.Module("rail_station") is not null;
        // Le nom de la fenêtre des gares ne vaut que pour une gare ; un module garde le nom de sa pièce.
        _status = station
            ? game.PlaceStructure(part, System.Text.Encoding.UTF8.GetString(Name.ValueSpan), ground, _heading)
            : game.PlaceStructure(part, "", aimed, aimedHeading);
        if (_status.Length == 0 && !station)
            LastPlaced = game.Others.LastOrDefault()?.Id;
        if (_status.Length == 0)
        {
            // Depuis la fenêtre Surface, on garde la pose armée : plusieurs modules à la suite.
            if (!External)
            {
                Placing = false;
                game.StationGhost = null;
                Name.SetValue("");
                Show(game);
            }
            _status = station ? "Gare construite : relie-la dans l'onglet Carte (ou Construire → Voie)." : $"{part.Name} posé.";
        }
    }

    /// <summary>Fantôme sous le curseur (appelé à chaque image pendant la pose).</summary>
    public static void Hover(Apoapsis.Game.Game game, DVec3? ground)
    {
        game.StationGhost = null;
        game.StationGhostProblem = "";
        if (!Placing || Vehicle is not null || ground is not { } g || Chosen(game) is not { } part)
            return;
        var (at, heading) = Aimed(game, g);
        game.StationGhost = (part, at, heading);
        // Pièce posée seule (pas une gare : elle a ses propres règles) : place libre et à portée ?
        if (part.Module("rail_station") is null)
            game.StationGhostProblem = game.PlacementProblem(part, at, moving: game.VesselById(Moving ?? ""));
    }

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
        {
            if (!External)
                (Placing, Moving, game.StationGhost) = (false, null, null);
            return;
        }
        ImGui.SetNextWindowSize(new float2(430f, 0f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Construire une gare"u8, ref Open))
        {
            ImGui.End();
            return;
        }

        var moving = MovingStation(game);
        if (moving is not null)
            Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"Déplacer {moving.Name} : ses voies suivront.");
        else if (_editing is { } d)
            BuildEditor(game, d);
        else
            BuildChoice(game);

        ImGui.Separator();
        ImGui.SetNextItemWidth(220f);
        if (moving is null && ImGui.InputTextWithHint("Nom de la gare"u8, "Nom"u8, Name.Buffer, ImGuiInputTextFlags.None))
            Name.EvaluateLength();
        var heading = (float)_heading;
        ImGui.SetNextItemWidth(220f);
        if (ImGui.SliderFloat("Orientation du quai"u8, ref heading, 0f, 360f, "%.0f°"u8))
            _heading = heading;
        Flow.Next("+90°"u8);
        if (ImGui.SmallButton("+90°"u8))
            _heading = (_heading + 90.0) % 360.0;

        var part = Chosen(game);
        if (moving is not null)
            Safe.TextDisabled(game.PaysColonies ? "Gratuit, sauf les mètres de voie en plus (matériaux)." : "Gratuit (bac à sable).");
        else if (part is not null)
            Safe.TextDisabled(game.PaysColonies
                ? $"Coût : {part.DryMass / 1000.0:0.0} t de matériaux (réseau de {game.Vessel.Name})"
                : $"Masse : {part.DryMass / 1000.0:0.0} t (bac à sable : gratuit)");
        if (!Placing)
        {
            if (ImGui.Button("Poser à la souris"u8) && part is not null)
                (Placing, _status) = (true, "");
        }
        else
        {
            Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f),
                $"Clique sur le sol (à {Apoapsis.Game.Game.StationBuildRange / 1000.0:0} km au plus de {game.Vessel.Name}).");
            if (ImGui.Button("Annuler la pose"u8))
                (Placing, Moving, game.StationGhost) = (false, null, null);
        }
        if (_status.Length > 0)
            Safe.TextWrapped(_status);
        ImGui.End();
    }

    /// <summary>Gares du jeu et gares dessinées par le joueur.</summary>
    private static void BuildChoice(Apoapsis.Game.Game game)
    {
        ImGui.Text("Gares du jeu"u8);
        foreach (var p in game.Catalog.All.Where(p => p.Module("rail_station") is not null && !p.Custom).OrderBy(p => p.SizeX))
            if (ImGui.RadioButton($"{p.Name}  ({p.SizeX:0} m)##{p.Id}", _selected == p.Id))
                _selected = p.Id;
        ImGui.Separator();
        ImGui.Text("Mes gares"u8);
        var designs = StationDesign.LoadAll();
        if (designs.Count == 0)
            Safe.TextDisabled("Aucune : dessine la tienne."u8);
        foreach (var d in designs)
        {
            if (game.Catalog.Templates.GetValueOrDefault(d.Id) is null)
                game.RegisterStation(d);
            if (ImGui.RadioButton($"{d.Name}  ({d.Length:0} m)##{d.Id}", _selected == d.Id))
                _selected = d.Id;
            Flow.Next($"Modifier##{d.Id}");
            if (ImGui.SmallButton($"Modifier##{d.Id}"))
                Edit(d.Copy());
        }
        if (ImGui.Button("Dessiner une gare"u8))
            Edit(new StationDesign { Name = "Ma gare" });
    }

    private static void Edit(StationDesign d)
    {
        _editing = d;
        DesignName.SetValue(d.Name);
        _status = "Pose à la souris pour voir la gare sous le curseur pendant que tu la règles.";
    }

    private static bool Slider(string label, ref double value, double min, double max, string format)
    {
        var v = (float)value;
        ImGui.SetNextItemWidth(220f);
        if (!ImGui.SliderFloat(label, ref v, (float)min, (float)max, format))
            return false;
        value = v;
        return true;
    }

    /// <summary>Éditeur de gare : quai, abri, bâtiment, stockage, couleur.</summary>
    private static void BuildEditor(Apoapsis.Game.Game game, StationDesign d)
    {
        ImGui.Text("Éditeur de gares"u8);
        ImGui.SetNextItemWidth(220f);
        if (ImGui.InputText("Nom du modèle"u8, DesignName.Buffer, ImGuiInputTextFlags.None))
        {
            DesignName.EvaluateLength();
            d.Name = System.Text.Encoding.UTF8.GetString(DesignName.ValueSpan).Trim();
        }
        Slider("Longueur du quai", ref d.Length, StationDesign.MinLength, StationDesign.MaxLength, "%.0f m");
        Slider("Largeur du quai", ref d.Width, StationDesign.MinWidth, StationDesign.MaxWidth, "%.1f m");
        ImGui.SetNextItemWidth(220f);
        ImGui.SliderInt("Quais"u8, ref d.Platforms, 1, 4);
        Combo("Abri", StationDesign.Shelters, ref d.Shelter);
        Combo("Bâtiment", StationDesign.Buildings, ref d.Building);
        var storage = Array.FindIndex(StationDesign.Storages, s => s.Id == d.Storage);
        Combo("Stockage", [.. StationDesign.Storages.Select(s => s.Name)], ref storage);
        d.Storage = StationDesign.Storages[Math.Max(storage, 0)].Id;
        if (d.Storage.Length > 0)
            Slider("Capacité", ref d.Capacity, 5.0, 100.0, "%.0f t");
        var color = new float3(d.R, d.G, d.B);
        ImGui.SetNextItemWidth(220f);
        if (ImGui.ColorEdit3("Couleur"u8, ref color))
            (d.R, d.G, d.B) = (color.X, color.Y, color.Z);
        d.Clamp();
        Safe.TextDisabled($"Masse {d.DryMass / 1000.0:0.0} t");

        if (ImGui.Button("Enregistrer le modèle"u8) && d.Name.Length > 0)
        {
            if (d.Id == PreviewId)
                d.Id = "";
            d.Save();
            if (game.RegisterStation(d) is { } saved)
                (_selected, _status) = (saved.Id, $"Modèle enregistré ({saved.Id}) : aussi au VAB, dans « Mes pièces ».");
            _editing = null;
        }
        Flow.Next("Fermer l'éditeur"u8);
        if (ImGui.Button("Fermer l'éditeur"u8))
            _editing = null;
    }

    private static void Combo(string label, string[] names, ref int index)
    {
        ImGui.SetNextItemWidth(220f);
        if (!ImGui.BeginCombo(label, names[Math.Clamp(index, 0, names.Length - 1)]))
            return;
        for (var i = 0; i < names.Length; i++)
            if (ImGui.Selectable(names[i], i == index))
                index = i;
        ImGui.EndCombo();
    }
}
