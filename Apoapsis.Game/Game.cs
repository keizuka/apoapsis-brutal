using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// État de jeu : système solaire, vaisseau sur rails, accélération du temps.
/// La mise à jour est analytique (positions képlériennes à l'instant ut) : pas
/// besoin de pas fixe, et l'échelle 1 000 000× reste exacte.
/// </summary>
public sealed class Game
{
    public SolarSystem System { get; } = new();

    public Vessel Vessel { get; }

    // Scène réutilisée d'une frame à l'autre (pas d'allocation par frame).
    private readonly SceneView _scene = new();
    private bool _arraysReady;

    public Game()
    {
        // Démarrage en orbite basse terrestre circulaire, inclinaison 28,5° (KSC).
        var earth = System.GetBody("earth")!;
        Vessel = new Vessel
        {
            RefBody = earth,
            Orbit = Orbit.FromElements(earth.Mu, earth.Radius + 80e3, 0.0, 28.5 * Math.PI / 180.0, 0.0, 0.0, 0.0, 0.0),
        };
        System.Ut = 0.0;
        System.WarpIndex = 0;
    }

    /// <summary>Position absolue du vaisseau (repère de l'étoile racine).</summary>
    public DVec3 VesselPosition() =>
        System.AbsolutePosition(Vessel.RefBody, System.Ut) + Vessel.RelativePosition(System.Ut);

    /// <summary>Vitesse absolue du vaisseau.</summary>
    public DVec3 VesselVelocity() =>
        System.AbsoluteVelocity(Vessel.RefBody, System.Ut) + Vessel.RelativeVelocity(System.Ut);

    /// <summary>Avance le temps (warp rails) et gère les changements de sphère d'influence.</summary>
    public void Update(double dt)
    {
        System.Ut += dt * System.WarpRate();

        var newBody = System.SoiFor(Vessel.RefBody, Vessel.RelativePosition(System.Ut), System.Ut);
        if (newBody != Vessel.RefBody)
        {
            var old = Vessel.RefBody.Name;
            Vessel.ChangeSoi(System, newBody, System.Ut);
            Console.WriteLine($"[apoapsis] changement de SOI : {old} → {newBody.Name}");
        }
    }

    /// <summary>
    /// Remplit la vue de scène pour le rendu : tous les corps et le vaisseau en
    /// km relatifs à la caméra (soustraction en double, stockage en float), plus
    /// les lignes d'orbite (corps + vaisseau) en LineList.
    /// </summary>
    public SceneView BuildScene(DVec3 camPos, DVec3 camForward, DVec3 camUp, float tanFov, float aspect, float pixelAngle)
    {
        var scene = _scene;
        if (!_arraysReady)
        {
            scene.Bodies = new SceneBody[SceneView.MaxBodies];
            scene.Lines = new LineVertex[SceneView.MaxLineVertices];
            _arraysReady = true;
        }
        scene.Reset();

        scene.CamX = camPos.X; scene.CamY = camPos.Y; scene.CamZ = camPos.Z;
        scene.Fx = camForward.X; scene.Fy = camForward.Y; scene.Fz = camForward.Z;
        scene.Ux = camUp.X; scene.Uy = camUp.Y; scene.Uz = camUp.Z;
        scene.TanFov = tanFov;
        scene.Aspect = aspect;
        scene.PixelAngle = pixelAngle;
        scene.Time = (float)(System.Ut % 86400.0);

        var ut = System.Ut;
        var km = 1.0 / 1000.0;

        // — Corps célestes (le Soleil reste en tête : le shader lit le premier « étoile ») —
        foreach (var body in System.Bodies.Values)
        {
            var rel = (System.AbsolutePosition(body, ut) - camPos) * km;
            scene.Bodies[scene.BodyCount++] = new SceneBody
            {
                Px = (float)rel.X, Py = (float)rel.Y, Pz = (float)rel.Z,
                Radius = (float)(body.Radius * km),
                Cr = body.Color.X, Cg = body.Color.Y, Cb = body.Color.Z,
                IsStar = body.IsStar ? 1f : 0f,
            };
        }

        // — Vaisseau (sphère de 2 m, réduite à un point quand la caméra est loin) —
        var vrel = (VesselPosition() - camPos) * km;
        scene.Vx = (float)vrel.X; scene.Vy = (float)vrel.Y; scene.Vz = (float)vrel.Z;
        scene.VesselRadius = 0.002f;

        // — Lignes d'orbite : chaque corps autour de son parent, puis l'orbite du vaisseau —
        foreach (var body in System.Bodies.Values)
        {
            if (body.Orbit is null || body.Parent is null)
                continue;
            var parentAbs = System.AbsolutePosition(body.Parent, ut);
            var pts = body.Orbit.SamplePoints(128);
            var color = LineVertex.Rgb((byte)(body.Color.X * 140f), (byte)(body.Color.Y * 140f), (byte)(body.Color.Z * 140f));
            AddLineLoop(pts, parentAbs - camPos, color, scene);
        }

        var refAbs = System.AbsolutePosition(Vessel.RefBody, ut);
        var orbitPts = Vessel.Orbit.SamplePoints(256, Vessel.RefBody.Soi);
        AddLineLoop(orbitPts, refAbs - camPos, LineVertex.Rgb(50, 230, 90), scene);

        return scene;
    }

    /// <summary>Ajoute une polyligne (segments consécutifs) en LineList, en km relatifs caméra.</summary>
    private static void AddLineLoop(DVec3[] pts, DVec3 originRelCam, uint color, SceneView scene)
    {
        var km = 1.0 / 1000.0;
        for (var i = 0; i + 1 < pts.Length && scene.LineVertexCount + 2 <= SceneView.MaxLineVertices; i++)
        {
            var a = (pts[i] + originRelCam) * km;
            var b = (pts[i + 1] + originRelCam) * km;
            scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)a.X, Y = (float)a.Y, Z = (float)a.Z, Color = color };
            scene.Lines[scene.LineVertexCount++] = new LineVertex { X = (float)b.X, Y = (float)b.Y, Z = (float)b.Z, Color = color };
        }
    }
}
