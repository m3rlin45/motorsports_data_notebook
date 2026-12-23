namespace InfernoCloud.Schema;

/// <summary>A write to a table, classified by the mutation and its target columns. A kind names
/// the independent recovery ledger event. The SQL condition, if given, distinguishes a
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
/// transient state that recovery closes. The grant check holds each writable application
/// column to this declaration, and the statement check uses PostgreSQL's own planning and
/// privilege checks to detect the mutations a statement can perform.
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

    private static readonly SecurityFields Invitation = new(TeamId: "coalesce(new.team_id, old.team_id)", TargetId: "coalesce(new.id, old.id)");

    private static readonly SecurityFields OperatorAction = new(TeamId: "new.team_id", TargetId: "new.id", State: "'ended'");

    public static readonly IReadOnlyList<SecurityMutation> Writes =
    [
        Ordinary(Account, "address_change", "INSERT", ["id", "user_id", "new_email", "token_hash", "created_at", "expires_at", "used_at", "ended_at"]),
        Ordinary(Account, "address_change", "UPDATE", ["used_at", "ended_at"]),
        Ordinary(Account, "address_change", "DELETE", []),
        Ordinary(Account, "auth_code", "INSERT", ["id", "user_id", "team_id", "client", "code_hash", "pkce_challenge", "created_at", "expires_at", "used_at", "view_hash"]),
        Ordinary(Account, "auth_code", "UPDATE", ["used_at"]),
        Ordinary(Account, "auth_code", "DELETE", []),
        Critical(Account, "credential", "INSERT", ["id", "user_id", "place", "credential_id", "public_key", "sign_count", "is_backup_eligible", "transports", "created_at", "last_used_at", "label"], "credential-created", Credential),
        Ordinary(Account, "credential", "UPDATE", ["sign_count", "last_used_at", "label"]),
        Critical(Account, "credential", "DELETE", [], "credential-deleted", Credential),
        Ordinary(Account, "page_pass", "INSERT", ["id", "user_id", "team_id", "pass_hash", "created_at", "expires_at"]),
        Ordinary(Account, "page_pass", "DELETE", []),
        Ordinary(Account, "recovery", "INSERT", ["id", "user_id", "token_hash", "created_at", "expires_at", "used_at", "ended_at"]),
        Ordinary(Account, "recovery", "UPDATE", ["used_at", "ended_at"]),
        Ordinary(Account, "recovery", "DELETE", []),
        Ordinary(Account, "sign_in", "INSERT", ["id", "user_id", "team_id", "kind", "credential_hash", "device_name", "asserted_at", "created_at", "expires_at", "revoked_at", "view_hash", "view_binding_hash"]),
        Ordinary(Account, "sign_in", "UPDATE", ["revoked_at"]),
        Ordinary(Account, "sign_in", "DELETE", []),
        Ordinary(Account, "sign_in_use", "INSERT", ["sign_in_id", "last_seen_at"]),
        Ordinary(Account, "sign_in_use", "UPDATE", ["sign_in_id", "last_seen_at"]),
        Ordinary(Account, "sign_in_use", "DELETE", []),
        Critical(Account, "user_account", "INSERT", ["id", "email", "email_verified_at", "name", "created_at", "birth_date", "country", "is_test"], "account-created", AccountFields),
        Critical(Account, "user_account", "UPDATE", ["email", "email_verified_at"], "address-changed", AccountFields),
        Critical(Account, "user_account", "DELETE", [], "account-deleted", AccountFields),
        Ordinary(Account, "user_security_event", "INSERT", ["id", "user_id", "kind", "at", "detail"]),
        Ordinary(Account, "webauthn_ceremony", "INSERT", ["id", "kind", "state", "team_id", "invitation_id", "created_at", "expires_at", "used_at", "recovery_id", "user_id"]),
        Ordinary(Account, "webauthn_ceremony", "UPDATE", ["used_at"]),
        Ordinary(Account, "webauthn_ceremony", "DELETE", []),

        // Current operator authentication rests on IAP. The local account is created
        // from that identity, and restored operator sessions and approvals are closed.
        Ordinary(Operator, "operator_account", "INSERT", ["id", "name", "created_at", "removed_at", "iap_subject"]),
        Ordinary(Operator, "operator_account", "UPDATE", ["removed_at"]),
        Ordinary(Operator, "operator_action", "INSERT", ["id", "operator_id", "session_id", "kind", "team_id", "support_person_id", "name", "reason", "hours", "state", "confirmation_hash"]),
        Ordinary(Operator, "operator_action", "UPDATE", ["approved_at", "approved_with", "iap_approved_at", "execution", "started_at", "outcome"]),
        Critical(Operator, "operator_action", "UPDATE", ["ended_at"], "operator-action-ended", OperatorAction, "old.ended_at is null and new.ended_at is not null"),
        Ordinary(Operator, "operator_action", "DELETE", []),
        Ordinary(Operator, "operator_action_address", "INSERT", ["action_id", "email", "owner_name"]),
        Ordinary(Operator, "operator_action_address", "DELETE", []),
        Ordinary(Operator, "raw_scan", "INSERT", ["one", "page", "last_team", "last_file"]),
        Ordinary(Operator, "raw_scan", "UPDATE", ["one", "page", "last_team", "last_file"]),
        Ordinary(Operator, "operator_ceremony", "INSERT", ["id", "kind", "state", "operator_id", "enrolment_id", "session_id", "approval_id", "created_at", "expires_at", "used_at"]),
        Ordinary(Operator, "operator_ceremony", "UPDATE", ["used_at"]),
        Ordinary(Operator, "operator_ceremony", "DELETE", []),
        Ordinary(Operator, "operator_credential", "INSERT", ["id", "operator_id", "place", "credential_id", "public_key", "sign_count", "is_backup_eligible", "transports", "created_at", "last_used_at"]),
        Ordinary(Operator, "operator_credential", "UPDATE", ["sign_count", "last_used_at"]),
        Ordinary(Operator, "operator_credential", "DELETE", []),
        Ordinary(Operator, "operator_enrolment", "INSERT", ["id", "operator_id", "token_hash", "replaces_keys", "created_at", "expires_at", "used_at"]),
        Ordinary(Operator, "operator_enrolment", "UPDATE", ["used_at"]),
        Ordinary(Operator, "operator_enrolment", "DELETE", []),
        Ordinary(Operator, "operator_session", "INSERT", ["id", "operator_id", "token_hash", "created_at", "expires_at", "ended_at", "is_iap"]),
        Ordinary(Operator, "operator_session", "UPDATE", ["ended_at"]),
        Ordinary(Operator, "operator_session", "DELETE", []),
        // Internal outbox bookkeeping has no further recovery event.
        Ordinary(Operator, "security_ledger", "INSERT", ["transaction_id", "kind", "account_id", "team_id", "target_id", "role", "prior_role", "state"]),
        Ordinary(Operator, "security_ledger", "UPDATE", ["copied_at", "protected_at"]),
        Ordinary(Operator, "support_entry", "INSERT", ["id", "team_id", "reason", "login", "entered_at", "ends_at"]),
        Ordinary(Operator, "support_entry", "DELETE", []),
        Critical(Operator, "support_person", "INSERT", ["id", "user_id", "name", "added_at", "removed_at"], "support-person-created", Credential),
        Critical(Operator, "support_person", "UPDATE", ["removed_at"], "support-person-removed", Credential, "new.removed_at is not null and old.removed_at is null"),
        Critical(Operator, "team", "INSERT", ["id", "name", "status", "status_reason", "created_at", "deleted_at", "purge_after", "deleted_by", "is_test"], "team-changed", RegistryTeam),
        Critical(Operator, "team", "UPDATE", ["status", "purge_after"], "team-changed", RegistryTeam),
        Ordinary(Operator, "team", "UPDATE", ["deleted_at", "deleted_by"]),

        Ordinary(Team, "audit_outbox", "INSERT", ["team_id", "id", "actor_id", "actor_kind", "action", "target_id", "target_kind", "detail"]),
        Ordinary(Team, "audit_outbox", "DELETE", []),
        Ordinary(Team, "device", "INSERT", ["team_id", "id", "membership_id", "token_hash", "name", "created_at", "last_seen_at", "revoked_at"]),
        Ordinary(Team, "device", "UPDATE", ["last_seen_at", "revoked_at"]),
        Ordinary(Team, "device_upload", "INSERT", ["team_id", "id", "device_id", "sha256", "size", "name", "modified_ms", "created_at", "expires_at", "state", "session_url"]),
        Ordinary(Team, "device_upload", "UPDATE", ["state", "session_url"]),
        Ordinary(Team, "device_upload", "DELETE", []),
        Critical(Team, "invitation", "INSERT", ["team_id", "id", "email", "role", "person_id", "token_hash", "created_at", "expires_at", "accepted_at", "invited_by", "revoked_at", "scoped", "guardian_consent_at"], "invitation-created", Invitation),
        Ordinary(Team, "invitation", "UPDATE", ["email", "accepted_at"]),
        Critical(Team, "invitation", "UPDATE", ["revoked_at"], "invitation-revoked", Invitation, "new.revoked_at is not null and old.revoked_at is null"),
        Critical(Team, "membership", "INSERT", ["team_id", "id", "person_id", "user_id", "role", "scoped", "created_at", "ends_at", "support_reason", "by_operator", "guardian_consent_at", "guardian_consent_by"], "membership-created", Membership),
        Critical(Team, "membership", "UPDATE", ["role", "scoped", "ends_at", "by_operator"], "membership-changed", Membership),
        Ordinary(Team, "membership", "UPDATE", ["guardian_consent_at", "guardian_consent_by"]),
        Critical(Team, "membership", "DELETE", [], "membership-deleted", Membership),
        Ordinary(Team, "person", "INSERT", ["team_id", "id", "name", "removed_at", "created_at", "support_person_id"]),
        Ordinary(Team, "person", "UPDATE", ["id", "name", "removed_at", "created_at", "support_person_id"]),
        Ordinary(Team, "person", "DELETE", []),
        Ordinary(Team, "raw_file", "INSERT", ["team_id", "id", "sha256", "size", "name", "modified_ms", "person_id", "created_at", "expires_at", "state", "session_url", "stored_at", "device_id", "deleted_at"]),
        Ordinary(Team, "raw_file", "UPDATE", ["state", "session_url", "stored_at", "deleted_at"]),
        Ordinary(Team, "raw_file", "DELETE", []),
        Ordinary(Team, "raw_purge", "INSERT", ["team_id", "id", "sha256"]),
        Ordinary(Team, "raw_purge", "DELETE", []),
        Ordinary(Team, "team", "INSERT", ["team_id", "raw_upload_lock"]),
        Ordinary(Team, "team", "UPDATE", ["raw_upload_lock"]),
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
