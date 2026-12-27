using InfernoCloud.Service;
using Parquet;
using Parquet.Schema;

namespace InfernoCloud.Tests;

public static class LogLaps
{
    public static async Task<byte[]> FileAsync(string fingerprint, params LoggerLap[] laps)
    {
        using var buffer = new MemoryStream();
        var columns = new DataField[] {
            new DataField<int>("ord"), new DataField<int>("session"), new DataField<int>("num"),
            new DataField<string>("kind", false), new DataField<long>("start_ms"), new DataField<long>("end_ms")
        };
        var cancel = TestContext.Current.CancellationToken;
        await using (var writer = await ParquetWriter.CreateAsync(new ParquetSchema(columns), buffer,
            new ParquetOptions { CompressionMethod = CompressionMethod.None }, cancellationToken: cancel))
        {
            writer.CustomMetadata = new Dictionary<string, string> { ["inferno.version"] = "1", ["inferno.fingerprint"] = fingerprint };
            if (laps.Length > 0)
            {
                using var group = writer.CreateRowGroup();
                await group.WriteAsync<int>(columns[0], laps.Select(l => l.Ord).ToArray(), cancellationToken: cancel);
                await group.WriteAsync<int>(columns[1], laps.Select(l => l.Session).ToArray(), cancellationToken: cancel);
                await group.WriteAsync<int>(columns[2], laps.Select(l => l.Num).ToArray(), cancellationToken: cancel);
                await group.WriteAsync(columns[3], laps.Select(l => l.Kind).ToArray());
                await group.WriteAsync<long>(columns[4], laps.Select(l => l.StartMs).ToArray(), cancellationToken: cancel);
                await group.WriteAsync<long>(columns[5], laps.Select(l => l.EndMs).ToArray(), cancellationToken: cancel);
            }
        }
        return buffer.ToArray();
    }
}
