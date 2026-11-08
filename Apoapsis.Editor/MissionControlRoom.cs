using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Le joueur dans la salle de contrôle (vue « Centre ») : marche à pied en vue subjective
/// (ZQSD sur AZERTY — touches physiques WASD —, Maj pour courir, clic droit maintenu pour
/// regarder), monte les gradins, et s'assoit au pupitre qu'il regarde (E) ; assis, les
/// consoles de ce poste s'ouvrent (<see cref="MissionControlUi"/>). E ou Échap pour se lever.
/// </summary>
public sealed class MissionControlRoom
{
    private readonly MissionControlScene _scene = new();
    private double _x, _z = -7.0, _yaw, _pitch = -0.08;
    private double _bob;
    private bool _looking;
    private double _lastX, _lastY;
    private readonly HashSet<int> _pressed = [];
    private DVec3 _camPos, _forward = DVec3.UnitZ, _up = DVec3.UnitY;

    /// <summary>Pupitre où le joueur est assis (null : debout).</summary>
    public MissionDesk? Seat { get; private set; }

    /// <summary>Pupitre visé quand on est debout (invite « E : s'asseoir »).</summary>
    public MissionDesk? Facing { get; private set; }

    public DVec3 Position => new(_x, MissionControlScene.FloorAt(_z), _z);
    public double Yaw => _yaw;

    private bool Edge(GlfwWindow window, int key)
    {
        var down = Glfw.PInvoke.GetKey(window, key) == Glfw.Constants.GLFW_PRESS;
        var was = _pressed.Contains(key);
        if (down)
            _pressed.Add(key);
        else
            _pressed.Remove(key);
        return down && !was;
    }

    // APOAPSIS_PUPITRE=FIDO : assis à ce poste dès l'entrée (captures).
    private bool _debugSeat = Environment.GetEnvironmentVariable("APOAPSIS_PUPITRE") is { Length: > 0 };

    public void Update(Renderer renderer, Apoapsis.Game.Game game, double dt)
    {
        if (_debugSeat)
        {
            _debugSeat = false;
            Seat = MissionControlScene.Desks.FirstOrDefault(d => d.Role == Environment.GetEnvironmentVariable("APOAPSIS_PUPITRE"));
        }
        var window = renderer.Window;
        var io = ImGui.GetIO();
        bool Held(int key) => Glfw.PInvoke.GetKey(window, key) == Glfw.Constants.GLFW_PRESS;

        var sit = !io.WantCaptureKeyboard && Edge(window, Glfw.Constants.GLFW_KEY_E);
        var escape = Edge(window, Glfw.Constants.GLFW_KEY_ESCAPE);
        if (Seat is { } seat)
        {
            if (sit || escape)
                StandUp();
            else
            {
                // Assis : face aux écrans du pupitre, un peu au-dessus.
                _camPos = seat.Center + new DVec3(0.0, 1.22, -0.95);
                _forward = (seat.Center + new DVec3(0.0, 1.05, 0.1) - _camPos).Normalized();
                _up = DVec3.UnitY;
                return;
            }
        }

        // Regard : clic droit maintenu (le curseur reste libre pour l'interface).
        var right = Glfw.PInvoke.GetMouseButton(window, Glfw.Constants.GLFW_MOUSE_BUTTON_RIGHT) == Glfw.Constants.GLFW_PRESS;
        Glfw.PInvoke.GetCursorPos(window, out var mx, out var my);
        if (right && !io.WantCaptureMouse)
        {
            if (_looking)
            {
                _yaw -= (mx - _lastX) * 0.004;
                _pitch = Math.Clamp(_pitch - (my - _lastY) * 0.004, -1.3, 1.3);
            }
            _looking = true;
        }
        else
            _looking = false;
        (_lastX, _lastY) = (mx, my);

        // Marche : touches physiques W/S/A/D (Z/S/Q/D en AZERTY), glisse le long des obstacles.
        if (!io.WantCaptureKeyboard)
        {
            var speed = (Held(Glfw.Constants.GLFW_KEY_LEFT_SHIFT) ? 3.2 : 1.5) * dt;
            var fwd = (Held(Glfw.Constants.GLFW_KEY_W) ? 1.0 : 0.0) - (Held(Glfw.Constants.GLFW_KEY_S) ? 1.0 : 0.0);
            var side = (Held(Glfw.Constants.GLFW_KEY_D) ? 1.0 : 0.0) - (Held(Glfw.Constants.GLFW_KEY_A) ? 1.0 : 0.0);
            var (sy, cy) = Math.SinCos(_yaw);
            var dx = (sy * fwd - cy * side) * speed;
            var dz = (cy * fwd + sy * side) * speed;
            var floor = MissionControlScene.FloorAt(_z);
            // Une marche à la fois (45 cm), pas de saut de deux gradins.
            bool Ok(double x, double z) => !MissionControlScene.Blocked(x, z) && Math.Abs(MissionControlScene.FloorAt(z) - floor) < 0.5;
            if (Ok(_x + dx, _z))
                _x += dx;
            if (Ok(_x, _z + dz))
                _z += dz;
            if (fwd != 0.0 || side != 0.0)
                _bob += dt * (speed / dt) * 5.0;
        }

        var eye = new DVec3(_x, MissionControlScene.FloorAt(_z) + 1.65 + Math.Sin(_bob) * 0.015, _z);
        var (ps, pc) = Math.SinCos(_pitch);
        var (ys, yc) = Math.SinCos(_yaw);
        _forward = new DVec3(ys * pc, ps, yc * pc);
        _up = new DVec3(-ys * ps, pc, -yc * ps);
        _camPos = eye;

        Facing = MissionControlScene.DeskInFront(eye, _forward);
        if (sit && Facing is { } desk)
        {
            Seat = desk;
            game.Log($"Assis au poste {desk.Role} ({desk.Title})");
        }
    }

    public void StandUp()
    {
        if (Seat is not { } seat)
            return;
        // Debout derrière son siège, face aux écrans.
        (_x, _z, _yaw, _pitch) = (seat.Center.X, seat.Center.Z - 1.5, 0.0, -0.08);
        Seat = null;
    }

    public SceneView BuildScene(Renderer renderer, Apoapsis.Game.Game game)
    {
        var tanFov = (float)Math.Tan(65.0 * Math.PI / 360.0);
        var aspect = (float)renderer.Width / renderer.Height;
        var walkers = game.Session?.RoomWalkers(game) ?? [];
        return _scene.Build(game, _camPos, _forward, _up, tanFov, aspect, 2f * tanFov / renderer.Height, walkers);
    }

    /// <summary>Invite et réticule quand on est debout.</summary>
    public void BuildHud()
    {
        if (Seat is not null)
            return;
        var display = ImGui.GetIO().DisplaySize;
        var dl = ImGui.GetForegroundDrawList();
        var c = display * 0.5f;
        dl.AddCircle(c, 4f, new ImColor8(220, 220, 220, 200), 12, 1.5f);
        var font = ImGui.GetFont();
        if (Facing is { } desk)
        {
            var text = $"E : s'asseoir au poste {desk.Role}  ({desk.Title})";
            dl.AddText(font, 20f, c + new float2(-text.Length * 5f, 30f), new ImColor8(255, 210, 90, 255), text);
        }
        const string help = "ZQSD marcher   Maj courir   clic droit regarder   E s'asseoir   U quitter la salle";
        dl.AddText(font, 15f, new float2(16f, display.Y - 28f), new ImColor8(170, 190, 200, 255), help);
    }
}
