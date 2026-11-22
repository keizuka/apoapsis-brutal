namespace Apoapsis.Render;

/// <summary>
/// Corps pour le storage buffer de scène — miroir C# du <c>struct BodyGpu</c> du
/// shader (std430 : cinq vec4, stride 80 octets). Positions en km, relatives à la caméra.
/// </summary>
public struct SceneBody
{
    public float Px, Py, Pz, Radius;
    public float Cr, Cg, Cb, IsStar;

    /// <summary>Couche de la texture d'albédo (−1 : couleur unie), rotation propre (cos, sin), sommet de l'atmosphère (km, 0 : aucune).</summary>
    public float Layer, SpinCos, SpinSin, AtmoTop;

    /// <summary>Diffusion de l'atmosphère au sol (1/km, RVB) et hauteur d'échelle (km).</summary>
    public float BetaR, BetaG, BetaB, AtmoScale;

    /// <summary>Couche des nuages et des lumières nocturnes (−1 : aucune), altitude des nuages (km).</summary>
    public float CloudLayer, NightLayer, CloudHeight;

    /// <summary>Poussière (0 … 1) : sur un corps, sa tempête (ciel ocre) ; sur l'étoile, celle que
    /// subit l'observateur (Soleil voilé sur le sol et les modules).</summary>
    public float Dust;

    public const int Stride = 80;
}

/// <summary>
/// Sommet de ligne d'orbite — stride 16 : xyz float + couleur RGBA8 (déballée
/// en float4 par le vertex input, format R8G8B8A8Unorm).
/// </summary>
public struct LineVertex
{
    public float X, Y, Z;
    public uint Color;

    public const int Stride = 16;

    public static uint Rgb(byte r, byte g, byte b) => r | (uint)(g << 8) | (uint)(b << 16) | 0xFF000000u;
}

/// <summary>
/// Sommet de maillage simple (vaisseau, débris) — stride 40 : position en km
/// relative à la caméra, normale, couleur RGBA8 (alpha 0 = émissif : flammes),
/// position dans la pièce (m) pour les détails de surface (jointures de panneaux).
/// </summary>
public struct MeshVertex
{
    public float X, Y, Z;
    public float Nx, Ny, Nz;
    public uint Color; // offset 24
    public float Lx, Ly, Lz; // offset 28

    /// <summary>Matériau procédural (mesh.frag) : 0 uni, 1 panneaux, 2 mousse, 3 tuiles d'orbiteur… (offset 40).</summary>
    public uint Material;

    /// <summary>Coordonnées de texture et couche du tableau de textures des modèles (−1 : pas de texture), offset 44.</summary>
    public float U, V, Layer;

    public const int Stride = 56;

    public static uint Rgba(float r, float g, float b, float a = 1f) =>
        (uint)Math.Clamp(r * 255f, 0f, 255f)
        | (uint)Math.Clamp(g * 255f, 0f, 255f) << 8
        | (uint)Math.Clamp(b * 255f, 0f, 255f) << 16
        | (uint)Math.Clamp(a * 255f, 0f, 255f) << 24;
}

/// <summary>
/// Sommet de l'intérieur du cockpit — stride 36 : position en mètres relative à
/// la caméra (repère inertiel), normale, UV de la toile de la planche de bord
/// (U &lt; 0 : pas de texture), couleur RGBA8 (alpha 0 = émissif).
/// </summary>
public struct CockpitVertex
{
    public float X, Y, Z;
    public float Nx, Ny, Nz;
    public float U, V;
    public uint Color; // offset 32

    /// <summary>Couche du tableau de textures des modèles (≥ 0), sinon −1 : couleur seule ou toile.</summary>
    public float Layer; // offset 36

    public const int Stride = 40;
}

/// <summary>
/// Sommet de terrain voxel — stride 16 : position en float (mètres, repère du
/// corps, relative au centre du tronçon), normale en trois SNORM8 et un octet de
/// matière (0 roche, 1 eau), déballés en vec4 par le format R8G8B8A8SNorm.
/// </summary>
public struct TerrainVertex
{
    public float X, Y, Z;
    public uint Packed; // offset 12 : nx, ny, nz, matière

    /// <summary>
    /// Géomorphing (offset 16) : écart radial (m) entre ce sommet et le relief du niveau de détail parent,
    /// et taille du tronçon (m ; 0 : pas de fondu). Le shader fait glisser le sommet vers la forme du parent
    /// à l'approche de la distance où le parent le remplace : plus de saut quand on zoome.
    /// </summary>
    public float Morph, Size;

    public const int Stride = 24;

    public static TerrainVertex Create(float x, float y, float z, float nx, float ny, float nz, byte material)
    {
        var len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        if (len < 1e-12f)
            (nx, ny, nz, len) = (0f, 1f, 0f, 1f);

        static uint Snorm(float v) => (uint)(byte)(sbyte)Math.Clamp(MathF.Round(v * 127f), -127f, 127f);
        return new TerrainVertex
        {
            X = x,
            Y = y,
            Z = z,
            Packed = Snorm(nx / len) | Snorm(ny / len) << 8 | Snorm(nz / len) << 16 | (uint)Math.Min((int)material, 127) << 24,
        };
    }
}

/// <summary>Maillage d'un tronçon de terrain à téléverser une fois (il reste sur le GPU).</summary>
public sealed class TerrainChunkUpload
{
    public required int Id { get; init; }
    public required TerrainVertex[] Vertices { get; init; }
    public required ushort[] Indices { get; init; }
}

/// <summary>Un tronçon à dessiner cette frame.</summary>
public struct TerrainDraw
{
    public int ChunkId;

    /// <summary>Centre du tronçon relatif à la caméra (km, repère inertiel).</summary>
    public float Ox, Oy, Oz;

    /// <summary>Centre du tronçon dans le repère du corps (km) : sert aux coordonnées de texture.</summary>
    public float Cx, Cy, Cz;
}

/// <summary>Texture équirectangulaire RGBA8 (lignes de +90° à −90°, colonnes de −180° à +180°).</summary>
public sealed class PlanetImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] Rgba { get; init; }

    /// <summary>Niveaux de mip 1 … n (moitié de taille à chaque fois), null tant que pas construits.</summary>
    public byte[][]? Mips { get; private set; }

    public static int MipCount(int width, int height) => (int)Math.Floor(Math.Log2(Math.Max(width, height))) + 1;

    /// <summary>Construit la chaîne de mips par moyenne 2 × 2 (à appeler hors du thread de rendu).</summary>
    public void BuildMips()
    {
        if (Mips is not null)
            return;

        var count = MipCount(Width, Height) - 1;
        var mips = new byte[count][];
        var src = Rgba;
        int w = Width, h = Height;
        for (var level = 0; level < count; level++)
        {
            int nw = Math.Max(w / 2, 1), nh = Math.Max(h / 2, 1);
            var dst = new byte[nw * nh * 4];
            var (sw, sh, s) = (w, h, src);
            Parallel.For(0, nh, y =>
            {
                var y0 = Math.Min(y * 2, sh - 1);
                var y1 = Math.Min(y * 2 + 1, sh - 1);
                for (var x = 0; x < nw; x++)
                {
                    var x0 = Math.Min(x * 2, sw - 1);
                    var x1 = Math.Min(x * 2 + 1, sw - 1);
                    for (var c = 0; c < 4; c++)
                    {
                        var sum = s[(y0 * sw + x0) * 4 + c] + s[(y0 * sw + x1) * 4 + c]
                                + s[(y1 * sw + x0) * 4 + c] + s[(y1 * sw + x1) * 4 + c];
                        dst[(y * nw + x) * 4 + c] = (byte)((sum + 2) / 4);
                    }
                }
            });
            mips[level] = dst;
            (src, w, h) = (dst, nw, nh);
        }
        Mips = mips;
    }
}

/// <summary>
/// Données de scène d'une frame, préparées par le jeu et consommées par le
/// <see cref="Renderer"/> : base caméra (double côté CPU), corps dans le storage
/// buffer, lignes d'orbite dans le vertex buffer, vaisseau en push constant.
/// </summary>
public sealed class SceneView
{
    /// <summary>Nombre max de corps dans le storage buffer (stride 32 → 8 Ko).</summary>
    public const int MaxBodies = 1024;

    /// <summary>Capacité du vertex buffer de lignes (64k sommets × 16o = 1 Mo).</summary>
    public const int MaxLineVertices = 65536;

    /// <summary>
    /// Arène GPU des tronçons de terrain : 4 M sommets × 16 o et 24 M indices × 2 o
    /// (Surface Nets : un quad, donc six indices, par sommet environ). Le jeu reste
    /// sous les budgets ; la marge absorbe la fragmentation.
    /// </summary>
    public const int TerrainArenaVertices = 4 << 20;
    public const int TerrainArenaIndices = 24 << 20;
    public const int TerrainVertexBudget = 3 << 20;
    public const int TerrainIndexBudget = 18 << 20;

    /// <summary>Couches de la texture des corps (vue globale, 2048 × 1024).</summary>
    public const int PlanetLayerWidth = 2048;
    public const int PlanetLayerHeight = 1024;

    // Base caméra dans le repère monde (double).
    public double CamX, CamY, CamZ;
    public double Fx, Fy, Fz;
    public double Ux, Uy, Uz;

    public float TanFov;
    public float Aspect;
    public float PixelAngle; // rad/pixel
    public float Time;

    public SceneBody[] Bodies = [];
    public int BodyCount;

    public LineVertex[] Lines = [];
    public int LineVertexCount;

    /// <summary>Capacité du maillage simple (vaisseau, débris), reconstruit chaque frame.</summary>
    public const int MaxMeshVertices = 786432;
    public const int MaxMeshIndices = 2359296;

    public MeshVertex[] MeshVertices = [];
    public int MeshVertexCount;
    public uint[] MeshIndices = [];
    public int MeshIndexCount;

    // — Cockpit (IVA) : intérieur dessiné en dernier, plan proche à 2 cm —
    public const int MaxCockpitVertices = 655360;
    public const int MaxCockpitIndices = 2097152;

    /// <summary>Toile de la planche de bord (pixels) : 1 600 px/m sur 1,12 × 0,74 m.</summary>
    public const int CanvasWidth = 1792;
    public const int CanvasHeight = 1184;

    public CockpitVertex[] CockpitVertices = [];
    public int CockpitVertexCount;
    public uint[] CockpitIndices = [];
    public int CockpitIndexCount;

    /// <summary>
    /// Rotation pièce → monde du poste dont les sommets sont stockés dans le repère de la
    /// pièce (autour de l'œil) : le renderer y ramène la visée, le haut et le Soleil. Identité
    /// pour un poste fourni en coordonnées déjà relatives à l'œil.
    /// </summary>
    public float CockpitSpinW = 1f, CockpitSpinX, CockpitSpinY, CockpitSpinZ;
    public bool CockpitLocal;

    /// <summary>Premier indice des vitres (transparentes, dessinées en dernier avec mélange).</summary>
    public int CockpitGlassStart;

    /// <summary>Premier indice des maillages transparents (fumée), dessinés en dernier avec mélange ; −1 : aucun.</summary>
    public int MeshBlendStart = -1;

    /// <summary>Indices des maillages opaques (ceux qui projettent une ombre).</summary>
    public int MeshOpaqueCount => MeshBlendStart >= 0 ? MeshBlendStart : MeshIndexCount;

    /// <summary>
    /// Coin haut-gauche (coordonnées ImGui) de la fenêtre hors écran qui dessine la
    /// toile ; le renderer rejoue les commandes ImGui de cette zone dans la texture.
    /// Null : pas de cockpit cette frame.
    /// </summary>
    public (float X, float Y)? CanvasOrigin;

    // — Terrain voxel : tronçons persistants côté GPU, dessinés par référence —
    public List<TerrainChunkUpload> TerrainUploads { get; } = [];
    public List<int> TerrainFrees { get; } = [];
    public List<TerrainDraw> TerrainDraws { get; } = [];

    /// <summary>Rotation propre du corps survolé (repère du corps → inertiel).</summary>
    public float TerrainSpinCos = 1f, TerrainSpinSin;

    /// <summary>Rayon du corps survolé (km) et présence d'un océan (reflets).</summary>
    public float TerrainRadius;
    public bool TerrainHasSea;

    /// <summary>Lignes cachées par les maillages devant elles (intérieurs) ; faux : par-dessus tout (carte).</summary>
    public bool LinesDepthTested;

    /// <summary>Lignes à partir de cet indice testées en profondeur même si <see cref="LinesDepthTested"/> est faux
    /// (écrans du centre de mission dans la vue de vol : les murs les cachent) ; −1 : aucune.</summary>
    public int DepthLinesStart = -1;

    /// <summary>Couche du corps survolé dans la texture globale, et texture du sol prête.</summary>
    public float TerrainLayer = -1f;
    public bool TerrainSurfaceReady;

    /// <summary>Brume du corps survolé : couleur RVB et densité au sol (1/km), 0 sans atmosphère.</summary>
    public System.Numerics.Vector4 TerrainHaze;

    /// <summary>Hauteur d'échelle de l'atmosphère du corps survolé (km).</summary>
    public float TerrainHazeScale = 8f;

    /// <summary>
    /// Facteur de subdivision du terrain voxel (un nœud se divise à moins de ce nombre de fois sa taille) :
    /// le géomorphing du shader cale son fondu sur la distance où le parent remplace l'enfant.
    /// </summary>
    public float TerrainSplitFactor = 2f;

    /// <summary>Couches des nuages et des lumières nocturnes du corps survolé (−1 : aucune).</summary>
    public float TerrainCloudLayer = -1f, TerrainNightLayer = -1f;

    // — Textures (consommées une fois par le renderer, puis remises à null) —
    /// <summary>Une image par couche de la texture des corps (null : couleur unie).</summary>
    public PlanetImage?[]? PlanetLayers;

    /// <summary>Textures des modèles 3D (toutes à la même taille), une couche par image ; consommées une fois.</summary>
    public PlanetImage[]? ModelLayers;

    /// <summary>Texture pleine résolution du sol survolé.</summary>
    public PlanetImage? SurfaceImage;

    // Vaisseau (km relatifs caméra) ; VesselRadius ≤ 0 → absent.
    public float Vx, Vy, Vz, VesselRadius;

    /// <summary>Lumière du ciel pour les maillages : verticale locale et couleur ambiante (nulle dans le vide).</summary>
    public System.Numerics.Vector3 SkyUp = System.Numerics.Vector3.UnitY;
    public System.Numerics.Vector3 SkyAmbient;

    /// <summary>Projecteurs du pas de tir la nuit : position (km relatifs à la caméra) et puissance (0 = éteints).</summary>
    public System.Numerics.Vector3 PadLight;
    public float PadLightPower;

    /// <summary>Emplacement du repère d'ombre dans le tampon des corps (le dernier).</summary>
    public const int ShadowSlot = MaxBodies - 1;

    /// <summary>
    /// Projecteurs des colonies la nuit : jusqu'à <see cref="MaxLights"/> lampes (xyz en km relatifs
    /// à la caméra, w : puissance), rangées dans les deux emplacements avant l'ombre (cinq par emplacement).
    /// </summary>
    public const int LightSlot = MaxBodies - 3, MaxLights = 10;

    /// <summary>
    /// Faisceaux des lampes (deux emplacements avant <see cref="LightSlot"/>, cinq par emplacement) : xyz = axe du
    /// faisceau dont la longueur est la portée (km), w = cosinus du demi-angle ; nul pour une lampe qui éclaire partout.
    /// </summary>
    public const int LightDirSlot = LightSlot - 2;

    /// <summary>
    /// Maillages statiques (bâtiments du centre spatial) : chargés une fois sur le GPU, dessinés
    /// chaque frame avec leur seule transformation (origine en km relative à la caméra, axes),
    /// rangée dans les emplacements <see cref="StaticSlot"/>… du tampon des corps.
    /// </summary>
    public const int StaticSlot = 32, MaxStatics = FarShadowSlot - StaticSlot;

    /// <summary>Repère de la carte d'ombre lointaine (juste avant les faisceaux), même disposition que <see cref="ShadowSlot"/>.</summary>
    public const int FarShadowSlot = LightDirSlot - 1;
    public readonly List<(StaticMesh Mesh, System.Numerics.Vector3 Origin, System.Numerics.Vector3 X, System.Numerics.Vector3 Y, System.Numerics.Vector3 Z, bool Shadow, bool Visible)> StaticDraws = [];

    /// <summary>Os des peaux déformées sur le GPU, par dessin statique (index dans <see cref="StaticDraws"/>) : lignes 3 × 4 à la suite.</summary>
    public readonly Dictionary<int, System.Numerics.Vector4[]> StaticBones = [];

    /// <summary>Emplacements encore libres pour les os ce frame (au-delà des dessins statiques).</summary>
    public int BoneSlotsUsed;
    public readonly System.Numerics.Vector4[] Lights = new System.Numerics.Vector4[MaxLights];
    public readonly System.Numerics.Vector4[] LightBeams = new System.Numerics.Vector4[MaxLights];
    public int LightCount;

    /// <summary>
    /// Ajoute une lampe (ignorée au-delà de <see cref="MaxLights"/>) ; <paramref name="beam"/> : faisceau (voir
    /// <see cref="LightDirSlot"/>), nul pour une lampe qui éclaire partout.
    /// </summary>
    public void AddLight(System.Numerics.Vector3 km, float power, System.Numerics.Vector4 beam = default)
    {
        if (LightCount < MaxLights && power > 0f)
        {
            LightBeams[LightCount] = beam;
            Lights[LightCount++] = new System.Numerics.Vector4(km, power);
        }
    }

    /// <summary>
    /// Repère de la carte d'ombre : centre (km, relatif caméra) et demi-côté (km) ; axe droit et
    /// profondeur (km) ; axe haut ; direction du Soleil ; actif si <see cref="ShadowExtent"/> &gt; 0.
    /// </summary>
    public SceneBody ShadowFrame;
    public float ShadowExtent;

    /// <summary>
    /// Carte d'ombre lointaine (moitié droite de la texture) : même centre, plusieurs kilomètres de côté, pour
    /// les ombres du relief et des bâtiments au-delà de la carte proche ; éteinte si <see cref="FarShadowExtent"/> = 0.
    /// </summary>
    public SceneBody FarShadowFrame;
    public float FarShadowExtent;

    /// <summary>La carte d'ombre de l'image précédente sert encore (repère seulement recentré) : pas de passe d'ombre.</summary>
    public bool ShadowReuse;

    /// <summary>Pose le repère d'ombre (km relatifs à la caméra) autour de <paramref name="center"/>.</summary>
    public void SetShadow(System.Numerics.Vector3 center, System.Numerics.Vector3 toSun, float extentKm, float farExtentKm = 0f)
    {
        FarShadowExtent = farExtentKm;
        FarShadowFrame = farExtentKm > 0f ? Frame(center, toSun, farExtentKm) : default;
        ShadowExtent = extentKm;
        ShadowFrame = Frame(center, toSun, extentKm);
    }

    private static SceneBody Frame(System.Numerics.Vector3 center, System.Numerics.Vector3 toSun, float extentKm)
    {
        var dir = System.Numerics.Vector3.Normalize(toSun);
        var helper = MathF.Abs(dir.Y) < 0.9f ? System.Numerics.Vector3.UnitY : System.Numerics.Vector3.UnitX;
        var right = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(helper, dir));
        var up = System.Numerics.Vector3.Cross(dir, right);
        return new SceneBody
        {
            Px = center.X, Py = center.Y, Pz = center.Z, Radius = extentKm,
            Cr = right.X, Cg = right.Y, Cb = right.Z, IsStar = extentKm * 3f,
            Layer = up.X, SpinCos = up.Y, SpinSin = up.Z, AtmoTop = 1f,
            BetaR = dir.X, BetaG = dir.Y, BetaB = dir.Z, AtmoScale = 1f,
        };
    }

    public void Reset()
    {
        BodyCount = 0;
        LightCount = 0;
        StaticDraws.Clear();
        StaticBones.Clear();
        BoneSlotsUsed = 0;
        DepthLinesStart = -1;
        LineVertexCount = 0;
        MeshVertexCount = 0;
        MeshIndexCount = 0;
        CockpitVertexCount = 0;
        CockpitIndexCount = 0;
        CockpitGlassStart = 0;
        CockpitSpinW = 1f;
        CockpitSpinX = CockpitSpinY = CockpitSpinZ = 0f;
        CockpitLocal = false;
        MeshBlendStart = -1;
        ShadowExtent = 0f;
        ShadowFrame = default;
        FarShadowExtent = 0f;
        FarShadowFrame = default;
        ShadowReuse = false;
        CanvasOrigin = null;
        TerrainDraws.Clear();
        VesselRadius = 0f;
    }
}

/// <summary>
/// Maillage statique : sommets dans le repère du modèle (positions en mètres), indices ;
/// le moteur de rendu le charge sur le GPU à sa première apparition et le garde.
/// </summary>
public sealed class StaticMesh
{
    public required MeshVertex[] Vertices { get; init; }
    public required uint[] Indices { get; init; }

    /// <summary>Sphère englobante (repère du modèle, mètres), pour écarter ce qui est hors du champ.</summary>
    public System.Numerics.Vector3 BoundsCenter { get; init; }
    public float BoundsRadius { get; init; }
}
