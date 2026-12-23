namespace InfernoCloud.Data;

// The sign-in service's statements that cross teams by design (#443 K10.4), each read by the owner: a statement
// here reads or writes rows of more than one team, so it is not held to `@team` by the statement check, and
// nothing else of the service's may be. A statement is added here only with the reason it must cross.
internal static class SignInAcrossTeamsSql
{
    // Whether any team has a pending invitation to the address that has not expired nor been revoked. It crosses
    // teams because no account may take such an address by a change of address, whichever team invited it: an
    // invitation is accepted by the account that has its address (#433, ruling 97), so an account that took it
    // would join that team, invited by nobody.
    internal static readonly Statement<Address, Taken> PendingInvitationOfAddress = Statement<Address, Taken>.Of(
        """
        select exists (
            select from team.invitation
            where email = @Email and accepted_at is null and expires_at > now() and revoked_at is null
        ) as is_taken
        """
    );

    // A test team's are left out, since they are held and not mailed (#977): by the team's flag, as an invitation
    // accepted has no address.
    internal static readonly Statement<Since, Counted> Invitations = Statement<Since, Counted>.Of(
        """
        select (select count(*) from team.invitation i where i.created_at >= @From
                and not exists (select from operator.team t where t.id = i.team_id and t.is_test))
            + (select count(*) from account.user_security_event where kind = 'told of a break-glass' and at >= @From) as count
        """
    );

    internal static readonly Statement<AddressSince, Counted> InvitationsToAddress = Statement<AddressSince, Counted>.Of(
        "select count(*) as count from team.invitation where email = @Email and created_at >= @From"
    );

    internal static readonly Statement<AccountId, TeamOfAccount> TeamsOfAccount = Statement<AccountId, TeamOfAccount>.Of(
        """
        select o.id, o.name, m.role
        from team.membership m
        join team.person p on p.team_id = m.team_id and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = m.team_id and o.status = 'active'
        where m.user_id = @Id and (m.ends_at is null or m.ends_at > now())
        order by o.name, o.id
        """
    );

    internal static readonly Statement<AccountId, MarkedTeamOfAccount> MarkedTeamsOfAccount = Statement<AccountId, MarkedTeamOfAccount>.Of(
        """
        select o.id, o.name, m.role, o.status, o.deleted_at, o.purge_after
        from team.membership m
        join team.person p on p.team_id = m.team_id and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = m.team_id and o.status in ('deleted', 'purging')
        where m.user_id = @Id and (m.ends_at is null or m.ends_at > now())
        order by o.name, o.id
        """
    );

    internal static readonly Statement<AccountId, MembershipOfAccount> LiveMembershipsOfAccount = Statement<
        AccountId,
        MembershipOfAccount
    >.Of(
        """
        select m.team_id, m.id
        from team.membership m
        join team.person p on p.team_id = m.team_id and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = m.team_id and o.status = 'active'
        where m.user_id = @Id and (m.ends_at is null or m.ends_at > now())
        order by m.team_id
        """
    );

    internal static readonly Statement<AccountId, MembershipToDelete> MembershipsOfAccountToDelete = Statement<
        AccountId,
        MembershipToDelete
    >.Of(
        """
        select m.team_id, m.id, m.person_id, m.role
        from team.membership m
        where m.user_id = @Id
        order by m.team_id, m.id
        """
    );

    // Every membership of an account deleted, in every team, and never an owner's: an account's deletion (#434 B8;
    // #443 K8). It crosses teams because the account leaves every team it is in at once, the example this file's
    // rule was written for. The caller has read them under the account's lock (`MembershipsOfAccountToDelete`) and
    // checks that as many went; the trigger writes each team's audit row, naming the account as who acted.
    internal static readonly MembershipWrite<AccountId> DeleteMembershipsOfAccount = new(
        Statement<AccountId, None>.Of("delete from team.membership where user_id = @Id and role <> 'owner'")
    );

    internal static readonly Statement<AccountId, SupportMembershipOfAccount> SupportMembershipsOfAccount = Statement<
        AccountId,
        SupportMembershipOfAccount
    >.Of(
        """
        select m.team_id, m.id, o.name as team_name, m.by_operator and (m.ends_at is null or m.ends_at > now()) as is_break_glass
        from team.membership m
        join operator.team o on o.id = m.team_id
        where m.user_id = @Id and m.support_reason is not null
        order by m.team_id, m.id
        """
    );
}

internal sealed record AddressSince(string Email, DateTimeOffset From);

internal sealed record MembershipToDelete(Guid TeamId, Guid Id, Guid PersonId, string Role);

public sealed record TeamOfAccount(Guid Id, string Name, string Role);

public sealed record MarkedTeamOfAccount(Guid Id, string Name, string Role, string Status, DateTime DeletedAt, DateTime PurgeAfter);

internal sealed record MembershipOfAccount(Guid TeamId, Guid Id);

internal sealed record SupportMembershipOfAccount(Guid TeamId, Guid Id, string TeamName, bool IsBreakGlass);
