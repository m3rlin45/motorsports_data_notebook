namespace InfernoCloud.Service;

public sealed partial record TelemetryQuery
{
    // Only the reviewed M1 index ships with the service. No team file or client literal is SQL.
    internal static readonly string Circuits = CircuitRelation();

    private static string CircuitRelation()
    {
        using var data = typeof(TelemetryQuery).Assembly.GetManifestResourceStream("M1.json")!;
        using var bytes = new MemoryStream();
        data.CopyTo(bytes);
        return $$"""
            circuits AS (
              SELECT DISTINCT session_id, layout_id, JSON_VALUE(m,'$.fingerprint') IS NOT NULL AS surveyed,
                IF(JSON_VALUE(m,'$.fingerprint') IS NULL,NULL,'M1') AS ver, JSON_VALUE(m,'$.fingerprint') AS fingerprint,
                CAST(JSON_VALUE(m,'$.ds_m') AS FLOAT64) AS ds_m, CAST(JSON_VALUE(m,'$.stations') AS INT64) AS stations,
                CAST(JSON_VALUE(m,'$.length_m') AS FLOAT64) AS length_m, CAST(JSON_VALUE(m,'$.scale') AS FLOAT64) AS scale,
                JSON_VALUE(m,'$.provenance') AS provenance, JSON_VALUE(m,'$.licence') AS licence, JSON_QUERY(m,'$.gates') AS gates
              FROM visible LEFT JOIN UNNEST(JSON_QUERY_ARRAY(CAST(FROM_BASE64('{{Convert.ToBase64String(bytes.ToArray())}}') AS STRING))) m
              ON layout_id=JSON_VALUE(m,'$.layout_id')
            )
            """;
    }
}
