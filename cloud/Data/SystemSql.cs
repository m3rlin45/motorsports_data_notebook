namespace InfernoCloud.Data;

/// <summary>
/// The statements of the job runner (#434 B8), sent as its role (<see cref="SystemDatabase.Role"/>).
/// None acts for a team or an account: the sweep crosses every account by design and reads or
/// writes no team table; the clearing of closed invitations' addresses and the deletion of audit
/// entries past their 180 days go through the teams one at a time, each statement bound to its
/// team. The operator's records past their ages and the support reader's entries past their 180
/// days are deleted by functions of the guard's, which the runner calls by the way in
/// (SystemDatabase).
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

    internal static readonly Statement<None, SweptRow> SweepCeremony = Statement<None, SweptRow>.Write(
        Security.Ordinary,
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

    internal static readonly Statement<None, SweptRow> SweepPass = Statement<None, SweptRow>.Write(
        Security.Ordinary,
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

    internal static readonly Statement<None, SweptRow> SweepCode = Statement<None, SweptRow>.Write(
        Security.Ordinary,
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

    internal static readonly Statement<None, SweptRow> SweepRecovery = Statement<None, SweptRow>.Write(
        Security.Ordinary,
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

    internal static readonly Statement<None, SweptRow> SweepAddressChange = Statement<None, SweptRow>.Write(
        Security.Ordinary,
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

    // A sign-in ended over 30 days ago (`SystemDatabase.SignInKept`), revoked (signed out, or ended by a recovery,
    // a removal or an account's step) or past its end: the oldest by id. The account's security events say when it
    // signed in and out. One that only went unused, which the guard refuses 30 days after its last use, waits for
    // its end, at most 90 days after it was made, so the role reads no last use. Neither time moves back once
    // past: no step clears a revocation or moves an end later. The trigger on the table (sign_in_delete) refuses
    // the role any other sign-in. Nothing holds a key to a sign-in; a pass is the account's and goes by its own
    // age. Its last use, which has no key to it, goes by the next kind in the same run: deleted here too, the
    // statement would hold the sign-in and then wait for the use, where an account's deletion holds the uses and
    // then waits for the sign-ins.
    internal static readonly Statement<None, SweptRow> SweepSignIn = Statement<None, SweptRow>.Write(
        Security.Ordinary,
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

    // A sign-in's last use whose sign-in is gone: the first by the sign-in's id. The use has no key to the sign-in
    // (0001: a request held open would otherwise keep the sign-in from being ended), so it does not go by a
    // cascade. A sign-in and its use are made in one transaction, and an account's deletion deletes its sign-ins'
    // uses before the sign-ins; this finds what anything else leaves, the sweep's own sign-ins ended over 30 days
    // ago among them, in the same run. A sign-in once gone does not come back.
    internal static readonly Statement<None, SweptRow> SweepSignInUse = Statement<None, SweptRow>.Write(
        Security.Ordinary,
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

    internal static readonly Statement<TeamAfter, RegistryTeam> NextTeam = Statement<TeamAfter, RegistryTeam>.Read(
        "select id from operator.team where id > @After order by id limit 1"
    );

    // The team's invitations not accepted, revoked or expired, and made over 25 hours ago: their address cleared,
    // in one update. An address's invitations are counted over the last 24 hours (Invitations.cs), the team's and
    // the environment's by their rows whatever their address, and nothing else reads the address of an invitation
    // that is not pending, so one this old is read by nothing. The role cannot read an address (Policies.cs): its
    // policy on the update leaves out the invitations whose address is cleared already, which are not written
    // again, and its policies let it see only such invitations and write nothing but a null address. The condition
    // is written here as well, as the policies have it, so that the statement says on its own what it clears: an
    // invitation accepted while the update waited for it is left as the acceptance left it (an acceptance clears
    // the address itself) by either. It answers how many it cleared. A team makes at most ten invitations a day
    // (Invitations.cs), so what one update holds is at most what that allows since the last run, and at the first
    // run since invitations began.
    internal static readonly Statement<None, None> ClearInvitationAddresses = Statement<None, None>.Write(
        Security.Ordinary,
        """
        update team.invitation set email = null
        where team_id = @team and accepted_at is null
            and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours'
        """
    );

    internal static readonly Statement<AtMost, None> DeleteAgedAuditEntries = Statement<AtMost, None>.Write(
        Security.Ordinary,
        """
        delete from team.audit_outbox
        where team_id = @team and now() - at > interval '180 days'
            and id in (select id from team.audit_outbox where team_id = @team and now() - at > interval '180 days' limit @Most)
        """
    );
}

internal sealed record AtMost(int Most);

internal sealed record TeamAfter(Guid After);

internal sealed record RegistryTeam(Guid Id);

internal sealed record SweptRow(Guid? Picked, Guid? Gone);
