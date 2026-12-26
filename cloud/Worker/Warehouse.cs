using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>
/// Puts a recording where its team's questions are answered (#437 E1). All that a logger's file told
/// stays in Cloud Storage as the Parquet the parser wrote, which BigQuery reads in place: the samples,
/// and one row of the clock, the channels and the laps. BigQuery holds no row of it. A recording shows
/// from the moment that second file is there, whole. A recording is known by its readings, so a file
/// already there holds the same ones and is never replaced.
/// </summary>
public sealed class Warehouse(GoogleApi api, string project, string location, string bucket, string? connection = null)
{
    private const string Host = "https://bigquery.googleapis.com/";

    // One broken file would fail the questions asked of all of them, so each is read apart first.
    private const string Files = """
        CREATE EXTERNAL TABLE IF NOT EXISTS {dataset}.sample_{which} (
            channel STRING, ord INT64, tick_ms INT64, f FLOAT64, i INT64
        ) {connection}WITH PARTITION COLUMNS (recording_id STRING)
        OPTIONS (format = 'PARQUET', uris = ['{files}/samples/*'], hive_partition_uri_prefix = '{files}/samples');
        CREATE EXTERNAL TABLE IF NOT EXISTS {dataset}.recording_{which} (
            fingerprint STRING, decoder STRING, device_serial STRING, t0_utc TIMESTAMP, clock_source STRING,
            clock STRING, duration_ms INT64, count INT64,
            channels ARRAY<STRUCT<name STRING, type STRING, units STRING, interpolate BOOL, count INT64,
                invalid INT64, not_a_number INT64, first_ms INT64, last_ms INT64, rate_hz FLOAT64,
                gaps INT64, ties INT64, backward INT64, logged STRING>>,
            laps ARRAY<STRUCT<num INT64, kind STRING, start_ms INT64, end_ms INT64>>
        ) {connection}WITH PARTITION COLUMNS (recording_id STRING)
        OPTIONS (format = 'PARQUET', enable_list_inference = true, uris = ['{files}/recordings/*'],
            hive_partition_uri_prefix = '{files}/recordings');
        CREATE EXTERNAL TABLE IF NOT EXISTS {dataset}.structure_v2_{which} (
            fingerprint STRING, revision INT64, layout_id STRING, verdict STRING, outside_windows STRING,
            bindings ARRAY<STRUCT<name STRING, canonical STRING, family STRING>>,
            intervals ARRAY<STRUCT<num INT64, kind STRING, start_ms INT64, end_ms INT64>>
        ) {connection}WITH PARTITION COLUMNS (recording_id STRING)
        OPTIONS (format = 'PARQUET', enable_list_inference = true, uris = ['{files}/structure-v2/*'],
            hive_partition_uri_prefix = '{files}/structure-v2');
        """;

    // Made in this order: the last one there means that all are.
    private const string Views = """
        CREATE VIEW IF NOT EXISTS {dataset}.recording AS
        SELECT * EXCEPT (channels, laps) REPLACE (PARSE_JSON(clock) AS clock) FROM {dataset}.recording_file;
        CREATE VIEW IF NOT EXISTS {dataset}.channel AS
        SELECT recording_id, c.* REPLACE (PARSE_JSON(c.logged) AS logged) FROM {dataset}.recording_file, UNNEST(channels) c;
        -- The laps as the logger marked them, on the recording's clock. The laps of the analysis are computed.
        CREATE VIEW IF NOT EXISTS {dataset}.logger_lap AS
        SELECT recording_id, l.* FROM {dataset}.recording_file, UNNEST(laps) l;
        CREATE VIEW IF NOT EXISTS {dataset}.sample AS
        SELECT s.recording_id, s.channel, s.ord, s.tick_ms, s.f, s.i,
            TIMESTAMP_ADD(r.t0_utc, INTERVAL s.tick_ms MILLISECOND) AS utc
        FROM {dataset}.sample_file s JOIN {dataset}.recording_file r ON r.recording_id = s.recording_id;
        """;

    private const string Structure = """
        CREATE OR REPLACE VIEW {dataset}.structure AS
        SELECT recording_id, layout_id, intervals, verdict, outside_windows,
            ARRAY(SELECT AS STRUCT c.name, b.canonical, b.family, c.interpolate, c.units, c.type
                  FROM UNNEST(channels) c LEFT JOIN UNNEST(bindings) b ON c.name = b.name) AS channels
        FROM {dataset}.recording_file JOIN {dataset}.structure_v2_file USING (recording_id, fingerprint)
        WHERE revision = 2 AND verdict IS NOT NULL;
        """;

    // The files against each other, and against what the main database was told.
    private const string Check = """
        ASSERT (
            SELECT COUNT(*) = 1 AND LOGICAL_AND(fingerprint = @fingerprint AND decoder = @decoder
                AND device_serial IS NOT DISTINCT FROM @serial AND t0_utc IS NOT DISTINCT FROM TIMESTAMP_MILLIS(@t0)
                AND clock_source = @clock_source AND PARSE_JSON(clock) IS NOT NULL
                AND duration_ms = @duration AND count = @count
                AND count = (SELECT SUM(c.count) FROM UNNEST(channels) c WHERE PARSE_JSON(c.logged) IS NOT NULL)
                AND NOT EXISTS (SELECT 1 FROM UNNEST(laps) WHERE num < 0 OR end_ms < start_ms))
            FROM recording_unchecked WHERE recording_id = @id
        ) AS 'the recording is not whole';
        ASSERT (
            SELECT COUNT(*) = 1 AND LOGICAL_AND(fingerprint = @fingerprint AND revision = 2
                AND (verdict IS NULL OR (PARSE_JSON(verdict) IS NOT NULL AND PARSE_JSON(outside_windows) IS NOT NULL))
                AND NOT EXISTS (SELECT 1 FROM UNNEST(intervals) WHERE num < 0 OR end_ms <= start_ms))
            FROM structure_v2_unchecked WHERE recording_id = @id
        ) AS 'the structure is not whole';
        ASSERT NOT EXISTS (
            SELECT 1 FROM (
                SELECT channel AS name, COUNT(tick_ms) AS count, MAX(ord) + 1 AS ords, COUNTIF(f IS NULL AND i IS NULL) AS invalid
                FROM sample_unchecked WHERE recording_id = @id GROUP BY channel
            ) s FULL JOIN (
                SELECT c.name, c.count, c.invalid FROM recording_unchecked, UNNEST(channels) c
                WHERE recording_id = @id AND c.count > 0
            ) c USING (name)
            WHERE NOT COALESCE(s.count = c.count AND s.ords = c.count AND s.invalid = c.invalid, FALSE)
        ) AS 'the samples are not whole';
        """;

    // Parquet of no rows and one column, which no table names.
    private static readonly byte[] NoRows = Convert.FromBase64String(
        "UEFSMRUEFQAVAEwVABUAEgAAFQQZLDUAGAZzY2hlbWEVAgAVAiUCGARub25lABYAGRwZHCYAHBUCGSUABhkYBG5vbmUVABYAFhwWHCYA" +
        "JggpHBUEFQAVAgAAABYcFgAmCBYcACggcGFycXVldC1jcHAtYXJyb3cgdmVyc2lvbiAyMi4wLjAZHBwAAAB6AAAAUEFSMQ==");

    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(3);

    private readonly string datasets = $"{Host}bigquery/v2/projects/{project}/datasets";

    private string Objects => $"https://storage.googleapis.com/storage/v1/b/{bucket}/o";

    public static string DatasetOf(Guid team) => $"team_{team:N}";

    /// <summary>The files of a whole recording.</summary>
    public const int FilesEach = 3;

    private static string FilesOf(Guid team) => $"t/{team:D}/parsed";

    private static string UncheckedOf(Guid team) => $"t/{team:D}/unchecked";

    public async Task LoadAsync(Guid team, Guid recording, ParserReply.Parsed parsed, CancellationToken cancel)
    {
        var (dataset, attempt, row) = (DatasetOf(team), Guid.NewGuid(), parsed.Row);
        var ready = await HasAsync(dataset, "structure", cancel);
        // BigQuery makes no table over a place with no file, so each table is made once a file is there.
        await StoreAsync(UncheckedOf(team), attempt, ".unchecked", parsed, cancel);
        if (!ready)
        {
            await MakeDatasetAsync(dataset, cancel);
        }

        await MakeAsync(dataset, "structure_v2_unchecked", FilesIn("unchecked", UncheckedOf(team)), cancel);

        var wrong = await QueryAsync(dataset, Check, cancel,
            ("id", "STRING", attempt.ToString("D")), ("fingerprint", "STRING", row.Fingerprint), ("decoder", "STRING", parsed.Decoder),
            ("serial", "STRING", row.DeviceSerial), ("t0", "INT64", row.T0UtcMs?.ToString()), ("clock_source", "STRING", row.ClockSource),
            ("count", "INT64", row.Samples.ToString()), ("duration", "INT64", row.DurationMs.ToString()));
        if (wrong is not null)
        {
            throw Failed("checking a recording", wrong);
        }

        await StoreAsync(FilesOf(team), recording, "", parsed, cancel);
        if (!ready)
        {
            await PublishViewsAsync(team, cancel);
        }
    }

    // The worker can stop after the final create-only write. The daily check repairs the views too.
    public async Task PublishViewsAsync(Guid team, CancellationToken cancel)
    {
        var source = DatasetOf(team);
        await MakeAsync(source, "structure", FilesIn("file", FilesOf(team)) + Views + "\n" + Structure, cancel);
        if (string.IsNullOrWhiteSpace(connection))
        {
            return;
        }

        var dataset = TelemetryQuery.Dataset(team);
        var sources = (FilesIn("file", FilesOf(team), $"WITH CONNECTION `{connection}` ") + "\n" + Structure)
            .Replace("{dataset}.", "{dataset}.scoped_", StringComparison.Ordinal);
        var sql = sources + "\n" + TelemetryQuery.Views(team);
        // Mark the last successful script on an existing view. A partial run never advances the version.
        var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
        if (!await HasAsync(dataset, "laps", cancel, version))
        {
            await MakeDatasetAsync(dataset, cancel);
            await MakeAsync(dataset, "laps", sql.Replace("{dataset}", source, StringComparison.Ordinal)
                + $"\nALTER VIEW `{dataset}.laps` SET OPTIONS(description='{version}');", cancel, version);
        }
        await AuthorizeAsync(source, dataset, cancel);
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

    private string FilesIn(string which, string under, string clause = "") => Files.Replace("{which}", which, StringComparison.Ordinal)
        .Replace("{connection}", clause, StringComparison.Ordinal)
        .Replace("{files}", $"gs://{bucket}/{under}", StringComparison.Ordinal);

    private static (string Samples, string Facts, string Structure) NamesOf(string under, Guid id) =>
        ($"{under}/samples/recording_id={id:D}/samples.parquet", $"{under}/recordings/recording_id={id:D}/recording.parquet",
            $"{under}/structure-v2/recording_id={id:D}/structure.parquet");

    /// <summary>
    /// Removes a recording, first the file that shows it. Nothing deleted is kept (infra/modules/platform/imports.tf).
    /// BigQuery fails a question asked of a place with no file (#1143), so one of no rows is left in each.
    /// </summary>
    public async Task RemoveAsync(Guid team, Guid recording, CancellationToken cancel)
    {
        await StoreAsync($"{FilesOf(team)}/samples/recording_id=none/none.parquet", NoRows, cancel);
        await StoreAsync($"{FilesOf(team)}/recordings/recording_id=none/none.parquet", NoRows, cancel);
        await StoreAsync($"{FilesOf(team)}/structure-v2/recording_id=none/none.parquet", NoRows, cancel);
        var (samples, facts, structure) = NamesOf(FilesOf(team), recording);
        foreach (var name in (string[])[facts, structure, samples])
        {
            using var gone = await api.SendAsync(HttpMethod.Delete, $"{Objects}/{Uri.EscapeDataString(name)}", null, cancel);
            if (gone.StatusCode is not (HttpStatusCode.NoContent or HttpStatusCode.NotFound))
            {
                throw new AttemptFailed($"Google answered {(int)gone.StatusCode} to removing a recording.");
            }
        }
    }

    /// <summary>How many files are stored of each of a team's recordings.</summary>
    public async Task<Dictionary<Guid, int>> ListAsync(Guid team, CancellationToken cancel)
    {
        var (found, page) = (new Dictionary<Guid, int>(), "");
        do
        {
            var list = await api.JsonAsync(HttpMethod.Get, $"{Objects}?prefix={Uri.EscapeDataString(FilesOf(team) + "/")}&fields=items(name),nextPageToken&pageToken={Uri.EscapeDataString(page)}",
                null, "listing recordings", cancel);
            foreach (var item in list["items"]?.AsArray() ?? [])
            {
                var name = (string?)item?["name"] ?? "";
                if (Guid.TryParseExact(name.Split("recording_id=")[^1].Split('/')[0], "D", out var id)
                    && NamesOf(FilesOf(team), id) is var (samples, facts, structure)
                    && (name == samples || name == facts || name == structure))
                {
                    found[id] = found.GetValueOrDefault(id) + 1;
                }
            }

            page = (string?)list["nextPageToken"] ?? "";
        } while (page.Length > 0);

        return found;
    }

    // The native pair stays immutable across replays. A structure becomes visible in one create-only write.
    private async Task StoreAsync(string under, Guid id, string ending, ParserReply.Parsed parsed, CancellationToken cancel)
    {
        var (samples, facts, structure) = NamesOf(under, id);
        await StoreAsync(samples + ending, parsed.Samples, cancel);
        await StoreAsync(facts + ending, parsed.Facts, cancel);
        await StoreAsync(structure + ending, parsed.Structure, cancel);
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

    // A new team's first files come together, and BigQuery refuses many of those who make one table at once.
    private async Task MakeAsync(string dataset, string last, string tables, CancellationToken cancel, string? version = null)
    {
        for (var tries = 1; !await HasAsync(dataset, last, cancel, version); tries++)
        {
            if (await QueryAsync(dataset, tables, cancel) is not { } error)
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

    private async Task<bool> HasAsync(string dataset, string table, CancellationToken cancel, string? version = null)
    {
        using var last = await api.SendAsync(HttpMethod.Get, $"{datasets}/{dataset}/tables/{table}", null, cancel);
        if (last.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        var found = await GoogleApi.ReadAsync(last, "looking for the tables", cancel);
        if (version != null)
        {
            return (string?)found["description"] == version;
        }

        // A team may already have the first structure view over recording_v2_file.
        return table != "structure" || ((string?)found["view"]?["query"])?.Contains(".structure_v2_file", StringComparison.Ordinal) == true;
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
    private async Task<string?> QueryAsync(string dataset, string text, CancellationToken cancel, params (string Name, string Type, string? Value)[] values)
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
                    ["parameterMode"] = "NAMED",
                    ["queryParameters"] = new JsonArray([.. values.Select(value => new JsonObject
                    {
                        ["name"] = value.Name,
                        ["parameterType"] = new JsonObject { ["type"] = value.Type },
                        ["parameterValue"] = new JsonObject { ["value"] = value.Value },
                    })]),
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
