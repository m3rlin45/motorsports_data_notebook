namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery
{
    // Even LIMIT, joins, channel discovery and the speed reductions consume
    // these clipped relations. No metadata count or sample order comes from
    // an unfiltered external table. The CTEs are pruned when unreferenced.
    private const string Metadata = """
        recordings AS (
            SELECT DISTINCT session_id, recording_id, vehicle, car, layout_id, offset_ms, fingerprint FROM visible
        ), verdicts AS (
            SELECT DISTINCT session_id, recording_id, IF(fingerprint IS NULL OR mapped, NULL, verdict) AS verdict,
                IF(fingerprint IS NULL OR mapped, NULL, outside_windows) AS outside_windows FROM visible
        ), stints AS (
            SELECT DISTINCT session_id, stint_id AS stint_uuid, pit_out_utc, pit_in_utc, pit_out_ms, pit_in_ms FROM visible
        ), pit_events AS (
            SELECT session_id, stint_uuid, 'out' AS event_type, pit_out_ms AS t_session_ms, pit_out_utc AS utc FROM stints
            UNION ALL SELECT session_id, stint_uuid, 'in', pit_in_ms, pit_in_utc FROM stints
        ), crossings AS (
            SELECT session_id, stint_uuid, lap_num, start_ms AS t_session_ms FROM laps WHERE lap_type IN ('full','in')
        )
        """;

    private const string Relations = Metadata + """

        , authorized AS (
            SELECT v.session_id, v.recording_id, v.stint_id AS stint_uuid, offset_ms, tick_ms, s.channel,
                ROW_NUMBER() OVER (PARTITION BY v.session_id, v.recording_id, s.channel ORDER BY s.ord) - 1 AS ord, s.f, s.i,
                offset_ms + tick_ms AS t_session_ms, TIMESTAMP_ADD(zero_utc, INTERVAL tick_ms MILLISECOND) AS utc,
                v.channels, (f IS NULL AND i IS NULL) OR IFNULL(IS_NAN(f) OR IS_INF(f), FALSE) AS invalid
            FROM visible v JOIN `{team}.sample_file` s USING (recording_id)
            WHERE s.tick_ms >= low AND s.tick_ms < high
        ), catalog AS (
            SELECT DISTINCT session_id, recording_id, c.name AS channel, c.canonical AS `key`, c.interpolate, c.units, c.type
            FROM authorized a CROSS JOIN UNNEST(a.channels) c WHERE a.channel=c.name
        ), ticks AS (
            SELECT a.*, l.lap_num FROM authorized a LEFT JOIN selected_laps l
              ON a.session_id=l.session_id AND a.recording_id=l.recording_id
              AND a.t_session_ms >= l.start_ms AND a.t_session_ms < l.end_ms
        ), samples_raw AS (
            SELECT t.* EXCEPT(channels, offset_ms),
                (SELECT ANY_VALUE(c.units) FROM UNNEST(channels) c WHERE c.name=t.channel) AS units
            FROM ticks t
        ), samples AS (
            SELECT t.* EXCEPT(channels, offset_ms, channel, f, i), t.channel AS raw_name, c.canonical AS channel,
                IF(invalid, NULL, COALESCE(t.f,t.i) * c.factor + c.bias) AS value, c.unit
            FROM ticks t CROSS JOIN UNNEST(channels) c WHERE t.channel=c.name AND c.canonical IS NOT NULL
        ), lap_figures AS (
            SELECT l.session_id, l.stint_uuid, l.lap_num, l.end_ms - l.start_ms AS lap_ms,
                MIN(s.value) AS speed_min_ms, MAX(s.value) AS speed_max_ms, AVG(s.value) AS speed_mean_ms,
                COUNT(s.value) AS speed_count
            FROM laps l LEFT JOIN (SELECT * FROM samples WHERE channel='speed_ms' AND unit='m/s') s USING (session_id, lap_num)
            GROUP BY l.session_id, l.stint_uuid, l.lap_num, l.start_ms, l.end_ms
        )
        """;
}
