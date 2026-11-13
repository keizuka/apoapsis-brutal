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

    /// <summary>Réticule de visée (vue cockpit) : direction du nez à l'écran, posée chaque frame.</summary>
    public static float2? Boresight;

    /// <summary>Pièces chaudes à l'écran : position, température / limite, ablateur restant (−1 : pas de bouclier).</summary>
    public static readonly List<(float2 Screen, double Ratio, double Ablator)> HeatGauges = [];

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

    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(seconds, 0.0));
        return t.TotalDays >= 1.0 ? $"{(int)t.TotalDays} j {t:hh\\:mm}" : t.TotalHours >= 1.0 ? $"{t:h\\:mm\\:ss}" : $"{t:m\\:ss}";
    }

    /// <summary>Après un crash : revenir au lancement, à l'atelier, ou à la sauvegarde rapide.</summary>
    private static void CrashPanel(Apoapsis.Game.Game game)
    {
        if (!game.Vessel.Crashed || game.Session is not null || game.IsEva)
            return;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, display.Y * 0.32f), ImGuiCond.Always, new float2(0.5f, 0.5f));
        if (ImGui.Begin("##crash"u8, ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextColored(new float4(1f, 0.4f, 0.3f, 1f), $"{game.Vessel.Name} s'est écrasé ({game.Vessel.ImpactSpeed:0} m/s)");
            if (game.LaunchState is not null)
            {
                if (ImGui.Button("Revenir au lancement"u8))
                    game.RevertToLaunch();
                ImGui.SameLine();
                if (ImGui.Button("Revenir à l'atelier"u8) && game.RevertToEditor())
                    EditorUi.ReloadVab(game);
            }
            if (File.Exists(Apoapsis.Game.Game.QuickSavePath))
            {
                if (game.LaunchState is not null)
                    ImGui.SameLine();
                if (ImGui.Button("Sauvegarde rapide (F9)"u8))
                    game.Load(Apoapsis.Game.Game.QuickSavePath);
            }
        }
        ImGui.End();
    }

    public static void Build(Apoapsis.Game.Game game, FlightCamera camera)
    {
        var v = game.Vessel;
        var display = ImGui.GetIO().DisplaySize;
        DrawHeatGauges();
        CrashPanel(game);
        BuildDeckInfo(game, display);

        // En cockpit, la planche montre tout : un bandeau compact suffit (comme le jeu Godot).
        if (camera.Cockpit && game.Cockpit is not null)
        {
            BuildCockpitStrip(game, display);
            BuildLog(game, display);
            DrawBoresight(display);
            return;
        }

        BuildOrbitPanel(v, game);
        BuildSystemsPanel(game, v);
        BuildAttitude(v, game.LiveTarget, display);
        BuildLog(game, display);
    }

    /// <summary>
    /// Jauges des pièces chaudes, comme KSP : barre de température (vert → rouge à la
    /// limite de destruction) et, pour un bouclier, ablateur restant en bleu.
    /// </summary>
    private static void DrawHeatGauges()
    {
        var dl = ImGui.GetForegroundDrawList();
        foreach (var (p, ratio, ablator) in HeatGauges)
        {
            var origin = p + new float2(14f, -10f);
            var size = new float2(46f, 6f);
            var r = (float)Math.Clamp(ratio, 0.0, 1.0);
            dl.AddRectFilled(origin, origin + size, new ImColor8(20, 20, 20, 170));
            var color = r < 0.6f ? new ImColor8(90, 220, 90, 230) : r < 0.85f ? new ImColor8(255, 170, 40, 230) : new ImColor8(255, 60, 40, 255);
            dl.AddRectFilled(origin, origin + new float2(size.X * r, size.Y), color);
            dl.AddRect(origin, origin + size, new ImColor8(230, 230, 230, 160));
            if (ablator >= 0.0)
            {
                var o2 = origin + new float2(0f, size.Y + 2f);
                dl.AddRectFilled(o2, o2 + size, new ImColor8(20, 20, 20, 170));
                dl.AddRectFilled(o2, o2 + new float2(size.X * (float)Math.Clamp(ablator, 0.0, 1.0), size.Y), new ImColor8(80, 160, 255, 230));
                dl.AddRect(o2, o2 + size, new ImColor8(230, 230, 230, 160));
            }
        }
    }

    /// <summary>Réticule de visée : cercle et croix là où pointe le nez (amarrage, alignement).</summary>
    private static void DrawBoresight(float2 display)
    {
        if (Boresight is not { } p || p.X < 0f || p.Y < 0f || p.X > display.X || p.Y > display.Y)
            return;
        var dl = ImGui.GetForegroundDrawList();
        var col = new ImColor8(120, 255, 150, 200);
        dl.AddCircle(p, 14f, col, 32, 1.5f);
        dl.AddLine(p + new float2(-26f, 0f), p + new float2(-8f, 0f), col, 1.5f);
        dl.AddLine(p + new float2(8f, 0f), p + new float2(26f, 0f), col, 1.5f);
        dl.AddLine(p + new float2(0f, -26f), p + new float2(0f, -8f), col, 1.5f);
        dl.AddLine(p + new float2(0f, 8f), p + new float2(0f, 26f), col, 1.5f);
        dl.AddCircleFilled(p, 1.6f, col);
    }

    /// <summary>F10 : pièce, planche et fichier réellement chargés (diagnostic).</summary>
    public static bool ShowDeckInfo;

    private static void BuildDeckInfo(Apoapsis.Game.Game game, float2 display)
    {
        if (!ShowDeckInfo || game.Cockpit is not { } cockpit)
            return;
        ImGui.SetNextWindowPos(new float2(display.X - 12f, 40f), ImGuiCond.Always, new float2(1f, 0f));
        if (!ImGui.Begin("##planche"u8, Overlay | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }
        ImGui.Text("pièce : " + cockpit.Part.Id);
        ImGui.Text("planche : " + cockpit.Config.Deck);
        var file = cockpit.DeckFile;
        var exists = file is { Length: > 0 } && File.Exists(file);
        ImGui.Text((exists ? "fichier : " : "!! copie embarquée : ") + (file ?? "aucun fichier"));
        ImGui.End();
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

            // Électricité : charge des batteries, bilan (production − consommation).
            if (Electric.Capacity(v) > 0.0)
            {
                var charge = Electric.Stored(v) / Electric.Capacity(v);
                var net = v.Parts.Select(p => p.Module<SolarModule>()).OfType<SolarModule>().Sum(s => s.Output) - Electric.Demand(v);
                ImGui.TextColored(charge < 0.1 ? new float4(1f, 0.35f, 0.3f, 1f) : new float4(0.75f, 0.85f, 1f, 1f),
                    $"Énergie   {charge * 100.0:0} %  ({net:+0;-0} W)");
            }

            // Support de vie : jours de réserves de l'équipage (O2, eau, vivres, cartouches de CO2).
            if (v.IsCrewed && !game.IsEva)
            {
                var days = LifeSupport.DaysLeft(v);
                var lack = v.NoOxygenTime + v.NoWaterTime + v.NoFoodTime > 0.0;
                ImGui.TextColored(lack || days < 1.0 ? new float4(1f, 0.35f, 0.3f, 1f) : days < 3.0 ? new float4(1f, 0.75f, 0.3f, 1f) : new float4(0.75f, 0.9f, 0.8f, 1f),
                    double.IsInfinity(days) ? "Vie       -"
                        : $"Vie       {LifeSupport.Crew(v)} pers., {days:0.0} j{(LifeSupport.Recycling(v) ? " (recyclage)" : "")}{(lack ? "  RÉSERVES ÉPUISÉES" : "")}");
            }

            // Réseau : force du signal et premier relais ; sonde coupée du sol = commandes bloquées.
            var link = game.Network.ConnectionOf(v);
            if (game.IsPassenger)
                ImGui.TextColored(new float4(0.5f, 0.85f, 1f, 1f), $"Passager    {v.Owner ?? "?"} pilote (Tab : changer de vaisseau)");
            else if (game.IsEva && v.Parts[0].Module<SuitModule>() is { } suit)
                ImGui.TextColored(suit.Oxygen < 1800.0 ? new float4(1f, 0.4f, 0.3f, 1f) : new float4(0.6f, 0.9f, 1f, 1f),
                    $"Scaphandre  O2 {TimeSpan.FromSeconds(suit.Oxygen):h\\hmm}   échantillons {v.Samples.Count}   (P drapeau, K échantillon, H bord)");
            // À pied : touches de marche, nommées selon la disposition du clavier (ZQSD en AZERTY).
            if (game.OnFoot)
            {
                static string K(Command c) => Controls.Name(Controls.KeyOf(c));
                var color = new float4(0.6f, 0.9f, 1f, 1f);
                ImGui.TextColored(color, $"Marche      {K(Command.PitchUp)}/{K(Command.PitchDown)} avancer   {K(Command.YawLeft)}/{K(Command.YawRight)} tourner");
                ImGui.TextColored(color, $"            {K(Command.RollLeft)}/{K(Command.RollRight)} de côté   {K(Command.Stage)} sauter");
            }
            // Centre spatial : un hall à portée s'ouvre avec H.
            if (game.IsEva && game.BoardableShip() is null && game.NearbyEntry() is { } entry)
                ImGui.TextColored(new float4(0.55f, 1f, 0.6f, 1f), $"H : entrer — {Program.SceneLabel(entry.Scene)}");
            else if (v.RadioBlackout)
                ImGui.TextColored(new float4(1f, 0.55f, 0.25f, 1f), "Signal    coupé : plasma de rentrée"u8);
            else if (link.Connected)
            {
                var s = (float)link.Strength;
                ImGui.TextColored(new float4(1f - s * 0.6f, 0.45f + 0.55f * s, 0.4f, 1f),
                    $"Signal    {link.Strength * 100.0:0} %  via {string.Join(" > ", link.Path)}");
            }
            else if (v.IsCrewed)
                ImGui.TextColored(new float4(0.9f, 0.75f, 0.3f, 1f), "Signal    aucun (équipage à bord)"u8);
            else
                ImGui.TextColored(new float4(1f, 0.3f, 0.25f, 1f), "PAS DE SIGNAL : sonde hors de contrôle"u8);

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

            // Impact prévu (roue libre, air et relief compris).
            if (!v.Landed && !v.Crashed && game.Prediction.Current?.Impact is { } impact)
            {
                var dtImpact = impact.Ut - game.System.Ut;
                ImGui.TextColored(impact.Speed > 12.0 ? new float4(1f, 0.45f, 0.35f, 1f) : new float4(1f, 0.85f, 0.4f, 1f),
                    $"Impact    {Duration(dtImpact)}   {impact.Speed:0} m/s");
                ImGui.Text($"          {Math.Abs(impact.Latitude):0.00}°{(impact.Latitude >= 0 ? "N" : "S")} {Math.Abs(impact.Longitude):0.00}°{(impact.Longitude >= 0 ? "E" : "O")}");
            }

            if (v.Crashed)
                ImGui.TextColored(new float4(1f, 0.35f, 0.3f, 1f), $"ÉCRASÉ à {v.ImpactSpeed:0} m/s - Maj+B : atelier");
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
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("TWR : poussée rapportée au poids local. Au-dessus de 1, le vaisseau décolle."u8);
            ImGui.Text($"Ergols {v.RemainingFuel / 1000.0:0.0} t   Monergol {v.RemainingMonopropellant:0} kg");
            ImGui.Text($"Delta-v restant {RemainingDv(game, v) / 1000.0:0.00} km/s ({_stageCount} étage(s))");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Somme des Delta-v de tous les étages restants (équation de Tsiolkovski)."u8);

            ImGui.Separator();
            ImGui.Text($"SAS {(v.SasOn ? "ON" : "off")} [{SasLabel(v.SasMode)}]   RCS {(v.RcsOn ? "ON" : "off")}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("SAS : stabilisation de l'attitude (T, modes 1-9). RCS : petites poussées latérales, utiles pour s'orienter sans moteur principal (X)."u8);
            if (v.Wheels.Any())
            {
                ImGui.Text($"Train {(v.GearDown ? "sorti" : "rentré")} (G)   ");
                ImGui.SameLine();
                if (v.Brakes)
                    ImGui.TextColored(new float4(1f, 0.55f, 0.2f, 1f), "FREINS"u8);
                else
                    ImGui.TextDisabled("freins : B"u8);
            }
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

    private static void BuildAttitude(Vessel v, Vessel? target, float2 display)
    {
        const float size = 300f;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f - size * 0.5f - 40f, display.Y - size - 14f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(size + 80f, size), ImGuiCond.Always);
        if (!ImGui.Begin("##navball"u8, Overlay))
        {
            ImGui.End();
            return;
        }

        var origin = ImGui.GetCursorScreenPos() + new float2(40f, 0f);
        DrawAttitude(v, target, origin, size);

        // Cap, assiette, roulis et mode de vitesse en clair sous la boule.
        var (heading, pitch, roll) = Navball.Angles(v);
        var (_, surface) = Navball.DisplayVelocity(v);
        var rollText = Math.Abs(pitch) < 85.0 ? $"{roll:+000;-000}" : "---";
        ImGui.SetCursorScreenPos(new float2(origin.X - 20f, origin.Y + size - 30f));
        ImGui.Text($"CAP {heading:000.0}  ASS {pitch:+00.0;-00.0}  RLS {rollText}  {(surface ? "SURF" : "ORB")}");

        ImGui.End();
    }

    internal static void DrawAttitude(Vessel v, Vessel? target, float2 origin, float size)
    {
        var dl = ImGui.GetWindowDrawList();
        // Boule un peu en retrait du bord : la rose des vents l'entoure.
        var c = new float2(origin.X + size * 0.5f, origin.Y + size * 0.5f - 14f);
        Navball.Draw(dl, v, target, c, size * 0.355f);
    }
}
