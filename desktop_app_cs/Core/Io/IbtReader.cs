using Apache.Arrow.C;

namespace InfernoAnalyzer.Core.Io;

// Reads iRacing .ibt files through `libibt-ffi`, the same way `XrkReader` reads AIM files. The metadata is the
// document Python's `LogFile.metadata` holds: the header fields, the raw session-info YAML, its parse
// (`session_info`, `car_setup`, `sectors`, nested, so JSON text in `LogFile.Metadata`) and the entries derived
// from it (`driver_name`, `car_name`, `track_display_name`, weather, …).
public static class IbtReader
{
    public static LogFile Read(string path)
    {
        var handle = IbtNative.ibt_open_path(path, out var error);
        return Build(handle, error, path);
    }

    public static unsafe LogFile Read(ReadOnlySpan<byte> data, string fileName = "<bytes>")
    {
        nint handle;
        nint error;
        fixed (byte* p = data)
        {
            handle = IbtNative.ibt_open_bytes(p, (nuint)data.Length, out error);
        }

        return Build(handle, error, fileName);
    }

    public static string NativeVersion => IbtNative.Version;

    private static LogFile Build(nint handle, nint error, string fileName)
    {
        if (handle == nint.Zero)
        {
            var message = IbtNative.TakeString(error);
            throw new InvalidDataException(message.Length > 0 ? message : $"libibt could not read {fileName}");
        }

        return NativeSessionReader.Read(new Session(handle), fileName, "libibt");
    }

    private sealed unsafe class Session(nint handle) : INativeSession
    {
        public int ChannelCount => (int)IbtNative.ibt_channel_count(handle);
        public string ChannelName(int index) => IbtNative.TakeString(IbtNative.ibt_channel_name(handle, (nuint)index));
        public int ExportChannel(int index, CArrowArrayStream* stream) => IbtNative.ibt_channel_stream(handle, (nuint)index, stream);
        public int ExportLaps(CArrowArrayStream* stream) => IbtNative.ibt_laps_stream(handle, stream);
        public string MetadataJson => IbtNative.TakeString(IbtNative.ibt_metadata_json(handle));
        public void Dispose() => IbtNative.ibt_close(handle);
    }
}
