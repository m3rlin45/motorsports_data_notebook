using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
using InfernoCloud.Data;

namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery(string Relation, string[]? Sessions)
{
    // Names are exact. Only the server selects statements, columns and destinations.
    public bool Valid() => Sessions is not { Length: > 512 } && Relation switch
    {
        "files" => Sessions is { Length: > 0 and <= 64 },
        "lap_figures" or "corner_figures" => Sessions is { Length: <= 64 },
        _ => Plan() != null
    };

    public string? Plan() => Relation switch
    {
        "schedule" => """
            SELECT stint_uuid, lap_num, start_ms, end_ms FROM laps
            WHERE lap_type = 'full' ORDER BY start_ms LIMIT 2001
            """,
        "laps" => "SELECT * FROM laps",
        "recordings" or "verdicts" or "stints" or "pit_events" or "crossings" => $", {Metadata} SELECT * FROM {Relation}",
        "setups" or "measurements" or "conditions" => $", {Engineering} SELECT * FROM {Relation}",
        "circuits" => $", {Circuits} SELECT * FROM circuits",
        "catalog" => $", {Relations} SELECT * FROM catalog",
        "lap_figures" => $", {Relations}, {Dynamics} SELECT * FROM lap_figures",
        "corner_figures" => $", {Relations}, {Tires} SELECT * FROM corner_figures",
        _ => null
    };

    // These windows come from live membership and accepted fragments, never from the request.
    private const string Files = """
        WITH windows AS (
            SELECT JSON_VALUE(w,'$.session') AS session_id, JSON_VALUE(w,'$.stint') AS stint_uuid,
                JSON_VALUE(w,'$.recording') AS recording_id, JSON_VALUE(w,'$.fingerprint') AS fingerprint,
                INT64(w['first']) AS low, INT64(w['stop']) AS high
            FROM UNNEST(JSON_QUERY_ARRAY(PARSE_JSON(@windows))) w
        )
        """;

    // Check every physical tick, including negative ticks, before granting the original.
    internal const string Whole = Files + """

        SELECT recording_id FROM windows w JOIN `{team}.sample_file` s USING (recording_id)
        WHERE w.fingerprint IS NOT NULL
        GROUP BY recording_id, low, high
        HAVING COUNTIF(s.tick_ms IS NULL OR s.tick_ms < low OR s.tick_ms >= high) = 0
        """;

    internal const string Export = Files + """

        SELECT session_id, stint_uuid, recording_id, channel, tick_ms,
            ROW_NUMBER() OVER (PARTITION BY session_id, recording_id, channel ORDER BY s.ord) - 1 AS ord, f, i
        FROM windows w JOIN `{team}.sample_file` s USING (recording_id)
        WHERE s.tick_ms >= low AND s.tick_ms < high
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

    private async IAsyncEnumerable<JsonNode> PagesAsync(Guid team, TelemetryWindow[] windows, string plan,
        [EnumeratorCancellation] CancellationToken cancel, string? prefix = null)
    {
        var sql = plan.Replace("{team}", Dataset(team), StringComparison.Ordinal);
        if (prefix != null)
            sql = $"EXPORT DATA OPTIONS(uri='gs://{project}-selections/{prefix}part-*.parquet',format='PARQUET') AS\n" + sql;
        var page = await api.JsonAsync(HttpMethod.Post, $"{root}/queries", new JsonObject
        {
            ["query"] = sql,
            ["useLegacySql"] = false,
            ["location"] = Location,
            ["useQueryCache"] = false,
            ["parameterMode"] = "NAMED",
            ["queryParameters"] = new JsonArray(new JsonObject
            {
                ["name"] = "windows",
                ["parameterType"] = new JsonObject { ["type"] = "STRING" },
                ["parameterValue"] = new JsonObject { ["value"] = JsonSerializer.Serialize(windows) }
            }),
            ["jobTimeoutMs"] = "50000",
            ["timeoutMs"] = 15000,
            ["maximumBytesBilled"] = plan.Contains("sample_file", StringComparison.Ordinal) ? "34359738368" : "1073741824"
        }, "reading telemetry", cancel);
        while (true)
        {
            if (page["errors"] is JsonArray { Count: > 0 }) throw new AttemptFailed("Telemetry query failed.");
            var token = (string?)page["pageToken"];
            if ((bool?)page["jobComplete"] == true)
            {
                yield return page;
                if (string.IsNullOrEmpty(token)) yield break;
            }
            else await Task.Delay(500, cancel);
            var id = (string?)page["jobReference"]?["jobId"] ?? throw new AttemptFailed("No telemetry job.");
            page = await api.JsonAsync(HttpMethod.Get, $"{root}/queries/{Uri.EscapeDataString(id)}?location={Location}&pageToken={Uri.EscapeDataString(token ?? "")}", null, "paging telemetry", cancel);
        }
    }

    private async Task<string[]> FilesAsync(Guid team, TelemetryWindow[] selected, Func<Task<bool>> current, CancellationToken cancel)
    {
        var grants = new ParquetGrants(api, project);
        var candidates = selected.GroupBy(w => w.recording)
            .Where(group => group.Count() == 1 && group.First().fingerprint != null)
            .Select(group => group.Single()).ToArray();
        var whole = new HashSet<Guid>();
        if (candidates.Length > 0)
        {
            await foreach (var page in PagesAsync(team, candidates, TelemetryQuery.Whole, cancel))
                foreach (var row in page["rows"]?.AsArray() ?? [])
                    whole.Add(Guid.Parse((string)row!["f"]![0]!["v"]!));
            if (!whole.IsSubsetOf(candidates.Select(w => w.recording))) throw new RaceRefused("denied");
        }

        var rows = new List<string>();
        var clipped = selected.Where(w => !whole.Contains(w.recording)).ToArray();
        if (clipped.Length > 0)
        {
            if (!await current()) throw new RaceRefused("denied");
            var prefix = $"t/{team:D}/selections/{Guid.NewGuid():N}/";
            await foreach (var page in PagesAsync(team, clipped, TelemetryQuery.Export, cancel, prefix)) { }
            foreach (var url in await grants.ExportAsync(prefix, cancel))
                rows.Add(JsonSerializer.Serialize(new string?[] { null, url }));
        }
        foreach (var id in whole)
            rows.Add(JsonSerializer.Serialize(new[] { id.ToString("D"), await grants.SampleAsync(team, id, cancel) }));
        // Buffer all signatures until after the last membership and window check.
        if (!await current()) throw new RaceRefused("denied");
        return rows.ToArray();
    }

    public async Task QueryTelemetryAsync(Guid team, TelemetryWindow[] windows, TelemetryQuery question,
        string revision, Func<Task<bool>> current, Stream output, CancellationToken cancel)
    {
        if (!question.Valid()) throw new RaceRefused("invalid");
        var ids = question.Sessions?.ToHashSet(StringComparer.Ordinal);
        var selected = windows.Where(w => ids == null || ids.Contains(w.session)).ToArray();
        if (selected.Length > 1024 || ids != null && !ids.SetEquals(selected.Select(w => w.session)))
            throw new RaceRefused("denied");
        bool started = false;
        long bytes = 0;
        async Task Send(string line)
        {
            var data = Encoding.UTF8.GetBytes(line + "\n");
            bytes += data.Length;
            if (bytes > 768L * 1024 * 1024) throw new AttemptFailed("Telemetry result limit.");
            await output.WriteAsync(data, cancel);
        }
        if (question.Relation == "files")
        {
            var rows = await FilesAsync(team, selected, current, cancel);
            await Send(JsonSerializer.Serialize(new { columns = new[] { "recording_id", "url" }, types = new[] { "STRING", "STRING" }, revision }));
            foreach (var row in rows) await Send(row);
        }
        else
        {
            await foreach (var page in PagesAsync(team, selected, Scope + "\n" + question.Plan(), cancel))
            {
                if (!await current()) throw new RaceRefused("denied");
                if (!started)
                {
                    var fields = page["schema"]!["fields"]!.AsArray().Select(f => (string)f!["name"]!).ToArray();
                    var types = page["schema"]!["fields"]!.AsArray().Select(f => (string?)f!["type"] ?? "STRING").ToArray();
                    await Send(JsonSerializer.Serialize(new { columns = fields, types, revision, bytesProcessed = long.Parse((string)page["totalBytesProcessed"]!) }));
                    started = true;
                }
                foreach (var row in page["rows"]?.AsArray() ?? [])
                    await Send(JsonSerializer.Serialize(row!["f"]!.AsArray().Select(f => f!["v"])));
            }
        }
        await Send("""{"complete":true}""");
    }
}
