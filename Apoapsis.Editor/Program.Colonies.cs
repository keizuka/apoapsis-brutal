using System.Diagnostics;
using Apoapsis.Core;
using Apoapsis.Render;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Colonies dans la boucle principale : poses à la souris (gares, tuyaux, lignes, voies,
/// évitements) avec leur aperçu sous le curseur, repères à l'écran (cible de surface, noms
/// des gares), et clics simulés pour les essais de bout en bout.
/// </summary>
public static partial class Program
{
    private static bool _leftWasDownColony;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>
    /// APOAPSIS_CLICS="t:x,y;t:x,y" : clics gauches simulés à t secondes du lancement, en fraction
    /// de l'écran (0,5,0,5 = centre) ; le curseur y reste ensuite (essais des poses à la souris).
    /// </summary>
    private static readonly List<(double T, double X, double Y)> SimulatedClicks =
        [.. (Environment.GetEnvironmentVariable("APOAPSIS_CLICS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(c => c.Split(':', ','))
            .Where(c => c.Length == 3)
            .Select(c => (double.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture),
                          double.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture),
                          double.Parse(c[2], System.Globalization.CultureInfo.InvariantCulture)))];

    private static (double X, double Y)? _simCursor;
    private static int _simDone;

    /// <summary>Souris : position (pixels) et bouton gauche, réels ou simulés (APOAPSIS_CLICS).</summary>
    private static (double X, double Y, bool Left) Mouse(Renderer renderer)
    {
        if (SimulatedClicks.Count > 0)
        {
            var display = ImGui.GetIO().DisplaySize;
            var left = false;
            if (_simDone < SimulatedClicks.Count && Clock.Elapsed.TotalSeconds >= SimulatedClicks[_simDone].T)
            {
                var (_, x, y) = SimulatedClicks[_simDone++];
                _simCursor = (x * display.X, y * display.Y);
                left = true;
                Console.WriteLine($"[apoapsis] clic simulé à {x:0.00},{y:0.00}");
            }
            if (_simCursor is { } c)
                return (c.X, c.Y, left);
        }
        Glfw.PInvoke.GetCursorPos(renderer.Window, out var mx, out var my);
        return (mx, my, Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT) == Glfw.Constants.GLFW_PRESS);
    }

    /// <summary>
    /// APOAPSIS_POSE=gare[:id]|voie|evitement|tuyau|ligne|couloir : arme un mode de pose au démarrage
    /// depuis le vaisseau actif (essais de bout en bout avec APOAPSIS_CLICS).
    /// </summary>
    private static void ArmPoseFromEnvironment(Apoapsis.Game.Game game)
    {
        // APOAPSIS_VITRINE=1 : un exemplaire de chaque bâtiment au sol, en grille au nord du vaisseau (captures).
        // APOAPSIS_VITRINE=<pièce> : celle-là seule, à 22 m (gros plan).
        if (Environment.GetEnvironmentVariable("APOAPSIS_VITRINE") is { Length: > 0 } showcase)
            foreach (var line in game.Showcase(showcase == "1" ? null : showcase))
                Console.WriteLine($"[vitrine] {line}");
        if (Environment.GetEnvironmentVariable("APOAPSIS_POSE") is not { Length: > 0 } pose)
            return;
        var parts = pose.Split(':');
        switch (parts[0])
        {
            case "gare":
                StationUi.Show(game);
                StationUi.Arm(parts.Length > 1 ? parts[1] : "gare_g1");
                break;
            case "voie":
                ColonyUi.PickingTrackFrom = game.IsEva ? "" : game.Vessel.Id; // à pied : clic sur la gare de départ
                break;
            case "evitement":
                ColonyUi.PickingLoop = true;
                break;
            case "tuyau":
            case "ligne":
            case "couloir":
                ColonyUi.ArmLink(game, ColonyNetwork.FromKey(pose));
                break;
        }
    }

    private static bool _poseArmed;

    /// <summary>Poses à la souris : aperçu sous le curseur à chaque image, action au clic gauche.</summary>
    private static void ColonyMouse(Renderer renderer, Apoapsis.Game.Game game, DVec3 camPos, DVec3 forward, DVec3 up,
        double tanFov, double aspect, double ut)
    {
        if (!_poseArmed)
        {
            _poseArmed = true;
            ArmPoseFromEnvironment(game);
        }
        var (_, _, leftDown) = Mouse(renderer);
        var click = leftDown && !_leftWasDownColony && (SimulatedClicks.Count > 0 || !ImGui.GetIO().WantCaptureMouse);
        _leftWasDownColony = leftDown;
        var ray = SimulatedClicks.Count > 0 || !ImGui.GetIO().WantCaptureMouse ? CursorRay(renderer, forward, up, tanFov, aspect) : null;
        game.LinkPreview = null;
        game.RailPreview = null;

        // Gare : fantôme sous le curseur, clic pour construire.
        if (StationUi.Placing)
        {
            var ground = ray is { } r ? game.PickGround(camPos, r) : null;
            StationUi.Hover(game, ground);
            if (click && ground is { } at)
                StationUi.Place(game, at);
            return;
        }

        var picking = ColonyUi.Picking is not null || ColonyUi.PickingTrackFrom is not null || ColonyUi.PickingLoop || ColonyUi.PickingEdit;
        if (ray is not { } linkRay || !picking && !click)
            return;

        // Module sous le curseur (le plus proche le long du rayon).
        Vessel? hit = null;
        var nearest = double.PositiveInfinity;
        foreach (var o in new[] { game.Vessel }.Concat(game.Others))
        {
            if (o.IsDebris || !o.Landed)
                continue;
            var abs = o == game.Vessel ? game.VesselPosition() : game.System.AbsolutePosition(o.RefBody, ut) + o.Position;
            if (PartMenuUi.PickHit(o, abs, camPos, linkRay) is { } h && h.Distance < nearest)
                (hit, nearest) = (o, h.Distance);
        }
        if (!picking)
        {
            // Hors pose : un clic sur une structure posée ouvre sa fiche (onglet Objets de la fenêtre Surface).
            if (hit is not null && hit != game.Vessel && game.Structures().Contains(hit))
                SurfaceUi.Select(hit);
            return;
        }
        var track = game.PickTrack(camPos, linkRay);
        var ground2 = game.PickGround(camPos, linkRay);

        // Aperçu : du dernier point posé jusqu'au curseur.
        ColonyUi.Preview(game, hit, track is { } tp ? (tp.Track, tp.S) : null, ground2);

        if (!click)
            return;
        if (ColonyUi.PickingEdit)
            ColonyUi.PickEdit(game, track is { } onEdit ? (onEdit.Track, onEdit.S) : null, ground2);
        else if (ColonyUi.PickingLoop)
            ColonyUi.PickLoop(game, track is { } onLoop ? (onLoop.Track, onLoop.S) : null);
        else if (ColonyUi.PickingTrackFrom is not null)
        {
            // Voie : la gare, la voie (aiguillage) ou le sol (jalon), le plus proche le long du rayon.
            if (hit is not null && (track is null || nearest <= track.Value.Distance))
                ColonyUi.PickRail(game, hit, null, null);
            else if (track is { } t)
                ColonyUi.PickRail(game, null, (t.Track, t.S), null);
            else if (ground2 is { } g)
                ColonyUi.PickRail(game, null, null, g);
        }
        else if (hit is not null)
            ColonyUi.PickVessel(game, hit);
    }

    /// <summary>Repères : cible de surface (losange, balise, flèche au bord) et noms des gares proches.</summary>
    private static void ColonyMarks(Apoapsis.Game.Game game, DVec3 camPos, DVec3 forward, DVec3 up, double tanFov, double aspect,
        double ut, bool exterior)
    {
        FlightUi.TargetMark = null;
        if (!exterior)
            return;
        if (game.SurfaceTarget is { } aim && aim.Body == game.Vessel.RefBody.Id && game.TargetBearing() is { } bearing)
        {
            var body = game.Vessel.RefBody;
            var frame = Apoapsis.Game.BodyFrame.At(body, game.System.Ut);
            var dir = Apoapsis.Game.ResourceSurvey.Direction(aim.Lat, aim.Lon);
            var field = game.GroundFor(body)?.Field;
            var surface = field is null ? body.Radius : field.Radius + field.Height(dir);
            var bodyAbs = game.System.AbsolutePosition(body, game.System.Ut);
            DVec3 Point(double above) => bodyAbs + frame.ToInertial(dir * (surface + above)) - camPos;
            var ground = ScreenPoint(Point(0.0), forward, up, tanFov, aspect);
            var beacon = ScreenPoint(Point(300.0), forward, up, tanFov, aspect);
            if (ground is null && beacon is null && ScreenPoint(-Point(0.0), forward, up, tanFov, aspect) is { } behind)
            {
                // Derrière la caméra : loin hors de l'écran, à l'opposé (la flèche au bord la montre).
                var display = ImGui.GetIO().DisplaySize;
                var away = display * 0.5f - behind;
                var length = MathF.Max(MathF.Sqrt(away.X * away.X + away.Y * away.Y), 1e-3f);
                ground = display * 0.5f + away / length * (display.X + display.Y);
            }
            FlightUi.TargetMark = (ground, beacon, aim.Label, bearing.Distance);
        }

        if (game.CenterOnFoot() is not null)
            return;
        // Noms des gares à moins de 3 km, au-dessus d'elles.
        foreach (var st in new[] { game.Vessel }.Concat(game.Others))
        {
            if (st.RefBody != game.Vessel.RefBody || Apoapsis.Game.Game.StationPart(st) is null)
                continue;
            var abs = st == game.Vessel ? game.VesselPosition() : game.System.AbsolutePosition(st.RefBody, ut) + st.Position;
            var distance = (abs - camPos).Length();
            if (distance > 3000.0)
                continue;
            if (ScreenPoint(abs + st.Position.Normalized() * 8.0 - camPos, forward, up, tanFov, aspect) is { } screen)
                FlightUi.CenterMarks.Add((screen, st.Name, distance));
        }
    }
}
