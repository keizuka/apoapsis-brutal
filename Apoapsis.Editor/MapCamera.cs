using Apoapsis.Core;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;

namespace Apoapsis.Editor;

/// <summary>
/// Caméra orbitale de la vue carte — port de <c>core/flight/flight_camera.gd</c> :
/// glisser bouton droit = lacet/état (yaw -= dx·0,005, pitch borné à ±1,5),
/// molette = distance ÷ 1,15, haut = verticale locale (radiale) de la cible.
/// </summary>
public sealed class MapCamera
{
    public float Yaw = 0.6f;
    public float Pitch = 0.25f;

    /// <summary>Distance à la cible (m). Bornes élargies par rapport au vaisseau : la vue carte va du vaisseau au système solaire entier.</summary>
    public double Distance = 2e7;
    public double MinDistance = 1e3;   // 1 km
    public double MaxDistance = 1e13;  // ~67 UA : tout le système tient dans le cadre

    private double _lastX, _lastY;
    private bool _dragging;

    public void Reset()
    {
        Yaw = 0.6f;
        Pitch = 0.25f;
    }

    /// <summary>
    /// Met à jour l'orientation/distance depuis l'entrée Glfw. À appeler après
    /// <c>BeginUiFrame</c> (MouseWheel/WantCaptureMouse viennent de l'IO ImGui).
    /// </summary>
    public void Update(GlfwWindow window)
    {
        var io = ImGui.GetIO();
        var rightDown = Glfw.PInvoke.GetMouseButton(window, Glfw.Constants.GLFW_MOUSE_BUTTON_RIGHT) == Glfw.Constants.GLFW_PRESS;
        Glfw.PInvoke.GetCursorPos(window, out var x, out var y);

        // Pas de rotation caméra pendant qu'on interagit avec un widget ImGui.
        if (rightDown && !_dragging && !io.WantCaptureMouse)
            _dragging = true;
        else if (!rightDown)
            _dragging = false;

        if (_dragging)
        {
            var dx = x - _lastX;
            var dy = y - _lastY;
            Yaw -= (float)dx * 0.005f;
            Pitch = Math.Clamp(Pitch + (float)dy * 0.005f, -1.5f, 1.5f);
        }
        _lastX = x;
        _lastY = y;

        // Molette ImGui : haut = zoomer (distance ÷ 1,15), comme le jeu Godot.
        if (io.MouseWheel != 0f && !io.WantCaptureMouse)
            Distance = Math.Clamp(Distance * Math.Pow(1.15, -io.MouseWheel), MinDistance, MaxDistance);
    }

    /// <summary>
    /// Base caméra autour de <paramref name="target"/> : position, direction de
    /// visée (forward) et haut — le haut est la direction radiale (centre → cible).
    /// </summary>
    public void GetBasis(DVec3 target, out DVec3 position, out DVec3 forward, out DVec3 up)
    {
        up = target.LengthSquared() > 0.0 ? target.Normalized() : DVec3.UnitY;

        // Repère orthonormé avec ce haut (équivalent de DRot.basis_up).
        var x = DVec3.UnitY.Cross(up);
        x = x.LengthSquared() > 1e-12 ? x.Normalized() : new DVec3(1, 0, 0);
        var z = x.Cross(up);

        var cp = Math.Cos(Pitch);
        var sp = Math.Sin(Pitch);
        var dir = x * (cp * Math.Sin(Yaw)) + up * sp + z * (cp * Math.Cos(Yaw));
        position = target + dir * Distance;
        forward = -dir;
    }
}
