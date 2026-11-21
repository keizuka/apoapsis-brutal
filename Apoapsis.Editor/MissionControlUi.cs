using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Consoles des pupitres de la salle du centre de mission (<see cref="Apoapsis.Game.Game.CentreSeat"/>), selon
/// le poste où le joueur s'est assis.
///   VÉHICULES : tout ce que le centre peut suivre, avec l'état de la liaison (AOS/LOS) ;
///   TÉLÉMÉTRIE : trajectoire, attitude, propulsion, énergie, équipage, thermique, liaison
///     (dernières valeurs gardées en perte de signal) ;
///   TRAJECTOIRE : orbite actuelle et orbites après chaque nœud prévu ;
///   MANŒUVRES : nœuds à l'apoapse, au périapse, à T+n, circularisation, transfert de
///     Hohmann vers une altitude, réglage du Δv et de l'heure d'allumage ;
///   CAPCOM : consigne écrite et transmission (PAD au pilote, programme de bord d'une sonde,
///     ou message réseau vers le vaisseau d'un autre joueur).
/// La logique est dans <see cref="MissionControl"/> (Apoapsis.Game).
/// </summary>
public static class MissionControlUi
{
    // Couleurs : ImColor8 pour la liste de dessin, float4 pour le texte (même teinte).
    private static readonly Dictionary<ImColor8, float4> Text4 = [];
    private static readonly ImInputString Note = new(200);
    private static bool _execute;
    private static bool _loadAgc;
    private static string _program = "";
    private static float _targetKm = 400f;
    private static string _lastResult = "";
    private static string _trackedForExecute = "";

    private static readonly ImColor8 Green = C(110, 240, 140);
    private static readonly ImColor8 Dim = C(70, 140, 95);
    private static readonly ImColor8 Amber = C(255, 190, 60);
    private static readonly ImColor8 Red = C(255, 80, 70);
    private static readonly ImColor8 Cyan = C(100, 220, 255);
    private static readonly ImColor8 Magenta = C(255, 110, 230);


    private static ImColor8 C(byte r, byte g, byte b)
    {
        var c = new ImColor8(r, g, b, 255);
        Text4[c] = new float4(r / 255f, g / 255f, b / 255f, 1f);
        return c;
    }

    /// <summary>Texte coloré ; « % » doublé (ImGui le lit comme un format printf).</summary>
    private static void Tc(ImColor8 c, string text) => ImGui.TextColored(F4(c), KneeboardUi.Latin(text));

    private static float4 F4(ImColor8 c) => Text4.TryGetValue(c, out var f) ? f : new float4(1f, 1f, 1f, 1f);

    private const ImGuiWindowFlags Console = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse;

    /// <summary>Consoles du poste <paramref name="desk"/> ; vrai si le joueur se lève.</summary>
    public static bool Build(Apoapsis.Game.Game game, MissionDesk desk)
    {
        var display = ImGui.GetIO().DisplaySize;
        var mc = game.Control;
        var v = mc.Tracked(game);
        var plan = mc.PlanFor(game, v);
        var (data, live) = mc.Read(game, v);
        // Sonde sans équipage : exécution automatique proposée par défaut.
        if (_trackedForExecute != v.Id)
            (_trackedForExecute, _execute) = (v.Id, !v.IsCrewed);

        // Ce que chaque poste affiche : le directeur et CAPCOM tout, la dynamique de vol
        // planifie, les autres surveillent.
        _role = desk.Role;
        var all = desk.Role is "FLIGHT" or "AFLIGHT" or "MOD" or "CAPCOM";
        var planner = all || desk.Role is "FIDO" or "RETRO" or "GUIDO" or "GNC" or "FAO";
        var standUp = false;

        // Fond du pupitre et en-tête : poste, horloges.
        ImGui.SetNextWindowPos(new float2(0f, 0f));
        ImGui.SetNextWindowSize(display);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, new ImColor8(6, 10, 14, 240));
        if (ImGui.Begin("##salle"u8, Console | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBringToFrontOnFocus))
        {
            var dl = ImGui.GetWindowDrawList();
            dl.AddText(ImGui.GetFont(), 18f, new float2(16f, 54f), Amber, $"POSTE {desk.Role} - {desk.Title}");
            var met = game.MissionStart < 0.0 ? "T-" : "T+" + Hms(game.System.Ut - game.MissionStart);
            var wide = display.X > 1100f;
            dl.AddText(ImGui.GetFont(), wide ? 18f : 14f, new float2(wide ? display.X - 560f : 16f, wide ? 54f : 74f), Green,
                $"UT {DateTime.UnixEpoch.AddSeconds(946_728_000 + game.System.Ut):yyyy-MM-dd HH:mm:ss}   MET {met}");
            ImGui.SetCursorScreenPos(new float2(display.X - 130f, 50f));
            standUp = ImGui.Button("Se lever (E)"u8);
        }
        ImGui.End();
        ImGui.PopStyleColor();

        var top = display.X > 1100f ? 84f : 96f;
        var h = display.Y - top - 10f;
        if (display.X < 1300f)
        {
            // Écran étroit : deux colonnes (véhicules et télémétrie | trajectoire, manoeuvres, CAPCOM).
            var w = (display.X - 30f) * 0.5f;
            var x2 = 20f + w;
            Alarms(game, desk, new float2(10f, top), new float2(w, h * 0.13f));
            Vehicles(game, new float2(10f, top + h * 0.13f + 6f), new float2(w, h * 0.15f));
            TelemetryPanel(game, v, data, live, new float2(10f, top + h * 0.28f + 12f), new float2(w, h * 0.44f - 12f));
            Loops(game, desk, new float2(10f, top + h * 0.72f + 6f), new float2(w, h * 0.28f - 6f));
            var trajH = planner ? h * 0.34f : h;
            Trajectory(game, v, plan, new float2(x2, top), new float2(w, trajH));
            if (planner)
            {
                var manH = all ? h * 0.36f : h * 0.66f - 10f;
                Maneuvers(game, v, plan, new float2(x2, top + trajH + 10f), new float2(w, manH));
                if (all)
                    Capcom(game, v, plan, live, desk.Role is "CAPCOM" or "FLIGHT",
                        new float2(x2, top + trajH + manH + 20f), new float2(w, h - trajH - manH - 20f));
            }
            return standUp;
        }
        // Colonnes proportionnelles : véhicules, télémétrie et trajectoire, manoeuvres et CAPCOM.
        var left = Math.Clamp(display.X * 0.17f, 170f, 300f);
        var right = planner ? Math.Clamp(display.X * 0.30f, 290f, 460f) : 0f;
        var mid = display.X - left - right - (planner ? 40f : 30f);

        Alarms(game, desk, new float2(10f, top), new float2(left, h * 0.2f));
        Vehicles(game, new float2(10f, top + h * 0.2f + 6f), new float2(left, h * 0.3f - 6f));
        Loops(game, desk, new float2(10f, top + h * 0.5f + 6f), new float2(left, h * 0.5f - 6f));
        TelemetryPanel(game, v, data, live, new float2(20f + left, top), new float2(mid, h * 0.52f));
        Trajectory(game, v, plan, new float2(20f + left, top + h * 0.52f + 10f), new float2(mid, h * 0.48f - 10f));
        if (planner)
        {
            Maneuvers(game, v, plan, new float2(30f + left + mid, top), new float2(right, all ? h * 0.58f : h));
            if (all)
                Capcom(game, v, plan, live, desk.Role is "CAPCOM" or "FLIGHT",
                    new float2(30f + left + mid, top + h * 0.58f + 10f), new float2(right, h * 0.42f - 10f));
        }
        return standUp;
    }

    private static bool Panel(string title, float2 pos, float2 size)
    {
        ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        return ImGui.Begin(title, Console);
    }

    private static string Hms(double s)
    {
        if (double.IsNaN(s) || double.IsInfinity(s))
            return "--";
        var t = TimeSpan.FromSeconds(Math.Abs(s));
        return (s < 0 ? "-" : "") + (t.TotalDays >= 1.0 ? $"{(int)t.TotalDays}j " : "") + $"{t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    private static string Km(double m) => double.IsInfinity(m) ? "inf" : $"{m / 1000.0:0.0} km";

    // ------------------------------------------------------------------ ALARMES

    /// <summary>Alarmes du poste (toutes pour FLIGHT) : rouge avertissement, ambre précaution, à acquitter.</summary>
    private static void Alarms(Apoapsis.Game.Game game, MissionDesk desk, float2 pos, float2 size)
    {
        var mc = game.Control;
        var all = desk.Role is "FLIGHT" or "AFLIGHT" or "MOD";
        var mine = mc.Alarms.Where(a => all || a.Role == desk.Role).ToList();
        var blink = DateTime.Now.Millisecond < 500;
        var unacked = mine.Any(a => !mc.IsAcknowledged(a));
        if (unacked && blink)
            ImGui.PushStyleColor(ImGuiCol.TitleBg, new ImColor8(120, 20, 20, 255));
        var open = Panel(unacked ? "ALARMES  (à acquitter)###alarmes" : "ALARMES###alarmes", pos, size);
        if (unacked && blink)
            ImGui.PopStyleColor();
        if (open)
        {
            if (mine.Count == 0)
                Tc(Dim, "Rien à signaler.");
            foreach (var a in mine)
            {
                var acked = mc.IsAcknowledged(a);
                Tc(a.Warning ? Red : Amber, $"{(acked ? " " : "!")} {a.Role,-7} {a.VesselName} : {a.Text}");
                if (!acked)
                {
                    Flow.Next($"Acquitter##{a.Key}");
                    if (ImGui.SmallButton($"Acquitter##{a.Key}"))
                        mc.AcknowledgeAlarm(a);
                }
            }
        }
        ImGui.End();
    }

    // ------------------------------------------------------------------ BOUCLES RADIO

    private static readonly ImInputString LoopField = new(160);
    private static string _channel = "FLIGHT";

    /// <summary>Boucles radio : FLIGHT entre contrôleurs ; AIR-SOL avec l'équipage (seuls CAPCOM et FLIGHT y parlent).</summary>
    private static void Loops(Apoapsis.Game.Game game, MissionDesk desk, float2 pos, float2 size)
    {
        if (Panel("BOUCLES RADIO", pos, size))
        {
            foreach (var ch in new[] { "FLIGHT", "AIR-SOL" })
            {
                if (ImGui.RadioButton(ch, _channel == ch))
                    _channel = ch;
                ImGui.SameLine();
            }
            ImGui.NewLine();
            var mayTalk = _channel == "FLIGHT" || desk.Role is "CAPCOM" or "FLIGHT";
            ImGui.SetNextItemWidth(-1f);
            if (!mayTalk)
                ImGui.BeginDisabled();
            if (ImGui.InputTextWithHint("##boucle"u8, mayTalk ? "Parler (Entrée)"u8 : "Air-sol : seul CAPCOM parle à l'équipage"u8,
                    LoopField.Buffer, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                LoopField.EvaluateLength();
                var from = $"{desk.Role} ({game.Session?.PlayerName ?? "moi"})";
                game.Control.Say(game, _channel, from, System.Text.Encoding.UTF8.GetString(LoopField.ValueSpan));
                LoopField.SetValue("");
                ImGui.SetKeyboardFocusHere(-1);
            }
            if (!mayTalk)
                ImGui.EndDisabled();
            var lines = game.Control.Loops.Where(l => l.Channel == _channel).TakeLast(14).Reverse();
            foreach (var l in lines)
                Tc(l.Channel == "AIR-SOL" ? Cyan : Green, $"{l.From} : {l.Text}");
        }
        ImGui.End();
    }

    /// <summary>Côté équipage : boucle air-sol (messages de CAPCOM, réponse au centre).</summary>
    public static void AirGround(Apoapsis.Game.Game game)
    {
        var lines = game.Control.Loops.Where(l => l.Channel == "AIR-SOL").ToList();
        // En solo, la fenêtre n'apparaît qu'une fois le centre entendu ; en multijoueur, toujours.
        if (lines.Count == 0 && game.Session is null)
            return;
        ImGui.SetNextWindowPos(new float2(ImGui.GetIO().DisplaySize.X - 380f, 560f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(360f, 200f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("AIR-SOL"u8))
        {
            ImGui.SetNextItemWidth(-1f);
            if (ImGui.InputTextWithHint("##airsol"u8, "Répondre au centre (Entrée)"u8, AirField.Buffer, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                AirField.EvaluateLength();
                game.Control.Say(game, "AIR-SOL", $"{game.Vessel.Name} ({game.Session?.PlayerName ?? "équipage"})",
                    System.Text.Encoding.UTF8.GetString(AirField.ValueSpan));
                AirField.SetValue("");
            }
            foreach (var l in lines.TakeLast(8).AsEnumerable().Reverse())
                Tc(Cyan, $"{l.From} : {l.Text}");
        }
        ImGui.End();
    }

    private static readonly ImInputString AirField = new(160);

    // ------------------------------------------------------------------ VÉHICULES

    private static void Vehicles(Apoapsis.Game.Game game, float2 pos, float2 size)
    {
        if (Panel("VÉHICULES", pos, size))
        {
            foreach (var v in MissionControl.Trackable(game))
            {
                var signal = MissionControl.HasSignal(game, v);
                var who = v.Owner is { Length: > 0 } owner && owner != game.Session?.PlayerName ? $" [{owner}]" : v == game.Vessel ? " (piloté)" : "";
                var selected = game.Control.Tracked(game) == v;
                if (ImGui.Selectable($"{v.Name}{who}##{v.Id}", selected))
                    game.Control.TrackedId = v.Id;
                ImGui.SameLine(size.X - 70f);
                Tc(signal ? Green : Red, signal ? "AOS" : "LOS");
                Tc(Dim, $"   {v.RefBody.Name}  {(v.IsCrewed ? $"{v.Parts.Sum(p => p.Crew)} pers." : "sans équipage")}");
            }
            ImGui.Separator();
            ImGui.TextWrapped("AOS : le sol entend le véhicule (CommNet). LOS : télémétrie figée, pas de liaison montante."u8);
        }
        ImGui.End();
    }

    // ------------------------------------------------------------------ TÉLÉMÉTRIE

    private static void TelemetryPanel(Apoapsis.Game.Game game, Vessel v, Telemetry? t, bool live, float2 pos, float2 size)
    {
        if (Panel($"TÉLÉMÉTRIE  {v.Name}###telemetrie", pos, size))
        {
            if (t is null)
            {
                Tc(Red, "Aucune télémétrie reçue (hors de portée des stations)");
                ImGui.End();
                return;
            }
            if (live && t.LinkStrength <= 0.0)
                Tc(Amber, "Données du bord (équipage, pas de liaison radio)");
            else if (live)
                Tc(Green, $"AOS  signal {t.LinkStrength * 100:0} %  {t.LinkPath}");
            else
                Tc(Red, $"LOS  dernières données il y a {Hms(game.System.Ut - t.Ut)}");

            if (ImGui.BeginTable("##tm"u8, 4, ImGuiTableFlags.SizingStretchSame))
            {
                void Row(string a, string b, string c, string d)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); Tc(Dim, a);
                    ImGui.TableNextColumn(); Tc(live ? Green : Dim, b);
                    ImGui.TableNextColumn(); Tc(Dim, c);
                    ImGui.TableNextColumn(); Tc(live ? Green : Dim, d);
                }
                Row("FIDO - trajectoire", "", "GUIDO - attitude", "");
                Row("Corps", t.Body, "Tangage", $"{t.Pitch:+0.0;-0.0}°");
                Row("Altitude", Km(t.AltitudeM), "Cap", $"{t.Heading:000.0}°");
                Row("Vitesse orb.", $"{t.Speed:0.0} m/s", "Vitesses ang.", $"{t.Rates.X:+0.0;-0.0} {t.Rates.Y:+0.0;-0.0} {t.Rates.Z:+0.0;-0.0} °/s");
                Row("Vitesse sol", $"{t.SurfaceSpeed:0.0} m/s", "SAS", t.Sas ? t.SasMode.ToString() : "off");
                Row("V. verticale", $"{t.VerticalSpeed:+0.0;-0.0} m/s", "RCS", t.Rcs ? "on" : "off");
                Row("Apoapse", Km(t.Apoapsis), "BOOSTER - propulsion", "");
                Row("Périapse", Km(t.Periapsis), "Gaz / poussée", $"{t.Throttle * 100:0} %  {t.Thrust / 1000:0} kN");
                Row("Inclinaison", $"{t.Inclination:0.00}°", "Masse", $"{t.Mass / 1000:0.00} t");
                Row("Excentricité", $"{t.Eccentricity:0.0000}", "Ergols", $"{t.Fuel / 1000:0.00} / {t.FuelCapacity / 1000:0.00} t");
                Row("Période", Hms(t.Period), "Monergol", $"{t.Monoprop:0} kg");
                Row("T-Ap / T-Pe", $"{Hms(t.TimeToAp)} / {Hms(t.TimeToPe)}", "EECOM - systèmes", "");
                Row("Mach / Q", $"{t.Mach:0.00} / {t.DynamicPressure / 1000:0.0} kPa", "Batteries", $"{t.Charge * 100:0} %");
                Row("État", t.Landed ? "posé" : "en vol", "Équipage", t.Crew > 0 ? $"{t.Crew}" : "aucun");
                Row("", "", "Thermique", $"{t.MaxTempRatio * 100:0} % de la limite");
                ImGui.EndTable();
            }
            // Répétiteur DSKY (véhicules Apollo) : GUIDO et FLIGHT décident GO / NO GO sur une alarme.
            if (game.Control.Dsky.TryGetValue(v.Id, out var dsky))
            {
                ImGui.Separator();
                Tc(dsky.ProgAlarm ? Red : Dim, "GUIDO - DSKY (répétiteur)" + (dsky.ProgAlarm ? "   PROG ALARM" : "") + (dsky.Restart ? "   RESTART" : ""));
                foreach (var line in dsky.Text.Split('\n'))
                    Tc(live ? Green : Dim, "   " + line);
                if (dsky.ProgAlarm && _role is "GUIDO" or "FLIGHT")
                {
                    if (ImGui.Button("GO"u8))
                        Decide(game, v, true);
                    Flow.Next("NO GO"u8);
                    if (ImGui.Button("NO GO"u8))
                        Decide(game, v, false);
                }
            }
        }
        ImGui.End();
    }

    private static string _role = "";

    /// <summary>Décision sur une alarme de programme : annoncée à l'équipage (air-sol), alarme acquittée.</summary>
    private static void Decide(Apoapsis.Game.Game game, Vessel v, bool go)
    {
        game.Control.Say(game, "AIR-SOL", $"{_role} ({game.Session?.PlayerName ?? "sol"})",
            go ? $"{v.Name}, Houston : on est GO sur cette alarme." : $"{v.Name}, Houston : NO GO, interrompez.");
        foreach (var a in game.Control.Alarms.Where(a => a.VesselId == v.Id && a.Code == "PROG"))
            game.Control.AcknowledgeAlarm(a);
    }

    // ------------------------------------------------------------------ TRAJECTOIRE

    private static void Trajectory(Apoapsis.Game.Game game, Vessel v, ManeuverPlanner plan, float2 pos, float2 size)
    {
        if (Panel("TRAJECTOIRE", pos, size))
        {
            if (ImGui.BeginTabBar("##fido"u8))
            {
                var orbitTab = ImGui.BeginTabItem("Orbite"u8);
                if (orbitTab)
                    ImGui.EndTabItem();
                if (ImGui.BeginTabItem("Historique"u8))
                {
                    History(game, v);
                    ImGui.EndTabItem();
                    ImGui.EndTabBar();
                    ImGui.End();
                    return;
                }
                ImGui.EndTabBar();
            }
            var dl = ImGui.GetWindowDrawList();
            var origin = ImGui.GetCursorScreenPos();
            var avail = ImGui.GetContentRegionAvail();
            var center = origin + avail * 0.5f;
            var body = v.RefBody;
            var orbit = v.OsculatingOrbit;
            var orbits = new List<(Orbit Orbit, ImColor8 Color)> { (orbit, Cyan) };
            foreach (var node in plan.Nodes)
                orbits.Add((ManeuverPlanner.OrbitAfter(orbits[^1].Orbit, node), Magenta));
            var span = body.Radius * 1.2;
            foreach (var (o, _) in orbits)
                span = Math.Max(span, o.E < 1.0 ? o.Apoapsis() : o.Periapsis() * 3.0);
            var k = Math.Min(avail.X, avail.Y) * 0.46 / span;
            // Plan de l'orbite actuelle : périapse vers la droite (base périfocale).
            var (p0, q0) = Basis(orbit);
            float2 Screen(DVec3 r) => center + new float2((float)(r.Dot(p0) * k), (float)(-r.Dot(q0) * k));

            if (body.Atmosphere is { } air)
                dl.AddCircleFilled(center, (float)((body.Radius + air.Height) * k), new ImColor8(26, 64, 102, 110), 64);
            dl.AddCircleFilled(center, (float)(body.Radius * k), new ImColor8(26, 77, 51, 255), 64);
            var ut = game.System.Ut;
            for (var i = 0; i < orbits.Count; i++)
            {
                var (o, color) = orbits[i];
                var from = i == 0 ? ut : plan.Nodes[i - 1].Ut;
                var period = o.E < 1.0 ? o.Period() : 4.0 * 3600.0;
                var pts = new List<float2>();
                for (var s = 0; s <= 160; s++)
                {
                    var r = o.PositionAt(from + period * s / 160.0);
                    if (r.Length() > span * 2.5)
                        break;
                    pts.Add(Screen(r));
                }
                if (pts.Count > 1)
                    dl.AddPolyline(pts.ToArray(), color, ImDrawFlags.None, i == 0 ? 2f : 1.5f);
            }
            dl.AddCircleFilled(Screen(orbit.PositionAt(ut)), 5f, Amber, 16);
            foreach (var node in plan.Nodes)
                dl.AddCircle(Screen(orbit.PositionAt(node.Ut)), 6f, Magenta, 16, 2f);
            dl.AddText(ImGui.GetFont(), 14f, origin, Dim, "actuelle (cyan) - après les noeuds (magenta) - véhicule (ambre)"u8);
        }
        ImGui.End();
    }

    /// <summary>Courbes de l'historique : altitude, apoapse et périapse (km) en haut, vitesse en bas.</summary>
    private static void History(Apoapsis.Game.Game game, Vessel v)
    {
        var points = game.Control.History(v.Id);
        if (points.Count < 2)
        {
            Tc(Dim, "Historique en cours d'acquisition (un point toutes les 5 s, signal requis).");
            return;
        }
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        var t0 = points[0].Ut;
        var t1 = Math.Max(points[^1].Ut, t0 + 1.0);
        void Plot(float y0, float h, Func<MissionControl.HistoryPoint, double> value, ImColor8 color, double lo, double hi)
        {
            var pts = new List<float2>();
            foreach (var p in points)
            {
                var val = value(p);
                if (double.IsNaN(val) || double.IsInfinity(val))
                    continue;
                var x = (float)((p.Ut - t0) / (t1 - t0)) * (avail.X - 70f) + 60f;
                var y = y0 + h - (float)Math.Clamp((val - lo) / Math.Max(hi - lo, 1e-9), 0.0, 1.0) * h;
                pts.Add(origin + new float2(x, y));
            }
            if (pts.Count > 1)
                dl.AddPolyline(pts.ToArray(), color, ImDrawFlags.None, 2f);
        }
        void Frame(float y0, float h, double lo, double hi, string unit)
        {
            dl.AddRect(origin + new float2(60f, y0), origin + new float2(avail.X - 10f, y0 + h), Dim, 0f, ImDrawFlags.None, 1f);
            dl.AddText(ImGui.GetFont(), 13f, origin + new float2(0f, y0), Dim, $"{hi:0} {unit}");
            dl.AddText(ImGui.GetFont(), 13f, origin + new float2(0f, y0 + h - 14f), Dim, $"{lo:0}");
        }
        var top = avail.Y * 0.62f;
        var alt = points.Select(p => p.Altitude / 1000.0)
            .Concat(points.Select(p => p.Apoapsis / 1000.0)).Concat(points.Select(p => p.Periapsis / 1000.0))
            .Where(x => !double.IsInfinity(x) && !double.IsNaN(x)).ToList();
        var (aLo, aHi) = (Math.Min(alt.Min(), 0.0), alt.Max() * 1.05 + 1.0);
        Frame(4f, top - 24f, aLo, aHi, "km");
        Plot(4f, top - 24f, p => p.Apoapsis / 1000.0, Cyan, aLo, aHi);
        Plot(4f, top - 24f, p => p.Periapsis / 1000.0, Magenta, aLo, aHi);
        Plot(4f, top - 24f, p => p.Altitude / 1000.0, Green, aLo, aHi);
        var (sLo, sHi) = (points.Min(p => p.Speed) * 0.98, points.Max(p => p.Speed) * 1.02 + 1.0);
        Frame(top, avail.Y - top - 24f, sLo, sHi, "m/s");
        Plot(top, avail.Y - top - 24f, p => p.Speed, Amber, sLo, sHi);
        dl.AddText(ImGui.GetFont(), 13f, origin + new float2(60f, avail.Y - 18f), Dim,
            $"altitude (vert), apoapse (cyan), périapse (magenta), vitesse (ambre) - {Hms(t1 - t0)} d'historique");
    }

    private static (DVec3 P, DVec3 Q) Basis(Orbit o)
    {
        var r = o.PositionAt(o.Epoch);
        var vv = o.VelocityAt(o.Epoch);
        var h = r.Cross(vv).Normalized();
        var pe = o.PositionAt(o.NextTimeAtTrue(0.0, o.Epoch));
        var p = pe.LengthSquared() > 1e-6 ? pe.Normalized() : r.Normalized();
        return (p, h.Cross(p));
    }

    // ------------------------------------------------------------------ MANŒUVRES

    private static void Maneuvers(Apoapsis.Game.Game game, Vessel v, ManeuverPlanner plan, float2 pos, float2 size)
    {
        if (Panel("MANOEUVRES", pos, size))
        {
            var ut = game.System.Ut;
            if (ImGui.Button("+ Apoapse"u8))
                plan.AddAtApsis(v, apoapsis: true);
            Flow.Next("+ Périapse"u8);
            if (ImGui.Button("+ Périapse"u8))
                plan.AddAtApsis(v, apoapsis: false);
            Flow.Next("+ T+10 min"u8);
            if (ImGui.Button("+ T+10 min"u8))
                plan.AddAt(ut + 600.0);
            if (ImGui.Button("Circulariser Ap"u8))
                plan.Circularize(v, apoapsis: true);
            Flow.Next("Circulariser Pe"u8);
            if (ImGui.Button("Circulariser Pe"u8))
                plan.Circularize(v, apoapsis: false);
            ImGui.SetNextItemWidth(120f);
            ImGui.InputFloat("km##cible"u8, ref _targetKm, 10f, 100f, "%.0f"u8);
            Flow.Next("Hohmann"u8);
            if (ImGui.Button("Hohmann"u8))
                MissionControl.Hohmann(v, plan, _targetKm * 1000.0);

            ImGui.Separator();
            if (plan.Nodes.Count == 0)
                Tc(Dim, "Aucun noeud : en ajouter un ci-dessus, ou cliquer l'orbite sur la carte.");
            var orbit = v.OsculatingOrbit;
            for (var i = 0; i < plan.Nodes.Count; i++)
            {
                var n = plan.Nodes[i];
                var after = ManeuverPlanner.OrbitAfter(orbit, n);
                var current = plan.Current == n;
                Tc((current ? Amber : Green),
                    $"{(current ? ">" : " ")} N{i + 1}  TIG T-{Hms(n.Ut - ut)}  {n.Total:0.0} m/s  {ManeuverPlanner.BurnTime(v, n.Total):0} s");
                Tc(Dim, $"     P {n.Dv.X:+0.0;-0.0}  N {n.Dv.Y:+0.0;-0.0}  R {n.Dv.Z:+0.0;-0.0}   -> Ap {Km(after.E < 1.0 ? after.Apoapsis() - v.RefBody.Radius : double.PositiveInfinity)}  Pe {Km(after.Periapsis() - v.RefBody.Radius)}");
                orbit = after;
            }
            if (plan.Current is { } sel)
            {
                ImGui.Separator();
                if (ImGui.Button("Suivant"u8))
                    plan.SelectNext();
                Flow.Next("Supprimer"u8);
                if (ImGui.Button("Supprimer"u8))
                    plan.Remove();
                Axis(plan, "PRO", DVec3.UnitX);
                Axis(plan, "NRM", DVec3.UnitY);
                Axis(plan, "RAD", DVec3.UnitZ);
                ImGui.TextWrapped("TIG "u8);
                foreach (var dt in new[] { -600.0, -60.0, -10.0, 10.0, 60.0, 600.0 })
                {
                    Flow.Next($"{dt:+0;-0}s##tig{dt}");
                    if (ImGui.SmallButton($"{dt:+0;-0}s##tig{dt}"))
                        sel.Ut = Math.Max(sel.Ut + dt, game.System.Ut + 1.0);
                }
            }
        }
        ImGui.End();
    }

    private static void Axis(ManeuverPlanner plan, string label, DVec3 axis)
    {
        ImGui.TextWrapped($"{label} ");
        foreach (var step in new[] { -100.0, -10.0, -1.0, 1.0, 10.0, 100.0 })
        {
            Flow.Next($"{step:+0;-0}##{label}{step}");
            if (ImGui.SmallButton($"{step:+0;-0}##{label}{step}"))
                plan.Adjust(axis * step);
        }
    }

    // ------------------------------------------------------------------ CAPCOM

    private static void Capcom(Apoapsis.Game.Game game, Vessel v, ManeuverPlanner plan, bool live, bool talks, float2 pos, float2 size)
    {
        if (Panel("CAPCOM - liaison montante", pos, size))
        {
            var crewed = v.IsCrewed;
            Tc(crewed ? Green : Amber, crewed ? "Équipage à bord : le PAD s'affiche au pilote" : "Sans équipage : programme de bord");
            ImGui.SetNextItemWidth(-1f);
            ImGui.InputTextWithHint("##consigne"u8, "Consigne au pilote (facultatif)"u8, Note.Buffer, ImGuiInputTextFlags.None);
            ImGui.Checkbox("Exécution automatique"u8, ref _execute);
            ImGui.SameLine();
            ImGui.Checkbox("Charger P30 dans l'AGC"u8, ref _loadAgc);
            var canSend = talks && (live || (v == game.Vessel && crewed));
            if (!canSend)
                ImGui.BeginDisabled();
            if (ImGui.Button("TRANSMETTRE"u8, new float2(-1f, 32f)))
            {
                Note.EvaluateLength();
                _lastResult = game.Control.Transmit(game, v, System.Text.Encoding.UTF8.GetString(Note.ValueSpan), _execute, _loadAgc);
                Note.SetValue("");
            }
            if (!canSend)
            {
                ImGui.EndDisabled();
                Tc(Red, talks ? "LOS : liaison montante impossible" : "Seuls CAPCOM et FLIGHT parlent à l'équipage");
            }
            if (_lastResult.Length > 0)
                ImGui.TextWrapped(_lastResult.Replace("%", "%%"));
            // Procédures : le sol en lance une à bord, et suit la progression de l'équipage.
            if (talks)
            {
                // Procédure d'un programme de l'AGC (P00 à P79) pour l'équipage.
                ImGui.SetNextItemWidth(200f);
                if (ImGui.BeginCombo("##programme"u8, _program.Length > 0 ? _program : "programme..."))
                {
                    foreach (var c in ChecklistRunner.Library.Where(c => c.Program.Length > 0))
                        if (ImGui.Selectable($"{c.Vehicle} {KneeboardUi.Latin(c.Title)}", _program == c.Id))
                            _program = c.Id;
                    ImGui.EndCombo();
                }
                Flow.Next("Envoyer le programme"u8);
                if (ImGui.SmallButton("Envoyer le programme"u8) && _program.Length > 0)
                    _lastResult = game.Control.SendChecklist(game, v, _program);
            }
            if (talks)
                foreach (var c in ChecklistRunner.Library.Where(c => c.Program.Length == 0))
                {
                    if (ImGui.SmallButton($"Envoyer##{c.Id}"))
                        _lastResult = game.Control.SendChecklist(game, v, c.Id);
                    ImGui.SameLine();
                    Tc(Dim, $"{c.Vehicle}  {c.Title}");
                }
            if (game.Control.CrewProgress.TryGetValue(v.Id, out var prog))
                Tc(Cyan, $"Équipage : {prog.Title}, étape {Math.Min(prog.Step + 1, prog.Total)}/{prog.Total}");
            else if (v == game.Vessel && game.Checklist.Active is { } run)
                Tc(Cyan, $"À bord : {run.Title}, étape {game.Checklist.Index + 1}/{run.Steps.Count}");
            ImGui.Separator();
            foreach (var (vessel, crew, at) in game.Control.Acks.AsEnumerable().Reverse().Take(3))
                Tc(Green, $"{crew} ({vessel}) : PAD reçu, lu  il y a {Hms(game.System.Ut - at)}");
            foreach (var (up, result) in game.Control.Sent.AsEnumerable().Reverse().Take(8))
                Tc(Dim, $"{Hms(up.SentUt - (game.MissionStart < 0 ? up.SentUt : game.MissionStart))} {up.VesselName} : {result}");
            if (game.Control.Programs.Count > 0)
            {
                ImGui.Separator();
                foreach (var (id, list) in game.Control.Programs)
                    Tc(Cyan, $"Programme {game.Others.FirstOrDefault(o => o.Id == id)?.Name ?? id} : {list.Count} combustion(s), prochaine T-{Hms(list[0].Ut - game.System.Ut)}");
            }
        }
        ImGui.End();
    }

    // ------------------------------------------------------------------ PAD (pilote)

    /// <summary>Fenêtre du pilote : dernier PAD reçu du centre de mission.</summary>
    public static void Pad(Apoapsis.Game.Game game)
    {
        if (game.Control.Pad is not { } pad || pad.VesselId != game.Vessel.Id)
            return;
        ImGui.SetNextWindowPos(new float2(ImGui.GetIO().DisplaySize.X - 380f, 300f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(360f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("PAD - centre de mission"u8))
        {
            Tc(Amber, $"De {pad.From}");
            if (pad.Note.Length > 0)
                ImGui.TextWrapped(pad.Note.Replace("%", "%%"));
            var ut = game.System.Ut;
            foreach (var (tig, dv) in pad.Nodes)
            {
                Tc(tig > ut ? Green : Dim, $"TIG T-{Hms(tig - ut)}   {dv.Length():0.0} m/s   {ManeuverPlanner.BurnTime(game.Vessel, dv.Length()):0} s");
                Tc(Dim, $"   P {dv.X:+0.0;-0.0}  N {dv.Y:+0.0;-0.0}  R {dv.Z:+0.0;-0.0}");
            }
            if (pad.Nodes.Count > 0 && !game.Maneuvers.Executing && ImGui.Button("Exécuter (pilote auto)"u8))
            {
                game.Maneuvers.Execute(game.Vessel);
                if (!game.Control.PadAcknowledged)
                    game.Control.Acknowledge(game);
            }
            ImGui.SameLine();
            if (!game.Control.PadAcknowledged && ImGui.Button("Accuser réception"u8))
                game.Control.Acknowledge(game);
            else if (game.Control.PadAcknowledged)
                Tc(Green, "Reçu, lu");
            Flow.Next("Fermer"u8);
            if (ImGui.Button("Fermer"u8))
                game.Control.Pad = null;
        }
        ImGui.End();
    }
}
