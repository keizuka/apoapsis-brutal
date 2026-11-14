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
/// consoles de ce poste s'ouvrent (<see cref="MissionControlUi"/>). E ou Échap pour se lever ;
/// debout, Échap ou H pour revenir au vaisseau, les portes vitrées du hall pour sortir à pied
/// devant le centre de contrôle.
/// </summary>
public sealed class MissionControlRoom
{
    private readonly MissionControlScene _scene = new();
    private double _x = MissionControlScene.Entrance.X, _z = MissionControlScene.Entrance.Z, _yaw, _pitch = -0.08;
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
    private bool _posRead;
    private bool _debugSeat = Environment.GetEnvironmentVariable("APOAPSIS_PUPITRE") is { Length: > 0 };

    public void Update(Renderer renderer, Apoapsis.Game.Game game, double dt)
    {
        // APOAPSIS_SALLE_POS=x,z,cap(°) : point de vue de départ (captures).
        if (!_posRead)
        {
            _posRead = true;
            if (Environment.GetEnvironmentVariable("APOAPSIS_SALLE_POS")?.Split(',') is [var px, var pz, var py]
                && double.TryParse(px, System.Globalization.CultureInfo.InvariantCulture, out var vx)
                && double.TryParse(pz, System.Globalization.CultureInfo.InvariantCulture, out var vz)
                && double.TryParse(py, System.Globalization.CultureInfo.InvariantCulture, out var vy))
                (_x, _z, _yaw) = (vx, vz, vy * Math.PI / 180.0);
        }
        if (_debugSeat)
        {
            _debugSeat = false;
            Seat = MissionControlScene.Desks.FirstOrDefault(d => d.Role == Environment.GetEnvironmentVariable("APOAPSIS_PUPITRE"));
        }
        var window = renderer.Window;
        var io = ImGui.GetIO();
        bool Held(int key) => Glfw.PInvoke.GetKey(window, key) == Glfw.Constants.GLFW_PRESS;

        var sit = !io.WantCaptureKeyboard && Edge(window, Glfw.Constants.GLFW_KEY_E);
        if (!io.WantCaptureKeyboard && Edge(window, Glfw.Constants.GLFW_KEY_TAB))
        {
            var list = MissionControl.Trackable(game).ToList();
            var i = list.IndexOf(game.Control.Tracked(game));
            game.Control.TrackedId = list[(i + 1) % list.Count].Id;
        }
        var escape = Edge(window, Glfw.Constants.GLFW_KEY_ESCAPE);
        // H : la touche partagée avec le vol (Controls), pour qu'en sortant elle ne rouvre pas le hall.
        var leave = !io.WantCaptureKeyboard && Controls.Edge(window, Command.Eva);
        if (Seat is null && (escape || leave))
        {
            Leave(game);
            return;
        }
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
            // Les portes vitrées du hall (au bout, sur le paillasson) mènent dehors, à pied devant le
            // centre de contrôle, même venu d'une fusée (elle reste où elle est).
            if (dz < 0.0 && _z < MissionControlScene.HallEnd + 0.8 && Math.Abs(_x - MissionControlScene.Entrance.X) < 1.6)
            {
                Leave(game);
                if (!game.WalkOutOfMissionControl())
                    game.Log("Pas de centre spatial sur ce site : retour au vaisseau");
                return;
            }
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

    /// <summary>
    /// Quitte la salle (Échap ou H debout, ou les portes vitrées du hall) : retour au vol, à pied
    /// au centre spatial quand on y était ; la prochaine visite repart de l'entrée.
    /// </summary>
    public void Leave(Apoapsis.Game.Game game)
    {
        Seat = null;
        (_x, _z, _yaw, _pitch) = (MissionControlScene.Entrance.X, MissionControlScene.Entrance.Z + 1.2, 0.0, -0.08);
        game.View = ViewMode.Flight;
        game.Log("Sortie de la salle de contrôle");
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
        _walkers = game.Session?.RoomWalkers(game) ?? [];
        // APOAPSIS_DEMO_CENTRE=1 : deux collègues fantômes et un transfert planifié (captures).
        if (Demo)
        {
            if (!_demoPlanned)
            {
                _demoPlanned = true;
                var tracked = game.Control.Tracked(game);
                MissionControl.Hohmann(tracked, game.Control.PlanFor(game, tracked), 600_000.0);
                // Ergols à 5 % : alarme BOOSTER (voyants et bandeau).
                foreach (var tank in tracked.Parts.Select(p => p.Module<TankModule>()).OfType<TankModule>())
                    tank.Amount = tank.Capacity * 0.05;
                game.Control.Say(game, "AIR-SOL", "CAPCOM (démo)", "Orbiteur, Houston : vous êtes GO pour le transfert.");
            }
            _walkers = [new RoomWalker("Alice", new DVec3(1.3, MissionControlScene.FloorAt(-1.6), -1.6), Math.PI, null),
                new RoomWalker("Bob", DVec3.Zero, 0.0, "CAPCOM")];
        }
        (_tanFov, _aspect) = (tanFov, aspect);
        return _scene.Build(game, _camPos, _forward, _up, tanFov, aspect, 2f * tanFov / renderer.Height, _walkers);
    }

    private IReadOnlyList<RoomWalker> _walkers = [];
    private static readonly bool Demo = Environment.GetEnvironmentVariable("APOAPSIS_DEMO_CENTRE") == "1";
    private bool _demoPlanned;
    private float _tanFov = 0.6f, _aspect = 1f;

    /// <summary>Invite, réticule et noms des autres joueurs quand on est debout.</summary>
    public void BuildHud(Apoapsis.Game.Game game)
    {
        if (Seat is not null)
            return;
        // Véhicule suivi par les écrans de la salle (Tab : le suivant).
        ImGui.SetNextWindowPos(new float2(16f, 80f), ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(0.75f);
        if (ImGui.Begin("Véhicule suivi"u8, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse))
        {
            var tracked = game.Control.Tracked(game);
            foreach (var v in MissionControl.Trackable(game))
            {
                var owner = v.Owner is { Length: > 0 } o && o != game.Session?.PlayerName ? $" [{o}]" : v == game.Vessel ? " (le mien)" : "";
                if (ImGui.Selectable($"{v.Name}{owner}  {(MissionControl.HasSignal(game, v) ? "AOS" : "LOS")}##{v.Id}", v == tracked))
                    game.Control.TrackedId = v.Id;
            }
            ImGui.TextDisabled("Tab : véhicule suivant"u8);
        }
        ImGui.End();
        var display = ImGui.GetIO().DisplaySize;
        var dl = ImGui.GetForegroundDrawList();
        // Noms au-dessus des têtes (projection de la caméra de la salle).
        var right = _forward.Cross(_up).Normalized();
        foreach (var w in _walkers)
        {
            // Les murs cachent les noms : seulement ceux de la même pièce (salle, ou couloir et hall).
            if (MissionControlScene.HeadOf(w).Z < MissionControlScene.Back != _camPos.Z < MissionControlScene.Back)
                continue;
            var rel = MissionControlScene.HeadOf(w) - _camPos;
            var depth = rel.Dot(_forward);
            if (depth < 0.3 || rel.Length() > 25.0)
                continue;
            var sx = (float)(rel.Dot(right) / (depth * _tanFov * _aspect));
            var sy = (float)(rel.Dot(_up) / (depth * _tanFov));
            var p = new float2((sx * 0.5f + 0.5f) * display.X, (0.5f - sy * 0.5f) * display.Y);
            var label = w.Seat is { } seatRole ? $"{w.Name} ({seatRole})" : w.Name;
            dl.AddText(ImGui.GetFont(), 17f, p - new float2(label.Length * 4.2f, 0f), new ImColor8(255, 255, 255, 230), label);
        }
        var c = display * 0.5f;
        dl.AddCircle(c, 4f, new ImColor8(220, 220, 220, 200), 12, 1.5f);
        var font = ImGui.GetFont();
        if (Facing is { } desk)
        {
            var text = $"E : s'asseoir au poste {desk.Role}  ({desk.Title})";
            dl.AddText(font, 20f, c + new float2(-text.Length * 5f, 30f), new ImColor8(255, 210, 90, 255), text);
        }
        const string help = "ZQSD marcher   Maj courir   clic droit regarder   E s'asseoir   Échap/H retour au vaisseau   portes du hall : dehors";
        dl.AddText(font, 15f, new float2(16f, display.Y - 28f), new ImColor8(170, 190, 200, 255), help);
    }
}
