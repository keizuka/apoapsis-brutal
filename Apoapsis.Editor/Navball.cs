using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Boule de navigation (comme KSP) : sphère céleste locale (ciel au-dessus de
/// l'horizon, sol en dessous) vue depuis le vaisseau, le nez au centre et le dos
/// en haut. Chaque direction du monde est projetée orthographiquement sur
/// l'hémisphère visible : écran = (d·droite, d·dos). Parallèles tous les 10°,
/// méridiens de cap tous les 30°, marqueurs prograde/rétrograde (surface ou
/// orbite), normal, radial, cible et nœud de manœuvre.
/// </summary>
public static class Navball
{
    private static readonly (byte R, byte G, byte B) SkyHigh = (28, 78, 150);
    private static readonly (byte R, byte G, byte B) SkyLow = (74, 142, 214);
    private static readonly (byte R, byte G, byte B) GroundHigh = (168, 112, 58);
    private static readonly (byte R, byte G, byte B) GroundLow = (92, 58, 30);
    private static readonly ImColor8 Grid = new(235, 240, 248, 120);
    private static readonly ImColor8 Horizon = new(250, 250, 250, 255);
    private static readonly ImColor8 Rim = new(120, 140, 160, 255);
    private static readonly ImColor8 Prograde = new(225, 230, 60, 255);
    private static readonly ImColor8 NormalColor = new(200, 90, 230, 255);
    private static readonly ImColor8 RadialColor = new(80, 200, 235, 255);
    private static readonly ImColor8 TargetColor = new(240, 60, 200, 255);
    private static readonly ImColor8 NodeColor = new(60, 140, 255, 255);
    private static readonly ImColor8 Aircraft = new(255, 160, 30, 255);
    private static readonly ImColor8 NorthColor = new(255, 80, 70, 255);

    /// <summary>Repère horizontal local : nord, est, zénith (pôle du corps selon +Y).</summary>
    public static (DVec3 North, DVec3 East, DVec3 Up) LocalFrame(Vessel v)
    {
        var up = v.Position.Normalized();
        var east = DVec3.UnitY.Cross(up);
        east = east.LengthSquared() > 1e-12 ? east.Normalized() : DVec3.UnitZ * -1.0;
        return (up.Cross(east), east, up);
    }

    /// <summary>Vitesse affichée : surface dans l'atmosphère (ou près du sol), orbitale sinon.</summary>
    public static (DVec3 Velocity, bool Surface) DisplayVelocity(Vessel v)
    {
        var altitude = v.Position.Length() - v.RefBody.Radius;
        var surface = altitude < v.RefBody.WarpFloor();
        return (surface ? v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position) : v.Velocity, surface);
    }

    /// <summary>Cap (0–360°, depuis le nord vers l'est), assiette et roulis en degrés.</summary>
    public static (double Heading, double Pitch, double Roll) Angles(Vessel v)
    {
        var (north, east, up) = LocalFrame(v);
        var nose = v.Attitude.Rotate(DVec3.UnitY);
        var top = v.Attitude.Rotate(DVec3.UnitZ);
        var pitch = Math.Asin(Math.Clamp(nose.Dot(up), -1.0, 1.0));

        // Nez presque vertical : le cap suit le ventre (direction vers laquelle on basculerait).
        var reference = Math.Abs(nose.Dot(up)) > 0.995 ? -top * Math.Sign(nose.Dot(up)) : nose;
        var heading = Math.Atan2(reference.Dot(east), reference.Dot(north));
        if (heading < 0.0)
            heading += 2.0 * Math.PI;

        // Roulis : angle du zénith projeté dans le plan ⟂ au nez, mesuré depuis le dos.
        var pu = up - nose * up.Dot(nose);
        var roll = 0.0;
        if (pu.LengthSquared() > 1e-9)
        {
            var right = v.Attitude.Rotate(DVec3.UnitX);
            roll = Math.Atan2(pu.Dot(right), pu.Dot(top));
        }
        const double deg = 180.0 / Math.PI;
        return (heading * deg, pitch * deg, roll * deg);
    }

    public static void Draw(ImDrawListPtr dl, Vessel v, Vessel? target, float2 c, float r)
    {
        var right = v.Attitude.Rotate(DVec3.UnitX);
        var nose = v.Attitude.Rotate(DVec3.UnitY);
        var top = v.Attitude.Rotate(DVec3.UnitZ);
        var (north, east, up) = LocalFrame(v);

        DVec3 Dir(double latDeg, double lonDeg)
        {
            var lat = latDeg * Math.PI / 180.0;
            var lon = lonDeg * Math.PI / 180.0;
            return up * Math.Sin(lat) + (north * Math.Cos(lon) + east * Math.Sin(lon)) * Math.Cos(lat);
        }

        // Projection ; une direction cachée est repoussée sur le bord (limbe).
        float2 Project(DVec3 d, out bool visible)
        {
            var x = d.Dot(right);
            var y = d.Dot(top);
            visible = d.Dot(nose) >= 0.0;
            if (!visible)
            {
                var l = Math.Sqrt(x * x + y * y);
                if (l > 1e-9)
                    (x, y) = (x / l, y / l);
            }
            return new float2((float)(c.X + x * r), (float)(c.Y - y * r));
        }

        dl.AddCircleFilled(c, r, new ImColor8(GroundLow.R, GroundLow.G, GroundLow.B, 255), 96);

        // Remplissage par cellules de 5° ; teinte selon la latitude.
        const int step = 5;
        for (var lat = -90; lat < 90; lat += step)
        {
            var t = Math.Abs(lat + step * 0.5) / 90.0;
            var color = lat >= 0 ? Mix(SkyLow, SkyHigh, t) : Mix(GroundHigh, GroundLow, t);
            for (var lon = 0; lon < 360; lon += step)
            {
                var a = Project(Dir(lat, lon), out var va);
                var b = Project(Dir(lat, lon + step), out var vb);
                var cc = Project(Dir(lat + step, lon + step), out var vc);
                var d = Project(Dir(lat + step, lon), out var vd);
                if (va || vb || vc || vd)
                    dl.AddQuadFilled(a, b, cc, d, color);
            }
        }

        // Parallèles d'assiette tous les 10°, plus marqués tous les 30°.
        for (var lat = -80; lat <= 80; lat += 10)
            Curve(dl, lon => Dir(lat, lon), Project, 0.0, 360.0, 96,
                lat == 0 ? Horizon : Grid, lat == 0 ? 2.2f : lat % 30 == 0 ? 1.3f : 0.7f);

        // Méridiens de cap tous les 30°.
        for (var lon = 0; lon < 360; lon += 30)
            Curve(dl, lat => Dir(lat, lon), Project, -90.0, 90.0, 48, Grid, lon % 90 == 0 ? 1.3f : 0.7f);

        // Étiquettes : cap le long de l'horizon, assiette le long du méridien face au nez.
        var font = Math.Max(11f, r * 0.085f);
        string[] cardinal = ["N", "3", "6", "E", "12", "15", "S", "21", "24", "W", "30", "33"];
        for (var i = 0; i < 12; i++)
            Label(dl, Dir(3.0, i * 30.0), Project, nose, cardinal[i], font, Horizon);

        // Points cardinaux le long des méridiens près du zénith et du nadir : lisibles
        // fusée à la verticale, quand l'horizon est rejeté sur le bord de la boule.
        string[] letters = ["N", "E", "S", "W"];
        for (var i = 0; i < 4; i++)
            foreach (var lat in (int[])[65, -65])
                Label(dl, Dir(lat, i * 90.0), Project, nose, letters[i], font * 1.15f, i == 0 ? NorthColor : Horizon);

        var noseLon = Math.Atan2(nose.Dot(east), nose.Dot(north)) * 180.0 / Math.PI;
        foreach (var lat in (int[])[-60, -30, 30, 60])
            Label(dl, Dir(lat, noseLon + 6.0), Project, nose, $"{lat}", font * 0.85f, Grid);

        // Marqueurs.
        var (velocity, _) = DisplayVelocity(v);
        var markerSize = Math.Max(6f, r * 0.07f);
        if (velocity.LengthSquared() > 0.01)
        {
            var pro = velocity.Normalized();
            Marker(dl, pro, Project, MarkerKind.Prograde, markerSize, Prograde);
            Marker(dl, -pro, Project, MarkerKind.Retrograde, markerSize, Prograde);

            var orbitNormal = v.Position.Cross(v.Velocity);
            if (orbitNormal.LengthSquared() > 1e-6)
            {
                var n = orbitNormal.Normalized();
                var radial = v.Velocity.Normalized().Cross(n).Normalized();
                Marker(dl, n, Project, MarkerKind.Normal, markerSize, NormalColor);
                Marker(dl, -n, Project, MarkerKind.AntiNormal, markerSize, NormalColor);
                Marker(dl, radial, Project, MarkerKind.RadialOut, markerSize, RadialColor);
                Marker(dl, -radial, Project, MarkerKind.RadialIn, markerSize, RadialColor);
            }
        }

        if (target is not null && target.RefBody == v.RefBody)
        {
            var toTarget = target.Position - v.Position;
            if (toTarget.LengthSquared() > 1e-6)
                Marker(dl, toTarget.Normalized(), Project, MarkerKind.Target, markerSize, TargetColor, clampToRim: true);
        }

        if (v.ManeuverTarget is { } burn && burn.LengthSquared() > 1e-12)
            Marker(dl, burn.Normalized(), Project, MarkerKind.Node, markerSize, NodeColor, clampToRim: true);

        dl.AddCircle(c, r, Rim, 96, 2f);

        // Rose des vents autour de la boule : direction de chaque cap vu depuis le nez.
        for (var i = 0; i < 12; i++)
        {
            var d = Dir(0.0, i * 30.0);
            var x = d.Dot(right);
            var y = d.Dot(top);
            var l = Math.Sqrt(x * x + y * y);
            if (l < 0.2)
                continue; // ce cap est droit devant ou derrière : pas de direction à l'écran
            var u = new float2((float)(x / l), (float)(-y / l));
            var isCardinal = i % 3 == 0;
            var tickColor = i == 0 ? NorthColor : isCardinal ? Horizon : Grid;
            dl.AddLine(c + u * (r + 2f), c + u * (r + (isCardinal ? 9f : 5f)), tickColor, isCardinal ? 2.5f : 1.5f);
            if (!isCardinal)
                continue;
            var size = font * (i == 0 ? 1.45f : 1.2f);
            var text = letters[i / 3];
            var p = c + u * (r + 9f + size * 0.75f);
            dl.AddText(ImGui.GetFont(), size, p - new float2(size * 0.28f, size * 0.5f), tickColor, text);
        }

        // Symbole fixe de l'appareil : le nez exact au centre.
        var w = r * 0.30f;
        dl.AddLine(new float2(c.X - w, c.Y), new float2(c.X - w * 0.35f, c.Y), Aircraft, 3f);
        dl.AddLine(new float2(c.X - w * 0.35f, c.Y), new float2(c.X - w * 0.18f, c.Y + w * 0.18f), Aircraft, 3f);
        dl.AddLine(new float2(c.X - w * 0.18f, c.Y + w * 0.18f), new float2(c.X, c.Y), Aircraft, 3f);
        dl.AddLine(new float2(c.X, c.Y), new float2(c.X + w * 0.18f, c.Y + w * 0.18f), Aircraft, 3f);
        dl.AddLine(new float2(c.X + w * 0.18f, c.Y + w * 0.18f), new float2(c.X + w * 0.35f, c.Y), Aircraft, 3f);
        dl.AddLine(new float2(c.X + w * 0.35f, c.Y), new float2(c.X + w, c.Y), Aircraft, 3f);
        dl.AddCircleFilled(c, 2.2f, Aircraft);
    }

    private delegate float2 Projector(DVec3 d, out bool visible);

    private enum MarkerKind { Prograde, Retrograde, Normal, AntiNormal, RadialOut, RadialIn, Target, Node }

    private static void Curve(ImDrawListPtr dl, Func<double, DVec3> at, Projector project,
        double from, double to, int segments, ImColor8 color, float thickness)
    {
        var prev = project(at(from), out var prevVisible);
        for (var i = 1; i <= segments; i++)
        {
            var p = project(at(from + (to - from) * i / segments), out var visible);
            if (visible && prevVisible)
                dl.AddLine(prev, p, color, thickness);
            (prev, prevVisible) = (p, visible);
        }
    }

    private static void Label(ImDrawListPtr dl, DVec3 d, Projector project, DVec3 nose, string text, float size, ImColor8 color)
    {
        // Pas d'étiquette rasante : illisible près du limbe.
        if (d.Dot(nose) < 0.25)
            return;
        var p = project(d, out _);
        var width = text.Length * size * 0.55f;
        dl.AddText(ImGui.GetFont(), size, p - new float2(width * 0.5f, size * 0.5f), color, text);
    }

    private static void Marker(ImDrawListPtr dl, DVec3 d, Projector project, MarkerKind kind, float s,
        ImColor8 color, bool clampToRim = false)
    {
        var p = project(d, out var visible);
        if (!visible && !clampToRim)
            return;
        if (!visible)
            dl.AddCircleFilled(p, s * 1.2f, new ImColor8(0, 0, 0, 150)); // derrière : sur le limbe, assombri

        switch (kind)
        {
            case MarkerKind.Prograde:
                dl.AddCircle(p, s, color, 24, 2f);
                dl.AddCircleFilled(p, 1.8f, color);
                dl.AddLine(p + new float2(-s, 0f), p + new float2(-s * 1.7f, 0f), color, 2f);
                dl.AddLine(p + new float2(s, 0f), p + new float2(s * 1.7f, 0f), color, 2f);
                dl.AddLine(p + new float2(0f, -s), p + new float2(0f, -s * 1.7f), color, 2f);
                break;
            case MarkerKind.Retrograde:
                dl.AddCircle(p, s, color, 24, 2f);
                dl.AddLine(p + new float2(-s * 0.7f, -s * 0.7f), p + new float2(s * 0.7f, s * 0.7f), color, 2f);
                dl.AddLine(p + new float2(-s * 0.7f, s * 0.7f), p + new float2(s * 0.7f, -s * 0.7f), color, 2f);
                dl.AddLine(p + new float2(0f, -s), p + new float2(0f, -s * 1.7f), color, 2f);
                break;
            case MarkerKind.Normal:
            case MarkerKind.AntiNormal:
            {
                var k = kind == MarkerKind.Normal ? -1f : 1f;
                var a = p + new float2(0f, k * s);
                var b = p + new float2(-s * 0.87f, -k * s * 0.5f);
                var cc = p + new float2(s * 0.87f, -k * s * 0.5f);
                dl.AddTriangle(a, b, cc, color, 2f);
                if (kind == MarkerKind.Normal)
                    dl.AddCircleFilled(p, 1.8f, color);
                break;
            }
            case MarkerKind.RadialOut:
                dl.AddCircle(p, s * 0.8f, color, 24, 2f);
                dl.AddCircleFilled(p, 1.8f, color);
                for (var i = 0; i < 4; i++)
                {
                    var a = Math.PI * 0.25 + i * Math.PI * 0.5;
                    var u = new float2((float)Math.Cos(a), (float)Math.Sin(a));
                    dl.AddLine(p + u * s * 0.8f, p + u * s * 1.4f, color, 2f);
                }
                break;
            case MarkerKind.RadialIn:
                dl.AddCircle(p, s * 0.8f, color, 24, 2f);
                for (var i = 0; i < 4; i++)
                {
                    var a = Math.PI * 0.25 + i * Math.PI * 0.5;
                    var u = new float2((float)Math.Cos(a), (float)Math.Sin(a));
                    dl.AddLine(p + u * s * 0.25f, p + u * s * 0.8f, color, 2f);
                }
                break;
            case MarkerKind.Target:
                dl.AddCircle(p, s, color, 24, 2f);
                dl.AddCircleFilled(p, 2f, color);
                for (var i = 0; i < 3; i++)
                {
                    var a = -Math.PI * 0.5 + i * 2.0 * Math.PI / 3.0;
                    var u = new float2((float)Math.Cos(a), (float)Math.Sin(a));
                    dl.AddLine(p + u * s, p + u * s * 1.6f, color, 2f);
                }
                break;
            case MarkerKind.Node:
                dl.AddCircle(p, s, color, 24, 2.5f);
                dl.AddCircle(p, s * 0.45f, color, 16, 2f);
                break;
        }
    }

    private static ImColor8 Mix((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double t)
    {
        byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * Math.Clamp(t, 0.0, 1.0));
        return new ImColor8(L(a.R, b.R), L(a.G, b.G), L(a.B, b.B), 255);
    }
}
