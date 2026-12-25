namespace InfernoCloud.Data;

/// <summary>
/// The only fields of entered data that leave PostgreSQL (#438 F9). The migrator
/// projects these names and the hourly job gives the same names types in BigQuery.
/// Never take a column from a request or include people's names, notes, evidence
/// descriptions, raw samples or access rules. Source recording facts remain external.
/// </summary>
public sealed record EnteredTable(string Table, string Columns, string? Parent = null, string? ParentKey = null, bool Marked = false)
{
    public IEnumerable<string> Names => Columns.Split(' ');

    public static readonly EnteredTable[] All =
    [
        new("car", "name manufacturer model model_year retired_at", Marked:true),
        new("event", "name kind time_zone starts_on ends_on venue", Marked:true),
        new("session", "event_id name kind ord venue_day track_condition planned_start planned_end actual_start actual_end", "event", Marked:true),
        new("stint", "session_id ord state car_id driver_id planned_start planned_end pit_out_at pit_in_at track_condition setup_version_id", "session", Marked:true),
        new("setup_version", "car_id template_id recorded_at author_id forked_from_id", "car"),
        new("setup_field", "template_id key field_position type canonical_unit custom_unit_label"),
        new("setup_value", "template_id setup_version_id field_id key canonical_unit field_position number_value text_value", "setup_version"),
        new("measurement_field", "template_id key field_position scope canonical_unit custom_unit_label"),
        new("measurement_group", "template_id stint_id session_id measured_at phase author_id"),
        new("measurement", "group_id template_id field_id field_position value unit supersedes_id entered_by received_at", "measurement_group", "group_id"),
        new("logger", "serial"),
        new("channel_profile", "name"),
        new("channel_profile_version", "profile_id revision"),
        new("channel_preference", "version_id standard source_name unit"),
        new("car_profile", "car_id profile_id revision", "car"),
        new("recording_mapping", "recording_id version_id revision"),
        new("recording_channel_override", "recording_id standard raw_name revision"),
        new("recording_clock_correction", "recording_id offset_ms revision"),
        new("stint_logger", "stint_id car_id logger_id revision", "stint"),
        new("pit_period", "period_key"),
        new("pit_fragment", "period_id recording_id revision start_ms end_ms t0_utc device_serial"),
        new("pit_review", "period_id revision decision stint_id car_id logger_id"),
        new("pit_approval", "review_id fragment_id clock_revision"),
    ];

    public static string TypeOf(string name) => name switch
    {
        "t0_utc" => "TIMESTAMP",
        "number_value" or "value" => "BIGNUMERIC",
        "ord" or "model_year" or "revision" or "clock_revision" or "offset_ms" or "start_ms" or "end_ms" => "INT64",
        "starts_on" or "ends_on" or "venue_day" => "DATE",
        _ when name.EndsWith("_at", StringComparison.Ordinal) || name.StartsWith("actual_", StringComparison.Ordinal)
            || name.StartsWith("planned_", StringComparison.Ordinal) => "TIMESTAMP",
        _ => "STRING",
    };
}
