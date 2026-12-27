using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>Two immutable files per recording. BigQuery reads each schema from its own prefix.</summary>
public sealed class Warehouse(GoogleApi api, string project, string location, string bucket, string? connection = null)
{
    private const string Host = "https://bigquery.googleapis.com/";

    private static string Native()
    {
        using var data = typeof(Warehouse).Assembly.GetManifestResourceStream("Native.json")!;
        using var bytes = new MemoryStream();
        data.CopyTo(bytes);
        return Convert.ToBase64String(bytes.ToArray());
    }

    private static readonly string Tables = """
        CREATE OR REPLACE EXTERNAL TABLE {dataset}.sample_file (
            channel STRING, ord INT64, tick_ms INT64, f FLOAT64, i INT64, facts STRING
        ) {connection}WITH PARTITION COLUMNS (recording_id STRING)
        OPTIONS (format = 'PARQUET', uris = ['{files}/*'], hive_partition_uri_prefix = '{files}');

        CREATE OR REPLACE EXTERNAL TABLE {dataset}.lap_file (
            ord INT64, session INT64, num INT64, kind STRING, start_ms INT64, end_ms INT64
        ) {connection}WITH PARTITION COLUMNS (recording_id STRING)
        OPTIONS (format = 'PARQUET', uris = ['{lapfiles}/*'], hive_partition_uri_prefix = '{lapfiles}');

        CREATE OR REPLACE VIEW {dataset}.recording AS
        WITH one AS (
            SELECT recording_id, PARSE_JSON(facts, wide_number_mode=>'round') AS r FROM {dataset}.sample_file WHERE facts IS NOT NULL
        )
        SELECT recording_id, STRING(r.fingerprint) AS fingerprint, STRING(r.decoder) AS decoder,
            JSON_VALUE(r.device_serial) AS device_serial, TIMESTAMP_MILLIS(LAX_INT64(r.t0_utc)) AS t0_utc,
            STRING(r.clock_source) AS clock_source, PARSE_JSON(STRING(r.clock)) AS clock,
            INT64(r.duration_ms) AS duration_ms, INT64(r.count) AS count,
            ARRAY(SELECT AS STRUCT STRING(c.name) AS name, STRING(c.type) AS type, JSON_VALUE(c.units) AS units,
                LAX_BOOL(c.interpolate) AS interpolate, INT64(c.count) AS count,
                PARSE_JSON(STRING(c.logged)) AS logged FROM UNNEST(JSON_QUERY_ARRAY(r.channels)) c) AS channels,
            JSON_VALUE(r.declared.venue) AS venue
        FROM one;

        CREATE OR REPLACE VIEW {dataset}.structure AS
        WITH defaults AS (SELECT PARSE_JSON(CAST(FROM_BASE64('{native}') AS STRING)) AS d),
        laps AS (
            SELECT recording_id, ARRAY_AGG(STRUCT(ord, session, num, kind, start_ms, end_ms) ORDER BY ord) AS intervals
            FROM {dataset}.lap_file GROUP BY recording_id
        )
        SELECT recording_id, intervals,
            (SELECT JSON_VALUE(a.layout) FROM UNNEST(JSON_QUERY_ARRAY(d.layouts)) a
             WHERE JSON_VALUE(a.name)=REGEXP_REPLACE(LOWER(venue), r'[^a-z0-9]', '')) AS layout_id,
            ARRAY(SELECT AS STRUCT c.name, c.interpolate, c.units, c.type,
                IF(COUNT(*) OVER(PARTITION BY JSON_VALUE(a.canonical))=1,JSON_VALUE(a.canonical),NULL) AS canonical
                FROM UNNEST(channels) c LEFT JOIN UNNEST(JSON_QUERY_ARRAY(d.channels)) a
                ON STARTS_WITH(decoder,'libxrk ') AND c.name=JSON_VALUE(a.name)) AS channels
        FROM {dataset}.recording LEFT JOIN laps USING (recording_id) CROSS JOIN defaults;
        """.Replace("{native}", Native(), StringComparison.Ordinal);

    // Parquet of no rows and one column, which no table names.
    private static readonly byte[] NoRows = Convert.FromBase64String(
        "UEFSMRUEFQAVAEwVABUAEgAAFQQZLDUAGAZzY2hlbWEVAgAVAiUCGARub25lABYAGRwZHCYAHBUCGSUABhkYBG5vbmUVABYAFhwWHCYA" +
        "JggpHBUEFQAVAgAAABYcFgAmCBYcACggcGFycXVldC1jcHAtYXJyb3cgdmVyc2lvbiAyMi4wLjAZHBwAAAB6AAAAUEFSMQ==");

    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(3);

    private readonly string datasets = $"{Host}bigquery/v2/projects/{project}/datasets";

    private string Objects => $"https://storage.googleapis.com/storage/v1/b/{bucket}/o";

    public static string DatasetOf(Guid team) => $"team_{team:N}";

    private string ObjectAt(string name) => $"{Objects}/{Uri.EscapeDataString(name)}";

    // Read the small lap object with the same identity and format checks as the schedule.
    // The native converter creates the sample object last. Only a complete pair may enter the ledger.
    public async Task<LoggerLap[]> VerifyAsync(Guid team, Guid id, string fingerprint, CancellationToken cancel)
    {
        var info = await api.JsonAsync(HttpMethod.Get, $"{ObjectAt(RecordingFiles.Samples(team, id))}?fields=size",
            null, "finding recording samples", cancel);
        if (!long.TryParse((string?)info["size"], out var size) || size <= 0)
        {
            throw new AttemptFailed("Missing recording size.");
        }
        return await LoggerLap.FetchAsync(api, bucket, team, id, fingerprint, cancel);
    }

    // A duplicate or restore keeps its original ID. Both copies are create-only. An interrupted
    // copy can be retried even if one half already exists, and a concurrent winner must agree.
    public async Task AcceptAsync(Guid team, Guid ticket, Guid recording, string fingerprint, LoggerLap[] laps, CancellationToken cancel)
    {
        if (recording != ticket)
        {
            foreach (var name in Files)
            {
                var uploaded = ObjectAt(name(team, ticket));
                var target = Uri.EscapeDataString(name(team, recording));
                using var copy = await api.SendAsync(HttpMethod.Post, $"{uploaded}/copyTo/b/{bucket}/o/{target}?ifGenerationMatch=0", null, cancel);
                if (copy.StatusCode != HttpStatusCode.PreconditionFailed)
                {
                    await GoogleApi.ReadAsync(copy, "restoring a recording", cancel);
                }
            }

            var canonical = await VerifyAsync(team, recording, fingerprint, cancel);
            if (!laps.SequenceEqual(canonical))
            {
                throw new AttemptFailed("A duplicate disagrees with the stored laps.");
            }
            await DeleteAsync(team, ticket, cancel);
        }

        await PublishViewsAsync(team, cancel);
    }

    private static readonly Func<Guid, Guid, string>[] Files = [RecordingFiles.Laps, RecordingFiles.Samples];

    // The worker can stop after the final create-only write. The daily check repairs the views too.
    public async Task PublishViewsAsync(Guid team, CancellationToken cancel)
    {
        var source = DatasetOf(team);
        var clause = string.IsNullOrWhiteSpace(connection) ? "" : $"WITH CONNECTION `{connection}` ";
        var tables = Tables.Replace("{files}", $"gs://{bucket}/{RecordingFiles.Folder(team)}/logger", StringComparison.Ordinal)
            .Replace("{lapfiles}", $"gs://{bucket}/{RecordingFiles.Folder(team)}/laps", StringComparison.Ordinal)
            .Replace("{connection}", clause, StringComparison.Ordinal);
        await PublishAsync(source, "structure", tables, cancel);

        if (!string.IsNullOrWhiteSpace(connection))
        {
            var dataset = TelemetryQuery.Dataset(team);
            await PublishAsync(dataset, "laps", TelemetryQuery.Views(team), cancel);
            await AuthorizeAsync(source, dataset, cancel);
        }
    }

    // Mark the last successful script on an existing view. A partial run never advances the version.
    private async Task PublishAsync(string dataset, string last, string sql, CancellationToken cancel)
    {
        var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
        if (await HasAsync(dataset, last, cancel, version))
        {
            return;
        }

        await MakeDatasetAsync(dataset, cancel);
        var script = sql + $"\nALTER VIEW `{dataset}.{last}` SET OPTIONS(description='{version}');";
        for (var tries = 1; ; tries++)
        {
            if (await QueryAsync(dataset, script, cancel) is not { } error || await HasAsync(dataset, last, cancel, version))
            {
                return;
            }

            if (tries == 6)
            {
                throw Failed("making the tables", error);
            }

            await Task.Delay(Pause * (1 + Random.Shared.NextDouble()), cancel);
        }
    }

    private async Task AuthorizeAsync(string source, string dataset, CancellationToken cancel)
    {
        // A dataset patch replaces the entire ACL. Read conditional grants intact and never overwrite a concurrent edit.
        var address = $"{datasets}/{source}?accessPolicyVersion=3";
        var grant = new JsonObject
        {
            ["dataset"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset },
            ["targetTypes"] = new JsonArray("VIEWS"),
        };
        for (var tries = 1; ; tries++)
        {
            var current = await api.JsonAsync(HttpMethod.Get, address, null, "reading dataset access", cancel);
            var access = current["access"]?.AsArray() ?? throw new AttemptFailed("Missing dataset access list.");
            if (access.Any(entry => JsonNode.DeepEquals(entry?["dataset"], grant)))
            {
                return;
            }

            var etag = (string?)current["etag"];
            if (string.IsNullOrWhiteSpace(etag))
            {
                throw new AttemptFailed("Missing dataset ETag.");
            }

            access.Add(new JsonObject { ["dataset"] = grant.DeepClone() });
            var patch = new JsonObject { ["access"] = access.DeepClone() };
            using var reply = await api.SendAsync(HttpMethod.Patch, address, GoogleApi.Json(patch), cancel, etag);
            if (reply.StatusCode != HttpStatusCode.PreconditionFailed || tries == 3)
            {
                await GoogleApi.ReadAsync(reply, "authorizing telemetry views", cancel);
                return;
            }
        }
    }

    // Keep both external tables readable after the last recording leaves (#1143).
    public async Task RemoveAsync(Guid team, Guid recording, CancellationToken cancel)
    {
        foreach (string folder in new[] { "logger", "laps" })
        {
            await StoreAsync($"{RecordingFiles.Folder(team)}/{folder}/recording_id=none/none.parquet", NoRows, cancel);
        }
        await DeleteAsync(team, recording, cancel);
    }

    public async Task DeleteAsync(Guid team, Guid recording, CancellationToken cancel)
    {
        foreach (var name in Files)
        {
            using var gone = await api.SendAsync(HttpMethod.Delete, ObjectAt(name(team, recording)), null, cancel);
            if (gone.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotFound))
            {
                throw new AttemptFailed($"Google answered {(int)gone.StatusCode} to removing a recording.");
            }
        }
    }

    public async Task<(HashSet<Guid> Samples, HashSet<Guid> Laps)> ListAsync(Guid team, CancellationToken cancel)
    {
        var (samples, laps, page) = (new HashSet<Guid>(), new HashSet<Guid>(), "");
        do
        {
            var list = await api.JsonAsync(HttpMethod.Get, $"{Objects}?prefix={Uri.EscapeDataString(RecordingFiles.Folder(team) + "/")}&fields=items(name),nextPageToken&pageToken={Uri.EscapeDataString(page)}",
                null, "listing recordings", cancel);
            foreach (var item in list["items"]?.AsArray() ?? [])
            {
                var name = (string?)item?["name"] ?? "";
                if (!Guid.TryParseExact(name.Split("recording_id=")[^1].Split('/')[0], "D", out var id)) continue;
                if (name == RecordingFiles.Samples(team, id)) samples.Add(id);
                if (name == RecordingFiles.Laps(team, id)) laps.Add(id);
            }

            page = (string?)list["nextPageToken"] ?? "";
        } while (page.Length > 0);

        return (samples, laps);
    }

    private async Task StoreAsync(string name, ReadOnlyMemory<byte> content, CancellationToken cancel)
    {
        var bytes = new ReadOnlyMemoryContent(content);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.apache.parquet");
        using var stored = await api.SendAsync(HttpMethod.Post,
            $"https://storage.googleapis.com/upload/storage/v1/b/{bucket}/o?uploadType=media&ifGenerationMatch=0&name={Uri.EscapeDataString(name)}", bytes, cancel);
        if (stored.StatusCode != HttpStatusCode.PreconditionFailed)
        {
            await GoogleApi.ReadAsync(stored, "storing a recording", cancel);
        }
    }

    private async Task<bool> HasAsync(string dataset, string table, CancellationToken cancel, string version)
    {
        using var last = await api.SendAsync(HttpMethod.Get, $"{datasets}/{dataset}/tables/{table}", null, cancel);
        if (last.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        var found = await GoogleApi.ReadAsync(last, "looking for the tables", cancel);
        return (string?)found["description"] == version;
    }

    // For the team's first recording. Another load may be making it too.
    private async Task MakeDatasetAsync(string dataset, CancellationToken cancel)
    {
        var reference = new JsonObject { ["datasetReference"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset }, ["location"] = location };
        using var made = await api.SendAsync(HttpMethod.Post, datasets, GoogleApi.Json(reference), cancel);
        if (made.StatusCode != HttpStatusCode.Conflict)
        {
            await GoogleApi.ReadAsync(made, "making a dataset", cancel);
        }
    }

    // Null, or why the query failed: a word of BigQuery's. Its message can quote a team's data.
    private async Task<string?> QueryAsync(string dataset, string text, CancellationToken cancel)
    {
        var job = await api.JsonAsync(HttpMethod.Post, $"{Host}bigquery/v2/projects/{project}/jobs", new JsonObject
        {
            ["jobReference"] = new JsonObject { ["projectId"] = project, ["location"] = location },
            ["configuration"] = new JsonObject
            {
                ["query"] = new JsonObject
                {
                    ["query"] = text.Replace("{dataset}", dataset, StringComparison.Ordinal),
                    ["useLegacySql"] = false,
                    ["defaultDataset"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset },
                },
            },
        }, "starting a query", cancel);
        while ((string?)job["status"]?["state"] != "DONE")
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancel);
            var id = (string?)job["jobReference"]?["jobId"] ?? throw new AttemptFailed("BigQuery answered no job.");
            job = await api.JsonAsync(HttpMethod.Get, $"{Host}bigquery/v2/projects/{project}/jobs/{Uri.EscapeDataString(id)}?location={location}", null, "reading a job", cancel);
        }

        return job["status"]?["errorResult"] is { } error ? (string?)error["reason"] ?? "unknown" : null;
    }

    private static AttemptFailed Failed(string what, string why) => new($"BigQuery failed at {what}: {why}.");
}
