namespace InfernoCloud.Data;

/// <summary>
/// The sign-in service's statements that cross teams by design (#443 K10.4), each read by the
/// owner: a statement here reads or writes rows of more than one team, so it is not held to
/// <c>@team</c> by the statement check, and nothing else of the service's may be. A statement is
/// added here only with the reason it must cross.
/// </summary>
internal static class SignInAcrossTeamsSql
{
    /// <summary>
    /// Whether any team has a pending invitation to the address that has not expired nor been
    /// revoked. It crosses teams because no account may take such an address by a change of
    /// address, whichever team invited it: an invitation is accepted by the account that has its
    /// address (#433, ruling 97), so an account that took it would join that team, invited by
    /// nobody.
    /// </summary>
    internal static readonly Statement<Address, Taken> PendingInvitationOfAddress = Statement<Address, Taken>.Of(
        """
        select exists (
            select from team.invitation
            where email = @Email and accepted_at is null and expires_at > now() and revoked_at is null
        ) as is_taken
        """
    );

    /// <summary>
    /// How many invitations of every team were made from a time on, make-team's among them, and how
    /// many owners and admins were mailed of a break-glass, which share the invitations' ceiling: the
    /// environment's day of invitations (#433, ruling 98). It crosses teams because the day is the
    /// mail plan's, which every team's invitations and every break-glass share: it counts rows and
    /// reads nothing of them.
    /// </summary>
    internal static readonly Statement<Since, Counted> Invitations = Statement<Since, Counted>.Of(
        """
        select (select count(*) from team.invitation where created_at >= @From)
            + (select count(*) from account.user_security_event where kind = 'told of a break-glass' and at >= @From) as count
        """
    );

    /// <summary>
    /// How many invitations of every team to an address were made from a time on, whatever came of
    /// each since but an acceptance, which clears the address: the address's count (#433, ruling
    /// 98). It crosses teams because the count is the address's, whichever team invites it, so that
    /// no number of teams mails one address more: it counts rows and reads nothing of them, and the
    /// answer to a count that is reached says nothing of which team made them.
    /// </summary>
    internal static readonly Statement<AddressSince, Counted> InvitationsToAddress = Statement<AddressSince, Counted>.Of(
        "select count(*) as count from team.invitation where email = @Email and created_at >= @From"
    );

    /// <summary>
    /// The teams an account has a live membership of (not ended, its person not removed, the team
    /// active), with their names and the account's role, by name. It crosses teams because a
    /// sign-in names no team until the user picks one of these (#434 B2): it reads the account's
    /// own memberships and the registry's names of their teams, and nothing of any other account.
    /// </summary>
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

    /// <summary>
    /// The teams an account has a live membership of (not ended, its person not removed) that are
    /// marked for deletion, deleted or being purged (#433, rulings 107 and 108; 0010), with their
    /// names, the account's role, the status and the mark's two times, by name. It crosses teams for
    /// the reason <see cref="TeamsOfAccount"/> does: the sign-in page shows the account's marked
    /// teams beside those it can pick, which cannot be picked, and the account's page lists those
    /// it owns, which it can restore. It reads the account's own memberships and the registry's rows
    /// of their teams, and nothing of any other account.
    /// </summary>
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

    /// <summary>
    /// The account's live memberships (not ended, its person not removed, the team active), each
    /// with its team. It crosses teams because a recovery and a change of address are the
    /// account's, and every team the account is a live member of is told of each (#434, "The email
    /// address, and recovery": a recovery is shown to the owner and admins of the user's teams;
    /// #433, ruling 100: a change of address is written to the audit log of each of its teams): it
    /// reads the account's own memberships and nothing of any other account. The audit rows
    /// themselves are written one team at a time, each bound to its team
    /// (<see cref="SignInSql.AuditRecovery"/>, <see cref="SignInSql.AuditAddressChange"/>).
    /// </summary>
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

    /// <summary>
    /// Every membership of an account, in every team, live or not (ended, a support membership, its
    /// person removed): what a deletion of the account reads under the account's own hold, which
    /// every step that writes a membership of an existing account takes first, before it writes
    /// anything (#434 B8; #443 K8). It crosses teams because an account is
    /// deleted from all of its teams at once, all or nothing: one that owns a team refuses the
    /// whole deletion. It reads the account's own memberships and nothing of any other account.
    /// </summary>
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

    /// <summary>
    /// Every membership of an account deleted, in every team, and never an owner's: an account's
    /// deletion (#434 B8; #443 K8). It crosses teams because the account leaves every team it is
    /// in at once, the example this file's rule was written for. The caller has read them under
    /// the account's lock (<see cref="MembershipsOfAccountToDelete"/>) and checks that as many
    /// went; the trigger writes each team's audit row, naming the account as who acted.
    /// </summary>
    internal static readonly MembershipWrite<AccountId> DeleteMembershipsOfAccount = new(
        Statement<AccountId, None>.Of("delete from team.membership where user_id = @Id and role <> 'owner'")
    );

    /// <summary>
    /// Every support membership of an account, in every team, live or ended, by team, with the
    /// team's name and whether it is a live break-glass (the operator's, not ended), whose end the
    /// operator's log is given: what a removal from the support list reads under the account's hold
    /// and the list row's (#434 B9). It crosses teams because a person taken off the list is let out of
    /// every team that let them in, at once, the operator naming no team: it reads the account's
    /// own support memberships and nothing of any other account. Each is then removed one team at a
    /// time, under that team's lock, by a statement bound to the team
    /// (<see cref="SignInSql.EndSupportMembership"/>).
    /// </summary>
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

/// <summary>An address's rows from a time on.</summary>
internal sealed record AddressSince(string Email, DateTimeOffset From);

/// <summary>A membership of an account's, as its deletion reads it: the team, the membership, the person and the role.</summary>
internal sealed record MembershipToDelete(Guid TeamId, Guid Id, Guid PersonId, string Role);

/// <summary>A team an account is a member of, with its name and the account's role there.</summary>
public sealed record TeamOfAccount(Guid Id, string Name, string Role);

/// <summary>A team an account is a member of that is marked for deletion (#433, ruling 107).</summary>
/// <param name="Id">The team.</param>
/// <param name="Name">Its name.</param>
/// <param name="Role">The account's role there.</param>
/// <param name="Status">deleted, or purging once the job runner has taken it to be purged.</param>
/// <param name="DeletedAt">When it was marked (UTC).</param>
/// <param name="PurgeAfter">When its 14 days end (UTC): it can be restored until then.</param>
public sealed record MarkedTeamOfAccount(Guid Id, string Name, string Role, string Status, DateTime DeletedAt, DateTime PurgeAfter);

/// <summary>A membership of an account's, and its team.</summary>
internal sealed record MembershipOfAccount(Guid TeamId, Guid Id);

/// <summary>A support membership of an account's, its team and the team's name.</summary>
internal sealed record SupportMembershipOfAccount(Guid TeamId, Guid Id, string TeamName, bool IsBreakGlass);
