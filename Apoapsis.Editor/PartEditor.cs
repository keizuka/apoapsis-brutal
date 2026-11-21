using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Éditeur de pièces (phase 1 : la forme) : le joueur dessine une capsule, un cockpit d'avion,
/// un réservoir ou une structure (profil de révolution, diamètre, hauteur, section, verrière,
/// couleur) et l'enregistre parmi « Mes pièces » (<see cref="PartDesign"/>). L'aperçu est la
/// pièce seule dans le VAB (dans le hangar pour un cockpit d'avion), à la caméra orbitale.
/// </summary>
public sealed class PartEditor
{
    private static PartEditor? _instance, _engines, _active;

    /// <summary>Éditeur de pièces (capsules, cockpits, réservoirs, structures).</summary>
    public static PartEditor Of(Apoapsis.Game.Game game) => _instance ??= new PartEditor(game, engines: false);

    /// <summary>Éditeur de moteurs (plaque de poussée, chambres, cardan).</summary>
    public static PartEditor Engines(Apoapsis.Game.Game game) => _engines ??= new PartEditor(game, engines: true);

    /// <summary>Éditeur affiché par la vue <see cref="ViewMode.PartEditor"/>.</summary>
    public static PartEditor Active(Apoapsis.Game.Game game) => _active ?? Of(game);

    /// <summary>Ouvre l'éditeur de pièces ou de moteurs.</summary>
    public static void Show(Apoapsis.Game.Game game, bool engines)
    {
        _active = engines ? Engines(game) : Of(game);
        game.View = ViewMode.PartEditor;
    }

    private readonly bool _engineMode;

    private readonly Apoapsis.Game.Game _game;
    private readonly VabScene _scene = new();
    private readonly PartCatalog _previewCatalog = new();
    private CraftEditor _preview;
    private string _previewId = "";
    private int _revision;

    public PartDesign Design { get; private set; } = new();
    private string _savedText = "";
    private List<PartDesign> _saved = [];
    private string _status = "";
    private int _selectedPoint = -1;
    private bool _draggingPoint;
    private string _deleteArmed = "";
    private readonly ImInputString _name = new(48);

    private double _yaw = 0.8, _pitch = 0.25, _distance = 9.0;
    private bool _orbiting;
    private double _lastX, _lastY;
    private DVec3 _camPos, _forward = -DVec3.UnitZ, _up = DVec3.UnitY;

    /// <summary>« Aménager le poste » : pièce dont Program ouvre le poste (éditeur de poste en mode joueur).</summary>
    public static PartDesign? DeckRequest;

    private PartEditor(Apoapsis.Game.Game game, bool engines)
    {
        _game = game;
        _engineMode = engines;
        _preview = new CraftEditor(_previewCatalog);
        New();
    }

    private bool Hangar => Design.Role == "cockpit";

    /// <summary>Modifications non enregistrées.</summary>
    public bool Dirty => Design.ToJsonText() != _savedText;

    /// <summary>Repart d'une pièce neuve (capsule à bouclier, 1 place).</summary>
    public void New()
    {
        Design = _engineMode
            ? new PartDesign { Name = "Nouveau moteur", Role = PartDesign.EngineRole, Diameter = 2.0, R = 0.75f, G = 0.75f, B = 0.77f, Metal = true }
            : new PartDesign { Name = "Nouvelle capsule" };
        Design.Id = PartDesign.NewId(Design.Name, Taken);
        _savedText = "";
        Reloaded();
    }

    /// <summary>Pièce neuve d'un rôle donné, avec son profil de départ (captures : APOAPSIS_PIECE_ROLE).</summary>
    /// <summary>Moteur de capture (APOAPSIS_MOTEUR) : disposition, nombre, poussée, tuyère ; la plaque s'agrandit à la mesure.</summary>
    public void SetEngineForCapture(string layout, int count, double thrust, bool vacuum)
    {
        (Design.Layout, Design.EngineCount, Design.EngineThrust, Design.VacuumNozzle) = (layout, count, thrust, vacuum);
        // Plaque juste assez grande pour la disposition.
        for (var i = 0; i < 200 && Design.EngineProblem.Length > 0; i++)
        {
            Design.Diameter *= 1.05;
            Design.Clamp();
        }
        Changed(frame: true);
    }

    public void NewOfRole(string role)
    {
        New();
        SetRole(role);
        Reloaded();
    }

    public void Open(PartDesign design)
    {
        Design = design.Copy();
        _savedText = Design.ToJsonText();
        Reloaded();
    }

    /// <summary>Autre pièce à l'écran : nom, liste des pièces enregistrées, aperçu cadré.</summary>
    private void Reloaded()
    {
        _name.SetValue(Design.Name);
        _saved = MySaved();
        _selectedPoint = -1;
        Changed(frame: true);
    }

    /// <summary>Pièces enregistrées de cet éditeur : les moteurs, ou tout le reste.</summary>
    private List<PartDesign> MySaved() => [.. PartDesign.LoadAll().Where(d => (d.Role == PartDesign.EngineRole) == _engineMode)];

    private bool Taken(string id) => _game.Catalog.Template(id) is not null || File.Exists(PartDesign.PathOf(id));

    /// <summary>Le dessin a changé : refait la pièce d'aperçu (nouvel identifiant, le modèle 3D est refait).</summary>
    private void Changed(bool frame = false)
    {
        Design.Clamp();
        var json = Design.ToJson();
        if (_previewId.Length > 0)
        {
            PartModel.Forget(_previewId);
            _previewCatalog.Remove(_previewId);
        }
        _previewId = $"{PartDesign.Prefix}apercu_{_revision++}";
        json["id"] = _previewId;
        if (PartCatalog.ParsePart(json.ToJsonString()) is { } part)
            _previewCatalog.Put(part);
        _preview = new CraftEditor(_previewCatalog) { Mode = Hangar ? "hangar" : "" };
        _preview.Load(new Craft { Parts = [new CraftPart { PartId = _previewId }], Editor = Hangar ? "hangar" : "" });
        if (frame)
            _distance = Math.Clamp(Math.Max(Design.Diameter, Design.Height) * 2.4 + 2.0, 3.0, 80.0);
    }

    // ------------------------------------------------------------------ vue 3D

    public void Update(Renderer renderer)
    {
        var window = renderer.Window;
        var io = ImGui.GetIO();
        Glfw.PInvoke.GetCursorPos(window, out var mx, out var my);
        var right = Glfw.PInvoke.GetMouseButton(window, Glfw.Constants.GLFW_MOUSE_BUTTON_RIGHT) == Glfw.Constants.GLFW_PRESS;
        if (right && !_orbiting && !io.WantCaptureMouse)
            _orbiting = true;
        if (!right)
            _orbiting = false;
        if (_orbiting)
        {
            _yaw -= (mx - _lastX) * 0.006;
            _pitch = Math.Clamp(_pitch + (my - _lastY) * 0.006, -1.2, 1.45);
        }
        (_lastX, _lastY) = (mx, my);
        if (io.MouseWheel != 0f && !io.WantCaptureMouse)
            _distance = Math.Clamp(_distance * Math.Pow(0.88, io.MouseWheel), 1.5, 120.0);

        var target = VabScene.Offset(_preview, Hangar);
        var (sy, cy) = Math.SinCos(_yaw);
        var (sp, cp) = Math.SinCos(_pitch);
        _camPos = target + new DVec3(cp * sy, sp, cp * cy) * _distance;
        _forward = (target - _camPos).Normalized();
        var side = _forward.Cross(DVec3.UnitY);
        side = side.LengthSquared() > 1e-9 ? side.Normalized() : DVec3.UnitX;
        _up = side.Cross(_forward);
        // La pièce au milieu de la place libre, à droite du panneau : la caméra glisse à gauche.
        var aspect = (double)renderer.Width / renderer.Height;
        var shift = _panelWidth / Math.Max(renderer.Width, 1.0) * TanFov * aspect * _distance;
        _camPos -= side * shift;
    }

    private const double TanFov = 0.4663;   // tan(25°) : champ de 50°
    private float _panelWidth = 400f;

    public SceneView BuildScene(Renderer renderer, double time)
    {
        var tanFov = (float)TanFov;
        var aspect = (float)renderer.Width / renderer.Height;
        return _scene.Build(_preview, Hangar, _camPos, _forward, _up, tanFov, aspect, 2f * tanFov / renderer.Height, null, [], time);
    }

    // ---------------------------------------------------------------- interface

    /// <summary>Fenêtres de l'éditeur ; renvoie vrai quand le joueur revient au menu.</summary>
    public bool BuildUi()
    {
        var display = ImGui.GetIO().DisplaySize;
        var back = false;
        var width = Math.Clamp(display.X * 0.27f, 360f, 460f);
        ImGui.SetNextWindowPos(new float2(8f, 8f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width, display.Y - 16f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin(_engineMode ? "Éditeur de moteurs###editeur"u8 : "Éditeur de pièces###editeur"u8, ImGuiWindowFlags.NoCollapse))
        {
            _panelWidth = ImGui.GetWindowPos().X + ImGui.GetWindowSize().X;
            BuildLibrary();
            if (ImGui.Button("Enregistrer"u8, new float2(120f, 0f)))
                Save();
            Flow.Next("Essayer au VAB"u8);
            if (ImGui.Button("Essayer au VAB"u8, new float2(130f, 0f)) && Save())
                TryInEditor();
            Flow.Next("Menu"u8);
            if (ImGui.Button("Menu"u8, new float2(80f, 0f)))
                back = true;
            if (Design.Crewed)
            {
                BuildInterior();
                if (Design.Interior.Length > 0)
                    ImGui.BeginDisabled();
                if (ImGui.Button(Design.HasDeck ? "Aménager le poste"u8 : "Aménager le poste (nouveau)"u8, new float2(-1f, 0f)))
                    FitOut();
                if (Design.Interior.Length > 0)
                    ImGui.EndDisabled();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Tableau de bord de la cabine : interrupteurs, écrans, DSKY, FDAI.\nPoste vide, ou copie d'un poste du jeu (l'original ne change pas)."u8);
            }
            if (_status.Length > 0)
                ImGui.TextWrapped(_status);
            ImGui.Separator();
            if (_engineMode)
                BuildEngine();
            else
            {
                BuildShape();
                ImGui.Separator();
                BuildProfile();
                ImGui.Separator();
                BuildContents();
            }
            ImGui.Separator();
            BuildLook();
            ImGui.Separator();
            BuildSummary();
        }
        ImGui.End();

        ImGui.GetForegroundDrawList().AddText(new float2(width + 24f, display.Y - 30f), new ImColor8(170, 190, 200, 255),
            "clic droit glissé : tourner   molette : zoom   Échap : menu"u8);
        return back;
    }

    private void BuildLibrary()
    {
        ImGui.TextColored(new float4(0.43f, 0.67f, 1f, 1f), "Mes pièces"u8);
        if (ImGui.BeginChild("##mespieces"u8, new float2(0f, 90f), ImGuiChildFlags.Borders))
        {
            if (_saved.Count == 0)
                ImGui.TextDisabled("Aucune pièce enregistrée."u8);
            foreach (var d in _saved)
            {
                if (ImGui.Selectable($"{d.Name}   ({PartDesign.RoleName(d.Role)})##{d.Id}", d.Id == Design.Id))
                    Open(d);
            }
        }
        ImGui.EndChild();
        if (ImGui.Button("Nouvelle"u8))
            New();
        Flow.Next("Dupliquer"u8);
        if (ImGui.Button("Dupliquer"u8))
        {
            var copy = Design.Copy();
            copy.Name = Design.Name + " (copie)";
            copy.Id = PartDesign.NewId(copy.Name, Taken);
            Design = copy;
            _savedText = "";
            Reloaded();
        }
        ImGui.SameLine();
        var saved = File.Exists(PartDesign.PathOf(Design.Id));
        if (!saved)
            ImGui.BeginDisabled();
        if (ImGui.Button(_deleteArmed == Design.Id ? "Sûr ?"u8 : "Supprimer"u8))
        {
            if (_deleteArmed == Design.Id)
            {
                PartDesign.Delete(Design.Id);
                _game.Catalog.Remove(Design.Id);
                PartModel.Forget(Design.Id);
                _status = $"« {Design.Name} » supprimée.";
                _deleteArmed = "";
                New();
            }
            else
                _deleteArmed = Design.Id;
        }
        Flow.Next("Exporter"u8);
        if (ImGui.Button("Exporter"u8))
            Export();
        if (!saved)
            ImGui.EndDisabled();
        ImGui.SameLine();
        BuildImport();
    }

    private readonly ImInputString _importPath = new(260);

    /// <summary>Exporte la pièce enregistrée (avec son poste) dans ~/apoapsis-pieces, à partager.</summary>
    private void Export()
    {
        try
        {
            _status = $"Exportée : {Design.Export()}" + (Design.HasDeck ? " (avec son poste)" : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _status = $"Export impossible : {e.Message}";
        }
    }

    /// <summary>Import : un fichier de ~/apoapsis-pieces, ou un chemin quelconque.</summary>
    private void BuildImport()
    {
        if (ImGui.Button("Importer..."u8))
            ImGui.OpenPopup("##import"u8);
        if (!ImGui.BeginPopup("##import"u8))
            return;
        var folder = PartDesign.ExportFolder;
        ImGui.TextDisabled($"Pièces de {folder} :");
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json").OrderBy(f => f).ToList() : [];
        if (files.Count == 0)
            ImGui.TextDisabled("(aucune)"u8);
        foreach (var file in files)
            if (ImGui.Selectable(Path.GetFileNameWithoutExtension(file)))
                Import(file);
        ImGui.Separator();
        ImGui.SetNextItemWidth(320f);
        ImGui.InputTextWithHint("##chemin"u8, "ou le chemin d'un fichier .json"u8, _importPath.Buffer, ImGuiInputTextFlags.None);
        Flow.Next("Importer"u8);
        if (ImGui.Button("Importer"u8))
        {
            _importPath.EvaluateLength();
            Import(System.Text.Encoding.UTF8.GetString(_importPath.ValueSpan).Trim());
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void Import(string path)
    {
        if (PartDesign.Import(path, Taken) is not { } design)
        {
            _status = $"Ce fichier n'est pas une pièce de l'éditeur : {path}";
            return;
        }
        PartModel.Forget(design.Id);
        if (PartCatalog.ParsePart(design.ToJsonText()) is { } part)
            _game.Catalog.Put(part);
        Open(design);
        _status = $"« {design.Name} » importée{(design.HasDeck ? ", avec son poste" : "")}.";
    }

    private void BuildShape()
    {
        var d = Design;
        var changed = false;
        ImGui.SetNextItemWidth(-90f);
        if (ImGui.InputText("Nom"u8, _name.Buffer, ImGuiInputTextFlags.None))
        {
            _name.EvaluateLength();
            d.Name = System.Text.Encoding.UTF8.GetString(_name.ValueSpan).Trim();
            if (d.Name.Length == 0)
                d.Name = "Pièce";
            // Une pièce pas encore enregistrée prend l'identifiant de son nom.
            if (!File.Exists(PartDesign.PathOf(d.Id)))
                d.Id = PartDesign.NewId(d.Name, Taken);
        }

        var role = Array.IndexOf(PartDesign.Roles, d.Role);
        ImGui.SetNextItemWidth(-90f);
        if (ImGui.BeginCombo("Rôle"u8, PartDesign.RoleNames[role]))
        {
            for (var i = 0; i < PartDesign.Roles.Length; i++)
                if (ImGui.Selectable(PartDesign.RoleNames[i], i == role) && i != role)
                {
                    SetRole(PartDesign.Roles[i]);
                    changed = true;
                }
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(-90f);
        if (ImGui.BeginCombo("Profil"u8, "Choisir un profil..."u8))
        {
            foreach (var (_, name, points) in PartDesign.Presets)
                if (ImGui.Selectable(name))
                {
                    d.Profile = [.. points];
                    changed = true;
                }
            ImGui.EndCombo();
        }

        changed |= Slider("Diamètre (m)", ref d.Diameter, PartDesign.MinDiameter, PartDesign.MaxDiameter, "%.2f");
        changed |= Slider("Hauteur (m)", ref d.Height, PartDesign.MinHeight, PartDesign.MaxHeight, "%.2f");
        if (d.Crewed)
        {
            var seats = d.Seats;
            ImGui.SetNextItemWidth(-90f);
            if (ImGui.SliderInt("Places"u8, ref seats, 1, d.Role == "cockpit" ? 2 : 7))
            {
                d.Seats = seats;
                changed = true;
            }
        }
        if (d.Role == "cockpit")
        {
            changed |= Slider("Section h/l", ref d.Flatten, 0.5, 1.0, "%.2f");
            changed |= Slider("Verrière : position", ref d.CanopyAt, 0.1, 0.9, "%.2f");
            changed |= Slider("Verrière : longueur", ref d.CanopyLength, 0.6, Math.Max(0.6, d.Height * 0.9), "%.2f m");
            changed |= Slider("Verrière : hauteur", ref d.CanopyHeight, 0.2, 1.2, "%.2f m");
        }
        if (changed)
            Changed();
    }

    /// <summary>Change de rôle, avec un profil et des dimensions de départ adaptés.</summary>
    private void SetRole(string role)
    {
        var d = Design;
        d.Role = role;
        d.Profile = [.. PartDesign.Presets.First(p => p.Id == role switch
        {
            "capsule" => "capsule",
            "cockpit" => "nez",
            "reservoir" => "cylindre",
            _ => "adaptateur",
        }).Points];
        (d.Diameter, d.Height) = role switch
        {
            "cockpit" => (1.4, 3.2),
            "reservoir" => (2.4, 6.0),
            "capsule" => (2.4, 2.6),
            _ => (2.4, 1.2),
        };
        d.Flatten = role == "cockpit" ? 0.85 : 1.0;
        // Pièce pas encore enregistrée au nom par défaut : le nom (et l'identifiant) suit le rôle.
        if (!File.Exists(PartDesign.PathOf(d.Id)) && d.Name.StartsWith("Nouve", StringComparison.Ordinal))
        {
            d.Name = role switch
            {
                "cockpit" => "Nouveau cockpit",
                "reservoir" => "Nouveau réservoir",
                "structure" => "Nouvelle structure",
                _ => "Nouvelle capsule",
            };
            d.Id = PartDesign.NewId(d.Name, Taken);
            _name.SetValue(d.Name);
        }
    }

    private static bool Slider(string label, ref double value, double min, double max, string format)
    {
        var v = (float)value;
        ImGui.SetNextItemWidth(-140f);
        if (!ImGui.SliderFloat(label, ref v, (float)min, (float)max, format))
            return false;
        value = v;
        return true;
    }

    /// <summary>
    /// Profil en coupe (moitié droite, bas en bas) : points déplaçables à la souris, clic sur
    /// le trait pour ajouter un point, clic droit sur un point pour le retirer.
    /// </summary>
    private void BuildProfile()
    {
        var d = Design;
        ImGui.TextColored(new float4(0.43f, 0.67f, 1f, 1f), "Profil (glisser les points)"u8);
        var avail = ImGui.GetContentRegionAvail().X;
        var size = new float2(avail, Math.Min(avail * 0.8f, 220f));
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##profil"u8, size);
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(origin, origin + size, new ImColor8(14, 20, 30, 255));

        // Échelle commune aux deux axes : la coupe garde ses proportions.
        const float margin = 14f;
        var scale = Math.Min((size.X - 2f * margin) / (float)(d.Diameter * 0.5), (size.Y - 2f * margin) / (float)d.Height);
        var axisX = origin.X + margin;
        var bottom = origin.Y + size.Y - margin;
        float2 Screen((double R, double Y) p) =>
            new(axisX + (float)(p.R * d.Diameter * 0.5) * scale, bottom - (float)((p.Y + 0.5) * d.Height) * scale);
        (double R, double Y) Model(float2 s) =>
            (Math.Clamp((s.X - axisX) / scale / (d.Diameter * 0.5), 0.0, 1.0), Math.Clamp((bottom - s.Y) / scale / d.Height - 0.5, -0.5, 0.5));

        // Axe de révolution et grille d'un mètre.
        dl.AddLine(new float2(axisX, origin.Y + 4f), new float2(axisX, origin.Y + size.Y - 4f), new ImColor8(90, 110, 140, 255), 1f);
        for (var m = 1; m * scale < size.X - margin; m++)
            dl.AddLine(new float2(axisX + m * scale, origin.Y + 4f), new float2(axisX + m * scale, origin.Y + size.Y - 4f), new ImColor8(30, 40, 55, 255), 1f);
        var pts = d.Profile.Select(Screen).ToList();
        dl.AddLine(new float2(axisX, pts[0].Y), pts[0], new ImColor8(160, 200, 255, 255), 2f);
        for (var i = 1; i < pts.Count; i++)
            dl.AddLine(pts[i - 1], pts[i], new ImColor8(160, 200, 255, 255), 2f);
        dl.AddLine(pts[^1], new float2(axisX, pts[^1].Y), new ImColor8(160, 200, 255, 255), 2f);

        var mouse = ImGui.GetIO().MousePos;
        var near = -1;
        for (var i = 0; i < pts.Count; i++)
            if ((pts[i] - mouse).Length() < 9f)
                near = i;
        for (var i = 0; i < pts.Count; i++)
            dl.AddCircleFilled(pts[i], i == _selectedPoint || i == near ? 6f : 4.5f,
                i == _selectedPoint ? new ImColor8(255, 210, 90, 255) : new ImColor8(220, 235, 255, 255));

        var changed = false;
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (near >= 0)
            {
                _selectedPoint = near;
                _draggingPoint = true;
            }
            else
            {
                // Nouveau point sur le segment le plus proche.
                var best = -1;
                var bestDist = 12f;
                for (var i = 1; i < pts.Count; i++)
                {
                    var (a, b) = (pts[i - 1], pts[i]);
                    var ab = b - a;
                    var t = Math.Clamp(float2.Dot(mouse - a, ab) / Math.Max(float2.Dot(ab, ab), 1e-6f), 0f, 1f);
                    var dist = (a + ab * t - mouse).Length();
                    if (dist < bestDist)
                        (best, bestDist) = (i, dist);
                }
                if (best > 0)
                {
                    d.Profile.Insert(best, Model(mouse));
                    _selectedPoint = best;
                    _draggingPoint = true;
                    changed = true;
                }
            }
        }
        if (hovered && near >= 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && d.Profile.Count > 2)
        {
            d.Profile.RemoveAt(near);
            _selectedPoint = -1;
            changed = true;
        }
        if (_draggingPoint && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _draggingPoint = false;
            changed = true;     // fin du glissé : le profil est remis en ordre et l'aperçu refait
        }
        if (_draggingPoint && _selectedPoint >= 0 && _selectedPoint < d.Profile.Count)
        {
            var p = Model(mouse);
            // Bas et haut gardent leur hauteur : la pièce garde sa longueur.
            if (_selectedPoint == 0)
                p.Y = -0.5;
            else if (_selectedPoint == d.Profile.Count - 1)
                p.Y = 0.5;
            d.Profile[_selectedPoint] = p;   // l'aperçu 3D suit au relâché
        }
        ImGui.TextDisabled("clic sur le trait : ajouter un point ; clic droit : le retirer"u8);
        if (changed)
        {
            var selected = _selectedPoint >= 0 && _selectedPoint < d.Profile.Count ? d.Profile[_selectedPoint] : default;
            Changed();
            // Le tri par hauteur peut déplacer le point tenu : on le retrouve.
            if (_selectedPoint >= 0)
                _selectedPoint = d.Profile.IndexOf(selected);
        }
    }

    /// <summary>
    /// Moteur : plaque (diamètre, épaisseur), nombre et disposition des chambres, poussée par
    /// chambre, tuyère sol ou vide, ergols, cycle, cardan.
    /// </summary>
    private void BuildEngine()
    {
        var d = Design;
        var changed = false;
        ImGui.SetNextItemWidth(-90f);
        if (ImGui.InputText("Nom"u8, _name.Buffer, ImGuiInputTextFlags.None))
        {
            _name.EvaluateLength();
            d.Name = System.Text.Encoding.UTF8.GetString(_name.ValueSpan).Trim();
            if (d.Name.Length == 0)
                d.Name = "Moteur";
            if (!File.Exists(PartDesign.PathOf(d.Id)))
                d.Id = PartDesign.NewId(d.Name, Taken);
        }
        ImGui.TextColored(new float4(0.43f, 0.67f, 1f, 1f), "Plaque de poussée"u8);
        changed |= Slider("Diamètre (m)", ref d.Diameter, PartDesign.MinDiameter, PartDesign.MaxDiameter, "%.2f");
        changed |= Slider("Épaisseur (m)", ref d.PlateThickness, 0.1, 1.0, "%.2f");

        ImGui.TextColored(new float4(0.43f, 0.67f, 1f, 1f), "Moteurs"u8);
        changed |= Combo("Disposition", PartDesign.Layouts, ref d.Layout);
        if (d.Layout != "centre")
        {
            var count = d.EngineCount;
            ImGui.SetNextItemWidth(-140f);
            if (ImGui.SliderInt("Nombre"u8, ref count, d.Layout == "anneau_centre" ? 3 : d.Layout == "anneau" ? 2 : 1, d.Layout == "grappe" ? 37 : 30))
            {
                d.EngineCount = count;
                changed = true;
            }
        }
        changed |= Slider("Poussée (kN)", ref d.EngineThrust, 5.0, 8000.0, "%.0f");
        var vacuum = d.VacuumNozzle ? 1 : 0;
        if (ImGui.RadioButton("Tuyère pour le sol"u8, vacuum == 0)) { d.VacuumNozzle = false; changed = true; }
        Flow.Next("Tuyère pour le vide"u8, box: true);
        if (ImGui.RadioButton("Tuyère pour le vide"u8, vacuum == 1)) { d.VacuumNozzle = true; changed = true; }
        changed |= Combo("Ergols", PartDesign.EngineFuels, ref d.EngineFuel);
        changed |= Combo("Cycle", [.. PartDesign.Cycles.Select(c => (c.Id, c.Name))], ref d.Cycle);

        ImGui.TextColored(new float4(0.43f, 0.67f, 1f, 1f), "Cardan"u8);
        changed |= ImGui.Checkbox("Moteurs orientables (gimbal)"u8, ref d.Gimbal);
        if (d.Gimbal)
        {
            changed |= Slider("Débattement (°)", ref d.GimbalDeg, 0.5, 10.0, "%.1f");
            if (d.Layout is "anneau_centre" or "grappe" && d.EngineCount > 1)
                changed |= ImGui.Checkbox("Toutes les chambres (sinon celle du centre)"u8, ref d.GimbalAll);
        }
        if (changed)
            Changed();
    }

    private static bool Combo(string label, (string Id, string Name)[] items, ref string value)
    {
        var current = value;
        var name = items.FirstOrDefault(i => i.Id == current).Name ?? value;
        var changed = false;
        ImGui.SetNextItemWidth(-140f);
        if (ImGui.BeginCombo(label, name))
        {
            foreach (var (id, text) in items)
                if (ImGui.Selectable(text, id == value))
                {
                    value = id;
                    changed = true;
                }
            ImGui.EndCombo();
        }
        return changed;
    }

    /// <summary>Contenu selon le rôle : vivres, énergie, bouclier, parachute, RCS ; ergols d'un réservoir.</summary>
    private void BuildContents()
    {
        var d = Design;
        if (d.Role == "structure")
            return;
        ImGui.TextColored(new float4(0.43f, 0.67f, 1f, 1f), "Contenu"u8);
        var changed = false;
        if (d.Crewed)
        {
            var days = d.LifeDays;
            ImGui.SetNextItemWidth(-140f);
            if (ImGui.SliderInt("Vivres (jours)"u8, ref days, 1, 90))
            {
                d.LifeDays = days;
                changed = true;
            }
            changed |= Slider("Batterie (Wh)", ref d.Battery, 200.0, 50_000.0, "%.0f");
            if (d.Role == "capsule")
            {
                changed |= ImGui.Checkbox("Bouclier thermique"u8, ref d.HeatShield);
                if (d.HeatShield)
                    changed |= Slider("Épaisseur (cm)", ref d.ShieldThickness, 1.0, 10.0, "%.1f");
            }
            changed |= ImGui.Checkbox("Parachute"u8, ref d.Parachute);
            if (d.Parachute)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"{d.ChuteArea:0} m², s'arme au clic droit en vol");
            }
            changed |= ImGui.Checkbox("Blocs RCS"u8, ref d.Rcs);
            if (d.Rcs)
                changed |= Slider("Monergol RCS (kg)", ref d.RcsPropellant, 5.0, 500.0, "%.0f");
        }
        else if (d.Role == "reservoir")
        {
            var current = PartDesign.Propellants.First(p => p.Id == d.Fuel);
            ImGui.SetNextItemWidth(-90f);
            if (ImGui.BeginCombo("Ergols"u8, current.Name))
            {
                foreach (var fuel in PartDesign.Propellants)
                    if (ImGui.Selectable(fuel.Name, fuel.Id == d.Fuel))
                    {
                        d.Fuel = fuel.Id;
                        changed = true;
                    }
                ImGui.EndCombo();
            }
        }
        if (changed)
            Changed();
    }

    private void BuildLook()
    {
        var d = Design;
        var changed = false;
        var color = new float3(d.R, d.G, d.B);
        ImGui.SetNextItemWidth(-90f);
        if (ImGui.ColorEdit3("Couleur"u8, ref color))
        {
            (d.R, d.G, d.B) = (color.X, color.Y, color.Z);
            changed = true;
        }
        changed |= ImGui.Checkbox("Métal brossé"u8, ref d.Metal);
        if (changed)
            Changed();
    }

    private void BuildSummary()
    {
        var d = Design;
        var (volume, area) = d.Measure();
        if (d.Role == PartDesign.EngineRole)
        {
            var (sl, vac) = d.Isp;
            ImGui.TextWrapped($"Poussée {d.TotalThrust:0} kN (vide), {d.TotalThrustSl:0} kN (sol)");
            ImGui.TextWrapped($"Isp {sl:0} s au sol, {vac:0} s dans le vide");
            ImGui.TextWrapped($"Masse {d.DryMass / 1000.0:0.###} t   poussée / poids {d.TotalThrustSl * 1000.0 / (d.DryMass * 9.80665):0} (sol)");
            ImGui.TextWrapped($"Tuyères Ø {d.ExitDiameter:0.##} m, hauteur totale {d.Height:0.##} m");
            ImGui.TextWrapped($"S'alimente aux réservoirs {StageStats.FuelName(d.EngineFuel)} (et à ceux du jeu)");
            ImGui.TextWrapped(d.Gimbal ? $"Cardan ±{d.GimbalDeg:0.#}° ({(d.GimbalAll || d.Layout == "anneau" ? "toutes les chambres" : "chambre centrale")}), effectif ±{d.EffectiveGimbal:0.##}°" : "Sans cardan");
            if (d.EngineProblem is { Length: > 0 } problem)
                ImGui.TextColored(new float4(1f, 0.45f, 0.35f, 1f), problem);
            CareerLine();
            ImGui.TextDisabled($"{d.Id}{(Dirty ? "   (non enregistré)" : "")}");
            return;
        }
        ImGui.TextWrapped($"Masse à vide {d.DryMass / 1000.0:0.###} t   coque {area:0.#} m²   volume {volume:0.#} m³");
        if (d.Role == "reservoir")
        {
            var fuel = PartDesign.Propellants.First(p => p.Id == d.Fuel);
            ImGui.TextWrapped($"Ergols {d.Propellant / 1000.0:0.##} t ({fuel.Name}), pleine {(d.DryMass + d.Propellant) / 1000.0:0.##} t");
            ImGui.TextDisabled(d.Fuel == "monergol"
                ? "Réserve du RCS"
                : $"Alimente les moteurs perso {fuel.Name} et ceux du jeu");
        }
        if (d.Crewed)
        {
            ImGui.TextWrapped($"{d.Seats} place(s), vivres pour {d.LifeDays} jours");
            if (d.Ablator > 0.0)
                ImGui.TextWrapped($"Bouclier : {d.Ablator:0} kg d'ablatif");
        }
        // Points d'attache : bas, haut (diamètres), et flancs (pièces radiales).
        var top = d.Profile[^1].R * d.Diameter;
        ImGui.TextWrapped($"Attaches : bas Ø {d.Profile[0].R * d.Diameter:0.##} m, haut Ø {Math.Max(top, 0.1):0.##} m, flancs");
        CareerLine();
        ImGui.TextDisabled($"{d.Id}{(Dirty ? "   (non enregistrée)" : "")}");
    }

    private List<(string Deck, string Name)>? _interiors;

    /// <summary>
    /// Intérieur de la cabine : poste à aménager (éditeur de poste), ou intérieur modélisé d'une
    /// pièce du jeu (Mercury, Gemini, Apollo, LM, orbiteur…), repris en lecture seule.
    /// </summary>
    private void BuildInterior()
    {
        _interiors ??= [.. _game.Catalog.All
            .Where(p => !p.Custom && p.Module<CockpitModule>() is { } m && CockpitInterior.HasModeledDeck(m))
            .Select(p => (CockpitInterior.ModelDeckName(p.Module<CockpitModule>()!), p.Name))
            .GroupBy(i => i.Item1).Select(g => g.First())
            .OrderBy(i => i.Name)];
        var d = Design;
        var current = d.Interior.Length == 0 ? "Poste à aménager"
            : _interiors.FirstOrDefault(i => i.Deck == d.Interior).Name is { } found ? $"Intérieur de : {found}" : d.Interior;
        ImGui.SetNextItemWidth(-90f);
        if (ImGui.BeginCombo("Intérieur"u8, current))
        {
            if (ImGui.Selectable("Poste à aménager (éditeur de poste)"u8, d.Interior.Length == 0))
            {
                d.Interior = "";
                Changed();
            }
            foreach (var (deck, name) in _interiors)
                if (ImGui.Selectable($"Intérieur de : {name}  (lecture seule)##{deck}", d.Interior == deck))
                {
                    d.Interior = deck;
                    d.HasDeck = false;
                    Changed();
                }
            ImGui.EndCombo();
        }
    }

    /// <summary>Aménager le poste : la pièce prend sa planche perso, est enregistrée, et Program ouvre son poste.</summary>
    public void FitOut()
    {
        Design.HasDeck = true;
        if (Save())
            DeckRequest = Design.Copy();
    }

    /// <summary>Carrière : prix du prototype et contrat qui le débloque.</summary>
    private void CareerLine()
    {
        if (PartCatalog.ParsePart(Design.ToJsonText()) is not { } part)
            return;
        var unlock = PartCost.UnlockedBy(part);
        var title = unlock is null ? "dès le départ" : $"après « {Apoapsis.Game.Missions.All.FirstOrDefault(c => c.Id == unlock)?.Title ?? unlock} »";
        ImGui.TextWrapped($"Carrière : {PartCost.Of(part):N0} crédits, {title}");
    }

    /// <summary>Enregistre la pièce et la met au catalogue du jeu (VAB, hangar).</summary>
    public bool Save()
    {
        Design.Clamp();
        if (Design.EngineProblem is { Length: > 0 } problem)
        {
            _status = problem;
            return false;
        }
        try
        {
            Design.Save();
            _savedText = Design.ToJsonText();
            PartModel.Forget(Design.Id);
            if (PartCatalog.ParsePart(_savedText) is { } part)
                _game.Catalog.Put(part);
            _saved = MySaved();
            _status = $"« {Design.Name} » enregistrée : au VAB et au hangar, catégorie « {PartDesign.Category} ».";
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _status = $"Enregistrement impossible : {e.Message}";
            return false;
        }
    }

    /// <summary>Ouvre le VAB (le hangar pour un cockpit d'avion) avec la pièce en main.</summary>
    private void TryInEditor()
    {
        var vab = EditorUi.Vab(_game);
        if (Hangar != vab.Hangar)
        {
            vab.Craft.Clear();
            vab.Craft.Mode = Hangar ? "hangar" : "";
        }
        vab.Frame();
        vab.Craft.Grab(Design.Id);
        _game.View = ViewMode.Vab;
    }
}
