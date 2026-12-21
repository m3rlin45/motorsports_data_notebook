using Apache.Arrow;
using Apache.Arrow.C;

namespace InfernoAnalyzer.Core.Io;

// The shape both parser FFI libraries expose: an opaque session handle, channels and laps as Arrow array streams,
// metadata as JSON.
internal interface INativeSession : IDisposable
{
    int ChannelCount { get; }

    string ChannelName(int index);

    unsafe int ExportChannel(int index, CArrowArrayStream* stream);

    unsafe int ExportLaps(CArrowArrayStream* stream);

    string MetadataJson { get; }
}

internal static class NativeStatus
{
    public const int Ok = 0;

    public const int Index = 1;

    public const int Null = 2;

    public const int Panic = 3;

    public static string Describe(int code) => code switch
    {
        Ok => "no error",
        Index => "channel index out of range",
        Null => "null session or stream pointer",
        Panic => "the parser panicked",
        _ => $"unknown status {code}",
    };
}

internal static class NativeSessionReader
{
    public static unsafe LogFile Read(INativeSession session, string fileName, string parserName)
    {
        using (session)
        {
            var count = session.ChannelCount;
            var channels = new List<Channel>(count);
            for (var i = 0; i < count; i++)
            {
                var name = session.ChannelName(i);
                var index = i;
                using var batch = ReadBatch(stream => session.ExportChannel(index, stream), name, parserName);
                if (ArrowConvert.ToChannel(batch, name) is { } channel)
                {
                    channels.Add(channel);
                }
            }

            using var lapsBatch = ReadBatch(session.ExportLaps, "laps", parserName);
            var laps = ArrowConvert.ToLaps(lapsBatch);
            var json = session.MetadataJson;
            return new LogFile(channels, laps, ArrowConvert.FlattenMetadata(json), fileName, json);
        }
    }

    private static unsafe RecordBatch ReadBatch(ExportStream export, string what, string parserName)
    {
        var stream = CArrowArrayStream.Create();
        try
        {
            var rc = export(stream);
            if (rc != NativeStatus.Ok)
            {
                throw new InvalidDataException($"{parserName} could not export {what}: {NativeStatus.Describe(rc)}");
            }

            using var reader = CArrowArrayStreamImporter.ImportArrayStream(stream);
            return reader.ReadNextRecordBatchAsync().GetAwaiter().GetResult()
                ?? throw new InvalidDataException($"{parserName} exported no data for {what}");
        }
        finally
        {
            CArrowArrayStream.Free(stream);
        }
    }

    private unsafe delegate int ExportStream(CArrowArrayStream* stream);
}
