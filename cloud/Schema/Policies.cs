namespace InfernoCloud.Schema;

/// <summary>A policy of row-level security on a table, as the policy script writes it.</summary>
/// <param name="Table">The table, of <paramref name="Schema"/>; in <c>team</c> also <see cref="Policies.Every"/> for every one.</param>
/// <param name="Name">Its name.</param>
/// <param name="Command"><c>all</c>, <c>select</c>, <c>insert</c>, <c>update</c> or <c>delete</c>.</param>
/// <param name="Role">The one role it is for.</param>
/// <param name="Using">Which rows the role sees, as written; null where the command has none.</param>
/// <param name="Check">Which rows the role may leave, as written; null where the command has none.</param>
/// <param name="Later">
/// The columns its expressions name that a file after the table's own added, and that file: a
/// table is given the policy once it has them all, as a right on a column is given once the column
/// is there. Held back past that file, it is a finding of the migration's (Migrator.cs), never a
/// policy quietly missing. Null where they are the table's from the start.
/// </param>
/// <param name="Schema">
/// The table's schema: <c>team</c>, but for the one table outside it that the policies are for
/// (<see cref="Policies.TablePolicies"/>), whose row-level security they turn on too.
/// </param>
public sealed record TablePolicy(
    string Table,
    string Name,
    string Command,
    string Role,
    string? Using,
    string? Check,
    LaterColumns? Later = null,
    string Schema = Roles.TeamSchema
);

/// <summary>Columns a policy names that a file after its table's own added (<see cref="TablePolicy.Later"/>).</summary>
/// <param name="File">The file that adds them, by its number.</param>
/// <param name="Names">The columns.</param>
public sealed record LaterColumns(int File, params string[] Names);

/// <summary>A right on a table, as the policy script gives it.</summary>
/// <param name="Schema">The table's schema.</param>
/// <param name="Table">
/// The table; in <c>team</c> also <see cref="Policies.Every"/> (every team table),
/// <see cref="Policies.Written"/> (every team table the web server writes) or
/// <see cref="Policies.Open"/> (every team table with no column withheld).
/// </param>
/// <param name="Role">The role given it.</param>
/// <param name="Privilege"><c>select</c>, <c>insert</c>, <c>update</c> or <c>delete</c>.</param>
/// <param name="Columns">
/// Null for the whole table; a column's name; or every column but one (<see cref="Policies.AllBut"/>):
/// <see cref="Policies.NotTeam"/>, so that a row cannot be moved to another team, or a column
/// withheld (<see cref="Policies.Withheld"/>).
/// </param>
public sealed record TableGrant(string Schema, string Table, string Role, string Privilege, string? Columns = null);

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
    /// <summary>In place of a table's name: every team table.</summary>
    public const string Every = "*";

    /// <summary>In place of a table's name: every team table the web server writes.</summary>
    public const string Written = "+";

    /// <summary>In place of a table's name: every team table with no column withheld (<see cref="Withheld"/>).</summary>
    public const string Open = "=";

    /// <summary>In place of a column's name: every column but <c>team_id</c>.</summary>
    public const string NotTeam = "-team_id";

    /// <summary>In place of a column's name: every column but the one named.</summary>
    public static string AllBut(string column) => "-" + column;

    /// <summary>
    /// Who may use each schema: the exact list. Using a schema lets a role name the things in it
    /// and gives it none of them.
    /// </summary>
    /// <remarks>
    /// The web server's role is given nothing on <c>account</c> or <c>operator</c> (#434 B4): it
    /// reaches a sign-in only through the guard's functions, which run as their owner.
    /// </remarks>
    public static readonly (string Schema, string Role)[] SchemaUse =
    [
        (Roles.TeamSchema, Roles.Team),
        (Roles.TeamSchema, Roles.SignIn),
        (Roles.TeamSchema, Roles.GuardOwner),
        // The support reader names the team tables and the guard's two functions of its own, and
        // nothing in account or operator: its entries are the guard's to write and read.
        (Roles.TeamSchema, Roles.Support),
        // The job runner sweeps the account tables, clears the address of a closed invitation and
        // deletes the audit entries past their 180 days in team, and reads the registry's ids in
        // operator to go through the teams one by one.
        (Roles.TeamSchema, Roles.System),
        (Roles.AccountSchema, Roles.SignIn),
        (Roles.AccountSchema, Roles.GuardOwner),
        (Roles.AccountSchema, Roles.System),
        (Roles.OperatorSchema, Roles.SignIn),
        (Roles.OperatorSchema, Roles.GuardOwner),
        (Roles.OperatorSchema, Roles.System),
        (Roles.GuardSchema, Roles.Team),
        (Roles.GuardSchema, Roles.Support),
        // The tables' owner writes the policies, which name the guard's function; it is given
        // no right to run one.
        (Roles.GuardSchema, Roles.Migrator),
    ];

    /// <summary>
    /// The team tables the web server only reads, or only adds to: what a way in rests on
    /// (#433, ruling 65), its team's anchor row, and the audit outbox. Every other team table is
    /// the web server's to write, with no line here.
    /// </summary>
    public static readonly string[] Unwritten = ["team", "membership", "audit_outbox", "invitation"];

    /// <summary>
    /// The team tables with a column that only the sign-in service reads: a token's hash, which a
    /// way in is found by (#434 B4: the server reads invitations "without the token hashes"; the
    /// support reader reads what the server reads). The web server's and the support reader's
    /// roles are given every other team table whole (<see cref="Open"/>) and these every column
    /// but that one, by a line of their own. The catalog test refuses a hash either role could
    /// read, so that a new team table with one is withheld on purpose.
    /// </summary>
    public static readonly string[] Withheld = ["invitation"];

    /// <summary>The team of the transaction, read once per statement: written bare, it ran once per row.</summary>
    private const string OwnTeam = "team_id = (select guard.team_id())";

    /// <summary>The same as PostgreSQL prints it, which is what a policy in place is compared with.</summary>
    private const string OwnTeamPrinted = "(team_id = ( SELECT guard.team_id() AS team_id))";

    /// <summary>The team the support reader has entered, read once per statement.</summary>
    private const string SupportTeam = "team_id = (select guard.support_team_id())";

    /// <summary>The same as PostgreSQL prints it.</summary>
    private const string SupportTeamPrinted = "(team_id = ( SELECT guard.support_team_id() AS support_team_id))";

    /// <summary>
    /// An invitation closed a day and an hour ago: not accepted, revoked or expired, and made over
    /// 25 hours ago, past the 24 hours an address's invitations are counted over (Invitations.cs),
    /// an hour to spare for the sign-in service's clock against the database's. All the job runner
    /// sees of the invitations.
    /// </summary>
    private const string Closed =
        "accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours'";

    /// <summary>The same as PostgreSQL prints it.</summary>
    private const string ClosedPrinted =
        "((accepted_at IS NULL) AND ((revoked_at IS NOT NULL) OR (expires_at < now())) AND ((now() - created_at) > '25:00:00'::interval))";

    /// <summary>
    /// Of those, the ones whose address is not yet cleared: all the job runner may write. Its
    /// update cannot test the address, which it may not read (a policy's expression needs no right
    /// on the columns it names); this leaves the invitations it cleared already out of every update.
    /// Only here: on the select policy, an invitation it has just cleared would no longer pass, and
    /// PostgreSQL refuses the update that left it so.
    /// </summary>
    private const string ClosedWithAddress = Closed + " and email is not null";

    /// <summary>The same as PostgreSQL prints it.</summary>
    private const string ClosedWithAddressPrinted =
        "((accepted_at IS NULL) AND ((revoked_at IS NOT NULL) OR (expires_at < now())) AND ((now() - created_at) > '25:00:00'::interval) AND (email IS NOT NULL))";

    /// <summary>What the job runner may leave of an invitation's address: none.</summary>
    private const string Cleared = "email is null";

    /// <summary>The same as PostgreSQL prints it.</summary>
    private const string ClearedPrinted = "(email IS NULL)";

    /// <summary>
    /// An audit entry written over 180 days ago, which the audit log keeps no longer (#433, ruling
    /// 39), by the database's own clock, which wrote it: all the job runner sees of the audit
    /// outbox, and all it may delete.
    /// </summary>
    private const string Aged = "now() - at > interval '180 days'";

    /// <summary>The same as PostgreSQL prints it.</summary>
    private const string AgedPrinted = "((now() - at) > '180 days'::interval)";

    /// <summary>
    /// A support reader's entry whose hour ended over 180 days ago, the team's audit log's time
    /// (no ruling gives the entries one; #678), by the database's own clock, which wrote it: all
    /// the job runner sees of the entries, and all it may delete. An entry lasts an hour and the
    /// guard reads only a login's latest, so one live is never near it, whatever the clock.
    /// </summary>
    private const string EntryAged = "now() - ends_at > interval '180 days'";

    /// <summary>The same as PostgreSQL prints it.</summary>
    private const string EntryAgedPrinted = "((now() - ends_at) > '180 days'::interval)";

    /// <summary>Every policy: the exact list.</summary>
    public static readonly TablePolicy[] TablePolicies =
    [
        // A request the guard has admitted sees and leaves its own team's rows, in every table.
        new(Every, "team_p", "all", Roles.Team, OwnTeam, OwnTeam),
        // The tables' owner is held to row-level security like anyone, so that nothing passes it
        // by being the owner; its policy sees every row, for a file that alters a table.
        new(Every, "migrator_p", "all", Roles.Migrator, "true", "true"),
        // What a way in rests on is the sign-in service's alone to write (#433, ruling 65), in
        // every team: it is what admits a user to a team in the first place.
        new("membership", "signin_p", "all", Roles.SignIn, "true", "true"),
        // The guard reads a membership to admit a request, before any team is entered, and its
        // person, which the team may have removed.
        new("membership", "guard_p", "select", Roles.GuardOwner, "true", null),
        new("person", "guard_p", "select", Roles.GuardOwner, "true", null),
        // An invitation is the sign-in service's alone to write too, in every team (but for the
        // address of one closed a day ago, which the job runner clears, below): make-team
        // writes the owner's, and enrolling by one accepts it.
        new("invitation", "signin_p", "all", Roles.SignIn, "true", "true"),
        // Of a team's ordinary rows the sign-in service reads people's names and nothing else,
        // and writes the person of an owner or of an invitation that names none.
        new("person", "signin_read", "select", Roles.SignIn, "true", null),
        new("person", "signin_insert", "insert", Roles.SignIn, null, "true"),
        // make-team writes a new team's anchor row (#434 B9), and the audit trigger of a
        // membership looks for it, with the writer's rights.
        new("team", "signin_read", "select", Roles.SignIn, "true", null),
        new("team", "signin_insert", "insert", Roles.SignIn, null, "true"),
        // The audit entry of a membership's write is written with it.
        new("audit_outbox", "signin_insert", "insert", Roles.SignIn, null, "true"),
        // The support reader reads the rows of the team it has entered, in every table, and
        // writes none (#434 B9).
        new(Every, "support_p", "select", Roles.Support, SupportTeam, null),
        // The guard writes the audit entry of the reader's entry, with the entry.
        new("audit_outbox", "guard_insert", "insert", Roles.GuardOwner, null, "true"),
        // The job runner sees, of every team's invitations, those closed over a day ago, and
        // only clears their address, which it cannot read. Its update's policy is all that keeps
        // an open invitation's address from it: an update that names no column of the row needs
        // no right to read it, and the select policy does not apply to it.
        new("invitation", "system_read", "select", Roles.System, Closed, null, new(6, "revoked_at")),
        new("invitation", "system_clear", "update", Roles.System, ClosedWithAddress, Cleared, new(6, "revoked_at")),
        // It sees, of every team's audit entries, those written over 180 days ago, and only
        // deletes them. Its delete's policy is all that keeps a younger entry from a delete that
        // names no column, which needs no right to read one, and to which the select policy does
        // not apply.
        new("audit_outbox", "system_read", "select", Roles.System, Aged, null),
        new("audit_outbox", "system_delete", "delete", Roles.System, Aged, null),
        // The support reader's entries are the one table outside team under row-level security,
        // so that the job runner, which deletes those whose hour ended over 180 days ago, can be
        // given no other, even by a delete that names no column. The guard's owner, whose two
        // functions write every entry and read a login's latest, sees and adds every one, as it
        // did before; the tables' owner is held to it like anyone, as in team.
        new("support_entry", "migrator_p", "all", Roles.Migrator, "true", "true", Schema: Roles.OperatorSchema),
        new("support_entry", "guard_read", "select", Roles.GuardOwner, "true", null, Schema: Roles.OperatorSchema),
        new("support_entry", "guard_insert", "insert", Roles.GuardOwner, null, "true", Schema: Roles.OperatorSchema),
        new("support_entry", "system_read", "select", Roles.System, EntryAged, null, Schema: Roles.OperatorSchema),
        new("support_entry", "system_delete", "delete", Roles.System, EntryAged, null, Schema: Roles.OperatorSchema),
    ];

    /// <summary>Every right on a table: the exact list.</summary>
    public static readonly TableGrant[] TableGrants =
    [
        // The web server, inside a team: it reads every team table and writes the ordinary ones,
        // never a row's team, and never reads a token's hash. The audit outbox it only adds to.
        new(Roles.TeamSchema, Open, Roles.Team, "select"),
        new(Roles.TeamSchema, "invitation", Roles.Team, "select", AllBut("token_hash")),
        new(Roles.TeamSchema, Written, Roles.Team, "insert"),
        new(Roles.TeamSchema, Written, Roles.Team, "delete"),
        new(Roles.TeamSchema, Written, Roles.Team, "update", NotTeam),
        new(Roles.TeamSchema, "audit_outbox", Roles.Team, "insert"),
        // The sign-in service: the accounts, and what a way in rests on.
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "insert"),
        // An account's address and the time it was verified (enrolling, a change of address); no
        // other column (Withdrawn). Its birth date and country (#434 B7) are written once, when the
        // account is made, and no step changes either.
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "email"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "email_verified_at"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "delete"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "update"),
        new(Roles.AccountSchema, "sign_in", Roles.SignIn, "delete"),
        new(Roles.AccountSchema, "sign_in_use", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "sign_in_use", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "sign_in_use", Roles.SignIn, "delete"),
        // Enrolling and signing in (#434 B2), each right a step of them: a passkey is added, found
        // by its id and its counter and last use written; a ceremony is begun and used once; a
        // pass is made for the account, and another for the account and the team the user picks,
        // and none is changed; a code is made and redeemed once; an event is written. A recovery
        // (#434, slice 5) deletes the account's passkeys and passes, and nothing else here is
        // deleted but with its account.
        new(Roles.AccountSchema, "credential", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "update", "sign_count"),
        new(Roles.AccountSchema, "credential", Roles.SignIn, "update", "last_used_at"),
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
        // The account's page shows its user the account's events (#434, slice 5).
        new(Roles.AccountSchema, "user_security_event", Roles.SignIn, "select"),
        // Recovery by email (#434, slice 5): a recovery is made, found by its hash, used once, and
        // ended unused when a later one of the account is made or used.
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "update", "used_at"),
        new(Roles.AccountSchema, "recovery", Roles.SignIn, "update", "ended_at"),
        // A change of address (#434, slice 5): a change is asked for, found by its hash, used
        // once, and ended unused when a later one of the account is asked for or made, or the
        // account is recovered.
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "select"),
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "insert"),
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "update", "used_at"),
        new(Roles.AccountSchema, "address_change", Roles.SignIn, "update", "ended_at"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "select"),
        new(Roles.OperatorSchema, "team", Roles.SignIn, "insert"),
        // The support list (#434 B9): the operator's command adds to it and removes from it, and
        // a team's grant reads it; a row is never deleted.
        new(Roles.OperatorSchema, "support_person", Roles.SignIn, "select"),
        new(Roles.OperatorSchema, "support_person", Roles.SignIn, "insert"),
        new(Roles.OperatorSchema, "support_person", Roles.SignIn, "update", "removed_at"),
        new(Roles.TeamSchema, "team", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "team", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "person", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "person", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "update"),
        new(Roles.TeamSchema, "membership", Roles.SignIn, "delete"),
        // make-team writes the owner's invitation; enrolling finds one by its hash, and accepts it
        // and clears its address; the members tool revokes one (#434, slice 6).
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "select"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "insert"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "update", "accepted_at"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "update", "email"),
        new(Roles.TeamSchema, "invitation", Roles.SignIn, "update", "revoked_at"),
        new(Roles.TeamSchema, "audit_outbox", Roles.SignIn, "insert"),
        // The guard's functions run as their owner, which reads what an entry rests on and moves
        // a sign-in's last use.
        new(Roles.AccountSchema, "sign_in", Roles.GuardOwner, "select"),
        new(Roles.AccountSchema, "sign_in_use", Roles.GuardOwner, "select"),
        new(Roles.AccountSchema, "sign_in_use", Roles.GuardOwner, "update"),
        new(Roles.OperatorSchema, "team", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "membership", Roles.GuardOwner, "select"),
        new(Roles.TeamSchema, "person", Roles.GuardOwner, "select"),
        // The support reader's entry, which the guard writes and reads, with the team's audit
        // entry (#434 B9).
        new(Roles.OperatorSchema, "support_entry", Roles.GuardOwner, "select"),
        new(Roles.OperatorSchema, "support_entry", Roles.GuardOwner, "insert"),
        new(Roles.TeamSchema, "audit_outbox", Roles.GuardOwner, "insert"),
        // The support reader reads every team table, its policy the entered team's rows, as the
        // web server reads them, without a token's hash; and writes nothing anywhere.
        new(Roles.TeamSchema, Open, Roles.Support, "select"),
        new(Roles.TeamSchema, "invitation", Roles.Support, "select", AllBut("token_hash")),
        // The job runner's sweep (#434 B8): of the account tables, what has expired or been used
        // and is past its age is found and deleted; a sign-in's last use is deleted where no
        // sign-in has its id, which is all the runner reads of a sign-in. It reads only the columns
        // its statements test (SystemSql.cs): no hash, address, account or team of a row, so a
        // runner taken over learns nothing of whose a row is. Nothing is updated or added here,
        // and no account, passkey or event is read; of the team tables and the operator's
        // records, only what the clearing and the deletion of old audit entries below read.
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
        // Its clearing of a closed invitation's address (its policies above): of an invitation
        // what tells it is closed, and its address, which it may only clear and not read; of the
        // registry the teams' ids, which it goes through one by one. No address, token's hash,
        // role, person or inviter, and nothing of a team's name or state.
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "team_id"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "created_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "expires_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "accepted_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "select", "revoked_at"),
        new(Roles.TeamSchema, "invitation", Roles.System, "update", "email"),
        new(Roles.OperatorSchema, "team", Roles.System, "select", "id"),
        // Its deletion of the audit entries past their 180 days (its policies above): of an entry
        // its team and when it was written, which its statement tests; nothing of what it says,
        // who acted or on what, and no entry added.
        new(Roles.TeamSchema, "audit_outbox", Roles.System, "select", "team_id"),
        new(Roles.TeamSchema, "audit_outbox", Roles.System, "select", "at"),
        new(Roles.TeamSchema, "audit_outbox", Roles.System, "delete"),
        // Its deletion of the support reader's entries past their 180 days (their policies
        // above): of an entry when its hour ended, which its statement tests; never the login,
        // the reason or the team.
        new(Roles.OperatorSchema, "support_entry", Roles.System, "select", "ends_at"),
        new(Roles.OperatorSchema, "support_entry", Roles.System, "delete"),
    ];

    /// <summary>
    /// The rights on a whole table or a column that an earlier release gave and this one does not,
    /// each taken back where it is found: on a database that release deployed, or given again by a
    /// hand. A new database never has one, so it is told nothing. Taking a right on a whole table
    /// back takes the role's rights on its columns with it, so these are taken back before the
    /// rights of the list are given (<see cref="TableGrants"/>), which gives the columns again. A
    /// right here is never one the list gives: not on the whole table, nor, of a column's, on that
    /// column. A column's is named by its name alone.
    /// </summary>
    public static readonly TableGrant[] Withdrawn =
    [
        // A security review found that the sign-in service could change every column of an
        // account, where it writes two: the address and when it was verified (#434, slice 6).
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update"),
        // The release before let the sign-in service change an account's birth date and country
        // (#434 B7, slice 6), which are written once, when the account is made, and changed by no
        // step.
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "birth_date"),
        new(Roles.AccountSchema, "user_account", Roles.SignIn, "update", "country"),
    ];

    /// <summary>The rules, in the order they are put right.</summary>
    public static IReadOnlyList<Rule> Script() =>
        [
            .. Roles.Owners.Select(SchemaUseOf),
            // Functions first, then who may run them, then the policies that call them, then the
            // triggers that run them.
            .. Roles.Owners.Select(NoRightToRunByDefault),
            .. Roles.Owners.Select(NoOtherFunction),
            .. Function.All.Select(Written_),
            .. Roles.Owners.Select(NobodyRunsUnnamed),
            .. Roles.Owners.Select(MayRun),
            RowLevelSecurity("on", "enable", "relrowsecurity"),
            RowLevelSecurity("forced, the tables' owner included", "force", "relforcerowsecurity"),
            OthersRowLevelSecurity("on", "enable", "relrowsecurity"),
            OthersRowLevelSecurity("forced, the table's owner included", "force", "relforcerowsecurity"),
            .. TablePolicies.Select(PolicyOf),
            .. Withdrawn.Select(WithdrawnOf),
            .. TableGrants.Select(GrantOf),
            NoStatistics,
            NoIndexStatistics,
            .. Trigger.All.Select(TriggerOf),
        ];

    /// <summary>What tells one version of the script from another (<see cref="Schema.Script.Hash"/>).</summary>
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

    /// <summary>
    /// PostgreSQL lets everyone run a new function. A function of ours is run by the roles it
    /// names, from the moment it is made (#443 K1, rule 8).
    /// </summary>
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

    /// <summary>
    /// A release that changes a function's arguments makes a new function and leaves the old
    /// one; one made by hand is as much on no list.
    /// </summary>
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

    /// <summary>
    /// The function as written: its body, its result, whose rights it runs with, its setting. A
    /// changed result cannot be replaced in place, so the function is dropped first; one the
    /// policies call keeps its signature for good.
    /// </summary>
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

    /// <summary>
    /// The owner takes back what the owner gave. A right to everyone given by another role, with
    /// a right to give it that is on no list, is not the owner's to take back: asked for here, it
    /// was asked for again after every run. The catalog test names both.
    /// </summary>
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

    /// <summary>
    /// Row-level security on each table outside team that a policy of the list is for: the
    /// policies would be held to nothing without it.
    /// </summary>
    private static Rule OthersRowLevelSecurity(string what, string verb, string column) =>
        new(
            $"row-level security is {what} on each table outside team that a policy is for",
            $"""
            select format('alter table %I.%I {verb} row level security', n.nspname, c.relname)
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            where format('%s.%s', n.nspname, c.relname) = any (@tables) and c.relkind in ('r', 'p') and not c.{column}
            order by n.nspname, c.relname
            """,
            (
                "tables",
                TablePolicies.Where(policy => policy.Schema != Roles.TeamSchema).Select(policy => $"{policy.Schema}.{policy.Table}").Distinct().ToArray()
            )
        )
        {
            As = Roles.Migrator,
        };

    /// <summary>
    /// A policy of the list on each table it is for: made where it is missing, and made again
    /// where one of its name is not as written (loosened, or for another role).
    /// </summary>
    private static Rule PolicyOf(TablePolicy policy) =>
        new(
            policy.Table == Every
                ? $"every team table has the policy {policy.Name}, as written"
                : $"{policy.Schema}.{policy.Table} has the policy {policy.Name}, as written",
            """
            with at as (
                select c.oid, c.relname
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = @team and c.relkind in ('r', 'p') and (@table = '*' or c.relname = @table)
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
            ("team", policy.Schema),
            ("table", policy.Table),
            ("name", policy.Name),
            ("for", policy.Command),
            ("command", CommandLetter(policy.Command)),
            ("role", policy.Role),
            ("using", (object?)policy.Using ?? DBNull.Value),
            ("check", (object?)policy.Check ?? DBNull.Value),
            ("using_printed", (object?)Printed(policy.Using) ?? DBNull.Value),
            ("check_printed", (object?)Printed(policy.Check) ?? DBNull.Value),
            ("columns", policy.Later?.Names ?? [])
        )
        {
            As = Roles.Migrator,
        };

    /// <summary>A policy's command as the catalog keeps it.</summary>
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

    /// <summary>An expression of a policy as PostgreSQL prints it.</summary>
    private static string? Printed(string? written) =>
        written switch
        {
            null => null,
            "true" => "true",
            OwnTeam => OwnTeamPrinted,
            SupportTeam => SupportTeamPrinted,
            Closed => ClosedPrinted,
            Cleared => ClearedPrinted,
            ClosedWithAddress => ClosedWithAddressPrinted,
            Aged => AgedPrinted,
            EntryAged => EntryAgedPrinted,
            _ => throw new ArgumentOutOfRangeException(nameof(written), written, "No printed form is known for this."),
        };

    /// <summary>
    /// The tables a right of the list is on. Used by the rule that gives it and by the catalog
    /// test's clause that refuses any other, so that the two read the list the same way.
    /// </summary>
    internal const string GrantIsOn = """
        (
            want.tbl = held.relname
            or (held.nspname = @team and want.tbl = '*')
            or (held.nspname = @team and want.tbl = '+' and held.relname <> all (@unwritten))
            or (held.nspname = @team and want.tbl = '=' and held.relname <> all (@withheld))
        )
        """;

    /// <summary>The columns a right of the list is on, read the same way by the rule and the clause.</summary>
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
        ];
        const string Where = $"where n.nspname = @schema and c.relkind in ('r', 'p') and {GrantIsOn}";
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

    /// <summary>
    /// A right withdrawn (<see cref="Withdrawn"/>): taken back from the role where it holds it on
    /// the whole table, or on the column named. Only the tables' owner gives a right on them, so it
    /// is the owner's to take.
    /// </summary>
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

    /// <summary>
    /// With statistics the planner's estimates for one team's query are made from every team's
    /// values (#433, ruling 55): off on every column, from the table's first deploy.
    /// </summary>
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

    /// <summary>
    /// An index on an expression keeps statistics of the expression's values, gathered from
    /// every team's rows like a column's (#433, ruling 55): off too. A column of an index that
    /// is a column of the table has none, and cannot be given a target.
    /// </summary>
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

    /// <summary>
    /// A trigger of the list: made where it is missing, and made again where one of its name is
    /// not as written or is switched off. The query reads the catalog's tables and names none
    /// of ours, so the guard's login, which may use no schema of ours, can ask it too.
    /// </summary>
    private static Rule TriggerOf(Trigger trigger) =>
        new(
            $"{Roles.TeamSchema}.{trigger.Table} has the trigger {trigger.Name}, as written",
            """
            with at as (
                select c.oid
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                where n.nspname = @team and c.relname = @table and c.relkind in ('r', 'p')
            ),
            written as (
                select t.tgrelid
                from pg_trigger t
                where t.tgname = @name and pg_get_triggerdef(t.oid) = @printed and t.tgenabled = 'O'
            )
            select statement
            from (
                select 1 as step, format('drop trigger %I on %I.%I', @name, @team, @table) as statement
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
            ("team", Roles.TeamSchema),
            ("table", trigger.Table),
            ("name", trigger.Name),
            ("create", trigger.Create),
            ("printed", trigger.Printed)
        )
        {
            As = Roles.Migrator,
        };
}
