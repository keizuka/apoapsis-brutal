using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Intérieur 3D d'un poste de pilotage (IVA), port de <c>cockpit_builder.gd</c> :
/// coque conique intérieure percée de hublots (avec embrasures), plancher,
/// plafond percé, couchettes, planche de bord — dont la face reçoit la toile
/// ImGui des instruments — et console avec la manette des gaz.
///
/// Repère de la pièce : Y = axe, avant = −Z. Le maillage est construit une fois
/// en mètres dans ce repère, puis ramené chaque frame relatif à la caméra.
/// </summary>
public sealed class CockpitInterior
{
    private const int Segments = 72; // 5° par segment
    private const int Rings = 20;
    private const double Wall = 0.1;

    /// <summary>Taille de la planche de bord (m) : la toile fait 1 600 px/m.</summary>
    public const double PanelWidth = 1.12;
    public const double PanelHeight = 0.74;

    /// <summary>Coin haut-gauche de la toile dans son propre contexte ImGui.</summary>
    public static readonly (float X, float Y) CanvasOrigin = (0f, 0f);

    private readonly List<(DVec3 P, DVec3 N, float U, float V, uint C)> _vertices = [];
    private readonly List<int> _indices = [];
    private int _staticVertexCount;
    private int _staticIndexCount;
    private readonly List<(DVec3 A, DVec3 B, DVec3 C, DVec3 D)> _glass = [];

    /// <summary>Le curseur survole la poignée de la manette (surbrillance).</summary>
    public bool ThrottleHot { get; set; }

    public CockpitInterior(Part part, CockpitModule config)
    {
        Part = part;
        Config = config;
        Build();
    }

    public Part Part { get; }

    public CockpitModule Config { get; }

    /// <summary>Œil et base du regard au repos (repère de la pièce) : X droite, Y tête, Z arrière.</summary>
    public DVec3 Eye { get; private set; }
    public (DVec3 X, DVec3 Y, DVec3 Z) Look { get; private set; }

    /// <summary>Planche : centre et axes (X droite, Y haut, Z vers le pilote), repère de la pièce.</summary>
    public DVec3 PanelCenter { get; private set; }
    public (DVec3 X, DVec3 Y, DVec3 Z) PanelAxes { get; private set; }

    private DVec3 _consoleCenter;
    private (DVec3 X, DVec3 Y, DVec3 Z) _consoleAxes;

    // ------------------------------------------------------------------ construction

    private void Build()
    {
        var c = Config;
        var h = Part.Height;
        var rb = Part.Radius;
        var rt = Part.RadiusTop;
        var y0 = -h / 2.0 + 0.15;
        var y1 = h / 2.0 - 0.05;
        double RAt(double y) => rb + (rt - rb) * ((y + h / 2.0) / h) - Wall;

        var shell = Rgb(0.62, 0.6, 0.55);
        var frame = Rgb(0.12, 0.12, 0.13);
        Shell(RAt, y0, y1, shell, frame);
        Disc(y0, RAt(y0), 0.0, up: true, Rgb(0.3, 0.3, 0.32));
        Disc(y1, RAt(y1), c.TopWindow, up: false, shell);

        // Œil et repère du regard (Godot : Basis.looking_at(D, U) → −Z = regard).
        Eye = c.Eye;
        var d = c.Look.Normalized();
        var z = -d;
        var x = c.Up.Cross(z).Normalized();
        var yv = z.Cross(x);
        Look = (x, yv, z);

        for (var i = 0; i < c.Seats; i++)
            Seat(Eye + x * ((i - (c.Seats - 1) / 2.0) * 0.62));

        // Planche de bord, 0,72 m devant l'œil, face au pilote.
        PanelCenter = Eye + d * 0.72;
        var pz = -d;
        var py = (c.Up - pz * c.Up.Dot(pz)).Normalized();
        PanelAxes = (py.Cross(pz), py, pz);
        Box(PanelCenter - pz * 0.025, PanelAxes, new DVec3(PanelWidth, PanelHeight, 0.05), Rgb(0.2, 0.21, 0.23));
        PanelFace();

        // Console de droite (manette des gaz).
        _consoleCenter = Eye + x * 0.36 - yv * 0.12 + z * 0.18;
        var cz = (Eye + yv * 0.1 - _consoleCenter).Normalized();
        var cy = (d - cz * d.Dot(cz)).Normalized();
        _consoleAxes = (cy.Cross(cz), cy, cz);
        Box(_consoleCenter, _consoleAxes, new DVec3(0.16, 0.3, 0.04), Rgb(0.18, 0.19, 0.2));

        // Lampes de cabine (vitres émissives).
        var lamp = MeshVertex.Rgba(1f, 0.9f, 0.72f, 0f);
        Box(Eye + yv * 0.5 + z * 0.1, Look, new DVec3(0.12, 0.03, 0.12), lamp);
        Box(PanelCenter + yv * 0.42 - d * 0.05, Look, new DVec3(0.3, 0.03, 0.06), lamp);

        _staticVertexCount = _vertices.Count;
        _staticIndexCount = _indices.Count;
    }

    /// <summary>Coque intérieure : faces vers l'axe, hublots troués avec embrasure.</summary>
    private void Shell(Func<double, double> rAt, double y0, double y1, uint color, uint frame)
    {
        bool IsWindow(int i, int j)
        {
            if (i < 0 || i >= Rings)
                return false;
            var a = ((360.0 * (j + 0.5) / Segments + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
            foreach (var w in Config.Windows)
                if (Math.Abs(a - w.Angle) <= w.HalfWidth && i >= w.RingLow && i < w.RingHigh)
                    return true;
            return false;
        }

        DVec3 Pt(int i, int j, double outward = 0.0)
        {
            var y = y0 + (y1 - y0) * i / Rings;
            var a = 2.0 * Math.PI * j / Segments;
            var r = rAt(y) + outward;
            return new DVec3(Math.Sin(a) * r, y, -Math.Cos(a) * r); // 0 = avant (−Z)
        }

        for (var i = 0; i < Rings; i++)
        {
            for (var j = 0; j < Segments; j++)
            {
                var a = Pt(i, j);
                var b = Pt(i, j + 1);
                var c2 = Pt(i + 1, j + 1);
                var d = Pt(i + 1, j);
                if (IsWindow(i, j))
                {
                    // Vitre au ras extérieur de l'embrasure.
                    _glass.Add((Pt(i, j, Wall), Pt(i + 1, j, Wall), Pt(i + 1, j + 1, Wall), Pt(i, j + 1, Wall)));
                    // Embrasure : relie le bord intérieur à l'extérieur là où le voisin est plein.
                    if (!IsWindow(i - 1, j)) Quad(a, b, Pt(i, j + 1, Wall), Pt(i, j, Wall), frame);
                    if (!IsWindow(i + 1, j)) Quad(d, Pt(i + 1, j, Wall), Pt(i + 1, j + 1, Wall), c2, frame);
                    if (!IsWindow(i, j - 1)) Quad(a, Pt(i, j, Wall), Pt(i + 1, j, Wall), d, frame);
                    if (!IsWindow(i, j + 1)) Quad(b, c2, Pt(i + 1, j + 1, Wall), Pt(i, j + 1, Wall), frame);
                    continue;
                }
                Quad(a, d, c2, b, color);
            }
        }
    }

    /// <summary>Disque horizontal (trou central facultatif).</summary>
    private void Disc(double y, double r, double hole, bool up, uint color)
    {
        for (var j = 0; j < Segments; j++)
        {
            var a0 = 2.0 * Math.PI * j / Segments;
            var a1 = 2.0 * Math.PI * (j + 1) / Segments;
            var o0 = new DVec3(Math.Sin(a0) * r, y, -Math.Cos(a0) * r);
            var o1 = new DVec3(Math.Sin(a1) * r, y, -Math.Cos(a1) * r);
            var i0 = new DVec3(Math.Sin(a0) * hole, y, -Math.Cos(a0) * hole);
            var i1 = new DVec3(Math.Sin(a1) * hole, y, -Math.Cos(a1) * hole);
            if (up)
                Quad(i0, i1, o1, o0, color);
            else
                Quad(i0, o0, o1, i1, color);
        }
    }

    /// <summary>Couchette inclinée : le pilote est allongé, regard selon −Z du repère Look.</summary>
    private void Seat(DVec3 eye)
    {
        var (x, y, z) = Look;
        var cloth = Rgb(0.32, 0.36, 0.42);
        var metal = Rgb(0.5, 0.5, 0.52);
        Box(eye + y * -0.45 + z * 0.2, Look, new DVec3(0.52, 1.0, 0.07), cloth);   // dossier
        Box(eye + y * 0.12 + z * 0.2, Look, new DVec3(0.3, 0.25, 0.1), cloth);     // appui-tête

        // Jambes relevées : boîte tournée de −0,9 rad autour de X.
        var (s, c) = Math.SinCos(-0.9);
        var legs = (x, y * c + z * s, -y * s + z * c);
        Box(eye + y * -1.0 + z * -0.05, legs, new DVec3(0.5, 0.06, 0.5), cloth);
        foreach (var side in new[] { -0.27, 0.27 })
            Box(eye + x * side + y * -0.4 + z * 0.26, Look, new DVec3(0.03, 1.3, 0.04), metal);
    }

    /// <summary>Face de la planche : quadrilatère texturé par la toile (UV 0..1, v vers le bas).</summary>
    private void PanelFace()
    {
        var (x, y, z) = PanelAxes;
        var c = PanelCenter + z * 0.002;
        var hx = x * (PanelWidth * 0.5);
        var hy = y * (PanelHeight * 0.5);
        var start = _vertices.Count;
        var white = MeshVertex.Rgba(1f, 1f, 1f);
        _vertices.Add((c - hx + hy, z, 0f, 0f, white));
        _vertices.Add((c + hx + hy, z, 1f, 0f, white));
        _vertices.Add((c + hx - hy, z, 1f, 1f, white));
        _vertices.Add((c - hx - hy, z, 0f, 1f, white));
        _indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
    }

    private void Box(DVec3 center, (DVec3 X, DVec3 Y, DVec3 Z) axes, DVec3 size, uint color)
    {
        var (ax, ay, az) = axes;
        var h = size * 0.5;
        DVec3 P(double sx, double sy, double sz) => center + ax * (sx * h.X) + ay * (sy * h.Y) + az * (sz * h.Z);
        Quad(P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), color);       // +Z
        Quad(P(1, -1, -1), P(-1, -1, -1), P(-1, 1, -1), P(1, 1, -1), color);   // −Z
        Quad(P(1, -1, 1), P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), color);       // +X
        Quad(P(-1, -1, -1), P(-1, -1, 1), P(-1, 1, 1), P(-1, 1, -1), color);   // −X
        Quad(P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), P(-1, 1, -1), color);       // +Y
        Quad(P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1), color);   // −Y
    }

    /// <summary>Quadrilatère ; <paramref name="flag"/> −2 marque une vitre (transparente).</summary>
    private void Quad(DVec3 a, DVec3 b, DVec3 c, DVec3 d, uint color, float flag = -1f)
    {
        var n = (b - a).Cross(c - a);
        n = n.LengthSquared() > 1e-18 ? n.Normalized() : DVec3.UnitY;
        var start = _vertices.Count;
        _vertices.Add((a, n, flag, flag, color));
        _vertices.Add((b, n, flag, flag, color));
        _vertices.Add((c, n, flag, flag, color));
        _vertices.Add((d, n, flag, flag, color));
        _indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
    }

    private static uint Rgb(double r, double g, double b) => MeshVertex.Rgba((float)r, (float)g, (float)b);

    // ------------------------------------------------------------------ par frame

    /// <summary>Pièce → repère racine (position et rotation).</summary>
    private (DVec3 Origin, DQuat Rotation) PartToWorld(Vessel vessel, DVec3 vesselAbs) =>
        (vesselAbs + vessel.Attitude.Rotate(Part.Position - vessel.CenterOfMassLocal), vessel.Attitude * Part.Rotation);

    /// <summary>
    /// Caméra à l'œil du pilote, tête tournée de <paramref name="yaw"/> (gauche/droite)
    /// et <paramref name="pitch"/> (haut/bas) autour du regard au repos.
    /// </summary>
    public void CameraBasis(Vessel vessel, DVec3 vesselAbs, double yaw, double pitch,
        out DVec3 position, out DVec3 forward, out DVec3 up)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var (x, y, z) = Look;
        var head = DQuat.FromAxisAngle(y, yaw) * DQuat.FromAxisAngle(x, pitch);
        position = origin + q.Rotate(Eye);
        forward = q.Rotate(head.Rotate(-z)).Normalized();
        up = q.Rotate(head.Rotate(y)).Normalized();
    }

    /// <summary>Ajoute l'intérieur à la scène (mètres relatifs à la caméra) ; manette selon la poussée.</summary>
    public void Fill(SceneView scene, Vessel vessel, DVec3 vesselAbs, DVec3 camPos)
    {
        // Partie dynamique : la poignée de la manette suit la poussée.
        _vertices.RemoveRange(_staticVertexCount, _vertices.Count - _staticVertexCount);
        _indices.RemoveRange(_staticIndexCount, _indices.Count - _staticIndexCount);
        var (cx, cy, cz) = _consoleAxes;
        var travel = (vessel.Throttle - 0.5) * ThrottleTravel;
        Box(_consoleCenter + cy * travel + cz * 0.05, _consoleAxes, new DVec3(0.07, 0.035, 0.09),
            ThrottleHot ? Rgb(1.0, 0.45, 0.3) : Rgb(0.75, 0.2, 0.15));
        Box(_consoleCenter + cz * 0.022, _consoleAxes, new DVec3(0.02, 0.26, 0.004), Rgb(0.05, 0.05, 0.05));

        // Vitres en dernier : le renderer les dessine à part, avec mélange.
        var glassStart = _indices.Count;
        foreach (var (a, b, c2, d) in _glass)
            Quad(a, b, c2, d, MeshVertex.Rgba(1f, 1f, 1f), flag: -2f);

        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var rel = origin - camPos;
        var n = Math.Min(_vertices.Count, SceneView.MaxCockpitVertices);
        for (var i = 0; i < n; i++)
        {
            var (p, normal, u, v, color) = _vertices[i];
            var w = rel + q.Rotate(p);
            var nw = q.Rotate(normal);
            scene.CockpitVertices[i] = new CockpitVertex
            {
                X = (float)w.X, Y = (float)w.Y, Z = (float)w.Z,
                Nx = (float)nw.X, Ny = (float)nw.Y, Nz = (float)nw.Z,
                U = u, V = v,
                Color = color,
            };
        }
        scene.CockpitVertexCount = n;

        var m = 0;
        foreach (var index in _indices)
        {
            if (m >= SceneView.MaxCockpitIndices)
                break;
            if (index < n)
                scene.CockpitIndices[m++] = (uint)index;
        }
        scene.CockpitIndexCount = m - m % 3;
        scene.CockpitGlassStart = Math.Min(glassStart, scene.CockpitIndexCount);
        scene.CanvasOrigin = CanvasOrigin;
    }

    /// <summary>Course de la poignée des gaz (m) de 0 à 100 %.</summary>
    public const double ThrottleTravel = 0.24;

    /// <summary>
    /// Position des gaz (0..1, non bornée) sous un rayon, dans le plan de la poignée,
    /// et si le rayon touche la poignée elle-même ; null s'il manque la console.
    /// </summary>
    public (double Throttle, bool OnHandle)? ThrottleAt(Vessel vessel, DVec3 vesselAbs, DVec3 rayOrigin, DVec3 rayDirection)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var (ax, ay, az) = _consoleAxes;
        var nx = q.Rotate(ax);
        var ny = q.Rotate(ay);
        var nz = q.Rotate(az);
        var center = origin + q.Rotate(_consoleCenter + az * 0.05);

        var denom = rayDirection.Dot(nz);
        if (Math.Abs(denom) < 1e-9)
            return null;
        var t = (center - rayOrigin).Dot(nz) / denom;
        if (t <= 0.0 || t > 2.0)
            return null;

        var hit = rayOrigin + rayDirection * t - center;
        var x = hit.Dot(nx);
        var y = hit.Dot(ny);
        var throttle = y / ThrottleTravel + 0.5;
        var handle = (vessel.Throttle - 0.5) * ThrottleTravel;
        var onHandle = Math.Abs(x) < 0.06 && Math.Abs(y - handle) < 0.04;
        return (throttle, onHandle);
    }

    /// <summary>
    /// Pixel de la toile visé par un rayon (origine et direction, repère racine),
    /// ou null s'il manque la planche.
    /// </summary>
    public (float X, float Y)? PanelPixel(Vessel vessel, DVec3 vesselAbs, DVec3 rayOrigin, DVec3 rayDirection)
    {
        var (origin, q) = PartToWorld(vessel, vesselAbs);
        var center = origin + q.Rotate(PanelCenter);
        var (ax, ay, az) = PanelAxes;
        var nx = q.Rotate(ax);
        var ny = q.Rotate(ay);
        var nz = q.Rotate(az);

        var denom = rayDirection.Dot(nz);
        if (Math.Abs(denom) < 1e-9)
            return null;
        var t = (center - rayOrigin).Dot(nz) / denom;
        if (t <= 0.0)
            return null;

        var hit = rayOrigin + rayDirection * t - center;
        var u = hit.Dot(nx) / PanelWidth + 0.5;
        var v = 0.5 - hit.Dot(ny) / PanelHeight;
        if (u < 0.0 || u > 1.0 || v < 0.0 || v > 1.0)
            return null;
        return ((float)(u * SceneView.CanvasWidth), (float)(v * SceneView.CanvasHeight));
    }
}
