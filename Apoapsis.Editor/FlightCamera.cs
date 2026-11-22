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

    /// <summary>Caméra d'un astronaute à pied : zoom et distances de poursuite courts.</summary>
    public bool OnFoot;

    /// <summary>Azimut autour du vaisseau (rad, 0 = derrière).</summary>
    public float Yaw = 0.35f;

    /// <summary>Élévation (rad, positif = au-dessus).</summary>
    public float Pitch = 0.22f;

    /// <summary>Tête du pilote en vue intérieure (rad) : lacet et tangage autour du regard au repos.</summary>
    public double HeadYaw;
    public double HeadPitch;

    /// <summary>Champ de vue en cockpit (degrés) : la molette zoome de 90° à 20°.</summary>
    public double CockpitFov = HudSettings.CockpitFov;

    private double _lastX, _lastY;
    private bool _dragging;
    private static int _footLog;

    public void ToggleCockpit() => Cockpit = !Cockpit;

    public void Reset()
    {
        Cockpit = false;
        HeadYaw = HeadPitch = 0.0;
        CockpitFov = HudSettings.CockpitFov;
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
                Distance = Math.Clamp(Distance * Math.Pow(1.2, -io.MouseWheel),
                    OnFoot ? 2.0 : 8.0, OnFoot ? 30.0 : 2000.0);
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

        // À pied : première personne (casque) ou poursuite calée derrière l'astronaute.
        if (vessel.Parts is [{ Id: "astronaute" }])
        {
            GetOnFootBasis(vessel, vesselAbsolute, q, out position, out forward, out up);
            return;
        }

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

    /// <summary>
    /// Caméra d'un astronaute à pied : à la première personne, l'œil dans le casque et la
    /// tête qui tourne au clic droit ; sinon une poursuite placée derrière les épaules,
    /// orientée par le même clic (lacet autour de la verticale, tangage).
    /// </summary>
    private void GetOnFootBasis(Vessel vessel, DVec3 vesselAbsolute, DQuat q, out DVec3 position, out DVec3 forward, out DVec3 up)
    {
        // La verticale est la direction radiale du corps : vesselAbsolute est exprimé dans
        // le repère du système solaire, sa normalisation ne donne pas le haut local.
        var vertical = vessel.Position.LengthSquared() > 1e-9 ? vessel.Position.Normalized() : q.Rotate(DVec3.UnitY);
        var face = q.Rotate(DVec3.UnitZ);
        if (Environment.GetEnvironmentVariable("APOAPSIS_CAMERA_DEBUG") == "1" && _footLog++ < 3)
            Console.WriteLine($"[pied] vertical ({vertical.X:0.00},{vertical.Y:0.00},{vertical.Z:0.00}) " +
                              $"face ({face.X:0.00},{face.Y:0.00},{face.Z:0.00}) cockpit={Cockpit} d={Distance:0.0} " +
                              $"pitch={Pitch:0.00} yaw={Yaw:0.00}");
        face -= vertical * face.Dot(vertical);
        face = face.LengthSquared() > 1e-9 ? face.Normalized() : vertical.AnyPerpendicular().Normalized();

        if (Cockpit)
        {
            // Œil à 1,72 m au-dessus des pieds (l'origine de la pièce est au centre du corps),
            // qui monte et descend avec les pas.
            position = vesselAbsolute + q.Rotate(new DVec3(0.0, 0.78, 0.12)) + vertical * Apoapsis.Game.SuitAnimation.HeadBob(vessel);
            var yawed = DQuat.FromAxisAngle(vertical, HeadYaw).Rotate(face);
            var right = yawed.Cross(vertical);
            right = right.LengthSquared() > 1e-9 ? right.Normalized() : q.Rotate(DVec3.UnitX);
            forward = DQuat.FromAxisAngle(right, -HeadPitch).Rotate(yawed);
            forward = forward.LengthSquared() > 1e-9 ? forward.Normalized() : face;
            up = vertical - forward * forward.Dot(vertical);
            up = up.LengthSquared() > 1e-12 ? up.Normalized() : vertical;
            return;
        }

        // Poursuite : derrière les épaules, un peu au-dessus.
        var around = DQuat.FromAxisAngle(vertical, Yaw).Rotate(-face);
        var elevation = Math.Clamp(Pitch, -0.4f, 1.2f);
        var offset = around * Math.Cos(elevation) + vertical * Math.Sin(elevation);
        var pivot = vesselAbsolute + vertical * 0.9;
        position = pivot + offset * Distance;
        forward = (pivot - position).Normalized();
        up = vertical - forward * forward.Dot(vertical);
        up = up.LengthSquared() > 1e-12 ? up.Normalized() : vertical;
    }
}
