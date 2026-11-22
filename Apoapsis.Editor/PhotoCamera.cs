using Apoapsis.Core;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;

namespace Apoapsis.Editor;

/// <summary>
/// Caméra libre (drone) pour les photos : elle part de la caméra courante, puis se déplace aux touches de
/// marche (avant, arrière, de côté ; Q/E descendre et monter, Maj plus vite), le clic droit tourne le regard, la
/// molette règle la vitesse. Elle suit le vaisseau (son écart est gardé dans le repère de l'astre, qui tourne) ;
/// le vaisseau ne reçoit plus de commandes tant qu'elle est active.
/// </summary>
public static class PhotoCamera
{
    /// <summary>Caméra libre en service (réglages F1).</summary>
    public static bool Active { get; private set; }

    /// <summary>Vitesse de déplacement (m/s), à la molette.</summary>
    public static double Speed { get; private set; } = 10.0;

    private static bool _ready;
    private static DVec3 _offset; // m, repère de l'astre, depuis le vaisseau
    private static double _yaw, _pitch; // rad : cap (0 = nord, vers l'est) et site
    private static double _lastX, _lastY;
    private static bool _dragging;

    public static void Set(bool on) => (Active, _ready) = (on, false);

    /// <summary>
    /// Remplace la caméra de la frame par la caméra libre (repère inertiel, relatif au centre du système) ; à la
    /// première frame, elle reprend la position et le regard de <paramref name="camPos"/> / <paramref name="forward"/>.
    /// </summary>
    public static void Apply(GlfwWindow window, Apoapsis.Game.Game game, double dt, ref DVec3 camPos, ref DVec3 forward, ref DVec3 up)
    {
        var v = game.Vessel;
        var frame = Apoapsis.Game.BodyFrame.At(v.RefBody, game.System.Ut);
        var vesselAt = game.VesselPosition();
        var upBody = frame.ToBody(v.Position).Normalized();
        var north = DVec3.UnitY - upBody * DVec3.UnitY.Dot(upBody);
        north = north.LengthSquared() > 1e-9 ? north.Normalized() : upBody.AnyPerpendicular().Normalized();
        var east = north.Cross(upBody);
        if (!_ready)
        {
            _offset = frame.ToBody(camPos - vesselAt);
            var f = frame.ToBody(forward);
            _yaw = Math.Atan2(f.Dot(east), f.Dot(north));
            _pitch = Math.Asin(Math.Clamp(f.Dot(upBody), -1.0, 1.0));
            _ready = true;
        }

        // Regard au clic droit, vitesse à la molette.
        var io = ImGui.GetIO();
        Glfw.PInvoke.GetCursorPos(window, out var x, out var y);
        var right = Glfw.PInvoke.GetMouseButton(window, Glfw.Constants.GLFW_MOUSE_BUTTON_RIGHT) == Glfw.Constants.GLFW_PRESS;
        _dragging = right && (_dragging || !io.WantCaptureMouse);
        if (_dragging)
        {
            _yaw += (x - _lastX) * 0.004;
            _pitch = Math.Clamp(_pitch - (y - _lastY) * 0.004, -1.5, 1.5);
        }
        (_lastX, _lastY) = (x, y);
        if (io.MouseWheel != 0f && !io.WantCaptureMouse)
            Speed = Math.Clamp(Speed * Math.Pow(1.4, io.MouseWheel), 1.0, 2000.0);

        var look = (north * Math.Cos(_yaw) + east * Math.Sin(_yaw)) * Math.Cos(_pitch) + upBody * Math.Sin(_pitch);
        var side = look.Cross(upBody).Normalized();
        if (!io.WantCaptureKeyboard)
        {
            double Key(Command c) => Controls.Held(window, c) ? 1.0 : 0.0;
            var move = look * (Key(Command.PitchUp) - Key(Command.PitchDown))
                       + side * (Key(Command.YawRight) - Key(Command.YawLeft))
                       + upBody * (Key(Command.RollRight) - Key(Command.RollLeft));
            var fast = Controls.KeyDown(window, Glfw.Constants.GLFW_KEY_LEFT_SHIFT) ? 6.0 : 1.0;
            _offset += move * (Speed * fast * dt);
        }
        // Jamais sous le sol.
        var pos = game.KeepAboveGround(vesselAt + frame.ToInertial(_offset));
        _offset = frame.ToBody(pos - vesselAt);

        camPos = pos;
        forward = frame.ToInertial(look).Normalized();
        var u = frame.ToInertial(upBody);
        up = (u - forward * u.Dot(forward)).Normalized();
    }
}
