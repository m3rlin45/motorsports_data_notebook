using System.Runtime.InteropServices;
using Apache.Arrow.C;

namespace InfernoAnalyzer.Core.Io;

// P/Invoke surface of `libibt-ffi` (crate `crates/libibt-ffi` in the libibt repository since 0.2.0, library name
// `ibt_ffi`). Strings returned as pointers are owned by the caller and released with `ibt_string_free`; the stream
// exports return a `NativeStatus` code.
internal static unsafe partial class IbtNative
{
    private const string Library = "ibt_ffi";

    static IbtNative()
    {
        NativeLoader.EnsureRegistered(typeof(IbtNative).Assembly);
    }

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint ibt_open_path(string path, out nint error);

    [LibraryImport(Library)]
    public static partial nint ibt_open_bytes(byte* data, nuint length, out nint error);

    [LibraryImport(Library)]
    public static partial void ibt_close(nint session);

    [LibraryImport(Library)]
    public static partial nuint ibt_channel_count(nint session);

    [LibraryImport(Library)]
    public static partial nint ibt_channel_name(nint session, nuint index);

    [LibraryImport(Library)]
    public static partial nint ibt_metadata_json(nint session);

    [LibraryImport(Library)]
    public static partial int ibt_channel_stream(nint session, nuint index, CArrowArrayStream* stream);

    [LibraryImport(Library)]
    public static partial int ibt_laps_stream(nint session, CArrowArrayStream* stream);

    [LibraryImport(Library)]
    public static partial void ibt_string_free(nint s);

    [LibraryImport(Library)]
    public static partial nint ibt_version();

    public static string TakeString(nint s)
    {
        if (s == nint.Zero)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUTF8(s) ?? string.Empty;
        }
        finally
        {
            ibt_string_free(s);
        }
    }

    public static string Version => Marshal.PtrToStringUTF8(ibt_version()) ?? string.Empty;
}
