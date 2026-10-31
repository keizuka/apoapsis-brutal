using System.Runtime.InteropServices;

namespace Apoapsis.Spice;

/// <summary>
/// Appels CSPICE bruts (libcspice.so, cf. tools/setup_spice.sh), même principe
/// que les liaisons natives des paquets BRUTAL. SpiceInt = int (32 bits) sous Linux 64 bits comme sous Windows,
/// SpiceBoolean = int32, SpiceDouble = double.
/// </summary>
internal static unsafe partial class Native
{
    private const string Lib = "cspice";

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void erract_c(string op, int lenout, byte* action);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void errprt_c(string op, int lenout, byte* list);

    [LibraryImport(Lib)]
    internal static partial int failed_c();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void getmsg_c(string option, int lenout, byte* msg);

    [LibraryImport(Lib)]
    internal static partial void reset_c();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void furnsh_c(string file);

    [LibraryImport(Lib)]
    internal static partial void kclear_c();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void str2et_c(string str, double* et);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void et2utc_c(double et, string format, int prec, int lenout, byte* utcstr);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void spkezr_c(string targ, double et, string @ref, string abcorr, string obs, double* starg, double* lt);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void pxform_c(string from, string to, double et, double* rotate);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial void bodvrd_c(string bodynm, string item, int maxn, int* dim, double* values);
}
