using InfernoCloud.Data;

namespace InfernoCloud.Schema;

/// <summary>A policy of row-level security on a team table, as the policy script writes it.</summary>
public sealed record TablePolicy(string Table, string Name, string Command, string Role, string? Using, string? Check, LaterColumns? Later = null, string? WithTable = null);

public sealed record LaterColumns(int File, params string[] Names);

public sealed record TableGrant(string Schema, string Table, string Role, string Privilege, string? Columns = null, string? WithTable = null);

/// <summary>
/// The policy script (#443 K10.2): every grant, policy, function and trigger, in one place. A
/// migration file never writes one, so a new table gets all of it with no line written by hand.
/// </summary>
/// <remarks>
/// <para>
/// It runs inside the <c>migrate</c> step's transaction, before the files and again after them
/// (<see cref="Migrator"/>), as the role that owns each thing, and changes only what differs.
/// Before the files of a new database it finds no table, and every rule answers nothing for a
/// table that is not there. The <c>guard</c> step runs it too when the database has recorded this
/// very script: what it finds to change then was changed by hand (<see cref="Guard"/>).
/// </para>
/// <para>
/// It gives and puts back. It takes away two kinds of thing: a function of ours that is not on
/// its list, since a release that changes a function's arguments leaves the old one behind; and a
/// right on a whole table or a column that an earlier release gave and this one has withdrawn, by
/// name (<see cref="Withdrawn"/>). A grant, a policy or a trigger that is on no list is the catalog
/// test's to find (<see cref="Catalog"/>), and fails the deploy: it is never taken away silently.
/// </para>
/// </remarks>
public static class Policies
{
    public const string Every = "*";

    public const string Written = "+";

    public const string Open = "=";

    public const string NotTeam = "-team_id";

    public static string AllBut(string column) => "-" + column;

    public static readonly (string Schema, string Role)[] SchemaUse =
    [
        (Roles.TeamSchema, Roles.Team),
        (Roles.TeamSchema, Roles.SignIn),
        (Roles.TeamSchema, Roles.GuardOwner),
        (Roles.TeamSchema, Roles.Support),
        (Roles.TeamSchema, Roles.System),
        (Roles.AccountSchema, Roles.SignIn),
        (Roles.AccountSchema, Roles.GuardOwner),
        (Roles.AccountSchema, Roles.System),
        (Roles.OperatorSchema, Roles.SignIn),
        (Roles.OperatorSchema, Roles.GuardOwner),
        (Roles.OperatorSchema, Roles.System),
        (Roles.OperatorSchema, Roles.Master),
        (Roles.GuardSchema, Roles.Team),
        (Roles.GuardSchema, Roles.Device),
        (Roles.GuardSchema, Roles.Worker),
        (Roles.GuardSchema, Roles.Support),
        (Roles.GuardSchema, Roles.System),
        // The tables' owner writes the policies, which name the guard's function; it is given
        // no right to run one.
        (Roles.GuardSchema, Roles.Migrator),
    ];

    public static readonly string[] Unwritten = ["entered_stamp", "team", "membership", "audit_outbox", "invitation", "raw_file", "device", "device_upload", "raw_purge", "recording", "recording_source", "car", "setup_template", "setup_field", "measurement_template", "measurement_field", "setup_version", "setup_value", "note", "measurement_group", "measurement", "logger", "channel_profile", "channel_profile_version", "channel_preference", "car_profile", "recording_mapping", "recording_channel_override", "recording_clock_correction", "stint_logger", "pit_period", "pit_fragment", "pit_review", "pit_approval"];

    public static readonly string[] Withheld = ["invitation", "raw_file", "device", "device_upload"];

    private const string OwnTeam = "team_id = (select guard.team_id())";

    private const string OwnTeamPrinted = "(team_id = ( SELECT guard.team_id() AS team_id))";

    // A linked client's team, to read and to write by.
    private const string CliReads = "team_id = (select guard.cli_team_id(false))";

    private const string CliReadsPrinted = "(team_id = ( SELECT guard.cli_team_id(false) AS cli_team_id))";

    private const string CliWrites = "team_id = (select guard.cli_team_id(true))";

    private const string CliWritesPrinted = "(team_id = ( SELECT guard.cli_team_id(true) AS cli_team_id))";

    // A linked uploader's team, and the rows an upload changes.
    private const string UploaderTeam = "team_id = (select guard.uploader_team_id())";

    private const string UploaderTeamPrinted = "(team_id = ( SELECT guard.uploader_team_id() AS uploader_team_id))";

    private const string UploaderUploading = UploaderTeam + " and " + Permissions.Uploading;

    private const string UploaderUploadingPrinted = "(" + UploaderTeamPrinted + " AND (state = 'uploading'::text))";

    private const string UploaderUndeleted = UploaderTeam + " and " + Permissions.Undeleted;

    private const string UploaderUndeletedPrinted = "(" + UploaderTeamPrinted + " AND (deleted_at IS NULL))";

    private const string SupportTeam = "team_id = (select guard.support_team_id())";

    private const string SupportTeamPrinted = "(team_id = ( SELECT guard.support_team_id() AS support_team_id))";

    // Wait 25 hours after creation before clearing a closed invitation's address. Rate limits count it for 24
    // hours, with another hour allowed for clock differences.
    private const string Closed =
        "accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours'";

    private const string ClosedPrinted =
        "((accepted_at IS NULL) AND ((revoked_at IS NOT NULL) OR (expires_at < now())) AND ((now() - created_at) > '25:00:00'::interval))";

    private const string ClosedWithAddress = Closed + " and email is not null";

    private const string ClosedWithAddressPrinted =
        "((accepted_at IS NULL) AND ((revoked_at IS NOT NULL) OR (expires_at < now())) AND ((now() - created_at) > '25:00:00'::interval) AND (email IS NOT NULL))";

    private const string Cleared = "email is null";

    private const string ClearedPrinted = "(email IS NULL)";

    private const string Aged = "now() - at > interval '180 days'";

    private const string AgedPrinted = "((now() - at) > '180 days'::interval)";

    // The job role and the web role see the positive projection through the
    // guard only. Purge already granted eight source tables to the functions' owner.
    private static readonly string[] EnteredSources = ["setup_field","setup_value","measurement_field","measurement",
        "logger","channel_profile","channel_profile_version","channel_preference","recording_mapping",
        "recording_channel_override","recording_clock_correction","pit_period","pit_fragment","pit_review","pit_approval"];

    public static readonly TablePolicy[] TablePolicies =
    [
        .. EnteredSources.Select(table=>new TablePolicy(table,"guard_p","select",Roles.GuardOwner,"true",null,WithTable:"team.entered_stamp")),
        new("entered_stamp","guard_p","all",Roles.GuardOwner,"true","true"),
        new(Every, "team_p", "all", Roles.Team, OwnTeam, OwnTeam),
        // The tables' owner is held to row-level security like anyone, so that nothing passes it
        // by being the owner; its policy sees every row, for a file that alters a table.
        new(Every, "migrator_p", "all", Roles.Migrator, "true", "true"),
        new("membership", "signin_p", "all", Roles.SignIn, "true", "true"),
        new("device", "signin_p", "all", Roles.SignIn, "true", "true"),
        new("device", "guard_p", "all", Roles.GuardOwner, "true", "true"),
        new("device_upload", "guard_p", "all", Roles.GuardOwner, "true", "true"),
        new("raw_file", "guard_p", "all", Roles.GuardOwner, "true", "true", WithTable: "team.device_upload"),
        new("raw_purge", "guard_p", "all", Roles.GuardOwner, "true", "true"),
        new("recording", "guard_p", "all", Roles.GuardOwner, "true", "true"),
        new("recording_source", "guard_p", "all", Roles.GuardOwner, "true", "true"),
        new("team", "guard_p", "all", Roles.GuardOwner, "true", "true", WithTable: "team.device_upload"),
        .. new[] { "car", "event", "session", "stint", "note", "race_receipt", "setup_version", "measurement_group", "stint_logger", "car_profile" }.Select(table => new TablePolicy(table, "guard_p", "all", Roles.GuardOwner, "true", "true", WithTable: "team.stint_logger")),
        new("membership", "guard_p", "select", Roles.GuardOwner, "true", null),
        new("person", "guard_p", "select", Roles.GuardOwner, "true", null),
        new("person", "race_purge", "update", Roles.GuardOwner, "true", "true", WithTable: "team.measurement_group"),
        new("person", "race_remove", "delete", Roles.GuardOwner, "true", null, WithTable: "team.measurement_group"),
        // An invitation is the sign-in service's alone to write too, in every team (but for the
        // address of one closed a day ago, which the job runner clears, below): make-team
        // writes the owner's, and enrolling by one accepts it.
        new("invitation", "signin_p", "all", Roles.SignIn, "true", "true"),
        // Of a team's ordinary rows the sign-in service reads people's names and nothing else,
        // and writes the person of an owner or of an invitation that names none.
        new("person", "signin_read", "select", Roles.SignIn, "true", null),
        new("person", "signin_insert", "insert", Roles.SignIn, null, "true"),
        new("team", "signin_read", "select", Roles.SignIn, "true", null),
        new("team", "signin_insert", "insert", Roles.SignIn, null, "true"),
        new("audit_outbox", "signin_insert", "insert", Roles.SignIn, null, "true"),
        // The members page shows a team's audit log to its owner and admins (#434 B9), read by the
        // sign-in service as it reads memberships, in every team: the statement binds the team
        // and holds the reader's role (SignInSql.AuditLog).
        new("audit_outbox", "signin_read", "select", Roles.SignIn, "true", null),
        new(Every, "support_p", "select", Roles.Support, SupportTeam, null),
        new("audit_outbox", "guard_insert", "insert", Roles.GuardOwner, null, "true"),
        // What a linked program's requests need, from the routes' declarations. team_p answers a program nothing, so
        // every other table, and one added later, is closed to it until a route that admits it touches the table.
        .. ProgramPolicies(Kinds.Cli, "cli", CliReads, CliWrites),
        .. ProgramPolicies(Kinds.Uploader, "uploader", UploaderTeam, UploaderTeam),
        // The job runner sees, of every team's invitations, those closed over a day ago, and
        // only clears their address, which it cannot read. Its update's policy is all that keeps
        // an open invitation's address from it: an update that names no column of the row needs
        // no right to read it, and the select policy does not apply to it.
        new("invitation", "system_read", "select", Roles.System, Closed, null, new(6, "revoked_at")),
        new("invitation", "system_clear", "update", Roles.System, ClosedWithAddress, Cleared, new(6, "revoked_at")),
        new("audit_outbox", "system_read", "select", Roles.System, Aged, null),
        new("audit_outbox", "system_delete", "delete", Roles.System, Aged, null),
    ];

    private static IEnumerable<TablePolicy> ProgramPolicies(Kinds kind, string name, string reads, string writes) =>
        from permission in Permissions.All
        where permission.Kinds.HasFlag(kind)
        from touch in permission.Touches
        where touch.For.HasFlag(kind)
        from table in touch.Tables
        group (Table: table, touch.Where, touch.Check) by touch.Does into touched
        orderby touched.Key
        from each in touched.Distinct()
        select touched.Key switch
        {
            Does.Read => new TablePolicy(each.Table, name + "_read", "select", Roles.Team, reads, null),
            Does.Insert => new(each.Table, name + "_insert", "insert", Roles.Team, null, writes),
            // A condition is on an upload's row, which 0017 completes.
            Does.Update => new(each.Table, name + "_update", "update", Roles.Team, And(writes, each.Where), And(writes, each.Check),
                each.Where is null ? null : new(17, "deleted_at")),
            // A row's lock takes an update's policy, and this one lets no row be written.
            Does.Lock => new(each.Table, name + "_lock", "update", Roles.Team, writes, "false"),
            Does.Delete => new(each.Table, name + "_delete", "delete", Roles.Team, writes, null),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), touched.Key, "No policy is written for this."),
        };

    private static string And(string team, string? condition) => condition is null ? team : $"{team} and {condition}";

    public static readonly string[] ForgetsBy = ["id", "asked_at", "approved_at", "iap_approved_at", "started_at", "ended_at"];

    public static readonly string[] ActionAsked =
    [
        "id",
        "operator_id",
        "session_id",
        "kind",
        "team_id",
        "support_person_id",
        "name",
        "reason",
        "hours",
        "state",
        "confirmation_hash",
    ];

    public static readonly TableGrant[] TableGrants =
    [
        .. EnteredSources.Select(table=>new TableGrant(Roles.TeamSchema,table,Roles.GuardOwner,"select",WithTable:"team.entered_stamp")),
        .. new[]{"select","insert","update"}.Select(operation=>new TableGrant(Roles.TeamSchema,"entered_stamp",Roles.GuardOwner,operation)),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "select"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "transaction_id"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "kind"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "account_id"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "team_id"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "target_id"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "role"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "prior_role"),
        new(Roles.OperatorSchema, "security_ledger", Roles.SignIn, "insert", "state"),
        // The web server, inside a team: it reads every team table and writes the ordinary ones,
        // never a row's team, and never reads a token's hash. The audit outbox it only adds to.
        new(Roles.TeamSchema, Open, Roles.Team, "select"),
        new(Roles.TeamSchema, "invitation", Roles.Team, "select", AllBut("token_hash")),
        // The anchor's lock column gives the web server the right to lock its own team for quota
        // reservation. Only upload state and the resumable session may change on a raw file.
        new(Roles.TeamSchema, "team", Roles.Team, "update", "raw_upload_lock"),
        new(Roles.TeamSchema, "team", Roles.Team, "update", "data_version"),
        new(Roles.TeamSchema, "raw_file", Roles.Team, "select"),
        // A web edit may mark a car. Only the purge job clears its assignments
        // and removes the car, in that order, under the team lock.
        new(Roles.TeamSchema, "car", Roles.Team, "insert"),
        .. new[] { "name", "manufacturer", "model", "model_year", "chassis_number", "retired_at", "deleted_at", "row_version", "received_at" }.Select(column => new TableGrant(Roles.TeamSchema, "car", Roles.Team, "update", column)),
        new(Roles.TeamSchema, "logger", Roles.Team, "insert"),
        new(Roles.TeamSchema, "channel_profile", Roles.Team, "insert"),
        new(Roles.TeamSchema, "channel_profile_version", Roles.Team, "insert"),
        new(Roles.TeamSchema, "channel_preference", Roles.Team, "insert"),
        new(Roles.TeamSchema, "car_profile", Roles.Team, "insert"),
        new(Roles.TeamSchema, "recording_mapping", Roles.Team, "insert"),
        new(Roles.TeamSchema, "recording_channel_override", Roles.Team, "insert"),
        new(Roles.TeamSchema, "recording_clock_correction", Roles.Team, "insert"),
        new(Roles.TeamSchema, "stint_logger", Roles.Team, "insert"),
        new(Roles.TeamSchema, "pit_period", Roles.Team, "insert"),
        new(Roles.TeamSchema, "pit_fragment", Roles.Team, "insert"),
        new(Roles.TeamSchema, "pit_review", Roles.Team, "insert"),
        new(Roles.TeamSchema, "pit_approval", Roles.Team, "insert"),
        new(Roles.TeamSchema, "setup_template", Roles.Team, "insert"),
        new(Roles.TeamSchema, "setup_field", Roles.Team, "insert"),
        new(Roles.TeamSchema, "measurement_template", Roles.Team, "insert"),
        new(Roles.TeamSchema, "measurement_field", Roles.Team, "insert"),
        new(Roles.TeamSchema, "setup_version", Roles.Team, "insert"),
        new(Roles.TeamSchema, "setup_value", Roles.Team, "insert"),
        new(Roles.TeamSchema, "note", Roles.Team, "insert"),
        new(Roles.TeamSchema, "measurement_group", Roles.Team, "insert"),
        new(Roles.TeamSchema, "measurement", Roles.Team, "insert"),
        new(Roles.TeamSchema, "note", Roles.Team, "update", "body"),
        new(Roles.TeamSchema, "note", Roles.Team, "update", "deleted_at"),
        new(Roles.TeamSchema, "note", Roles.Team, "update", "row_version"),
        new(Roles.TeamSchema, "note", Roles.Team, "update", "client_at"),
        new(Roles.TeamSchema, "note", Roles.Team, "update", "client_clock_offset_ms"),
        new(Roles.TeamSchema, "note", Roles.Team, "update", "entered_by"),
        new(Roles.TeamSchema, "note", Roles.Team, "update", "received_at"),
        new(Roles.TeamSchema, "raw_file", Roles.Team, "insert"),
        new(Roles.TeamSchema, "raw_file", Roles.Team, "delete"),
        new(Roles.TeamSchema, "raw_file", Roles.Team, "update", "state"),
        new(Roles.TeamSchema, "raw_file", Roles.Team, "update", "session_url"),
        new(Roles.TeamSchema, "raw_file", Roles.Team, "update", "stored_at"),
        new(Roles.TeamSchema, "raw_file", Roles.Team, "update", "deleted_at"),
        new(Roles.TeamSchema, "raw_purge", Roles.Team, "insert"),
        new(Roles.TeamSchema, "raw_purge", Roles.Team, "delete"),
        // The browser shares quota with the device path, but reads no pending credentials,
        // digest, device ID or name. Its SQL binds the team in the usual way.
        new(Roles.TeamSchema, "device_upload", Roles.Team, "select", "team_id"),
        new(Roles.TeamSchema, "device_upload", Roles.Team, "select", "size"),
        new(Roles.TeamSchema, "device_upload", Roles.Team, "select", "state"),
        new(Roles.TeamSchema, "device_upload", Roles.Team, "select", "expires_at"),
        new(Roles.TeamSchema, "device_upload", Roles.Team, "select", "retain_until"),
        new(Roles.TeamSchema, Written, Roles.Team, "insert"),
        new(Roles.TeamSchema, Written, Roles.Team, "delete"),
        new(Roles.TeamSchema, Written, Roles.Team, "update", NotTeam),
        new(Roles.TeamSchema, "audit_outbox", Roles.Team, "insert", AllBut("at")),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "email"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "email_verified_at"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "delete"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "update", "revoked_at"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "delete"),
        new(Roles.AccountSchema, "sign_in_use", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "sign_in_use", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "sign_in_use", Roles.SignIn, "delete"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "update", "sign_count"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "update", "last_used_at"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "update", "label"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "delete"),
        new(Roles.AccountSchema, "webauthn_ceremony", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "webauthn_ceremony", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "webauthn_ceremony", Roles.SignIn, "update", "used_at"),
        new(Roles.AccountSchema, "page_pass", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "page_pass", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "page_pass", Roles.SignIn, "delete"),
        new(Roles.AccountSchema, "auth_code", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "auth_code", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "auth_code", Roles.SignIn, "update", "used_at"),
        new(Roles.AccountSchema, "user_security_event", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "user_security_event", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "update", "used_at"),
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "update", "ended_at"),
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "update", "used_at"),
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "update", "ended_at"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "select"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "insert"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "update", "status"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "update", "deleted_at"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "update", "purge_after"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "update", "deleted_by"),
        // The support list (#434 B9): the operator's command adds to it and removes from it, and
        // a team's grant reads it; a row is never deleted.
        new(Roles.OperatorSchema, "support_person", Roles.SignIn, "select"),
        new(Roles.OperatorSchema, "support_person", Roles.SignIn, "insert"),
        new(Roles.OperatorSchema, "support_person", Roles.SignIn, "update", "removed_at"),
        new(Roles.TeamSchema, "team", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "team", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "person", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "person", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "device", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "device", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "device", Roles.SignIn, "update", "revoked_at"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "update", "role"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "update", "scoped"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "update", "guardian_consent_at"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "update", "guardian_consent_by"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "delete"),
        // make-team writes the owner's invitation; enrolling finds one by its hash, and accepts it
        // and clears its address; the members tool revokes one (#434, slice 6).
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "update", "accepted_at"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "update", "email"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "update", "revoked_at"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "insert", AllBut("at")),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "team_id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "at"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "actor_id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "actor_kind"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "action"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "target_id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "target_kind"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "select", "detail"),
        // The guard's functions run as their owner, which reads what an entry rests on and moves
        // a sign-in's last use.
        new(Roles.AccountSchema, "sign_in", Roles.GuardOwner, "select"),
        new(Roles.AccountSchema, "sign_in_use", Roles.GuardOwner, "select"),
        new(Roles.AccountSchema, "sign_in_use", Roles.GuardOwner, "update"),
        new(Roles.OperatorSchema, "team", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "device", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "device", Roles.GuardOwner, "update", "last_seen_at"),
        new(Roles.TeamSchema, "device_upload", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "device_upload", Roles.GuardOwner, "insert"),
        new(Roles.TeamSchema, "device_upload", Roles.GuardOwner, "delete"),
        new(Roles.TeamSchema, "device_upload", Roles.GuardOwner, "update", "state"),
        new(Roles.TeamSchema, "device_upload", Roles.GuardOwner, "update", "session_url"),
        new(Roles.TeamSchema, "device_upload", Roles.GuardOwner, "update", "retain_until"),
        new(Roles.TeamSchema, "device_upload", Roles.GuardOwner, "update", "cancel_tried_at"),
        new(Roles.TeamSchema, "team", Roles.GuardOwner, "select", "team_id", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "team", Roles.GuardOwner, "update", "raw_upload_lock", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "select", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "insert", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "delete", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "state", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "session_url", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "retain_until", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "cancel_tried_at", WithTable: "team.device_upload"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "import_state", WithTable: "team.recording"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "import_reason", WithTable: "team.recording"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "import_at", WithTable: "team.recording"),
        new(Roles.TeamSchema, "recording", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "recording", Roles.GuardOwner, "insert"),
        new(Roles.TeamSchema, "recording", Roles.GuardOwner, "delete"),
        new(Roles.TeamSchema, "recording", Roles.GuardOwner, "update", "removed_at"),
        new(Roles.TeamSchema, "recording_source", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "recording_source", Roles.GuardOwner, "insert"),
        new(Roles.TeamSchema, "recording_source", Roles.GuardOwner, "delete"),
        new(Roles.TeamSchema, "raw_purge", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "raw_purge", Roles.GuardOwner, "insert"),
        new(Roles.TeamSchema, "team", Roles.GuardOwner, "select", "data_version", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "team", Roles.GuardOwner, "update", "data_version", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "person", Roles.GuardOwner, "update", "name", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "person", Roles.GuardOwner, "update", "row_version", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "person", Roles.GuardOwner, "delete", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "raw_file", Roles.GuardOwner, "update", "name", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "race_receipt", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "race_receipt", Roles.GuardOwner, "insert", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "stint_logger", Roles.GuardOwner, "select", WithTable: "team.stint_logger"),
        new(Roles.TeamSchema, "car_profile", Roles.GuardOwner, "select", WithTable: "team.stint_logger"),
        new(Roles.TeamSchema, "setup_version", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "measurement_group", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "car", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "car", Roles.GuardOwner, "update", "deleted_at", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "car", Roles.GuardOwner, "delete", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "event", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "event", Roles.GuardOwner, "update", "deleted_at", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "event", Roles.GuardOwner, "delete", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "stint", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "stint", Roles.GuardOwner, "update", "driver_id", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "stint", Roles.GuardOwner, "update", "car_id", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "stint", Roles.GuardOwner, "update", "row_version", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "stint", Roles.GuardOwner, "update", "setup_version_id", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "stint", Roles.GuardOwner, "delete", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "session", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "session", Roles.GuardOwner, "update", "deleted_at", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "session", Roles.GuardOwner, "delete", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "note", Roles.GuardOwner, "select", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "note", Roles.GuardOwner, "update", "deleted_at", WithTable: "team.measurement_group"),
        new(Roles.TeamSchema, "note", Roles.GuardOwner, "delete", WithTable: "team.measurement_group"),

        new(Roles.OperatorSchema, "raw_scan", Roles.GuardOwner, "select"),
        new(Roles.OperatorSchema, "raw_scan", Roles.GuardOwner, "insert"),
        new(Roles.OperatorSchema, "raw_scan", Roles.GuardOwner, "update"),
        new(Roles.TeamSchema, "membership", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "person", Roles.GuardOwner, "select"),
        new(Roles.OperatorSchema, "support_entry", Roles.GuardOwner, "select"),
        new(Roles.OperatorSchema, "support_entry", Roles.GuardOwner, "insert"),
        new(Roles.OperatorSchema, "support_entry", Roles.GuardOwner, "delete"),
        new(Roles.TeamSchema, "audit_outbox", Roles.GuardOwner, "insert", AllBut("at")),
        new(Roles.TeamSchema, Open, Roles.Support, "select"),
        new(Roles.TeamSchema, "invitation", Roles.Support, "select", AllBut("token_hash")),
        // The resumable session is a bearer capability for writing the object.
        new(Roles.TeamSchema, "raw_file", Roles.Support, "select", AllBut("session_url")),
        new(Roles.AccountSchema, "webauthn_ceremony", Roles.System, "select", "id"),
        new(Roles.AccountSchema, "webauthn_ceremony", Roles.System, "select", "expires_at"),
        new(Roles.AccountSchema, "webauthn_ceremony", Roles.System, "select", "used_at"),
        new(Roles.AccountSchema, "webauthn_ceremony", Roles.System, "delete"),
        new(Roles.AccountSchema, "page_pass", Roles.System, "select", "id"),
        new(Roles.AccountSchema, "page_pass", Roles.System, "select", "expires_at"),
        new(Roles.AccountSchema, "page_pass", Roles.System, "delete"),
        new(Roles.AccountSchema, "auth_code", Roles.System, "select", "id"),
        new(Roles.AccountSchema, "auth_code", Roles.System, "select", "expires_at"),
        new(Roles.AccountSchema, "auth_code", Roles.System, "select", "used_at"),
        new(Roles.AccountSchema, "auth_code", Roles.System, "delete"),
        new(Roles.AccountSchema, "recovery", Roles.System, "select", "id"),
        new(Roles.AccountSchema, "recovery", Roles.System, "select", "created_at"),
        new(Roles.AccountSchema, "recovery", Roles.System, "select", "expires_at"),
        new(Roles.AccountSchema, "recovery", Roles.System, "select", "used_at"),
        new(Roles.AccountSchema, "recovery", Roles.System, "select", "ended_at"),
        new(Roles.AccountSchema, "recovery", Roles.System, "delete"),
        new(Roles.AccountSchema, "address_change", Roles.System, "select", "id"),
        new(Roles.AccountSchema, "address_change", Roles.System, "select", "created_at"),
        new(Roles.AccountSchema, "address_change", Roles.System, "select", "expires_at"),
        new(Roles.AccountSchema, "address_change", Roles.System, "select", "used_at"),
        new(Roles.AccountSchema, "address_change", Roles.System, "select", "ended_at"),
        new(Roles.AccountSchema, "address_change", Roles.System, "delete"),
        new(Roles.AccountSchema, "sign_in_use", Roles.System, "select", "sign_in_id"),
        new(Roles.AccountSchema, "sign_in_use", Roles.System, "delete"),
        new(Roles.AccountSchema, "sign_in", Roles.System, "select", "id"),
        // Its deletion of sign-ins ended over 30 days ago (#615): of a sign-in when it was revoked
        // and when it ends, which its statement tests, and the delete, which the trigger on the
        // table (sign_in_delete) holds to those rows alone. No account, team, hash or device.
        new(Roles.AccountSchema, "sign_in", Roles.System, "select", "revoked_at"),
        new(Roles.AccountSchema, "sign_in", Roles.System, "select", "expires_at"),
        new(Roles.AccountSchema, "sign_in", Roles.System, "delete"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "team_id"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "created_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "expires_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "accepted_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "revoked_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "update", "email"),
        new(Roles.OperatorSchema, "team", Roles.System, "select", "id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.System, "select", "team_id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.System, "select", "id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.System, "select", "at"),
        new(Roles.TeamSchema, "audit_outbox", Roles.System, "delete"),
        new(Roles.OperatorSchema, "operator_account", Roles.Master, "select"),
        new(Roles.OperatorSchema, "operator_account", Roles.Master, "insert"),
        new(Roles.OperatorSchema, "operator_account", Roles.Master, "update", "removed_at"),
        new(Roles.OperatorSchema, "operator_credential", Roles.Master, "select"),
        new(Roles.OperatorSchema, "operator_credential", Roles.Master, "insert"),
        new(Roles.OperatorSchema, "operator_credential", Roles.Master, "update", "sign_count"),
        new(Roles.OperatorSchema, "operator_credential", Roles.Master, "update", "last_used_at"),
        new(Roles.OperatorSchema, "operator_credential", Roles.Master, "delete"),
        new(Roles.OperatorSchema, "operator_enrolment", Roles.Master, "select"),
        new(Roles.OperatorSchema, "operator_enrolment", Roles.Master, "insert"),
        new(Roles.OperatorSchema, "operator_enrolment", Roles.Master, "update", "used_at"),
        new(Roles.OperatorSchema, "operator_session", Roles.Master, "select"),
        new(Roles.OperatorSchema, "operator_session", Roles.Master, "insert"),
        new(Roles.OperatorSchema, "operator_session", Roles.Master, "update", "ended_at"),
        new(Roles.OperatorSchema, "operator_ceremony", Roles.Master, "select"),
        new(Roles.OperatorSchema, "operator_ceremony", Roles.Master, "insert"),
        new(Roles.OperatorSchema, "operator_ceremony", Roles.Master, "update", "used_at"),
        new(Roles.OperatorSchema, "team", Roles.Master, "select"),
        // The operator's actions (#434 B9; slice 8, part C). The tool writes an action, its
        // address and its approval, and nothing of how it ended: of an action it may insert the
        // columns it asks with and update only approval columns. Approval and the command cannot
        // change any column the sentence is rendered from. It reads
        // the support list to name its people, and changes nothing there.
        .. ActionAsked.Select(column => new TableGrant(Roles.OperatorSchema, "operator_action", Roles.Master, "insert", column)),
        new(Roles.OperatorSchema, "operator_action", Roles.Master, "select"),
        new(Roles.OperatorSchema, "operator_action", Roles.Master, "update", "approved_at"),
        new(Roles.OperatorSchema, "operator_action", Roles.Master, "update", "approved_with"),
        new(Roles.OperatorSchema, "operator_action", Roles.Master, "update", "iap_approved_at"),
        new(Roles.OperatorSchema, "operator_action_address", Roles.Master, "select"),
        new(Roles.OperatorSchema, "operator_action_address", Roles.Master, "insert"),
        new(Roles.OperatorSchema, "support_person", Roles.Master, "select"),
        // The operator-action command (part C), of the sign-in service's code under its login: it
        // reads an approved action and writes how it ended, on the columns the command alone
        // writes; it may delete an action's address, never change it, so that what the operator
        // approved cannot be made to say another thing. The worker checks that the approver was
        // signed in with IAP and their operator remains live. Legacy grants keep the prior release usable.
        new(Roles.OperatorSchema, "operator_action", Roles.SignIn, "select"),
        new(Roles.OperatorSchema, "operator_action", Roles.SignIn, "update", "execution"),
        new(Roles.OperatorSchema, "operator_action", Roles.SignIn, "update", "started_at"),
        new(Roles.OperatorSchema, "operator_action", Roles.SignIn, "update", "ended_at"),
        new(Roles.OperatorSchema, "operator_action", Roles.SignIn, "update", "outcome"),
        new(Roles.OperatorSchema, "operator_action_address", Roles.SignIn, "select"),
        new(Roles.OperatorSchema, "operator_action_address", Roles.SignIn, "delete"),
        new(Roles.OperatorSchema, "operator_account", Roles.SignIn, "select", "id"),
        new(Roles.OperatorSchema, "operator_account", Roles.SignIn, "select", "removed_at"),
        new(Roles.OperatorSchema, "operator_account", Roles.SignIn, "select", "iap_subject"),
        new(Roles.OperatorSchema, "operator_credential", Roles.SignIn, "select", "id"),
        new(Roles.OperatorSchema, "operator_credential", Roles.SignIn, "select", "operator_id"),
        .. ForgetsBy.Select(column => new TableGrant(Roles.OperatorSchema, "operator_action", Roles.GuardOwner, "select", column)),
        new(Roles.OperatorSchema, "operator_action", Roles.GuardOwner, "delete"),
        new(Roles.OperatorSchema, "operator_action_address", Roles.GuardOwner, "select", "action_id"),
        new(Roles.OperatorSchema, "operator_action_address", Roles.GuardOwner, "delete"),
        new(Roles.OperatorSchema, "operator_ceremony", Roles.GuardOwner, "select", "expires_at"),
        new(Roles.OperatorSchema, "operator_ceremony", Roles.GuardOwner, "delete"),
        new(Roles.OperatorSchema, "operator_session", Roles.GuardOwner, "select", "expires_at"),
        new(Roles.OperatorSchema, "operator_session", Roles.GuardOwner, "delete"),
        new(Roles.OperatorSchema, "operator_enrolment", Roles.GuardOwner, "select", "expires_at"),
        new(Roles.OperatorSchema, "operator_enrolment", Roles.GuardOwner, "delete"),
    ];

    public static readonly TableGrant[] Withdrawn =
    [
        // A security review found that the sign-in service could change every column of an
        // account, where it writes two: the address and when it was verified (#434, slice 6).
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "birth_date"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "country"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "update"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "update"),
        new(Roles.TeamSchema, "audit_outbox", Roles.Team, "insert"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "audit_outbox", Roles.GuardOwner, "insert"),
    ];

    public static IReadOnlyList<Rule> Script() =>
        [
            .. Roles.Owners.Select(SchemaUseOf),
            .. Roles.Owners.Select(NoRightToRunByDefault),
            .. Roles.Owners.Select(NoOtherFunction),
            .. Function.All.Select(Written_),
            .. Roles.Owners.Select(NobodyRunsUnnamed),
            .. Roles.Owners.Select(MayRun),
            RowLevelSecurity("on", "enable", "relrowsecurity"),
            RowLevelSecurity("forced, the tables' owner included", "force", "relforcerowsecurity"),
            .. TablePolicies.Select(PolicyOf),
            .. Withdrawn.Select(WithdrawnOf),
            .. TableGrants.Select(GrantOf),
            NoStatistics,
            NoIndexStatistics,
            .. Trigger.All.Select(TriggerOf),
        ];

    public static string Hash(IReadOnlyList<Rule> script) => Schema.Script.Hash(script);

    private static Rule SchemaUseOf(string owner)
    {
        var use = SchemaUse.Where(use => Roles.Schemas.Single(schema => schema.Schema == use.Schema).Owner == owner).ToArray();
        return new Rule(
            $"each role that works in a schema of {owner}'s may use it",
            """
            select format('grant usage on schema %I to %I', want.schema, want.role)
            from unnest(@schemas, @roles) with ordinality as want (schema, role, position)
            join pg_namespace n on n.nspname = want.schema
            join pg_roles r on r.rolname = want.role
            where not exists (
                select from aclexplode(coalesce(n.nspacl, acldefault('n', n.nspowner))) a
                where a.grantee = r.oid and a.privilege_type = 'USAGE'
            )
            order by want.position
            """,
            ("schemas", use.Select(pair => pair.Schema).ToArray()),
            ("roles", use.Select(pair => pair.Role).ToArray())
        )
        {
            As = owner,
        };
    }

    private static Rule NoRightToRunByDefault(string owner) =>
        new(
            $"a function {owner} makes can be run by nobody until it says who",
            """
            select 'alter default privileges revoke execute on functions from public'
            where not exists (
                select from pg_default_acl d
                join pg_roles r on r.oid = d.defaclrole
                where r.rolname = @owner and d.defaclnamespace = 0 and d.defaclobjtype = 'f'
                    and not exists (select from aclexplode(d.defaclacl) a where a.grantee = 0)
            )
            """,
            ("owner", owner)
        )
        {
            As = owner,
        };

    private static Function[] Of(string owner) => [.. Function.All.Where(function => function.Owner == owner)];

    private static string[] SchemasOf(string owner) =>
        [.. Roles.Schemas.Where(schema => schema.Owner == owner).Select(schema => schema.Schema)];

    private static Rule NoOtherFunction(string owner) =>
        new(
            $"{owner} has no function but the listed ones",
            """
            select format('drop function %I.%I(%s)', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid))
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            join pg_roles o on o.oid = p.proowner
            where n.nspname = any (@schemas) and o.rolname = @owner
                and not exists (
                    select from unnest(@in, @names, @arguments) as want (schema, name, arguments)
                    where want.schema = n.nspname and want.name = p.proname
                        and want.arguments = pg_get_function_arguments(p.oid)
                )
            order by 1
            """,
            ("schemas", SchemasOf(owner)),
            ("owner", owner),
            ("in", Of(owner).Select(function => function.Schema).ToArray()),
            ("names", Of(owner).Select(function => function.Name).ToArray()),
            ("arguments", Of(owner).Select(function => function.Arguments).ToArray())
        )
        {
            As = owner,
        };

    // PostgreSQL requires a drop to change a function's return type. Policy functions keep their signatures.
    private static Rule Written_(Function function) =>
        new(
            $"the function {function.Schema}.{function.Name} is as written",
            """
            select statement
            from (
                select 1 as step, format('drop function %I.%I(%s)', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid)) as statement
                from pg_proc p
                join pg_namespace n on n.oid = p.pronamespace
                where n.nspname = @schema and p.proname = @name
                    and pg_get_function_arguments(p.oid) = @arguments
                    and pg_get_function_result(p.oid) <> @result
                union all
                select 2, @create
                where not exists (
                    select from pg_proc p
                    join pg_namespace n on n.oid = p.pronamespace
                    join pg_language l on l.oid = p.prolang
                    where n.nspname = @schema and p.proname = @name
                        and pg_get_function_arguments(p.oid) = @arguments
                        and pg_get_function_result(p.oid) = @result
                        and l.lanname = 'plpgsql'
                        and p.prosrc = @body
                        and p.prosecdef = @definer
                        and p.provolatile::text = @volatility
                        and p.proconfig = array[@config]
                )
            ) made
            order by step
            """,
            ("schema", function.Schema),
            ("name", function.Name),
            ("arguments", function.Arguments),
            ("result", function.Result),
            ("create", function.Create),
            ("body", function.Body),
            ("definer", function.Definer),
            ("volatility", function.Volatility == "stable" ? "s" : "v"),
            ("config", Function.Config)
        )
        {
            As = function.Owner,
        };

    private static Rule NobodyRunsUnnamed(string owner) =>
        new(
            $"nobody runs a function of {owner}'s without being named",
            """
            select format('revoke all on function %I.%I(%s) from public', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid))
            from pg_proc p
            join pg_namespace n on n.oid = p.pronamespace
            join pg_roles o on o.oid = p.proowner
            where n.nspname = any (@schemas) and o.rolname = @owner
                and exists (
                    select from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                    where a.grantee = 0 and a.grantor = p.proowner
                )
            order by 1
            """,
            ("schemas", SchemasOf(owner)),
            ("owner", owner)
        )
        {
            As = owner,
        };

    private static Rule MayRun(string owner)
    {
        var may = Of(owner).SelectMany(function => function.MayRun.Select(role => (function, role))).ToArray();
        return new Rule(
            $"each role runs the functions of {owner}'s that name it",
            """
            select format('grant execute on function %I.%I(%s) to %I', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid), r.rolname)
            from unnest(@in, @names, @arguments, @roles) with ordinality as want (schema, name, arguments, role, position)
            join pg_namespace n on n.nspname = want.schema
            join pg_proc p on p.pronamespace = n.oid and p.proname = want.name and pg_get_function_arguments(p.oid) = want.arguments
            join pg_roles r on r.rolname = want.role
            where not exists (
                select from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                where a.grantee = r.oid and a.privilege_type = 'EXECUTE'
            )
            order by want.position
            """,
            ("in", may.Select(pair => pair.function.Schema).ToArray()),
            ("names", may.Select(pair => pair.function.Name).ToArray()),
            ("arguments", may.Select(pair => pair.function.Arguments).ToArray()),
            ("roles", may.Select(pair => pair.role).ToArray())
        )
        {
            As = owner,
        };
    }

    private static Rule RowLevelSecurity(string what, string verb, string column) =>
        new(
            $"row-level security is {what} on every team table",
            $"""
            select format('alter table %I.%I {verb} row level security', n.nspname, c.relname)
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = @team and c.relkind in ('r', 'p') and not c.{column}
            order by c.relname
            """,
            ("team", Roles.TeamSchema)
        )
        {
            As = Roles.Migrator,
        };

    private static Rule PolicyOf(TablePolicy policy) =>
        new(
            policy.Table == Every
                ? $"every team table has the policy {policy.Name}, as written"
                : $"{Roles.TeamSchema}.{policy.Table} has the policy {policy.Name}, as written",
            """
            with at as (
                select c.oid, c.relname
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = @team and c.relkind in ('r', 'p') and (@table = '*' or c.relname = @table)
                    and (@with_table = '' or exists (select from pg_class required join pg_namespace ns on ns.oid = required.relnamespace where ns.nspname || '.' || required.relname = @with_table))
                    and not exists (
                        select from unnest(@columns) as need (name)
                        where not exists (
                            select from pg_attribute a where a.attrelid = c.oid and a.attname = need.name and a.attnum > 0 and not a.attisdropped
                        )
                    )
            ),
            written as (
                select p.polrelid
                from pg_policy p
                where p.polname = @name
                    and p.polpermissive
                    and p.polcmd::text = @command
                    and p.polroles = array[(select r.oid from pg_roles r where r.rolname = @role)]
                    and pg_get_expr(p.polqual, p.polrelid) is not distinct from @using_printed
                    and pg_get_expr(p.polwithcheck, p.polrelid) is not distinct from @check_printed
            )
            select statement
            from (
                select at.relname, 1 as step, format('drop policy %I on %I.%I', @name, @team, at.relname) as statement
                from at
                join pg_policy p on p.polrelid = at.oid and p.polname = @name
                where at.oid not in (select polrelid from written)
                union all
                select at.relname, 2, format('create policy %I on %I.%I for %s to %I%s%s', @name, @team, at.relname, @for, @role,
                    coalesce(' using (' || @using || ')', ''), coalesce(' with check (' || @check || ')', ''))
                from at
                where at.oid not in (select polrelid from written)
            ) made
            order by relname, step
            """,
            ("team", Roles.TeamSchema),
            ("table", policy.Table),
            ("name", policy.Name),
            ("for", policy.Command),
            ("command", CommandLetter(policy.Command)),
            ("role", policy.Role),
            ("using", (object?)policy.Using ?? DBNull.Value),
            ("check", (object?)policy.Check ?? DBNull.Value),
            ("using_printed", (object?)Printed(policy.Using) ?? DBNull.Value),
            ("check_printed", (object?)Printed(policy.Check) ?? DBNull.Value),
            ("columns", policy.Later?.Names ?? []),
            ("with_table", policy.WithTable ?? "")
        )
        {
            As = Roles.Migrator,
        };

    internal static string CommandLetter(string command) =>
        command switch
        {
            "all" => "*",
            "select" => "r",
            "insert" => "a",
            "update" => "w",
            "delete" => "d",
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, "Not a policy's command."),
        };

    private static string? Printed(string? written) =>
        written switch
        {
            null => null,
            "true" => "true",
            "false" => "false",
            OwnTeam => OwnTeamPrinted,
            CliReads => CliReadsPrinted,
            CliWrites => CliWritesPrinted,
            UploaderTeam => UploaderTeamPrinted,
            UploaderUploading => UploaderUploadingPrinted,
            UploaderUndeleted => UploaderUndeletedPrinted,
            SupportTeam => SupportTeamPrinted,
            Closed => ClosedPrinted,
            Cleared => ClearedPrinted,
            ClosedWithAddress => ClosedWithAddressPrinted,
            Aged => AgedPrinted,
            _ => throw new ArgumentOutOfRangeException(nameof(written), written, "No printed form is known for this."),
        };

    internal const string GrantIsOn = """
        (
            want.tbl = held.relname
            or (held.nspname = @team and want.tbl = '*')
            or (held.nspname = @team and want.tbl = '+' and held.relname <> all (@unwritten))
            or (held.nspname = @team and want.tbl = '=' and held.relname <> all (@withheld))
        )
        """;

    internal const string ColumnIsIn = """
        (want.cols = held.attname or (left(want.cols, 1) = '-' and held.attname <> substr(want.cols, 2)))
        """;

    private static Rule GrantOf(TableGrant grant)
    {
        var where = grant.Table switch
        {
            Every => $"every table of {grant.Schema}",
            Written => $"every table of {grant.Schema} the web server writes",
            Open => $"every table of {grant.Schema} with no column withheld",
            _ => $"{grant.Schema}.{grant.Table}",
        };
        (string, object)[] parameters =
        [
            ("schema", grant.Schema),
            ("table", grant.Table),
            ("role", grant.Role),
            ("privilege", grant.Privilege),
            ("team", Roles.TeamSchema),
            ("unwritten", Unwritten),
            ("withheld", Withheld),
            ("with_table", grant.WithTable ?? ""),
        ];
        const string Where = $"where n.nspname = @schema and c.relkind in ('r', 'p') and {GrantIsOn} and (@with_table = '' or exists (select from pg_class required join pg_namespace ns on ns.oid = required.relnamespace where ns.nspname || '.' || required.relname = @with_table))";
        return grant.Columns is null
            ? new Rule(
                $"{grant.Role} may {grant.Privilege} on {where}",
                $"""
                select format('grant %s on %I.%I to %I', @privilege, n.nspname, c.relname, r.rolname)
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                cross join lateral (select n.nspname, c.relname) as held
                cross join lateral (select @table::text as tbl) as want
                join pg_roles r on r.rolname = @role
                {Where}
                    and not exists (
                        select from aclexplode(coalesce(c.relacl, acldefault('r', c.relowner))) a
                        where a.grantee = r.oid and a.privilege_type = upper(@privilege)
                    )
                order by c.relname
                """,
                parameters
            )
            {
                As = Roles.Migrator,
            }
            : new Rule(
                grant.Columns switch
                {
                    NotTeam => $"{grant.Role} may {grant.Privilege} every column but a row's team on {where}",
                    ['-', .. var but] => $"{grant.Role} may {grant.Privilege} every column but {but} on {where}",
                    _ => $"{grant.Role} may {grant.Privilege} the column {grant.Columns} on {where}",
                },
                $"""
                select format('grant %s (%s) on %I.%I to %I', @privilege,
                    string_agg(quote_ident(a.attname), ', ' order by a.attnum), n.nspname, c.relname, r.rolname)
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
                cross join lateral (select n.nspname, c.relname, a.attname) as held
                cross join lateral (select @table::text as tbl, @columns::text as cols) as want
                join pg_roles r on r.rolname = @role
                {Where}
                    and {ColumnIsIn}
                    and not exists (
                        select from aclexplode(a.attacl) x
                        where x.grantee = r.oid and x.privilege_type = upper(@privilege)
                    )
                group by n.nspname, c.relname, r.rolname
                order by c.relname
                """,
                [.. parameters, ("columns", grant.Columns)]
            )
            {
                As = Roles.Migrator,
            };
    }

    private static Rule WithdrawnOf(TableGrant grant) =>
        grant.Columns is null ? WithdrawnOfTable(grant) : WithdrawnOfColumn(grant);

    private static Rule WithdrawnOfColumn(TableGrant grant) =>
        new(
            $"{grant.Role} may not {grant.Privilege} the column {grant.Columns} on {grant.Schema}.{grant.Table}",
            """
            select format('revoke %s (%I) on %I.%I from %I', @privilege, a.attname, n.nspname, c.relname, r.rolname)
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            join pg_attribute a on a.attrelid = c.oid and a.attname = @column and a.attnum > 0 and not a.attisdropped
            join pg_roles r on r.rolname = @role
            where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p')
                and exists (
                    select from aclexplode(a.attacl) x
                    where x.grantee = r.oid and x.privilege_type = upper(@privilege)
                )
            """,
            ("schema", grant.Schema),
            ("table", grant.Table),
            ("role", grant.Role),
            ("privilege", grant.Privilege),
            ("column", grant.Columns!)
        )
        {
            As = Roles.Migrator,
        };

    private static Rule WithdrawnOfTable(TableGrant grant) =>
        new(
            $"{grant.Role} may not {grant.Privilege} the whole of {grant.Schema}.{grant.Table}",
            """
            select format('revoke %s on %I.%I from %I', @privilege, n.nspname, c.relname, r.rolname)
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            join pg_roles r on r.rolname = @role
            where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p')
                and exists (
                    select from aclexplode(c.relacl) a
                    where a.grantee = r.oid and a.privilege_type = upper(@privilege)
                )
            """,
            ("schema", grant.Schema),
            ("table", grant.Table),
            ("role", grant.Role),
            ("privilege", grant.Privilege)
        )
        {
            As = Roles.Migrator,
        };

    private static readonly Rule NoStatistics = new(
        "no statistics are gathered on a column of a team table",
        """
        select format('alter table %I.%I alter column %I set statistics 0', n.nspname, c.relname, a.attname)
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        join pg_attribute a on a.attrelid = c.oid
        where n.nspname = @team and c.relkind in ('r', 'p')
            and a.attnum > 0 and not a.attisdropped and a.attstattarget is distinct from 0
        order by c.relname, a.attnum
        """,
        ("team", Roles.TeamSchema)
    )
    {
        As = Roles.Migrator,
    };

    private static readonly Rule NoIndexStatistics = new(
        "no statistics are gathered on an expression of a team table's index",
        """
        select format('alter index %I.%I alter column %s set statistics 0', n.nspname, x.relname, a.attnum)
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        join pg_index i on i.indrelid = c.oid
        join pg_class x on x.oid = i.indexrelid
        join pg_attribute a on a.attrelid = x.oid
        where n.nspname = @team and c.relkind in ('r', 'p')
            and a.attnum > 0 and i.indkey[a.attnum - 1] = 0 and a.attstattarget is distinct from 0
        order by c.relname, x.relname, a.attnum
        """,
        ("team", Roles.TeamSchema)
    )
    {
        As = Roles.Migrator,
    };

    private static Rule TriggerOf(Trigger trigger) =>
        new(
            $"{trigger.Schema}.{trigger.Table} has the trigger {trigger.Name}, as written",
            """
            with at as (
                select c.oid
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p')
                    and (@column = '' or exists (
                        select from pg_attribute a
                        join pg_class r on r.oid = a.attrelid
                        join pg_namespace s on s.oid = r.relnamespace
                        where s.nspname = 'operator' and r.relname = 'team' and a.attname = @column
                    ))
                    and (@requires_table = '' or exists (
                        select from pg_class required
                        join pg_namespace required_schema on required_schema.oid = required.relnamespace
                        where required_schema.nspname || '.' || required.relname = @requires_table and required.relkind in ('r', 'p')
                    ))
            ),
            written as (
                select t.tgrelid
                from pg_trigger t
                where t.tgname = @name and pg_get_triggerdef(t.oid) = @printed and t.tgenabled = 'O'
            )
            select statement
            from (
                select 1 as step, format('drop trigger %I on %I.%I', @name, @schema, @table) as statement
                from at
                join pg_trigger t on t.tgrelid = at.oid and t.tgname = @name
                where at.oid not in (select tgrelid from written)
                union all
                select 2, @create
                from at
                where at.oid not in (select tgrelid from written)
            ) made
            order by step
            """,
            ("schema", trigger.Schema),
            ("table", trigger.Table),
            ("name", trigger.Name),
            ("create", trigger.Create),
            ("printed", trigger.Printed),
            ("column", trigger.TeamColumn),
            ("requires_table", trigger.RequiresTable)
        )
        {
            As = Roles.Migrator,
        };
}
