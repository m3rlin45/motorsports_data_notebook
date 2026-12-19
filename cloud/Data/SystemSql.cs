namespace InfernoCloud.Data;

/// <summary>
/// The statements of the job runner (#434 B8), sent as its role (<see cref="SystemDatabase.Role"/>).
/// None acts for a team or an account: the sweep crosses every account by design and reads or
/// writes no team table. The clearing of closed invitations' addresses, the deletion of audit
/// entries past their 180 days and the purge go through the teams one at a time, each statement
/// bound to its team (<c>@team</c>, given as a team statement is given its team), but the
/// registry's next team and the list of teams that are due. The operator's records past their
/// ages and the support reader's entries past their 180 days are deleted by functions of the
/// guard's, which the runner calls by the way in (SystemDatabase).
/// </summary>
/// <remarks>
/// <para>
/// Each statement of the sweep picks the oldest row of its kind that is due and deletes it, in a
/// transaction of its own (<see cref="SystemDatabase"/>), and answers both: the row it picked,
/// none where nothing of the kind is due, and the row it deleted. The two differ where the delete
/// came to wait for the row and found it gone or no longer due once it was let go: the condition
/// is written again on the delete, because PostgreSQL tests the delete's own condition again on
/// the row as the other transaction left it, and does not pick again. No step of the sign-in
/// service's makes a row of these kinds due again once it is (a use or an end only makes it more
/// so); the condition is held all the same.
/// </para>
/// <para>
/// A transaction of the sweep's holds at most one row, the one its statement deletes, and that
/// row's own ceremonies, which a recovery's deletion takes with it by the key's cascade; one of the
/// clearing's holds the closed invitations of one team whose address it clears (the table has no
/// trigger, and an address is in no key); one of the deletion's holds one team's audit entries
/// written over 180 days ago. The role reads only the columns these statements test, and no
/// address or entry's content (Policies.cs). Its delete of each account kind is held by a trigger
/// on its table to the rows the statement here would take (Functions.cs, #702, #709), the
/// condition written there column for column, so a runner taken over signs nobody out, ends no
/// sitting on the sign-in host, breaks no ceremony, recovery or change of address under way and
/// starts no count again. It could still clear the address of an invitation closed a day ago and
/// delete an audit entry past its 180 days, both of which this does anyway; it can make nothing,
/// change nothing else, read no address and see no open invitation or younger entry, and only the
/// runner's own account, or the pipeline that builds its image, reaches it.
/// </para>
/// <para>
/// Picking rows under <c>for update skip locked</c> would keep the sweep from waiting, but
/// PostgreSQL asks an update right for that, and the role is given none: a right to change
/// <c>used_at</c> or <c>expires_at</c> would let the runner make a used or expired row good again.
/// </para>
/// </remarks>
internal static class SystemSql
{
    // --- The sweep of the account tables (#434 B8) ------------------------------------------------

    /// <summary>
    /// A ceremony expired over an hour ago, or used over an hour ago: the oldest by id. A ceremony
    /// is begun and used within minutes, and nothing reads one after it.
    /// </summary>
    internal static readonly Statement<None, SweptRow> SweepCeremony = Statement<None, SweptRow>.Of(
        """
        with picked as (
            select id from account.webauthn_ceremony
            where now() - expires_at > interval '1 hour' or now() - used_at > interval '1 hour'
            order by id
            limit 1
        ), gone as (
            delete from account.webauthn_ceremony
            where id = (select id from picked)
                and (now() - expires_at > interval '1 hour' or now() - used_at > interval '1 hour')
            returning id
        )
        select (select id from picked) as picked, (select id from gone) as gone
        """
    );

    /// <summary>
    /// A pass expired over an hour ago: the oldest by id. A pass expired is refused as one unknown
    /// is, and after an hour it is unknown.
    /// </summary>
    internal static readonly Statement<None, SweptRow> SweepPass = Statement<None, SweptRow>.Of(
        """
        with picked as (
            select id from account.page_pass
            where now() - expires_at > interval '1 hour'
            order by id
            limit 1
        ), gone as (
            delete from account.page_pass
            where id = (select id from picked)
                and now() - expires_at > interval '1 hour'
            returning id
        )
        select (select id from picked) as picked, (select id from gone) as gone
        """
    );

    /// <summary>A code expired over an hour ago, or used over an hour ago: the oldest by id.</summary>
    internal static readonly Statement<None, SweptRow> SweepCode = Statement<None, SweptRow>.Of(
        """
        with picked as (
            select id from account.auth_code
            where now() - expires_at > interval '1 hour' or now() - used_at > interval '1 hour'
            order by id
            limit 1
        ), gone as (
            delete from account.auth_code
            where id = (select id from picked)
                and (now() - expires_at > interval '1 hour' or now() - used_at > interval '1 hour')
            returning id
        )
        select (select id from picked) as picked, (select id from gone) as gone
        """
    );

    /// <summary>
    /// A recovery used, ended or expired, and made over 48 hours ago: the oldest by id, with its
    /// ceremony by the key's cascade. An account's recoveries are counted over the last 24 hours
    /// and the environment's from the start of the UTC day (Recovery.cs), so one 48 hours old is
    /// counted by neither.
    /// </summary>
    internal static readonly Statement<None, SweptRow> SweepRecovery = Statement<None, SweptRow>.Of(
        """
        with picked as (
            select id from account.recovery
            where (used_at is not null or ended_at is not null or expires_at < now())
                and now() - created_at > interval '48 hours'
            order by id
            limit 1
        ), gone as (
            delete from account.recovery
            where id = (select id from picked)
                and (used_at is not null or ended_at is not null or expires_at < now())
                and now() - created_at > interval '48 hours'
            returning id
        )
        select (select id from picked) as picked, (select id from gone) as gone
        """
    );

    /// <summary>
    /// A change of address used, ended or expired, and asked for over 48 hours ago: the oldest by
    /// id. Changes are counted as recoveries are (AddressChange.cs).
    /// </summary>
    internal static readonly Statement<None, SweptRow> SweepAddressChange = Statement<None, SweptRow>.Of(
        """
        with picked as (
            select id from account.address_change
            where (used_at is not null or ended_at is not null or expires_at < now())
                and now() - created_at > interval '48 hours'
            order by id
            limit 1
        ), gone as (
            delete from account.address_change
            where id = (select id from picked)
                and (used_at is not null or ended_at is not null or expires_at < now())
                and now() - created_at > interval '48 hours'
            returning id
        )
        select (select id from picked) as picked, (select id from gone) as gone
        """
    );

    /// <summary>
    /// A sign-in ended over 30 days ago (<see cref="SystemDatabase.SignInKept"/>), revoked (signed
    /// out, or ended by a recovery, a removal or an account's step) or past its end: the oldest by
    /// id. The account's security events say when it signed in and out. One that only went unused, which the guard refuses 30 days after its last
    /// use, waits for its end, at most 90 days after it was made, so the role reads no last use.
    /// Neither time moves back once past: no step clears a revocation or moves an end later. The
    /// trigger on the table (sign_in_delete) refuses the role any other sign-in. Nothing holds a key
    /// to a sign-in; a pass is the account's and goes by its own age. Its last use, which has no key
    /// to it, goes by the next kind in the same run: deleted here too, the statement would hold the
    /// sign-in and then wait for the use, where an account's deletion holds the uses and then waits
    /// for the sign-ins.
    /// </summary>
    internal static readonly Statement<None, SweptRow> SweepSignIn = Statement<None, SweptRow>.Of(
        $"""
        with picked as (
            select id from account.sign_in
            where now() - revoked_at > interval '{SystemDatabase.SignInKept}' or now() - expires_at > interval '{SystemDatabase.SignInKept}'
            order by id
            limit 1
        ), gone as (
            delete from account.sign_in
            where id = (select id from picked)
                and (now() - revoked_at > interval '{SystemDatabase.SignInKept}' or now() - expires_at > interval '{SystemDatabase.SignInKept}')
            returning id
        )
        select (select id from picked) as picked, (select id from gone) as gone
        """
    );

    /// <summary>
    /// A sign-in whose team is gone from the registry: the first by id. The purge deletes a team's
    /// sign-ins with it, but a sign-in under way when the purge commits (its member's membership read
    /// before, its row written after) names a team that is gone; the guard refuses it at once, and
    /// this removes it, before its last use goes by the next kind. Only a purge takes a team out of
    /// the registry, and a team is in it before any row names it.
    /// </summary>
    internal static readonly Statement<None, SweptRow> SweepSignInOfGoneTeam = Statement<None, SweptRow>.Of(
        """
        with picked as (
            select s.id from account.sign_in s
            where not exists (select from operator.team o where o.id = s.team_id)
            order by s.id
            limit 1
        ), gone as (
            delete from account.sign_in s
            where s.id = (select id from picked)
                and not exists (select from operator.team o where o.id = s.team_id)
            returning s.id
        )
        select (select id from picked) as picked, (select id from gone) as gone
        """
    );

    /// <summary>
    /// A sign-in's last use whose sign-in is gone: the first by the sign-in's id. The use has no
    /// key to the sign-in (0001: a request held open would otherwise keep the sign-in from being
    /// ended), so it does not go by a cascade. A sign-in and its use are made in one transaction,
    /// and an account's deletion deletes its sign-ins' uses before the sign-ins (a purge after
    /// them, by this rule, in its own transaction); this finds what anything else leaves, the
    /// sweep's own sign-ins ended over 30 days ago among them, in the same run. A sign-in once gone
    /// does not come back.
    /// </summary>
    internal static readonly Statement<None, SweptRow> SweepSignInUse = Statement<None, SweptRow>.Of(
        """
        with picked as (
            select u.sign_in_id from account.sign_in_use u
            where not exists (select from account.sign_in s where s.id = u.sign_in_id)
            order by u.sign_in_id
            limit 1
        ), gone as (
            delete from account.sign_in_use u
            where u.sign_in_id = (select sign_in_id from picked)
                and not exists (select from account.sign_in s where s.id = u.sign_in_id)
            returning u.sign_in_id
        )
        select (select sign_in_id from picked) as picked, (select sign_in_id from gone) as gone
        """
    );

    // --- Clearing the address of a closed invitation (#434 B8, K3.3) -----------------------------

    /// <summary>
    /// The registry's next team after the one given, by id: what the clearing and the deletion of
    /// old audit entries go through, one team at a time; none after the last. Its id alone. A team
    /// that leaves the registry meanwhile has nothing left to clear or delete, and one that comes
    /// into it has no invitation or entry old enough.
    /// </summary>
    internal static readonly Statement<TeamAfter, RegistryTeam> NextTeam = Statement<TeamAfter, RegistryTeam>.Of(
        "select id from operator.team where id > @After order by id limit 1"
    );

    /// <summary>
    /// The team's invitations not accepted, revoked or expired, and made over 25 hours ago: their
    /// address cleared, in one update. An address's invitations are counted over the last 24 hours
    /// (Invitations.cs), the team's and the environment's by their rows whatever their address,
    /// and nothing else reads the address of an invitation that is not pending, so one this old is
    /// read by nothing. The role cannot read an address (Policies.cs): its policy on the update
    /// leaves out the invitations whose address is cleared already, which are not written again,
    /// and its policies let it see only such invitations and write nothing but a null address.
    /// The condition is written here as well, as the policies have it, so that the statement says
    /// on its own what it clears: an invitation accepted while the update waited for it is left as
    /// the acceptance left it (an acceptance clears the address itself) by either.
    /// It answers how many it cleared. A team makes at most ten invitations a day
    /// (Invitations.cs), so what one update holds is at most what that allows since the last run,
    /// and at the first run since invitations began.
    /// </summary>
    internal static readonly Statement<None, None> ClearInvitationAddresses = Statement<None, None>.Of(
        """
        update team.invitation set email = null
        where team_id = @team and accepted_at is null
            and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours'
        """
    );

    // --- Deleting audit entries past their 180 days (#433, rulings 39 and 100; #643) -------------

    /// <summary>
    /// At most the given number of the team's audit entries written over 180 days ago, deleted in
    /// one statement; the runner sends it again while a statement deletes that many
    /// (<see cref="SystemDatabase.MostAuditEntriesAStatement"/>), so that no statement holds a
    /// backlog long enough to meet the database's limit on a statement. The audit log keeps 180
    /// days (#433, ruling 39), and an entry holds what it was written with: a change of address
    /// holds the address the account had and the one it has (ruling 100), after the account is
    /// deleted too. Nothing ships an entry anywhere yet (#643), so the outbox is the only copy and
    /// its 180 days are the log's. An entry's time is the database's own, written with it: no role
    /// that adds an entry may write it, and none but the migrator's may change it. The role reads of
    /// an entry its team, its id and its time, and nothing it says (Policies.cs): its policies let it
    /// see and delete only such entries, and the condition is written here as well, so that the
    /// statement says on its own what it deletes. No step updates or deletes an entry, and one being
    /// added is no row the delete takes, so the statement waits only for another delete of the same
    /// entries, another run's or a team's deletion. It answers how many it deleted. The runner runs
    /// every hour, so what a team's statements delete is what passed its 180 days since the run
    /// before: an hour's entries, and more after runs that did not finish the team, or at a run that
    /// finds a team's entries already past their 180 days the first time. It finds the team's entries
    /// by the key's team and tests each one's time; no index is kept for the time.
    /// </summary>
    internal static readonly Statement<AtMost, None> DeleteAgedAuditEntries = Statement<AtMost, None>.Of(
        """
        delete from team.audit_outbox
        where team_id = @team and now() - at > interval '180 days'
            and id in (select id from team.audit_outbox where team_id = @team and now() - at > interval '180 days' limit @Most)
        """
    );

    // --- The purge of a team whose 14 days are over (#434 B8; #433, rulings 107 and 108) ---------
    //
    // Three steps a team, each re-runnable (SystemDatabase.PurgeAsync): the claim, a transaction
    // that moves the registry's row from deleted to purging, after which nothing restores the team;
    // the ledger's entry, written once; and the deletion, a transaction that deletes the account
    // rows that name the team, the team's anchor row (whose cascade takes every team row of the
    // team's), the event of the account that marked it, and last the registry's row. A run that
    // ends after the claim leaves the team purging, and the next run goes on from the entry.

    /// <summary>
    /// The teams the purge has to do: those claimed by a run that did not finish (purging), and
    /// those whose 14 days are over (deleted, purge after now or before), the earliest due first.
    /// The one statement of the purge that is bound to no team: it reads the registry's ids and
    /// state, and nothing else of it.
    /// </summary>
    internal static readonly Statement<None, DueTeam> DueTeams = Statement<None, DueTeam>.Of(
        """
        select id, status from operator.team
        where status = 'purging' or (status = 'deleted' and purge_after <= now())
        order by purge_after, id
        """
    );

    /// <summary>
    /// The team's registry row, held until the transaction ends, with its mark and whether its 14
    /// days are over by the transaction's clock: the claim's and the deletion's first statement, so
    /// that a restore, purge now or another run's claim is either over (and read) or waits.
    /// </summary>
    internal static readonly Statement<None, HeldMark> HoldMark = Statement<None, HeldMark>.Of(
        """
        select status, deleted_at, purge_after, deleted_by, purge_after <= now() as is_due
        from operator.team where id = @team
        for update
        """
    );

    /// <summary>
    /// The claim: the team, held, deleted and due, moved to purging. One row, or none where it is
    /// not so. The registry's trigger allows the job runner this move alone, and writes the team's
    /// audit row ("team taken for the purge").
    /// </summary>
    internal static readonly Statement<None, None> ClaimTeam = Statement<None, None>.Of(
        "update operator.team set status = 'purging' where id = @team and status = 'deleted' and purge_after <= now()"
    );

    /// <summary>
    /// After the team's sign-ins, every last use whose sign-in is gone: the use has no key to its
    /// sign-in (0001), so the team's go by their sign-ins' absence, as the sweep's do
    /// (<see cref="SweepSignInUse"/>), and the runner deletes a use only once its sign-in is gone.
    /// A use another leaves goes too, which the sweep would take.
    /// </summary>
    internal static readonly Statement<None, None> PurgeSignInUses = Statement<None, None>.Of(
        "delete from account.sign_in_use u where not exists (select from account.sign_in s where s.id = u.sign_in_id)"
    );

    /// <summary>The team's sign-ins.</summary>
    internal static readonly Statement<None, None> PurgeSignIns = Statement<None, None>.Of("delete from account.sign_in where team_id = @team");

    /// <summary>The team's passes of the sign-in host.</summary>
    internal static readonly Statement<None, None> PurgePasses = Statement<None, None>.Of("delete from account.page_pass where team_id = @team");

    /// <summary>The team's codes not yet swept.</summary>
    internal static readonly Statement<None, None> PurgeCodes = Statement<None, None>.Of("delete from account.auth_code where team_id = @team");

    /// <summary>The ceremonies of the team's invitations not yet swept.</summary>
    internal static readonly Statement<None, None> PurgeCeremonies = Statement<None, None>.Of(
        "delete from account.webauthn_ceremony where team_id = @team"
    );

    /// <summary>
    /// The team's break-glasses still live: the operator's memberships whose hours run, each with
    /// its support account and the person on the support list its team person names. The purge
    /// ends them with the rest, and writes each an ending in the operator's log first. Their
    /// policies let the job runner see them only while the registry's row is purging.
    /// </summary>
    internal static readonly Statement<None, LiveBreakGlass> LiveBreakGlasses = Statement<None, LiveBreakGlass>.Of(
        """
        select m.id, m.user_id, p.support_person_id
        from team.membership m
        join team.person p on p.team_id = m.team_id and p.id = m.person_id
        where m.team_id = @team and m.by_operator and (m.ends_at is null or m.ends_at > now())
        order by m.id
        """
    );

    /// <summary>
    /// The team's anchor row, and by its cascade every team row of the team's: its people,
    /// memberships (support and break-glass ones among them), invitations and audit rows. One row.
    /// Its policy lets the job runner see and delete it only while the registry's row is purging.
    /// </summary>
    internal static readonly Statement<None, None> PurgeAnchor = Statement<None, None>.Of("delete from team.team where team_id = @team");

    /// <summary>
    /// The event of the account that marked the team, where one did and it still exists: the team
    /// it deleted, by its id, as the mark's and purge now's events name it, purged. None where the
    /// operator marked it.
    /// </summary>
    internal static readonly Statement<RowId, None> RecordTeamPurged = Statement<RowId, None>.Of(
        """
        insert into account.user_security_event (id, user_id, kind, detail)
        select @Id, o.deleted_by, 'team purged', 'team ' || o.id::text
        from operator.team o
        where o.id = @team and o.status = 'purging'
            and exists (select from account.user_account u where u.id = o.deleted_by)
        """
    );

    /// <summary>
    /// The registry's row, last, once the anchor row is gone (the registry's trigger
    /// operator.team_registry_delete refuses it before). One row.
    /// </summary>
    internal static readonly Statement<None, None> PurgeRegistryRow = Statement<None, None>.Of(
        "delete from operator.team where id = @team and status = 'purging'"
    );

    /// <summary>
    /// The tables outside the team schema with a column team_id, each with what the purge does to
    /// its rows of the team: the account rows are deleted by the statements above; the support
    /// reader's entries and the master tool's actions are the operator's own record of who read
    /// which team and why, and of what the operator did there, and are kept, their team_id then
    /// naming nothing, until their own ages (the guard's deletions). The catalog test refuses a team_id column of a table
    /// outside the team schema that is not here, so that a new one is purged or kept on purpose.
    /// </summary>
    internal static readonly (string Table, bool Kept)[] TeamIdsOutsideTheTeamSchema =
    [
        ("account.sign_in", false),
        ("account.page_pass", false),
        ("account.auth_code", false),
        ("account.webauthn_ceremony", false),
        ("operator.operator_action", true),
        ("operator.support_entry", true),
    ];
}

/// <summary>The most rows a statement writes (<see cref="SystemSql.DeleteAgedAuditEntries"/>).</summary>
internal sealed record AtMost(int Most);

/// <summary>Where the clearing has gone through the registry to: the last team's id, or none at the start (<see cref="SystemSql.NextTeam"/>).</summary>
internal sealed record TeamAfter(Guid After);

/// <summary>A team of the registry, by id (<see cref="SystemSql.NextTeam"/>).</summary>
internal sealed record RegistryTeam(Guid Id);

/// <summary>What a statement of the sweep did (<see cref="SystemSql"/>).</summary>
/// <param name="Picked">The row it picked as due; null where nothing of its kind is due.</param>
/// <param name="Gone">The row it deleted; null where it deleted none, the row picked having gone or stopped being due while the delete waited for it.</param>
internal sealed record SweptRow(Guid? Picked, Guid? Gone);

/// <summary>A team the purge has to do (<see cref="SystemSql.DueTeams"/>).</summary>
/// <param name="Id">The team.</param>
/// <param name="Status">purging, where a run claimed it and did not finish; deleted, where its 14 days are over.</param>
internal sealed record DueTeam(Guid Id, string Status);

/// <summary>A break-glass still live in a team being purged (<see cref="SystemSql.LiveBreakGlasses"/>).</summary>
/// <param name="Id">The membership.</param>
/// <param name="UserId">The support account.</param>
/// <param name="SupportPersonId">The person on the support list its team person names; null where it names none.</param>
internal sealed record LiveBreakGlass(Guid Id, Guid UserId, Guid? SupportPersonId);

/// <summary>A team's registry row as the purge holds it (<see cref="SystemSql.HoldMark"/>).</summary>
/// <param name="Status">Its status.</param>
/// <param name="DeletedAt">When it was marked; null where it is not.</param>
/// <param name="PurgeAfter">When its 14 days end; null where it is not marked.</param>
/// <param name="DeletedBy">The account that marked it; null where the operator did, or it is not marked.</param>
/// <param name="IsDue">Whether its 14 days are over by the transaction's clock.</param>
internal sealed record HeldMark(string Status, DateTime? DeletedAt, DateTime? PurgeAfter, Guid? DeletedBy, bool? IsDue);
