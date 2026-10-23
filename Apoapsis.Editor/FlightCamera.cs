using Apoapsis.Core;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;

namespace Apoapsis.Editor;

/// <summary>
/// Caméra de la vue vol : poursuite orbitale autour du vaisseau (glisser bouton
/// droit, molette) ou cockpit (position du poste de pilotage, regard le long du
/// nez). Port simplifié de <c>core/flight/flight_camera.gd</c>.
/// </summary>
public sealed class FlightCamera
{
    public bool Cockpit;
    public double Distance = 45.0;

    /// <summary>Azimut autour du vaisseau (rad, 0 = derrière).</summary>
    public float Yaw = 0.35f;

    /// <summary>Élévation (rad, positif = au-dessus).</summary>
    public float Pitch = 0.22f;

    /// <summary>Tête du pilote en vue intérieure (rad) : lacet et tangage autour du regard au repos.</summary>
    public double HeadYaw;
    public double HeadPitch;

    /// <summary>Champ de vue en cockpit (degrés) : la molette zoome de 90° à 20°.</summary>
    public double CockpitFov = 75.0;

    private double _lastX, _lastY;
    private bool _dragging;

    public void ToggleCockpit() => Cockpit = !Cockpit;

    public void Reset()
    {
        Cockpit = false;
        HeadYaw = HeadPitch = 0.0;
        CockpitFov = 75.0;
        Distance = 45.0;
        Yaw = 0.35f;
        Pitch = 0.22f;
    }

    public void Update(GlfwWindow window)
    {
        var io = ImGui.GetIO();
        var rightDown = Glfw.PInvoke.GetMouseButton(window, Glfw.Constants.GLFW_MOUSE_BUTTON_RIGHT) == Glfw.Constants.GLFW_PRESS;
        Glfw.PInvoke.GetCursorPos(window, out var x, out var y);

        if (rightDown && !_dragging && !io.WantCaptureMouse)
            _dragging = true;
        else if (!rightDown)
            _dragging = false;

        if (_dragging && !Cockpit)
        {
            Yaw -= (float)(x - _lastX) * 0.006f;
            Pitch = Math.Clamp(Pitch + (float)(y - _lastY) * 0.006f, -1.35f, 1.35f);
        }
        else if (_dragging)
        {
            // Dans le cockpit, le clic droit tourne la tête.
            HeadYaw = Math.Clamp(HeadYaw - (x - _lastX) * 0.004, -2.6, 2.6);
            HeadPitch = Math.Clamp(HeadPitch - (y - _lastY) * 0.004, -1.4, 1.4);
        }
        _lastX = x;
        _lastY = y;

        if (io.MouseWheel != 0f && !io.WantCaptureMouse)
        {
            if (Cockpit)
                CockpitFov = Math.Clamp(CockpitFov * Math.Pow(1.12, -io.MouseWheel), 20.0, 90.0);
            else
                Distance = Math.Clamp(Distance * Math.Pow(1.2, -io.MouseWheel), 8.0, 2000.0);
        }
    }

    /// <summary>
    /// Position, visée et haut de la caméra, dans le repère racine (m).
    /// <paramref name="localUp"/> (verticale locale) passe la poursuite en mode
    /// « horizon » : près du sol, le haut de l'écran reste le ciel quelle que soit
    /// l'attitude du vaisseau (comme le mode automatique de KSP).
    /// </summary>
    public void GetBasis(Vessel vessel, DVec3 vesselAbsolute, out DVec3 position, out DVec3 forward, out DVec3 up, DVec3? localUp = null)
    {
        var q = vessel.Attitude;

        if (!Cockpit && localUp is { } vertical)
        {
            // Nord local : projection du pôle (+Y) sur l'horizon ; azimut compté depuis le sud.
            var north = DVec3.UnitY - vertical * vertical.Y;
            north = north.LengthSquared() > 1e-9 ? north.Normalized() : vertical.AnyPerpendicular();
            var east = north.Cross(vertical);
            var horizontal = north * -Math.Cos(Yaw) + east * Math.Sin(Yaw);
            var elevation = Math.Max(Pitch, 0.05f);
            var offset = horizontal * Math.Cos(elevation) + vertical * Math.Sin(elevation);

            position = vesselAbsolute + offset * Distance;
            forward = (vesselAbsolute - position).Normalized();
            up = vertical - forward * vertical.Dot(forward);
            up = up.LengthSquared() > 1e-12 ? up.Normalized() : north;
            return;
        }

        if (Cockpit)
        {
            position = vesselAbsolute + q.Rotate(vessel.CockpitLocal - vessel.CenterOfMassLocal);
            forward = q.Rotate(DVec3.UnitY);   // le nez du vaisseau
            up = q.Rotate(DVec3.UnitZ);        // le haut local
            return;
        }

        var cp = Math.Cos(Pitch);
        var local = new DVec3(Math.Sin(Yaw) * cp, -Math.Cos(Yaw) * cp, Math.Sin(Pitch));
        position = vesselAbsolute + q.Rotate(local * Distance);
        forward = (vesselAbsolute - position).Normalized();
        up = q.Rotate(DVec3.UnitZ);
        // Orthogonalise le haut par rapport à la visée.
        up -= forward * up.Dot(forward);
        up = up.LengthSquared() > 1e-12 ? up.Normalized() : DVec3.UnitY;
    }
}
