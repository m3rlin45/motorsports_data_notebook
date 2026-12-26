using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;

namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery(string Relation, string[]? Sessions, string[]? Channels = null)
{
    // Only a named server plan can read samples. Channel names are bound as data.
    public bool Valid() => Plan() != null;

    public string? Plan() => Relation switch
    {
        "samples" when Sessions is { Length: > 0 and <= 64 } && Channels is { Length: > 0 and <= 32 }
            && Channels.All(c => !string.IsNullOrWhiteSpace(c)) => Samples,
        _ when Channels != null || Sessions is { Length: > 512 } => null,
        "lap_figures" or "corner_figures" when Sessions is not { Length: <= 64 } => null,
        "full_laps" => "SELECT * FROM laps WHERE lap_type = 'full' ORDER BY session_id, lap_num",
        "schedule" => """
            SELECT stint_uuid, lap_num, start_ms, end_ms FROM laps
            WHERE lap_type = 'full' ORDER BY start_ms LIMIT 2001
            """,
        "laps" => "SELECT * FROM laps",
        "recordings" or "verdicts" or "stints" or "pit_events" or "crossings" => $", {Metadata} SELECT * FROM {Relation}",
        "setups" or "measurements" or "conditions" => $", {Engineering} SELECT * FROM {Relation}",
        "circuits" => $", {Circuits} SELECT * FROM circuits",
        "catalog" => $", {Catalog} SELECT * FROM catalog",
        "lap_figures" => $", {Relations}, {Dynamics} SELECT * FROM lap_figures",
        "corner_figures" => $", {Relations}, {Tires} SELECT * FROM corner_figures",
        _ => null
    };

    // Pack on the native clock before any lap join. Approved supplements can fall outside laps.
    private const string Samples = ", " + Authorized + """

        SELECT session_id, channel,
            TO_JSON_STRING(ARRAY_AGG(t_session_ms ORDER BY offset_ms, native_ord)) AS t_session_ms,
            CONCAT('[', STRING_AGG(COALESCE(TO_JSON_STRING(reading), 'null') ORDER BY offset_ms, native_ord), ']') AS readings
        FROM (
            SELECT a.session_id, c.canonical AS channel, a.offset_ms, a.t_session_ms, a.native_ord,
                COALESCE(a.f,a.i) * c.factor + c.bias AS reading
            FROM authorized a CROSS JOIN UNNEST(a.channels) c
            WHERE a.channel=c.name AND c.canonical IN UNNEST(JSON_VALUE_ARRAY(@channels))
        ) GROUP BY session_id, channel ORDER BY session_id, channel
        """;
}

public sealed partial class EnteredCopy
{
    private const string Scope = """
        WITH approved_files AS (
            SELECT JSON_VALUE(w,'$.session') AS session_id, recording_id, JSON_VALUE(w,'$.stint') AS stint_id,
                JSON_VALUE(w,'$.vehicle') AS vehicle, JSON_VALUE(w,'$.car') AS car, JSON_VALUE(w,'$.fingerprint') AS fingerprint,
                INT64(w['shift']) AS offset_ms, INT64(w['first']) AS low, INT64(w['stop']) AS high,
                JSON_VALUE(w,'$.pitOut') AS pit_out_utc, JSON_VALUE(w,'$.pitIn') AS pit_in_utc,
                INT64(w['pitOutMs']) AS pit_out_ms, INT64(w['pitInMs']) AS pit_in_ms,
                TIMESTAMP(JSON_VALUE(w,'$.zeroUtc')) AS zero_utc, layout_id, intervals, channels, verdict, outside_windows,
                JSON_VALUE(w,'$.context') AS context,
                JSON_QUERY_ARRAY(JSON_VALUE(w,'$.bindings')) AS rules
            FROM UNNEST(JSON_QUERY_ARRAY(PARSE_JSON(@windows))) w
            JOIN `{team}.structure` ON recording_id=JSON_VALUE(w,'$.recording')
        ), visible AS (
            SELECT * EXCEPT(channels, rules), rules IS NOT NULL AS mapped, ARRAY(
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
                MIN(l.num) OVER(PARTITION BY session_id, recording_id) AS head,
                MAX(l.num) OVER(PARTITION BY session_id, recording_id) AS tail
            FROM visible, UNNEST(intervals) l WHERE l.start_ms >= low AND l.end_ms <= high
        ), selected_laps AS (
            SELECT session_id, recording_id, ROW_NUMBER() OVER timeline
                - IF(FIRST_VALUE(kind) OVER timeline = 'out' AND FIRST_VALUE(part) OVER timeline = 1, 1, 0) AS lap_num,
                DENSE_RANK() OVER(PARTITION BY session_id ORDER BY stint_id) AS stint_id, stint_id AS stint_uuid,
                offset_ms + start_ms AS start_ms, offset_ms + end_ms AS end_ms, kind AS lap_type, car, vehicle, layout_id
            FROM approved
            WHERE end_ms - start_ms >= median_ms * 0.75
               OR ((part=1 OR num!=head) AND (reverse_part=1 OR num!=tail))
            WINDOW timeline AS (PARTITION BY session_id ORDER BY offset_ms + start_ms, recording_id, num)
        ), laps AS (SELECT * FROM selected_laps)
        """;

    public async Task QueryTelemetryAsync(Guid team, TelemetryWindow[] windows, TelemetryQuery question,
        string revision, Func<Task<bool>> current, Stream output, CancellationToken cancel)
    {
        var plan = question.Plan() ?? throw new RaceRefused("invalid");
        var samples = question.Relation == "samples";
        JsonObject Parameter(string name, object? value) => new()
        {
            ["name"] = name,
            ["parameterType"] = new JsonObject { ["type"] = "STRING" },
            ["parameterValue"] = new JsonObject { ["value"] = JsonSerializer.Serialize(value) }
        };
        var ids = question.Sessions?.ToHashSet(StringComparer.Ordinal);
        var selected = windows.Where(w => ids == null || ids.Contains(w.session)).ToArray();
        if (selected.Length > 1024 || ids != null && !ids.SetEquals(selected.Select(w => w.session)))
            throw new RaceRefused("denied");
        var parameters = new JsonArray(Parameter("windows", selected));
        if (samples) parameters.Add(Parameter("channels", question.Channels));
        var page = await api.JsonAsync(HttpMethod.Post, $"{root}/queries", new JsonObject
        {
            ["query"] = (Scope + "\n" + plan).Replace("{team}", Dataset(team), StringComparison.Ordinal),
            ["useLegacySql"] = false,
            ["location"] = Location,
            ["useQueryCache"] = false,
            ["parameterMode"] = "NAMED",
            ["queryParameters"] = parameters,
            ["jobTimeoutMs"] = "50000",
            ["timeoutMs"] = 15000,
            ["maximumBytesBilled"] = plan.Contains("sample_file", StringComparison.Ordinal) ? "34359738368" : "1073741824"
        }, "reading telemetry", cancel);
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
                    var cells = row!["f"]!.AsArray().Select((f, i) => samples && i >= 2 ? (string)f!["v"]! : f!["v"]?.ToJsonString() ?? "null");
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
