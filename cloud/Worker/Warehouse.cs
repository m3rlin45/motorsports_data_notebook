using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>One immutable Parquet per recording. BigQuery reads the samples and the first row's facts in place.</summary>
public sealed class Warehouse(GoogleApi api, string project, string location, string bucket, string? connection = null)
{
    private const string Host = "https://bigquery.googleapis.com/";

    private const string Tables = """
        CREATE OR REPLACE EXTERNAL TABLE {dataset}.sample_file (
            channel STRING, ord INT64, tick_ms INT64, f FLOAT64, i INT64, facts STRING
        ) {connection}WITH PARTITION COLUMNS (recording_id STRING)
        OPTIONS (format = 'PARQUET', uris = ['{files}/*'], hive_partition_uri_prefix = '{files}');

        CREATE OR REPLACE VIEW {dataset}.recording AS
        WITH one AS (
            SELECT recording_id, PARSE_JSON(facts, wide_number_mode=>'round') AS r FROM {dataset}.sample_file WHERE facts IS NOT NULL
        )
        SELECT recording_id, STRING(r.fingerprint) AS fingerprint, STRING(r.decoder) AS decoder,
            JSON_VALUE(r.device_serial) AS device_serial, TIMESTAMP_MILLIS(LAX_INT64(r.t0_utc)) AS t0_utc,
            STRING(r.clock_source) AS clock_source, PARSE_JSON(STRING(r.clock)) AS clock,
            INT64(r.duration_ms) AS duration_ms, INT64(r.count) AS count,
            ARRAY(SELECT AS STRUCT STRING(c.name) AS name, STRING(c.type) AS type, JSON_VALUE(c.units) AS units,
                LAX_BOOL(c.interpolate) AS interpolate, INT64(c.count) AS count, INT64(c.invalid) AS invalid,
                INT64(c.not_a_number) AS not_a_number, LAX_INT64(c.first_ms) AS first_ms, LAX_INT64(c.last_ms) AS last_ms,
                LAX_FLOAT64(c.rate_hz) AS rate_hz, INT64(c.gaps) AS gaps, INT64(c.ties) AS ties, INT64(c.backward) AS backward,
                PARSE_JSON(STRING(c.logged)) AS logged FROM UNNEST(JSON_QUERY_ARRAY(r.channels)) c) AS channels,
            ARRAY(SELECT AS STRUCT INT64(l.num) AS num, JSON_VALUE(l.kind) AS kind, INT64(l.start_ms) AS start_ms,
                INT64(l.end_ms) AS end_ms FROM UNNEST(JSON_QUERY_ARRAY(r.laps)) l) AS laps,
            JSON_VALUE(r.layout_id) AS layout_id, JSON_VALUE(r.verdict) AS verdict, JSON_VALUE(r.outside_windows) AS outside_windows,
            JSON_QUERY_ARRAY(r.bindings) AS bindings, JSON_QUERY_ARRAY(r.intervals) AS intervals
        FROM one;

        CREATE OR REPLACE VIEW {dataset}.channel AS
        SELECT recording_id, c.* FROM {dataset}.recording, UNNEST(channels) c;
        CREATE OR REPLACE VIEW {dataset}.logger_lap AS
        SELECT recording_id, l.* FROM {dataset}.recording, UNNEST(laps) l;
        CREATE OR REPLACE VIEW {dataset}.sample AS
        SELECT s.recording_id, s.channel, s.ord, s.tick_ms, s.f, s.i,
            TIMESTAMP_ADD(r.t0_utc, INTERVAL s.tick_ms MILLISECOND) AS utc
        FROM {dataset}.sample_file s JOIN {dataset}.recording r USING (recording_id);

        CREATE OR REPLACE VIEW {dataset}.structure AS
        SELECT recording_id, layout_id, verdict, outside_windows,
            IF(intervals IS NULL, laps, ARRAY(SELECT AS STRUCT INT64(l.num) AS num, JSON_VALUE(l.kind) AS kind,
                INT64(l.start_ms) AS start_ms, INT64(l.end_ms) AS end_ms FROM UNNEST(intervals) l)) AS intervals,
            ARRAY(SELECT AS STRUCT c.name, JSON_VALUE(b.canonical) AS canonical, JSON_VALUE(b.family) AS family,
                  c.interpolate, c.units, c.type
                  FROM UNNEST(channels) c LEFT JOIN UNNEST(bindings) b ON c.name = JSON_VALUE(b.name)) AS channels
        FROM {dataset}.recording;
        """;

    // Parquet of no rows and one column, which no table names.
    private static readonly byte[] NoRows = Convert.FromBase64String(
        "UEFSMRUEFQAVAEwVABUAEgAAFQQZLDUAGAZzY2hlbWEVAgAVAiUCGARub25lABYAGRwZHCYAHBUCGSUABhkYBG5vbmUVABYAFhwWHCYA" +
        "JggpHBUEFQAVAgAAABYcFgAmCBYcACggcGFycXVldC1jcHAtYXJyb3cgdmVyc2lvbiAyMi4wLjAZHBwAAAB6AAAAUEFSMQ==");

    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(3);

    private readonly string datasets = $"{Host}bigquery/v2/projects/{project}/datasets";

    private string Objects => $"https://storage.googleapis.com/storage/v1/b/{bucket}/o";

    public static string DatasetOf(Guid team) => $"team_{team:N}";

    private static string Folder(Guid team) => $"t/{team:D}/parsed/logger";

    internal static string NameOf(Guid team, Guid id) => $"{Folder(team)}/recording_id={id:D}/samples.parquet";

    // New recordings are already in place. Two originals can yield the same recording. On a restore or
    // duplicate, let storage fill a missing canonical object directly, preserving any live generation.
    public async Task AcceptAsync(Guid team, Guid ticket, Guid recording, CancellationToken cancel)
    {
        var uploaded = $"{Objects}/{Uri.EscapeDataString(NameOf(team, ticket))}";
        using var file = await api.SendAsync(HttpMethod.Get, $"{uploaded}?fields=size", null, cancel);
        var info = await GoogleApi.ReadAsync(file, "finding a recording", cancel);
        if (!long.TryParse((string?)info["size"], out var size) || size <= 0)
        {
            throw new AttemptFailed("Missing recording size.");
        }

        if (recording != ticket)
        {
            var target = Uri.EscapeDataString(NameOf(team, recording));
            using var copy = await api.SendAsync(HttpMethod.Post, $"{uploaded}/copyTo/b/{bucket}/o/{target}?ifGenerationMatch=0", null, cancel);
            if (copy.StatusCode != HttpStatusCode.PreconditionFailed)
            {
                await GoogleApi.ReadAsync(copy, "restoring a recording", cancel);
            }

            await DeleteAsync(team, ticket, cancel);
        }

        await PublishViewsAsync(team, cancel);
    }

    // The worker can stop after the final create-only write. The daily check repairs the views too.
    public async Task PublishViewsAsync(Guid team, CancellationToken cancel)
    {
        var source = DatasetOf(team);
        var clause = string.IsNullOrWhiteSpace(connection) ? "" : $"WITH CONNECTION `{connection}` ";
        var tables = Tables.Replace("{files}", $"gs://{bucket}/{Folder(team)}", StringComparison.Ordinal)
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

    // Keep the external table readable even after the last recording leaves (#1143).
    public async Task RemoveAsync(Guid team, Guid recording, CancellationToken cancel)
    {
        await StoreAsync($"{Folder(team)}/recording_id=none/none.parquet", NoRows, cancel);
        await DeleteAsync(team, recording, cancel);
    }

    public async Task DeleteAsync(Guid team, Guid recording, CancellationToken cancel)
    {
        using var gone = await api.SendAsync(HttpMethod.Delete, $"{Objects}/{Uri.EscapeDataString(NameOf(team, recording))}", null, cancel);
        if (gone.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotFound))
        {
            throw new AttemptFailed($"Google answered {(int)gone.StatusCode} to removing a recording.");
        }
    }

    public async Task<HashSet<Guid>> ListAsync(Guid team, CancellationToken cancel)
    {
        var (found, page) = (new HashSet<Guid>(), "");
        do
        {
            var list = await api.JsonAsync(HttpMethod.Get, $"{Objects}?prefix={Uri.EscapeDataString(Folder(team) + "/")}&fields=items(name),nextPageToken&pageToken={Uri.EscapeDataString(page)}",
                null, "listing recordings", cancel);
            foreach (var item in list["items"]?.AsArray() ?? [])
            {
                var name = (string?)item?["name"] ?? "";
                if (Guid.TryParseExact(name.Split("recording_id=")[^1].Split('/')[0], "D", out var id)
                    && name == NameOf(team, id))
                {
                    found.Add(id);
                }
            }

            page = (string?)list["nextPageToken"] ?? "";
        } while (page.Length > 0);

        return found;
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
