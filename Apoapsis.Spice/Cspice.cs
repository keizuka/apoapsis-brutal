using System.Runtime.InteropServices;
using Apoapsis.Core;

namespace Apoapsis.Spice;

/// <summary>
/// Façade sûre de CSPICE. CSPICE n'est pas réentrant : tous les appels passent
/// par un verrou unique, et une erreur NAIF devient une <see cref="SpiceException"/>
/// (mode « RETURN » au lieu d'arrêter le processus).
///
/// Unités renvoyées : mètres, m/s (CSPICE travaille en km).
/// </summary>
public static unsafe class Cspice
{
    /// <summary>Noyaux génériques chargés par <see cref="LoadDefault"/>.</summary>
    public static readonly string[] DefaultKernels = ["naif0012.tls", "pck00011.tpc", "gm_de440.tpc", "de440s.bsp"];

    private static readonly Lock Gate = new();
    private static bool _initialized;

    /// <summary>Vrai si libcspice.so a pu être chargée.</summary>
    public static bool IsAvailable
    {
        get
        {
            try
            {
                EnsureInit();
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
        }
    }

    private static void EnsureInit()
    {
        lock (Gate)
        {
            if (_initialized)
                return;
            fixed (byte* action = "RETURN\0"u8)
                Native.erract_c("SET", 0, action);
            fixed (byte* list = "NONE\0"u8)
                Native.errprt_c("SET", 0, list);
            _initialized = true;
        }
    }

    /// <summary>À appeler sous le verrou, juste après un appel CSPICE.</summary>
    private static void Check()
    {
        if (Native.failed_c() == 0)
            return;
        var shrt = stackalloc byte[64];
        var lng = stackalloc byte[1841];
        Native.getmsg_c("SHORT", 64, shrt);
        Native.getmsg_c("LONG", 1841, lng);
        Native.reset_c();
        throw new SpiceException(CString(shrt), CString(lng));
    }

    private static string CString(byte* p) => Marshal.PtrToStringUTF8((nint)p) ?? "";

    /// <summary>
    /// Dossier data/spice : cherché en remontant depuis l'exécutable
    /// (bin/Debug/net10.0 → racine du dépôt). Null s'il est introuvable.
    /// </summary>
    public static string? FindKernelDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "data", "spice");
            if (File.Exists(Path.Combine(candidate, DefaultKernels[^1])))
                return candidate;
        }
        return null;
    }

    /// <summary>Charge les noyaux génériques. Faux si la bibliothèque ou les noyaux manquent.</summary>
    public static bool LoadDefault()
    {
        if (!IsAvailable || FindKernelDirectory() is not { } dir)
            return false;
        foreach (var k in DefaultKernels)
            Furnish(Path.Combine(dir, k));
        return true;
    }

    public static void Furnish(string path)
    {
        EnsureInit();
        lock (Gate)
        {
            Native.furnsh_c(path);
            Check();
        }
    }

    public static void ClearKernels()
    {
        EnsureInit();
        lock (Gate)
        {
            Native.kclear_c();
            Check();
        }
    }

    /// <summary>Chaîne de date (« 1969-07-20 20:17:40 UTC ») → secondes TDB depuis J2000.</summary>
    public static double StrToEt(string date)
    {
        EnsureInit();
        lock (Gate)
        {
            double et;
            Native.str2et_c(date, &et);
            Check();
            return et;
        }
    }

    /// <summary>Secondes TDB depuis J2000 → date UTC calendaire (format « C » de et2utc_c).</summary>
    public static string EtToUtc(double et, int precision = 0)
    {
        EnsureInit();
        lock (Gate)
        {
            var buf = stackalloc byte[64];
            Native.et2utc_c(et, "C", precision, 64, buf);
            Check();
            return CString(buf);
        }
    }

    /// <summary>
    /// État (position m, vitesse m/s) de <paramref name="target"/> vu de
    /// <paramref name="observer"/>, axes <paramref name="frame"/>, sans correction
    /// d'aberration — repère SPICE brut (Z nord), cf. <see cref="ToGodot"/>.
    /// </summary>
    public static (DVec3 Position, DVec3 Velocity) State(string target, double et, string observer, string frame = "ECLIPJ2000")
    {
        EnsureInit();
        lock (Gate)
        {
            var s = stackalloc double[6];
            double lt;
            Native.spkezr_c(target, et, frame, "NONE", observer, s, &lt);
            Check();
            return (new DVec3(s[0], s[1], s[2]) * 1000.0, new DVec3(s[3], s[4], s[5]) * 1000.0);
        }
    }

    /// <summary>Matrice de rotation 3×3 (ligne par ligne) de <paramref name="from"/> vers <paramref name="to"/>.</summary>
    public static double[,] Pxform(string from, string to, double et)
    {
        EnsureInit();
        lock (Gate)
        {
            var m = stackalloc double[9];
            Native.pxform_c(from, to, et, m);
            Check();
            var r = new double[3, 3];
            for (var i = 0; i < 9; i++)
                r[i / 3, i % 3] = m[i];
            return r;
        }
    }

    /// <summary>Constante d'un corps dans le pool de noyaux (ex. « EARTH », « RADII » → km).</summary>
    public static double[] BodyValues(string body, string item)
    {
        EnsureInit();
        lock (Gate)
        {
            var v = stackalloc double[16];
            long n;
            Native.bodvrd_c(body, item, 16, &n, v);
            Check();
            return new ReadOnlySpan<double>(v, (int)n).ToArray();
        }
    }

    /// <summary>Repère SPICE (Z nord) → repère du jeu (Y nord), comme universe.gd.</summary>
    public static DVec3 ToGodot(DVec3 v) => new(v.X, v.Z, -v.Y);
}
