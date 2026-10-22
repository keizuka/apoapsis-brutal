namespace Apoapsis.Render;

/// <summary>
/// Corps pour le storage buffer de scène — miroir C# du <c>struct BodyGpu</c> du
/// shader (std430 : deux vec4, stride 32 octets). Positions en km, relatives à la caméra.
/// </summary>
public struct SceneBody
{
    public float Px, Py, Pz, Radius;
    public float Cr, Cg, Cb, IsStar;

    public const int Stride = 32;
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
/// Sommet de terrain — stride 28 (aucun remplissage : 7 champs de 4 octets) :
/// position et normale en float, couleur RGBA8 déballée en float4.
/// Positions en km relatives à la caméra.
/// </summary>
public struct MeshVertex
{
    public float X, Y, Z;
    public float Nx, Ny, Nz;
    public uint Color; // offset 24

    public const int Stride = 28;

    public static uint Rgb(byte r, byte g, byte b) => r | (uint)(g << 8) | (uint)(b << 16) | 0xFF000000u;
}

/// <summary>
/// Données de scène d'une frame, préparées par le jeu et consommées par le
/// <see cref="Renderer"/> : base caméra (double côté CPU), corps dans le storage
/// buffer, lignes d'orbite dans le vertex buffer, vaisseau en push constant.
/// </summary>
public sealed class SceneView
{
    /// <summary>Nombre max de corps dans le storage buffer (stride 32 → 8 Ko).</summary>
    public const int MaxBodies = 256;

    /// <summary>Capacité du vertex buffer de lignes (64k sommets × 16o = 1 Mo).</summary>
    public const int MaxLineVertices = 65536;

    /// <summary>Capacité du maillage de terrain (16k sommets × 28o, 64k indices).</summary>
    public const int MaxMeshVertices = 16384;
    public const int MaxMeshIndices = 65536;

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

    public MeshVertex[] MeshVertices = [];
    public int MeshVertexCount;
    public uint[] MeshIndices = [];
    public int MeshIndexCount;

    // Vaisseau (km relatifs caméra) ; VesselRadius ≤ 0 → absent.
    public float Vx, Vy, Vz, VesselRadius;

    public void Reset()
    {
        BodyCount = 0;
        LineVertexCount = 0;
        MeshVertexCount = 0;
        MeshIndexCount = 0;
        VesselRadius = 0f;
    }
}
