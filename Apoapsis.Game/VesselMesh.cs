using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Maillage d'un vaisseau à partir de ses pièces, reconstruit chaque frame en km
/// relatifs à la caméra : troncs de cône (réservoirs, moteurs, coiffes) et boîtes
/// (ailes, structures), aux couleurs du catalogue, plus une flamme émissive sous
/// chaque moteur qui pousse.
///
/// Repère : <see cref="Part.Position"/> est le centre de la pièce dans le repère
/// du vaisseau (axe +Y = nez) ; le vaisseau est placé à son centre de masse.
/// </summary>
public static class VesselMesh
{
    private const int Segments = 20;

    /// <summary>Ajoute <paramref name="vessel"/> à la scène ; <paramref name="vesselAbs"/> est son centre de masse.</summary>
    public static void Append(Vessel vessel, DVec3 vesselAbs, DVec3 camPos, SceneView scene)
    {
        var origin = vesselAbs - camPos;
        var com = vessel.CenterOfMassLocal;
        var thrusting = vessel.ActiveEngines.Select(e => e.Part).ToHashSet();

        foreach (var part in vessel.Parts)
        {
            var q = vessel.Attitude * part.Rotation;
            var center = origin + vessel.Attitude.Rotate(part.Position - com);
            var color = PartColor(part);

            if (part.Shape is "box" or "wing")
                AddBox(scene, center, q, part.SizeX, part.SizeY, part.SizeZ, color);
            else
                AddFrustum(scene, center, q, part.Radius, part.RadiusTop, part.Height, color);

            // Flamme : cône orange sous la tuyère, longueur selon la poussée.
            if (thrusting.Contains(part) && part.Module<EngineModule>() is { } engine)
            {
                var power = engine.Solid ? 1.0 : vessel.Throttle;
                if (power <= 0.01)
                    continue;
                var length = part.Height * (1.2 + 2.5 * power);
                var flameCenter = center + q.Rotate(new DVec3(0.0, -(part.Height + length) * 0.5, 0.0));
                var flame = MeshVertex.Rgba(1f, 0.62f + 0.2f * (float)power, 0.25f, 0f);
                AddFrustum(scene, flameCenter, q, 0.05, part.Radius * 0.8, length, flame);
            }
        }
    }

    /// <summary>
    /// Couleur de la pièce ; chauffée au-delà de 700 K, elle rougeoie (émissive
    /// au-delà de 40 % du chemin vers sa température limite) : la rentrée se voit.
    /// </summary>
    private static uint PartColor(Part part)
    {
        var glow = Math.Clamp((part.Temperature - 700.0) / Math.Max(part.MaxTemp - 700.0, 100.0), 0.0, 1.0);
        if (glow <= 0.0)
            return MeshVertex.Rgba(part.Cr, part.Cg, part.Cb);

        var hot = (R: 1f, G: 0.35f + 0.45f * (float)glow, B: 0.1f + 0.3f * (float)glow);
        var t = (float)Math.Min(glow * 1.5, 1.0);
        return MeshVertex.Rgba(
            part.Cr + (hot.R - part.Cr) * t,
            part.Cg + (hot.G - part.Cg) * t,
            part.Cb + (hot.B - part.Cb) * t,
            glow > 0.4 ? 0f : 1f);
    }

    /// <summary>Tronc de cône d'axe local +Y, rayons bas/haut, fermé aux deux bouts.</summary>
    private static void AddFrustum(SceneView scene, DVec3 center, DQuat q, double rBottom, double rTop, double height, uint color)
    {
        if (scene.MeshVertexCount + Segments * 4 + 2 > SceneView.MaxMeshVertices
            || scene.MeshIndexCount + Segments * 12 > SceneView.MaxMeshIndices)
            return;

        var h = height * 0.5;
        var slope = (rBottom - rTop) / Math.Max(height, 1e-6); // normale inclinée des flancs

        // Flancs : deux anneaux (normales lissées).
        var side = scene.MeshVertexCount;
        for (var i = 0; i < Segments; i++)
        {
            var a = i * 2.0 * Math.PI / Segments;
            var (s, c) = Math.SinCos(a);
            var normal = new DVec3(c, slope, s).Normalized();
            Add(scene, center, q, new DVec3(c * rBottom, -h, s * rBottom), normal, color);
            Add(scene, center, q, new DVec3(c * rTop, h, s * rTop), normal, color);
        }
        for (var i = 0; i < Segments; i++)
        {
            var j = (i + 1) % Segments;
            Tri(scene, side + i * 2, side + j * 2, side + i * 2 + 1);
            Tri(scene, side + i * 2 + 1, side + j * 2, side + j * 2 + 1);
        }

        // Fonds plats.
        Cap(scene, center, q, rBottom, -h, -1.0, color);
        Cap(scene, center, q, rTop, h, 1.0, color);
    }

    private static void Cap(SceneView scene, DVec3 center, DQuat q, double radius, double y, double sign, uint color)
    {
        if (radius < 1e-3)
            return;

        var normal = new DVec3(0.0, sign, 0.0);
        var hub = scene.MeshVertexCount;
        Add(scene, center, q, new DVec3(0.0, y, 0.0), normal, color);
        for (var i = 0; i < Segments; i++)
        {
            var (s, c) = Math.SinCos(i * 2.0 * Math.PI / Segments);
            Add(scene, center, q, new DVec3(c * radius, y, s * radius), normal, color);
        }
        for (var i = 0; i < Segments; i++)
            Tri(scene, hub, hub + 1 + i, hub + 1 + (i + 1) % Segments);
    }

    private static void AddBox(SceneView scene, DVec3 center, DQuat q, double sx, double sy, double sz, uint color)
    {
        if (scene.MeshVertexCount + 24 > SceneView.MaxMeshVertices || scene.MeshIndexCount + 36 > SceneView.MaxMeshIndices)
            return;

        var half = new DVec3(sx * 0.5, sy * 0.5, sz * 0.5);
        for (var axis = 0; axis < 3; axis++)
        {
            for (var sign = -1; sign <= 1; sign += 2)
            {
                // Face perpendiculaire à « axis », côté « sign » : 4 coins.
                var u = (axis + 1) % 3;
                var v = (axis + 2) % 3;
                var normal = Axis(axis) * sign;
                var start = scene.MeshVertexCount;
                for (var k = 0; k < 4; k++)
                {
                    var cu = (k & 1) == 0 ? -1.0 : 1.0;
                    var cv = (k & 2) == 0 ? -1.0 : 1.0;
                    var p = Axis(axis) * (sign * half[axis]) + Axis(u) * (cu * half[u]) + Axis(v) * (cv * half[v]);
                    Add(scene, center, q, p, normal, color);
                }
                Tri(scene, start, start + 1, start + 3);
                Tri(scene, start, start + 3, start + 2);
            }
        }
    }

    private static DVec3 Axis(int i) => i switch { 0 => DVec3.UnitX, 1 => DVec3.UnitY, _ => DVec3.UnitZ };

    private static void Add(SceneView scene, DVec3 center, DQuat q, DVec3 local, DVec3 normal, uint color)
    {
        const double km = 1.0 / 1000.0;
        var p = (center + q.Rotate(local)) * km;
        var n = q.Rotate(normal);
        scene.MeshVertices[scene.MeshVertexCount++] = new MeshVertex
        {
            X = (float)p.X, Y = (float)p.Y, Z = (float)p.Z,
            Nx = (float)n.X, Ny = (float)n.Y, Nz = (float)n.Z,
            Color = color,
        };
    }

    private static void Tri(SceneView scene, int a, int b, int c)
    {
        scene.MeshIndices[scene.MeshIndexCount++] = (uint)a;
        scene.MeshIndices[scene.MeshIndexCount++] = (uint)b;
        scene.MeshIndices[scene.MeshIndexCount++] = (uint)c;
    }
}
