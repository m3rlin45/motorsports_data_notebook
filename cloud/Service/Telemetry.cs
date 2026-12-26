using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;

namespace InfernoCloud.Service;

public sealed record TelemetryQuery(string Sql, string[]? Sessions, string[]? Channels)
{
    // Accept one projection over the authorized lap relation. The only
    // captured strings sent to BigQuery are JSON query parameter values.
    private const string Field = "session_id|lap_num|lap_type|start_ms|end_ms|car|layout_id|vehicle|stint_id";
    private const string Predicate = "(?<key>car|layout_id|lap_type|session_id|vehicle) *= *'(?<text>[^']+)'";
    private const string Column = "(?<field>" + Field + ")";
    private const string Ordering = "(?<order>session_id|lap_num|start_ms)";
    private static readonly Regex Projection = new(
        $"^SELECT {Column}(?: *, *{Column})* FROM laps(?: WHERE {Predicate}(?: AND {Predicate})*)?"
        + $"(?: ORDER BY {Ordering}(?: *, *{Ordering})*)?$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private string? SelectLaps(string sql)
    {
        var m = Projection.Match(sql);
        if (!m.Success) return null;
        var fields = m.Groups["field"].Captures.Select(c => c.Value).ToArray();
        if (fields.Distinct().Count() != fields.Length || m.Groups["key"].Captures.Count > 12) return null;
        var filters = m.Groups["key"].Captures.Select((c, i) => $"{c.Value} = JSON_VALUE(@terms, '$[{i}]')").ToArray();
        var order = m.Groups["order"].Captures.Select(c => c.Value).ToArray();
        return $"SELECT {string.Join(", ", fields)} FROM laps"
            + (filters.Length == 0 ? "" : " WHERE " + string.Join(" AND ", filters))
            + (order.Length == 0 ? "" : " ORDER BY " + string.Join(", ", order));
    }

    private string Compact => Regex.Replace(Sql.Trim(), @"'[^']*'|\s+", m => m.Value.StartsWith('\'') ? m.Value : " ");
    public string[] Terms => Projection.Match(Compact).Groups["text"].Captures.Select(c => c.Value).ToArray();

    // Match whole statements, including the spelling of string literals.
    // Never pass even an accepted piece of caller SQL to the query engine.
    public string? Plan() => Sql is null or { Length: > 4096 } ? null : Compact switch
    {
        "SELECT * FROM recordings" => "SELECT DISTINCT session_id, recording_id, vehicle, car, layout_id, offset_ms, fingerprint FROM visible",
        "SELECT * FROM catalog" => """
            SELECT DISTINCT session_id, v.recording_id, c.name AS channel, c.canonical AS `key`, c.interpolate
            FROM visible v JOIN `{team}.sample_file` s USING (recording_id) CROSS JOIN UNNEST(v.channels) c
            WHERE c.name = s.channel AND s.tick_ms >= low AND s.tick_ms < high
            """,
        "SELECT * FROM verdicts" => """
            SELECT DISTINCT session_id, recording_id, IF(fingerprint IS NULL OR mapped, NULL, verdict) AS verdict,
                IF(fingerprint IS NULL OR mapped, NULL, outside_windows) AS outside_windows FROM visible
            """,
        "SELECT * FROM laps" => "SELECT * FROM laps",
        "SELECT * FROM samples" when Channels is { Length: > 0 and <= 32 } => Samples,
        var q => SelectLaps(q)
    };

    internal const string Samples = """
        SELECT session_id, channel,
            TO_JSON_STRING(ARRAY_AGG(offset_ms + tick_ms ORDER BY offset_ms, ord)) AS t_session_ms,
            CONCAT('[', STRING_AGG(COALESCE(TO_JSON_STRING(reading), 'null') ORDER BY offset_ms, ord), ']') AS readings
        FROM (
            SELECT v.session_id, c.canonical AS channel, v.offset_ms, s.tick_ms, s.ord,
                COALESCE(s.f,s.i) * c.factor + c.bias AS reading
            FROM visible v JOIN `{team}.sample_file` s USING (recording_id)
            CROSS JOIN UNNEST(v.channels) c
            WHERE s.tick_ms >= low AND s.tick_ms < high AND c.name=s.channel
              AND c.canonical IN UNNEST(JSON_VALUE_ARRAY(@channels))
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
                layout_id, intervals, channels, verdict, outside_windows,
                JSON_QUERY_ARRAY(JSON_VALUE(w,'$.bindings')) AS rules
            FROM UNNEST(JSON_QUERY_ARRAY(PARSE_JSON(@windows))) w
            JOIN `{team}.structure` ON recording_id=JSON_VALUE(w,'$.recording')
        ), visible AS (
            SELECT * EXCEPT(channels, rules), rules IS NOT NULL AS mapped, ARRAY(
                SELECT AS STRUCT c.name, c.canonical, c.interpolate, 1.0 AS factor, 0.0 AS bias
                FROM UNNEST(channels) c
                WHERE NOT EXISTS(SELECT 1 FROM UNNEST(rules) b WHERE JSON_VALUE(b,'$.Standard')=c.canonical)
                UNION ALL
                SELECT AS STRUCT c.name, JSON_VALUE(b,'$.Standard') AS canonical, c.interpolate,
                    CAST(JSON_VALUE(b,'$.Factor') AS FLOAT64) AS factor, CAST(JSON_VALUE(b,'$.Offset') AS FLOAT64) AS bias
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
        ), laps AS (SELECT * EXCEPT(recording_id) FROM selected_laps)
        """;

    public async Task QueryTelemetryAsync(Guid team, TelemetryWindow[] windows, TelemetryQuery question,
        string revision, Func<Task<bool>> current, Stream output, CancellationToken cancel)
    {
        var plan = question.Plan() ?? throw new RaceRefused("invalid");
        var samples = plan == TelemetryQuery.Samples;
        JsonObject Parameter(string name, object? value) => new()
        {
            ["name"] = name,
            ["parameterType"] = new JsonObject { ["type"] = "STRING" },
            ["parameterValue"] = new JsonObject { ["value"] = JsonSerializer.Serialize(value) }
        };
        var selected = windows.Where(w => question.Sessions == null || question.Sessions.Contains(w.session));
        var parameters = new JsonArray(Parameter("windows", selected));
        if (question.Terms.Length > 0) parameters.Add(Parameter("terms", question.Terms));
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
            ["maximumBytesBilled"] = "34359738368"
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
                    var fields = page["schema"]!["fields"]!.AsArray().Select(f => (string)f!["name"]!).ToArray();
                    await Send(JsonSerializer.Serialize(new { columns = fields, revision, bytesProcessed = long.Parse((string)page["totalBytesProcessed"]!) }));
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
