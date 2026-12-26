using System.Security.Cryptography;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class PolicyTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private const string RolesUnchanged = "The roles are as the script says. Nothing changed.";
    private const string PoliciesUnchanged = "The grants and policies are as the policy script says. Nothing changed.";
    private const string PoliciesChanged = "The policy script has changed since the last run: the migrate step applies it.";
    private const string PutBack = "The grants and policies were not as the last run left them, and the policy script has not changed: ";
    private const string DisableTeamRowSecurity = "alter table team.person disable row level security";
    private const string CurrentVersionReached = "The database is at version 29.";
    private const string CurrentVersionUnchanged = "The database is at version 29, as the files are.";
    private const string ApplyingSessionViews = "Applying 0013_session_views.";
    private const string ApplyingOperatorIap = "Applying 0014_operator_iap.";
    private const string ApplyingRawUploads = "Applying 0015_raw_uploads.";
    private const string ApplyingDevices = "Applying 0016_device_uploads.";

    private const string ApplyingFileLifecycle = "Applying 0017_raw_file_lifecycle.";
    private const string ApplyingTestTeam = "Applying 0018_test_team.";
    private const string ApplyingImport = "Applying 0020_import.";
    private const string ApplyingRecordingRemoved = "Applying 0021_recording_removed.";
    private const string ApplyingIncomingQuota = "Applying 0026_incoming_quota.";
    private const string ApplyingCancelAttempts = "Applying 0027_cancel_attempts.";
    private const string ApplyingSessionPlans = "Applying 0028_session_plans.";
    private const string ApplyingLinkedClient = "Applying 0029_linked_client.";

    private const string ApplyingRace = "Applying 0022_race_day.";
    private static readonly string[] RecordingTables = ["logger", "channel_profile", "channel_profile_version", "channel_preference", "car_profile", "recording_mapping", "recording_channel_override", "recording_clock_correction", "stint_logger", "pit_period", "pit_fragment", "pit_review", "pit_approval"];
    private static readonly string[] SheetTables = ["setup_template", "setup_field", "measurement_template", "measurement_field", "setup_version", "setup_value", "note", "measurement_group", "measurement"];
    private static readonly string[] EnteredTables = ["entered_stamp"];
    private static readonly string[] EnteredSources = ["setup_field", "setup_value", "measurement_field", "measurement", "logger", "channel_profile", "channel_profile_version", "channel_preference", "recording_mapping", "recording_channel_override", "recording_clock_correction", "pit_period", "pit_fragment", "pit_review", "pit_approval"];
    private static readonly string[] RaceTables = ["car", "event", "race_receipt", "race_scope", "session", "stint"];
    private static readonly string[] UploadTables = ["device", "device_upload", "raw_file", "raw_purge", "recording", "recording_source"];
    private static readonly string[] RawPoliciesTaken =
    [
        .. UploadTables.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table => $"row-level security is on on every team table: alter table team.{table} enable row level security"),
        .. UploadTables.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table => $"row-level security is forced, the tables' owner included on every team table: alter table team.{table} force row level security"),
        .. EnteredSources.Select(table =>
            $"team.{table} has the policy guard_p, as written: create policy guard_p on team.{table} for select to guard_owner using (true)"),
        .. EnteredTables.Select(table =>
            $"team.{table} has the policy guard_p, as written: create policy guard_p on team.{table} for all to guard_owner using (true) with check (true)"),
        .. UploadTables.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table => $"every team table has the policy team_p, as written: create policy team_p on team.{table} for all to team_role "
            + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))"),
        .. UploadTables.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table => $"every team table has the policy migrator_p, as written: create policy migrator_p on team.{table} for all to migrator using (true) with check (true)"),
        "team.device has the policy signin_p, as written: create policy signin_p on team.device for all to signin_role using (true) with check (true)",
        .. new[] { "device", "device_upload", "raw_file", "raw_purge", "recording", "recording_source", "team" }.Concat(new[] { "car", "event", "session", "stint", "note", "race_receipt", "setup_version", "measurement_group", "stint_logger", "car_profile" }).Select(table =>
            $"team.{table} has the policy guard_p, as written: create policy guard_p on team.{table} for all to guard_owner using (true) with check (true)"),
        "team.person has the policy race_purge, as written: create policy race_purge on team.person for update to guard_owner using (true) with check (true)",
        "team.person has the policy race_remove, as written: create policy race_remove on team.person for delete to guard_owner using (true)",
        .. UploadTables.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table => $"every team table has the policy support_p, as written: create policy support_p on team.{table} for select to support_role using (team_id = (select guard.support_team_id()))"),
        .. new[] { "raw_file", "raw_purge", "device_upload", "recording", "recording_source" }.Select(table =>
            $"team.{table} has the policy cli_read, as written: create policy cli_read on team.{table} for select to team_role using (team_id = (select guard.cli_team_id(false)))"),
        "team.raw_file has the policy cli_insert, as written: create policy cli_insert on team.raw_file for insert to team_role with check (team_id = (select guard.cli_team_id(true)))",
        "team.raw_file has the policy cli_update, as written: create policy cli_update on team.raw_file for update to team_role using (team_id = (select guard.cli_team_id(true))) with check (team_id = (select guard.cli_team_id(true)))",
        "team.raw_purge has the policy cli_delete, as written: create policy cli_delete on team.raw_purge for delete to team_role using (team_id = (select guard.cli_team_id(true)))",
        .. new[] { "raw_file", "raw_purge", "device_upload" }.Select(table =>
            $"team.{table} has the policy uploader_read, as written: create policy uploader_read on team.{table} for select to team_role using (team_id = (select guard.uploader_team_id()))"),
        "team.raw_file has the policy uploader_insert, as written: create policy uploader_insert on team.raw_file for insert to team_role with check (team_id = (select guard.uploader_team_id()))",
        "team.raw_file has the policy uploader_update, as written: create policy uploader_update on team.raw_file for update to team_role "
            + "using (team_id = (select guard.uploader_team_id()) and state = 'uploading') with check (team_id = (select guard.uploader_team_id()) and deleted_at is null)",
    ];

    private static readonly string[] RawPurgeReadTaken =
    [
        .. new[] { "raw_purge", "recording", "recording_source" }.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table => $"team_role may select on every table of team with no column withheld: grant select on team.{table} to team_role"),
    ];

    private static readonly string[] RaceWrites =
    [
        .. RaceTables.Where(table => table != "car").Select(table => $"team_role may insert on every table of team the web server writes: grant insert on team.{table} to team_role"),
        .. RaceTables.Where(table => table != "car").Select(table => $"team_role may delete on every table of team the web server writes: grant delete on team.{table} to team_role"),
        "team_role may update every column but a row's team on every table of team the web server writes: grant update (id, name, kind, time_zone, venue, starts_on, ends_on, deleted_at, row_version, source, received_at) on team.event to team_role",
        "team_role may update every column but a row's team on every table of team the web server writes: grant update (id, membership_id, author, subject, kind, digest, status, client_at, client_clock_offset_ms, received_at, data_version) on team.race_receipt to team_role",
        "team_role may update every column but a row's team on every table of team the web server writes: grant update (id, member_id, car_id, event_id, expires_at) on team.race_scope to team_role",
        "team_role may update every column but a row's team on every table of team the web server writes: grant update (id, event_id, name, kind, ord, venue_day, track_condition, planned_start, planned_end, actual_start, actual_end, deleted_at, row_version, source, received_at, plans) on team.session to team_role",
        "team_role may update every column but a row's team on every table of team the web server writes: grant update (id, session_id, ord, state, car_id, driver_id, planned_start, planned_end, pit_out_at, pit_in_at, track_condition, deleted_at, row_version, source, received_at, setup_version_id) on team.stint to team_role",
    ];

    private static readonly string[] RawTeamGrantsTaken =
    [
        "team_role may update the column raw_upload_lock on team.team: grant update (raw_upload_lock) on team.team to team_role",
        "team_role may update the column data_version on team.team: grant update (data_version) on team.team to team_role",
        "team_role may select on team.raw_file: grant select on team.raw_file to team_role",
        "team_role may insert on team.car: grant insert on team.car to team_role",
        .. new[] { "name", "manufacturer", "model", "model_year", "chassis_number", "retired_at", "deleted_at", "row_version", "received_at" }.Select(column => $"team_role may update the column {column} on team.car: grant update ({column}) on team.car to team_role"),
        .. RecordingTables.Select(table => $"team_role may insert on team.{table}: grant insert on team.{table} to team_role"),
        .. SheetTables.Select(table => $"team_role may insert on team.{table}: grant insert on team.{table} to team_role"),
        .. new[] { "body", "deleted_at", "row_version", "client_at", "client_clock_offset_ms", "entered_by", "received_at" }.Select(column => $"team_role may update the column {column} on team.note: grant update ({column}) on team.note to team_role"),
        "team_role may insert on team.raw_file: grant insert on team.raw_file to team_role",
        "team_role may delete on team.raw_file: grant delete on team.raw_file to team_role",
        "team_role may update the column state on team.raw_file: grant update (state) on team.raw_file to team_role",
        "team_role may update the column session_url on team.raw_file: grant update (session_url) on team.raw_file to team_role",
        "team_role may update the column stored_at on team.raw_file: grant update (stored_at) on team.raw_file to team_role",
        "team_role may update the column deleted_at on team.raw_file: grant update (deleted_at) on team.raw_file to team_role",
        "team_role may insert on team.raw_purge: grant insert on team.raw_purge to team_role",
        "team_role may delete on team.raw_purge: grant delete on team.raw_purge to team_role",
        .. new[] { "team_id", "size", "state", "expires_at", "retain_until" }.Select(column =>
            $"team_role may select the column {column} on team.device_upload: grant select ({column}) on team.device_upload to team_role"),
    ];

    private static readonly string[] DeviceSignInGrantsTaken =
    [
        "signin_role may select on team.device: grant select on team.device to signin_role",
        "signin_role may insert on team.device: grant insert on team.device to signin_role",
        "signin_role may update the column revoked_at on team.device: grant update (revoked_at) on team.device to signin_role",
    ];

    private static readonly string[] EnteredGrants =
    [
        .. EnteredSources.Select(table => $"guard_owner may select on team.{table}: grant select on team.{table} to guard_owner"),
        .. new[] { "select", "insert", "update" }.Select(verb => $"guard_owner may {verb} on team.entered_stamp: grant {verb} on team.entered_stamp to guard_owner"),
    ];

    private static readonly string[] DeviceGuardGrantsTaken =
    [
        "guard_owner may select on team.device: grant select on team.device to guard_owner",
        "guard_owner may update the column last_seen_at on team.device: grant update (last_seen_at) on team.device to guard_owner",
        .. new[] { "select", "insert", "delete" }.Select(verb => $"guard_owner may {verb} on team.device_upload: grant {verb} on team.device_upload to guard_owner"),
        .. new[] { "state", "session_url", "retain_until", "cancel_tried_at" }.Select(column => $"guard_owner may update the column {column} on team.device_upload: grant update ({column}) on team.device_upload to guard_owner"),
        "guard_owner may select the column team_id on team.team: grant select (team_id) on team.team to guard_owner",
        "guard_owner may update the column raw_upload_lock on team.team: grant update (raw_upload_lock) on team.team to guard_owner",
        .. new[] { "select", "insert", "delete" }.Select(verb => $"guard_owner may {verb} on team.raw_file: grant {verb} on team.raw_file to guard_owner"),
        "guard_owner may update the column state on team.raw_file: grant update (state) on team.raw_file to guard_owner",
        "guard_owner may update the column session_url on team.raw_file: grant update (session_url) on team.raw_file to guard_owner",
        "guard_owner may update the column retain_until on team.raw_file: grant update (retain_until) on team.raw_file to guard_owner",
        "guard_owner may update the column cancel_tried_at on team.raw_file: grant update (cancel_tried_at) on team.raw_file to guard_owner",
        .. new[] { "import_state", "import_reason", "import_at" }.Select(column => $"guard_owner may update the column {column} on team.raw_file: grant update ({column}) on team.raw_file to guard_owner"),
        .. new[] { "select", "insert", "delete" }.Select(verb => $"guard_owner may {verb} on team.recording: grant {verb} on team.recording to guard_owner"),
        "guard_owner may update the column removed_at on team.recording: grant update (removed_at) on team.recording to guard_owner",
        .. new[] { "select", "insert", "delete" }.Select(verb => $"guard_owner may {verb} on team.recording_source: grant {verb} on team.recording_source to guard_owner"),
        "guard_owner may select on team.raw_purge: grant select on team.raw_purge to guard_owner",
        "guard_owner may insert on team.raw_purge: grant insert on team.raw_purge to guard_owner",
        "guard_owner may select the column data_version on team.team: grant select (data_version) on team.team to guard_owner",
        "guard_owner may update the column data_version on team.team: grant update (data_version) on team.team to guard_owner",
        "guard_owner may update the column name on team.person: grant update (name) on team.person to guard_owner",
        "guard_owner may update the column row_version on team.person: grant update (row_version) on team.person to guard_owner",
        "guard_owner may delete on team.person: grant delete on team.person to guard_owner",
        "guard_owner may update the column name on team.raw_file: grant update (name) on team.raw_file to guard_owner",
        "guard_owner may select on team.race_receipt: grant select on team.race_receipt to guard_owner",
        "guard_owner may insert on team.race_receipt: grant insert on team.race_receipt to guard_owner",
        "guard_owner may select on team.stint_logger: grant select on team.stint_logger to guard_owner",
        "guard_owner may select on team.car_profile: grant select on team.car_profile to guard_owner",
        "guard_owner may select on team.setup_version: grant select on team.setup_version to guard_owner",
        "guard_owner may select on team.measurement_group: grant select on team.measurement_group to guard_owner",
        "guard_owner may select on team.car: grant select on team.car to guard_owner",
        "guard_owner may update the column deleted_at on team.car: grant update (deleted_at) on team.car to guard_owner",
        "guard_owner may delete on team.car: grant delete on team.car to guard_owner",
        "guard_owner may select on team.event: grant select on team.event to guard_owner",
        "guard_owner may update the column deleted_at on team.event: grant update (deleted_at) on team.event to guard_owner",
        "guard_owner may delete on team.event: grant delete on team.event to guard_owner",
        "guard_owner may select on team.stint: grant select on team.stint to guard_owner",
        "guard_owner may update the column driver_id on team.stint: grant update (driver_id) on team.stint to guard_owner",
        "guard_owner may update the column car_id on team.stint: grant update (car_id) on team.stint to guard_owner",
        "guard_owner may update the column row_version on team.stint: grant update (row_version) on team.stint to guard_owner",
        "guard_owner may update the column setup_version_id on team.stint: grant update (setup_version_id) on team.stint to guard_owner",
        "guard_owner may delete on team.stint: grant delete on team.stint to guard_owner",
        "guard_owner may select on team.session: grant select on team.session to guard_owner",
        "guard_owner may update the column deleted_at on team.session: grant update (deleted_at) on team.session to guard_owner",
        "guard_owner may delete on team.session: grant delete on team.session to guard_owner",
        "guard_owner may select on team.note: grant select on team.note to guard_owner",
        "guard_owner may update the column deleted_at on team.note: grant update (deleted_at) on team.note to guard_owner",
        "guard_owner may delete on team.note: grant delete on team.note to guard_owner",
        .. new[] { "select", "insert", "update" }.Select(verb => $"guard_owner may {verb} on operator.raw_scan: grant {verb} on operator.raw_scan to guard_owner"),
    ];

    private static readonly string[] DeviceStatsTaken =
    [
        .. new[] { "team_id", "id", "membership_id", "token_hash", "name", "created_at", "last_seen_at", "revoked_at" }
            .Select(column => $"no statistics are gathered on a column of a team table: alter table team.device alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "device_id", "sha256", "size", "name", "modified_ms", "created_at", "expires_at", "state", "session_url", "retain_until", "cancel_tried_at" }
            .Select(column => $"no statistics are gathered on a column of a team table: alter table team.device_upload alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "kind", "row_key", "digest", "data_version", "changed_at" }
            .Select(column => $"no statistics are gathered on a column of a team table: alter table team.entered_stamp alter column {column} set statistics 0"),
    ];

    private const string RawSupportGrantTaken =
        "support_role may select every column but session_url on team.raw_file: "
        + "grant select (team_id, id, sha256, size, name, modified_ms, person_id, created_at, expires_at, state, stored_at, device_id, deleted_at, import_state, import_reason, import_at, retain_until, cancel_tried_at) on team.raw_file to support_role";

    private static readonly string[] RawPurgeSupportTaken =
    [
        .. new[] { "raw_purge", "recording", "recording_source" }.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table => $"support_role may select on every table of team with no column withheld: grant select on team.{table} to support_role"),
    ];

    private static readonly string[] MeasurementStats =
    [
        .. new[] { "team_id", "id", "group_id", "template_id", "field_id", "field_position", "value", "unit", "supersedes_id", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.measurement alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "template_id", "key", "label_en", "section", "display_order", "field_position", "type", "scope", "canonical_unit", "default_unit", "custom_unit_label", "minimum", "maximum", "step", "codes", "labels_en", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.measurement_field alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "template_id", "stint_id", "session_id", "measured_at", "phase", "author_id", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.measurement_group alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "template_key", "version", "name", "description", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.measurement_template alter column {column} set statistics 0"),
    ];

    private static readonly string[] NoteStats =
    [
        .. new[] { "team_id", "id", "event_id", "session_id", "stint_id", "car_id", "setup_version_id", "body", "author_id", "recorded_at", "deleted_at", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.note alter column {column} set statistics 0"),
    ];

    private static readonly string[] RawStatsTaken =
    [
        .. new[] { "team_id", "id", "membership_id", "author", "subject", "kind", "digest", "status", "client_at", "client_clock_offset_ms", "received_at", "data_version" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.race_receipt alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "member_id", "car_id", "event_id", "expires_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.race_scope alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "sha256", "size", "name", "modified_ms", "person_id", "created_at", "expires_at", "state", "session_url", "stored_at", "device_id", "deleted_at", "import_state", "import_reason", "import_at", "retain_until", "cancel_tried_at" }
            .Select(column => $"no statistics are gathered on a column of a team table: alter table team.raw_file alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "sha256" }
            .Select(column => $"no statistics are gathered on a column of a team table: alter table team.raw_purge alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "fingerprint", "device_serial", "t0_utc", "clock_source", "duration_ms", "samples", "created_at", "removed_at" }
            .Select(column => $"no statistics are gathered on a column of a team table: alter table team.recording alter column {column} set statistics 0"),
        .. new[] { "channel_names", "channel_units" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.recording alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "recording_id", "standard", "raw_name", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.recording_channel_override alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "recording_id", "offset_ms", "revision", "explanation", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.recording_clock_correction alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "recording_id", "version_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.recording_mapping alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "raw_file_id", "ord", "recording_id", "driver", "vehicle", "venue", "series", "session", "comment" }
            .Select(column => $"no statistics are gathered on a column of a team table: alter table team.recording_source alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "event_id", "name", "kind", "ord", "venue_day", "track_condition", "planned_start", "planned_end", "actual_start", "actual_end", "deleted_at", "row_version", "source", "received_at", "plans" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.session alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "template_id", "key", "label_en", "section", "display_order", "field_position", "type", "scope", "canonical_unit", "default_unit", "custom_unit_label", "minimum", "maximum", "step", "codes", "labels_en", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.setup_field alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "template_key", "version", "name", "description", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.setup_template alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "template_id", "setup_version_id", "field_id", "field_position", "number_value", "text_value", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.setup_value alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "car_id", "template_id", "recorded_at", "author_id", "label", "forked_from_id", "client_at", "client_clock_offset_ms", "entered_by", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.setup_version alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "session_id", "ord", "state", "car_id", "driver_id", "planned_start", "planned_end", "pit_out_at", "pit_in_at", "track_condition", "deleted_at", "row_version", "source", "received_at", "setup_version_id" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.stint alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "stint_id", "car_id", "logger_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.stint_logger alter column {column} set statistics 0"),
        "no statistics are gathered on a column of a team table: alter table team.team alter column raw_upload_lock set statistics 0",
        .. new[] { "data_version" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.team alter column {column} set statistics 0"),
        "no statistics are gathered on an expression of a team table's index: alter index team.car_team_name alter column 2 set statistics 0",
    ];

    private const string ApplyingSecurityLedger = "Applying 0019_security_ledger.";

    private static string LedgerFunctionWritten =>
        $"the function operator.capture_security_change is as written: {Function.All.Single(function => function.Name == "capture_security_change").Create}";

    private static readonly string[] LedgerGrants =
    [
        "signin_role may select on operator.security_ledger: grant select on operator.security_ledger to signin_role",
        .. new[] { "transaction_id", "kind", "account_id", "team_id", "target_id", "role", "prior_role", "state" }.Select(column =>
            $"signin_role may insert the column {column} on operator.security_ledger: grant insert ({column}) on operator.security_ledger to signin_role"),
    ];

    private static readonly string[] LedgerTriggers = Trigger.All
        .Where(trigger => trigger.RequiresTable == "operator.security_ledger")
        .Select(trigger => $"{trigger.Schema}.{trigger.Table} has the trigger {trigger.Name}, as written: {trigger.Create}")
        .ToArray();

    private static readonly IReadOnlyList<Rule> Script = Policies.Script();

    private async Task<(bool Passed, List<string> Lines)> RunGuard(string database = TestCluster.Database)
    {
        var said = new List<string>();
        await using var setup = cluster.As(Logins.Setup, errorDetail: true, database: database);
        var passed = await Guard.RunAsync(setup, Logins, TestCluster.Admin, said.Add, Cancel);
        return (passed, [.. said.Where(line => !line.StartsWith("found: ", StringComparison.Ordinal))]);
    }

    private async Task<List<string>> Migrate(IReadOnlyList<MigrationFile> files, string database = TestCluster.Database)
    {
        var said = new List<string>();
        await using var migrator = cluster.As(Logins.Migrator, TimeSpan.Zero, errorDetail: true, database: database);
        await Migrator.RunAsync(migrator, files, Logins, TestCluster.Admin, said.Add, Cancel);
        return said;
    }

    private async Task NothingToChange(IReadOnlyList<MigrationFile>? files = null)
    {
        await GuardFindsNothingToChange();
        await MigrationFindsNothingToChange(files ?? MigrationFile.Shipped());
    }

    private async Task GuardFindsNothingToChange()
    {
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], guard.Lines);
    }

    private async Task MigrationFindsNothingToChange(IReadOnlyList<MigrationFile> files)
    {
        Assert.Equal(
            [
                "The grants and policies are as the policy script says.",
                "The catalog test passed.",
                $"The database is at version {files.Count}, as the files are.",
            ],
            await Migrate(files)
        );
    }

    private static int RuleOf(string line)
    {
        var found = Script
            .Select((rule, position) => (rule.What, position))
            .Where(rule => line.StartsWith(rule.What + ": ", StringComparison.Ordinal))
            .MaxBy(rule => rule.What.Length);
        Assert.True(found.What is not null, $"No rule of the policy script says: {line}");
        return found.position;
    }

    private static int RuleNamed(string what) => Script.Select(rule => rule.What).ToList().IndexOf(what);

    private static void AssertTheFirstDeployOfTheTables(List<string> lines, string[] firstPass, string[] teamTables)
    {
        var shipped = MigrationFile.Shipped();
        var applying = shipped.Select(file => $"Applying {file.Version:0000}_{file.Name}.").ToArray();
        var first = lines.IndexOf(applying[0]);
        var made = lines.FindIndex(line => line.StartsWith("The policy script made ", StringComparison.Ordinal));
        Assert.True(first >= 0 && made > first, string.Join("\n", lines));

        Assert.Equal(firstPass, lines[..first]);
        Assert.Equal(applying, lines[first..(first + applying.Length)]);
        var second = lines[(first + applying.Length)..made];
        Assert.Equal(
            [
                $"The policy script made {firstPass.Length + second.Count} change(s).",
                "The catalog test passed.",
                $"The database is at version {shipped.Count}.",
            ],
            lines[made..]
        );

        Assert.DoesNotContain(lines, line => line.Contains(": drop ", StringComparison.Ordinal) || line.Contains(": revoke ", StringComparison.Ordinal));

        // The second pass in the script's order, and nothing of the first: row-level security
        // before the policies, the policies before the rights, the triggers last.
        var order = second.Select(RuleOf).ToArray();
        Assert.Equal(order.Order(), order);
        Assert.True(
            order.Min() > RuleNamed("each role runs the functions of guard_owner's that name it"),
            "The second pass made a function or gave a right to run one."
        );
        foreach (
            var what in new[]
            {
                "row-level security is on on every team table",
                "row-level security is forced, the tables' owner included on every team table",
                "every team table has the policy team_p, as written",
                "every team table has the policy migrator_p, as written",
                "every team table has the policy support_p, as written",
            }
        )
        {
            Assert.Equal(teamTables.Length, second.Count(line => line.StartsWith(what + ": ", StringComparison.Ordinal)));
        }

        Assert.Contains(
            "row-level security is on on every team table: alter table team.membership enable row level security",
            second
        );
        Assert.Contains(
            "every team table has the policy team_p, as written: create policy team_p on team.person for all to team_role "
                + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
            second
        );
        Assert.Contains(
            "team_role may update every column but a row's team on every table of team the web server writes: "
                + "grant update (id, name, removed_at, created_at, support_person_id, row_version) on team.person to team_role",
            second
        );
        Assert.Contains("team.membership has the policy signin_p, as written: create policy signin_p on team.membership for all to signin_role using (true) with check (true)", second);
        Assert.Contains(
            "every team table has the policy support_p, as written: create policy support_p on team.person for select to support_role "
                + "using (team_id = (select guard.support_team_id()))",
            second
        );
        Assert.Contains("support_role may select on every table of team with no column withheld: grant select on team.person to support_role", second);
        Assert.Contains(
            "no statistics are gathered on a column of a team table: alter table team.membership alter column team_id set statistics 0",
            second
        );
        Assert.Equal(
            Trigger.All.Select(trigger => $"{trigger.Schema}.{trigger.Table} has the trigger {trigger.Name}, as written: {trigger.Create}"),
            second.Where(line => line.Contains(" has the trigger ", StringComparison.Ordinal))
        );
    }

    private static readonly string[] SupportMayRun =
    [
        "each role runs the functions of guard_owner's that name it: grant execute on function "
            + "guard.support_enter(team uuid, reason text) to support_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_team_id() to support_role",
    ];

    private const string SupportUsesTeam =
        "each role that works in a schema of migrator's may use it: grant usage on schema team to support_role";

    private static readonly (string, string, string)[] OperatorGrants =
    [
        ("master_role", "select", "operator_account"),
        ("master_role", "insert", "operator_account"),
        ("master_role", "update (removed_at)", "operator_account"),
        ("master_role", "select", "operator_credential"),
        ("master_role", "insert", "operator_credential"),
        ("master_role", "update (sign_count)", "operator_credential"),
        ("master_role", "update (last_used_at)", "operator_credential"),
        ("master_role", "delete", "operator_credential"),
        ("master_role", "select", "operator_enrolment"),
        ("master_role", "insert", "operator_enrolment"),
        ("master_role", "update (used_at)", "operator_enrolment"),
        ("master_role", "select", "operator_session"),
        ("master_role", "insert", "operator_session"),
        ("master_role", "update (ended_at)", "operator_session"),
        ("master_role", "select", "operator_ceremony"),
        ("master_role", "insert", "operator_ceremony"),
        ("master_role", "update (used_at)", "operator_ceremony"),
        .. Policies.ActionAsked.Select(column => ("master_role", $"insert ({column})", "operator_action")),
        ("master_role", "select", "operator_action"),
        ("master_role", "update (approved_at)", "operator_action"),
        ("master_role", "update (approved_with)", "operator_action"),
        ("master_role", "update (iap_approved_at)", "operator_action"),
        ("master_role", "select", "operator_action_address"),
        ("master_role", "insert", "operator_action_address"),
        ("master_role", "select", "support_person"),
        ("signin_role", "select", "operator_action"),
        ("signin_role", "update (execution)", "operator_action"),
        ("signin_role", "update (started_at)", "operator_action"),
        ("signin_role", "update (ended_at)", "operator_action"),
        ("signin_role", "update (outcome)", "operator_action"),
        ("signin_role", "select", "operator_action_address"),
        ("signin_role", "delete", "operator_action_address"),
        ("signin_role", "select (id)", "operator_account"),
        ("signin_role", "select (removed_at)", "operator_account"),
        ("signin_role", "select (iap_subject)", "operator_account"),
        ("signin_role", "select (id)", "operator_credential"),
        ("signin_role", "select (operator_id)", "operator_credential"),
        .. Policies.ForgetsBy.Select(column => ("guard_owner", $"select ({column})", "operator_action")),
        ("guard_owner", "delete", "operator_action"),
        ("guard_owner", "select (action_id)", "operator_action_address"),
        ("guard_owner", "delete", "operator_action_address"),
        ("guard_owner", "select (expires_at)", "operator_ceremony"),
        ("guard_owner", "delete", "operator_ceremony"),
        ("guard_owner", "select (expires_at)", "operator_session"),
        ("guard_owner", "delete", "operator_session"),
        ("guard_owner", "select (expires_at)", "operator_enrolment"),
        ("guard_owner", "delete", "operator_enrolment"),
    ];

    private static readonly string[] OperatorAccountsTaken =
    [
        "Applying 0011_operator_accounts.",
        "Applying 0012_operator_actions.",
        .. OperatorGrants.Select(grant =>
            grant.Item2.IndexOf(" (", StringComparison.Ordinal) is var open and > 0
                ? $"{grant.Item1} may {grant.Item2[..open]} the column {grant.Item2[(open + 2)..^1]} on operator.{grant.Item3}: grant {grant.Item2} on operator.{grant.Item3} to {grant.Item1}"
                : $"{grant.Item1} may {grant.Item2} on operator.{grant.Item3}: grant {grant.Item2} on operator.{grant.Item3} to {grant.Item1}"
        ),
    ];

    private static string OperatorAccountsAside(string rows) =>
        string.Join(
            '\n',
            rows.Split('\n')
                .Where(line =>
                    line is not ("operator.operator_account: " or "operator.operator_ceremony: " or "operator.operator_credential: "
                        or "operator.operator_enrolment: " or "operator.operator_session: " or "operator.operator_action: "
                        or "operator.operator_action_address: " or "operator.security_ledger: ")
                )
        );

    private const string MasterUsesOperator =
        "each role that works in a schema of migrator's may use it: grant usage on schema operator to master_role";
    private const string SupportUsesGuard =
        "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to support_role";

    private const string SystemUsesGuard =
        "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to system_role";
    private const string SystemMayRun =
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.operator_forget() to system_role";

    private const string SystemMayRunSupport =
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_forget() to system_role";

    private const string GuardDeletesEntries =
        "guard_owner may delete on operator.support_entry: grant delete on operator.support_entry to guard_owner";

    private static readonly string[] SystemDeletesSignIns =
    [
        "system_role may select the column revoked_at on account.sign_in: grant select (revoked_at) on account.sign_in to system_role",
        "system_role may select the column expires_at on account.sign_in: grant select (expires_at) on account.sign_in to system_role",
        "system_role may delete on account.sign_in: grant delete on account.sign_in to system_role",
    ];

    private static readonly string[] FunctionsMade =
    [
        "a function migrator makes can be run by nobody until it says who: "
            + "alter default privileges revoke execute on functions from public",
        "a function guard_owner makes can be run by nobody until it says who: "
            + "alter default privileges revoke execute on functions from public",
        .. Function.All.Select(function => $"the function {function.Schema}.{function.Name} is as written: {function.Create}"),
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_id() to team_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.cli_team_id(writes boolean) to team_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.uploader_team_id() to team_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function "
            + "guard.enter(hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean) to team_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function "
            + "guard.enter_cli(hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean, OUT cli text, OUT read_only boolean) to team_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function "
            + "guard.enter_uploader(hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean, OUT uploader text) to team_role",
        TeamNameMayRun,
        .. SupportMayRun,
        SystemMayRun,
        SystemMayRunSupport,
        .. DevicePolicyExpectations.EntryGrants,
    ];

    private const string TeamNameMayRun =
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_name() to team_role";

    private async Task<string[]> TeamTables()
    {
        await using var look = cluster.AsSuperuser();
        return await World.TeamTablesAsync(look, Cancel);
    }

    [Fact]
    public async Task ANewInstanceTakesTheShippedFilesInOneDeployAndTheNextChangesNothing()
    {
        await cluster.ResetAsync(Cancel);
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal("The policy script is new to this database: the migrate step applies it.", guard.Lines[^1]);

        var lines = await Migrate(MigrationFile.Shipped());

        AssertTheFirstDeployOfTheTables(
            lines,
            [
                "each role that works in a schema of migrator's may use it: grant usage on schema team to team_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to guard_owner",
                SupportUsesTeam,
                "each role that works in a schema of migrator's may use it: grant usage on schema team to system_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to system_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to system_role",
                MasterUsesOperator,
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to team_role",
                DevicePolicyExpectations.GuardUsage,
                DevicePolicyExpectations.WorkerUsage,
                SupportUsesGuard,
                SystemUsesGuard,
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to migrator",
                .. FunctionsMade,
            ],
            await TeamTables()
        );
        await NothingToChange();
    }

    [Fact]
    public async Task ADatabaseDroppedAndMadeAgainUnderKeptRolesIsRebuiltInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        await cluster.AddReaderAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var first = await Migrate(MigrationFile.Shipped());
        await World.MakeTeamAsync(cluster, "alpha", Cancel);

        await cluster.RemakeDatabaseAsync(Cancel);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        const string connect = "each login may connect to the database: grant connect on database";
        Assert.Equal(
            [
                "each schema exists and is its role's: create schema account authorization migrator",
                "each schema exists and is its role's: create schema guard authorization guard_owner",
                "each schema exists and is its role's: create schema operator authorization migrator",
                "each schema exists and is its role's: create schema team authorization migrator",
                "nobody uses the schema public without being named: revoke all on schema public from public",
                "nobody connects to the database, or makes a temporary table in it, without being named: "
                    + $"revoke all on database {TestCluster.Database} from public",
                $"{connect} {TestCluster.Database} to {Catalog.PersonLogins}",
                $"{connect} {TestCluster.Database} to \"{Logins.Jobs}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Master}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Migrator}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Server}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Setup}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.SignIn}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Worker}\"",
                "The roles script is new to this database: 14 change(s) made.",
                "The policy script is new to this database: the migrate step applies it.",
            ],
            guard.Lines
        );
        Assert.Equal(first, await Migrate(MigrationFile.Shipped()));
        await NothingToChange();

        var team = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        Assert.Equal(
            1L,
            await World.AsServerAsync(
                cluster,
                team.Hash,
                connection => connection.ScalarAsync<long>("select count(*) from team.person", Cancel),
                Cancel
            )
        );
    }

    [Fact]
    public async Task ARehearsalFromEmptyInASecondDatabaseLeavesTheRealOneAsItWas()
    {
        const string rehearsal = "inferno_rehearsal";
        await cluster.ResetAsync(Cancel);
        await cluster.AddReaderAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var first = await Migrate(MigrationFile.Shipped());
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        var before = await Rights();
        var real = await RightsOf(TestCluster.Database);

        await cluster.MakeDatabaseAsync(rehearsal, Cancel);
        try
        {
            var guard = await RunGuard(rehearsal);
            Assert.True(guard.Passed);
            const string connect = "each login may connect to the database: grant connect on database";
            Assert.Equal(
                [
                    "each schema exists and is its role's: create schema account authorization migrator",
                    "each schema exists and is its role's: create schema guard authorization guard_owner",
                    "each schema exists and is its role's: create schema operator authorization migrator",
                    "each schema exists and is its role's: create schema team authorization migrator",
                    "nobody uses the schema public without being named: revoke all on schema public from public",
                    "nobody connects to the database, or makes a temporary table in it, without being named: "
                        + $"revoke all on database {rehearsal} from public",
                    $"{connect} {rehearsal} to {Catalog.PersonLogins}",
                    $"{connect} {rehearsal} to \"{Logins.Jobs}\"",
                    $"{connect} {rehearsal} to \"{Logins.Master}\"",
                    $"{connect} {rehearsal} to \"{Logins.Migrator}\"",
                    $"{connect} {rehearsal} to \"{Logins.Server}\"",
                    $"{connect} {rehearsal} to \"{Logins.Setup}\"",
                    $"{connect} {rehearsal} to \"{Logins.SignIn}\"",
                    $"{connect} {rehearsal} to \"{Logins.Worker}\"",
                    "The roles script is new to this database: 14 change(s) made.",
                    "The policy script is new to this database: the migrate step applies it.",
                ],
                guard.Lines
            );
            Assert.Equal(
                [.. first.Select(line => line.Replace(TestCluster.Database, rehearsal, StringComparison.Ordinal))],
                await Migrate(MigrationFile.Shipped(), rehearsal)
            );

            await NothingToChange();
            Assert.Equal(real, await RightsOf(TestCluster.Database));
        }
        finally
        {
            await cluster.DropDatabaseAsync(rehearsal, Cancel);
        }

        await NothingToChange();
        Assert.Equal(before, await Rights());

        async Task<string[]> Rights() =>
            await look.ScalarAsync<string[]>(
                """
                select array(
                    select format('database %s: %s', datname, coalesce(datacl::text, 'its defaults')) from pg_database
                    union all
                    select format('%s in database %s: %s %s %s, of %s %s',
                        deptype, dbid, classid::regclass, objid, objsubid, refclassid::regclass, refobjid)
                    from pg_shdepend
                    union all
                    select format('%s in %s', member::regrole, roleid::regrole) from pg_auth_members
                    union all
                    select format('%s connects %s at once', rolname, rolconnlimit) from pg_roles
                    order by 1)
                """,
                Cancel
            );

        async Task<string> RightsOf(string database) =>
            await look.ScalarAsync<string>(
                $"select coalesce(datacl::text, 'its defaults') from pg_database where datname = '{database}'",
                Cancel
            );
    }

    [Fact]
    public async Task AnInstanceAtVersionZeroUnderTheEarlierScriptTakesTheFirstTablesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate([]);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop function {string.Join(", ", Function.All.Select(function => $"{function.Schema}.{function.Name}"))};
            alter default privileges for role {Roles.Migrator} grant execute on functions to public;
            alter default privileges for role {Roles.GuardOwner} grant execute on functions to public;
            revoke usage on schema {Roles.GuardSchema} from {Roles.Migrator}, {Roles.System};
            revoke usage on schema {Roles.TeamSchema}, {Roles.GuardSchema} from {Roles.Support};
            drop role {Roles.Support};
            update {Migrator.PolicyTable} set hash = 'the policy script of 813262838';
            update setup.script set hash = 'the roles script of 813262838';
            """,
            Cancel
        );
        Assert.Equal(
            "functions 0, default rights 0, schema rights 14, support role 0",
            await look.ScalarAsync<string>(
                $"""
                select format('functions %s, default rights %s, schema rights %s, support role %s',
                    (select count(*) from pg_proc where pronamespace in ('guard'::regnamespace, 'team'::regnamespace)),
                    (select count(*) from pg_default_acl),
                    (select count(*) from pg_namespace n cross join lateral aclexplode(n.nspacl) a
                        where n.nspname in ('team', 'account', 'operator', 'guard') and a.grantee <> n.nspowner),
                    (select count(*) from pg_roles where rolname = '{Roles.Support}'))
                """,
                Cancel
            )
        );

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal(
            [
                $"each role exists: create role {Roles.Support} nologin noinherit",
                "The roles script has changed since the last run: 1 change(s) made.",
                PoliciesChanged,
            ],
            guard.Lines
        );

        var lines = await Migrate(MigrationFile.Shipped());

        AssertTheFirstDeployOfTheTables(
            lines,
            [
                SupportUsesTeam,
                SupportUsesGuard,
                SystemUsesGuard,
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to migrator",
                .. FunctionsMade,
            ],
            await TeamTables()
        );
        Assert.Equal(Policies.Hash(Script), await look.ScalarAsync<string>($"select hash from {Migrator.PolicyTable}", Cancel));
        await NothingToChange();
    }

    public enum ReaderMade
    {
        Never,

        WithTheRelease,

        AfterTheRelease,
    }

    private static readonly string[] ReaderDressed =
    [
        $"each login can become its role, and inherits nothing from it: grant {Roles.Support} to \"{TestCluster.Reader}\" "
            + "with set true, inherit false, admin false",
        $"each login has its connection limit: alter role \"{TestCluster.Reader}\" connection limit {ConnectionBudget.SupportReader}",
    ];

    private static readonly string PeopleConnect =
        $"each login may connect to the database: grant connect on database {TestCluster.Database} to {Catalog.PersonLogins}";

    private static readonly string ReaderNoInherit =
        $"no login but the setup's inherits from a role it is given: alter role \"{TestCluster.Reader}\" noinherit";

    [Theory]
    [InlineData(ReaderMade.Never)]
    [InlineData(ReaderMade.WithTheRelease)]
    [InlineData(ReaderMade.AfterTheRelease)]
    public async Task AnInstanceAtTheFirstTablesTakesTheSupportReaderInOneDeploy(ReaderMade made)
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var first = MigrationFile.Shipped().Take(1).ToArray();
        var two = MigrationFile.Shipped().Take(2).ToArray();
        Assert.Equal("0002_support_entry", $"{two[^1].Version:0000}_{two[^1].Name}");
        await Migrate(first);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop function guard.support_enter(uuid, text), guard.support_team_id(), guard.support_forget() cascade;
            revoke usage on schema {Roles.GuardSchema} from {Roles.System};
            drop policy guard_insert on team.audit_outbox;
            revoke insert on team.audit_outbox from {Roles.GuardOwner};
            revoke select on all tables in schema {Roles.TeamSchema} from {Roles.Support};
            revoke usage on schema {Roles.TeamSchema}, {Roles.GuardSchema} from {Roles.Support};
            drop role {Roles.Support};
            revoke connect on database {TestCluster.Database} from {Catalog.PersonLogins};
            alter role "{Logins.Server}" connection limit 8;
            alter role "{Logins.SignIn}" connection limit 8;
            update {Migrator.PolicyTable} set hash = 'the policy script of b76189a59411';
            update setup.script set hash = 'the roles script of b76189a59411';
            """,
            Cancel
        );
        Assert.Equal(
            "version 1, support role 0, support functions 0, support policies 0, guard_owner on the outbox 0, "
                + "people connect f, limits jobrunner 1, master 2, migrator 1, server 8, setup 1, signin 8, worker 2",
            await look.ScalarAsync<string>(
                $"""
                select format('version %s, support role %s, support functions %s, support policies %s, guard_owner on the outbox %s, '
                        || 'people connect %s, limits %s',
                    (select max(version) from {Migrator.VersionTable}),
                    (select count(*) from pg_roles where rolname = '{Roles.Support}'),
                    (select count(*) from pg_proc where proname like 'support%'),
                    (select count(*) from pg_policy where polname in ('support_p', 'guard_insert')),
                    (select count(*) from pg_class c cross join lateral aclexplode(c.relacl) a
                        where c.oid = 'team.audit_outbox'::regclass and a.grantee = '{Roles.GuardOwner}'::regrole),
                    has_database_privilege('{Catalog.PersonLogins}', current_database(), 'connect'),
                    (select string_agg(split_part(rolname, '@', 1) || ' ' || rolconnlimit, ', ' order by rolname)
                        from pg_roles where rolname like '%@example.iam'))
                """,
                Cancel
            )
        );
        if (made == ReaderMade.WithTheRelease)
        {
            await cluster.AddReaderAsync(Cancel);
        }

        var guard = await RunGuard();

        Assert.True(guard.Passed);
        string[] roles = made == ReaderMade.WithTheRelease
            ? [$"each role exists: create role {Roles.Support} nologin noinherit", ReaderDressed[0], PeopleConnect, ReaderDressed[1], ReaderNoInherit]
            : [$"each role exists: create role {Roles.Support} nologin noinherit", PeopleConnect];
        Assert.Equal(
            [.. roles, $"The roles script has changed since the last run: {roles.Length} change(s) made.", PoliciesChanged],
            guard.Lines
        );

        var lines = await Migrate(two);

        string[] tables = ["audit_outbox", "membership", "person", "team"];
        string[] firstPass =
        [
            SupportUsesTeam,
            SupportUsesGuard,
            SystemUsesGuard,
            .. Function.All.Where(function => function.Name.StartsWith("support_", StringComparison.Ordinal))
                .Select(function => $"the function {function.Schema}.{function.Name} is as written: {function.Create}"),
            .. SupportMayRun,
            SystemMayRunSupport,
            .. tables.Select(table =>
                $"every team table has the policy support_p, as written: create policy support_p on team.{table} for select to support_role "
                + "using (team_id = (select guard.support_team_id()))"
            ),
            "team.audit_outbox has the policy guard_insert, as written: create policy guard_insert on team.audit_outbox "
                + "for insert to guard_owner with check (true)",
            "guard_owner may insert every column but at on team.audit_outbox: grant insert (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail) on team.audit_outbox to guard_owner",
            .. tables.Select(table => $"support_role may select on every table of team with no column withheld: grant select on team.{table} to support_role"),
        ];
        Assert.Equal(
            [
                .. firstPass,
                "Applying 0002_support_entry.",
                "guard_owner may select on operator.support_entry: grant select on operator.support_entry to guard_owner",
                "guard_owner may insert on operator.support_entry: grant insert on operator.support_entry to guard_owner",
                GuardDeletesEntries,
                $"The policy script made {firstPass.Length + 3} change(s).",
                "The catalog test passed.",
                "The database is at version 2.",
            ],
            lines
        );

        if (made == ReaderMade.AfterTheRelease)
        {
            await cluster.AddReaderAsync(Cancel);
            var byHand = await RunGuard();
            Assert.False(byHand.Passed);
            Assert.Equal(
                [
                    .. ReaderDressed,
                    ReaderNoInherit,
                    "The roles were not as the last run left them, and the script has not changed: "
                        + "3 change(s) made by hand are put back. This run stops; start it again.",
                    PoliciesUnchanged,
                ],
                byHand.Lines
            );
        }

        await NothingToChange(two);
        Assert.Equal(
            made == ReaderMade.Never ? "" : $"{Roles.Support} set, connect, limit {ConnectionBudget.SupportReader}, noinherit, no right of its own",
            await look.ScalarAsync<string>(
                $"""
                select coalesce((
                    select format('%s set, connect, limit %s, %s, %s', r.rolname, m.rolconnlimit,
                        case when m.rolinherit then 'inherit' else 'noinherit' end,
                        case when exists (
                            select from pg_database d cross join lateral aclexplode(d.datacl) a
                            where d.datname = current_database() and a.grantee = m.oid
                        ) then 'a right of its own' else 'no right of its own' end)
                    from pg_auth_members am
                    join pg_roles r on r.oid = am.roleid
                    join pg_roles m on m.oid = am.member
                    where m.rolname = '{TestCluster.Reader}' and am.set_option and not am.inherit_option
                        and has_database_privilege(m.oid, current_database(), 'connect')
                ), '')
                """,
                Cancel
            )
        );
    }

    private static string BeforeRawUploads(string rights) =>
        string.Join("\n", rights.Replace("team.person: {guard_owner=rd/migrator,", "team.person: {guard_owner=r/migrator,", StringComparison.Ordinal)
            .Replace("team.person (name): {guard_owner=w/migrator,team_role=w/migrator}", "team.person (name): {team_role=w/migrator}", StringComparison.Ordinal)
            .Split('\n').Where(line => !line.StartsWith("team.team (raw_upload_lock): ", StringComparison.Ordinal)
            && !line.StartsWith("team.team (data_version): ", StringComparison.Ordinal)
            && !line.StartsWith("team.person (row_version): ", StringComparison.Ordinal)
            && !line.StartsWith("team.team (team_id): ", StringComparison.Ordinal)));

    private static string BeforeTheSupportPerson(string rights) =>
        string.Join("\n", rights.Split('\n').Where(line => !line.StartsWith("team.person (support_person_id): ", StringComparison.Ordinal)));

    private static string BeforeTheMasterReadsTheSupportList(string rights)
    {
        const string Table = "operator.support_person: ";
        var line = Assert.Single(rights.Split('\n'), each => each.StartsWith(Table, StringComparison.Ordinal));
        string[] items = line[(Table.Length + 1)..^1].Split(',');
        var read = Assert.Single(items, item => item.StartsWith($"{Roles.Master}=", StringComparison.Ordinal));
        Assert.StartsWith($"{Roles.Master}=r/", read, StringComparison.Ordinal);
        return rights.Replace(line, Table + "{" + string.Join(",", items.Where(item => item != read)) + "}", StringComparison.Ordinal);
    }

    private static readonly Dictionary<string, string[]> AddedByLaterFiles = new()
    {
        ["team.person"] = ["support_person_id", "row_version"],
        ["team.team"] = ["raw_upload_lock", "data_version"],
        ["team.raw_file"] = ["device_id", "deleted_at", "import_state", "import_reason", "import_at", "retain_until", "cancel_tried_at"],
        ["team.device_upload"] = ["retain_until", "cancel_tried_at"],
        ["account.user_account"] = ["is_test"],
        ["account.credential"] = ["label"],
        ["account.webauthn_ceremony"] = ["user_id"],
        ["account.auth_code"] = ["view_hash", "device_name", "read_only"],
        ["account.sign_in"] = ["view_hash", "view_binding_hash", "read_only"],
        ["operator.team"] = ["deleted_at", "purge_after", "deleted_by", "is_test"],
    };

    private async Task<string> RightsOn(NpgsqlDataSource look, string[] tables) =>
        await look.ScalarAsync<string>(
            """
            select string_agg(line, E'\n' order by line) from (
                select format('%s: %s', c.oid::regclass, (select array_agg(x::text order by x::text) from unnest(c.relacl) x)) as line
                from pg_class c
                where c.oid::regclass::text = any (@tables)
                union all
                select format('%s (%s): %s', c.oid::regclass, a.attname, (select array_agg(x::text order by x::text) from unnest(a.attacl) x))
                from pg_class c join pg_attribute a on a.attrelid = c.oid
                where c.oid::regclass::text = any (@tables) and a.attacl is not null
            ) rights
            """,
            Cancel,
            ("tables", tables)
        );

    [Fact]
    public async Task AnInstanceAtTheSupportReaderTakesTheEnrolmentTablesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var two = MigrationFile.Shipped().Take(2).ToArray();
        await Migrate(two);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync($"update {Migrator.PolicyTable} set hash = 'the policy script of 5214b593719c'", Cancel);
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        Assert.Equal(
            [
                "account.sign_in",
                "account.sign_in_use",
                "account.user_account",
                "operator.policy_script",
                "operator.schema_version",
                "operator.support_entry",
                "operator.team",
                "team.audit_outbox",
                "team.membership",
                "team.person",
                "team.team",
            ],
            found
        );
        var before = await RightsOn(look, found);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var three = MigrationFile.Shipped().Take(3).ToArray();
        var lines = await Migrate(three);

        Assert.Equal(
            [
                "Applying 0003_enrolment_and_sign_in.",
                .. ThirdFileGiven,
                $"The policy script made {ThirdFileGiven.Length} change(s).",
                "The catalog test passed.",
                "The database is at version 3.",
            ],
            lines
        );
        Assert.Equal(before, await RightsOn(look, found));
        await NothingToChange(three);
    }

    private static readonly string[] ThirdFileGiven =
    [
        "row-level security is on on every team table: alter table team.invitation enable row level security",
        "row-level security is forced, the tables' owner included on every team table: alter table team.invitation force row level security",
        "every team table has the policy team_p, as written: create policy team_p on team.invitation for all to team_role "
            + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
        "every team table has the policy migrator_p, as written: create policy migrator_p on team.invitation for all to migrator "
            + "using (true) with check (true)",
        "team.invitation has the policy signin_p, as written: create policy signin_p on team.invitation for all to signin_role "
            + "using (true) with check (true)",
        "every team table has the policy support_p, as written: create policy support_p on team.invitation for select to support_role "
            + "using (team_id = (select guard.support_team_id()))",
        "team_role may select every column but token_hash on team.invitation: "
            + "grant select (team_id, id, email, role, person_id, created_at, expires_at, accepted_at) on team.invitation to team_role",
        "signin_role may select on account.credential: grant select on account.credential to signin_role",
        "signin_role may insert on account.credential: grant insert on account.credential to signin_role",
        "signin_role may update the column sign_count on account.credential: grant update (sign_count) on account.credential to signin_role",
        "signin_role may update the column last_used_at on account.credential: grant update (last_used_at) on account.credential to signin_role",
        "signin_role may delete on account.credential: grant delete on account.credential to signin_role",
        "signin_role may select on account.webauthn_ceremony: grant select on account.webauthn_ceremony to signin_role",
        "signin_role may insert on account.webauthn_ceremony: grant insert on account.webauthn_ceremony to signin_role",
        "signin_role may update the column used_at on account.webauthn_ceremony: grant update (used_at) on account.webauthn_ceremony to signin_role",
        "signin_role may select on account.page_pass: grant select on account.page_pass to signin_role",
        "signin_role may insert on account.page_pass: grant insert on account.page_pass to signin_role",
        "signin_role may delete on account.page_pass: grant delete on account.page_pass to signin_role",
        "signin_role may select on account.auth_code: grant select on account.auth_code to signin_role",
        "signin_role may insert on account.auth_code: grant insert on account.auth_code to signin_role",
        "signin_role may update the column used_at on account.auth_code: grant update (used_at) on account.auth_code to signin_role",
        "signin_role may insert on account.user_security_event: grant insert on account.user_security_event to signin_role",
        "signin_role may select on account.user_security_event: grant select on account.user_security_event to signin_role",
        "signin_role may select on team.invitation: grant select on team.invitation to signin_role",
        "signin_role may insert on team.invitation: grant insert on team.invitation to signin_role",
        "signin_role may update the column accepted_at on team.invitation: grant update (accepted_at) on team.invitation to signin_role",
        "signin_role may update the column email on team.invitation: grant update (email) on team.invitation to signin_role",
        "support_role may select every column but token_hash on team.invitation: "
            + "grant select (team_id, id, email, role, person_id, created_at, expires_at, accepted_at) on team.invitation to support_role",
        "system_role may select the column id on account.webauthn_ceremony: grant select (id) on account.webauthn_ceremony to system_role",
        "system_role may select the column expires_at on account.webauthn_ceremony: grant select (expires_at) on account.webauthn_ceremony to system_role",
        "system_role may select the column used_at on account.webauthn_ceremony: grant select (used_at) on account.webauthn_ceremony to system_role",
        "system_role may delete on account.webauthn_ceremony: grant delete on account.webauthn_ceremony to system_role",
        "system_role may select the column id on account.page_pass: grant select (id) on account.page_pass to system_role",
        "system_role may select the column expires_at on account.page_pass: grant select (expires_at) on account.page_pass to system_role",
        "system_role may delete on account.page_pass: grant delete on account.page_pass to system_role",
        "system_role may select the column id on account.auth_code: grant select (id) on account.auth_code to system_role",
        "system_role may select the column expires_at on account.auth_code: grant select (expires_at) on account.auth_code to system_role",
        "system_role may select the column used_at on account.auth_code: grant select (used_at) on account.auth_code to system_role",
        "system_role may delete on account.auth_code: grant delete on account.auth_code to system_role",
        "system_role may select the column team_id on team.invitation: grant select (team_id) on team.invitation to system_role",
        "system_role may select the column created_at on team.invitation: grant select (created_at) on team.invitation to system_role",
        "system_role may select the column expires_at on team.invitation: grant select (expires_at) on team.invitation to system_role",
        "system_role may select the column accepted_at on team.invitation: grant select (accepted_at) on team.invitation to system_role",
        "system_role may update the column email on team.invitation: grant update (email) on team.invitation to system_role",
        .. new[] { "team_id", "id", "email", "role", "person_id", "token_hash", "created_at", "expires_at", "accepted_at" }.Select(column =>
            $"no statistics are gathered on a column of a team table: alter table team.invitation alter column {column} set statistics 0"
        ),
        .. Trigger.All.Where(trigger => trigger.Table is "webauthn_ceremony" or "page_pass" or "auth_code").Select(trigger =>
            $"account.{trigger.Table} has the trigger {trigger.Name}, as written: {trigger.Create}"
        ),
    ];

    [Fact]
    public async Task AnInstanceAtTheEnrolmentTablesTakesRecoveryInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var three = MigrationFile.Shipped().Take(3).ToArray();
        await Migrate(three);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            revoke delete on account.credential, account.page_pass from {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of fa7961fcc8e6';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        Assert.DoesNotContain("account.recovery", found);
        string[] untouched = [.. found.Where(table => table is not "account.credential" and not "account.page_pass")];
        var before = await RightsOn(look, untouched);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var four = MigrationFile.Shipped().Take(4).ToArray();
        var lines = await Migrate(four);

        Assert.Equal(
            [
                "signin_role may delete on account.credential: grant delete on account.credential to signin_role",
                "signin_role may delete on account.page_pass: grant delete on account.page_pass to signin_role",
                "Applying 0004_recovery.",
                "signin_role may select on account.recovery: grant select on account.recovery to signin_role",
                "signin_role may insert on account.recovery: grant insert on account.recovery to signin_role",
                "signin_role may update the column used_at on account.recovery: grant update (used_at) on account.recovery to signin_role",
                "signin_role may update the column ended_at on account.recovery: grant update (ended_at) on account.recovery to signin_role",
                "system_role may select the column id on account.recovery: grant select (id) on account.recovery to system_role",
                "system_role may select the column created_at on account.recovery: grant select (created_at) on account.recovery to system_role",
                "system_role may select the column expires_at on account.recovery: grant select (expires_at) on account.recovery to system_role",
                "system_role may select the column used_at on account.recovery: grant select (used_at) on account.recovery to system_role",
                "system_role may select the column ended_at on account.recovery: grant select (ended_at) on account.recovery to system_role",
                "system_role may delete on account.recovery: grant delete on account.recovery to system_role",
                $"account.recovery has the trigger recovery_delete, as written: {Trigger.All.Single(trigger => trigger.Name == "recovery_delete").Create}",
                "The policy script made 13 change(s).",
                "The catalog test passed.",
                "The database is at version 4.",
            ],
            lines
        );
        Assert.Equal(before, await RightsOn(look, untouched));
        await NothingToChange(four);
    }

    [Fact]
    public async Task AnInstanceAtRecoveryTakesTheChangeOfAddressInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var four = MigrationFile.Shipped().Take(4).ToArray();
        await Migrate(four);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            revoke select on account.user_security_event from {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of d72f04866978';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        Assert.Contains("account.recovery", found);
        Assert.DoesNotContain("account.address_change", found);
        string[] untouched = [.. found.Where(table => table is not "account.user_security_event")];
        var before = await RightsOn(look, untouched);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var five = MigrationFile.Shipped().Take(5).ToArray();
        var lines = await Migrate(five);

        Assert.Equal(
            [
                "signin_role may select on account.user_security_event: grant select on account.user_security_event to signin_role",
                "Applying 0005_address_change.",
                "signin_role may select on account.address_change: grant select on account.address_change to signin_role",
                "signin_role may insert on account.address_change: grant insert on account.address_change to signin_role",
                "signin_role may update the column used_at on account.address_change: grant update (used_at) on account.address_change to signin_role",
                "signin_role may update the column ended_at on account.address_change: grant update (ended_at) on account.address_change to signin_role",
                "system_role may select the column id on account.address_change: grant select (id) on account.address_change to system_role",
                "system_role may select the column created_at on account.address_change: grant select (created_at) on account.address_change to system_role",
                "system_role may select the column expires_at on account.address_change: grant select (expires_at) on account.address_change to system_role",
                "system_role may select the column used_at on account.address_change: grant select (used_at) on account.address_change to system_role",
                "system_role may select the column ended_at on account.address_change: grant select (ended_at) on account.address_change to system_role",
                "system_role may delete on account.address_change: grant delete on account.address_change to system_role",
                $"account.address_change has the trigger address_change_delete, as written: {Trigger.All.Single(trigger => trigger.Name == "address_change_delete").Create}",
                "The policy script made 12 change(s).",
                "The catalog test passed.",
                "The database is at version 5.",
            ],
            lines
        );
        Assert.Equal(before, await RightsOn(look, untouched));
        await NothingToChange(five);
    }

    [Fact]
    public async Task AnInstanceAtTheChangeOfAddressTakesTheMembersTablesInOneDeploy()
    {
        var (alpha, _, _, _) = await AtTheChangeOfAddressAsync();
        await using var look = cluster.AsSuperuser();
        var audit = Function.All.Single(function => function.Name == "membership_audit");
        Assert.Equal(
            $"version 5; accounts 1, members 1 of 3 teams, pending 1; rights on the whole account {Roles.SignIn}=arwd/{Roles.Migrator}, on none of its columns",
            await look.ScalarAsync<string>(
                $"""
                select format('version %s; accounts %s, members %s of %s teams, pending %s; rights on the whole account %s, on %s of its columns',
                    (select max(version) from {Migrator.VersionTable}),
                    (select count(*) from account.user_account),
                    (select count(*) from team.membership),
                    (select count(*) from team.team),
                    (select count(*) from team.invitation where accepted_at is null and email is not null),
                    (select string_agg(a::text, ',') from pg_class c cross join lateral unnest(c.relacl) a
                        where c.oid = 'account.user_account'::regclass and a::text like '{Roles.SignIn}=%'),
                    (select coalesce(nullif(count(*), 0)::text, 'none') from pg_attribute a
                        where a.attrelid = 'account.user_account'::regclass and a.attacl is not null))
                """,
                Cancel
            )
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        string[] changed = ["account.user_account", "team.invitation", "account.credential", "operator.team"];
        string[] untouched = [.. found.Where(table => !changed.Contains(table))];
        var rightsBefore = await RightsOn(look, untouched);
        string[] records = [Migrator.VersionTable, Migrator.PolicyTable];
        string[] held = [.. found.Where(table => !records.Contains(table))];
        var rowsBefore = await RowsOf(look, held);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                .. GuardStatusRuleWritten,
                $"the function team.membership_audit is as written: {audit.Create}",
                .. MarkFunctionsWritten,
                LedgerFunctionWritten,
                "signin_role may not update the whole of account.user_account: revoke update on account.user_account from signin_role",
                "signin_role may update the column email on account.user_account: grant update (email) on account.user_account to signin_role",
                "signin_role may update the column email_verified_at on account.user_account: "
                    + "grant update (email_verified_at) on account.user_account to signin_role",
                StatusGiven,
                .. MarksHeld,
                "Applying 0006_members.",
                "Applying 0007_admin_unscoped.",
                "Applying 0008_support_person.",
                "Applying 0009_passkey_labels.",
                "Applying 0010_team_deletion.",
                .. OperatorAccountsTaken[..2],
                ApplyingSessionViews,
                ApplyingOperatorIap,
                ApplyingRawUploads,
                ApplyingDevices,
                ApplyingFileLifecycle,
                ApplyingTestTeam,
                ApplyingSecurityLedger,
                ApplyingImport,
                ApplyingRecordingRemoved,
                ApplyingRace,
                "Applying 0023_sheets.",
                "Applying 0024_recording_review.",
                "Applying 0025_entered.",
                ApplyingIncomingQuota,
                ApplyingCancelAttempts,
                ApplyingSessionPlans,
                ApplyingLinkedClient,
                .. RawPoliciesTaken,
                "team.invitation has the policy system_read, as written: create policy system_read on team.invitation for select to system_role "
                    + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours')",
                "team.invitation has the policy system_clear, as written: create policy system_clear on team.invitation for update to system_role "
                    + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours' and email is not null) "
                    + "with check (email is null)",
                .. EnteredGrants,
                .. LedgerGrants,
                .. RawPurgeReadTaken,
                "team_role may select every column but token_hash on team.invitation: "
                    + "grant select (invited_by, revoked_at, scoped, guardian_consent_at) on team.invitation to team_role",
                .. RawTeamGrantsTaken,
                .. RaceWrites[..11],
                "team_role may update every column but a row's team on every table of team the web server writes: "
                    + "grant update (support_person_id, row_version) on team.person to team_role",
                .. RaceWrites[11..],
                LabelGiven,
                .. MarkColumnsGiven,
                "signin_role may select on operator.support_person: grant select on operator.support_person to signin_role",
                "signin_role may insert on operator.support_person: grant insert on operator.support_person to signin_role",
                "signin_role may update the column removed_at on operator.support_person: "
                    + "grant update (removed_at) on operator.support_person to signin_role",
                .. DeviceSignInGrantsTaken,
                .. new[] { "guardian_consent_at", "guardian_consent_by" }.Select(column =>
                    $"signin_role may update the column {column} on team.membership: grant update ({column}) on team.membership to signin_role"
                ),
                "signin_role may update the column revoked_at on team.invitation: grant update (revoked_at) on team.invitation to signin_role",
                .. DeviceGuardGrantsTaken,
                .. RawPurgeSupportTaken,
                "support_role may select every column but token_hash on team.invitation: "
                    + "grant select (invited_by, revoked_at, scoped, guardian_consent_at) on team.invitation to support_role",
                RawSupportGrantTaken,
                "system_role may select the column revoked_at on team.invitation: grant select (revoked_at) on team.invitation to system_role",
                .. OperatorAccountsTaken[2..],
                .. new[] { "team_id", "id", "name", "manufacturer", "model", "model_year", "chassis_number", "retired_at", "deleted_at", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "car_id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car_profile alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "version_id", "standard", "source_name", "unit", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_preference alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "name", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile_version alter column {column} set statistics 0"),
                .. DeviceStatsTaken,
                .. new[] { "team_id", "id", "name", "kind", "time_zone", "venue", "starts_on", "ends_on", "deleted_at", "row_version", "source", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.event alter column {column} set statistics 0"),

                .. new[] { "invited_by", "revoked_at", "scoped", "guardian_consent_at" }.Select(column =>
                    $"no statistics are gathered on a column of a team table: alter table team.invitation alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "serial", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.logger alter column {column} set statistics 0"),
                .. MeasurementStats,
                .. new[] { "guardian_consent_at", "guardian_consent_by" }.Select(column =>
                    $"no statistics are gathered on a column of a team table: alter table team.membership alter column {column} set statistics 0"),
                .. NoteStats,
                "no statistics are gathered on a column of a team table: alter table team.person alter column support_person_id set statistics 0",
                .. new[] { "row_version" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.person alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "review_id", "fragment_id", "clock_revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_approval alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_id", "recording_id", "revision", "start_ms", "end_ms", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_fragment alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_key", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_period alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_id", "revision", "decision", "stint_id", "car_id", "logger_id", "reviewed_set", "explanation", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_review alter column {column} set statistics 0"),
                .. RawStatsTaken,
                .. LaterTriggersGiven,
                .. LedgerTriggers,
                "The policy script made 943 change(s).",
                "The catalog test passed.",
                CurrentVersionReached,
            ],
            lines
        );
        Assert.Equal(
            rightsBefore,
            string.Join(
                "\n",
                BeforeRawUploads(BeforeTheSupportPerson(await RightsOn(look, untouched)))
                    .Split('\n')
                    .Where(line => !line.StartsWith("team.membership (guardian_consent_", StringComparison.Ordinal))
            )
        );
        Assert.Equal(rowsBefore, await RowsOf(look, held));
        Assert.Equal(
            "accounts 1 of 1, invitations 3 of 3, memberships 1 of 1",
            await look.ScalarAsync<string>(
                """
                select format('accounts %s of %s, invitations %s of %s, memberships %s of %s',
                    (select count(*) filter (where birth_date is null and country is null) from account.user_account),
                    (select count(*) from account.user_account),
                    (select count(*) filter (where invited_by is null and revoked_at is null and not scoped and guardian_consent_at is null)
                        from team.invitation),
                    (select count(*) from team.invitation),
                    (select count(*) filter (where guardian_consent_at is null and guardian_consent_by is null) from team.membership),
                    (select count(*) from team.membership))
                """,
                Cancel
            )
        );

        Assert.Empty(await MembersTablesTests.RefusedToTheSignInServiceAsync(cluster, Cancel));
        await World.MakeTeamAsync(cluster, "delta", Cancel);
        await World.ChangeAddressAsync(cluster, alpha, "owner@alpha.example.com", Cancel);
        await World.RecoverAsync(cluster, "owner@alpha.example.com", RandomNumberGenerator.GetBytes(16), Cancel);
        await NothingToChange();
    }

    private async Task<(TeamOf Alpha, Guid Admin)> AtTheMembersTablesAsync()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var six = MigrationFile.Shipped().Where(file => file.Version <= 6).ToList();
        Assert.Equal("The database is at version 6.", (await Migrate(six))[^1]);

        // This release's statements use passkey names (0009), view digests (0013) and test flags
        // (0018), its registry trigger reads a team's mark (0010), and its guard a sign-in's read-only
        // flag (linked_client). Provide those columns while seeding the rows, then remove them so the
        // deployment starts with the schema from 0006.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("alter table account.credential add column label text", Cancel);
            await hand.RunAsync("alter table operator.team add column deleted_at timestamptz, add column purge_after timestamptz, add column deleted_by uuid", Cancel);
            await hand.RunAsync(MigrationFile.Shipped().Single(file => file.Name == "session_views").Text, Cancel);
            await hand.RunAsync(MigrationFile.Shipped().Single(file => file.Name == "test_team").Text, Cancel);
            await hand.RunAsync(MigrationFile.Shipped().Single(file => file.Name == "linked_client").Text, Cancel);
        }

        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (admin, _) = await World.AddMemberAsync(cluster, alpha, "Made-up Admin", "driver", Cancel);
        var (scoped, _) = await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            alter table account.credential drop column label;
            alter table operator.team drop column deleted_at, drop column purge_after, drop column deleted_by, drop column is_test;
            alter table account.user_account drop column is_test;
            {SessionViewsTakenAway}
            grant update (birth_date, country) on account.user_account to signin_role;
            update team.membership set role = 'admin' where id = @admin;
            update team.membership set scoped = true where id = @scoped;
            insert into team.person (team_id, id, name) values (@team, uuidv7(), 'Made-up Invited Admin'), (@team, uuidv7(), 'Made-up Invited Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at, scoped)
            select @team, uuidv7(), lower(replace(p.name, ' ', '.')) || '@alpha.example', case when p.name like '%Admin' then 'admin' else 'driver' end,
                p.id, @by, sha256(p.id::text::bytea), now() + interval '7 days', p.name like '%Driver'
            from team.person p where p.team_id = @team and p.name like 'Made-up Invited %';
            """,
            Cancel,
            ("admin", admin),
            ("scoped", scoped),
            ("team", alpha.Team),
            ("by", alpha.Person)
        );
        return (alpha, admin);
    }

    /// <summary>
    /// Every row of the team's, the accounts' and the operator's tables, as JSON, but for the
    /// migration's own records, the columns added to earlier tables, and the
    /// tables given (which a later file makes, so that the rows before a deploy can be held to the
    /// rows after it).
    /// </summary>
    private async Task<string> EveryRowAsync(NpgsqlDataSource source, params string[] made)
    {
        await using var look = await source.OpenConnectionAsync(Cancel);
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rows = new List<string>();
        foreach (var table in tables.Except([Migrator.VersionTable, Migrator.PolicyTable, .. made]))
        {
            rows.Add(
                await look.ScalarAsync<string>(
                    $"select format('{table}: %s', coalesce(string_agg(row::text, E'\n' order by row::text), '')) from (select to_jsonb(t) - @added as row from {table} t) rows",
                    Cancel,
                    ("added", AddedByLaterFiles.GetValueOrDefault(table, []))
                )
            );
        }

        return string.Join("\n", rows);
    }

    [Fact]
    public async Task AnInstanceAtTheMembersTablesTakesTheAdminsCheckInOneDeploy()
    {
        var (alpha, admin) = await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "admins 2, scoped 2",
            await look.ScalarAsync<string>(
                """
                select format('admins %s, scoped %s',
                    (select count(*) from team.membership where role = 'admin') + (select count(*) from team.invitation where role = 'admin'),
                    (select count(*) from team.membership where scoped) + (select count(*) from team.invitation where scoped))
                """,
                Cancel
            )
        );
        string[] tables = [.. (await World.TeamTablesAsync(look, Cancel)).Select(table => $"team.{table}")];
        var rights = await RightsOn(look, tables);
        var rows = await EveryRowAsync(look);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal([.. BirthDateAndCountryTakenBack, .. TheSupportListTaken], lines);
        Assert.Equal(rows, OperatorAccountsAside(await EveryRowAsync(look, ["operator.support_person", "operator.raw_scan", .. UploadTables.Concat(RaceTables).Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Select(table => $"team.{table}")])));
        Assert.Equal(
            "0 on the list, 0 people of one",
            await look.ScalarAsync<string>(
                "select format('%s on the list, %s people of one', (select count(*) from operator.support_person), (select count(*) from team.person where support_person_id is not null))",
                Cancel
            )
        );
        Assert.Equal(rights, BeforeRawUploads(BeforeTheSupportPerson(await RightsOn(look, tables))));
        foreach (
            var (statement, constraint) in new[]
            {
                ("update team.membership set scoped = true where id = @admin", "membership_admin_unscoped"),
                ("update team.invitation set scoped = true where role = 'admin'", "invitation_admin_unscoped"),
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel, ("admin", admin)));
            Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (refused.SqlState, refused.ConstraintName));
        }

        await NothingToChange();
    }

    private static readonly string[] TheSupportListTaken =
    [
        "Applying 0007_admin_unscoped.",
        "Applying 0008_support_person.",
        "Applying 0009_passkey_labels.",
        "Applying 0010_team_deletion.",
        .. OperatorAccountsTaken[..2],
        ApplyingSessionViews,
        ApplyingOperatorIap,
        ApplyingRawUploads,
        ApplyingDevices,
        ApplyingFileLifecycle,
        ApplyingTestTeam,
        ApplyingSecurityLedger,
        ApplyingImport,
        ApplyingRecordingRemoved,
        ApplyingRace,
        "Applying 0023_sheets.",
        "Applying 0024_recording_review.",
        "Applying 0025_entered.",
        ApplyingIncomingQuota,
        ApplyingCancelAttempts,
        ApplyingSessionPlans,
        ApplyingLinkedClient,
        .. RawPoliciesTaken,
        .. EnteredGrants,
        .. LedgerGrants,
        .. RawPurgeReadTaken,
        .. RawTeamGrantsTaken,
        .. RaceWrites[..11],
        "team_role may update every column but a row's team on every table of team the web server writes: "
            + "grant update (support_person_id, row_version) on team.person to team_role",
        .. RaceWrites[11..],
        LabelGiven,
        .. MarkColumnsGiven,
        "signin_role may select on operator.support_person: grant select on operator.support_person to signin_role",
        "signin_role may insert on operator.support_person: grant insert on operator.support_person to signin_role",
        "signin_role may update the column removed_at on operator.support_person: grant update (removed_at) on operator.support_person to signin_role",
        .. DeviceSignInGrantsTaken,
        .. DeviceGuardGrantsTaken,
        .. RawPurgeSupportTaken,
        RawSupportGrantTaken,
        .. OperatorAccountsTaken[2..],
        .. new[] { "team_id", "id", "name", "manufacturer", "model", "model_year", "chassis_number", "retired_at", "deleted_at", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "car_id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car_profile alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "version_id", "standard", "source_name", "unit", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_preference alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "name", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile_version alter column {column} set statistics 0"),
        .. DeviceStatsTaken,
        .. new[] { "team_id", "id", "name", "kind", "time_zone", "venue", "starts_on", "ends_on", "deleted_at", "row_version", "source", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.event alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "serial", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.logger alter column {column} set statistics 0"),
        .. MeasurementStats,
        .. NoteStats,
        "no statistics are gathered on a column of a team table: alter table team.person alter column support_person_id set statistics 0",
        .. new[] { "row_version" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.person alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "review_id", "fragment_id", "clock_revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_approval alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "period_id", "recording_id", "revision", "start_ms", "end_ms", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_fragment alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "period_key", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_period alter column {column} set statistics 0"),
        .. new[] { "team_id", "id", "period_id", "revision", "decision", "stint_id", "car_id", "logger_id", "reviewed_set", "explanation", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_review alter column {column} set statistics 0"),
        .. RawStatsTaken,
        .. LaterTriggersGiven,
        .. LedgerTriggers,
        "The policy script made 917 change(s).",
        "The catalog test passed.",
        CurrentVersionReached,
    ];

    [Fact]
    public async Task AnInstanceWithTheSupportListTakesTheJobRunnerInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop owned by {Roles.System};
            drop role {Roles.System};
            revoke connect on database {TestCluster.Database} from "{Logins.Jobs}";
            alter role "{Logins.Jobs}" connection limit -1 inherit;
            alter role "{Logins.Jobs}" reset all;
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            update setup.script set hash = 'the roles script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);

        var guard = await RunGuard();

        Assert.True(guard.Passed);
        string[] roles =
        [
            $"each role exists: create role {Roles.System} nologin noinherit",
            $"each login can become its role, and inherits nothing from it: grant {Roles.System} to \"{Logins.Jobs}\" "
                + "with set true, inherit false, admin false",
            $"each login may connect to the database: grant connect on database {TestCluster.Database} to \"{Logins.Jobs}\"",
            $"each login has its connection limit: alter role \"{Logins.Jobs}\" connection limit {ConnectionBudget.Job}",
            $"no login but the setup's inherits from a role it is given: alter role \"{Logins.Jobs}\" noinherit",
            .. Roles.Settings(Logins).Select(setting => $"each login has exactly its listed settings: alter role \"{Logins.Jobs}\" set {setting.Name} = '{setting.Value}'"),
        ];
        Assert.Equal([.. roles, $"The roles script has changed since the last run: {roles.Length} change(s) made.", PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            "each role that works in a schema of migrator's may use it: grant usage on schema team to system_role",
            "each role that works in a schema of migrator's may use it: grant usage on schema account to system_role",
            "each role that works in a schema of migrator's may use it: grant usage on schema operator to system_role",
            SystemUsesGuard,
            SystemMayRun,
            SystemMayRunSupport,
            .. DevicePolicyExpectations.EntryGrants.Where(line => line.EndsWith("to system_role", StringComparison.Ordinal)),
            "team.invitation has the policy system_read, as written: create policy system_read on team.invitation for select to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours')",
            "team.invitation has the policy system_clear, as written: create policy system_clear on team.invitation for update to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours' and email is not null) "
            + "with check (email is null)",
            "team.audit_outbox has the policy system_read, as written: create policy system_read on team.audit_outbox for select to system_role "
            + "using (now() - at > interval '180 days')",
            "team.audit_outbox has the policy system_delete, as written: create policy system_delete on team.audit_outbox for delete to system_role "
            + "using (now() - at > interval '180 days')",
            .. new (string Table, string[] Columns)[]
            {
                ("webauthn_ceremony", ["id", "expires_at", "used_at"]),
                ("page_pass", ["id", "expires_at"]),
                ("auth_code", ["id", "expires_at", "used_at"]),
                ("recovery", ["id", "created_at", "expires_at", "used_at", "ended_at"]),
                ("address_change", ["id", "created_at", "expires_at", "used_at", "ended_at"]),
                ("sign_in_use", ["sign_in_id"]),
            }.SelectMany(read =>
                read.Columns.Select(column =>
                        $"system_role may select the column {column} on account.{read.Table}: grant select ({column}) on account.{read.Table} to system_role"
                    )
                    .Append($"system_role may delete on account.{read.Table}: grant delete on account.{read.Table} to system_role")
            ),
            "system_role may select the column id on account.sign_in: grant select (id) on account.sign_in to system_role",
            .. SystemDeletesSignIns,
            .. new[] { "team_id", "created_at", "expires_at", "accepted_at", "revoked_at" }.Select(column =>
                $"system_role may select the column {column} on team.invitation: grant select ({column}) on team.invitation to system_role"
            ),
            "system_role may update the column email on team.invitation: grant update (email) on team.invitation to system_role",
            "system_role may select the column id on operator.team: grant select (id) on operator.team to system_role",
            "system_role may select the column team_id on team.audit_outbox: grant select (team_id) on team.audit_outbox to system_role",
            "system_role may select the column id on team.audit_outbox: grant select (id) on team.audit_outbox to system_role",
            "system_role may select the column at on team.audit_outbox: grant select (at) on team.audit_outbox to system_role",
            "system_role may delete on team.audit_outbox: grant delete on team.audit_outbox to system_role",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", CurrentVersionUnchanged],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    [Theory]
    [InlineData("webauthn_ceremony page_pass auth_code")]
    [InlineData("recovery address_change sign_in_use")]
    public async Task AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy(string taken)
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            """
            insert into account.webauthn_ceremony (kind, state, expires_at) values ('authentication', 'a made-up state', now() + interval '5 minutes');
            insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @pass, now() + interval '5 minutes');
            insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@user, @team, 'web', @code, @code, now() + interval '5 minutes');
            insert into account.recovery (user_id, token_hash, expires_at) values (@user, @recovery, now() + interval '30 minutes');
            insert into account.address_change (user_id, new_email, token_hash, expires_at) values (@user, 'new@alpha.example', @change, now() + interval '30 minutes');
            """,
            Cancel,
            ("user", alpha.User),
            ("team", alpha.Team),
            ("pass", World.MadeUp()),
            ("code", World.MadeUp()),
            ("recovery", World.MadeUp()),
            ("change", World.MadeUp())
        );
        var bounded = taken.Split(' ');
        foreach (var table in bounded)
        {
            await look.RunAsync($"drop trigger {table}_delete on account.{table}; drop function account.{table}_delete();", Cancel);
        }

        await look.RunAsync($"update {Migrator.PolicyTable} set hash = 'the policy script of the release before'", Cancel);
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, "nobody");
        var rows = await EveryRowAsync(look);
        foreach (var table in bounded)
        {
            Assert.Contains($"account.{table}: {{", rows, StringComparison.Ordinal);
        }

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            .. bounded.Select(table =>
                $"the function account.{table}_delete is as written: {Function.All.Single(function => function.Name == $"{table}_delete").Create}"
            ),
            .. bounded.Select(table =>
                $"account.{table} has the trigger {table}_delete, as written: {Trigger.All.Single(trigger => trigger.Name == $"{table}_delete").Create}"
            ),
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", $"The database is at version {MigrationFile.Shipped().Count}, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, "nobody"));
        await NothingToChange();
    }

    [Fact]
    public async Task APolicyHeldBackPastItsFileIsAFinding()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            "drop policy system_read on team.invitation; drop policy system_clear on team.invitation; alter table team.invitation drop column revoked_at cascade",
            Cancel
        );

        var failed = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.Equal(
            "The policy script holds back 2 policy(ies) for a column that is not there, though the database is at the file that adds it: "
                + "system_read on team.invitation lacks revoked_at, which file 0006 adds; "
                + "system_clear on team.invitation lacks revoked_at, which file 0006 adds. Nothing is changed.",
            failed.Message
        );
    }

    [Fact]
    public async Task AnInstanceWithTheSweepTakesTheClearingInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop policy system_read on team.invitation;
            drop policy system_clear on team.invitation;
            revoke select (team_id, created_at, expires_at, accepted_at, revoked_at), update (email) on team.invitation from {Roles.System};
            revoke select (id) on operator.team from {Roles.System};
            revoke usage on schema {Roles.TeamSchema}, {Roles.OperatorSchema} from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of 9ca46aff97f4';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            "each role that works in a schema of migrator's may use it: grant usage on schema team to system_role",
            "each role that works in a schema of migrator's may use it: grant usage on schema operator to system_role",
            "team.invitation has the policy system_read, as written: create policy system_read on team.invitation for select to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours')",
            "team.invitation has the policy system_clear, as written: create policy system_clear on team.invitation for update to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours' and email is not null) "
            + "with check (email is null)",
            .. new[] { "team_id", "created_at", "expires_at", "accepted_at", "revoked_at" }.Select(column =>
                $"system_role may select the column {column} on team.invitation: grant select ({column}) on team.invitation to system_role"
            ),
            "system_role may update the column email on team.invitation: grant update (email) on team.invitation to system_role",
            "system_role may select the column id on operator.team: grant select (id) on operator.team to system_role",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", CurrentVersionUnchanged],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    [Fact]
    public async Task AnInstanceWithTheOperatorsActionsTakesTheDeletionOfOldRecordsInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        await using var look = cluster.AsSuperuser();
        await using (var hand = await look.OpenConnectionAsync(Cancel))
        {
            var who = await OperatorAgeTests.OperatorAsync(hand);
            await OperatorAgeTests.PlantAsync(hand, who, "session", "181 days");
            await OperatorAgeTests.PlantAsync(hand, who, "approved", "2 days");
        }

        await look.RunAsync(
            $"""
            drop function guard.operator_forget();
            revoke usage on schema {Roles.GuardSchema} from {Roles.System};
            revoke delete on {string.Join(", ", OperatorAgeTests.Tables.Select(table => $"operator.{table}"))} from {Roles.GuardOwner};
            revoke select ({string.Join(", ", Policies.ForgetsBy)}) on operator.operator_action from {Roles.GuardOwner};
            revoke select (action_id) on operator.operator_action_address from {Roles.GuardOwner};
            revoke select (expires_at) on operator.operator_ceremony, operator.operator_session, operator.operator_enrolment from {Roles.GuardOwner};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.GuardOwner);
        const string GuardOnRecords =
            $"""
            select count(*) from (
                select from pg_class c cross join lateral aclexplode(c.relacl) a
                where c.relnamespace = 'operator'::regnamespace and a.grantee = '{Roles.GuardOwner}'::regrole and c.relname like 'operator_%'
                union all
                select from pg_class c join pg_attribute t on t.attrelid = c.oid cross join lateral aclexplode(t.attacl) a
                where c.relnamespace = 'operator'::regnamespace and a.grantee = '{Roles.GuardOwner}'::regrole and c.relname like 'operator_%') r
            """;
        Assert.Equal(0L, await look.ScalarAsync<long>(GuardOnRecords, Cancel));
        var rows = await EveryRowAsync(look);
        Assert.Contains("operator.operator_action_address: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            SystemUsesGuard,
            $"the function guard.operator_forget is as written: {Function.All.Single(function => function.Name == "operator_forget").Create}",
            SystemMayRun,
            .. OperatorAccountsTaken.Where(line => line.StartsWith("guard_owner may", StringComparison.Ordinal)),
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", CurrentVersionUnchanged],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.GuardOwner));
        Assert.Equal(15L, await look.ScalarAsync<long>(GuardOnRecords, Cancel));
        await NothingToChange();
    }

    [Fact]
    public async Task AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop policy system_read on team.audit_outbox;
            drop policy system_delete on team.audit_outbox;
            revoke select (team_id, id, at), delete on team.audit_outbox from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);
        Assert.Contains("team.audit_outbox: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            "team.audit_outbox has the policy system_read, as written: create policy system_read on team.audit_outbox for select to system_role "
            + "using (now() - at > interval '180 days')",
            "team.audit_outbox has the policy system_delete, as written: create policy system_delete on team.audit_outbox for delete to system_role "
            + "using (now() - at > interval '180 days')",
            "system_role may select the column team_id on team.audit_outbox: grant select (team_id) on team.audit_outbox to system_role",
            "system_role may select the column id on team.audit_outbox: grant select (id) on team.audit_outbox to system_role",
            "system_role may select the column at on team.audit_outbox: grant select (at) on team.audit_outbox to system_role",
            "system_role may delete on team.audit_outbox: grant delete on team.audit_outbox to system_role",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", CurrentVersionUnchanged],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    [Fact]
    public async Task AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            insert into operator.support_entry (team_id, reason, login, entered_at, ends_at)
            values ('{alpha.Team}', 'Looking into a report from the team', 'reader@example.com', now(), now() + interval '1 hour');
            drop function guard.support_forget();
            revoke usage on schema {Roles.GuardSchema} from {Roles.System};
            revoke delete on operator.support_entry from {Roles.GuardOwner};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.GuardOwner);
        const string GuardOnEntries =
            $"""
            select string_agg(a.privilege_type, ', ' order by a.privilege_type)
            from pg_class c cross join lateral aclexplode(c.relacl) a
            where c.oid = 'operator.support_entry'::regclass and a.grantee = '{Roles.GuardOwner}'::regrole
            """;
        Assert.Equal("INSERT, SELECT", await look.ScalarAsync<string>(GuardOnEntries, Cancel));
        var rows = await EveryRowAsync(look);
        Assert.Contains("operator.support_entry: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            SystemUsesGuard,
            $"the function guard.support_forget is as written: {Function.All.Single(function => function.Name == "support_forget").Create}",
            SystemMayRunSupport,
            GuardDeletesEntries,
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", CurrentVersionUnchanged],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.GuardOwner));
        Assert.Equal("DELETE, INSERT, SELECT", await look.ScalarAsync<string>(GuardOnEntries, Cancel));
        await NothingToChange();
    }

    [Fact]
    public async Task AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, "nobody");
        await look.RunAsync(
            $"""
            revoke insert on team.audit_outbox from {Roles.Team}, {Roles.SignIn}, {Roles.GuardOwner};
            grant insert on team.audit_outbox to {Roles.Team}, {Roles.SignIn}, {Roles.GuardOwner};
            revoke select (id) on team.audit_outbox from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        Assert.NotEqual(rights, await RightsOfOthersOn(look, found, "nobody"));
        var rows = await EveryRowAsync(look);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] writers = [Roles.Team, Roles.SignIn, Roles.GuardOwner];
        string[] given =
        [
            .. writers.Select(role =>
                $"{role} may not insert the whole of team.audit_outbox: revoke insert on team.audit_outbox from {role}"
            ),
            .. writers.Select(role =>
                $"{role} may insert every column but at on team.audit_outbox: grant insert (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail) on team.audit_outbox to {role}"
            ),
            "system_role may select the column id on team.audit_outbox: grant select (id) on team.audit_outbox to system_role",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", CurrentVersionUnchanged],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, "nobody"));
        await NothingToChange();
    }

    [Fact]
    public async Task AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop trigger sign_in_delete on account.sign_in;
            drop function account.sign_in_delete();
            revoke select (revoked_at, expires_at), delete on account.sign_in from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);
        Assert.Contains("account.sign_in: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        var trigger = Trigger.All.Single(trigger => trigger.Name == "sign_in_delete");
        string[] given =
        [
            $"the function account.sign_in_delete is as written: {Function.All.Single(function => function.Name == "sign_in_delete").Create}",
            .. SystemDeletesSignIns,
            $"account.sign_in has the trigger sign_in_delete, as written: {trigger.Create}",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", CurrentVersionUnchanged],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    private async Task<string> RightsOfOthersOn(NpgsqlDataSource look, string[] tables, string role) =>
        await look.ScalarAsync<string>(
            """
            select string_agg(line, E'\n' order by line) from (
                select format('%s: %s %s by %s', c.oid::regclass, a.grantee::regrole, a.privilege_type, a.grantor::regrole) as line
                from pg_class c cross join lateral aclexplode(c.relacl) a
                where c.oid::regclass::text = any (@tables)
                    and (to_regrole(@role) is null or a.grantee <> to_regrole(@role))
                union all
                select format('%s (%s): %s %s by %s', c.oid::regclass, t.attname, a.grantee::regrole, a.privilege_type, a.grantor::regrole)
                from pg_class c join pg_attribute t on t.attrelid = c.oid cross join lateral aclexplode(t.attacl) a
                where c.oid::regclass::text = any (@tables)
                    and (to_regrole(@role) is null or a.grantee <> to_regrole(@role))
            ) rights
            """,
            Cancel,
            ("tables", tables),
            ("role", role)
        );

    [Fact]
    public async Task AnInstanceAtTheSupportListTakesThePasskeyNamesInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (recovery, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(recovery);
        var recovering = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony;
        SignInOpening signingIn;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            signingIn = await new SignInDatabase(database).OpenSignInAsync(
                DateTimeOffset.UtcNow.AddMinutes(5),
                _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                Cancel
            );
        }

        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            alter table account.credential drop column label;
            alter table account.webauthn_ceremony drop column user_id;
            {TeamMarksTakenAway}
            {OperatorAccountsTakenAway}
            {LedgerTakenAway}
            {SessionViewsTakenAway}
            {RawUploadsTakenAway}
            revoke select on operator.support_person from {Roles.Master};
            delete from {Migrator.VersionTable} where version >= 9;
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        string[] held = [.. found.Where(table => table != Migrator.VersionTable && table != Migrator.PolicyTable)];
        var rows = await RowsOf(look, held);
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                .. GuardStatusRuleWritten,
                .. MarkFunctionsWritten,
                LedgerFunctionWritten,
                StatusGiven,
                MasterReadsSupportList,
                .. MarksHeld,
                "Applying 0009_passkey_labels.",
                "Applying 0010_team_deletion.",
                .. OperatorAccountsTaken[..2],
                ApplyingSessionViews,
                ApplyingOperatorIap,
                ApplyingRawUploads,
                ApplyingDevices,
                ApplyingFileLifecycle,
                ApplyingTestTeam,
                ApplyingSecurityLedger,
                ApplyingImport,
                ApplyingRecordingRemoved,
                ApplyingRace,
                "Applying 0023_sheets.",
                "Applying 0024_recording_review.",
                "Applying 0025_entered.",
                ApplyingIncomingQuota,
                ApplyingCancelAttempts,
                ApplyingSessionPlans,
                ApplyingLinkedClient,
                .. RawPoliciesTaken,
                .. EnteredGrants,
                .. LedgerGrants,
                .. RawPurgeReadTaken,
                .. RawTeamGrantsTaken,
                .. RaceWrites[..11],
                "team_role may update every column but a row's team on every table of team the web server writes: grant update (row_version) on team.person to team_role",
                .. RaceWrites[11..],
                LabelGiven,
                .. MarkColumnsGiven,
                .. DeviceSignInGrantsTaken,
                .. DeviceGuardGrantsTaken,
                .. RawPurgeSupportTaken,
                RawSupportGrantTaken,
                .. OperatorAccountsTaken[2..].Where(line => line != MasterReadsSupportList),
                .. new[] { "team_id", "id", "name", "manufacturer", "model", "model_year", "chassis_number", "retired_at", "deleted_at", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "car_id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car_profile alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "version_id", "standard", "source_name", "unit", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_preference alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "name", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile_version alter column {column} set statistics 0"),
                .. DeviceStatsTaken,
                .. new[] { "team_id", "id", "name", "kind", "time_zone", "venue", "starts_on", "ends_on", "deleted_at", "row_version", "source", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.event alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "serial", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.logger alter column {column} set statistics 0"),
                .. MeasurementStats,
                .. NoteStats,
                .. new[] { "row_version" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.person alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "review_id", "fragment_id", "clock_revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_approval alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_id", "recording_id", "revision", "start_ms", "end_ms", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_fragment alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_key", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_period alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_id", "revision", "decision", "stint_id", "car_id", "logger_id", "reviewed_set", "explanation", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_review alter column {column} set statistics 0"),
                .. RawStatsTaken,
                .. LaterTriggersGiven,
                .. LedgerTriggers,
                "The policy script made 921 change(s).",
                "The catalog test passed.",
                CurrentVersionReached,
            ],
            lines
        );
        Assert.Equal(rows, await RowsOf(look, held));
        Assert.Equal(
            "passkeys 1, named 0; ceremonies 4, of an account 0",
            await look.ScalarAsync<string>(
                """
                select format('passkeys %s, named %s; ceremonies %s, of an account %s',
                    (select count(*) from account.credential), (select count(label) from account.credential),
                    (select count(*) from account.webauthn_ceremony), (select count(user_id) from account.webauthn_ceremony))
                """,
                Cancel
            )
        );

        // The release's flows on what the release before left: the ceremony opened before the
        // deploy signs in, a second passkey is added with a name, and the recovery opened before
        // the deploy is finished, which leaves its own passkey alone.
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            Assert.IsType<SignInStep<SignedIn>.Done>(
                await new SignInDatabase(database).FinishSignInAsync(
                    signingIn.Ceremony,
                    (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(alpha.User, alpha.Credential, 2)),
                    new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                    Cancel
                )
            );
        }

        var added = Assert.IsType<SignInStep<PasskeyAdded>.Done>(
            await World.AddPasskeyAsync(cluster, alpha.User, alpha.Credential, RandomNumberGenerator.GetBytes(16), Cancel, "Spare key")
        );
        Assert.Equal((2, "Spare key"), (added.Made.Place, added.Made.Passkeys[1].Name));
        var recovered = RandomNumberGenerator.GetBytes(16);
        Assert.IsType<SignInStep<Recovered>.Done>(await World.FinishRecoveryAsync(cluster, link, recovering, recovered, Cancel));
        Assert.Equal(
            Convert.ToHexStringLower(recovered),
            await look.ScalarAsync<string>("select string_agg(encode(credential_id, 'hex'), ', ') from account.credential where user_id = @user", Cancel, ("user", alpha.User))
        );
        await NothingToChange();
    }

    private const string MasterReadsSupportList =
        "master_role may select on operator.support_person: grant select on operator.support_person to master_role";

    private const string LabelGiven =
        "signin_role may update the column label on account.credential: grant update (label) on account.credential to signin_role";

    // The historic releases predate both the capture function (and its triggers) and its table.
    private const string LedgerTakenAway =
        "drop function operator.capture_security_change() cascade; drop table operator.security_ledger;";

    private const string OperatorAccountsTakenAway =
        "drop table operator.operator_action_address, operator.operator_action; "
        + "drop table operator.operator_ceremony, operator.operator_session, operator.operator_enrolment, operator.operator_credential, operator.operator_account;";

    /// <summary>The columns and their dependent constraints and index added by 0013.</summary>
    private const string RawUploadsTakenAway =
        "drop table team.entered_stamp; drop table team.pit_approval, team.pit_review, team.pit_fragment, team.pit_period, team.stint_logger, team.recording_clock_correction, team.recording_channel_override, team.recording_mapping, team.car_profile, team.channel_preference, team.channel_profile_version, team.channel_profile, team.logger; drop table team.measurement, team.measurement_group, team.measurement_field, team.measurement_template, team.note, team.setup_value, team.setup_version, team.setup_field, team.setup_template, team.car,team.event,team.session,team.stint,team.race_scope,team.race_receipt; alter table team.person drop column row_version; alter table team.team drop column data_version; drop table team.recording_source, team.recording, team.device_upload, team.device, team.raw_file, team.raw_purge, operator.raw_scan; alter table team.team drop column raw_upload_lock; "
        + "drop policy race_purge on team.person; drop policy race_remove on team.person; revoke update (name), delete on team.person from guard_owner; drop policy guard_p on team.team; revoke select (team_id) on team.team from guard_owner;";

    private const string SessionViewsTakenAway =
        "alter table account.auth_code drop column view_hash, drop column device_name, drop column read_only; "
        + "alter table account.sign_in drop column view_hash, drop column view_binding_hash, drop column read_only;";

    /// <summary>
    /// What 0010, 0018 and this release's policy script add, taken away by hand: the columns of a team's
    /// mark, the test flags with their triggers, the trigger that holds its moves with its function, and the sign-in service's update
    /// of a team's status. An instance of the release before holds none of them.
    /// </summary>
    private static string TeamMarksTakenAway => $"""
        {ReleaseBeforesGuard()}
        drop function {Roles.OperatorSchema}.team_status_moves() cascade;
        drop function {Roles.OperatorSchema}.team_mark_audit() cascade;
        drop function team.membership_test_match() cascade;
        drop function account.user_account_test_kept() cascade;
        alter table operator.team drop column deleted_at, drop column purge_after, drop column deleted_by, drop column is_test;
        alter table account.user_account drop column is_test;
        revoke update (status) on operator.team from {Roles.SignIn};
        """;

    private static string ReleaseBeforesGuard()
    {
        var resolve = Function.All.Single(function => function.Schema == Roles.GuardSchema && function.Name == "resolve").Create;
        var enter = Function.All.Single(function => function.Schema == Roles.GuardSchema && function.Name == "enter").Create;
        var resolveBefore = Regex.Replace(resolve, @"and \(o\.status = 'active'\s+or \(o\.status = 'deleted'[^;]*\);", "and o.status = 'active';");
        var enterBefore = Regex.Replace(enter, @"\s*-- A team admitted while it is not active.*?end if;", "", RegexOptions.Singleline);
        Assert.NotEqual(resolve, resolveBefore);
        Assert.NotEqual(enter, enterBefore);
        return $"{resolveBefore};\n{enterBefore};";
    }

    private static string[] GuardStatusRuleWritten =>
        [
            .. new[] { "resolve", "enter" }.Select(name =>
                $"the function guard.{name} is as written: {Function.All.Single(function => function.Schema == Roles.GuardSchema && function.Name == name).Create}"
            ),
        ];

    private const string StatusGiven = "signin_role may update the column status on operator.team: grant update (status) on operator.team to signin_role";

    private static string[] MarksHeld =>
        [
            .. new[] { "team_status_moves", "team_mark_audit" }.Select(name =>
                $"operator.team has the trigger {name}, as written: {Trigger.All.Single(trigger => trigger.Name == name).Create}"
            ),
        ];

    private static string[] MarkFunctionsWritten =>
        [
            .. Function.All.Where(function => function.Name is "team_status_moves" or "team_mark_audit" or "membership_test_match" or "user_account_test_kept")
                .Select(function => $"the function {function.Schema}.{function.Name} is as written: {function.Create}"),
        ];

    private static string[] LaterTriggersGiven =>
        [
            .. Trigger.All.Where(trigger => trigger.Name is "raw_forget" or "membership_test_match" or "user_account_test_kept")
                .Select(trigger => $"{trigger.Schema}.{trigger.Table} has the trigger {trigger.Name}, as written: {trigger.Create}"),
        ];

    private static string[] MarkColumnsGiven =>
        [
            .. new[] { "deleted_at", "purge_after", "deleted_by" }.Select(column =>
                $"signin_role may update the column {column} on operator.team: grant update ({column}) on operator.team to signin_role"
            ),
        ];

    [Fact]
    public async Task AnInstanceOfTheReleaseBeforeTakesTheTeamMarksInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @bravo;
            insert into team.person (team_id, id, name) values (@team, @person, 'Made-up Invited Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, uuidv7(), 'invited@alpha.example', 'driver', @person, @by, sha256(@person::text::bytea), now() + interval '7 days');
            {TeamMarksTakenAway}
            {OperatorAccountsTakenAway}
            {LedgerTakenAway}
            {SessionViewsTakenAway}
            {RawUploadsTakenAway}
            revoke select on operator.support_person from {Roles.Master};
            delete from {Migrator.VersionTable} where version >= 10;
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel,
            ("bravo", bravo.Team),
            ("team", alpha.Team),
            ("person", Guid.CreateVersion7()),
            ("by", alpha.Person)
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        string[] untouched = [.. found.Where(table => table != "operator.team")];
        var rights = await RightsOn(look, untouched);
        string[] held = [.. found.Where(table => table != Migrator.VersionTable && table != Migrator.PolicyTable)];
        var rows = await RowsOf(look, held);
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                .. GuardStatusRuleWritten,
                .. MarkFunctionsWritten,
                LedgerFunctionWritten,
                StatusGiven,
                MasterReadsSupportList,
                .. MarksHeld,
                "Applying 0010_team_deletion.",
                .. OperatorAccountsTaken[..2],
                ApplyingSessionViews,
                ApplyingOperatorIap,
                ApplyingRawUploads,
                ApplyingDevices,
                ApplyingFileLifecycle,
                ApplyingTestTeam,
                ApplyingSecurityLedger,
                ApplyingImport,
                ApplyingRecordingRemoved,
                ApplyingRace,
                "Applying 0023_sheets.",
                "Applying 0024_recording_review.",
                "Applying 0025_entered.",
                ApplyingIncomingQuota,
                ApplyingCancelAttempts,
                ApplyingSessionPlans,
                ApplyingLinkedClient,
                .. RawPoliciesTaken,
                .. EnteredGrants,
                .. LedgerGrants,
                .. RawPurgeReadTaken,
                .. RawTeamGrantsTaken,
                .. RaceWrites[..11],
                "team_role may update every column but a row's team on every table of team the web server writes: grant update (row_version) on team.person to team_role",
                .. RaceWrites[11..],
                .. MarkColumnsGiven,
                .. DeviceSignInGrantsTaken,
                .. DeviceGuardGrantsTaken,
                .. RawPurgeSupportTaken,
                RawSupportGrantTaken,
                .. OperatorAccountsTaken[2..].Where(line => line != MasterReadsSupportList),
                .. new[] { "team_id", "id", "name", "manufacturer", "model", "model_year", "chassis_number", "retired_at", "deleted_at", "row_version", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "car_id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.car_profile alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "version_id", "standard", "source_name", "unit", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_preference alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "name", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "profile_id", "revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.channel_profile_version alter column {column} set statistics 0"),
                .. DeviceStatsTaken,
                .. new[] { "team_id", "id", "name", "kind", "time_zone", "venue", "starts_on", "ends_on", "deleted_at", "row_version", "source", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.event alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "serial", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.logger alter column {column} set statistics 0"),
                .. MeasurementStats,
                .. NoteStats,
                .. new[] { "row_version" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.person alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "review_id", "fragment_id", "clock_revision", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_approval alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_id", "recording_id", "revision", "start_ms", "end_ms", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_fragment alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_key", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_period alter column {column} set statistics 0"),
                .. new[] { "team_id", "id", "period_id", "revision", "decision", "stint_id", "car_id", "logger_id", "reviewed_set", "explanation", "entered_by", "received_at" }.Select(column => $"no statistics are gathered on a column of a team table: alter table team.pit_review alter column {column} set statistics 0"),
                .. RawStatsTaken,
                .. LaterTriggersGiven,
                .. LedgerTriggers,
                "The policy script made 920 change(s).",
                "The catalog test passed.",
                CurrentVersionReached,
            ],
            lines
        );
        Assert.Equal(rows, await RowsOf(look, held));
        Assert.Equal(rights, BeforeRawUploads(BeforeTheMasterReadsTheSupportList(await RightsOn(look, untouched))));
        Assert.Equal(
            "teams 2, marked 0, suspended 1, invitations pending 1",
            await look.ScalarAsync<string>(
                """
                select format('teams %s, marked %s, suspended %s, invitations pending %s',
                    (select count(*) from operator.team),
                    (select count(*) from operator.team where deleted_at is not null or purge_after is not null or deleted_by is not null),
                    (select count(*) from operator.team where status = 'suspended'),
                    (select count(*) from team.invitation where accepted_at is null and email is not null))
                """,
                Cancel
            )
        );

        // The release's flows on what the release before left: a team made, marked by the sign-in
        // service's role, and restored by its owner with a pass the passkey just made.
        await World.MakeTeamAsync(cluster, "charlie", Cancel);
        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        var pass = World.MadeUp();
        await look.RunAsync(
            "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes')",
            Cancel,
            ("user", alpha.User),
            ("pass", pass)
        );
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            Assert.IsType<SignInStep<MarkMoved>.Done>(await new SignInDatabase(database).RestoreTeamAsync(pass, alpha.Team, Cancel));
        }

        Assert.Equal("active", await look.ScalarAsync<string>("select status from operator.team where id = @id", Cancel, ("id", alpha.Team)));
        await NothingToChange();
    }

    private static readonly string[] BirthDateAndCountryTakenBack =
    [
        .. new[] { "birth_date", "country" }.Select(column =>
            $"signin_role may not update the column {column} on account.user_account: revoke update ({column}) on account.user_account from signin_role"
        ),
    ];

    private static Task<string> ChangedBySignIn(NpgsqlDataSource look) =>
        look.ScalarAsync<string>(
            $"""
            select string_agg(a.attname, ', ' order by a.attname) from pg_attribute a
            where a.attrelid = 'account.user_account'::regclass and a.attnum > 0 and not a.attisdropped
                and has_column_privilege('{Roles.SignIn}', a.attrelid, a.attnum, 'update')
            """,
            Cancel
        );

    [Fact]
    public async Task TheReleaseBeforesUpdateOfABirthDateAndACountryIsTakenBack()
    {
        await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        Assert.Equal("birth_date, country, email, email_verified_at", await ChangedBySignIn(look));

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal([.. BirthDateAndCountryTakenBack, .. TheSupportListTaken], lines);
        Assert.Equal("email, email_verified_at", await ChangedBySignIn(look));
        await NothingToChange();
    }

    [Fact]
    public async Task AnotherColumnsUpdateGivenByHandStillStopsTheDeploy()
    {
        await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync($"grant update (id) on account.user_account to {Roles.SignIn}", Cancel);
        var rights = await RightsOn(look, ["account.user_account"]);

        var failed = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.Equal(
            "The catalog test refuses the database as this release leaves it, on 1 finding(s): "
                + $"a right on a table that is not on the list: UPDATE (id) on account.user_account to {Roles.SignIn}. Nothing is changed.",
            failed.Message
        );
        Assert.Equal(6, await look.ScalarAsync<int>($"select max(version) from {Migrator.VersionTable}", Cancel));
        Assert.Equal(rights, await RightsOn(look, ["account.user_account"]));
        Assert.Equal("birth_date, country, email, email_verified_at, id", await ChangedBySignIn(look));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangeOfRoleOfTheReleaseBeforeMeetsTheAdminsCheck(bool changeFirst)
    {
        var (alpha, admin) = await AtTheMembersTablesAsync();
        var (viewer, viewerUser) = await World.AddMemberAsync(cluster, alpha, "Made-up Viewer", "viewer", Cancel);
        await using var look = cluster.AsSuperuser();
        await using var holder = await look.OpenConnectionAsync(Cancel);
        var holding = changeFirst ? null : await holder.BeginTransactionAsync(Cancel);
        if (holding is not null)
        {
            await holder.RunAsync("select from team.membership limit 1", Cancel);
        }

        await using var signIn = cluster.As(Logins.SignIn, errorDetail: true);
        await using var connection = await signIn.OpenConnectionAsync(Cancel);
        var changing = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
        Task<List<string>> migrating;
        Task first;
        if (changeFirst)
        {
            await connection.RunAsync(SignInSql.HoldTeam.Text, Cancel, ("team", alpha.Team));
            migrating = Migrate(MigrationFile.Shipped());
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            first = Task.CompletedTask;
        }
        else
        {
            migrating = Migrate(MigrationFile.Shipped());
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            first = connection.RunAsync(SignInSql.HoldTeam.Text, Cancel, ("team", alpha.Team));
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            await holding!.RollbackAsync(Cancel);
            Assert.Equal(CurrentVersionReached, (await migrating)[^1]);
        }

        string ended;
        try
        {
            await first;
            await connection.RunAsync(
                SignInSql.ChangeRole.ToString()!,
                Cancel,
                ("team", alpha.Team),
                ("Id", viewer),
                ("User", viewerUser),
                ("Role", "engineer"),
                ("ActorRole", "owner")
            );
            await connection.RunAsync(
                SignInSql.RevokeInvitationsMadeBy.Text,
                Cancel,
                ("team", alpha.Team),
                ("Person", alpha.Person),
                ("Kept", new[] { "admin", "engineer", "driver", "viewer" })
            );
            await changing.CommitAsync(Cancel);
            ended = "committed";
        }
        catch (PostgresException failed)
        {
            ended = failed.SqlState;
        }

        string migrated;
        try
        {
            migrated = (await migrating)[^1];
        }
        catch (MigrationException failed) when (failed.InnerException is PostgresException { SqlState: var state })
        {
            migrated = state;
        }

        if (changeFirst)
        {
            Assert.Contains((ended, migrated), new[] { ("committed", PostgresErrorCodes.DeadlockDetected), (PostgresErrorCodes.DeadlockDetected, CurrentVersionReached) });
        }
        else
        {
            Assert.Equal(("committed", CurrentVersionReached), (ended, migrated));
        }

        Assert.Equal(
            ended == "committed" ? "engineer" : "viewer",
            await look.ScalarAsync<string>("select role from team.membership where id = @id", Cancel, ("id", viewer))
        );
        if (migrated != CurrentVersionReached)
        {
            Assert.Equal(6, await look.ScalarAsync<int>($"select max(version) from {Migrator.VersionTable}", Cancel));
            Assert.Equal(CurrentVersionReached, (await Migrate(MigrationFile.Shipped()))[^1]);
        }

        await NothingToChange();
    }

    [Theory]
    [InlineData("update team.membership set scoped = true where id = @admin")]
    [InlineData("update team.invitation set scoped = true where role = 'admin'")]
    public async Task AScopedAdminStopsTheDeployWhole(string statement)
    {
        var (_, admin) = await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(statement, Cancel, ("admin", admin));
        var rows = await EveryRowAsync(look);

        var failed = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.Contains("0007_admin_unscoped failed (23514", failed.Message, StringComparison.Ordinal);
        Assert.Equal(6, await look.ScalarAsync<int>($"select max(version) from {Migrator.VersionTable}", Cancel));
        Assert.Equal(rows, await EveryRowAsync(look));
    }

    // The instance as master 154c2d23bb7d left it, holding what staging holds: an account in a team (alpha), a
    // team whose one member has gone, with its person (bravo), and a team made and its owner's invitation pending
    // (charlie, with its link's hash). Made by a deploy of this release, whose flows write none of 0006's columns,
    // less what master never made: 0006's columns, their checks and its indexes, its record, the narrowing, the
    // support list and a person's support person of a later file, and the audit trigger's body as master writes
    // it; under the recorded hash of master's script.
    private async Task<(TeamOf Alpha, TeamOf Bravo, TeamMaking.Made Charlie, byte[] CharlieLink)> AtTheChangeOfAddressAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var link = World.MadeUp();
        TeamMaking.Made charlie;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            charlie = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam("charlie", "Owner of charlie", World.OwnerAddress("charlie"), link, DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        await using var look = cluster.AsSuperuser();
        var audit = Function.All.Single(function => function.Name == "membership_audit");
        await look.RunAsync(
            $"""
            delete from team.membership where team_id = '{bravo.Team}';
            delete from account.user_account where id = '{bravo.User}';
            """,
            Cancel
        );
        await look.RunAsync(
            $"""
            alter table account.user_account drop column birth_date, drop column country;
            drop policy system_read on team.invitation;
            drop policy system_clear on team.invitation;
            alter table team.invitation drop column invited_by, drop column revoked_at, drop column scoped, drop column guardian_consent_at;
            alter table team.membership drop column guardian_consent_at, drop column guardian_consent_by, drop constraint membership_admin_unscoped;
            alter table account.credential drop column label;
            alter table account.webauthn_ceremony drop column user_id;
            drop index team.invitation_team_id_created_at_idx, team.invitation_email_created_at_idx;
            drop table operator.support_person;
            alter table team.person drop column support_person_id;
            {TeamMarksTakenAway}
            {OperatorAccountsTakenAway}
            {LedgerTakenAway}
            {SessionViewsTakenAway}
            {RawUploadsTakenAway}
            delete from {Migrator.VersionTable} where version >= 6;
            {(audit with { Body = MastersMembershipAudit }).Create};
            revoke update on account.user_account from {Roles.SignIn};
            grant update on account.user_account to {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of 154c2d23bb7d';
            """,
            Cancel
        );
        return (alpha, bravo, charlie, link);
    }

    // The release before 0006's statements that it changes, as that release sends them.
    private const string MastersInvitationToAccept = """
        select i.id, i.email, i.role, p.name as person_name, o.name as team_name
        from team.invitation i
        join team.person p on p.team_id = @team and p.id = i.person_id and p.removed_at is null
        join operator.team o on o.id = @team and o.status = 'active'
        where i.team_id = @team and i.token_hash = @TokenHash and i.accepted_at is null and i.expires_at > now()
            and i.email is not null
            and not exists (select from account.user_account u where u.email = i.email)
        """;

    private const string MastersCloseInvitation = """
        update team.invitation set accepted_at = now(), email = null
        where team_id = @team and id = @Invitation and accepted_at is null and expires_at > now()
            and email is not null and person_id is not null
        returning old.email, role, person_id
        """;

    private const string MastersMakeAccount =
        "insert into account.user_account (id, email, email_verified_at) values (@Id, @Email, now()) on conflict (email) do nothing returning id";

    private const string MastersMakeMembership =
        "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @Id, @Person, @User, @Role)";

    private const string MastersPendingInvitationOfAddress = """
        select exists (
            select from team.invitation
            where email = @Email and accepted_at is null and expires_at > now()
        ) as is_taken
        """;

    private sealed record Sent(string Text, params (string Name, object Value)[] Arguments);

    private static Sent[] TransactionOf(string transaction, TeamOf alpha, TeamMaking.Made charlie, byte[] link)
    {
        var (account, delta) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        return transaction switch
        {
            "acceptance" =>
            [
                new(MastersInvitationToAccept, ("team", charlie.Team), ("TokenHash", link)),
                new(MastersCloseInvitation, ("team", charlie.Team), ("Invitation", charlie.Invitation)),
                new(MastersMakeAccount, ("Id", account), ("Email", World.OwnerAddress("charlie"))),
                new(
                    MastersMakeMembership,
                    ("team", charlie.Team),
                    ("Id", Guid.CreateVersion7()),
                    ("Person", charlie.Person),
                    ("User", account),
                    ("Role", "owner")
                ),
            ],
            "make-team" =>
            [
                new(MastersPendingInvitationOfAddress, ("Email", World.OwnerAddress("delta"))),
                new(SignInSql.AccountOfAddress.Text, ("Email", World.OwnerAddress("delta"))),
                new("insert into operator.team (id, name) values (@team, @Name)", ("team", delta), ("Name", "delta")),
                new(SignInSql.MakeAnchor.Text, ("team", delta)),
            ],
            "pick-team" =>
            [
                new(SignInSql.ShareAccount.Text, ("Id", alpha.User)),
                new(SignInSql.LiveMembership.Text, ("team", alpha.Team), ("User", alpha.User)),
            ],
            "address change" =>
            [
                new(SignInSql.HoldAccount.Text, ("Id", alpha.User)),
                new(MastersPendingInvitationOfAddress, ("Email", "new@alpha.example")),
                new(SignInSql.AccountOfAddress.Text, ("Email", "new@alpha.example")),
            ],
            _ => throw new ArgumentException(transaction, nameof(transaction)),
        };
    }

    // 0006 beside a transaction of the release before it, which serves until the deploy ends: the transaction
    // sends its first statement, the deploy comes to wait on a lock it took, and the transaction goes on. 0006
    // alters the account, the invitation and then the membership. A pick of a team holds the account and reads the
    // membership after it, an address change holds the account and reads the invitation after it, and an
    // acceptance that starts before the deploy reads the invitation and the account in its first statement: each
    // ends, and the deploy after it. make-team reads the invitation and then the account: it meets the deploy
    // holding the table the deploy waits for and waiting for one the deploy holds, so the database ends one of the
    // two whole (40P01), nothing of it is left, the other ends, and the next deploy takes 0006 and 0007. An
    // acceptance that starts between the deploy's first two alters can meet it in a deadlock the same way; it is
    // not held here.
    [Theory]
    [InlineData("acceptance", false)]
    [InlineData("make-team", true)]
    [InlineData("pick-team", false)]
    [InlineData("address change", false)]
    public async Task ATransactionOfTheReleaseBeforeMeetsTheUpgrade(string transaction, bool deadlock)
    {
        var (alpha, _, charlie, link) = await AtTheChangeOfAddressAsync();
        var statements = TransactionOf(transaction, alpha, charlie, link);
        await using var signIn = cluster.As(Logins.SignIn, errorDetail: true);
        await using var connection = await signIn.OpenConnectionAsync(Cancel);
        var before = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
        await connection.RunAsync(statements[0].Text, Cancel, statements[0].Arguments);

        var migrating = Migrate(MigrationFile.Shipped());
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        string ended;
        try
        {
            foreach (var statement in statements.Skip(1))
            {
                await connection.RunAsync(statement.Text, Cancel, statement.Arguments);
            }

            await before.CommitAsync(Cancel);
            ended = "committed";
        }
        catch (PostgresException failed)
        {
            ended = failed.SqlState;
        }

        string migrated;
        try
        {
            migrated = (await migrating)[^1];
        }
        catch (MigrationException failed) when (failed.InnerException is PostgresException { SqlState: var state })
        {
            migrated = state;
        }

        if (deadlock)
        {
            Assert.Contains((ended, migrated), new[] { ("committed", PostgresErrorCodes.DeadlockDetected), (PostgresErrorCodes.DeadlockDetected, CurrentVersionReached) });
        }
        else
        {
            Assert.Equal(("committed", CurrentVersionReached), (ended, migrated));
        }

        await using var look = cluster.AsSuperuser();
        if (transaction == "make-team")
        {
            Assert.Equal(
                ended == "committed" ? 1L : 0L,
                await look.ScalarAsync<long>("select count(*) from operator.team where name = 'delta'", Cancel)
            );
        }

        if (migrated != CurrentVersionReached)
        {
            Assert.Equal(
                "version 5, no birth date",
                await look.ScalarAsync<string>(
                    $"""
                    select format('version %s, %s', (select max(version) from {Migrator.VersionTable}),
                        case when exists (select from pg_attribute where attrelid = 'account.user_account'::regclass and attname = 'birth_date')
                            then 'a birth date' else 'no birth date' end)
                    """,
                    Cancel
                )
            );
            Assert.Equal(CurrentVersionReached, (await Migrate(MigrationFile.Shipped()))[^1]);
        }

        await NothingToChange();
    }

    [Fact]
    public async Task AnAcceptanceOfTheReleaseBeforeThatComesDuringTheUpgradeWaitsAndEnds()
    {
        var (alpha, _, charlie, link) = await AtTheChangeOfAddressAsync();
        var statements = TransactionOf("acceptance", alpha, charlie, link);
        await using var look = cluster.AsSuperuser();
        await using var holder = await look.OpenConnectionAsync(Cancel);
        var holding = await holder.BeginTransactionAsync(Cancel);
        await holder.RunAsync("select from team.membership limit 1", Cancel);

        var migrating = Migrate(MigrationFile.Shipped());
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        await using var signIn = cluster.As(Logins.SignIn, errorDetail: true);
        await using var connection = await signIn.OpenConnectionAsync(Cancel);
        var accepting = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
        // Whatever fails below, the acceptance's statement waiting on the deploy is cancelled
        // before the connections are closed, so that the test ends rather than waits on it.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var first = connection.RunAsync(statements[0].Text, stop.Token, statements[0].Arguments);
        try
        {
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            await holding.RollbackAsync(Cancel);

            Assert.Equal(CurrentVersionReached, (await migrating.WaitAsync(TimeSpan.FromMinutes(2), Cancel))[^1]);
            await first.WaitAsync(TimeSpan.FromMinutes(2), Cancel);
            foreach (var statement in statements.Skip(1))
            {
                await connection.RunAsync(statement.Text, stop.Token, statement.Arguments);
            }

            await accepting.CommitAsync(Cancel);
        }
        finally
        {
            if (!first.IsCompleted)
            {
                await stop.CancelAsync();
            }
        }

        Assert.Equal(
            "accepted, 2 accounts, 2 memberships",
            await look.ScalarAsync<string>(
                """
                select format('%s, %s accounts, %s memberships',
                    (select case when accepted_at is not null then 'accepted' end from team.invitation where id = @id),
                    (select count(*) from account.user_account),
                    (select count(*) from team.membership))
                """,
                Cancel,
                ("id", charlie.Invitation)
            )
        );
        await NothingToChange();
    }

    private const string MastersMembershipAudit = """

        declare
            m record;
            what text;
        begin
            if tg_op = 'DELETE' then
                -- A purge deletes the team's anchor row and everything under it: there is
                -- no team left to tell.
                if not exists (select from team.team t where t.team_id = old.team_id) then
                    return null;
                end if;
                m := old;
                what := 'membership removed';
            elsif tg_op = 'INSERT' then
                m := new;
                what := 'membership made';
            else
                m := new;
                what := 'membership changed';
            end if;
            insert into team.audit_outbox (team_id, actor_id, actor_kind, action, target_id, target_kind, detail)
            values (
                m.team_id,
                nullif(current_setting('audit.actor_id', true), '')::uuid,
                coalesce(nullif(current_setting('audit.actor_kind', true), ''), 'database role ' || current_user),
                what,
                m.id,
                'membership',
                concat_ws(
                    ', ',
                    'user ' || m.user_id,
                    'role ' || m.role,
                    case when m.scoped then 'scoped' end,
                    'until ' || m.ends_at,
                    'support: ' || m.support_reason,
                    case when m.by_operator then 'by the operator' end
                )
            );
            return null;
        end

        """;

    private static readonly Dictionary<string, string[]> ColumnsAdded = new()
    {
        ["account.auth_code"] = ["view_hash", "device_name", "read_only"],
        ["account.sign_in"] = ["view_hash", "view_binding_hash", "read_only"],
        ["account.user_account"] = ["birth_date", "country", "is_test"],
        ["team.invitation"] = ["invited_by", "revoked_at", "scoped", "guardian_consent_at"],
        ["team.membership"] = ["guardian_consent_at", "guardian_consent_by"],
        ["team.person"] = ["support_person_id", "row_version"],
        ["team.team"] = ["raw_upload_lock", "data_version"],
        ["team.raw_file"] = ["device_id", "deleted_at", "import_state", "import_reason", "import_at", "retain_until", "cancel_tried_at"],
        ["team.device_upload"] = ["retain_until", "cancel_tried_at"],
        ["account.credential"] = ["label"],
        ["account.webauthn_ceremony"] = ["user_id"],
        ["operator.team"] = ["deleted_at", "purge_after", "deleted_by", "is_test"],
    };

    private async Task<string> RowsOf(NpgsqlDataSource source, string[] tables)
    {
        await using var look = await source.OpenConnectionAsync(Cancel);
        var lines = new List<string>();
        foreach (var table in tables)
        {
            lines.Add(
                await look.ScalarAsync<string>(
                    $"""
                    select format('{table}: %s', coalesce(string_agg(row::text, E'\n' order by row::text), ''))
                    from (select to_jsonb(t) - @added as row from {table} t) rows
                    """,
                    Cancel,
                    ("added", ColumnsAdded.GetValueOrDefault(table, []))
                )
            );
        }

        return string.Join("\n", lines);
    }

    [Fact]
    public async Task AnInstanceAtTheSignInTablesTakesTheGuardsSecondStageInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        var resolve = Function.All.Single(function => function.Name == "resolve");
        var teamName = Function.All.Single(function => function.Name == "team_name");
        await look.RunAsync(
            $"""
            set role {Roles.GuardOwner};
            create or replace function guard.resolve({resolve.Arguments}) returns record language plpgsql stable security definer
                set search_path = pg_catalog, pg_temp as $$
            begin
                if hash is null or octet_length(hash) <> 32 then
                    return;
                end if;
                select s.team_id, m.person_id, m.role, m.scoped,
                       coalesce(s.asserted_at > clock_timestamp() - interval '5 minutes', false), s.id
                  into team_id, person_id, role, scoped, fresh, sign_in_id
                  from account.sign_in s
                  join team.membership m on m.team_id = s.team_id and m.user_id = s.user_id
                  join operator.team o on o.id = s.team_id
                 where s.credential_hash = hash
                   and s.revoked_at is null
                   and s.expires_at > clock_timestamp()
                   and (m.ends_at is null or m.ends_at > clock_timestamp())
                   and o.status = 'active';
            end
            $$;
            drop function guard.team_name();
            reset role;
            drop policy guard_p on team.person;
            revoke select on team.person from {Roles.GuardOwner};
            update {Migrator.PolicyTable} set hash = 'the policy script of 9b705c220be2';
            """,
            Cancel
        );

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                $"the function guard.resolve is as written: {resolve.Create}",
                $"the function guard.team_name is as written: {teamName.Create}",
                TeamNameMayRun,
                "team.person has the policy guard_p, as written: create policy guard_p on team.person for select to guard_owner using (true)",
                "guard_owner may select on team.person: grant select on team.person to guard_owner",
                "The policy script made 5 change(s).",
                "The catalog test passed.",
                $"The database is at version {MigrationFile.Shipped().Count}, as the files are.",
            ],
            lines
        );
        Assert.Equal(Policies.Hash(Script), await look.ScalarAsync<string>($"select hash from {Migrator.PolicyTable}", Cancel));
        await NothingToChange();
    }

    [Fact]
    public async Task AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        string[] changed = ["account.sign_in", "team.membership"];
        var given = await RightsOn(look, changed);
        await look.RunAsync(
            $"""
            revoke update (role, scoped, guardian_consent_at, guardian_consent_by) on team.membership from {Roles.SignIn};
            revoke update (revoked_at) on account.sign_in from {Roles.SignIn};
            grant update on team.membership to {Roles.SignIn};
            grant update on account.sign_in to {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        Assert.Equal(
            $"{Roles.SignIn}=arwd/{Roles.Migrator}; {Roles.SignIn}=arwd/{Roles.Migrator}; columns none",
            await look.ScalarAsync<string>(
                $"""
                select format('%s; %s; columns %s',
                    (select string_agg(a::text, ',') from pg_class c cross join lateral unnest(c.relacl) a
                        where c.oid = 'account.sign_in'::regclass and a::text like '{Roles.SignIn}=%'),
                    (select string_agg(a::text, ',') from pg_class c cross join lateral unnest(c.relacl) a
                        where c.oid = 'team.membership'::regclass and a::text like '{Roles.SignIn}=%'),
                    (select coalesce(nullif(count(*), 0)::text, 'none') from pg_attribute a cross join lateral unnest(a.attacl) x
                        where a.attrelid in ('account.sign_in'::regclass, 'team.membership'::regclass) and x::text like '{Roles.SignIn}=%'))
                """,
                Cancel
            )
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        string[] untouched = [.. found.Where(table => !changed.Contains(table))];
        var rightsBefore = await RightsOn(look, untouched);
        string[] held = [.. found.Where(table => table != Migrator.VersionTable && table != Migrator.PolicyTable)];
        var rowsBefore = await RowsOf(look, held);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] made =
        [
            "signin_role may not update the whole of team.membership: revoke update on team.membership from signin_role",
            "signin_role may not update the whole of account.sign_in: revoke update on account.sign_in from signin_role",
            "signin_role may update the column revoked_at on account.sign_in: grant update (revoked_at) on account.sign_in to signin_role",
            .. new[] { "role", "scoped", "guardian_consent_at", "guardian_consent_by" }.Select(column =>
                $"signin_role may update the column {column} on team.membership: grant update ({column}) on team.membership to signin_role"
            ),
        ];
        Assert.Equal(
            [
                .. made,
                $"The policy script made {made.Length} change(s).",
                "The catalog test passed.",
                $"The database is at version {MigrationFile.Shipped().Count}, as the files are.",
            ],
            lines
        );
        Assert.Equal(given, await RightsOn(look, changed));
        Assert.Equal(rightsBefore, await RightsOn(look, untouched));
        Assert.Equal(rowsBefore, await RowsOf(look, held));

        Assert.Empty(await MembersTablesTests.RefusedToTheSignInServiceAsync(cluster, Cancel));
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.AddMemberAsync(cluster, bravo, "Made-up Engineer", "engineer", Cancel);
        await World.RecoverAsync(cluster, World.OwnerAddress("bravo"), RandomNumberGenerator.GetBytes(16), Cancel);
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>("select count(*) from account.sign_in where user_id = @user and revoked_at is null", Cancel, ("user", bravo.User))
        );
        await NothingToChange();
    }

    public static readonly TheoryData<string, string[]> TeamAccessChangedByHand = new()
    {
        {
            DisableTeamRowSecurity,
            ["row-level security is on on every team table: alter table team.person enable row level security"]
        },
        {
            "alter table team.person no force row level security",
            ["row-level security is forced, the tables' owner included on every team table: alter table team.person force row level security"]
        },
        {
            "drop policy guard_p on team.membership",
            ["team.membership has the policy guard_p, as written: create policy guard_p on team.membership for select to guard_owner using (true)"]
        },
        {
            "drop policy guard_p on team.person",
            ["team.person has the policy guard_p, as written: create policy guard_p on team.person for select to guard_owner using (true)"]
        },
        {
            "revoke select on team.person from guard_owner",
            ["guard_owner may select on team.person: grant select on team.person to guard_owner"]
        },
        {
            "alter policy team_p on team.person using (true)",
            [
                "every team table has the policy team_p, as written: drop policy team_p on team.person",
                "every team table has the policy team_p, as written: create policy team_p on team.person for all to team_role "
                    + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
            ]
        },
        {
            "alter policy team_p on team.audit_outbox to public",
            [
                "every team table has the policy team_p, as written: drop policy team_p on team.audit_outbox",
                "every team table has the policy team_p, as written: create policy team_p on team.audit_outbox for all to team_role "
                    + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
            ]
        },
        {
            "alter policy signin_read on team.person to signin_role, team_role",
            [
                "team.person has the policy signin_read, as written: drop policy signin_read on team.person",
                "team.person has the policy signin_read, as written: create policy signin_read on team.person for select to signin_role using (true)",
            ]
        },
        {
            "revoke select on team.person from team_role",
            ["team_role may select on every table of team with no column withheld: grant select on team.person to team_role"]
        },
        {
            "revoke select (email) on team.invitation from team_role",
            ["team_role may select every column but token_hash on team.invitation: grant select (email) on team.invitation to team_role"]
        },
        {
            "drop policy signin_p on team.invitation",
            ["team.invitation has the policy signin_p, as written: create policy signin_p on team.invitation for all to signin_role using (true) with check (true)"]
        },
        {
            "revoke update (used_at) on account.auth_code from signin_role",
            ["signin_role may update the column used_at on account.auth_code: grant update (used_at) on account.auth_code to signin_role"]
        },
        {
            "revoke update (name) on team.person from team_role",
            [
                "team_role may update every column but a row's team on every table of team the web server writes: "
                    + "grant update (name) on team.person to team_role",
            ]
        },
        {
            "revoke insert on account.sign_in from signin_role",
            ["signin_role may insert on account.sign_in: grant insert on account.sign_in to signin_role"]
        },
        {
            // A stamp that never changes keeps a request's entry alive into the next transaction.
            "create or replace function guard.stamp() returns text language plpgsql stable security invoker "
                + "set search_path = pg_catalog, pg_temp as $$ begin return '00000000000000000000|'; end $$",
            [$"the function guard.stamp is as written: {Function.All.Single(function => function.Name == "stamp").Create}"]
        },
        {
            "alter function guard.resolve(bytea) security invoker",
            [$"the function guard.resolve is as written: {Function.All.Single(function => function.Name == "resolve").Create}"]
        },
        {
            "alter function guard.team_id() reset search_path",
            [$"the function guard.team_id is as written: {Function.All.Single(function => function.Name == "team_id").Create}"]
        },
        {
            "alter function team.membership_audit() security definer",
            [
                "the function team.membership_audit is as written: "
                    + Function.All.Single(function => function.Name == "membership_audit").Create,
            ]
        },
        {
            "grant execute on function guard.resolve(bytea) to public",
            [
                "nobody runs a function of guard_owner's without being named: revoke all on function guard.resolve(hash bytea, "
                    + "OUT team_id uuid, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean, OUT sign_in_id uuid) from public",
            ]
        },
        {
            "revoke execute on function guard.enter(bytea) from team_role",
            [
                "each role runs the functions of guard_owner's that name it: grant execute on function "
                    + "guard.enter(hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean) to team_role",
            ]
        },
        {
            "revoke execute on function guard.team_name() from team_role",
            [TeamNameMayRun]
        },
        {
            "alter table team.person alter column name set statistics 100",
            ["no statistics are gathered on a column of a team table: alter table team.person alter column name set statistics 0"]
        },
        {
            "drop trigger membership_audit on team.membership",
            [$"team.membership has the trigger membership_audit, as written: {Trigger.All.Single(trigger => trigger.Name == "membership_audit").Create}"]
        },
        {
            "alter table team.membership disable trigger membership_one_owner",
            [
                "team.membership has the trigger membership_one_owner, as written: drop trigger membership_one_owner on team.membership",
                "team.membership has the trigger membership_one_owner, as written: "
                    + Trigger.All.Single(trigger => trigger.Name == "membership_one_owner").Create,
            ]
        },
        {
            "alter default privileges for role guard_owner grant execute on functions to public",
            [
                "a function guard_owner makes can be run by nobody until it says who: "
                    + "alter default privileges revoke execute on functions from public",
            ]
        },
        {
            "drop function guard.team_id() cascade",
            [
                $"the function guard.team_id is as written: {Function.All.Single(function => function.Name == "team_id").Create}",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_id() to team_role",
                .. new[] { "audit_outbox", "car", "device", "device_upload", "event", "invitation", "membership", "person", "race_receipt", "race_scope", "raw_file", "raw_purge", "recording", "recording_source", "session", "stint", "team" }.Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table =>
                    $"every team table has the policy team_p, as written: create policy team_p on team.{table} for all to team_role "
                    + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))"
                ),
            ]
        },
        {
            "create function guard.extra() returns integer language sql as 'select 1'; alter function guard.extra() owner to guard_owner",
            ["guard_owner has no function but the listed ones: drop function guard.extra()"]
        },
        {
            "create index person_name_lower on team.person (team_id, lower(name))",
            [
                "no statistics are gathered on an expression of a team table's index: "
                    + "alter index team.person_name_lower alter column 2 set statistics 0",
            ]
        },
        {
            "revoke usage on schema guard from team_role",
            ["each role that works in a schema of guard_owner's may use it: grant usage on schema guard to team_role"]
        },
    };

    public static readonly TheoryData<string, string[]> SupportAndSignInAccessChangedByHand = new()
    {
        {
            "drop policy support_p on team.person",
            [
                "every team table has the policy support_p, as written: create policy support_p on team.person for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))",
            ]
        },
        {
            "alter policy support_p on team.membership using (true)",
            [
                "every team table has the policy support_p, as written: drop policy support_p on team.membership",
                "every team table has the policy support_p, as written: create policy support_p on team.membership for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))",
            ]
        },
        {
            "alter policy support_p on team.person to support_role, team_role",
            [
                "every team table has the policy support_p, as written: drop policy support_p on team.person",
                "every team table has the policy support_p, as written: create policy support_p on team.person for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))",
            ]
        },
        {
            "revoke select on team.audit_outbox from support_role",
            ["support_role may select on every table of team with no column withheld: grant select on team.audit_outbox to support_role"]
        },
        {
            "revoke select (email) on team.invitation from support_role",
            ["support_role may select every column but token_hash on team.invitation: grant select (email) on team.invitation to support_role"]
        },
        {
            "revoke usage on schema team from support_role",
            ["each role that works in a schema of migrator's may use it: grant usage on schema team to support_role"]
        },
        {
            // An entry that never ends, and one read in the transaction that made it.
            "create or replace function guard.support_team_id() returns uuid language sql stable security definer "
                + "set search_path = pg_catalog, pg_temp as $$ select team_id from operator.support_entry "
                + "where login = session_user::text order by entered_at desc limit 1 $$",
            [$"the function guard.support_team_id is as written: {Function.All.Single(function => function.Name == "support_team_id").Create}"]
        },
        {
            "create or replace function guard.support_enter(team uuid, reason text) returns void language plpgsql volatile "
                + "security definer set search_path = pg_catalog, pg_temp as $$ begin "
                + "insert into operator.support_entry (team_id, reason, login, entered_at, ends_at) "
                + "values (team, reason, session_user, clock_timestamp(), clock_timestamp() + interval '1 hour'); end $$",
            [$"the function guard.support_enter is as written: {Function.All.Single(function => function.Name == "support_enter").Create}"]
        },
        {
            "alter function guard.support_enter(uuid, text) security invoker",
            [$"the function guard.support_enter is as written: {Function.All.Single(function => function.Name == "support_enter").Create}"]
        },
        {
            "revoke execute on function guard.support_enter(uuid, text) from support_role",
            [
                "each role runs the functions of guard_owner's that name it: grant execute on function "
                    + "guard.support_enter(team uuid, reason text) to support_role",
            ]
        },
        {
            "drop function guard.support_team_id() cascade",
            [
                $"the function guard.support_team_id is as written: {Function.All.Single(function => function.Name == "support_team_id").Create}",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_team_id() to support_role",
                .. new[] { "audit_outbox", "car", "device", "device_upload", "event", "invitation", "membership", "person", "race_receipt", "race_scope", "raw_file", "raw_purge", "recording", "recording_source", "session", "stint", "team" }.Concat(SheetTables).Concat(RecordingTables).Concat(EnteredTables).Order().Select(table =>
                    $"every team table has the policy support_p, as written: create policy support_p on team.{table} for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))"
                ),
            ]
        },
        {
            "drop policy guard_insert on team.audit_outbox",
            [
                "team.audit_outbox has the policy guard_insert, as written: create policy guard_insert on team.audit_outbox "
                    + "for insert to guard_owner with check (true)",
            ]
        },
        {
            "revoke insert on team.audit_outbox from guard_owner",
            ["guard_owner may insert every column but at on team.audit_outbox: grant insert (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail) on team.audit_outbox to guard_owner"]
        },
        {
            "revoke select, insert on operator.support_entry from guard_owner",
            [
                "guard_owner may select on operator.support_entry: grant select on operator.support_entry to guard_owner",
                "guard_owner may insert on operator.support_entry: grant insert on operator.support_entry to guard_owner",
            ]
        },
        {
            "grant update on account.user_account to signin_role",
            [
                "signin_role may not update the whole of account.user_account: revoke update on account.user_account from signin_role",
                .. new[] { "email", "email_verified_at" }.Select(column =>
                    $"signin_role may update the column {column} on account.user_account: grant update ({column}) on account.user_account to signin_role"
                ),
            ]
        },
        {
            "grant update on team.membership to signin_role",
            [
                "signin_role may not update the whole of team.membership: revoke update on team.membership from signin_role",
                .. new[] { "role", "scoped", "guardian_consent_at", "guardian_consent_by" }.Select(column =>
                    $"signin_role may update the column {column} on team.membership: grant update ({column}) on team.membership to signin_role"
                ),
            ]
        },
        {
            "grant update on account.sign_in to signin_role",
            [
                "signin_role may not update the whole of account.sign_in: revoke update on account.sign_in from signin_role",
                "signin_role may update the column revoked_at on account.sign_in: grant update (revoked_at) on account.sign_in to signin_role",
            ]
        },
        {
            "revoke update (revoked_at) on team.invitation from signin_role",
            ["signin_role may update the column revoked_at on team.invitation: grant update (revoked_at) on team.invitation to signin_role"]
        },
    };

    [Theory]
    [MemberData(nameof(TeamAccessChangedByHand))]
    public Task AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun(string planted, string[] putBack) =>
        AChangeByHandIsPutBackByTheGuardAndFailsTheRun(planted, putBack);

    [Theory]
    [MemberData(nameof(SupportAndSignInAccessChangedByHand))]
    public Task AChangeToSupportAndSignInAccessByHandIsPutBackByTheGuardAndFailsTheRun(string planted, string[] putBack) =>
        AChangeByHandIsPutBackByTheGuardAndFailsTheRun(planted, putBack);

    private async Task AChangeByHandIsPutBackByTheGuardAndFailsTheRun(string planted, string[] putBack)
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.PlantRawFileAsync(cluster, a, Cancel);
        await World.PlantRawFileAsync(cluster, b, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(planted, Cancel);
        }

        var (passed, lines) = await RunGuard();

        Assert.False(passed);
        Assert.Equal(RolesUnchanged, lines[^2]);
        Assert.Equal(
            $"{PutBack}{lines.Count - 2} change(s) made by hand are put back. This run stops; start it again.",
            lines[^1]
        );
        Assert.Equal(putBack, lines[..^2]);

        // Every repair must let the guard pass on retry. Check the full migration retry once.
        await GuardFindsNothingToChange();
        if (planted == DisableTeamRowSecurity)
        {
            await MigrationFindsNothingToChange(MigrationFile.Shipped());
        }

        const string Counted =
            "select format('%s own, %s other', count(*) filter (where team_id = @a), count(*) filter (where team_id <> @a)) from team.{0}";
        await using var look = cluster.AsSuperuser();
        var tables = await World.TeamTablesAsync(look, Cancel);
        var seenByServer = await World.AsServerAsync(
            cluster,
            a.Hash,
            async connection =>
            {
                var counts = new List<(string Table, string Seen)>();
                foreach (var table in tables.Where(table => table != "device"))
                {
                    var seen = await connection.ScalarAsync<string>(string.Format(Counted, table), Cancel, ("a", a.Team));
                    counts.Add((table, seen));
                }

                return counts;
            },
            Cancel
        );
        await using (var superuser = await look.OpenConnectionAsync(Cancel))
        {
            foreach (var (table, seen) in seenByServer)
            {
                // A team has one row in each table, and two audit rows: the team made, the owner's
                // membership.
                var rows = table == "audit_outbox" ? 2 : 1;
                Assert.Equal(
                    $"team.{table}: {rows} own, {rows} other",
                    $"team.{table}: {await superuser.ScalarAsync<string>(string.Format(Counted, table), Cancel, ("a", a.Team))}"
                );
                Assert.Equal($"team.{table}: {rows} own, 0 other", $"team.{table}: {seen}");
            }
        }

        var noDevice = await Assert.ThrowsAsync<PostgresException>(() => World.AsServerAsync(
            cluster, a.Hash, connection => connection.ScalarAsync<string>(string.Format(Counted, "device"), Cancel, ("a", a.Team)), Cancel));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, noDevice.SqlState);
        await using var readers = cluster.As(TestCluster.Reader, errorDetail: true);
        await using var reader = await readers.OpenConnectionAsync(Cancel);
        await World.EnterAsReaderAsync(reader, a.Team, Cancel);
        foreach (var table in tables.Where(table => table is not ("device" or "device_upload")))
        {
            var own = table == "audit_outbox" ? 3 : 1;
            var seen = await World.AsReaderAsync(
                reader,
                connection => connection.ScalarAsync<string>(string.Format(Counted, table), Cancel, ("a", a.Team)),
                Cancel
            );
            Assert.Equal($"team.{table}: {own} own, 0 other", $"team.{table}: {seen}");
        }
        foreach (var table in new[] { "device", "device_upload" })
        {
            var denied = await Assert.ThrowsAsync<PostgresException>(() => World.AsReaderAsync(
                reader, connection => connection.ScalarAsync<string>(string.Format(Counted, table), Cancel, ("a", a.Team)), Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
    }

    [Fact]
    public async Task AReleaseDropsAFunctionTheListNoLongerNamesAndReplacesOneWhoseBodyDiffers()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            set role {Roles.GuardOwner};
            create function guard.touch(which uuid, at timestamptz) returns void language plpgsql volatile security definer
                set search_path = pg_catalog, pg_temp as $$ begin end $$;
            create or replace function guard.stamp() returns text language plpgsql stable security invoker
                set search_path = pg_catalog, pg_temp as $$ begin return to_char(now(), 'YYYYMMDDHH24MISSUS') || '|'; end $$;
            reset role;
            update {Migrator.PolicyTable} set hash = 'an earlier script';
            """,
            Cancel
        );

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);
        Assert.Equal(2L, await look.ScalarAsync<long>("select count(*) from pg_proc where proname = 'touch'", Cancel));

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                "guard_owner has no function but the listed ones: drop function guard.touch(which uuid, at timestamp with time zone)",
                $"the function guard.stamp is as written: {Function.All.Single(function => function.Name == "stamp").Create}",
                "The policy script made 2 change(s).",
                "The catalog test passed.",
                $"The database is at version {MigrationFile.Shipped().Count}, as the files are.",
            ],
            lines
        );
        Assert.Equal(
            "touch(which uuid)",
            await look.ScalarAsync<string>(
                "select string_agg(proname || '(' || pg_get_function_arguments(oid) || ')', ', ') from pg_proc where proname = 'touch'",
                Cancel
            )
        );
        Assert.Equal(Policies.Hash(Script), await look.ScalarAsync<string>($"select hash from {Migrator.PolicyTable}", Cancel));
        await NothingToChange();
    }

    [Fact]
    public async Task AReleaseThatWouldDropAFunctionThePoliciesCallFailsAndChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop function guard.team_id() cascade;
            set role {Roles.GuardOwner};
            create function guard.team_id() returns text language sql stable security definer
                set search_path = pg_catalog, pg_temp as $$ select null::text $$;
            reset role;
            create policy team_p on team.person for all to team_role
                using (team_id::text = (select guard.team_id())) with check (team_id::text = (select guard.team_id()));
            update {Migrator.PolicyTable} set hash = 'an earlier script';
            """,
            Cancel
        );
        Assert.True((await RunGuard()).Passed);

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.StartsWith(
            "Refused (2BP01 cannot drop function guard.team_id() because other objects depend on it",
            failure.Message
        );
        Assert.Contains("policy team_p on table team.person depends on function guard.team_id()", failure.Message);
        Assert.EndsWith(
            "while putting right \"the function guard.team_id is as written\": drop function guard.team_id(). Nothing is changed.",
            failure.Message
        );
        Assert.Equal(
            "text; an earlier script; team_p on team.person",
            await look.ScalarAsync<string>(
                $"""
                select concat_ws('; ',
                    (select pg_get_function_result(p.oid) from pg_proc p where p.proname = 'team_id'),
                    (select hash from {Migrator.PolicyTable}),
                    (select string_agg('team_p on ' || polrelid::regclass::text, ', ' order by 1) from pg_policy where polname = 'team_p'))
                """,
                Cancel
            )
        );
    }

    [Fact]
    public async Task TheGuardReadsThePoliciesTheSameWhateverTheSearchPath()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                $"""
                alter database {TestCluster.Database} set search_path = team, guard, public;
                grant pg_read_all_data to {TestCluster.Admin};
                """,
                Cancel
            );
        }

        var (passed, lines) = await RunGuard();

        Assert.True(passed);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], lines);
    }

    [Fact]
    public async Task AGuardWhoseScriptDoesNotSettleChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            $"""
            create domain team.key as uuid;
            create table team.keyed (team_id team.key not null references team.team (team_id) on delete cascade,
                id uuid not null, primary key (team_id, id));
            alter table team.keyed owner to {Roles.Migrator};
            """,
            Cancel
        );

        var failure = await Assert.ThrowsAsync<GuardException>(() => RunGuard());

        Assert.StartsWith(
            "The policy script does not settle. After it ran, \"every team table has the policy team_p, as written\" "
                + "still asks for: drop policy team_p on team.keyed; create policy team_p on team.keyed ",
            failure.Message
        );
        Assert.EndsWith("Nothing is changed.", failure.Message);
        Assert.Equal(
            "row-level security f, policies 0, statistics the default",
            await hand.ScalarAsync<string>(
                """
                select format('row-level security %s, policies %s, statistics %s', c.relrowsecurity,
                    (select count(*) from pg_policy p where p.polrelid = c.oid),
                    (select coalesce(string_agg(distinct a.attstattarget::text, ','), 'the default')
                        from pg_attribute a where a.attrelid = c.oid and a.attnum > 0))
                from pg_class c where c.oid = 'team.keyed'::regclass
                """,
                Cancel
            )
        );
    }

    [Fact]
    public async Task AnIndexOnAnExpressionGathersNoStatistics()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var shipped = MigrationFile.Shipped();
        MigrationFile[] files =
        [
            .. shipped,
            new MigrationFile(shipped.Count + 1, "index", "create index person_name_lower on team.person (team_id, lower(name));"),
        ];
        const string Said =
            "no statistics are gathered on an expression of a team table's index: "
            + "alter index team.person_name_lower alter column 2 set statistics 0";

        var lines = await Migrate(files);

        Assert.Equal(
            [
                $"Applying {files[^1].Version:0000}_index.",
                Said,
                "The policy script made 1 change(s).",
                "The catalog test passed.",
                $"The database is at version {files.Length}.",
            ],
            lines
        );
        await using var look = cluster.AsSuperuser();
        await look.RunAsync("analyze team.person", Cancel);
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>(
                "select count(*) from pg_statistic where starelid in ('team.person'::regclass, 'team.person_name_lower'::regclass)",
                Cancel
            )
        );

        await look.RunAsync("alter index team.person_name_lower alter column 2 set statistics 100", Cancel);
        await look.RunAsync("analyze team.person", Cancel);
        Assert.NotEqual(
            0L,
            await look.ScalarAsync<long>("select count(*) from pg_statistic where starelid = 'team.person_name_lower'::regclass", Cancel)
        );

        var (passed, put) = await RunGuard();

        Assert.False(passed);
        Assert.Equal(Said, put[0]);
        Assert.StartsWith($"{PutBack}1 change(s)", put[^1]);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], (await RunGuard()).Lines);
        Assert.Equal(
            [
                "The grants and policies are as the policy script says.",
                "The catalog test passed.",
                $"The database is at version {files.Length}, as the files are.",
            ],
            await Migrate(files)
        );
    }

    [Fact]
    public async Task AListedFunctionMadeAgainByAnotherRoleFailsTheGuardWithTheRefusal()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                drop function guard.touch(uuid);
                create function guard.touch(which uuid) returns void language plpgsql volatile security definer
                    set search_path = pg_catalog, pg_temp as $$ begin end $$;
                """,
                Cancel
            );
        }

        var failure = await Assert.ThrowsAsync<GuardException>(() => RunGuard());

        Assert.StartsWith(
            "Refused (42501 must be owner of function touch) while putting right \"the function guard.touch is as written\": create or replace function guard.touch(",
            failure.Message
        );
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            await cluster.SuperuserAsync(Cancel),
            await look.ScalarAsync<string>("select pg_get_userbyid(proowner)::text from pg_proc where proname = 'touch'", Cancel)
        );
    }
}
