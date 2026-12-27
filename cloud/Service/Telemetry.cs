using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;

namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery(string Relation, string[]? Sessions, string[]? Channels = null, string? Sql = null)
{
    private static readonly string[] Reports =
    [
        "recordings", "laps", "verdicts", "catalog", "stints", "pit_events", "crossings", "setups",
        "measurements", "conditions", "circuits", "samples_raw", "samples", "lap_figures", "corner_figures"
    ];

    public static string Dataset(Guid team) => $"telemetry_{team:N}";

    public bool Valid() => Relation == "schedule"
        ? Sql == null && Sessions is { Length: <= 512 } && Channels == null
        : Plan() != null;

    public string? Plan() => Relation switch
    {
        "sql" when Sessions is { Length: <= 512 } && Channels == null && !string.IsNullOrWhiteSpace(Sql) => Sql,
        _ when Sql != null || Sessions is { Length: > 512 } => null,
        "samples" when Sessions is { Length: > 0 and <= 64 } && Channels is { Length: > 0 and <= 32 }
            && Channels.All(c => !string.IsNullOrWhiteSpace(c)) => Samples,
        _ when Channels != null || Relation is "samples" or "samples_raw" => null,
        "lap_figures" or "corner_figures" when Sessions is not { Length: <= 64 } => null,
        _ when Reports.Contains(Relation) => $"SELECT * FROM {Relation}",
        _ => null
    };

    // The view's relative ordinal preserves native order without revealing excluded ticks.
    private const string Samples = """
        SELECT session_id, channel,
            TO_JSON_STRING(ARRAY_AGG(t_session_ms ORDER BY offset_ms, ord)) AS t_session_ms,
            CONCAT('[', STRING_AGG(COALESCE(TO_JSON_STRING(value), 'null') ORDER BY offset_ms, ord), ']') AS readings
        FROM samples WHERE channel IN UNNEST(JSON_VALUE_ARRAY(@channels))
        GROUP BY session_id, channel ORDER BY session_id, channel
        """;

    // Each view filters in its own definition, including when a query addresses a different team's dataset.
    public static string Views(Guid team)
    {
        string View(string name)
        {
            var extra = name switch
            {
                "laps" => "",
                "setups" or "measurements" or "conditions" => ", " + Engineering,
                "circuits" => ", " + Circuits,
                "catalog" => ", " + Catalog,
                "samples_raw" or "samples" => ", " + Relations,
                "lap_figures" => $", {Relations}, {Dynamics}",
                "corner_figures" => $", {Relations}, {Tires}",
                _ => ", " + Metadata
            };
            var sql = (Scope + extra).Replace("@windows", "SECURE_CONTEXT('windows')", StringComparison.Ordinal)
                .Replace("{team}.", EnteredCopy.Dataset(team) + ".", StringComparison.Ordinal);
            return $"""
                CREATE OR REPLACE VIEW `{Dataset(team)}.{name}` AS
                {sql}
                SELECT * FROM {name} WHERE SECURE_CONTEXT('team') = '{team:D}';
                """;
        }
        return string.Join("\n", Reports.Select(View));
    }

    private const string Scope = """
        WITH approved_files AS (
            SELECT JSON_VALUE(w,'$.session') AS session_id, recording_id, JSON_VALUE(w,'$.stint') AS stint_id,
                JSON_VALUE(w,'$.vehicle') AS vehicle, JSON_VALUE(w,'$.car') AS car, JSON_VALUE(w,'$.fingerprint') AS fingerprint,
                INT64(w['shift']) AS offset_ms, INT64(w['first']) AS low, INT64(w['stop']) AS high,
                JSON_VALUE(w,'$.pitOut') AS pit_out_utc, JSON_VALUE(w,'$.pitIn') AS pit_in_utc,
                INT64(w['pitOutMs']) AS pit_out_ms, INT64(w['pitInMs']) AS pit_in_ms,
                TIMESTAMP(JSON_VALUE(w,'$.zeroUtc')) AS zero_utc, layout_id, intervals, channels,
                JSON_VALUE(w,'$.context') AS context,
                JSON_QUERY_ARRAY(JSON_VALUE(w,'$.bindings')) AS rules
            FROM UNNEST(JSON_QUERY_ARRAY(PARSE_JSON(@windows))) w
            JOIN `{team}.structure` ON recording_id=JSON_VALUE(w,'$.recording')
        ), visible AS (
            SELECT * EXCEPT(channels, rules), ARRAY(
                SELECT AS STRUCT c.name, c.canonical, c.interpolate, 1.0 AS factor, 0.0 AS bias, c.units, c.units AS unit, c.type
                FROM UNNEST(channels) c
                WHERE NOT EXISTS(SELECT 1 FROM UNNEST(rules) b WHERE JSON_VALUE(b,'$.Standard')=c.canonical)
                UNION ALL
                SELECT AS STRUCT c.name, JSON_VALUE(b,'$.Standard') AS canonical, c.interpolate,
                    CAST(JSON_VALUE(b,'$.Factor') AS FLOAT64) AS factor, CAST(JSON_VALUE(b,'$.Offset') AS FLOAT64) AS bias,
                    c.units, JSON_VALUE(b,'$.Unit') AS unit, c.type
                FROM UNNEST(channels) c JOIN UNNEST(rules) b ON JSON_VALUE(b,'$.Name')=c.name
            ) AS channels FROM approved_files
        ), approved AS (
            SELECT session_id, recording_id, stint_id, car, vehicle, layout_id, offset_ms, l.*,
                PERCENTILE_CONT(l.end_ms - l.start_ms, 0.5) OVER(PARTITION BY session_id) AS median_ms,
                DENSE_RANK() OVER(PARTITION BY session_id ORDER BY offset_ms) AS part,
                DENSE_RANK() OVER(PARTITION BY session_id ORDER BY offset_ms DESC) AS reverse_part,
                MIN(l.ord) OVER(PARTITION BY session_id, recording_id) AS head,
                MAX(l.ord) OVER(PARTITION BY session_id, recording_id) AS tail
            FROM visible, UNNEST(intervals) l WHERE l.start_ms >= low AND l.end_ms <= high AND l.end_ms > l.start_ms
        ), selected_laps AS (
            SELECT session_id, recording_id, ROW_NUMBER() OVER timeline
                - IF(FIRST_VALUE(kind) OVER timeline = 'out' AND FIRST_VALUE(part) OVER timeline = 1, 1, 0) AS lap_num,
                DENSE_RANK() OVER(PARTITION BY session_id ORDER BY stint_id) AS stint_id, stint_id AS stint_uuid,
                offset_ms + start_ms AS start_ms, offset_ms + end_ms AS end_ms, kind AS lap_type, car, vehicle, layout_id
            FROM approved
            WHERE end_ms - start_ms >= median_ms * 0.75
               OR ((part=1 OR ord!=head) AND (reverse_part=1 OR ord!=tail))
            WINDOW timeline AS (PARTITION BY session_id ORDER BY offset_ms + start_ms, recording_id, ord)
        ), laps AS (SELECT * FROM selected_laps)
        """;

    // The dry run resolves views and routines with the same identity and context as execution.
    // Base dependencies can appear alongside the views. Only the views have direct read grants.
    internal static bool Allowed(JsonNode? stats, string project, Guid team)
    {
        if ((string?)stats?["statementType"] != "SELECT" || stats["referencedRoutines"] is JsonArray { Count: > 0 }
            || stats["referencedLogicalViews"] is not JsonArray { Count: > 0 and < 50 } views
            || stats["schema"]?["fields"] is not JsonArray { Count: > 0 } fields) return false;

        bool Approved(JsonNode? table) => (string?)table?["projectId"] == project
            && (string?)table?["datasetId"] == Dataset(team) && Reports.Contains((string?)table?["tableId"]);
        bool Dependency(JsonNode? table) => (string?)table?["projectId"] == project
            && (string?)table?["datasetId"] == EnteredCopy.Dataset(team)
            && (string?)table?["tableId"] is "structure" or "recording" or "sample_file" or "lap_file";
        // BigQuery can list source views transitively. It cannot stand in for an approved report.
        return views.Any(Approved)
            && views.All(v => Approved(v) || Dependency(v) && (string?)v?["tableId"] is not ("sample_file" or "lap_file"))
            && (stats["referencedTables"] == null || stats["referencedTables"] is JsonArray { Count: < 50 } tables
                && tables.All(t => Approved(t) || Dependency(t)))
            && fields.All(f => (string?)f?["mode"] != "REPEATED" && f?["fields"] == null
                && (string?)f?["type"] is "STRING" or "INTEGER" or "FLOAT" or "BOOLEAN" or "TIMESTAMP"
                    or "DATE" or "TIME" or "DATETIME" or "NUMERIC" or "BIGNUMERIC" or "BYTES" or "JSON");
    }
}

public sealed partial class EnteredCopy
{
    public async Task QueryTelemetryAsync(Guid team, TelemetryWindow[] windows, TelemetryQuery question,
        string revision, Func<Task<bool>> current, Stream output, CancellationToken cancel)
    {
        var ids = question.Sessions?.ToHashSet(StringComparer.Ordinal);
        var selected = windows.Where(w => ids == null || ids.Contains(w.session)).ToArray();
        if (selected.Length > 1024 || ids != null && !ids.SetEquals(selected.Select(w => w.session)))
            throw new RaceRefused("denied");
        if (question.Relation == "schedule" && question.Valid())
        {
            await ScheduleAsync(team, selected, revision, current, output, cancel);
            return;
        }
        var plan = question.Plan() ?? throw new RaceRefused("invalid");
        var packed = question.Relation == "samples";
        var query = new JsonObject
        {
            ["query"] = plan,
            ["defaultDataset"] = new JsonObject { ["projectId"] = project, ["datasetId"] = TelemetryQuery.Dataset(team) },
            ["secureContext"] = new JsonObject
            {
                ["secureParameterEntries"] = new JsonObject { ["team"] = team.ToString("D"), ["windows"] = JsonSerializer.Serialize(selected) }
            },
            ["useLegacySql"] = false,
            ["useQueryCache"] = false,
            ["maximumBytesBilled"] = question.Relation is "sql" or "samples" or "catalog" or "lap_figures" or "corner_figures"
                ? "34359738368" : "1073741824"
        };
        if (question.Relation == "sql")
        {
            var dry = await api.JsonAsync(HttpMethod.Post, $"{root}/jobs", new JsonObject
            {
                ["jobReference"] = new JsonObject { ["projectId"] = project, ["location"] = Location, ["jobId"] = Guid.NewGuid().ToString("N") },
                ["configuration"] = new JsonObject { ["dryRun"] = true, ["query"] = query.DeepClone() }
            }, "checking telemetry", cancel);
            if (!TelemetryQuery.Allowed(dry["statistics"]?["query"], project, team) || !await current())
                throw new RaceRefused("denied");
        }
        if (packed)
        {
            query["parameterMode"] = "NAMED";
            query["queryParameters"] = new JsonArray(new JsonObject
            {
                ["name"] = "channels",
                ["parameterType"] = new JsonObject { ["type"] = "STRING" },
                ["parameterValue"] = new JsonObject { ["value"] = JsonSerializer.Serialize(question.Channels) }
            });
        }
        query["location"] = Location;
        query["jobTimeoutMs"] = "50000";
        query["timeoutMs"] = 15000;
        var page = await api.JsonAsync(HttpMethod.Post, $"{root}/queries", query, "reading telemetry", cancel);
        bool started = false;
        long bytes = 0;
        async Task Send(string line)
        {
            var data = Encoding.UTF8.GetBytes(line + "\n");
            bytes += data.Length;
            if (bytes > 768L * 1024 * 1024) throw new AttemptFailed("Telemetry result limit.");
            await output.WriteAsync(data, cancel);
        }
        while (true)
        {
            if (page["errors"] is JsonArray { Count: > 0 }) throw new AttemptFailed("Telemetry query failed.");
            var token = (string?)page["pageToken"];
            if ((bool?)page["jobComplete"] == true)
            {
                if (!await current()) throw new RaceRefused("denied");
                if (!started)
                {
                    var fields = page["schema"]!["fields"]!.AsArray();
                    var columns = fields.Select(f => (string)f!["name"]!);
                    var types = fields.Select(f => (string?)f!["type"] ?? "STRING");
                    await Send(JsonSerializer.Serialize(new { columns, types, revision, bytesProcessed = long.Parse((string)page["totalBytesProcessed"]!) }));
                    started = true;
                }
                foreach (var row in page["rows"]?.AsArray() ?? [])
                {
                    var cells = row!["f"]!.AsArray().Select((f, i) => packed && i >= 2 ? (string)f!["v"]! : f!["v"]?.ToJsonString() ?? "null");
                    await Send("[" + string.Join(",", cells) + "]");
                }
                if (string.IsNullOrEmpty(token)) break;
            }
            else await Task.Delay(500, cancel);
            var id = (string?)page["jobReference"]?["jobId"] ?? throw new AttemptFailed("No telemetry job.");
            page = await api.JsonAsync(HttpMethod.Get, $"{root}/queries/{Uri.EscapeDataString(id)}?location={Location}&pageToken={Uri.EscapeDataString(token ?? "")}", null, "paging telemetry", cancel);
        }
        await Send("""{"complete":true}""");
    }
}
