using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Fenêtre « Surface » (F3) : tout ce qui est au sol dans une seule page à onglets. Construire (catalogue
/// des pièces qui se posent au sol avec leur description, pose à la souris ou sur la carte, raccordements),
/// Objets (structures posées : description, déplacer, tourner, démolir), Voies (lignes et tronçons :
/// supprimer une ligne, un tronçon ou une partie, grande vitesse, retouche du tracé), puis les anciennes
/// fenêtres en onglets : Carte du réseau, Trains, Colonie, Statistiques, Recherche.
/// </summary>
public static class SurfaceUi
{
    /// <summary>APOAPSIS_SURFACE=1 (ou construire, objets, voies, carte, trains, colonie) : ouverte au lancement (captures).</summary>
    public static bool Open = Environment.GetEnvironmentVariable("APOAPSIS_SURFACE") is { Length: > 0 };

    public enum Tab { Build, Objects, Tracks, Map, Trains, Colony, Stats, Research }

    private static Tab? _request = Environment.GetEnvironmentVariable("APOAPSIS_SURFACE") switch
    {
        "objets" => Tab.Objects,
        "voies" => Tab.Tracks,
        "carte" => Tab.Map,
        "trains" => Tab.Trains,
        "colonie" => Tab.Colony,
        _ => null,
    };
    private static Tab _current = Tab.Build;

    /// <summary>Ouvre la fenêtre sur un onglet.</summary>
    public static void Show(Tab tab) => (Open, _request) = (true, tab);

    /// <summary>Ouvre l'onglet Construire sur la fiche d'une pièce (tutoriel de colonie).</summary>
    public static void ShowPart(string partId) => (Open, _request, _selectedPart, _selectedCraft) = (true, Tab.Build, partId, null);

    /// <summary>Ouvre la fenêtre sur la fiche d'une structure (clic sur elle dans la scène).</summary>
    public static void Select(Vessel v)
    {
        (Open, _request, _selectedObject, _confirmDemolish) = (true, Tab.Objects, v.Id, null);
        Multi.Clear();
    }

    /// <summary>Onglet affiché (la carte est dessinée seulement dans son onglet).</summary>
    public static bool Showing(Tab tab) => Open && _current == tab;

    // Annuler / rétablir : instantané de la partie avant chaque action de l'éditeur (15 au plus).
    private static readonly List<System.Text.Json.Nodes.JsonObject> UndoStack = [], RedoStack = [];

    /// <summary>Mémorise l'état avant une action de construction (pose, déplacement, rotation, démolition, voies).</summary>
    public static void Checkpoint(Apoapsis.Game.Game game)
    {
        UndoStack.Add(game.SaveState());
        if (UndoStack.Count > 15)
            UndoStack.RemoveAt(0);
        RedoStack.Clear();
    }

    private static void Undo(Apoapsis.Game.Game game)
    {
        if (UndoStack.Count == 0)
            return;
        RedoStack.Add(game.SaveState());
        var state = UndoStack[^1];
        UndoStack.RemoveAt(UndoStack.Count - 1);
        _status = game.LoadState(state) ? "Action annulée." : "Annulation impossible.";
        (_selectedObject, _selectedLine, _selectedTrack) = (null, null, null);
        Multi.Clear();
    }

    private static void Redo(Apoapsis.Game.Game game)
    {
        if (RedoStack.Count == 0)
            return;
        UndoStack.Add(game.SaveState());
        var state = RedoStack[^1];
        RedoStack.RemoveAt(RedoStack.Count - 1);
        _status = game.LoadState(state) ? "Action rétablie." : "Rétablissement impossible.";
        Multi.Clear();
    }

    /// <summary>Objets cochés pour une action groupée (démolir, déplacer, tourner).</summary>
    private static readonly HashSet<string> Multi = [];
    private static float _moveEast, _moveNorth;

    private static string _selectedPart = "usine_u1";
    // Véhicule du catalogue choisi (bac à sable) : sa fiche remplace celle de la pièce.
    private static string? _selectedCraft;
    private static List<(string Id, Craft Craft, string Source)>? _crafts;
    private static (string Id, Vessel Vessel)? _craftPreview;
    private static string? _selectedObject, _selectedLine, _selectedTrack;
    private static string? _confirmDemolish;
    private static float _cutFrom, _cutTo;
    private static string _status = "";
    private static readonly ImInputString Filter = new(48);

    public static void Build(Apoapsis.Game.Game game)
    {
        if (!Open)
            return;
        ImGui.SetNextWindowSize(new float2(820f, 680f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Surface (F3)"u8, ref Open))
        {
            ImGui.End();
            return;
        }
        // Annuler / rétablir (aussi Ctrl+Z / Ctrl+Y quand la fenêtre a le focus).
        var io = ImGui.GetIO();
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && io.KeyCtrl && !io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Z, false))
                Undo(game);
            if (ImGui.IsKeyPressed(ImGuiKey.Y, false))
                Redo(game);
        }
        if (UndoStack.Count == 0)
            ImGui.BeginDisabled();
        if (ImGui.SmallButton($"Annuler ({UndoStack.Count}) Ctrl+Z"))
            Undo(game);
        if (UndoStack.Count == 0)
            ImGui.EndDisabled();
        Flow.Next("Rétablir Ctrl+Y");
        if (RedoStack.Count == 0)
            ImGui.BeginDisabled();
        if (ImGui.SmallButton($"Rétablir ({RedoStack.Count}) Ctrl+Y"))
            Redo(game);
        if (RedoStack.Count == 0)
            ImGui.EndDisabled();
        if (ImGui.BeginTabBar("##surface"u8))
        {
            foreach (var (tab, label) in new[]
                     {
                         (Tab.Build, "Construire"), (Tab.Objects, "Objets"), (Tab.Tracks, "Voies"), (Tab.Map, "Carte"),
                         (Tab.Trains, "Trains"), (Tab.Colony, "Colonie"), (Tab.Stats, "Statistiques"), (Tab.Research, "Recherche"),
                     })
            {
                var flags = _request == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                if (!ImGui.BeginTabItem(label, flags))
                    continue;
                _current = tab;
                ImGui.PushTextWrapPos(0f);
                switch (tab)
                {
                    case Tab.Build: BuildTab(game); break;
                    case Tab.Objects: ObjectsTab(game); break;
                    case Tab.Tracks: TracksTab(game); break;
                    case Tab.Map: RailMapUi.Draw(game); break;
                    case Tab.Trains: TrainsUi.Draw(game); break;
                    case Tab.Colony: ColonyUi.Draw(game); break;
                    case Tab.Stats: StatsUi.Draw(game); break;
                    case Tab.Research: ResearchUi.Draw(game); break;
                }
                ImGui.PopTextWrapPos();
                ImGui.EndTabItem();
            }
            _request = null;
            ImGui.EndTabBar();
        }
        ImGui.End();
    }

    private static readonly float4 Title = new(0.55f, 0.85f, 1f, 1f);
    private static readonly float4 Warning = new(1f, 0.75f, 0.4f, 1f);

    private static string Km(double m) => m >= 1000.0 ? $"{m / 1000.0:0.0} km" : $"{m:0} m";

    // ------------------------------------------------------------------ Construire

    /// <summary>Catalogue des pièces posables au sol (à gauche), fiche de la pièce choisie et pose (à droite), raccordements.</summary>
    private static void BuildTab(Apoapsis.Game.Game game)
    {
        if (!game.Career)
        {
            if (ImGui.CollapsingHeader("Bac à sable : triches"u8))
                ColonyUi.Cheats(game, "");
            else
            {
                ImGui.SameLine();
                Safe.TextDisabled(game.PaysColonies ? "(construction payée en matériaux)"u8 : "(construction gratuite)"u8);
            }
        }
        var height = ImGui.GetContentRegionAvail().Y - 150f;
        if (ImGui.BeginChild("##catalogue"u8, new float2(Flow.Width(0.38f, 180f, 420f), height), ImGuiChildFlags.Borders))
        {
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.InputTextWithHint("##filtre"u8, "Rechercher..."u8, Filter.Buffer, ImGuiInputTextFlags.None))
                Filter.EvaluateLength();
            var filter = System.Text.Encoding.UTF8.GetString(Filter.ValueSpan).Trim();
            var parts = game.GroundParts().Where(p => filter.Length == 0 || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var group in parts.GroupBy(p => p.Module("rail_station") is not null ? "Gares et dépôt" : p.Category))
            {
                Safe.TextColored(Title, group.Key);
                foreach (var p in group)
                {
                    var locked = game.Career && !game.Unlocked(p);
                    if (ImGui.Selectable($"{p.Name}{(locked ? "  (verrouillée)" : "")}##piece{p.Id}", _selectedCraft is null && _selectedPart == p.Id))
                        (_selectedPart, _selectedCraft) = (p.Id, null);
                }
            }
            // Bac à sable : véhicules et vaisseaux du catalogue (plans fournis et ceux du joueur), sauf les trains.
            if (!game.Career)
            {
                _crafts ??= Craft.Catalog().Where(c => !game.IsTrainCraft(c.Craft)).OrderBy(c => c.Craft.Name).ToList();
                foreach (var group in _crafts.Where(c => filter.Length == 0 || c.Craft.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                             .GroupBy(c => c.Craft.Editor == "hangar" ? "Véhicules (bac à sable)" : "Fusées et vaisseaux (bac à sable)"))
                {
                    Safe.TextColored(Title, group.Key);
                    foreach (var (id, craft, source) in group)
                        if (ImGui.Selectable($"{craft.Name}{(source == "fourni" ? "" : "  (à moi)")}##plan{id}", _selectedCraft == id))
                            _selectedCraft = id;
                }
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##fiche"u8, new float2(0f, height), ImGuiChildFlags.Borders))
            Flow.Wrapped(() =>
            {
                if (_selectedCraft is { } id && _crafts?.FirstOrDefault(c => c.Id == id).Craft is { } craft)
                    VehicleSheet(game, id, craft);
                else
                    PartSheet(game);
            });
        ImGui.EndChild();

        // Raccordements à la souris.
        Safe.TextColored(Title, "Raccorder (à la souris, dans la scène)"u8);
        if (ImGui.Button("Tuyau"u8))
            ColonyUi.StartLink(LinkKind.Pipe);
        Flow.Next("Ligne électrique"u8);
        if (ImGui.Button("Ligne électrique"u8))
            ColonyUi.StartLink(LinkKind.Power);
        Flow.Next("Couloir"u8);
        if (ImGui.Button("Couloir"u8))
            ColonyUi.StartLink(LinkKind.Corridor);
        Flow.Next("Voie ferrée"u8);
        if (ImGui.Button("Voie ferrée"u8))
            ColonyUi.StartRail();
        Flow.Next("Évitement"u8);
        if (ImGui.Button("Évitement"u8))
            ColonyUi.StartLoop();
        Flow.Next("Relier deux gares (carte)"u8);
        if (ImGui.Button("Relier deux gares (carte)"u8))
            (RailMapUi.Mode, _request) = (RailMapUi.Tool.Select, Tab.Map);
        if (ColonyUi.PickingAny)
        {
            Safe.TextColored(Warning, ColonyUi.Picking is not null ? "Clique le premier module, puis le second."
                : ColonyUi.PickingTrackFrom is not null ? "Clique la gare de départ, des points du sol (jalons), puis la gare d'arrivée ou une voie."
                : ColonyUi.PickingLoop ? "Clique sur une voie : l'évitement y sera centré." : "Clique un tronçon pour le retoucher.");
            Flow.Next("Arrêter"u8);
            if (ImGui.SmallButton("Arrêter"u8))
                ColonyUi.StopPicking();
        }
        if (ColonyUi.Status.Length > 0)
            Safe.TextWrapped(ColonyUi.Status);
    }

    /// <summary>Fiche de la pièce choisie : description, masse, coût, recherche ; cap ; poser à la souris ou sur la carte.</summary>
    private static void PartSheet(Apoapsis.Game.Game game)
    {
        if (game.Catalog.Templates.GetValueOrDefault(_selectedPart) is not { } part)
        {
            Safe.TextDisabled("Choisis une pièce dans la liste."u8);
            return;
        }
        Safe.TextColored(Title, part.Name);
        // Aperçu : le bâtiment au sol (ou la pièce), rendu une fois puis gardé en texture.
        var body = game.Vessel.RefBody.Id;
        UiImages.Show($"piece:{part.Id}@{body}", () => PartThumbnail.Render(
            (Apoapsis.Game.Game.Groundable(part) ? PartModel.ForGround(part, body) : null) ?? PartModel.For(part)), new float2(160f, 160f) * ImGui.GetStyle().FontScaleMain);
        Safe.TextWrapped(part.Description.Length > 0 ? part.Description : "(sans description)");
        ImGui.Separator();
        ImGui.Text($"Masse : {part.DryMass / 1000.0:0.0} t   Encombrement : {part.SizeX:0.#} × {part.SizeY:0.#} × {part.SizeZ:0.#} m");
        if (part.CrewCapacity > 0)
            ImGui.Text($"Places : {part.CrewCapacity}");
        foreach (var m in part.Modules)
            Safe.BulletText(ModuleLine(m));
        ImGui.Text(game.PaysColonies ? $"Coût : {part.DryMass / 1000.0:0.0} t de matériaux" : "Coût : gratuit (bac à sable)");
        if (Apoapsis.Game.Game.TechOf(part.Id) is { } tech)
            Safe.TextColored(game.Researched(tech.Id) ? new float4(0.5f, 1f, 0.6f, 1f) : Warning,
                $"Recherche « {tech.Name} » {(game.Researched(tech.Id) ? "faite" : "à faire")}");
        ImGui.Separator();

        var heading = (float)StationUi.Heading;
        ImGui.SetNextItemWidth(Flow.Width(0.5f, 120f, 260f));
        if (ImGui.SliderFloat("Orientation"u8, ref heading, 0f, 360f, "%.0f°"u8))
            StationUi.Heading = heading;
        Flow.Next("+15°"u8);
        if (ImGui.SmallButton("+15°"u8))
            StationUi.Heading += 15.0;
        Flow.Next("+90°"u8);
        if (ImGui.SmallButton("+90°"u8))
            StationUi.Heading += 90.0;

        var placing = StationUi.Placing && StationUi.External && StationUi.Moving is null && StationUi.Selected == part.Id;
        if (!placing)
        {
            if (ImGui.Button("Poser à la souris"u8))
                StationUi.ArmPart(part.Id);
            if (ImGui.IsItemHovered())
                Safe.SetTooltip("Un fantôme suit le curseur dans la scène ; clic pour poser (à 10 km du vaisseau au plus)."u8);
        }
        else
        {
            Safe.TextColored(Warning, "Clique sur le sol pour poser (plusieurs à la suite).");
            if (ImGui.Button("Terminer la pose"u8))
                StationUi.Cancel(game);
            if (game.StationGhostProblem.Length > 0)
                Safe.TextColored(new float4(1f, 0.4f, 0.35f, 1f), game.StationGhostProblem);
        }
        ImGui.Checkbox("Aligner sur les voisins"u8, ref StationUi.Snap);
        if (ImGui.IsItemHovered())
            Safe.SetTooltip("À moins de 45 m d'une structure : même orientation (à 90° près), position calée au mètre dans ses axes."u8);
        Flow.Next("Poser sur la carte"u8);
        if (ImGui.Button("Poser sur la carte"u8))
        {
            (RailMapUi.PartId, RailMapUi.Mode, _request) = (part.Id, RailMapUi.Tool.Part, Tab.Map);
            StationUi.Cancel(game);
        }
        if (ImGui.IsItemHovered())
            Safe.SetTooltip("Jusqu'à 300 km d'une gare ou d'une colonie."u8);
        if (part.Module("rail_station") is not null)
        {
            Flow.Next("Dessiner une gare..."u8);
            if (ImGui.Button("Dessiner une gare..."u8))
                StationUi.Show(game);
        }
        if (StationUi.Status.Length > 0)
            Safe.TextWrapped(StationUi.Status);
        LinkSuggestions(game);
    }

    /// <summary>
    /// Raccordements proposés pour la dernière structure posée : un bouton par voisin à portée (60 m) et par liaison
    /// pas encore posée (tuyau, ligne, couloir), les plus proches d'abord.
    /// </summary>
    private static void LinkSuggestions(Apoapsis.Game.Game game)
    {
        if (StationUi.LastPlaced is not { } id || game.VesselById(id) is not { Landed: true } placed)
            return;
        var near = game.LinkCandidates(placed).OrderBy(c => c.Distance).Take(3).ToList();
        if (near.Count == 0)
            return;
        ImGui.SeparatorText($"Raccorder {placed.Name}");
        foreach (var (other, distance) in near)
        {
            ImGui.Text($"{other.Name} ({distance:0} m) :");
            foreach (var kind in Enum.GetValues<LinkKind>())
            {
                if (game.LinkBetween(placed, other, kind) is not null)
                    continue;
                var label = $"{ColonyNetwork.Title(kind)}##{kind}{other.Id}";
                Flow.Next(label);
                if (ImGui.SmallButton(label))
                {
                    Checkpoint(game);
                    _status = game.Link(placed, other, kind);
                    if (_status.Length == 0)
                        _status = $"{ColonyNetwork.Title(kind)} posé{ColonyNetwork.Agree(kind)} : {placed.Name} - {other.Name}.";
                }
            }
        }
        if (_status.Length > 0)
            Safe.TextWrapped(_status);
    }

    /// <summary>Fiche d'un véhicule du catalogue (bac à sable) : description, masse ; apparition à la souris ou à côté du vaisseau.</summary>
    private static void VehicleSheet(Apoapsis.Game.Game game, string id, Craft craft)
    {
        if (_craftPreview?.Id != id)
            _craftPreview = Vessel.FromCraft(craft, game.Catalog) is { } built ? (id, built) : null;
        Safe.TextColored(Title, craft.Name);
        if (_craftPreview?.Vessel is { } shown)
            UiImages.Show($"plan:{id}", () => PartThumbnail.Render(shown, craft.Editor == "hangar"), new float2(160f, 160f) * ImGui.GetStyle().FontScaleMain);
        Safe.TextWrapped(craft.Description.Length > 0 ? craft.Description : "(sans description)");
        ImGui.Separator();
        if (_craftPreview?.Vessel is { } v)
        {
            ImGui.Text($"{v.Parts.Count} pièces, {v.Mass / 1000.0:0.0} t, {v.Parts.Sum(p => p.CrewCapacity)} place(s)");
            Safe.TextDisabled(string.Join(", ", v.Parts.GroupBy(p => p.Name).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)));
        }
        ImGui.Text(craft.Editor == "hangar" ? "Posé sur ses roues (plan du hangar)." : "Posé debout (plan de l'atelier).");
        ImGui.Separator();

        var heading = (float)StationUi.Heading;
        ImGui.SetNextItemWidth(Flow.Width(0.5f, 120f, 260f));
        if (ImGui.SliderFloat("Cap"u8, ref heading, 0f, 360f, "%.0f°"u8))
            StationUi.Heading = heading;
        if (StationUi.Placing && StationUi.Vehicle == craft)
        {
            Safe.TextColored(Warning, "Clique sur le sol où le faire apparaître.");
            if (ImGui.Button("Annuler##vehicule"u8))
                StationUi.Cancel(game);
        }
        else if (ImGui.Button("Faire apparaître à la souris"u8))
            StationUi.ArmVehicle(craft);
        Flow.Next($"À côté de {game.Vessel.Name}");
        if (ImGui.Button($"À côté de {game.Vessel.Name}"))
        {
            // Sur le côté (est) du vaisseau piloté, hors de son emprise et de celle du véhicule.
            var frame = Apoapsis.Game.BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
            var here = frame.ToBody(game.Vessel.Position);
            var east = DVec3.UnitY.Cross(here.Normalized());
            east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
            var gap = game.Vessel.BoundingRadius + (_craftPreview?.Vessel.BoundingRadius ?? 10.0) + 10.0;
            Checkpoint(game);
            _status = game.SpawnVehicle(craft, here + east * gap, StationUi.Heading);
            if (_status.Length == 0)
                _status = $"{craft.Name} est apparu à {gap:0} m de {game.Vessel.Name}.";
        }
        Safe.TextDisabled("Il apparaît sans prendre ses commandes : onglet Objets, « Piloter »."u8);
        if (_status.Length > 0)
            Safe.TextWrapped(_status);
        if (StationUi.Status.Length > 0)
            Safe.TextWrapped(StationUi.Status);
    }

    /// <summary>Une ligne lisible par module de la pièce.</summary>
    private static string ModuleLine(PartModule m) => m switch
    {
        StorageModule s => $"Stockage : {Resources.Label(s.Kind)} ({s.Capacity / 1000.0:0.#} t)",
        DrillModule => "Foreuse : extrait le mélange local",
        ConverterModule => "Usine : transforme des ressources",
        BatteryModule b => $"Batterie : {b.Capacity / 1000.0:0.#} kWh",
        SolarModule sol => $"Énergie : {sol.Power / 1000.0:0.#} kW",
        ColonyCoreModule => "Fondation de colonie",
        _ => m.Type switch
        {
            "rail_station" => "Gare : quais, voies, trains",
            "depot" => "Dépôt : construit et révise les trains",
            "shipyard" => "Chantier : construit des vaisseaux sur place",
            "shelter" => "Abri",
            "command" => "Poste de commande (peut se piloter)",
            "life_support" => "Support de vie : air, eau, vivres pour l'équipage",
            "light" => "Projecteur (éclaire la nuit)",
            _ => m.Type,
        },
    };

    // ------------------------------------------------------------------ Objets

    /// <summary>Structures posées sur l'astre : liste (nature, distance), fiche de l'objet choisi et ses actions.</summary>
    private static void ObjectsTab(Apoapsis.Game.Game game)
    {
        var frame = Apoapsis.Game.BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
        var here = frame.ToBody(game.Vessel.Position);
        double Distance(Vessel v) => (frame.ToBody(v.Position) - here).Length();
        var structures = game.Structures().OrderBy(Distance).ToList();
        if (structures.Count == 0)
        {
            Safe.TextDisabled($"Rien de posé sur {game.Vessel.RefBody.Name} : onglet Construire.");
            return;
        }
        var height = ImGui.GetContentRegionAvail().Y;
        Multi.RemoveWhere(id => structures.All(v => v.Id != id));
        if (structures.All(v => v.Id != _selectedObject))
            _selectedObject = structures[0].Id; // la plus proche, faute de choix
        if (ImGui.BeginChild("##objets"u8, new float2(Flow.Width(0.4f, 180f, 440f), height), ImGuiChildFlags.Borders))
            foreach (var v in structures)
            {
                // Case : sélection groupée ; ligne : fiche de l'objet.
                var ticked = Multi.Contains(v.Id);
                if (ImGui.Checkbox($"##multi{v.Id}", ref ticked))
                {
                    if (ticked)
                        Multi.Add(v.Id);
                    else
                        Multi.Remove(v.Id);
                }
                ImGui.SameLine();
                if (ImGui.Selectable($"{Apoapsis.Game.Game.Kind(v),-8} {v.Name}  ({Km(Distance(v))})##obj{v.Id}", _selectedObject == v.Id))
                    (_selectedObject, _confirmDemolish) = (v.Id, null);
            }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##objet"u8, new float2(0f, height), ImGuiChildFlags.Borders))
            Flow.Wrapped(() => ObjectSheet(game, structures.FirstOrDefault(v => v.Id == _selectedObject)));
        ImGui.EndChild();
    }

    private static void ObjectSheet(Apoapsis.Game.Game game, Vessel? v)
    {
        if (Multi.Count >= 2)
        {
            GroupSheet(game);
            return;
        }
        if (v is null)
        {
            Safe.TextDisabled("Choisis un objet dans la liste."u8);
            return;
        }
        Safe.TextColored(Title, $"{v.Name}  ({Apoapsis.Game.Game.Kind(v)})");
        var root = v.Parts[Apoapsis.Game.Game.StationPart(v) ?? 0];
        Safe.TextWrapped(root.Description.Length > 0 ? root.Description : root.Name);
        ImGui.Text($"{v.Parts.Count} pièce{(v.Parts.Count > 1 ? "s" : "")}, {v.Mass / 1000.0:0.0} t");
        if (v.Parts.Count > 1)
            Safe.TextDisabled(string.Join(", ", v.Parts.GroupBy(p => p.Name).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)));
        var links = game.Links.Count(l => l.A == v.Id || l.B == v.Id);
        var tracks = game.Tracks.Count(t => t.A == v.Id || t.B == v.Id);
        ImGui.Text($"Raccordements : {links} tuyau(x) / ligne(s) / couloir(s), {tracks} voie(s)");
        ImGui.Separator();

        // Déplacer, tourner.
        var moving = StationUi.Placing && StationUi.Moving == v.Id;
        if (!moving)
        {
            if (ImGui.Button("Déplacer à la souris"u8))
                StationUi.StartMoveExternal(game, v);
        }
        else
        {
            Safe.TextColored(Warning, "Clique sur le sol où le mettre.");
            if (ImGui.Button("Annuler"u8))
                StationUi.Cancel(game);
        }
        ImGui.SameLine();
        ImGui.Text("Tourner :"u8);
        foreach (var (label, angle) in new[] { ("-15°", -15.0), ("+15°", 15.0), ("+90°", 90.0) })
        {
            Flow.Next($"{label}##tourner{angle}");
            if (ImGui.SmallButton($"{label}##tourner{angle}"))
            {
                Checkpoint(game);
                _status = game.RotateStructure(v, angle);
            }
        }
        if (game.Controllable.Contains(v))
        {
            Flow.Next("Piloter"u8);
            if (ImGui.Button("Piloter"u8))
                game.SwitchTo(v);
        }
        if (Apoapsis.Game.Game.StationPart(v) is not null)
        {
            Flow.Next("Relier (carte)"u8);
            if (ImGui.Button("Relier (carte)"u8))
                (RailMapUi.Mode, _request) = (RailMapUi.Tool.Select, Tab.Map);
        }

        // Démolir (confirmation).
        if (_confirmDemolish != v.Id)
        {
            if (ImGui.Button("Démolir..."u8))
                _confirmDemolish = v.Id;
        }
        else
        {
            Safe.TextColored(Warning, $"Démolir {v.Name} et ses {links + tracks} raccordement(s) ?");
            if (ImGui.Button("Oui, démolir"u8))
            {
                Checkpoint(game);
                _status = game.Demolish(v);
                if (_status.Length == 0)
                    (_selectedObject, _status) = (null, $"{v.Name} démoli.");
                _confirmDemolish = null;
            }
            Flow.Next("Non"u8);
            if (ImGui.Button("Non"u8))
                _confirmDemolish = null;
        }
        if (_status.Length > 0)
            Safe.TextWrapped(_status);
        if (StationUi.Status.Length > 0 && StationUi.Moving is null)
            Safe.TextDisabled(StationUi.Status);

        // Gestion de la structure elle-même : fondation, stocks, machines, raccordements, gare, rover...
        ImGui.SeparatorText("Gestion"u8);
        ColonyUi.DrawVessel(game, v);
    }

    /// <summary>Action groupée sur les objets cochés : tourner chacun, déplacer tous du même décalage, démolir.</summary>
    private static void GroupSheet(Apoapsis.Game.Game game)
    {
        var chosen = Multi.Select(game.VesselById).OfType<Vessel>().ToList();
        Safe.TextColored(Title, $"Sélection : {chosen.Count} objets");
        Safe.TextDisabled(string.Join(", ", chosen.Select(v => v.Name)));
        ImGui.Separator();
        ImGui.Text("Déplacer tous de (m) :"u8);
        ImGui.SetNextItemWidth(Flow.Width(0.45f, 100f, 200f));
        ImGui.DragFloat("vers l'est##groupe"u8, ref _moveEast, 1f, -5000f, 5000f, "%.0f"u8);
        ImGui.SetNextItemWidth(Flow.Width(0.45f, 100f, 200f));
        ImGui.DragFloat("vers le nord##groupe"u8, ref _moveNorth, 1f, -5000f, 5000f, "%.0f"u8);
        if (ImGui.Button("Déplacer la sélection"u8) && game.GroundFor(game.Vessel.RefBody)?.Field is { } field)
        {
            Checkpoint(game);
            var frame = Apoapsis.Game.BodyFrame.At(game.Vessel.RefBody, game.System.Ut);
            var refused = new List<string>();
            foreach (var v in chosen)
            {
                var at = frame.ToBody(v.Position);
                var up = at.Normalized();
                var east = DVec3.UnitY.Cross(up);
                east = east.LengthSquared() < 1e-12 ? DVec3.UnitX : east.Normalized();
                var north = up.Cross(east);
                var dir = (at + east * _moveEast + north * _moveNorth).Normalized();
                if (game.MoveStructure(v, dir * (field.Radius + field.Height(dir)), 0.0, fromMap: true) is { Length: > 0 } why)
                    refused.Add($"{v.Name} : {why}");
            }
            _status = refused.Count == 0 ? $"{chosen.Count} objets déplacés." : string.Join("\n", refused);
        }
        ImGui.Text("Tourner chacun :"u8);
        foreach (var (label, angle) in new[] { ("-15°", -15.0), ("+15°", 15.0), ("+90°", 90.0) })
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"{label}##groupe{angle}"))
            {
                Checkpoint(game);
                foreach (var v in chosen)
                    game.RotateStructure(v, angle);
            }
        }
        if (_confirmDemolish != "groupe")
        {
            if (ImGui.Button("Démolir la sélection..."u8))
                _confirmDemolish = "groupe";
        }
        else
        {
            Safe.TextColored(Warning, $"Démolir ces {chosen.Count} objets et leurs raccordements ?");
            if (ImGui.Button("Oui, tout démolir"u8))
            {
                Checkpoint(game);
                var failed = chosen.Select(v => (v.Name, Why: game.Demolish(v))).Where(r => r.Why.Length > 0).ToList();
                _status = failed.Count == 0 ? $"{chosen.Count} objets démolis." : string.Join("\n", failed.Select(f => $"{f.Name} : {f.Why}"));
                Multi.Clear();
                _confirmDemolish = null;
            }
            ImGui.SameLine();
            if (ImGui.Button("Non"u8))
                _confirmDemolish = null;
        }
        if (ImGui.SmallButton("Tout décocher"u8))
            Multi.Clear();
        if (_status.Length > 0)
            Safe.TextWrapped(_status);
    }

    // ------------------------------------------------------------------ Voies

    /// <summary>Lignes (gare à gare à travers les jalons) et leurs tronçons ; supprimer, couper une partie, grande vitesse, retouche.</summary>
    private static void TracksTab(Apoapsis.Game.Game game)
    {
        var lines = game.TrackLines();
        if (lines.Count == 0)
        {
            Safe.TextDisabled("Aucune voie : pose des gares (Construire) puis relie-les (Carte)."u8);
            return;
        }
        // Bouts d'une ligne : le nœud du premier tronçon que le deuxième ne touche pas, et de même au dernier.
        string Ends(List<Track> line)
        {
            if (line.Count == 1)
                return $"{game.NodeName(line[0].A)} - {game.NodeName(line[0].B)}";
            static string Outer(Track t, Track neighbour) => t.A == neighbour.A || t.A == neighbour.B ? t.B : t.A;
            return $"{game.NodeName(Outer(line[0], line[1]))} - {game.NodeName(Outer(line[^1], line[^2]))}";
        }
        // Voies à quai (de la gorge d'entrée à la gare) : rangées sous leur gare, après les lignes.
        static bool Platform(List<Track> l) => l.Count == 1 && (l[0].Platform > 0 || l[0].A.StartsWith("aig-", StringComparison.Ordinal) != l[0].B.StartsWith("aig-", StringComparison.Ordinal)) && l[0].Length < 400.0;
        lines = [.. lines.OrderBy(Platform).ThenBy(Ends)];
        var height = ImGui.GetContentRegionAvail().Y;
        var platformsShown = false;
        if (ImGui.BeginChild("##lignes"u8, new float2(Flow.Width(0.42f, 200f, 480f), height), ImGuiChildFlags.Borders))
            foreach (var line in lines)
            {
                if (Platform(line) && !platformsShown)
                {
                    ImGui.Separator();
                    Safe.TextDisabled("Voies à quai et raccords"u8);
                    platformsShown = true;
                }
                var id = line[0].Id;
                var tag = line.All(t => t.HighSpeed) ? "  [grande vitesse]" : "";
                if (ImGui.Selectable($"{Ends(line)}  ({Km(line.Sum(t => t.Length))}){tag}##ligne{id}", line.Any(t => t.Id == _selectedLine)))
                    (_selectedLine, _selectedTrack) = (id, line.Count == 1 ? id : null);
            }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##ligne"u8, new float2(0f, height), ImGuiChildFlags.Borders))
        {
            var chosen = lines.FirstOrDefault(l => l.Any(t => t.Id == _selectedLine));
            if (chosen is null)
                Safe.TextDisabled("Choisis une ligne dans la liste."u8);
            else
                Flow.Wrapped(() => LineSheet(game, chosen, Ends(chosen)));
        }
        ImGui.EndChild();
    }

    private static void LineSheet(Apoapsis.Game.Game game, List<Track> line, string name)
    {
        Safe.TextColored(Title, name);
        var high = line.All(t => t.HighSpeed);
        ImGui.Text($"{Km(line.Sum(t => t.Length))}, {line.Count} tronçon{(line.Count > 1 ? "s" : "")}, {(high ? "grande vitesse" : "ligne normale (120 km/h)")}"
                   + (line.All(t => t.Electrified) ? ", alimentée" : ""));
        if (ImGui.Checkbox("Ligne à grande vitesse"u8, ref high))
        {
            Checkpoint(game);
            game.SetHighSpeed(line, high);
        }
        Flow.Next("Supprimer la ligne"u8);
        if (ImGui.Button("Supprimer la ligne"u8))
        {
            Checkpoint(game);
            game.RemoveLine(line);
            (_selectedLine, _selectedTrack, _status) = (null, null, $"Ligne {name} démontée.");
            return;
        }
        Flow.Next("Retoucher à la souris"u8);
        if (ImGui.Button("Retoucher à la souris"u8))
            ColonyUi.StartEdit();
        if (ImGui.IsItemHovered())
            Safe.SetTooltip("Clique un tronçon dans la scène, puis déplace ses jalons."u8);
        ImGui.Separator();
        ImGui.Text("Tronçons :"u8);
        foreach (var t in line)
            if (ImGui.Selectable($"{game.NodeName(t.A)} - {game.NodeName(t.B)}  ({Km(t.Length)})##tr{t.Id}", _selectedTrack == t.Id))
                (_selectedTrack, _cutFrom, _cutTo) = (t.Id, (float)(t.Length * 0.4), (float)(t.Length * 0.6));
        if (game.TrackById(_selectedTrack ?? "") is { } track && line.Contains(track))
        {
            ImGui.Separator();
            Safe.TextColored(Title, $"Tronçon {game.NodeName(track.A)} - {game.NodeName(track.B)}");
            if (ImGui.Button("Supprimer ce tronçon"u8))
            {
                Checkpoint(game);
                game.RemoveTrack(track);
                (_selectedTrack, _status) = (null, "Tronçon démonté.");
                return;
            }
            ImGui.Text("Supprimer une partie (m depuis le premier bout) :"u8);
            ImGui.SetNextItemWidth(Flow.Width(0.7f, 160f, 360f));
            ImGui.DragFloatRange2("##partie"u8, ref _cutFrom, ref _cutTo, (float)Math.Max(track.Length / 200.0, 1.0), 0f, (float)track.Length,
                "de %.0f m"u8, "à %.0f m"u8, ImGuiSliderFlags.AlwaysClamp);
            Flow.Next("Supprimer la partie"u8);
            if (ImGui.Button("Supprimer la partie"u8))
            {
                Checkpoint(game);
                _status = game.RemoveTrackPart(track, _cutFrom, _cutTo) is { Length: > 0 } why ? why : $"Partie démontée ({_cutTo - _cutFrom:0} m).";
            }
        }
        if (_status.Length > 0)
            Safe.TextWrapped(_status);
    }
}
