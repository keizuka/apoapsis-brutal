using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Scène des bâtiments d'assemblage : le VAB (hall de 80 × 80 m sur 110 m de haut,
/// plateforme mobile, passerelles, porte géante) pour les fusées, le hangar
/// (120 × 100 m, 32 m sous plafond) pour les avions. Le plan s'y dessine pièce par
/// pièce, posé sur le sol (debout au VAB, à l'horizontale au hangar), avec la pièce
/// tenue et les points d'attache libres.
///
/// Repère : mètres, Y vers le haut, origine au centre du sol. Le « Soleil » (corps 0)
/// passe par des verrières ; l'éclairage d'ambiance et les rampes du plafond font le reste.
/// </summary>
public sealed class VabScene
{
    private readonly SceneView _scene = new()
    {
        Bodies = new SceneBody[SceneView.MaxBodies],
        Lines = new LineVertex[SceneView.MaxLineVertices],
        MeshVertices = new MeshVertex[SceneView.MaxMeshVertices],
        MeshIndices = new uint[SceneView.MaxMeshIndices],
        CockpitVertices = new CockpitVertex[SceneView.MaxCockpitVertices],
        CockpitIndices = new uint[SceneView.MaxCockpitIndices],
    };

    private readonly PartModel _vab = BuildVab();
    private int _modelRevision;
    private readonly PartModel _hangar = BuildHangar();

    /// <summary>Hauteur du dessus de la plateforme du VAB (m) : le bas du lanceur y repose.</summary>
    public const double PlatformTop = 3.0;

    /// <summary>
    /// Rotation plan → bâtiment : identité au VAB (nez vers le haut) ; au hangar le nez
    /// (+Y) part vers +X et le dos de l'avion (+Z) vers le haut.
    /// </summary>
    public static DQuat Display(bool hangar) =>
        hangar ? DQuat.FromBasis(new DVec3(0, 0, 1), new DVec3(1, 0, 0), new DVec3(0, 1, 0)) : DQuat.Identity;

    /// <summary>Hauteur de la pièce racine au-dessus du sol (VAB : de la plateforme) quand on construit.</summary>
    public static double RootHeight(bool hangar) => hangar ? 5.0 : 20.0;

    /// <summary>
    /// Position du repère du plan dans le bâtiment. Comme dans KSP, la pièce racine reste
    /// suspendue à une hauteur fixe : on construit vers le bas (capsule d'abord) sans que
    /// rien ne bouge ; le plan ne remonte que si son bas passerait sous le sol.
    /// </summary>
    public static DVec3 Offset(CraftEditor editor, bool hangar)
    {
        var floor = hangar ? 0.0 : PlatformTop;
        if (editor.Parts.Count == 0)
            return new DVec3(0.0, floor + RootHeight(hangar), 0.0);
        var q = Display(hangar);
        var low = double.PositiveInfinity;
        foreach (var p in editor.Parts)
        {
            var e = hangar ? PartExtentDown(p, q) : Math.Max(p.Template.MaxRadius, p.HalfHeight);
            low = Math.Min(low, q.Rotate(p.Pos).Y - e);
        }
        var root = q.Rotate((editor.Parts.FirstOrDefault(p => p.Parent is null) ?? editor.Parts[0]).Pos);
        var y = Math.Max(floor + RootHeight(hangar) - root.Y, floor - low + (hangar ? 0.2 : 0.0));
        return new DVec3(-root.X, y, -root.Z);
    }

    /// <summary>Altitudes (m, bâtiment) du bas et du haut du plan.</summary>
    public static (double Low, double High) WorldSpan(CraftEditor editor, bool hangar)
    {
        if (editor.Parts.Count == 0)
            return (PlatformTop, PlatformTop + 10.0);
        var q = Display(hangar);
        var offset = Offset(editor, hangar);
        var (low, high) = (double.PositiveInfinity, double.NegativeInfinity);
        foreach (var p in editor.Parts)
        {
            var e = Math.Max(p.Template.MaxRadius, p.HalfHeight);
            var y = offset.Y + q.Rotate(p.Pos).Y;
            (low, high) = (Math.Min(low, y - e), Math.Max(high, y + e));
        }
        return (low, high);
    }

    /// <summary>Étendue vers le bas d'une pièce une fois tournée (roues comprises).</summary>
    private static double PartExtentDown(EditorPart p, DQuat display)
    {
        var e = Math.Max(p.Template.MaxRadius, Math.Min(p.HalfHeight, p.Template.MaxRadius));
        if (p.Template.Module<WheelModule>() is { } wheel)
        {
            var (mount, legLocal, _, _) = Vessel.WheelFrame(p.Pos, p.Rot, p.Template.SizeX, wheel);
            var leg = display.Rotate(legLocal);
            e = Math.Max(e, -display.Rotate(mount - p.Pos).Y - leg.Y * wheel.Reach);
        }
        return e;
    }

    /// <summary>Remplit la scène pour la caméra donnée (mètres, repère du bâtiment).</summary>
    public SceneView Build(CraftEditor editor, bool hangar, DVec3 camPos, DVec3 forward, DVec3 up, float tanFov, float aspect,
        float pixelAngle, Placement? ghost, IReadOnlyList<AttachNode> nodes, double time)
    {
        var s = _scene;
        s.Reset();
        if (Models.ModelLibrary.Revision != _modelRevision)
        {
            _modelRevision = Models.ModelLibrary.Revision;
            s.ModelLayers = [.. Models.ModelLibrary.Images];
        }
        s.Fx = forward.X; s.Fy = forward.Y; s.Fz = forward.Z;
        s.Ux = up.X; s.Uy = up.Y; s.Uz = up.Z;
        s.TanFov = tanFov;
        s.Aspect = aspect;
        s.PixelAngle = pixelAngle;
        s.Time = (float)time;
        s.TerrainLayer = -1f;

        // « Soleil » : lumière principale qui tombe des verrières, de biais.
        var sun = new DVec3(0.35, 0.85, 0.4).Normalized() * 1.5e8 - camPos * 1e-3;
        s.Bodies[0] = new SceneBody
        {
            Px = (float)sun.X, Py = (float)sun.Y, Pz = (float)sun.Z, Radius = 6.96e5f,
            Cr = 1f, Cg = 0.95f, Cb = 0.85f, IsStar = 1f, Layer = -1f, SpinCos = 1f, CloudLayer = -1f, NightLayer = -1f,
        };
        s.BodyCount = 1;

        // Ambiance intérieure et rampes du plafond.
        s.SkyUp = System.Numerics.Vector3.UnitY;
        s.SkyAmbient = new System.Numerics.Vector3(0.42f, 0.42f, 0.44f);
        var lamp = (new DVec3(0.0, hangar ? 28.0 : 95.0, 0.0) - camPos) * 1e-3;
        s.PadLight = new System.Numerics.Vector3((float)lamp.X, (float)lamp.Y, (float)lamp.Z);
        s.PadLightPower = hangar ? 0.8f : 1.5f;
        s.VesselRadius = 0f;

        VesselMesh.AddModel(s, hangar ? _hangar : _vab, -camPos, DQuat.Identity);

        var display = Display(hangar);
        var offset = Offset(editor, hangar);
        DVec3 World(DVec3 craft) => offset + display.Rotate(craft);

        editor.ShapeFairings();
        foreach (var p in editor.Parts)
        {
            if (!p.Template.Hidden)
            {
                var model = PartModel.For(p.Template);
                var position = World(p.Pos) - camPos;
                var rotation = display * p.Rot;
                VesselMesh.AddModel(s, Models.ModelLibrary.ForPart(p.Template) ?? model, position, rotation, partFrame: p.Rot);
                VesselMesh.AddProceduralControl(s, model, position, rotation, partFrame: p.Rot);
                // Roues : jambe, pneu et jante dessinés comme en vol (train sorti, au repos).
                if (p.Template.Module<WheelModule>() is { } wheel && Models.ModelLibrary.ForPart(p.Template) is null)
                    VesselMesh.AddWheel(s, wheel, p.Pos, p.Rot, p.Template.SizeX, World(DVec3.Zero) - camPos, display);
            }

            // Coiffe : seule la moitié du fond est dessinée, la charge reste visible.
            if (p.Template.Module<FairingModule>() is { } fairing)
            {
                var toCam = (display * p.Rot).Conjugate().Rotate(camPos - World(p.Pos));
                var facing = Math.Atan2(toCam.Z, toCam.X);
                VesselMesh.AddModel(s, PartModel.Fairing(fairing, p.Template, facing + Math.PI / 2.0, Math.PI),
                    World(p.Pos) - camPos, display * p.Rot);
            }
        }

        // Pièce tenue : à sa pose proposée (et ses copies), sinon flottante devant la caméra.
        if (editor.Held is { } held)
        {
            if (ghost is not null)
            {
                for (var k = 0; k < ghost.Poses.Count; k++)
                    foreach (var (part, at, turn) in editor.GhostParts(ghost, k))
                    {
                        var model = PartModel.For(part.Template);
                        var position = World(at) - camPos;
                        var rotation = display * turn;
                        VesselMesh.AddModel(s, model, position, rotation);
                        VesselMesh.AddProceduralControl(s, model, position, rotation);
                    }
            }
            else
            {
                var floating = camPos + forward * Math.Max(held.Template.MaxRadius * 4.0, 6.0);
                foreach (var (part, rel, relRot) in Relative(held))
                {
                    var model = PartModel.For(part.Template);
                    var position = floating + display.Rotate(rel) - camPos;
                    var rotation = display * relRot;
                    VesselMesh.AddModel(s, model, position, rotation, glow: 0.25);
                    VesselMesh.AddProceduralControl(s, model, position, rotation, glow: 0.25);
                }
            }
        }

        // Points d'attache libres : petites sphères vertes (émissives).
        foreach (var node in nodes)
        {
            var size = Math.Max((World(node.Pos) - camPos).Length() * pixelAngle * 9.0, 0.08);
            VesselMesh.AddLight(s, World(node.Pos) - camPos, System.Numerics.Vector3.UnitX, System.Numerics.Vector3.UnitY,
                System.Numerics.Vector3.UnitZ, size, MeshVertex.Rgba(0.3f, 1f, 0.4f, 0f));
        }
        VesselMesh.FlushGlass(s);
        return s;
    }

    /// <summary>Sous-arbre tenu : chaque pièce relativement à la racine tenue.</summary>
    private static IEnumerable<(EditorPart Part, DVec3 Pos, DQuat Rot)> Relative(EditorPart held)
    {
        var inv = held.Rot.Conjugate();
        foreach (var p in held.Subtree())
            yield return (p, inv.Rotate(p.Pos - held.Pos), inv * p.Rot);
    }

    /// <summary>Rayon (repère du bâtiment) exprimé dans le repère du plan.</summary>
    public static (DVec3 Origin, DVec3 Dir) ToCraft(CraftEditor editor, bool hangar, DVec3 origin, DVec3 dir)
    {
        var inv = Display(hangar).Conjugate();
        return (inv.Rotate(origin - Offset(editor, hangar)), inv.Rotate(dir));
    }

    /// <summary>Point du plan dans le repère du bâtiment.</summary>
    public static DVec3 ToWorld(CraftEditor editor, bool hangar, DVec3 craft) =>
        Offset(editor, hangar) + Display(hangar).Rotate(craft);

    // ------------------------------------------------------------- bâtiments

    private static PartModel BuildVab()
    {
        var m = new PartModel();
        const double half = 40.0, height = 150.0;
        var floor = PartModel.Color(0.42, 0.42, 0.41, Finish.Matte);
        var wall = PartModel.Color(0.7, 0.71, 0.72, Finish.Paint);
        var beam = PartModel.Color(0.3, 0.32, 0.36, Finish.Metal);
        var yellow = PartModel.Color(0.95, 0.75, 0.1, Finish.Matte);

        Room(m, half, half, height, floor, wall, PartModel.Color(0.55, 0.56, 0.58, Finish.Matte));

        // Plateforme mobile de lancement et marquages au sol.
        m.Box(new DVec3(0.0, PlatformTop * 0.5, 0.0), PartModel.Axes, new DVec3(24.0, PlatformTop, 24.0), PartModel.Color(0.35, 0.36, 0.38, Finish.Metal));
        m.Box(new DVec3(0.0, PlatformTop + 0.01, 0.0), PartModel.Axes, new DVec3(6.0, 0.02, 6.0), PartModel.Color(0.1, 0.1, 0.1, Finish.Matte));
        foreach (var s in new[] { -1.0, 1.0 })
        {
            m.Box(new DVec3(s * 14.0, 0.02, 0.0), PartModel.Axes, new DVec3(0.4, 0.03, 60.0), yellow);
            m.Box(new DVec3(0.0, 0.02, s * 14.0), PartModel.Axes, new DVec3(28.0, 0.03, 0.4), yellow);
        }

        // Poteaux et poutres des murs, passerelles à trois niveaux, rampes du plafond.
        for (var x = -half; x <= half + 0.1; x += 10.0)
            foreach (var z in new[] { -half + 0.6, half - 0.6 })
            {
                m.Box(new DVec3(x, height * 0.5, z), PartModel.Axes, new DVec3(0.8, height, 0.8), beam);
                m.Box(new DVec3(z, height * 0.5, x), PartModel.Axes, new DVec3(0.8, height, 0.8), beam);
            }
        foreach (var y in new[] { 30.0, 55.0, 80.0, 105.0, 125.0 })
            foreach (var s in new[] { -1.0, 1.0 })
            {
                m.Box(new DVec3(s * 20.0, y, 0.0), PartModel.Axes, new DVec3(3.0, 0.4, 2.0 * half - 2.0), beam);
                m.Box(new DVec3(s * 18.6, y + 0.6, 0.0), PartModel.Axes, new DVec3(0.08, 1.1, 2.0 * half - 2.0), yellow);
            }
        for (var x = -30.0; x <= 30.1; x += 15.0)
            for (var z = -30.0; z <= 30.1; z += 15.0)
                m.Box(new DVec3(x, height - 1.0, z), PartModel.Axes, new DVec3(5.0, 0.3, 1.2), PartModel.Color(1.0, 0.97, 0.9, Finish.Emissive));

        // Porte géante (côté +Z) : panneaux sombres avec bandes.
        for (var y = 6.0; y < height - 10.0; y += 12.0)
            m.Box(new DVec3(0.0, y, half - 1.0), PartModel.Axes, new DVec3(30.0, 11.0, 0.3), PartModel.Color(0.25, 0.33, 0.45, Finish.Paint));
        return m;
    }

    private static PartModel BuildHangar()
    {
        var m = new PartModel();
        const double halfX = 60.0, halfZ = 50.0, height = 32.0;
        var floor = PartModel.Color(0.3, 0.3, 0.3, Finish.Matte);
        var wall = PartModel.Color(0.74, 0.75, 0.76, Finish.Paint);
        var beam = PartModel.Color(0.32, 0.34, 0.38, Finish.Metal);
        Room(m, halfX, halfZ, height, floor, wall, PartModel.Color(0.6, 0.6, 0.62, Finish.Matte));

        // Fermes du toit, lignes de guidage au sol, rampes lumineuses.
        for (var x = -halfX; x <= halfX + 0.1; x += 12.0)
        {
            m.Box(new DVec3(x, height - 1.5, 0.0), PartModel.Axes, new DVec3(0.6, 2.0, 2.0 * halfZ), beam);
            foreach (var z in new[] { -halfZ + 0.6, halfZ - 0.6 })
                m.Box(new DVec3(x, height * 0.5, z), PartModel.Axes, new DVec3(0.7, height, 0.7), beam);
        }
        m.Box(new DVec3(0.0, 0.02, 0.0), PartModel.Axes, new DVec3(2.0 * halfX - 10.0, 0.03, 0.4), PartModel.Color(0.95, 0.75, 0.1, Finish.Matte));
        for (var x = -48.0; x <= 48.1; x += 16.0)
            for (var z = -36.0; z <= 36.1; z += 18.0)
                m.Box(new DVec3(x, height - 2.8, z), PartModel.Axes, new DVec3(6.0, 0.3, 1.0), PartModel.Color(1.0, 0.97, 0.9, Finish.Emissive));

        // Grande porte coulissante (côté +X).
        m.Box(new DVec3(halfX - 1.0, height * 0.42, 0.0), PartModel.Axes, new DVec3(0.3, height * 0.8, 70.0), PartModel.Color(0.25, 0.3, 0.38, Finish.Metal));
        return m;
    }

    /// <summary>
    /// Pièce fermée : murs, sol et plafond en plaques minces — leurs faces intérieures
    /// regardent la salle (le shader jette les faces vues de dos).
    /// </summary>
    private static void Room(PartModel m, double halfX, double halfZ, double height, uint floor, uint wall, uint ceiling)
    {
        m.Box(new DVec3(0.0, -0.25, 0.0), PartModel.Axes, new DVec3(2.0 * halfX, 0.5, 2.0 * halfZ), floor);
        m.Box(new DVec3(0.0, height + 0.25, 0.0), PartModel.Axes, new DVec3(2.0 * halfX, 0.5, 2.0 * halfZ), ceiling);
        m.Box(new DVec3(halfX + 0.25, height * 0.5, 0.0), PartModel.Axes, new DVec3(0.5, height, 2.0 * halfZ), wall);
        m.Box(new DVec3(-halfX - 0.25, height * 0.5, 0.0), PartModel.Axes, new DVec3(0.5, height, 2.0 * halfZ), wall);
        m.Box(new DVec3(0.0, height * 0.5, halfZ + 0.25), PartModel.Axes, new DVec3(2.0 * halfX, height, 0.5), wall);
        m.Box(new DVec3(0.0, height * 0.5, -halfZ - 0.25), PartModel.Axes, new DVec3(2.0 * halfX, height, 0.5), wall);
    }
}
