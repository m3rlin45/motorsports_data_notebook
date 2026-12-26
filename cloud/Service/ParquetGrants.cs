using System.Text.Json.Nodes;

namespace InfernoCloud.Service;

/// <summary>The caller checks live access before releasing these bearer links. Never log them.</summary>
public sealed class ParquetGrants(GoogleApi api, string project)
{
    private const int MaxShards = 64;

    private Task<string> SignAsync(string bucket, string name, CancellationToken cancel) =>
        SignedGet.CreateAsync(api, $"parquet-reader@{project}.iam.gserviceaccount.com", bucket, name,
            DateTimeOffset.UtcNow, 300, cancel);

    public Task<string> SampleAsync(Guid team, Guid recording, CancellationToken cancel) =>
        SignAsync($"{project}-samples", $"t/{team:D}/parsed/samples/recording_id={recording:D}/samples.parquet", cancel);

    // BigQuery expands the wildcard in part-*.parquet to a zero-based twelve-digit shard number.
    public async Task<string[]> ExportAsync(string prefix, CancellationToken cancel)
    {
        var parts = prefix.Split('/');
        if (parts.Length != 5 || !Guid.TryParseExact(parts[1], "D", out var team)
            || !Guid.TryParseExact(parts[3], "N", out var selection) || prefix != $"t/{team:D}/selections/{selection:N}/")
            throw new AttemptFailed("Invalid selection prefix.");

        var bucket = $"{project}-selections";
        var list = await api.JsonAsync(HttpMethod.Get,
            $"https://storage.googleapis.com/storage/v1/b/{bucket}/o?prefix={Uri.EscapeDataString(prefix)}&fields=items(name),nextPageToken&maxResults={MaxShards + 1}",
            null, "listing selection shards", cancel);
        if (list["nextPageToken"] is not null || list["items"] is not JsonArray { Count: > 0 and <= MaxShards } items)
            throw new AttemptFailed("Missing or oversized selection.");

        // The listing is ordered by object name. Reject incomplete and unexpected results before signing.
        var names = new string[items.Count];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = $"{prefix}part-{i:D12}.parquet";
            if ((string?)items[i]?["name"] != names[i])
                throw new AttemptFailed("Unexpected selection shard.");
        }
        var links = new string[names.Length];
        for (var i = 0; i < links.Length; i++)
            links[i] = await SignAsync(bucket, names[i], cancel);
        return links;
    }
}
