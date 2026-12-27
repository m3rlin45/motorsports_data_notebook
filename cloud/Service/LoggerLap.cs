using Parquet;
using Parquet.Schema;

namespace InfernoCloud.Service;

// Native times stay on the logger clock. Grouping, numbering and visibility belong to the reader.
public sealed record LoggerLap(int Ord, int Session, int Num, string Kind, long StartMs, long EndMs)
{
    public const string BucketVariable = "INFERNO_SAMPLES";
    private const int MaxBytes = 4 << 20;
    private static readonly ParquetSchema Schema = new(
        new DataField<int>("ord"), new DataField<int>("session"), new DataField<int>("num"),
        new DataField<string>("kind", false), new DataField<long>("start_ms"), new DataField<long>("end_ms"));

    public static async Task<LoggerLap[]> FetchAsync(GoogleApi api, string bucket, Guid team, Guid recording,
        string? fingerprint, CancellationToken cancel)
    {
        var path = Uri.EscapeDataString(RecordingFiles.Laps(team, recording));
        // One whole-object GET selects exactly one generation. Never cache the result across requests.
        using var reply = await api.SendAsync(HttpMethod.Get,
            $"https://storage.googleapis.com/storage/v1/b/{bucket}/o/{path}?alt=media", null, cancel, headersOnly: true);
        if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentLength is not (> 0 and <= MaxBytes))
            throw new AttemptFailed("Cannot read logger laps.");
        await reply.Content.LoadIntoBufferAsync(MaxBytes, cancel);
        return await ReadAsync(await reply.Content.ReadAsStreamAsync(cancel), fingerprint, cancel);
    }

    public static async Task<LoggerLap[]> ReadAsync(Stream parquet, string? fingerprint, CancellationToken cancel)
    {
        try
        {
            await using var reader = await ParquetReader.CreateAsync(parquet, cancellationToken: cancel);
            if (reader.CustomMetadata.GetValueOrDefault("inferno.version") != "1"
                || reader.CustomMetadata.GetValueOrDefault("inferno.fingerprint") is not { Length: 64 } actual
                || !actual.All(char.IsAsciiHexDigitLower) || fingerprint != null && fingerprint != actual
                || !reader.Schema.Equals(Schema) || reader.Metadata?.NumRows is not (>= 0 and <= 100_000))
                throw new AttemptFailed("Unexpected logger lap file.");

            var fields = reader.Schema.GetDataFields();
            var laps = new LoggerLap[reader.Metadata.NumRows];
            int offset = 0;
            foreach (var group in reader.RowGroups)
            {
                if (group.RowCount < 0 || group.RowCount > laps.Length - offset
                    || group.RowGroup.TotalByteSize is < 0 or > MaxBytes)
                    throw new AttemptFailed("Invalid lap group.");
                int n = (int)group.RowCount;
                var order = new int[n];
                var sessions = new int[n];
                var numbers = new int[n];
                var kinds = new string[n];
                var starts = new long[n];
                var ends = new long[n];
                await group.ReadAsync<int>(fields[0], order, cancellationToken: cancel);
                await group.ReadAsync<int>(fields[1], sessions, cancellationToken: cancel);
                await group.ReadAsync<int>(fields[2], numbers, cancellationToken: cancel);
                await group.ReadAsync(fields[3], kinds, cancellationToken: cancel);
                await group.ReadAsync<long>(fields[4], starts, cancellationToken: cancel);
                await group.ReadAsync<long>(fields[5], ends, cancellationToken: cancel);
                for (int i = 0; i < n; i++, offset++)
                {
                    if (order[i] != offset || sessions[i] < 0 || string.IsNullOrEmpty(kinds[i]))
                        throw new AttemptFailed("Invalid lap row.");
                    laps[offset] = new(order[i], sessions[i], numbers[i], kinds[i], starts[i], ends[i]);
                }
            }
            if (offset != laps.Length) throw new AttemptFailed("Missing logger laps.");
            return laps;
        }
        catch (Exception failure) when (failure is not (AttemptFailed or OperationCanceledException))
        {
            throw new AttemptFailed("Unreadable logger laps.");
        }
    }
}
