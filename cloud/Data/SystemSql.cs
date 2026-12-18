namespace InfernoCloud.Data;

/// <summary>
/// The statements of the job runner (#434 B8), sent as its role (<see cref="SystemDatabase.Role"/>).
/// None acts for a team or an account: each crosses every account by design, and reads or writes
/// no team table.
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
/// row's own ceremonies, which a recovery's deletion takes with it by the key's cascade. The role
/// reads only the columns these statements test (Policies.cs). A runner taken over could delete
/// rows that are still live, which signs people out and starts the counts of recoveries and
/// changes of address again; it can make or change nothing, and only the runner's own account, or
/// the pipeline that builds its image, reaches it.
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
    /// A sign-in's last use whose sign-in is gone: the first by the sign-in's id. The use has no
    /// key to the sign-in (0001: a request held open would otherwise keep the sign-in from being
    /// ended), so it does not go by a cascade. A sign-in and its use are made in one transaction,
    /// and an account's deletion deletes its sign-ins' uses before the sign-ins; this finds what
    /// anything else leaves. A sign-in once gone does not come back.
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
}

/// <summary>What a statement of the sweep did (<see cref="SystemSql"/>).</summary>
/// <param name="Picked">The row it picked as due; null where nothing of its kind is due.</param>
/// <param name="Gone">The row it deleted; null where it deleted none, the row picked having gone or stopped being due while the delete waited for it.</param>
internal sealed record SweptRow(Guid? Picked, Guid? Gone);
