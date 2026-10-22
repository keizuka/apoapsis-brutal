using System.Runtime.InteropServices;

namespace Apoapsis.Agc;

/// <summary>Appels bruts de libyaagc.so (yaAGC + native/agc/agc_bridge.c).</summary>
internal static unsafe partial class Native
{
    private const string Lib = "yaagc";

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint agcb_create(string rope, int cm);

    [LibraryImport(Lib)]
    internal static partial void agcb_destroy(nint agc);

    [LibraryImport(Lib)]
    internal static partial void agcb_step(nint agc, int n);

    [LibraryImport(Lib)]
    internal static partial int agcb_poll_output(nint agc, int* channel, int* value);

    [LibraryImport(Lib)]
    internal static partial void agcb_write_input(nint agc, int channel, int value, int mask);

    [LibraryImport(Lib)]
    internal static partial int agcb_read_channel(nint agc, int channel);

    [LibraryImport(Lib)]
    internal static partial void agcb_key(nint agc, int code);

    [LibraryImport(Lib)]
    internal static partial void agcb_pro(nint agc, int pressed);

    [LibraryImport(Lib)]
    internal static partial void agcb_counter(nint agc, int counter, int type);

    [LibraryImport(Lib)]
    internal static partial int agcb_read_erasable(nint agc, int bank, int addr);

    [LibraryImport(Lib)]
    internal static partial void agcb_write_erasable(nint agc, int bank, int addr, int value);

    [LibraryImport(Lib)]
    internal static partial void agcb_uplink(nint agc, int value);
}
