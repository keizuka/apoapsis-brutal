using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// HUD de la vue vol : bandeau orbital, indicateur d'attitude (boule de navigation
/// simplifiée), poussée, étage, ergols, Δv restant et TWR.
/// </summary>
public static class FlightUi
{
    private const double G0 = 9.80665;

    // Affichages purs : NoInputs laisse passer la souris (molette, glisser) vers la caméra.
    private static readonly ImGuiWindowFlags Overlay =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoInputs;

    private static double _statsAt = double.NaN;
    private static int _statsStage = -2;
    private static double _dvLeft;
    private static int _stageCount;

    private static string Dist(double meters) => Math.Abs(meters) switch
    {
        < 10e3 => $"{meters:0} m",
        < 1e6 => $"{meters / 1e3:0.0} km",
        < 1e9 => $"{meters / 1e6:0.00} Mm",
        _ => $"{meters / 1e9:0.###} Gm",
    };

    public static void Build(Apoapsis.Game.Game game, FlightCamera camera)
    {
        var v = game.Vessel;
        var display = ImGui.GetIO().DisplaySize;

        // En cockpit, la planche montre tout : un bandeau compact suffit (comme le jeu Godot).
        if (camera.Cockpit && game.Cockpit is not null)
        {
            BuildCockpitStrip(game, display);
            BuildLog(game, display);
            return;
        }

        BuildOrbitPanel(v, game);
        BuildSystemsPanel(game, v);
        BuildAttitude(v, display);
        BuildLog(game, display);
    }

    /// <summary>Bandeau de vol en vue intérieure : altitude, vitesse, gaz, g.</summary>
    private static void BuildCockpitStrip(Apoapsis.Game.Game game, float2 display)
    {
        var v = game.Vessel;
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var radar = game.RadarAltitude;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y - 12f), ImGuiCond.Always, new float2(0.5f, 1f));
        if (ImGui.Begin("##bandeau"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.Text($"ALT {Dist(v.AltitudeM)}   {(radar < 50_000.0 ? $"SOL {Dist(radar)}   " : "")}VIT {v.Velocity.Length():0} m/s (sol {surface.Length():0})   GAZ {v.Throttle * 100.0:0} %   {v.ProperAcceleration.Length() / 9.80665:0.0} g   [C] sortir  [clic droit] regarder");
        }
        ImGui.End();
    }

    // ---------------------------------------------------------------- orbital

    /// <summary>Journal de vol : les messages des 8 dernières secondes, sous la barre du haut.</summary>
    private static void BuildLog(Apoapsis.Game.Game game, float2 display)
    {
        var recent = game.FlightLog.Where(e => (DateTime.Now - e.At).TotalSeconds < 8.0).ToList();
        if (recent.Count == 0)
            return;

        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, 64f), ImGuiCond.Always, new float2(0.5f, 0f));
        if (ImGui.Begin("##journal"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            foreach (var (_, text) in recent)
                ImGui.TextColored(new float4(1f, 0.8f, 0.35f, 1f), text);
        }
        ImGui.End();
    }

    private static void BuildOrbitPanel(Vessel v, Apoapsis.Game.Game game)
    {
        // Sous la barre du haut (elle masquait la première ligne).
        ImGui.SetNextWindowPos(new float2(12f, 60f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(300f, 0f), ImGuiCond.Always);
        if (ImGui.Begin("##orbit"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.Text($"{v.RefBody.Name}   {Dist(v.AltitudeM)}");
            ImGui.Text($"Vitesse   {v.Velocity.Length():0.0} m/s");

            // Près du sol : altitude radar, vitesses par rapport au sol qui tourne.
            var radar = game.RadarAltitude;
            if (radar < 50_000.0)
            {
                var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
                var vertical = surface.Dot(v.Position.Normalized());
                ImGui.Text($"Sol       {Dist(radar)}");
                ImGui.Text($"V. sol    {surface.Length():0.0} m/s   V. vert. {vertical:+0.0;-0.0} m/s");
            }

            // Dans l'air : pression, Mach, pression dynamique, échauffement.
            if (v.Density > 0.0)
            {
                var air = v.RefBody.Atmosphere!;
                ImGui.Text($"Air       {air.PressureAt(v.AltitudeM) / 1000.0:0.###} kPa   Mach {v.Mach:0.00}");
                ImGui.Text($"Q         {v.DynamicPressure / 1000.0:0.0} kPa   Traînée {v.DragForce / 1000.0:0.0} kN");
            }
            if (v.HottestRatio > 0.5)
            {
                var hot = (float)Math.Clamp((v.HottestRatio - 0.5) * 2.0, 0.0, 1.0);
                ImGui.TextColored(new float4(1f, 1f - 0.6f * hot, 0.3f, 1f), $"Échauffement {v.HottestRatio * 100.0:0} % de la limite");
            }

            if (v.Crashed)
                ImGui.TextColored(new float4(1f, 0.35f, 0.3f, 1f), $"ÉCRASÉ à {v.ImpactSpeed:0} m/s - B : atelier");
            else if (v.Landed)
                ImGui.TextColored(new float4(0.4f, 1f, 0.5f, 1f), "POSÉ"u8);

            var apo = v.Apoapsis() - v.RefBody.Radius;
            var peri = v.Periapsis() - v.RefBody.Radius;
            ImGui.Text($"Apoapse   {Dist(apo)}");
            ImGui.Text($"Périapse  {Dist(peri)}");
            ImGui.Text($"Période   {v.Period() / 60.0:0.00} min");

            var o = v.OsculatingOrbit;
            ImGui.Text($"Excentricité {o.E:0.0000}   Inc. {o.Inclination() * 180.0 / Math.PI:0.00}°");
            ImGui.Separator();
            ImGui.Text($"UT  {SolarSystem.UtcDate(game.System.Ut):yyyy-MM-dd HH:mm:ss} UTC");
        }
        ImGui.End();
    }

    // ----------------------------------------------------------------- systems

    private static void BuildSystemsPanel(Apoapsis.Game.Game game, Vessel v)
    {
        var io = ImGui.GetIO();
        ImGui.SetNextWindowPos(new float2(12f, io.DisplaySize.Y - 218f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(340f, 206f), ImGuiCond.Always);
        if (ImGui.Begin("##systems"u8, Overlay))
        {
            var stage = v.CurrentStage;
            ImGui.Text($"ÉTAGE {Math.Max(stage + 1, 0)} / {Math.Max(v.MaxStage + 1, 0)}");
            ImGui.SameLine();
            ImGui.Text($"   Masse {v.Mass / 1000.0:0.0} t");

            ImGui.ProgressBar((float)v.Throttle, new float2(280f, 16f), $"Poussée {v.Throttle * 100.0:0} %");
            ImGui.Text($"TWR {Twr(v):0.00}   Poussée {v.AvailableThrust() / 1000.0:0} kN");
            ImGui.Text($"Ergols {v.RemainingFuel / 1000.0:0.0} t   Monergol {v.RemainingMonopropellant:0} kg");
            ImGui.Text($"Delta-v restant {RemainingDv(game, v) / 1000.0:0.00} km/s ({_stageCount} étage(s))");

            ImGui.Separator();
            ImGui.Text($"SAS {(v.SasOn ? "ON" : "off")} [{SasLabel(v.SasMode)}]   RCS {(v.RcsOn ? "ON" : "off")}");
            ImGui.Text($"Warp x{game.System.WarpRate():0}   {(game.View == Apoapsis.Game.ViewMode.Flight ? "VOL" : "CARTE")}");
        }
        ImGui.End();
    }

    private static string SasLabel(SasMode mode) => mode switch
    {
        SasMode.Prograde => "prograde",
        SasMode.Retrograde => "rétrograde",
        SasMode.RadialOut => "radial+",
        SasMode.RadialIn => "radial-",
        SasMode.NormalPlus => "normal+",
        SasMode.NormalMinus => "normal-",
        SasMode.Maneuver => "noeud",
        _ => "stabilité",
    };

    private static double Twr(Vessel v)
    {
        var t = v.AvailableThrust();
        return v.Mass > 0.0 ? t / (v.Mass * G0) : 0.0;
    }

    /// <summary>Δv des étages encore attachés (recalculé quatre fois par seconde).</summary>
    private static double RemainingDv(Apoapsis.Game.Game game, Vessel v)
    {
        var ut = game.System.Ut;
        if (v.CurrentStage == _statsStage && Math.Abs(ut - _statsAt) < 0.25)
            return _dvLeft;

        var (stages, _, _) = StageStats.Compute(v.Parts);
        var sum = 0.0;
        var count = 0;
        foreach (var s in stages)
        {
            if (s.Stage > v.CurrentStage)
                continue;
            sum += s.DvVac;
            count++;
        }

        _statsAt = ut;
        _statsStage = v.CurrentStage;
        _dvLeft = sum;
        _stageCount = count;
        return sum;
    }

    // ----------------------------------------------------------------- attitude

    private static void BuildAttitude(Vessel v, float2 display)
    {
        const float size = 236f;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f - size * 0.5f, display.Y - size - 24f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(size, size), ImGuiCond.Always);
        if (!ImGui.Begin("##navball"u8, Overlay))
        {
            ImGui.End();
            return;
        }

        var origin = ImGui.GetCursorScreenPos();
        DrawAttitude(v, origin, size);

        // Cap et assiette en clair sous la boule.
        var up = v.Position.Normalized();
        var normal = v.Position.Cross(v.Velocity);
        var east = normal.LengthSquared() > 1e-9 ? normal.Normalized().Cross(up).Normalized() : DVec3.UnitX;
        var north = up.Cross(east);
        var nose = v.Attitude.Rotate(DVec3.UnitY);
        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0)) * 180.0 / Math.PI;
        var heading = Math.Atan2(nose.Dot(east), nose.Dot(north)) * 180.0 / Math.PI;
        if (heading < 0.0)
            heading += 360.0;

        ImGui.SetCursorScreenPos(new float2(origin.X + 6f, origin.Y + size - 34f));
        ImGui.Text($"CAP {heading:000}°   ASSIETTE {pitch:+0;-0}°");

        ImGui.End();
    }

    internal static void DrawAttitude(Vessel v, float2 origin, float size)
    {
        var dl = ImGui.GetWindowDrawList();
        var c = new float2(origin.X + size * 0.5f, origin.Y + size * 0.5f - 8f);
        var r = size * 0.42f;

        dl.AddCircleFilled(c, r, new ImColor8(8, 14, 22, 232));
        dl.AddCircle(c, r, new ImColor8(120, 140, 160, 255), 0, 1.5f);

        // Repère orbital local.
        var up = v.Position.Normalized();
        var normal = v.Position.Cross(v.Velocity);
        var east = normal.LengthSquared() > 1e-9 ? normal.Normalized().Cross(up).Normalized() : DVec3.UnitX;
        var north = up.Cross(east);

        var nose = v.Attitude.Rotate(DVec3.UnitY);
        var localUp = v.Attitude.Rotate(DVec3.UnitZ);

        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0));

        // Roulis : angle entre le haut du vaisseau et le zénith, projetés sur le plan ⟂ nez.
        var pu = up - nose * up.Dot(nose);
        var pl = localUp - nose * localUp.Dot(nose);
        var roll = 0.0;
        if (pu.LengthSquared() > 1e-9 && pl.LengthSquared() > 1e-9)
        {
            pu = pu.Normalized();
            pl = pl.Normalized();
            roll = Math.Atan2(nose.Dot(pl.Cross(pu)), Math.Clamp(pl.Dot(pu), -1.0, 1.0));
        }

        var ca = Math.Cos(-roll);
        var sa = Math.Sin(-roll);
        float2 Rot(double x, double y) => new(
            (float)(c.X + x * ca - y * sa),
            (float)(c.Y + x * sa + y * ca));

        var k = r / (Math.PI * 0.5);
        var yHorizon = pitch * k;
        var chord = Math.Sqrt(Math.Max(0.0, r * r - yHorizon * yHorizon));
        dl.AddLine(Rot(-chord, yHorizon), Rot(chord, yHorizon), new ImColor8(232, 238, 245, 225), 2.0f);

        // Échelle de tangage tous les 10°.
        for (var a = -60; a <= 60; a += 10)
        {
            if (a == 0)
                continue;
            var y = (pitch - a * Math.PI / 180.0) * k;
            if (Math.Abs(y) > r - 3.0)
                continue;
            var len = (a % 20 == 0 ? 0.30 : 0.18) * r;
            dl.AddLine(Rot(-len, y), Rot(len, y), new ImColor8(190, 202, 215, 150), 1.0f);
        }

        // Marqueur prograde (dans le repère du vaisseau).
        if (v.Velocity.LengthSquared() > 1e-6)
        {
            var pro = v.Attitude.RotateInverse(v.Velocity.Normalized());
            var m = new float2(
                (float)(c.X + Math.Clamp(pro.X, -0.97, 0.97) * r),
                (float)(c.Y - Math.Clamp(pro.Z, -0.97, 0.97) * r));
            dl.AddCircle(m, 4.5f, new ImColor8(120, 245, 120, 255), 0, 1.5f);
            dl.AddCircleFilled(m, 1.6f, new ImColor8(120, 245, 120, 255));
        }

        // Symbole fixe de l'appareil (ailes + point).
        var yellow = new ImColor8(255, 210, 70, 255);
        dl.AddLine(new float2(c.X - 34f, c.Y), new float2(c.X - 10f, c.Y), yellow, 2.5f);
        dl.AddLine(new float2(c.X + 10f, c.Y), new float2(c.X + 34f, c.Y), yellow, 2.5f);
        dl.AddLine(new float2(c.X, c.Y - 5f), new float2(c.X, c.Y + 5f), yellow, 2.5f);
        dl.AddCircleFilled(c, 2.5f, yellow);

        // Repère de roulis : petit trait à 12 h, incliné par le roulis.
        dl.AddLine(Rot(0.0, -r + 2.0), Rot(0.0, -r + 12.0), new ImColor8(120, 140, 160, 220), 1.2f);
    }
}
