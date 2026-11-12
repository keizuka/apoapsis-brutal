using Apoapsis.Core;
using Brutal.GlfwApi;

namespace Apoapsis.Editor;

/// <summary>
/// Manette et joystick (GLFW). Manette reconnue (disposition Xbox) : stick gauche
/// tangage / lacet, gâchettes LB/RB roulis, gâchettes RT/LT gaz, stick droit
/// translation RCS ; A étage, B SAS, X RCS, Y train, croix haut/bas accéléré,
/// croix gauche/droite SAS prograde / rétrograde, Back carte. Joystick de vol (sans
/// correspondance de manette) : X roulis, Y tangage, torsion lacet, manette des gaz
/// (si elle bouge). Le premier appareil branché est utilisé ; les valeurs s'ajoutent
/// à celles du clavier. Un axe ne compte qu'après avoir été vu au repos (stick centré,
/// gâchette relâchée) : certaines manettes annoncent toutes leurs valeurs à fond (−1) tant
/// qu'on n'y a pas touché, ce qui faisait tourner le vaisseau tout seul.
/// </summary>
public static class Gamepad
{
    private const float DeadZone = 0.12f;

    /// <summary>Tangage inversé (stick vers soi = piquer).</summary>
    public static bool InvertPitch;

    /// <summary>Nom de l'appareil utilisé, null s'il n'y en a pas.</summary>
    public static string? Name { get; private set; }

    public static bool IsGamepad { get; private set; }

    private static readonly bool[] Previous = new bool[15];
    private static float _lastThrottleAxis = float.NaN;

    /// <summary>Lit l'appareil branché ; null sans manette ni joystick.</summary>
    public static Input? Read()
    {
        for (var id = 0; id < 16; id++)
        {
            if (!Glfw.JoystickPresent(id))
            {
                Sticks.Remove(id); // débranché : on rejugera l'appareil suivant à cette place
                Armed.RemoveWhere(a => a.Id == id);
                continue;
            }
            if (Glfw.JoystickIsGamepad(id) && Glfw.GetGamepadState(id, out var state))
            {
                (Name, IsGamepad) = (Glfw.GetGamepadName(id) ?? "manette", true);
                return FromGamepad(id, state);
            }
            if (Glfw.GetJoystickAxes(id) is { Length: >= 2 } axes && LooksLikeStick(id, axes))
            {
                (Name, IsGamepad) = (Glfw.GetJoystickName(id) ?? "joystick", false);
                return FromJoystick(id, axes);
            }
        }
        (Name, IsGamepad) = (null, false);
        return null;
    }

    private static readonly Dictionary<int, bool> Sticks = [];

    /// <summary>
    /// Joystick sans correspondance de manette : on écarte pavés tactiles, souris et
    /// capteurs (que Linux annonce aussi comme joysticks), et tout appareil dont le
    /// manche n'est pas centré au premier regard.
    /// </summary>
    private static bool LooksLikeStick(int id, ReadOnlySpan<float> axes)
    {
        if (Sticks.TryGetValue(id, out var ok))
            return ok;
        var name = (Glfw.GetJoystickName(id) ?? "").ToLowerInvariant();
        string[] notSticks = ["touchpad", "trackpad", "mouse", "souris", "keyboard", "clavier", "accelerometer", "motion", "sensor", "pen", "stylus", "wacom"];
        ok = !notSticks.Any(name.Contains) && Math.Abs(axes[0]) < DeadZone && Math.Abs(axes[1]) < DeadZone;
        Sticks[id] = ok;
        return ok;
    }

    private static double Axis(float v) =>
        Math.Abs(v) < DeadZone ? 0.0 : (v - Math.Sign(v) * DeadZone) / (1.0 - DeadZone);

    /// <summary>Axes (appareil, numéro) déjà vus au repos : les seuls qu'on lit.</summary>
    private static readonly HashSet<(int Id, int Axis)> Armed = [];

    /// <summary>Axe de stick : 0 tant qu'il n'a pas été vu centré une première fois.</summary>
    private static double Stick(int id, int axis, float v)
    {
        if (!Armed.Contains((id, axis)))
        {
            if (Math.Abs(v) >= DeadZone)
                return 0.0;
            Armed.Add((id, axis));
        }
        return Axis(v);
    }

    /// <summary>Gâchette (−1 relâchée, +1 enfoncée), 0..1 : −1 tant qu'elle n'a pas été vue relâchée.</summary>
    private static double Trigger(int id, int axis, float v)
    {
        if (!Armed.Contains((id, axis)))
        {
            if (v > -0.9f)
                return 0.0;
            Armed.Add((id, axis));
        }
        return (v + 1.0) / 2.0;
    }

    private static Input FromGamepad(int id, GlfwGamepadState state)
    {
        // Disposition C de GLFWgamepadstate : 15 octets de boutons, puis 6 flottants (alignés sur 16).
        var raw = System.Runtime.InteropServices.MemoryMarshal.AsBytes(System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref state, 1));
        if (raw.Length < 40)
            return default;
        var buttons = raw[..15].ToArray();
        var axes = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(raw.Slice(16, 24)).ToArray();

        bool Button(GlfwGamepadButton b) => buttons[(int)b] == (byte)GlfwButtonAction.Press;
        bool Pressed(GlfwGamepadButton b)
        {
            var down = Button(b);
            var was = Previous[(int)b];
            Previous[(int)b] = down;
            return down && !was;
        }
        double S(GlfwGamepadAxis a) => Stick(id, (int)a, axes[(int)a]);
        double T(GlfwGamepadAxis a) => Trigger(id, (int)a, axes[(int)a]);

        var pitch = -S(GlfwGamepadAxis.LeftY) * (InvertPitch ? -1.0 : 1.0);
        var roll = (Button(GlfwGamepadButton.RightBumper) ? 1.0 : 0.0) - (Button(GlfwGamepadButton.LeftBumper) ? 1.0 : 0.0);
        var yaw = -S(GlfwGamepadAxis.LeftX);
        var throttleRate = T(GlfwGamepadAxis.RightTrigger) - T(GlfwGamepadAxis.LeftTrigger);
        return new Input(
            new DVec3(pitch, roll, yaw),
            new DVec3(S(GlfwGamepadAxis.RightX), -S(GlfwGamepadAxis.RightY), 0.0),
            Math.Abs(throttleRate) < 0.05 ? 0.0 : throttleRate,
            null,
            Pressed(GlfwGamepadButton.A), Pressed(GlfwGamepadButton.B), Pressed(GlfwGamepadButton.X), Pressed(GlfwGamepadButton.Y),
            Pressed(GlfwGamepadButton.DpadUp), Pressed(GlfwGamepadButton.DpadDown),
            Pressed(GlfwGamepadButton.DpadLeft), Pressed(GlfwGamepadButton.DpadRight),
            Pressed(GlfwGamepadButton.Back));
    }

    private static Input FromJoystick(int id, ReadOnlySpan<float> axes)
    {
        var roll = Stick(id, 0, axes[0]);
        var pitch = -Stick(id, 1, axes[1]) * (InvertPitch ? -1.0 : 1.0);
        var yaw = axes.Length >= 4 ? -Stick(id, 3, axes[3]) : axes.Length == 3 ? -Stick(id, 2, axes[2]) : 0.0;
        double? throttle = null;
        if (axes.Length >= 4)
        {
            // Manette des gaz : en avant (-1) = pleine poussée ; prise en compte quand elle bouge.
            var t = axes[2];
            if (float.IsNaN(_lastThrottleAxis) || Math.Abs(t - _lastThrottleAxis) > 0.01f)
            {
                if (!float.IsNaN(_lastThrottleAxis))
                    throttle = Math.Clamp((1.0 - t) / 2.0, 0.0, 1.0);
                _lastThrottleAxis = t;
            }
        }
        return new Input(new DVec3(pitch, roll, yaw), DVec3.Zero, 0.0, throttle,
            false, false, false, false, false, false, false, false, false);
    }

    /// <summary>État lu : rotation (x tangage, y roulis, z lacet), translation, variation de gaz par seconde, gaz absolus, boutons (fronts).</summary>
    public readonly record struct Input(
        DVec3 Rotation, DVec3 Translation, double ThrottleRate, double? Throttle,
        bool Stage, bool Sas, bool Rcs, bool Gear, bool WarpUp, bool WarpDown, bool Prograde, bool Retrograde, bool Map);
}
