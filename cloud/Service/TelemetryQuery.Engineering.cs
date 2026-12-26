namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery
{
    internal static readonly Dictionary<string, string> EngineeringFields = new(StringComparer.Ordinal)
    {
        ["setups"] = "session_id stint_uuid setup_version_id field_key field_position target units",
        ["measurements"] = "session_id stint_uuid field_key field_position reading units source measured_at group_id phase reading_id",
        ["conditions"] = "session_id stint_uuid field_key field_position reading units source measured_at group_id phase"
    };

    // The source is the entered snapshot inside @windows, including its authorization revision.
    // An approved stint spanning three files still contributes each measurement just once.
    internal const string Engineering = """
        engineering_context AS (
            SELECT DISTINCT session_id, stint_id AS stint_uuid, context FROM visible
        ), setups AS (
            SELECT session_id, stint_uuid, JSON_VALUE(t,'$.version') AS setup_version_id,
                JSON_VALUE(t,'$.key') AS field_key, JSON_VALUE(t,'$.position') AS field_position,
                JSON_VALUE(t,'$.target') AS target, JSON_VALUE(t,'$.units') AS units
            FROM engineering_context, UNNEST(JSON_QUERY_ARRAY(context,'$.targets')) t
        ), measurements AS (
            SELECT session_id, stint_uuid, JSON_VALUE(m,'$.key') AS field_key, JSON_VALUE(m,'$.position') AS field_position,
                CAST(JSON_VALUE(m,'$.reading') AS BIGNUMERIC) AS reading, JSON_VALUE(m,'$.units') AS units,
                IF(JSON_VALUE(m,'$.direct')='true','stint','session') AS source,
                TIMESTAMP(JSON_VALUE(m,'$.at')) AS measured_at, JSON_VALUE(m,'$.group') AS group_id,
                JSON_VALUE(m,'$.phase') AS phase, JSON_VALUE(m,'$.id') AS reading_id
            FROM engineering_context, UNNEST(JSON_QUERY_ARRAY(context,'$.checks')) m
        ), conditions AS (
            SELECT m.session_id, m.stint_uuid, field_key, field_position, CAST(reading AS STRING) AS reading,
                units, source, measured_at, group_id, phase
            FROM engineering_context e JOIN measurements m USING (session_id, stint_uuid)
            WHERE reading_id IN (SELECT JSON_VALUE(c,'$.id') FROM UNNEST(JSON_QUERY_ARRAY(e.context,'$.conditions')) c)
            UNION ALL
            SELECT session_id, stint_uuid, 'track_condition', 'car', JSON_VALUE(context,'$.track'),
                NULL, JSON_VALUE(context,'$.source'), NULL, NULL, NULL
            FROM engineering_context WHERE JSON_VALUE(context,'$.track') IS NOT NULL
        )
        """;
}
