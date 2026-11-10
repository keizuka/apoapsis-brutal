using Apoapsis.Core;
using Apoapsis.Game;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Écrans MEDS de la navette, dessinés dans la toile hors écran du cockpit (une tuile carrée
/// par écran, <see cref="CockpitInterior.MduTile"/>) : PFD (boule d'attitude, rubans de
/// vitesse et d'altitude, cap), OMS/MPS, HYD/APU, positions des gouvernes (SPI), pages DPS
/// du logiciel de vol (texte vert, clavier C2) et caméras de soute. Formats d'après le SCOM
/// (2.8 MEDS) ; valeurs du vaisseau du jeu. Police ImGui : Latin-1 seulement (pas de Δ).
/// </summary>
public static class ShuttleMedsUi
{
    private const float S = 340f;

    private static readonly ImColor8 Black = new(0, 0, 0, 255);
    private static readonly ImColor8 Green = new(90, 255, 120, 255);
    private static readonly ImColor8 Dim = new(40, 150, 70, 255);
    private static readonly ImColor8 White = new(235, 235, 235, 255);
    private static readonly ImColor8 Cyan = new(90, 220, 255, 255);
    private static readonly ImColor8 Magenta = new(255, 90, 255, 255);
    private static readonly ImColor8 Yellow = new(255, 230, 60, 255);
    private static readonly ImColor8 Red = new(255, 70, 60, 255);
    private static readonly ImColor8 Sky = new(40, 110, 200, 255);
    private static readonly ImColor8 Ground = new(120, 75, 35, 255);

    private readonly record struct Page(ImDrawListPtr Dl, float2 O)
    {
        public void Text(float x, float y, string t, float size = 15f, ImColor8? c = null) =>
            Dl.AddText(ImGui.GetFont(), size, O + new float2(x, y), c ?? Green, t);

        public void Line(float x0, float y0, float x1, float y1, ImColor8 c, float w = 1.5f) =>
            Dl.AddLine(O + new float2(x0, y0), O + new float2(x1, y1), c, w);

        public void Box(float x, float y, float w, float h, ImColor8 c, bool filled = false)
        {
            if (filled)
                Dl.AddRectFilled(O + new float2(x, y), O + new float2(x + w, y + h), c);
            else
                Dl.AddRect(O + new float2(x, y), O + new float2(x + w, y + h), c, 0f, ImDrawFlags.None, 1.5f);
        }
    }

    private const double BootPower = 1.15;   // balayage d'allumage (s)
    private const double BootPage = 0.42;    // bascule de format (s)

    private static double _t;
    private static readonly Dictionary<string, (MedsPage Page, bool On, double At, double Boot)> States = [];

    public static void Build(Apoapsis.Game.Game game, CockpitInterior cockpit, float dt)
    {
        _t += dt;
        var powered = cockpit.InstrumentsPowered && Electric.Powered(game.Vessel);
        var caution = powered ? Caution(game.Vessel) : null;
        foreach (var mdu in cockpit.Mdus)
        {
            var (x, y, w, h) = CockpitInterior.MduTile(mdu.Tile);
            ImGui.SetNextWindowPos(new float2(x, y));
            ImGui.SetNextWindowSize(new float2(w, h));
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize
                | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoBackground
                | ImGuiWindowFlags.NoInputs;
            if (!ImGui.Begin($"##mdu{mdu.Tile}", flags))
            {
                ImGui.End();
                continue;
            }
            var p = new Page(ImGui.GetWindowDrawList(), new float2(x, y));
            p.Box(0f, 0f, S, S, Black, filled: true);
            var known = cockpit.Meds.Screens.TryGetValue(mdu.Name, out var screen);
            var page = known ? screen!.Page : MedsPage.Pfd;
            var on = powered && known && screen!.On;
            // Allumage, page suivante : le format se réinstalle derrière un balayage.
            var boot = BootPage;
            if (!States.TryGetValue(mdu.Name, out var st) || st.On != on)
            {
                boot = BootPower;
                st = (page, on, _t, boot);
            }
            else if (st.Page != page)
            {
                st = (page, on, _t, boot);
            }
            States[mdu.Name] = st;
            var since = _t - st.At;
            if (on && since < st.Boot)
                Sweep(p, since / st.Boot, mdu.Name, page);
            else if (on)
            {
                switch (page)
                {
                    case MedsPage.Pfd: Pfd(p, game, cockpit); break;
                    case MedsPage.OmsMps: OmsMps(p, game); break;
                    case MedsPage.HydApu: HydApu(p, game, cockpit); break;
                    case MedsPage.Spi: Spi(p, game); break;
                    case MedsPage.Dps: Dps(p, game, cockpit, cockpit.Meds.KeyboardOf(screen!)); break;
                    case MedsPage.Cctv: Cctv(p, game); break;
                }
                if (page != MedsPage.Cctv)
                    Menu(p, screen!);
                if (caution is { } warn)
                    Alarm(p, warn, page == MedsPage.Dps ? S - 78f : 250f);
                Crt(p);
            }
            ImGui.End();
        }
    }

    private static string PageName(MedsPage page) => page switch
    {
        MedsPage.Pfd => "PFD",
        MedsPage.OmsMps => "OMS/MPS",
        MedsPage.HydApu => "HYD/APU",
        MedsPage.Spi => "SPI",
        MedsPage.Dps => "DPS",
        _ => "CCTV",
    };

    /// <summary>
    /// Allumage d'un tube : balayage vertical, rafale de lignes, puis le format s'installe.
    /// C'est aussi la bascule d'un format à l'autre, en plus court.
    /// </summary>
    private static void Sweep(Page p, double k, string name, MedsPage page)
    {
        var y = (float)(k * S);
        p.Box(0f, 0f, S, y, new ImColor8(4, 26, 12, 255), filled: true);
        p.Box(0f, y - 4f, S, 7f, new ImColor8(120, 255, 150, 70), filled: true);
        p.Box(0f, y + 1f, S, 2f, Green, filled: true);
        for (var i = 0; i < 6; i++)
        {
            var ly = (float)((k * (S + 40.0) + i * 47.0) % S);
            p.Box(0f, ly, S, 1f, new ImColor8(90, 255, 120, 40), filled: true);
        }
        if (k > 0.35)
        {
            var a = (byte)Math.Clamp((k - 0.35) / 0.4 * 255.0, 0, 255);
            p.Text(S * 0.5f - 34f, S * 0.5f - 46f, "MEDS", 26f, new ImColor8(90, 255, 120, a));
            p.Text(S * 0.5f - 58f, S * 0.5f - 8f, PageName(page), 13f, new ImColor8(60, 190, 90, a));
            p.Text(S * 0.5f - 58f, S * 0.5f + 12f, name, 11f, new ImColor8(60, 190, 90, a));
        }
    }

    /// <summary>Ligne de balayage qui descend, phosphore qui respire, saut d'image rare.</summary>
    private static void Crt(Page p)
    {
        var y = (float)((_t * 57.0) % (S + 70.0)) - 35f;
        p.Box(0f, y, S, 8f, new ImColor8(0, 0, 0, 20), filled: true);
        p.Box(0f, y + 8f, S, 1.5f, new ImColor8(150, 255, 175, 10), filled: true);
        if ((_t * 6.9) % 1.0 < 0.07)
            p.Box(0f, 0f, S, S, new ImColor8(0, 0, 0, 24), filled: true);
        var f = 5.0 + 2.5 * Math.Sin(_t * 27.0) + 1.5 * Math.Sin(_t * 63.0);
        p.Box(0f, 0f, S, S, new ImColor8(0, 0, 0, (byte)Math.Clamp((int)f, 2, 10)), filled: true);
    }

    /// <summary>Message d'alarme qui clignote (le format affiché ne change pas, seul le bandeau).</summary>
    private static void Alarm(Page p, string text, float y)
    {
        if ((_t * 1.15) % 1.0 > 0.62)
            return;
        var w = text.Length * 8.2f + 14f;
        p.Box(S * 0.5f - w * 0.5f, y - 4f, w, 21f, new ImColor8(60, 0, 0, 230), filled: true);
        p.Box(S * 0.5f - w * 0.5f, y - 4f, w, 21f, Red, filled: false);
        p.Text(S * 0.5f - text.Length * 4.1f, y, text, 14f, Red);
    }

    /// <summary>Condition qui allume la sonnerie (et le bandeau) : train, soute, carburant, température.</summary>
    private static string? Caution(Vessel v)
    {
        if (v.GearExtension > 0.001 && v.GearExtension < 0.99 && v.AltitudeM < 4000.0)
            return "GEAR TRANSIT";
        if (v.GearExtension <= 0.001 && v.AltitudeM < 2500.0)
            return "GEAR UP";
        if (v.BayDoors > 0.001 && v.BayDoors < 0.999)
            return "PL BAY DOORS";
        if (PropFraction(v) < 0.05)
            return "PRPLT LOW";
        var hottest = 0.0;
        foreach (var part in v.Parts)
            if (part.MaxTemp > 0.0)
                hottest = Math.Max(hottest, part.Temperature / part.MaxTemp);
        return hottest > 0.92 ? "TEMP HIGH" : null;
    }

    /// <summary>Menu des touches de bord, au pied de l'écran (six touches sous la face).</summary>
    private static void Menu(Page p, ShuttleMeds.Screen screen)
    {
        string[] keys = ["UP", "FLT", "SUBSYS", "DPS", "CCTV", screen.Side == "PLT" ? "PLT" : "CDR"];
        for (var i = 0; i < keys.Length; i++)
        {
            var cx = S * (i + 0.5f) / keys.Length;
            p.Text(cx - keys[i].Length * 3.6f, S - 18f, keys[i], 12f, Cyan);
        }
        p.Line(4f, S - 22f, S - 4f, S - 22f, Dim, 1f);
    }

    // ------------------------------------------------------------------ PFD

    /// <summary>Assiette, roulis (°) et cap (°) du nez de l'orbiteur par rapport à l'horizon local.</summary>
    private static (double Pitch, double Roll, double Heading) Attitude(Vessel v)
    {
        var up = v.Position.Normalized();
        var nose = v.Attitude.Rotate(DVec3.UnitY);
        var roof = v.Attitude.Rotate(DVec3.UnitZ);
        var wing = v.Attitude.Rotate(DVec3.UnitX);
        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0)) * 180.0 / Math.PI;
        var h = up - nose * nose.Dot(up);
        var roll = h.LengthSquared() > 1e-9 ? Math.Atan2(-wing.Dot(h), roof.Dot(h)) * 180.0 / Math.PI : 0.0;
        var north = DVec3.UnitY - up * up.Y;
        north = north.LengthSquared() > 1e-9 ? north.Normalized() : up.AnyPerpendicular();
        var east = north.Cross(up);
        var heading = (Math.Atan2(nose.Dot(east), nose.Dot(north)) * 180.0 / Math.PI + 360.0) % 360.0;
        return (pitch, roll, heading);
    }

    private static void Pfd(Page p, Apoapsis.Game.Game game, CockpitInterior c)
    {
        var v = game.Vessel;
        var (pitch, roll, heading) = Attitude(v);
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var up = v.Position.Normalized();

        // Boule : ciel et sol séparés par l'horizon, décalé du tangage et tourné du roulis.
        var center = p.O + new float2(S * 0.5f, 132f);
        const float r = 88f;
        p.Dl.AddCircleFilled(center, r, Sky, 64);
        var a = (float)(-roll * Math.PI / 180.0);
        var n = new float2(MathF.Sin(a), -MathF.Cos(a));          // haut de l'horizon à l'écran
        var px = r / 45f;                                          // pixels par degré
        var offset = (float)(pitch * px);
        var ground = new List<float2>();
        for (var i = 0; i < 72; i++)
        {
            var t = i * MathF.PI * 2f / 72f;
            var q = new float2(MathF.Cos(t), MathF.Sin(t)) * r;
            if (q.X * n.X + q.Y * n.Y <= -offset + 0.001f)
                ground.Add(center + q);
        }
        if (ground.Count >= 3)
        {
            // Points du disque côté sol, dans l'ordre angulaire : polygone convexe.
            var g = ground.ToArray();
            var mid = float2.Zero;
            foreach (var q in g)
                mid += q;
            mid /= g.Length;
            Array.Sort(g, (u, w) => MathF.Atan2(u.Y - mid.Y, u.X - mid.X).CompareTo(MathF.Atan2(w.Y - mid.Y, w.X - mid.X)));
            p.Dl.AddConvexPolyFilled(g, Ground);
        }
        // Échelle de tangage tous les 10°.
        var tan = new float2(-n.Y, n.X);
        for (var deg = -80; deg <= 80; deg += 10)
        {
            var d = (float)((deg - pitch) * px);
            if (Math.Abs(d) > r * 0.85f)
                continue;
            var c0 = center - n * d;
            var half = deg == 0 ? r : 22f;
            p.Dl.AddLine(c0 - tan * half, c0 + tan * half, deg == 0 ? White : new ImColor8(255, 255, 255, 180), deg == 0 ? 2f : 1.2f);
            if (deg != 0)
                p.Dl.AddText(ImGui.GetFont(), 11f, c0 + tan * 26f - new float2(6f, 6f), White, Math.Abs(deg).ToString());
        }
        p.Dl.AddCircle(center, r, White, 64, 2f);
        // Avion fixe et pointeur de roulis.
        p.Line(S * 0.5f - 40f, 132f, S * 0.5f - 12f, 132f, Yellow, 3f);
        p.Line(S * 0.5f + 12f, 132f, S * 0.5f + 40f, 132f, Yellow, 3f);
        p.Dl.AddCircleFilled(center, 3f, Yellow, 12);
        var rp = center + new float2(MathF.Sin(a), -MathF.Cos(a)) * (r + 8f);
        p.Dl.AddTriangleFilled(rp, rp + new float2(MathF.Sin(a + 2.8f), -MathF.Cos(a + 2.8f)) * 9f,
            rp + new float2(MathF.Sin(a - 2.8f), -MathF.Cos(a - 2.8f)) * 9f, White);

        // Rubans : vitesse (m/s) à gauche, altitude (km) à droite, vitesse verticale.
        Tape(p, 6f, 42f, 50f, 180f, surface.Length(), 100.0, "0", "M/S");
        Tape(p, S - 58f, 42f, 52f, 180f, v.AltitudeM / 1000.0, 5.0, "0.0", "KM");
        p.Text(S - 58f, 228f, $"{surface.Dot(up):+0;-0} M/S", 12f, Green);
        p.Text(6f, 228f, $"M {v.Mach:0.00}", 12f, Green);

        // Cap : arc de compas au pied.
        var hc = p.O + new float2(S * 0.5f, 318f);
        for (var deg = -40; deg <= 40; deg += 5)
        {
            var hd = (Math.Floor(heading / 5.0) * 5.0 + deg);
            var dx = (float)((hd - heading) * 2.4);
            if (Math.Abs(dx) > 120f)
                continue;
            var major = ((int)Math.Round(hd) % 30 + 360) % 30 == 0;
            p.Dl.AddLine(hc + new float2(dx, -64f), hc + new float2(dx, major ? -52f : -58f), White, 1.2f);
            if (major)
                p.Dl.AddText(ImGui.GetFont(), 11f, hc + new float2(dx - 8f, -50f), White, ((((int)Math.Round(hd) + 360) % 360) / 10).ToString("00"));
        }
        p.Dl.AddTriangleFilled(hc + new float2(0f, -66f), hc + new float2(-5f, -74f), hc + new float2(5f, -74f), Magenta);
        p.Text(S * 0.5f - 18f, 230f, $"{heading:000}", 15f, White);

        // Modes : programme, DAP, train, aérofrein.
        var k = c.Meds.Cdr;
        p.Text(6f, 6f, $"MM:{k.Ops}", 13f, White);
        p.Text(80f, 6f, v.SasOn ? $"DAP:AUTO {Sas(v.SasMode)}" : "DAP:CSS", 13f, v.SasOn ? Green : Yellow);
        p.Text(220f, 6f, v.GearExtension > 0.99 ? "GEAR DN" : v.GearExtension > 0.01 ? "GEAR ..." : "", 13f, v.GearExtension > 0.99 ? Green : Yellow);
        p.Text(220f, 22f, v.SpeedBrake > 0.01 ? $"SB {v.SpeedBrake * 100:0}%" : "", 13f, Cyan);
    }

    private static string Sas(SasMode m) => m switch
    {
        SasMode.Stability => "INRTL",
        SasMode.Prograde => "LVLH",
        SasMode.Retrograde => "RETRO",
        _ => m.ToString().ToUpperInvariant(),
    };

    private static void Tape(Page p, float x, float y, float w, float h, double value, double step, string format, string title)
    {
        p.Box(x, y, w, h, new ImColor8(20, 20, 20, 255), filled: true);
        p.Box(x, y, w, h, White);
        var mid = y + h * 0.5f;
        const float pxPer = 26f;
        var baseValue = Math.Floor(value / step) * step;
        for (var i = -5; i <= 5; i++)
        {
            var tick = baseValue + i * step;
            var ty = mid - (float)((tick - value) / step) * pxPer;
            if (ty < y + 6f || ty > y + h - 6f)
                continue;
            p.Line(x, ty, x + 7f, ty, White, 1.2f);
            p.Text(x + 9f, ty - 6f, tick.ToString(format), 11f, White);
        }
        p.Box(x - 2f, mid - 11f, w + 4f, 22f, Black, filled: true);
        p.Box(x - 2f, mid - 11f, w + 4f, 22f, White);
        p.Text(x + 2f, mid - 8f, value.ToString(format), 14f, White);
        p.Text(x + 4f, y - 15f, title, 11f, White);
    }

    // ------------------------------------------------------------------ SUBSYS

    private static void Title(Page p, string title) => p.Text(S * 0.5f - title.Length * 4.5f, 8f, title, 16f, White);

    private static void Bar(Page p, float x, string label, double fraction, string value, ImColor8 color)
    {
        const float top = 60f, height = 160f;
        p.Box(x, top, 30f, height, Dim);
        var f = (float)Math.Clamp(fraction, 0.0, 1.0);
        p.Box(x + 2f, top + height * (1f - f), 26f, height * f, color, filled: true);
        p.Text(x + 15f - label.Length * 3.6f, top + height + 6f, label, 12f, White);
        p.Text(x + 15f - value.Length * 3.6f, top - 18f, value, 12f, color);
    }

    private static void OmsMps(Page p, Apoapsis.Game.Game game)
    {
        var v = game.Vessel;
        Title(p, "OMS / MPS");
        var oms = v.Parts.Where(q => q.Id == "navette_oms").OrderBy(q => q.Position.X).Select(q => q.Module<EngineModule>()).ToList();
        var ssme = v.Parts.Where(q => q.Id == "navette_ssme").OrderBy(q => q.Position.X).Select(q => q.Module<EngineModule>()).ToList();
        double Pc(EngineModule? e) => e is null || !e.Active || e.ThrustVac <= 0.0 ? 0.0 : e.CurrentThrust / e.ThrustVac;
        var x = 20f;
        for (var i = 0; i < oms.Count; i++, x += 46f)
            Bar(p, x, i == 0 ? "OMS L" : "OMS R", Pc(oms[i]), $"{Pc(oms[i]) * 100:0}", Pc(oms[i]) > 0 ? Green : Dim);
        x += 20f;
        string[] names = ["L", "C", "R"];
        for (var i = 0; i < ssme.Count && i < 3; i++, x += 46f)
            Bar(p, x, names[ssme.Count == 3 ? i : 1], Pc(ssme[i]) * 1.045, $"{Pc(ssme[i]) * 104.5:0}", Pc(ssme[i]) > 0 ? Green : Dim);
        var tanks = v.Parts.SelectMany(q => q.Modules).OfType<TankModule>().ToList();
        var cap = tanks.Sum(t => t.Capacity);
        p.Text(20f, 258f, $"PRPLT QTY {(cap > 0 ? tanks.Sum(t => t.Amount) / cap * 100.0 : 0.0):0} %", 14f, Green);
        p.Text(20f, 278f, $"THROT {v.Throttle * 100:0} %   G {v.ProperAcceleration.Length() / 9.80665:0.00}", 14f, Green);
    }

    private static void HydApu(Page p, Apoapsis.Game.Game game, CockpitInterior c)
    {
        Title(p, "HYD / APU");
        var x = 30f;
        for (var i = 1; i <= 3; i++, x += 50f)
        {
            var on = c.SwitchState($"R2.APU_OPERATE_{i}") != -1;
            Bar(p, x, $"HYD{i}", on ? 0.97 : 0.02, on ? "3000" : "0", on ? Green : Red);
        }
        x += 20f;
        for (var i = 1; i <= 3; i++, x += 46f)
            Bar(p, x, $"FU{i}", 0.88, "88", Green);
        p.Text(30f, 258f, "W/B H2O   70  72  71 %", 14f, Green);
        p.Text(30f, 278f, "OIL T    240 238 241 F", 14f, Green);
    }

    /// <summary>Indicateur de position des gouvernes : élevons, volet de corps, direction, aérofrein.</summary>
    private static void Spi(Page p, Apoapsis.Game.Game game)
    {
        var v = game.Vessel;
        Title(p, "SPI");
        var elevons = v.Parts.Where(q => q.Id == "navette_elevon" && q.Module<AeroSurfaceModule>() is not null)
            .OrderBy(q => q.Position.X).Select(q => q.Module<AeroSurfaceModule>()!).ToList();
        var rudder = v.Parts.FirstOrDefault(q => q.SpeedBrake)?.Module<AeroSurfaceModule>();
        // Échelle verticale −35 (haut) à +20 (bas) degrés, comme l'instrument.
        void Scale(float x, string label, double deg, double min, double max)
        {
            const float top = 60f, height = 170f;
            p.Line(x, top, x, top + height, White, 1.5f);
            for (var t = min; t <= max + 1e-6; t += 10.0)
            {
                var ty = top + (float)((t - min) / (max - min)) * height;
                p.Line(x - 5f, ty, x, ty, White, 1f);
                p.Text(x - 30f, ty - 6f, $"{t:+0;-0}", 10f, White);
            }
            var y = top + (float)((Math.Clamp(deg, min, max) - min) / (max - min)) * height;
            p.Dl.AddTriangleFilled(p.O + new float2(x + 2f, y), p.O + new float2(x + 12f, y - 6f), p.O + new float2(x + 12f, y + 6f), Green);
            p.Text(x - 10f, top + height + 8f, label, 12f, White);
        }
        double Deg(AeroSurfaceModule? s) => (s?.Deflection ?? 0.0) * 180.0 / Math.PI;
        Scale(50f, "L OB", elevons.Count > 0 ? Deg(elevons[0]) : 0.0, -35.0, 25.0);
        Scale(115f, "R OB", elevons.Count > 1 ? Deg(elevons[^1]) : 0.0, -35.0, 25.0);
        Scale(190f, "BF", 0.0, -10.0, 20.0);
        Scale(265f, "RUD", Deg(rudder), -30.0, 30.0);
        p.Text(20f, 262f, $"SPD BRK {v.SpeedBrake * 100:0} %", 14f, Cyan);
        p.Text(20f, 282f, $"GEAR {(v.GearExtension > 0.99 ? "DN" : v.GearExtension > 0.01 ? "TRANS" : "UP")}   PLBD {v.BayDoors * 100:0} %", 14f, Green);
    }

    // ------------------------------------------------------------------ DPS

    private static string Met(Apoapsis.Game.Game game)
    {
        var t = game.MissionStart < 0.0 ? 0.0 : Math.Max(game.System.Ut - game.MissionStart, 0.0);
        var ts = TimeSpan.FromSeconds(t);
        return $"{(int)ts.TotalDays:000}/{ts.Hours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
    }

    private static void Dps(Page p, Apoapsis.Game.Game game, CockpitInterior c, ShuttleMeds.Keyboard k)
    {
        if (!c.Meds.GpcOn)
        {
            p.Text(110f, 150f, "POLL FAIL", 22f, Green);
            return;
        }
        var v = game.Vessel;
        const float lh = 17f;
        var row = 0;
        void L(string text, ImColor8? color = null) => p.Text(6f, 6f + lh * row++, text, 14f, color ?? Green);

        L($"{k.Ops}1/{(k.Spec > 0 ? k.Spec.ToString("000") : "   ")}/    {ShuttleMeds.DpsTitle(k),-16}");
        L($"{"",22}{Met(game)}");
        var o = v.OsculatingOrbit;
        var body = v.RefBody;
        var ha = o.E < 1.0 ? (o.Apoapsis() - body.Radius) / 1852.0 : 9999.0;      // milles nautiques
        var hp = (o.Periapsis() - body.Radius) / 1852.0;
        var (pitch, roll, heading) = Attitude(v);
        var surface = v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position);
        var elev = v.Parts.Where(q => q.Id == "navette_elevon").Select(q => q.Module<AeroSurfaceModule>()).OfType<AeroSurfaceModule>()
            .OrderBy(s => s.Part.Position.X).Select(s => s.Deflection * 180.0 / Math.PI).ToList();
        var rud = (v.Parts.FirstOrDefault(q => q.SpeedBrake)?.Module<AeroSurfaceModule>()?.Deflection ?? 0.0) * 180.0 / Math.PI;
        var oms = v.Parts.Where(q => q.Id == "navette_oms").Select(q => q.Module<EngineModule>()).OfType<EngineModule>().ToList();
        row = 3;
        switch (k.Spec)
        {
            case 18:
                L("SURF     POS    MOM      DPS 1 2 3 4 5");
                L($" ELEVON L {(elev.Count > 0 ? elev[0] : 0):+00.0;-00.0}   0     GPC 1 2 3 4 5");
                L($"        R {(elev.Count > 1 ? elev[^1] : 0):+00.0;-00.0}   0     MDM FF 1 2 3 4");
                L($" BDY FLP     +0.0");
                L($" RUDDER   {rud:+00.0;-00.0}         NAV 1 2 3");
                L($" SPD BRK  {v.SpeedBrake * 98.6:00.0}         IMU   RDY");
                L($" GEAR  {(v.GearExtension > 0.99 ? "DN" : "UP")}   PLBD {v.BayDoors * 100:000}");
                L(" RCS JET ISOL  FAIL VLV");
                L($"   F1 {(v.RcsOn ? "OP" : "CL")}   L1 {(v.RcsOn ? "OP" : "CL")}   R1 {(v.RcsOn ? "OP" : "CL")}");
                break;
            case 19:
                L("        OMS L    OMS R");
                foreach (var e in oms.Take(2))
                    L($" ENG    {(e.Active ? "ARM " : "OFF ")} PC {(e.ThrustVac > 0 ? e.CurrentThrust / e.ThrustVac * 100 : 0):000}");
                L($" QTY    {PropFraction(v) * 100:000} %");
                L($" RCS    {(v.RcsOn ? "ON " : "OFF")}");
                L($" SAS    {(v.SasOn ? "AUTO " + Sas(v.SasMode) : "CSS")}");
                break;
            case 20:
                L("            DAP A        DAP B");
                L(" ROT RATE    0.20         2.00");
                L(" ATT DB      3.00         5.00");
                L(" RATE DB     0.20         0.20");
                L(" ROT PLS     0.10         0.10");
                L(" COMP        .010         .010");
                L($" ACTIVE      {(v.SasOn ? "AUTO" : "MAN ")}");
                break;
            case 23:
                L(" RCS      F    L    R");
                L($" OX QTY   {PropFraction(v) * 100:00}   {PropFraction(v) * 100:00}   {PropFraction(v) * 100:00}");
                L($" JET ISOL {(v.RcsOn ? "OP   OP   OP" : "CL   CL   CL")}");
                L($" MANF     1 2 3 4 5");
                break;
            case 50:
                L($" ALT  {v.AltitudeM / 1000.0:000.0} KM   V {surface.Length():00000} M/S");
                L($" HDG  {heading:000}      MACH {v.Mach:0.00}");
                L($" GEAR {(v.GearExtension > 0.99 ? "DN" : "UP")}      SB {v.SpeedBrake * 100:000}");
                break;
            case 99:
                L(" FAULT  SUMM");
                foreach (var (_, line) in game.FlightLog.TakeLast(10))
                    L(" " + (line.Length > 38 ? line[..38] : line));
                break;
            default:
                if (k.Ops / 100 == 2)
                {
                    L($" CUR ATT   R {roll:+000.0;-000.0}  P {pitch:+000.0;-000.0}  Y {heading:000.0}");
                    L($" RATE      {v.AngularVelocity.X * 57.3:+0.00;-0.00} {v.AngularVelocity.Y * 57.3:+0.00;-0.00} {v.AngularVelocity.Z * 57.3:+0.00;-0.00}");
                    L($" HA {ha:0000}  HP {hp:0000} NM");
                    L($" INC {o.Inclination() * 180.0 / Math.PI:00.00}   PER {o.Period() / 60.0:00.0} MIN");
                    L($" MNVR   {(v.SasOn ? Sas(v.SasMode) : "FREE")}");
                    if (k.Ops == 202)
                    {
                        L($" OMS BOTH  L {(oms.Count > 0 && oms[0].Active ? "ARM" : "OFF")}  R {(oms.Count > 1 && oms[^1].Active ? "ARM" : "OFF")}");
                        L($" THROT {v.Throttle * 100:000}  PRPLT {PropFraction(v) * 100:000}%");
                    }
                }
                else
                {
                    L($" ALT {v.AltitudeM / 1000.0:000.0} KM  VI {v.Velocity.Length():00000}");
                    L($" VREL {surface.Length():00000}  HDOT {surface.Dot(v.Position.Normalized()):+0000;-0000}");
                    L($" Q {v.DynamicPressure / 47.88:000} PSF  MACH {v.Mach:00.00}");
                    L($" ALPHA {pitch:+00.0;-00.0}  ROLL {roll:+000;-000}");
                    L($" HA {ha:0000}  HP {hp:0000} NM");
                }
                break;
        }
        if (k.Message.Length > 0)
            p.Text(6f, S - 60f, k.Message, 14f, Yellow);
        p.Text(6f, S - 42f, k.Scratch, 15f, White);
        if ((_t * 1.6) % 1.0 < 0.55)
            p.Box(7f + k.Scratch.Length * 7.4f, S - 27f, 8f, 2.5f, White, filled: true);
    }

    private static double PropFraction(Vessel v)
    {
        var tanks = v.Parts.SelectMany(q => q.Modules).OfType<TankModule>().ToList();
        var cap = tanks.Sum(t => t.Capacity);
        return cap > 0 ? tanks.Sum(t => t.Amount) / cap : 0.0;
    }

    // ------------------------------------------------------------------ CCTV

    /// <summary>Moniteur de caméra de soute (A3) : image grise, réticule, état des portes.</summary>
    private static void Cctv(Page p, Apoapsis.Game.Game game)
    {
        var v = game.Vessel;
        var shade = (byte)(40 + 80 * Math.Clamp(v.BayDoors, 0.0, 1.0));
        p.Box(0f, 0f, S, S, new ImColor8(shade, shade, shade, 255), filled: true);
        // Neige de la caméra : grains fixes par image (24 par seconde), bande qui défile.
        var frame = (uint)(_t * 24.0);
        for (var i = 0; i < 54; i++)
        {
            var h = frame * 2654435761u + (uint)i * 2246822519u;
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            var gx = (h & 0x7FF) / 2048f * S;
            var gy = ((h >> 11) & 0x7FF) / 2048f * S;
            var g = (byte)(70 + (h >> 22 & 0x9F));
            p.Box(gx, gy, 2.5f, 1.8f, new ImColor8(g, g, g, 120), filled: true);
        }
        var band = (float)((_t * 120.0) % (S + 60.0)) - 30f;
        p.Box(0f, band, S, 12f, new ImColor8(255, 255, 255, 8), filled: true);
        p.Line(S * 0.5f - 30f, S * 0.5f, S * 0.5f + 30f, S * 0.5f, White, 1f);
        p.Line(S * 0.5f, S * 0.5f - 30f, S * 0.5f, S * 0.5f + 30f, White, 1f);
        p.Text(8f, 8f, "CAM A   PL BAY FWD", 14f, White);
        p.Text(8f, S - 24f, $"PLBD {v.BayDoors * 100:0} %   {Met(game)}", 13f, White);
    }
}
