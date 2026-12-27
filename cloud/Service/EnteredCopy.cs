using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;

namespace InfernoCloud.Service;

/// <summary>
/// Only the server appends facts on save. It cannot administer a dataset.
/// The jobs service provisions missing destinations and checks them against PostgreSQL.
/// The same insertAll request handles an after-commit send, gap repair and complete rebuild.
/// </summary>
public sealed partial class EnteredCopy(GoogleApi api, string project, string? samples = null)
{
    public const string Variable = "INFERNO_ENTERED_PROJECT";
    private const string Location = "asia-northeast1";
    private const string Log = "entered_rows";
    private readonly string root = $"https://bigquery.googleapis.com/bigquery/v2/projects/{project}";

    public static EnteredCopy? From(string? project, HttpClient http, string? samples = null) =>
        string.IsNullOrEmpty(project) ? null : new EnteredCopy(new GoogleApi(http, new MetadataIdentity(http)), project, samples);

    public static string Dataset(Guid team) => $"team_{team:N}";

    // insertId helps with retries, but is only a hint. Window BEFORE filtering
    // tombstones. Otherwise a retry of a superseded save would resurrect the row.
    internal static string Latest(string dataset) => $"""
        SELECT * FROM `{dataset}.{Log}`
        QUALIFY ROW_NUMBER() OVER (PARTITION BY kind, row_key ORDER BY data_version DESC, deleted DESC) = 1
        """;

    internal static string View(EnteredTable table, string dataset)
    {
        string Column(string key)
        {
            var extract = $"JSON_VALUE(payload, '$.{key}')";
            var type = EnteredTable.TypeOf(key);
            return (type == "STRING" ? extract : $"SAFE_CAST({extract} AS {type})") + $" AS `{key}`";
        }
        var fields = string.Join(", ", table.Names.Prepend("id").Select(Column));
        return $"""
            SELECT data_version, {fields}
            FROM ({Latest(dataset)}) WHERE kind='{table.Table}' AND NOT deleted
            """;
    }

    // #438 F9: use the same integer interval as ReviewData.Windows. The
    // origin and serial belong to the recording itself. A view can therefore
    // be created even before the first external sample table exists.
    internal static string StintWindows(string dataset) => $"""
        WITH fragments AS (
            SELECT * FROM `{dataset}.pit_fragment`
            QUALIFY ROW_NUMBER() OVER (PARTITION BY period_id, recording_id ORDER BY revision DESC) = 1
        ), decisions AS (
            SELECT * FROM `{dataset}.pit_review`
            QUALIFY ROW_NUMBER() OVER (PARTITION BY period_id ORDER BY revision DESC) = 1
        ), assignments AS (
            SELECT * FROM `{dataset}.stint_logger`
            QUALIFY ROW_NUMBER() OVER (PARTITION BY stint_id ORDER BY revision DESC) = 1
        ), clocks AS (
            SELECT * FROM `{dataset}.recording_clock_correction`
            QUALIFY ROW_NUMBER() OVER (PARTITION BY recording_id ORDER BY revision DESC) = 1
        ), pins AS (
            SELECT * FROM `{dataset}.recording_mapping`
            QUALIFY ROW_NUMBER() OVER (PARTITION BY recording_id ORDER BY revision DESC) = 1
        ), approved AS (
            SELECT f.period_id, f.recording_id, r.id AS stint_id, s.id AS session_id,
                   e.id AS event_id, e.time_zone, c.id AS car_id, l.id AS logger_id,
                   v.id AS setup_version_id, p.id AS profile_version_id,
                   r.pit_out_at, r.pit_in_at, COALESCE(k.offset_ms, 0) AS offset_ms,
                   TIMESTAMP_ADD(f.t0_utc, INTERVAL (COALESCE(k.offset_ms, 0)) MILLISECOND) AS corrected_origin,
                   f.start_ms, f.end_ms
            FROM fragments f
            JOIN `{dataset}.pit_period` period ON period.id=f.period_id
            JOIN `{dataset}.pit_approval` a ON a.fragment_id=f.id
            JOIN decisions d ON d.id=a.review_id AND d.period_id=f.period_id AND d.decision='accepted'
            JOIN `{dataset}.logger` l ON l.id=d.logger_id AND l.serial=f.device_serial
            JOIN `{dataset}.stint` r ON r.id=d.stint_id AND r.car_id=d.car_id
            JOIN `{dataset}.car` c ON c.id=r.car_id
            JOIN `{dataset}.session` s ON s.id=r.session_id
            JOIN `{dataset}.event` e ON e.id=s.event_id
            JOIN assignments b ON b.stint_id=r.id AND b.car_id=c.id AND b.logger_id=l.id
            LEFT JOIN clocks k ON k.recording_id=f.recording_id
            LEFT JOIN pins m ON m.recording_id=f.recording_id
            LEFT JOIN `{dataset}.channel_profile_version` p ON p.id=m.version_id
            LEFT JOIN `{dataset}.setup_version` v ON v.id=r.setup_version_id AND v.car_id=c.id
            WHERE r.state!='cancelled' AND r.pit_out_at IS NOT NULL AND r.pit_in_at IS NOT NULL
              AND f.t0_utc IS NOT NULL AND a.clock_revision=COALESCE(k.revision, 0)
        ), clipped AS (
            SELECT * EXCEPT (start_ms, end_ms),
                GREATEST(start_ms, CAST(CEIL(CAST(TIMESTAMP_DIFF(pit_out_at, corrected_origin, MICROSECOND) AS NUMERIC) / 1000) AS INT64)) AS first_ms,
                LEAST(end_ms, CAST(CEIL(CAST(TIMESTAMP_DIFF(pit_in_at, corrected_origin, MICROSECOND) AS NUMERIC) / 1000) AS INT64)) AS limit_ms
            FROM approved
        )
        SELECT * FROM clipped WHERE first_ms < limit_ms
        """;

    private static JsonArray Decode(string batch) => JsonNode.Parse(batch)?.AsArray() ?? throw new AttemptFailed("Missing entered rows.");

    public async Task AppendAsync(Guid team, string changes, CancellationToken cancel)
    {
        var batch = Decode(changes);
        if (batch.Count == 0) return;
        await AppendAsync(team, batch, cancel);
    }

    private async Task AppendAsync(Guid team, IEnumerable<JsonNode?> batch, CancellationToken cancel)
    {
        // Quota is ten MB per insertAll. Bound bytes as well as rows: escaped
        // engineering labels can be much larger on the wire than on the sheet.
        var packet = new JsonArray();
        int size = 0;
        foreach (var row in batch)
        {
            var fact = row!.AsObject();
            var entry = new JsonObject
            {
                ["insertId"] = $"{fact["row_key"]}:{fact["data_version"]}",
                ["json"] = fact.DeepClone(),
            };
            int bytes = Encoding.UTF8.GetByteCount(entry.ToJsonString());
            if (packet.Count > 0 && (packet.Count >= 500 || size + bytes > 8_000_000))
            {
                await SendAsync(team, packet, cancel);
                packet = [];
                size = 0;
            }
            packet.Add(entry);
            size += bytes + 1;
        }
        if (packet.Count > 0) await SendAsync(team, packet, cancel);
    }

    private async Task SendAsync(Guid team, JsonArray rows, CancellationToken cancel)
    {
        var reply = await api.JsonAsync(HttpMethod.Post, $"{root}/datasets/{Dataset(team)}/tables/{Log}/insertAll",
            new JsonObject { ["rows"] = rows, ["skipInvalidRows"] = false, ["ignoreUnknownValues"] = false },
            "streaming entered rows", cancel);
        if (reply["insertErrors"] is JsonArray { Count: > 0 }) throw new AttemptFailed("BigQuery refused entered rows.");
    }

    private async Task ProvisionAsync(string dataset, CancellationToken cancel)
    {
        // The first recording and the first hourly sweep may race. Neither replaces
        // the other's tables, nor needs a file to create the entered-data tables.
        using var present = await api.SendAsync(HttpMethod.Get, $"{root}/datasets/{dataset}/tables/{Log}", null, cancel);
        if (present.StatusCode == HttpStatusCode.NotFound)
        {
            using var created = await api.SendAsync(HttpMethod.Post, $"{root}/datasets", GoogleApi.Json(new JsonObject
            {
                ["datasetReference"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset },
                ["location"] = Location,
            }), cancel);
            if (created.StatusCode != HttpStatusCode.Conflict)
                await GoogleApi.ReadAsync(created, "creating a dataset for entered data", cancel);
            await QueryAsync($"""
                CREATE TABLE IF NOT EXISTS `{dataset}.{Log}` (
                    kind STRING NOT NULL, row_key STRING NOT NULL, data_version INT64 NOT NULL,
                    deleted BOOL NOT NULL, payload STRING
                ) CLUSTER BY kind,row_key;
                """, cancel);
        }
        else await GoogleApi.ReadAsync(present, "checking entered data", cancel);
        using var views = await api.SendAsync(HttpMethod.Get, $"{root}/datasets/{dataset}/tables/entered_schema_2", null, cancel);
        if (views.StatusCode != HttpStatusCode.NotFound)
        {
            await GoogleApi.ReadAsync(views, "checking the entered views", cancel);
            return;
        }
        // The marker is last in the script. Partial provisioning gets another
        // attempt next hour. Bump the marker with a changed column contract.
        var sql = string.Join("\n", EnteredTable.All.Select(table =>
            $"CREATE OR REPLACE VIEW `{dataset}.{table.Table}` AS {View(table, dataset)};"));
        sql += $"\nCREATE OR REPLACE VIEW `{dataset}.approved_stint_window` AS {StintWindows(dataset)};";
        await QueryAsync(sql + $"\nCREATE OR REPLACE VIEW `{dataset}.entered_schema_2` AS SELECT 2 AS revision;", cancel);
    }

    private static string Key(JsonNode row) => $"{row["kind"]}:{row["row_key"]}";

    // The verifier runs hourly (hence also daily) and compares the entire vector,
    // not MAX(version): a lost row in the middle of a multi-row save matters.
    // A retry gets the latest materialized value, never an old event.
    public async Task<(int Checked, int Missing)> RepairAsync(Guid team, string source, CancellationToken cancel)
    {
        var dataset = Dataset(team);
        await ProvisionAsync(dataset, cancel);
        var current = Decode(source).Select(row => row!).ToDictionary(Key, StringComparer.Ordinal);
        var missing = current.Keys.ToHashSet(StringComparer.Ordinal);
        var extra = false;
        var purge = false;
        var replica = await QueryAsync($"SELECT kind, row_key, data_version, deleted FROM ({Latest(dataset)})", cancel);
        foreach (var cells in replica)
        {
            var key = $"{cells[0]}:{cells[1]}";
            if (!current.TryGetValue(key, out var row))
            {
                extra = true;
                continue;
            }
            if (!long.TryParse(cells[2], NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
                !bool.TryParse(cells[3], out var deleted)) throw new AttemptFailed("Malformed copy version.");
            var wanted = long.Parse((string)row["data_version"]!, CultureInfo.InvariantCulture);
            if (version == wanted && deleted == (bool)row["deleted"]!) missing.Remove(key);
            if (deleted) purge = true;
        }
        await AppendAsync(team, missing.Select(key => current[key]), cancel);
        if (purge)
        {
            // BigQuery can refuse DML on the streaming buffer. A later sweep
            // repeats this idempotent delete. Keep only the content-free fence.
            await QueryAsync($"""
                DELETE FROM `{dataset}.{Log}` old
                WHERE NOT old.deleted AND EXISTS (
                    SELECT 1 FROM `{dataset}.{Log}` fence
                    WHERE fence.kind=old.kind AND fence.row_key=old.row_key
                        AND fence.deleted AND fence.data_version>=old.data_version
                )
                """, cancel);
        }
        if (extra) throw new AttemptFailed("A copy key has no PostgreSQL counterpart.");
        return (current.Count, missing.Count);
    }

    private async Task<List<string[]>> QueryAsync(string sql, CancellationToken cancel)
    {
        var page = await api.JsonAsync(HttpMethod.Post, $"{root}/queries", new JsonObject
        {
            ["query"] = sql,
            ["location"] = Location,
            ["useLegacySql"] = false,
            ["maximumBytesBilled"] = "1073741824",
            ["maxResults"] = 10000,
            ["timeoutMs"] = 15000,
        }, "checking entered rows", cancel);
        var output = new List<string[]>();
        while (true)
        {
            if (page["errors"] is JsonArray { Count: > 0 }) throw new AttemptFailed("BigQuery refused a copy check.");
            if ((bool?)page["jobComplete"] == true && page["rows"] is JsonArray rows)
            {
                foreach (var row in rows)
                    output.Add(row!["f"]!.AsArray().Select(cell => (string)cell!["v"]!).ToArray());
            }
            var token = (string?)page["pageToken"];
            if ((bool?)page["jobComplete"] == true && string.IsNullOrEmpty(token)) return output;
            var id = (string?)page["jobReference"]?["jobId"] ?? throw new AttemptFailed("No copy query id.");
            if (string.IsNullOrEmpty(token)) await Task.Delay(500, cancel);
            page = await api.JsonAsync(HttpMethod.Get, $"{root}/queries/{Uri.EscapeDataString(id)}?location={Location}&pageToken={Uri.EscapeDataString(token ?? "")}", null, "reading a copy check", cancel);
        }
    }
}
