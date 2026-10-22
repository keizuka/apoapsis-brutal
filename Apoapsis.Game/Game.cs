using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>Vue principale : vol (caméra poursuite/cockpit) ou carte orbitale.</summary>
public enum ViewMode
{
    Flight,
    Map,
    Vab,
}

/// <summary>
/// État de jeu : système solaire, vaisseau physique, débris et accélération du
/// temps. À warp ×1 la physique est intégrée (gravité, poussée, couple) ; au-delà
/// le vaisseau vit « sur rails » (orbite képlérienne analytique, poussée coupée),
/// comme dans KSP.
/// </summary>
public sealed class Game
{
    /// <summary>Altitude de largage sandbox (pas encore de lancement depuis le sol — étape 4).</summary>
    public const double LaunchAltitude = 80e3;

    /// <summary>Inclinaison du site de lancement (Cap Canaveral).</summary>
    public static readonly double LaunchInclination = 28.5 * Math.PI / 180.0;

    public SolarSystem System { get; } = new();

    public PartCatalog Catalog { get; } = PartCatalog.LoadEmbedded();

    public Vessel Vessel { get; private set; } = null!;

    public List<Vessel> Debris { get; } = [];

    public Craft? Craft { get; private set; }

    public ViewMode View { get; set; } = ViewMode.Flight;

    /// <summary>Suspend l'écoulement du temps (atelier).</summary>
    public bool Paused { get; set; }

    /// <summary>Ordinateur de guidage Apollo, s'il est installé (tools/setup_agc.sh).</summary>
    public AgcPilot? Apollo { get; }

    // Scène réutilisée d'une frame à l'autre (pas d'allocation par frame).
    private readonly SceneView _scene = new();
    private readonly Dictionary<string, PlanetTerrain> _terrains = [];
    private bool _arraysReady;

    /// <summary>Terrain du corps survolé (null au-delà de 700 km d'altitude).</summary>
    public PlanetTerrain? Terrain { get; private set; }

    public Game()
    {
        // Éphémérides réelles quand les noyaux NAIF sont installés (tools/setup_spice.sh).
        try
        {
            if (Apoapsis.Spice.SpiceEphemeris.TryCreate() is { } ephemeris)
            {
                System.Ephemeris = ephemeris;
                Console.WriteLine("[apoapsis] éphémérides SPICE (DE440) actives");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[apoapsis] SPICE indisponible : {ex.Message}");
        }

        try
        {
            Apollo = AgcPilot.TryCreate();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[apoapsis] AGC indisponible : {ex.Message}");
        }
        Launch("aurore");
    }

    /// <summary>Sélectionne et lance un plan du catalogue (fourni ou joueur).</summary>
    public bool Launch(string craftId)
    {
        var entry = Craft.Catalog().FirstOrDefault(c => c.Id == craftId);
        if (entry.Craft is null)
            return false;
        Launch(entry.Craft);
        return true;
    }

    /// <summary>Place un plan en orbite basse circulaire, nez prograde, SAS actif.</summary>
    public void Launch(Craft craft)
    {
        var earth = System.GetBody("earth")!;
        var vessel = Vessel.FromCraft(craft, Catalog)
            ?? throw new InvalidOperationException("plan de vaisseau vide");
        vessel.RefBody = earth;
        vessel.Ut = System.Ut;

        // Le bac à sable démarre côté jour : on choisit l'anomalie vraie qui place
        // le vaisseau à 35° à l'ouest du point subsolaire (lumière rasante).
        var anomaly = DaySideAnomaly(earth, LaunchInclination);
        var orbit = Orbit.FromElements(
            earth.Mu, earth.Radius + LaunchAltitude, 0.0, LaunchInclination, 0.0, 0.0, anomaly, System.Ut);
        vessel.Position = orbit.PositionAt(System.Ut);
        vessel.Velocity = orbit.VelocityAt(System.Ut);
        vessel.Attitude = ProgradeAttitude(vessel.Position, vessel.Velocity);

        // Le premier étage est déjà allumé, poussée coupée : une pression sur
        // espace allume l'étage supérieur et largue le premier (démo d'étagement).
        vessel.CurrentStage = vessel.MaxStage + 1;
        if (vessel.MaxStage >= 0)
            vessel.ActivateNextStage();

        Vessel = vessel;
        Craft = craft;
        if (Apollo is not null)
            Apollo.Engaged = false;
        Debris.Clear();
        System.WarpIndex = 0;
        Paused = false;
    }

    /// <summary>
    /// Anomalie vraie d'une orbite circulaire inclinée qui place le vaisseau
    /// côté jour, à 35° du point subsolaire. Balayage grossier : l'orbite est
    /// circulaire et le plan fixé par l'inclinaison donnée.
    /// </summary>
    private double DaySideAnomaly(CelestialBody earth, double inclination)
    {
        var sun = System.GetBody("sun");
        if (sun is null)
            return 0.0;

        var toSun = (System.AbsolutePosition(sun, System.Ut) - System.AbsolutePosition(earth, System.Ut)).Normalized();
        var best = double.MinValue;
        var bestAngle = 0.0;
        for (var k = 0; k < 96; k++)
        {
            var angle = k * Math.PI / 48.0;
            var probe = Orbit.FromElements(
                earth.Mu, earth.Radius + LaunchAltitude, 0.0, inclination, 0.0, 0.0, angle, System.Ut);
            var d = probe.PositionAt(System.Ut).Normalized().Dot(toSun);
            if (d > best)
            {
                best = d;
                bestAngle = angle;
            }
        }

        return bestAngle - 35.0 * Math.PI / 180.0;
    }

    /// <summary>Attitude « nez prograde, haut radial ».</summary>
    public static DQuat ProgradeAttitude(DVec3 position, DVec3 velocity)
    {
        var y = velocity.LengthSquared() > 1e-9 ? velocity.Normalized() : DVec3.UnitY;
        var up = position.LengthSquared() > 1e-9 ? position.Normalized() : DVec3.UnitZ;
        var z = (up - y * up.Dot(y)).Normalized();
        if (!z.IsFinite() || z.LengthSquared() < 0.5)
            z = y.AnyPerpendicular();
        var x = y.Cross(z).Normalized();
        return DQuat.FromBasis(x, y, z);
    }

    /// <summary>Position absolue (repère racine) du centre de masse du vaisseau actif.</summary>
    public DVec3 VesselPosition() =>
        System.AbsolutePosition(Vessel.RefBody, System.Ut) + Vessel.Position;

    /// <summary>Vitesse absolue du vaisseau actif.</summary>
    public DVec3 VesselVelocity() =>
        System.AbsoluteVelocity(Vessel.RefBody, System.Ut) + Vessel.Velocity;

    /// <summary>Active l'étage suivant (barre d'espace).</summary>
    public void Stage()
    {
        foreach (var debris in Vessel.ActivateNextStage())
            Debris.Add(debris);
        if (Debris.Count > 12)
            Debris.RemoveAt(0);
    }

    /// <summary>Avance le temps : physique à ×1, rails au-delà ; gère les SOI.</summary>
    public void Update(double dt)
    {
        if (Paused || dt <= 0.0)
            return;

        var rate = System.WarpRate();
        var delta = dt * rate;
        System.Ut += delta;

        // L'AGC tourne à vitesse réelle et commande le vaisseau avant l'intégration.
        Apollo?.Update(Vessel, rate <= 1.0 ? dt : 0.0, rate);

        if (rate <= 1.0)
        {
            Vessel.StepPhysics(dt);
            foreach (var d in Debris)
                d.PropagateRails(dt);
        }
        else
        {
            Vessel.PropagateRails(delta);
            foreach (var d in Debris)
                d.PropagateRails(delta);
        }

        CheckSoi(Vessel);
        foreach (var d in Debris)
            CheckSoi(d);
    }

    private void CheckSoi(Vessel vessel)
    {
        var body = System.SoiFor(vessel.RefBody, vessel.Position, System.Ut);
        if (body == vessel.RefBody)
            return;
        var old = vessel.RefBody.Name;
        vessel.ChangeSoi(System, body, System.Ut);
        Console.WriteLine($"[apoapsis] changement de SOI ({vessel.Name}) : {old} → {body.Name}");
    }

    /// <summary>
    /// Remplit la vue de scène : corps, lignes d'orbite, vaisseau et — en vue vol
    /// — le maillage des pièces en mètres relatifs à la caméra.
    /// </summary>
    public SceneView BuildScene(DVec3 camPos, DVec3 camForward, DVec3 camUp, float tanFov, float aspect, float pixelAngle)
    {
        var scene = _scene;
        if (!_arraysReady)
        {
            scene.Bodies = new SceneBody[SceneView.MaxBodies];
            scene.Lines = new LineVertex[SceneView.MaxLineVertices];
            scene.MeshVertices = new MeshVertex[SceneView.MaxMeshVertices];
            scene.MeshIndices = new uint[SceneView.MaxMeshIndices];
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

        // — Corps célestes (le Soleil reste en tête : le shader lit la première étoile) —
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

        // — Vaisseau actif (point en vue carte) —
        var vrel = (VesselPosition() - camPos) * km;
        scene.Vx = (float)vrel.X; scene.Vy = (float)vrel.Y; scene.Vz = (float)vrel.Z;
        scene.VesselRadius = 0.002f;

        // — Vue vol : le vaisseau est la caméra, on affiche le relief du corps —
        if (View == ViewMode.Flight)
        {
            scene.VesselRadius = 0f;
            BuildTerrain(camPos, camForward, ut);
        }

        // — Lignes d'orbite : corps autour de leur parent, puis orbite du vaisseau —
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
        var orbitPts = Vessel.OsculatingOrbit.SamplePoints(256, Vessel.RefBody.Soi);
        AddLineLoop(orbitPts, refAbs - camPos, LineVertex.Rgb(50, 230, 90), scene);

        return scene;
    }

    /// <summary>Relief du corps survolé, maillé en km relatifs à la caméra.</summary>
    private void BuildTerrain(DVec3 camPos, DVec3 camForward, double ut)
    {
        var altitude = Vessel.AltitudeM;
        if (altitude > 700e3 || Vessel.RefBody.Radius <= 0.0)
        {
            Terrain = null;
            return;
        }

        var body = Vessel.RefBody;
        if (!_terrains.TryGetValue(body.Id, out var terrain))
        {
            terrain = new PlanetTerrain(body);
            _terrains[body.Id] = terrain;
        }

        Terrain = terrain;
        terrain.Update(Vessel.Position.Normalized(), ut, altitude);
        terrain.Fill(camPos - System.AbsolutePosition(body, ut), camForward, _scene);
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
