using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// VAB et hangar en 3D : catalogue de pièces à gauche, plan et bilan à droite, et
/// au centre le vaisseau dans son bâtiment. Clic sur une pièce du catalogue : elle
/// suit le curseur ; elle s'accroche au point d'attache vert le plus proche (pile)
/// ou à la surface visée (pièces radiales, en symétrie 1 à 8). Clic gauche : poser ;
/// clic sur une pièce posée : la reprendre avec tout ce qui y est accroché ;
/// Suppr ou Échap : jeter. Clic droit glissé : tourner autour ; molette : zoom ;
/// clic milieu glissé (ou Maj + clic droit) : monter et descendre. X : symétrie.
/// </summary>
public sealed class VabEditor
{
    private readonly Apoapsis.Game.Game _game;
    private readonly VabScene _scene = new();
    private readonly ImInputString _name = new(64);
    private readonly ImInputString _search = new(48);
    private string _shownName = "";
    private string? _categoryFilter;

    private double _yaw = 0.7, _pitch = 0.12, _distance = 70.0, _focusY = 30.0;
    private double _lastX, _lastY;
    private bool _dragging, _panning, _leftWasDown;
    private Placement? _ghost;
    private List<AttachNode> _nodes = [];
    private DVec3 _camPos, _forward, _up;
    private bool _cameraLocked;

    // Projection de la dernière image (gizmo, points d'attache).
    private double _tanFov = Math.Tan(60.0 * Math.PI / 360.0), _aspect = 16.0 / 9.0;
    private float2 _display = new(1280f, 720f);

    /// <summary>Outils de l'atelier, comme KSP : poser / reprendre, déplacer, tourner (touches 1, 2, 3).</summary>
    private enum Tool { Place, Move, Rotate }

    private Tool _tool;
    private EditorPart? _selected;
    private int _gizmoHover = -1, _gizmoAxis = -1;
    private double _gizmoRaw, _gizmoApplied, _gizmoLastAngle;
    private static readonly DVec3[] Axes = [DVec3.UnitX, DVec3.UnitY, DVec3.UnitZ];

    private int _statsRevision = -1;
    private (double Mass, double Height, double DvVac, double DvAsl, double Twr, List<StageInfo> Stages, int Count) _stats;
    private List<string> _fuelProblems = [];
    private string _status = "";

    /// <summary>Message affiché sous le bouton de lancement (erreur de construction…).</summary>
    public string Status { get => _status; set => _status = value; }

    /// <summary>Colonie à chantier choisie comme départ : le vaisseau y sera construit.</summary>
    public Vessel? BuildColony { get; private set; }

    public CraftEditor Craft { get; set; }

    public VabEditor(Apoapsis.Game.Game game)
    {
        _game = game;
        Craft = new CraftEditor(game.Catalog);
        if (Apoapsis.Core.Craft.Catalog().FirstOrDefault(c => c.Id == "aurore").Craft is { } aurore)
            Craft.Load(aurore);
        Frame();

        // APOAPSIS_CAMERA=distance,lacet,tangage : vue imposée (mise au point des captures).
        if (Environment.GetEnvironmentVariable("APOAPSIS_CAMERA")?.Split(',') is [var d, var y, var p]
            && double.TryParse(d, System.Globalization.CultureInfo.InvariantCulture, out var dist)
            && double.TryParse(y, System.Globalization.CultureInfo.InvariantCulture, out var yaw)
            && double.TryParse(p, System.Globalization.CultureInfo.InvariantCulture, out var pitch))
            (_distance, _yaw, _pitch, _cameraLocked) = (dist, yaw * Math.PI / 180.0, pitch * Math.PI / 180.0, true);

        // APOAPSIS_GIZMO=2|3 : outil déplacer / tourner sur la dernière pièce posée (captures).
        if (Environment.GetEnvironmentVariable("APOAPSIS_GIZMO") is "2" or "3" && Craft.Parts.Count > 0)
            (_tool, _selected) = (Environment.GetEnvironmentVariable("APOAPSIS_GIZMO") == "2" ? Tool.Move : Tool.Rotate, Craft.Parts[^1]);
    }

    public bool Hangar => Craft.Mode == "hangar";

    // ------------------------------------------------------------------ caméra

    /// <summary>Recadre la caméra sur le vaisseau entier.</summary>
    public void Frame()
    {
        if (_cameraLocked)
        {
            var (lo, hi) = VabScene.WorldSpan(Craft, Hangar);
            _focusY = Math.Clamp((lo + hi) * 0.5, 4.0, 110.0);
            return;
        }
        var (minY, maxY, radius, _) = Craft.Bounds();
        var size = Math.Max(maxY - minY, radius * 2.0);
        if (Hangar)
        {
            var (lo, hi) = VabScene.WorldSpan(Craft, Hangar);
            _focusY = Math.Max((lo + hi) * 0.5, 2.0);
            _distance = Math.Clamp(size * 1.6 + 10.0, 15.0, 55.0);
            _pitch = 0.25;
        }
        else
        {
            var (lo, hi) = VabScene.WorldSpan(Craft, Hangar);
            _focusY = Math.Clamp((lo + hi) * 0.5, 8.0, 110.0);
            _distance = Math.Clamp(size * 1.15 + 12.0, 15.0, 120.0);
            _pitch = 0.1;
        }
    }

    private void UpdateCamera()
    {
        var target = new DVec3(0.0, _focusY, 0.0);
        var (sy, cy) = Math.SinCos(_yaw);
        var (sp, cp) = Math.SinCos(_pitch);
        var pos = target + new DVec3(cp * sy, sp, cp * cy) * _distance;

        // La caméra reste dans le bâtiment.
        var (hx, hz, h) = Hangar ? (57.0, 47.0, 30.0) : (38.0, 38.0, 146.0);
        pos = new DVec3(Math.Clamp(pos.X, -hx, hx), Math.Clamp(pos.Y, 1.0, h), Math.Clamp(pos.Z, -hz, hz));
        _camPos = pos;
        _forward = (target - pos).Normalized();
        var right = _forward.Cross(DVec3.UnitY);
        right = right.LengthSquared() > 1e-9 ? right.Normalized() : DVec3.UnitX;
        _up = right.Cross(_forward);
    }

    // ------------------------------------------------------------------ entrées

    /// <summary>Bâtiment de l'image précédente : en entrant au hangar, le miroir s'active (ailes), au VAB il se coupe.</summary>
    private bool? _wasHangar;

    public void Update(Renderer renderer, double dt)
    {
        if (_wasHangar != Hangar)
        {
            if (_wasHangar is not null || Hangar)
                Craft.Mirror = Hangar;
            _wasHangar = Hangar;
        }
        var window = renderer.Window;
        var io = ImGui.GetIO();
        Glfw.PInvoke.GetCursorPos(window, out var mx, out var my);

        bool Down(int button) => Glfw.PInvoke.GetMouseButton(window, button) == Glfw.Constants.GLFW_PRESS;
        var shift = Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_LEFT_SHIFT) == Glfw.Constants.GLFW_PRESS;
        var right = Down(Glfw.Constants.GLFW_MOUSE_BUTTON_RIGHT);
        var middle = Down(Glfw.Constants.GLFW_MOUSE_BUTTON_MIDDLE);
        var left = Down(Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT);

        // Caméra : clic droit glissé (orbite), milieu ou Maj + droit (hauteur), molette (distance).
        var pan = middle || (right && shift);
        var orbit = right && !shift;
        if ((orbit || pan) && !_dragging && !_panning && !io.WantCaptureMouse)
        {
            (_dragging, _panning) = (orbit, pan);
            (_lastX, _lastY) = (mx, my);
        }
        if (!orbit)
            _dragging = false;
        if (!pan)
            _panning = false;
        if (_dragging)
        {
            _yaw -= (mx - _lastX) * 0.006;
            _pitch = Math.Clamp(_pitch + (my - _lastY) * 0.006, -0.3, 1.45);
        }
        if (_panning)
            _focusY = Math.Clamp(_focusY + (my - _lastY) * _distance * 0.002, 1.0, Hangar ? 25.0 : 140.0);
        (_lastX, _lastY) = (mx, my);
        if (io.MouseWheel != 0f && !io.WantCaptureMouse)
            _distance = Math.Clamp(_distance * Math.Pow(0.88, io.MouseWheel), 4.0, Hangar ? 70.0 : 120.0);

        UpdateCamera();

        // Clavier : symétrie, jeter la pièce tenue, annuler.
        if (!io.WantCaptureKeyboard)
        {
            var ctrl = Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_LEFT_CONTROL) == Glfw.Constants.GLFW_PRESS
                       || Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_RIGHT_CONTROL) == Glfw.Constants.GLFW_PRESS;
            if (ctrl)
            {
                // Lus seulement avec Ctrl : sur AZERTY, le Z est la touche de tangage (W physique).
                var undo = Edge(window, LetterKey('z'));
                var redo = Edge(window, LetterKey('y'));
                // Ctrl+Z annule, Ctrl+Y ou Ctrl+Maj+Z rétablit ; les touches de rotation sont laissées de côté.
                if (undo && !shift)
                    Undo();
                else if (redo || (undo && shift))
                    Redo();
                _leftWasDown = left;
                return;
            }

            if (Edge(window, Glfw.Constants.GLFW_KEY_X))
            {
                var i = Array.IndexOf(CraftEditor.SymmetryChoices, Craft.Symmetry);
                var n = CraftEditor.SymmetryChoices.Length;
                Craft.Symmetry = CraftEditor.SymmetryChoices[((i < 0 ? 0 : i) + (shift ? n - 1 : 1)) % n];
            }
            if (Edge(window, LetterKey('r')))
                Craft.Mirror = !Craft.Mirror;
            if (Edge(window, Glfw.Constants.GLFW_KEY_DELETE) || Edge(window, Glfw.Constants.GLFW_KEY_ESCAPE)
                || Edge(window, Glfw.Constants.GLFW_KEY_BACKSPACE))
                Craft.DropHeld();
            if (Edge(window, Glfw.Constants.GLFW_KEY_V))
                Frame();
            if (Edge(window, LetterKey('c')))
                Craft.Snap = !Craft.Snap;
            if (Edge(window, Glfw.Constants.GLFW_KEY_1))
                SetTool(Tool.Place);
            if (Edge(window, Glfw.Constants.GLFW_KEY_2))
                SetTool(Tool.Move);
            if (Edge(window, Glfw.Constants.GLFW_KEY_3))
                SetTool(Tool.Rotate);

            // Rotation de la pièce tenue, comme KSP : W/S tangage, A/D lacet, Q/E roulis,
            // par 15° (5° avec Maj) ; Espace la remet droite.
            if (Craft.Held is not null)
            {
                var step = (shift ? 5.0 : 15.0) * Math.PI / 180.0;
                (int Key, DVec3 Axis, double Sign)[] turns =
                [
                    (Glfw.Constants.GLFW_KEY_W, DVec3.UnitX, 1.0), (Glfw.Constants.GLFW_KEY_S, DVec3.UnitX, -1.0),
                    (Glfw.Constants.GLFW_KEY_A, DVec3.UnitZ, 1.0), (Glfw.Constants.GLFW_KEY_D, DVec3.UnitZ, -1.0),
                    (Glfw.Constants.GLFW_KEY_Q, DVec3.UnitY, 1.0), (Glfw.Constants.GLFW_KEY_E, DVec3.UnitY, -1.0),
                ];
                foreach (var (key, axis, sign) in turns)
                    if (Edge(window, key))
                        Craft.RotateHeld(axis, sign * step);
                if (Edge(window, Glfw.Constants.GLFW_KEY_SPACE))
                    Craft.HeldRotation = DQuat.Identity;
            }
        }

        // Rayon sous le curseur, dans le repère du plan.
        var display = io.DisplaySize;
        (_display, _aspect) = (display, (double)renderer.Width / renderer.Height);
        var (tanFov, aspect) = (_tanFov, _aspect);
        var nx = 2.0 * mx / display.X - 1.0;
        var ny = 2.0 * my / display.Y - 1.0;
        var camRight = _forward.Cross(_up).Normalized();
        var ray = (_forward + camRight * (nx * tanFov * aspect) - _up * (ny * tanFov)).Normalized();
        var (origin, dir) = VabScene.ToCraft(Craft, Hangar, _camPos, ray);
        (double X, double Y)? ToScreen(DVec3 craftPoint) => ScreenOf(craftPoint);

        // Outils déplacer / tourner : gizmo sur la pièce choisie (sans pièce en main).
        if (_selected is not null && !Craft.Parts.Contains(_selected))
            _selected = null; // retirée, ou remplacée par Ctrl+Z
        if (_tool != Tool.Place && Craft.Held is null)
        {
            UpdateGizmo(mx, my, left, shift, io.WantCaptureMouse, origin, dir);
            _rightWasDown = right;
            _ghost = null;
            _nodes = [];
            return;
        }

        _ghost = Craft.Held is not null && !io.WantCaptureMouse
            ? Craft.FindPlacement(origin, dir, ToScreen, (mx, my))
            : null;
        _nodes = Craft.Held is { Template.Radial: false } ? Craft.FreeNodes() : [];

        // Clic droit bref (sans glisser) sur une pièce posée : son menu de réglages.
        if (right && !_rightWasDown)
            (_rightPressX, _rightPressY, _rightPressTime) = (mx, my, Environment.TickCount64);
        if (!right && _rightWasDown && Craft.Held is null && !io.WantCaptureMouse
            && Math.Abs(mx - _rightPressX) + Math.Abs(my - _rightPressY) < 6.0 && Environment.TickCount64 - _rightPressTime < 400
            && Craft.Raycast(origin, dir, null) is { } menuHit)
        {
            var target = menuHit.Part;
            var group = Craft.Parts.Where(e => e == target || (target.Sym >= 0 && e.Sym == target.Sym && e.PartId == target.PartId)).Select(e => e.Template);
            PartMenuUi.Open(target.Template, group, flight: false);
        }
        _rightWasDown = right;

        // Clic gauche : poser la pièce tenue, ou reprendre une pièce posée.
        if (left && !_leftWasDown && !io.WantCaptureMouse)
        {
            if (Craft.Held is not null)
            {
                if (_ghost is not null && Craft.Place(_ghost))
                    _status = "";
            }
            else if (Craft.Raycast(origin, dir, null) is { } hit)
            {
                // Alt+clic : une copie en main ; clic seul : reprendre la pièce.
                var alt = Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_LEFT_ALT) == Glfw.Constants.GLFW_PRESS
                          || Glfw.PInvoke.GetKey(window, Glfw.Constants.GLFW_KEY_RIGHT_ALT) == Glfw.Constants.GLFW_PRESS;
                if (alt)
                    Craft.Duplicate(hit.Part);
                else
                    Craft.PickUp(hit.Part);
            }
        }
        _leftWasDown = left;
    }

    /// <summary>Point du plan à l'écran (pixels), null derrière la caméra.</summary>
    private (double X, double Y)? ScreenOf(DVec3 craftPoint)
    {
        var p = VabScene.ToWorld(Craft, Hangar, craftPoint) - _camPos;
        var z = p.Dot(_forward);
        if (z <= 0.1)
            return null;
        var camRight = _forward.Cross(_up).Normalized();
        return ((p.Dot(camRight) / (z * _tanFov * _aspect) * 0.5 + 0.5) * _display.X,
                (-p.Dot(_up) / (z * _tanFov) * 0.5 + 0.5) * _display.Y);
    }

    private void SetTool(Tool tool)
    {
        _tool = tool;
        _gizmoAxis = -1;
        if (tool == Tool.Place)
            _selected = null;
    }

    /// <summary>Longueur (m) qui fait environ <paramref name="pixels"/> à l'écran au point donné.</summary>
    private double MetersFor(DVec3 craftPoint, double pixels)
    {
        var depth = Math.Max((VabScene.ToWorld(Craft, Hangar, craftPoint) - _camPos).Dot(_forward), 0.5);
        return pixels * depth * 2.0 * _tanFov / _display.Y;
    }

    /// <summary>Axes du gizmo (repère du plan) : ceux du plan pour déplacer, ceux de la pièce pour tourner.</summary>
    private DVec3 GizmoAxis(int i) => _tool == Tool.Rotate ? _selected!.Rot.Rotate(Axes[i]) : Axes[i];

    /// <summary>Poignées du gizmo à l'écran : un segment par axe (déplacer) ou un anneau (tourner).</summary>
    private List<(double X, double Y)> GizmoPolyline(int i)
    {
        var points = new List<(double X, double Y)>();
        if (_selected is null)
            return points;
        var center = CraftEditor.AttachPoint(_selected);
        var size = MetersFor(center, 85.0);
        var axis = GizmoAxis(i);
        if (_tool == Tool.Move)
        {
            foreach (var t in new[] { 0.18, 1.0 })
                if (ScreenOf(center + axis * (size * t)) is { } p)
                    points.Add(p);
            return points;
        }
        var u = Math.Abs(axis.Y) < 0.9 ? axis.Cross(DVec3.UnitY).Normalized() : axis.Cross(DVec3.UnitX).Normalized();
        var v = axis.Cross(u);
        for (var k = 0; k <= 48; k++)
        {
            var a = 2.0 * Math.PI * k / 48;
            if (ScreenOf(center + (u * Math.Cos(a) + v * Math.Sin(a)) * (size * (0.75 + 0.1 * i))) is { } p)
                points.Add(p);
        }
        return points;
    }

    private int GizmoPick(double mx, double my)
    {
        var (best, bestDistance) = (-1, 9.0);
        for (var i = 0; i < 3; i++)
        {
            var line = GizmoPolyline(i);
            for (var k = 0; k + 1 < line.Count; k++)
            {
                var d = SegmentDistance(mx, my, line[k], line[k + 1]);
                if (d < bestDistance)
                    (best, bestDistance) = (i, d);
            }
        }
        return best;
    }

    private static double SegmentDistance(double x, double y, (double X, double Y) a, (double X, double Y) b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var len = dx * dx + dy * dy;
        var t = len < 1e-9 ? 0.0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / len, 0.0, 1.0);
        var (px, py) = (a.X + dx * t - x, a.Y + dy * t - y);
        return Math.Sqrt(px * px + py * py);
    }

    /// <summary>
    /// Outils déplacer et tourner : clic sur une pièce pour la choisir, puis glisser une
    /// poignée. Le geste entier ne fait qu'une étape d'historique. Aimantation (C) :
    /// pas de 0,1 m et de 15° ; Maj la coupe le temps du geste.
    /// </summary>
    private void UpdateGizmo(double mx, double my, bool left, bool shift, bool overUi, DVec3 origin, DVec3 dir)
    {
        _gizmoHover = _selected is not null && _gizmoAxis < 0 && !overUi ? GizmoPick(mx, my) : _gizmoAxis;
        if (left && !_leftWasDown && !overUi)
        {
            if (_gizmoHover >= 0)
            {
                Craft.Checkpoint();
                (_gizmoAxis, _gizmoRaw, _gizmoApplied) = (_gizmoHover, 0.0, 0.0);
                _gizmoLastAngle = ScreenOf(CraftEditor.AttachPoint(_selected!)) is { } c ? Math.Atan2(my - c.Y, mx - c.X) : 0.0;
            }
            else
                _selected = Craft.Raycast(origin, dir, null)?.Part;
        }
        if (!left)
            _gizmoAxis = -1;

        if (_gizmoAxis >= 0 && _selected is { } part && ScreenOf(CraftEditor.AttachPoint(part)) is { } center)
        {
            var axis = GizmoAxis(_gizmoAxis);
            var snap = Craft.Snap && !shift;
            if (_tool == Tool.Move)
            {
                // Glissement projeté sur l'axe vu à l'écran.
                if (ScreenOf(CraftEditor.AttachPoint(part) + axis) is { } tip)
                {
                    var (ax, ay) = (tip.X - center.X, tip.Y - center.Y);
                    var pixelsPerMeter = Math.Sqrt(ax * ax + ay * ay);
                    if (pixelsPerMeter > 1e-3)
                        _gizmoRaw += ((mx - _lastMoveX) * ax + (my - _lastMoveY) * ay) / (pixelsPerMeter * pixelsPerMeter);
                }
                var target = snap ? Math.Round(_gizmoRaw / 0.1) * 0.1 : _gizmoRaw;
                if (Math.Abs(target - _gizmoApplied) > 1e-9)
                {
                    Craft.MoveGroup(part, axis * (target - _gizmoApplied));
                    _gizmoApplied = target;
                }
            }
            else
            {
                // Angle du curseur autour du centre ; sens selon que l'axe fuit ou vient vers l'œil.
                var angle = Math.Atan2(my - center.Y, mx - center.X);
                var delta = Math.IEEERemainder(angle - _gizmoLastAngle, 2.0 * Math.PI);
                _gizmoLastAngle = angle;
                var away = Display().Rotate(axis).Dot(_forward) > 0.0;
                _gizmoRaw += away ? delta : -delta;
                var step = 15.0 * Math.PI / 180.0;
                var target = snap ? Math.Round(_gizmoRaw / step) * step : _gizmoRaw;
                if (Math.Abs(target - _gizmoApplied) > 1e-9)
                {
                    Craft.RotateGroup(part, Axes[_gizmoAxis], target - _gizmoApplied);
                    _gizmoApplied = target;
                }
            }
        }
        (_lastMoveX, _lastMoveY) = (mx, my);
        _leftWasDown = left;
    }

    private double _lastMoveX, _lastMoveY;

    private DQuat Display() => VabScene.Display(Hangar);

    /// <summary>Gizmo de la pièce choisie, dessiné par-dessus la vue 3D.</summary>
    private void DrawGizmo()
    {
        if (_tool == Tool.Place || _selected is null || Craft.Held is not null)
            return;
        var dl = ImGui.GetForegroundDrawList();
        ImColor8[] colors = [new(235, 80, 70, 230), new(110, 220, 90, 230), new(80, 140, 255, 230)];
        var hot = new ImColor8(255, 220, 80, 255);
        foreach (var member in Craft.Group(_selected))
            if (ScreenOf(member.Pos) is { } c)
                dl.AddCircle(new float2((float)c.X, (float)c.Y), 5f, new ImColor8(255, 255, 255, 200), 16, 1.5f);
        for (var i = 0; i < 3; i++)
        {
            var line = GizmoPolyline(i);
            if (line.Count < 2)
                continue;
            var points = line.Select(p => new float2((float)p.X, (float)p.Y)).ToArray();
            var color = i == _gizmoHover || i == _gizmoAxis ? hot : colors[i];
            dl.AddPolyline(points, color, ImDrawFlags.None, i == _gizmoHover ? 4f : 2.5f);
            if (_tool == Tool.Move)
                dl.AddCircleFilled(points[^1], 5f, color);
        }
    }

    public void Undo()
    {
        if (Craft.Undo())
            (_status, _statsRevision) = ("", -1);
    }

    public void Redo()
    {
        if (Craft.Redo())
            (_status, _statsRevision) = ("", -1);
    }

    /// <summary>
    /// Touche qui porte la lettre <paramref name="letter"/> dans la disposition du clavier
    /// (Ctrl+Z doit tomber sur le Z d'un AZERTY, pas sur la touche physique du W).
    /// </summary>
    private static int LetterKey(char letter)
    {
        if (KeyByLetter.TryGetValue(letter, out var key))
            return key;
        key = Glfw.Constants.GLFW_KEY_A + (letter - 'a');
        for (var k = Glfw.Constants.GLFW_KEY_A; k <= Glfw.Constants.GLFW_KEY_Z; k++)
            if (Glfw.GetKeyName((GlfwKey)k, 0) is { Length: 1 } name && char.ToLowerInvariant(name[0]) == letter)
            {
                key = k;
                break;
            }
        KeyByLetter[letter] = key;
        return key;
    }

    private static readonly Dictionary<char, int> KeyByLetter = [];

    private bool _rightWasDown;
    private double _rightPressX, _rightPressY;
    private long _rightPressTime;

    private static readonly HashSet<int> Pressed = [];

    private static bool Edge(GlfwWindow window, int key)
    {
        var down = Glfw.PInvoke.GetKey(window, key) == Glfw.Constants.GLFW_PRESS;
        var was = Pressed.Contains(key);
        if (down)
            Pressed.Add(key);
        else
            Pressed.Remove(key);
        return down && !was;
    }

    public SceneView BuildScene(Renderer renderer, double time)
    {
        var tanFov = (float)Math.Tan(60.0 * Math.PI / 360.0);
        var aspect = (float)renderer.Width / renderer.Height;
        return _scene.Build(Craft, Hangar, _camPos, _forward, _up, tanFov, aspect, 2f * tanFov / renderer.Height,
            _ghost, _nodes, time);
    }

    // --------------------------------------------------------------------- UI

    public void BuildUi(out bool launch)
    {
        launch = false;
        BuildCatalog();
        BuildPlan(ref launch);
        BuildHelp();
        DrawGizmo();
    }

    private void BuildCatalog()
    {
        var display = ImGui.GetIO().DisplaySize;
        // Panneaux étroits sur un petit écran : la vue 3D reste dégagée au centre.
        var width = Math.Clamp(display.X * 0.2f, 210f, 330f);
        ImGui.SetNextWindowPos(new float2(8f, 50f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width, display.Y * 0.62f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Pièces"u8))
        {
            ImGui.End();
            return;
        }

        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputTextWithHint("##recherche"u8, "Rechercher..."u8, _search.Buffer, ImGuiInputTextFlags.None))
            _search.EvaluateLength();
        var filter = System.Text.Encoding.UTF8.GetString(_search.ValueSpan).Trim().ToLowerInvariant();

        // Filtre : catégorie (liste déroulante).
        var categories = _game.Catalog.All.Select(p => p.Category).Distinct().OrderBy(c => c).ToList();
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.BeginCombo("##categorie"u8, _categoryFilter ?? "Toutes les catégories"))
        {
            if (ImGui.Selectable("Toutes les catégories"u8, _categoryFilter is null))
                _categoryFilter = null;
            foreach (var category in categories)
                if (ImGui.Selectable($"{category}##cat{category}", _categoryFilter == category))
                    _categoryFilter = category;
            ImGui.EndCombo();
        }
        bool Keep(Part p) =>
            (_categoryFilter is null || p.Category == _categoryFilter)
            && (filter.Length == 0 || p.Name.ToLowerInvariant().Contains(filter)
                || p.Description.ToLowerInvariant().Contains(filter)
                || p.Category.ToLowerInvariant().Contains(filter));

        var visible = _game.Catalog.All.Where(Keep).ToList();
        if (visible.Count == 0)
            Safe.TextDisabled("Aucune pièce ne correspond."u8);
        else if (_categoryFilter is not null)
        {
            // Catégorie choisie : liste à plat, sans en-tête repliable.
            foreach (var part in visible.OrderBy(p => p.Name))
                DrawPart(part);
        }
        else
        {
            foreach (var group in visible.GroupBy(p => p.Category).OrderBy(g => g.Key))
            {
                var parts = group.OrderBy(p => p.Name).ToList();
                if (filter.Length == 0 && !ImGui.CollapsingHeader($"{group.Key}  ({parts.Count})"))
                    continue;
                foreach (var part in parts)
                    DrawPart(part);
            }
        }
        ImGui.End();
    }

    /// <summary>Une ligne du catalogue : sélectionne la pièce (ou l'annonce verrouillée).</summary>
    private void DrawPart(Part part)
    {
        var held = Craft.Held?.PartId == part.Id;
        if (!_game.Unlocked(part))
            Safe.TextDisabled($"  {part.Name} (verrouillée)");
        else if (ImGui.Selectable(_game.Career ? $"{part.Name}   {PartCost.Of(part):N0} cr.##{part.Id}" : $"{part.Name}##{part.Id}", held))
            Craft.Grab(part.Id);
        if (ImGui.IsItemHovered())
            Safe.SetTooltip(Tooltip(part));
    }

    private static string Tooltip(Part p)
    {
        var lines = new List<string> { p.Name, p.Description, "", $"Prix {PartCost.Of(p):N0} crédits" };
        if (PartCost.UnlockedBy(p) is { } unlock)
            lines.Add($"Carrière : débloquée par « {Apoapsis.Game.Missions.All.FirstOrDefault(c => c.Id == unlock)?.Title} »");
        lines.Add(p.Shape is "box" or "wing"
            ? $"{p.SizeX:0.##} x {p.SizeY:0.##} x {p.SizeZ:0.##} m, {p.DryMass / 1000.0:0.###} t"
            : $"Hauteur {p.Height:0.##} m, diamètre {p.Radius * 2.0:0.##} m, {p.DryMass / 1000.0:0.###} t");
        foreach (var m in p.Modules)
        {
            switch (m)
            {
                case EngineModule e:
                    lines.Add($"Poussée {e.ThrustVac / 1000.0:0} kN (vide), Isp {e.IspVac:0} s{(e.Solid ? ", poudre" : "")}");
                    break;
                case TankModule t:
                    lines.Add($"Ergols {t.Capacity / 1000.0:0.#} t");
                    break;
                case ParachuteModule:
                    lines.Add("Parachute");
                    break;
                case WheelModule:
                    lines.Add("Train d'atterrissage");
                    break;
            }
        }
        if (p.Radial)
            lines.Add("Pièce radiale : se pose sur la surface (symétrie : X)");
        return string.Join('\n', lines);
    }

    private void BuildPlan(ref bool launch)
    {
        var display = ImGui.GetIO().DisplaySize;
        var width = Math.Clamp(display.X * 0.24f, 250f, 390f);
        ImGui.SetNextWindowPos(new float2(display.X - width - 8f, 50f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width, display.Y * 0.62f), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Plan"u8))
        {
            ImGui.End();
            return;
        }

        if (_shownName != Craft.Name)
        {
            _name.SetValue(Craft.Name);
            _shownName = Craft.Name;
        }
        if (ImGui.InputText("Nom"u8, _name.Buffer, ImGuiInputTextFlags.None))
        {
            _name.EvaluateLength();
            Craft.Name = System.Text.Encoding.UTF8.GetString(_name.ValueSpan);
            _shownName = Craft.Name;
        }

        // Bâtiment : VAB (fusées, debout) ou hangar (avions, à l'horizontale, départ en bout de piste).
        if (ImGui.RadioButton("VAB (fusée)"u8, !Hangar))
        {
            Craft.Mode = "";
            Frame();
        }
        Flow.Next("Hangar (avion)"u8, box: true);
        if (ImGui.RadioButton("Hangar (avion)"u8, Hangar))
        {
            Craft.Mode = "hangar";
            Frame();
        }

        ImGui.BeginDisabled(!Craft.CanUndo && Craft.Held is null);
        if (ImGui.Button("Annuler"u8))
            Undo();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!Craft.CanRedo);
        if (ImGui.Button("Rétablir"u8))
            Redo();
        ImGui.EndDisabled();
        Flow.Next("Nouveau"u8);
        if (ImGui.Button("Nouveau"u8))
        {
            Craft.Checkpoint();
            Craft.Clear();
            Craft.Name = "Nouveau vaisseau";
            Frame();
        }
        Flow.Next("Enregistrer"u8);
        if (ImGui.Button("Enregistrer"u8))
        {
            if (Craft.Root is null)
                _status = "Rien à enregistrer.";
            else
            {
                var craft = Craft.ToCraft();
                craft.Save();
                _status = $"Enregistré : {Path.Combine(Apoapsis.Core.Craft.UserDir, craft.Id + ".json")}";
            }
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.BeginCombo("##charger"u8, "Charger..."u8))
        {
            foreach (var (id, craft, source) in Apoapsis.Core.Craft.Catalog())
            {
                var label = $"{craft.Name}{(craft.Editor == "hangar" ? "  (avion)" : "")}{(source != "fourni" ? "  *" : "")}##{id}";
                if (ImGui.Selectable(label))
                {
                    Craft.Checkpoint();
                    Craft.Load(craft);
                    Frame();
                    _status = $"Chargé : {craft.Name}";
                }
            }
            ImGui.EndCombo();
        }

        ImGui.Separator();
        (Tool Tool, string Label)[] tools = [(Tool.Place, "1 Poser"), (Tool.Move, "2 Déplacer"), (Tool.Rotate, "3 Tourner")];
        foreach (var (tool, label) in tools)
        {
            if (tool != Tool.Place)
                Flow.Next(label, box: true);
            if (ImGui.RadioButton(label, _tool == tool))
                SetTool(tool);
        }
        if (_tool != Tool.Place)
            Safe.TextWrapped(_selected is null ? "Clique sur une pièce posée."
                : $"{_selected.Template.Name} : glisse une poignée{(Craft.Snap ? " (Maj : sans aimantation)" : "")}.");
        var snapOn = Craft.Snap;
        if (ImGui.Checkbox("Aimantation 15° (C)"u8, ref snapOn))
            Craft.Snap = snapOn;
        var mirror = Craft.Mirror;
        if (ImGui.Checkbox("Symétrie miroir gauche / droite (R)"u8, ref mirror))
            Craft.Mirror = mirror;
        if (Craft.Mirror)
            ImGui.BeginDisabled();
        Safe.TextWrapped("Symétrie (X) :"u8);
        foreach (var n in CraftEditor.SymmetryChoices)
        {
            Flow.Next($"{n}##sym{n}", box: true);
            if (ImGui.RadioButton($"{n}##sym{n}", Craft.Symmetry == n))
                Craft.Symmetry = n;
        }
        if (Craft.Mirror)
            ImGui.EndDisabled();
        if (Craft.Held is { } held)
        {
            Safe.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"En main : {held.Template.Name}");
            Safe.TextDisabled(_ghost is null
                ? (held.Template.Radial ? "Vise la surface d'une pièce." : "Approche d'un point vert.")
                : "Clic gauche : poser."u8);
            if (ImGui.Button("Jeter (Suppr)"u8))
                Craft.DropHeld();
        }

        ImGui.Separator();
        UpdateStats();
        Safe.TextWrapped($"{_stats.Count} pièces   {_stats.Mass / 1000.0:0.0} t   hauteur {_stats.Height:0.0} m");
        Safe.TextWrapped($"Delta-v {_stats.DvVac / 1000.0:0.00} km/s (vide), {_stats.DvAsl / 1000.0:0.00} km/s (mer)");
        if (_game.Career)
        {
            var cost = _game.CostOf(Craft.ToCraft());
            Safe.TextColored(cost <= _game.Missions.Funds ? new float4(1f, 0.85f, 0.4f, 1f) : new float4(1f, 0.45f, 0.35f, 1f),
                $"Prix {cost:N0} cr.   (crédits : {_game.Missions.Funds:N0})");
        }
        var twrColor = _stats.Twr >= 1.15 || Hangar ? new float4(0.6f, 1f, 0.6f, 1f) : new float4(1f, 0.45f, 0.35f, 1f);
        Safe.TextColored(twrColor, $"TWR au décollage {_stats.Twr:0.00}");
        foreach (var problem in _fuelProblems)
            Safe.TextColored(new float4(1f, 0.45f, 0.35f, 1f), problem);

        if (ImGui.CollapsingHeader("Étages"u8, ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (ImGui.SmallButton("Étagement automatique"u8))
            {
                Craft.Checkpoint();
                Craft.AutoStage();
                _statsRevision = -1;
            }
            if (Craft.ManualStaging)
            {
                ImGui.SameLine();
                Safe.TextDisabled("(à la main)"u8);
            }
            BuildStages();
        }

        ImGui.Separator();
        var current = BuildColony is { } c ? $"Colonie {Apoapsis.Game.Game.ColonyName(c)}"
            : _game.Site?.Name ?? (Hangar ? "Kourou (piste)" : "Orbite basse (200 km)");
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.BeginCombo("##site"u8, current))
        {
            if (!Hangar && ImGui.Selectable("Orbite basse (200 km)"u8, _game.Site is null && BuildColony is null))
                (_game.Site, BuildColony) = (null, null);
            foreach (var site in LaunchSite.All)
                if (ImGui.Selectable(site.Name, _game.Site == site && BuildColony is null))
                    (_game.Site, BuildColony) = (site, null);
            // Avions : aussi les aéroports réels.
            if (Hangar)
            {
                ImGui.SeparatorText("Aéroports"u8);
                foreach (var site in LaunchSite.Airports)
                    if (ImGui.Selectable(site.Name, _game.Site == site && BuildColony is null))
                        (_game.Site, BuildColony) = (site, null);
            }
            // Colonies à chantier : construction sur place, payée en matériaux et ergols.
            foreach (var colony in _game.Colonies.Where(x => x.Parts.Any(p => p.Module("shipyard") is not null)))
                if (ImGui.Selectable($"Colonie {Apoapsis.Game.Game.ColonyName(colony) ?? "?"} ({colony.RefBody.Name})##col{colony.GetHashCode()}", BuildColony == colony))
                    BuildColony = colony;
            ImGui.EndCombo();
        }
        if (BuildColony is { } at && Craft.Root is not null)
        {
            var (materials, propellant) = _game.BuildCost(Craft.ToCraft());
            Safe.TextDisabled($"Coût : {materials / 1000.0:0.0} t de matériaux ({ColonyEconomy.Available(at, Resources.Materials) / 1000.0:0.0} t en stock),");
            Safe.TextDisabled($"ergols {propellant / 1000.0:0.0} t ({ColonyEconomy.Available(at, Resources.Propellant) / 1000.0:0.0} t en stock)");
        }
        // Pas de tir encombré (ancienne fusée, base posée dessus) : prévenir, proposer l'aire de secours.
        if (BuildColony is null && !Hangar && Craft.Root is not null && _game.Site is not null)
        {
            if (--_obstacleTimer <= 0)
                (_obstacles, _obstacleTimer) = (_game.LaunchObstacles(Craft.ToCraft()), 30);
        }
        else
            _obstacles = [];
        if (_obstacles.Count > 0)
        {
            Safe.TextColored(new float4(1f, 0.6f, 0.3f, 1f), $"Pas de tir occupé : {string.Join(", ", _obstacles.Select(o => o.Name))}.");
            Safe.TextWrapped($"« Lancer » le{(_obstacles.Count > 1 ? "s" : "")} retire de la partie ; l'aire de secours, à {Apoapsis.Game.Game.AlternatePadDistance:0} m, le{(_obstacles.Count > 1 ? "s" : "")} laisse en place.");
            if (ImGui.Button("Lancer depuis l'aire de secours"u8, new float2(-1f, 30f)))
                (AlternatePad, launch) = (true, true);
        }
        var launchLabel = BuildColony is not null ? "Construire à la colonie" : Hangar ? "Rouler jusqu'à la piste"
            : _obstacles.Count > 0 ? $"Lancer (retire {_obstacles.Count} vaisseau{(_obstacles.Count > 1 ? "x" : "")})" : "Lancer";
        if (Craft.Root is not null && ImGui.Button(launchLabel, new float2(-1f, 36f)))
        {
            if (Hangar && _game.Site is null && BuildColony is null)
                _game.Site = LaunchSite.Find("kourou");
            (AlternatePad, launch) = (false, true);
            _obstacleTimer = 0;
        }

        if (_status.Length > 0)
        {
            ImGui.Separator();
            Safe.TextWrapped(_status);
        }
        ImGui.End();
    }

    /// <summary>Lancer depuis l'aire de secours du site (pas de tir occupé), choisi avec le bouton.</summary>
    public bool AlternatePad;

    /// <summary>Vaisseaux sur le pas de tir (recalculés toutes les 30 images).</summary>
    private List<Vessel> _obstacles = [];
    private int _obstacleTimer;

    // Ligne d'étage tirée à la souris : pièces de ce nom dans cet étage.
    private (int Stage, string Name)? _stageDrag;

    /// <summary>
    /// Étages, du premier allumé au dernier, avec leur Δv et leur TWR (recalculés à chaque
    /// changement). Glisser une ligne sur un autre étage l'y range ; sur « nouvel étage »,
    /// elle en crée un ; les flèches changent l'ordre d'allumage.
    /// </summary>
    private void BuildStages()
    {
        if (_stageDrag is not null && ImGui.GetDragDropPayload().IsNull())
            _stageDrag = null; // lâchée ailleurs
        var numbers = Craft.StageNumbers();
        DropZone("+ nouvel étage (allumé en premier)", numbers.Count == 0 ? 0 : numbers[0] + 1);
        for (var k = 0; k < numbers.Count; k++)
        {
            var stage = numbers[k];
            var info = _stats.Stages.FirstOrDefault(s => s.Stage == stage);
            ImGui.PushID(stage);
            if (k > 0 && ImGui.ArrowButton("##haut"u8, ImGuiDir.Up))
                Restage(() => Craft.SwapStages(stage, numbers[k - 1]));
            if (k > 0)
                ImGui.SameLine();
            if (k + 1 < numbers.Count && ImGui.ArrowButton("##bas"u8, ImGuiDir.Down))
                Restage(() => Craft.SwapStages(stage, numbers[k + 1]));
            if (k + 1 < numbers.Count)
                ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, new float4(1f, 0.8f, 0.35f, 1f));
            ImGui.Selectable($"Étage {numbers.Count - k}  -  {info.DvVac / 1000.0:0.00} km/s, TWR {info.TwrAsl:0.00}");
            ImGui.PopStyleColor();
            DropTarget(stage);

            foreach (var group in Craft.Parts.Where(p => p.Stage == stage).GroupBy(p => p.Template.Name))
            {
                ImGui.Selectable($"   {group.Key}{(group.Count() > 1 ? $" x{group.Count()}" : "")}##{group.Key}");
                if (ImGui.BeginDragDropSource(ImGuiDragDropFlags.None))
                {
                    _stageDrag = (stage, group.Key);
                    ImGui.SetDragDropPayload("ETAGE"u8, default, 0, ImGuiCond.None);
                    Safe.TextWrapped($"{group.Key}{(group.Count() > 1 ? $" x{group.Count()}" : "")}");
                    ImGui.EndDragDropSource();
                }
                DropTarget(stage);
            }
            ImGui.PopID();
        }
        DropZone("+ nouvel étage (allumé en dernier)", -1);
    }

    private void DropZone(string label, int stage)
    {
        if (_stageDrag is null)
            return;
        Safe.TextDisabled(label);
        DropTarget(stage);
    }

    /// <summary>Cible de dépôt : la ligne tirée passe dans l'étage <paramref name="stage"/>.</summary>
    private void DropTarget(int stage)
    {
        if (!ImGui.BeginDragDropTarget())
            return;
        if (!ImGui.AcceptDragDropPayload("ETAGE"u8, ImGuiDragDropFlags.None).IsNull() && _stageDrag is { } drag)
        {
            var moved = Craft.Parts.Where(p => p.Stage == drag.Stage && p.Template.Name == drag.Name).ToList();
            if (drag.Stage != stage)
                Restage(() => Craft.SetStage(moved, stage));
            _stageDrag = null;
        }
        ImGui.EndDragDropTarget();
    }

    private void Restage(Action change)
    {
        Craft.Checkpoint();
        change();
        _statsRevision = -1;
    }

    private void BuildHelp()
    {
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y - 10f), ImGuiCond.Always, new float2(0.5f, 1f));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoInputs
                                       | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;
        ImGui.SetNextWindowBgAlpha(0.55f);
        if (ImGui.Begin("##aide_vab"u8, flags))
        {
            // Fenêtre à taille automatique : repli à 90 % de l'écran (deux lignes sur un écran étroit).
            ImGui.PushTextWrapPos(display.X * 0.9f);
            ImGui.Text($"{(Hangar ? "HANGAR" : "VAB")}   1/2/3 : poser, déplacer, tourner   clic : poser / reprendre   Alt+clic : copier   Suppr : jeter   Ctrl+Z / Ctrl+Y : annuler / rétablir   X : symétrie {(Craft.Mirror ? "miroir" : Craft.Symmetry.ToString())}   R : miroir   C : aimantation {(Craft.Snap ? "oui" : "non")}   W/S A/D Q/E : tourner la pièce (Maj : 5°, Espace : droite)   clic droit : tourner   molette : zoom   milieu : hauteur   V : recadrer");
            ImGui.PopTextWrapPos();
        }
        ImGui.End();
    }

    private void UpdateStats()
    {
        if (_statsRevision == Craft.Revision)
            return;
        _statsRevision = Craft.Revision;
        if (Craft.Preview() is not { } v)
        {
            _stats = (0, 0, 0, 0, 0, [], 0);
            _fuelProblems = [];
            return;
        }
        var (stages, dv, dvAsl) = StageStats.Compute(v.Parts);
        var (minY, maxY, _, _) = Craft.Bounds();
        var first = stages.Count > 0 ? stages[0].TwrAsl : 0.0; // le premier étage allumé est en tête
        _stats = (v.Mass, maxY - minY, dv, dvAsl, first, stages, Craft.Parts.Count);
        _fuelProblems = StageStats.FuelProblems(v.Parts);
    }
}
