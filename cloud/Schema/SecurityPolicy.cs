namespace InfernoCloud.Schema;

/// <summary>A write to a table, classified by the mutation and its target columns. A kind names
/// the recovery ledger event. The SQL condition, if given, distinguishes a
/// critical transition from an update that does not change rights.</summary>
public sealed record SecurityMutation(
    string Schema,
    string Table,
    string Operation,
    string[] Columns,
    string? EventKind,
    SecurityFields? Fields,
    string? Condition
);

/// <summary>The IDs and categorical values retained in a security event. These expressions
/// refer to the trigger's NEW and OLD rows and must contain no secret or personal data.</summary>
public sealed record SecurityFields(
    string? AccountId = null,
    string? TeamId = null,
    string? TargetId = null,
    string? Role = null,
    string? PriorRole = null,
    string? State = null
);

/// <summary>
/// The recovery classification of application writes. A write with an event kind requires
/// independent protection. All other entries explicitly describe ordinary writes, including
/// transient state that recovery closes. The grant check holds every writable application
/// column to this declaration (INSERT is classified per table).
/// </summary>
public static class SecurityPolicy
{
    private const string Account = Roles.AccountSchema;
    private const string Team = Roles.TeamSchema;
    private const string Operator = Roles.OperatorSchema;

    private static readonly SecurityFields AccountFields = new(AccountId: "coalesce(new.id, old.id)");

    private static readonly SecurityFields Credential =
        new(AccountId: "coalesce(new.user_id, old.user_id)", TargetId: "coalesce(new.id, old.id)");

    private static readonly SecurityFields Membership = new(
        AccountId: "coalesce(new.user_id, old.user_id)",
        TeamId: "coalesce(new.team_id, old.team_id)",
        TargetId: "coalesce(new.id, old.id)",
        Role: "new.role",
        PriorRole: "old.role",
        State: "case when coalesce(new.scoped, old.scoped) then 'scoped' else 'unscoped' end"
    );

    private static readonly SecurityFields RegistryTeam = new(TeamId: "coalesce(new.id, old.id)", State: "new.status");


    public static readonly IReadOnlyList<SecurityMutation> Writes =
    [
        Ordinary(Account, "address_change", "INSERT", []),
        Ordinary(Account, "address_change", "UPDATE", ["used_at", "ended_at"]),
        Ordinary(Account, "address_change", "DELETE", []),
        Ordinary(Account, "auth_code", "INSERT", []),
        Ordinary(Account, "auth_code", "UPDATE", ["used_at"]),
        Ordinary(Account, "auth_code", "DELETE", []),
        Ordinary(Account, "credential", "INSERT", []),
        Ordinary(Account, "credential", "UPDATE", ["sign_count", "last_used_at", "label"]),
        Critical(Account, "credential", "DELETE", [], "credential-deleted", Credential),
        Ordinary(Account, "page_pass", "INSERT", []),
        Ordinary(Account, "page_pass", "DELETE", []),
        Ordinary(Account, "recovery", "INSERT", []),
        Ordinary(Account, "recovery", "UPDATE", ["used_at", "ended_at"]),
        Ordinary(Account, "recovery", "DELETE", []),
        Ordinary(Account, "sign_in", "INSERT", []),
        Ordinary(Account, "sign_in", "UPDATE", ["revoked_at"]),
        Ordinary(Account, "sign_in", "DELETE", []),
        Ordinary(Account, "sign_in_use", "INSERT", []),
        Ordinary(Account, "sign_in_use", "UPDATE", ["sign_in_id", "last_seen_at"]),
        Ordinary(Account, "sign_in_use", "DELETE", []),
        Ordinary(Account, "user_account", "INSERT", []),
        Critical(Account, "user_account", "UPDATE", ["email", "email_verified_at"], "address-changed", AccountFields),
        Critical(Account, "user_account", "DELETE", [], "account-deleted", AccountFields),
        Ordinary(Account, "user_security_event", "INSERT", []),
        Ordinary(Account, "webauthn_ceremony", "INSERT", []),
        Ordinary(Account, "webauthn_ceremony", "UPDATE", ["used_at"]),
        Ordinary(Account, "webauthn_ceremony", "DELETE", []),

        // Current operator authentication rests on IAP. The local account is created
        // from that identity, and restored operator sessions and approvals are closed.
        Ordinary(Operator, "operator_account", "INSERT", []),
        Ordinary(Operator, "operator_account", "UPDATE", ["removed_at"]),
        Ordinary(Operator, "operator_action", "INSERT", []),
        Ordinary(Operator, "operator_action", "UPDATE", ["approved_at", "approved_with", "iap_approved_at", "execution", "started_at", "outcome", "ended_at"]),
        Ordinary(Operator, "operator_action", "DELETE", []),
        Ordinary(Operator, "operator_action_address", "INSERT", []),
        Ordinary(Operator, "operator_action_address", "DELETE", []),
        Ordinary(Operator, "raw_scan", "INSERT", []),
        Ordinary(Operator, "raw_scan", "UPDATE", ["one", "page", "last_team", "last_file"]),
        Ordinary(Operator, "operator_ceremony", "INSERT", []),
        Ordinary(Operator, "operator_ceremony", "UPDATE", ["used_at"]),
        Ordinary(Operator, "operator_ceremony", "DELETE", []),
        Ordinary(Operator, "operator_credential", "INSERT", []),
        Ordinary(Operator, "operator_credential", "UPDATE", ["sign_count", "last_used_at"]),
        Ordinary(Operator, "operator_credential", "DELETE", []),
        Ordinary(Operator, "operator_enrolment", "INSERT", []),
        Ordinary(Operator, "operator_enrolment", "UPDATE", ["used_at"]),
        Ordinary(Operator, "operator_enrolment", "DELETE", []),
        Ordinary(Operator, "operator_session", "INSERT", []),
        Ordinary(Operator, "operator_session", "UPDATE", ["ended_at"]),
        Ordinary(Operator, "operator_session", "DELETE", []),
        // Internal outbox bookkeeping has no further recovery event.
        Ordinary(Operator, "security_ledger", "INSERT", []),
        Ordinary(Operator, "support_entry", "INSERT", []),
        Ordinary(Operator, "support_entry", "DELETE", []),
        Ordinary(Operator, "support_person", "INSERT", []),
        Critical(Operator, "support_person", "UPDATE", ["removed_at"], "support-person-removed", Credential, "new.removed_at is not null and old.removed_at is null"),
        Ordinary(Operator, "team", "INSERT", []),
        Critical(Operator, "team", "UPDATE", ["status", "purge_after"], "team-changed", RegistryTeam),
        Ordinary(Operator, "team", "UPDATE", ["deleted_at", "deleted_by"]),

        Ordinary(Team, "audit_outbox", "INSERT", []),
        Ordinary(Team, "audit_outbox", "DELETE", []),
        Ordinary(Team, "entered_stamp", "INSERT", []),
        Ordinary(Team, "entered_stamp", "UPDATE", ["team_id", "id", "kind", "row_key", "digest", "data_version", "changed_at"]),
        Ordinary(Team, "car", "INSERT", []),
        Ordinary(Team, "car", "DELETE", []),
        Ordinary(Team, "car", "UPDATE", ["name", "manufacturer", "model", "model_year", "chassis_number", "retired_at", "deleted_at", "row_version", "received_at"]),
        Ordinary(Team, "event", "INSERT", []),
        Ordinary(Team, "event", "UPDATE", ["id", "name", "kind", "time_zone", "venue", "starts_on", "ends_on", "deleted_at", "row_version", "source", "received_at"]),
        Ordinary(Team, "event", "DELETE", []),
        Ordinary(Team, "race_receipt", "INSERT", []),
        Ordinary(Team, "race_receipt", "UPDATE", ["id", "membership_id", "author", "subject", "kind", "digest", "status", "client_at", "client_clock_offset_ms", "received_at", "data_version"]),
        Ordinary(Team, "race_receipt", "DELETE", []),
        Ordinary(Team, "race_scope", "INSERT", []),
        Ordinary(Team, "race_scope", "UPDATE", ["id", "member_id", "car_id", "event_id", "expires_at"]),
        Ordinary(Team, "race_scope", "DELETE", []),
        Ordinary(Team, "session", "INSERT", []),
        Ordinary(Team, "session", "UPDATE", ["id", "event_id", "name", "kind", "ord", "venue_day", "track_condition", "planned_start", "planned_end", "actual_start", "actual_end", "deleted_at", "row_version", "source", "received_at", "plans"]),
        Ordinary(Team, "session", "DELETE", []),
        Ordinary(Team, "stint", "INSERT", []),
        Ordinary(Team, "stint", "UPDATE", ["id", "session_id", "ord", "state", "car_id", "driver_id", "planned_start", "planned_end", "pit_out_at", "pit_in_at", "track_condition", "deleted_at", "row_version", "source", "received_at", "setup_version_id"]),
        Ordinary(Team, "stint", "DELETE", []),
        Ordinary(Team, "device", "INSERT", []),
        Ordinary(Team, "device", "UPDATE", ["last_seen_at", "revoked_at"]),
        Ordinary(Team, "device_upload", "INSERT", []),
        Ordinary(Team, "device_upload", "UPDATE", ["state", "session_url", "retain_until", "cancel_tried_at"]),
        Ordinary(Team, "device_upload", "DELETE", []),
        Ordinary(Team, "invitation", "INSERT", []),
        Ordinary(Team, "invitation", "UPDATE", ["email", "accepted_at", "revoked_at"]),
        Ordinary(Team, "membership", "INSERT", []),
        Critical(Team, "membership", "UPDATE", ["role", "scoped", "ends_at", "by_operator"], "membership-changed", Membership),
        Ordinary(Team, "membership", "UPDATE", ["guardian_consent_at", "guardian_consent_by"]),
        Critical(Team, "membership", "DELETE", [], "membership-deleted", Membership),
        Ordinary(Team, "person", "INSERT", []),
        Ordinary(Team, "person", "UPDATE", ["id", "name", "removed_at", "created_at", "support_person_id", "row_version"]),
        Ordinary(Team, "person", "DELETE", []),
        Ordinary(Team, "raw_file", "INSERT", []),
        Ordinary(Team, "raw_file", "UPDATE", ["name", "state", "session_url", "stored_at", "deleted_at", "import_state", "import_reason", "import_at", "retain_until", "cancel_tried_at", "import_token", "import_attempts", "dispatched_at", "parsed_at", "loaded_at"]),
        Ordinary(Team, "raw_file", "DELETE", []),
        Ordinary(Team, "raw_purge", "INSERT", []),
        Ordinary(Team, "raw_purge", "DELETE", []),
        Ordinary(Team, "setup_template", "INSERT", []),
        Ordinary(Team, "setup_field", "INSERT", []),
        Ordinary(Team, "measurement_template", "INSERT", []),
        Ordinary(Team, "measurement_field", "INSERT", []),
        Ordinary(Team, "setup_version", "INSERT", []),
        Ordinary(Team, "setup_value", "INSERT", []),
        Ordinary(Team, "note", "INSERT", []),
        Ordinary(Team, "note", "DELETE", []),
        Ordinary(Team, "measurement_group", "INSERT", []),
        Ordinary(Team, "measurement", "INSERT", []),
        Ordinary(Team, "note", "UPDATE", ["body", "deleted_at", "row_version", "client_at", "client_clock_offset_ms", "entered_by", "received_at"]),
        Ordinary(Team, "logger", "INSERT", []),
        Ordinary(Team, "channel_profile", "INSERT", []),
        Ordinary(Team, "channel_profile_version", "INSERT", []),
        Ordinary(Team, "channel_preference", "INSERT", []),
        Ordinary(Team, "car_profile", "INSERT", []),
        Ordinary(Team, "recording_mapping", "INSERT", []),
        Ordinary(Team, "recording_channel_override", "INSERT", []),
        Ordinary(Team, "recording_clock_correction", "INSERT", []),
        Ordinary(Team, "stint_logger", "INSERT", []),
        Ordinary(Team, "pit_period", "INSERT", []),
        Ordinary(Team, "pit_fragment", "INSERT", []),
        Ordinary(Team, "pit_review", "INSERT", []),
        Ordinary(Team, "pit_approval", "INSERT", []),
        Ordinary(Team, "recording", "INSERT", []),
        Ordinary(Team, "recording", "UPDATE", ["removed_at", "replay_batch", "replay_at", "replay_done"]),
        Ordinary(Team, "recording", "DELETE", []),
        Ordinary(Team, "recording_source", "INSERT", []),
        Ordinary(Team, "recording_source", "DELETE", []),
        Ordinary(Team, "team", "INSERT", []),
        Ordinary(Team, "team", "UPDATE", ["raw_upload_lock", "data_version"]),
    ];

    public static IReadOnlyList<SecurityMutation> Mutations { get; } = [.. Writes.Where(write => write.EventKind is not null)];

    public static IReadOnlySet<string> CriticalEventKinds { get; } = Mutations.Select(write => write.EventKind!).ToHashSet(StringComparer.Ordinal);

    private static SecurityMutation Ordinary(string schema, string table, string operation, string[] columns) =>
        new(schema, table, operation, columns, null, null, null);

    private static SecurityMutation Critical(
        string schema,
        string table,
        string operation,
        string[] columns,
        string kind,
        SecurityFields fields,
        string? condition = null
    ) => new(schema, table, operation, columns, kind, fields, condition);
}
