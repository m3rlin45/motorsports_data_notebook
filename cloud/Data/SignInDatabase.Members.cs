namespace InfernoCloud.Data;

// The members page (#434 B4, B9; slice 6): who is in a team and who is invited, read with a team's
// pass by a member the role lets see them; and the order in which a step of the page that changes
// something takes its locks.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// The members page read (#434 B4, B9; slice 6), with a team's pass that is unexpired: the
    /// pass's account's row is shared and the pass read again (see the class's remarks), then the
    /// account's live membership of the pass's team is read again with its role, since a pass
    /// carries no role. An owner or an admin is answered every live member and every pending
    /// invitation of the team, the team's people who may be invited again (none removed, none a
    /// member, none invited), and the support list a team may let support in from (#434 B9); an engineer, the pending invitations they made and nothing else
    /// (#433, ruling 93); any other role is refused. It takes no lock beyond the account's share:
    /// a role changed while it reads can be answered once more as it was when it began.
    /// </summary>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <returns>What the page shows, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<MembersPage>> ReadMembersAsync(byte[] pass, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldPassAsync(transaction, pass) is not { IsOpen: true, TeamId: { } team } held)
                {
                    return Refuse<MembersPage>("the pass is not a team's pass that is unexpired");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(team, held.UserId)) is not { } actor)
                {
                    return Refuse<MembersPage>("the account has no live membership of the pass's team");
                }

                switch (actor.Role)
                {
                    case "owner" or "admin":
                        var members = await transaction.ReadAsync(SignInSql.MembersOfTeam, new TeamAt(team));
                        var invited = await transaction.ReadAsync(SignInSql.PendingInvitations, new TeamAt(team));
                        var people = await transaction.ReadAsync(SignInSql.InvitablePeople, new TeamAt(team));
                        var support = await transaction.ReadAsync(SignInSql.SupportPeople, None.Value);
                        return new SignInStep<MembersPage>.Done(
                            new MembersPage.Whole(
                                actor.Role,
                                [.. members.Select(MemberOf)],
                                [.. invited.Select(row => InvitationOf(row, actor))],
                                [.. people.Select(row => new InvitablePerson(row.Id, row.Name))],
                                [.. support.Select(row => new SupportPerson(row.Id, row.Name))]
                            )
                        );
                    case "engineer":
                        var own = await transaction.ReadAsync(SignInSql.PendingInvitationsBy, new InvitationsBy(team, actor.PersonId));
                        return new SignInStep<MembersPage>.Done(
                            new MembersPage.OwnInvitations(actor.Role, actor.Scoped, [.. own.Select(row => InvitationOf(row, actor))])
                        );
                    default:
                        return Refuse<MembersPage>($"the account is {actor.Role} in the pass's team, for whom the members page does not open");
                }
            },
            cancel
        );

    /// <summary>
    /// The locks of a step of the members page that changes something, in the one order every such
    /// step takes them (the class's remarks): a plain read of the pass names its account and its
    /// team; then every account the step names, in the order of their ids, each in its own mode:
    /// the pass's account shared (<see cref="SignInSql.ShareAccount"/>) unless the step names it
    /// with a stronger hold, every other account as <paramref name="others"/> says; then the pass
    /// read again, which must still be unexpired and the same team's; then the team's lock
    /// (<see cref="SignInSql.HoldTeam"/>), asked once more where the owner changed while it
    /// waited; then the account's live membership of the team, shared, with its role, as it is
    /// after any hand-over waited on (a statement of its own, read after the team's lock). The
    /// accounts' order keeps two steps that name each other's accounts from waiting on each
    /// other; the team's lock puts every such step of one team in a line. Where the team was
    /// handed over twice while the step waited, the second ask can find no owner either, and the
    /// step is refused: it is asked again by its person.
    /// </summary>
    /// <remarks>
    /// For the steps that take these locks:
    /// <list type="bullet">
    /// <item>the others are named by the caller from a read made before any lock, so a step that
    /// changes a membership reads again, under the locks, that the membership still is that
    /// account's and this team's, and refuses otherwise;</item>
    /// <item>the team's lock is never taken after an invitation's row: a step that takes both takes
    /// the team first;</item>
    /// <item>a step over several teams takes all its accounts first, then the teams' locks in the
    /// order of the teams' ids; an account's deletion takes none, its account's hold being enough
    /// (<see cref="DeleteAccountAsync"/>).</item>
    /// <item>an invitation accepted by an account that exists takes the same order by its own steps (<see cref="AcceptWithAccountAsync"/>).</item>
    /// </list>
    /// </remarks>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="others">
    /// The other accounts the step holds, each once, with <see cref="SignInSql.HoldAccount"/> or
    /// <see cref="SignInSql.HoldAccountWhole"/>, or shares with <see cref="SignInSql.ShareAccount"/>
    /// where it only writes a row that points at the account: that row's key share, taken after the
    /// team's lock, would otherwise wait there on a step that holds the account first.
    /// </param>
    /// <returns>Who acts, or null where the pass is not a live team pass, an account named is gone, the team has no owner, or the account is no live member of it.</returns>
    internal static async Task<ActingMember?> HoldMembersStepAsync(Transaction transaction, byte[] pass, IReadOnlyList<AccountHold> others)
    {
        var at = new PassAt(pass);
        if (await transaction.ReadOptionalAsync(SignInSql.PassOf, at) is not { TeamId: { } team } named)
        {
            return null;
        }

        var holds = others.ToDictionary(other => other.Account, other => other.Hold);
        holds.TryAdd(named.UserId, SignInSql.ShareAccount);
        foreach (var (account, hold) in holds.OrderBy(each => each.Key))
        {
            if (await transaction.ReadOptionalAsync(hold, new AccountId(account)) is null)
            {
                return null;
            }
        }

        if (await transaction.ReadOptionalAsync(SignInSql.PassOf, at) is not { IsOpen: true } held || held.TeamId != team || held.UserId != named.UserId)
        {
            return null;
        }

        if (
            await transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(team)) is null
            && await transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(team)) is null
        )
        {
            return null;
        }

        return await transaction.ReadOptionalAsync(SignInSql.HoldActingMember, new MemberAt(team, named.UserId)) is { } actor
            ? new ActingMember(named.UserId, team, actor.Id, actor.PersonId, actor.Role, actor.Scoped)
            : null;
    }

    private static Member MemberOf(MemberRow row) =>
        new(
            row.Id,
            row.Name,
            row.Role,
            row.Scoped,
            row.Email,
            row.SupportReason,
            Utc(row.EndsAt),
            Utc(row.LastSeenAt),
            Utc(row.RecoveredAt),
            row.ByOperator,
            row.SupportName
        );

    private static PendingInvitation InvitationOf(PendingInvitationRow row, ActingMemberRow reader) =>
        new(
            row.Id,
            row.Email,
            row.Role,
            row.Scoped,
            row.GuardianConsent,
            row.PersonName,
            row.InvitedByName,
            Utc(row.ExpiresAt),
            MayRevoke(reader.Role, reader.PersonId, row.Role, row.InvitedBy)
        );

    private static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));

    private static DateTimeOffset? Utc(DateTime? at) => at is { } given ? Utc(given) : null;
}

/// <summary>An account a step of the members page holds beside the pass's own, and how (<see cref="SignInDatabase.HoldMembersStepAsync"/>).</summary>
/// <param name="Hold"><see cref="SignInSql.HoldAccount"/>, <see cref="SignInSql.HoldAccountWhole"/> or <see cref="SignInSql.ShareAccount"/>.</param>
internal sealed record AccountHold(Guid Account, Statement<AccountId, AccountRow> Hold);

/// <summary>Who acts on the members page: the account, the team, its membership and person there, its role and whether it is scoped, as read under the step's locks.</summary>
internal sealed record ActingMember(Guid Account, Guid Team, Guid Membership, Guid Person, string Role, bool Scoped);

/// <summary>What the members page shows, by the role of who reads it.</summary>
public abstract record MembersPage
{
    private MembersPage() { }

    /// <summary>An owner's or an admin's: every live member, every pending invitation, the people who may be invited again, and the support list.</summary>
    public sealed record Whole(
        string Role,
        IReadOnlyList<Member> Members,
        IReadOnlyList<PendingInvitation> Invitations,
        IReadOnlyList<InvitablePerson> People,
        IReadOnlyList<SupportPerson> SupportPeople
    ) : MembersPage;

    /// <summary>
    /// An engineer's: whether they are scoped, so that the page can say every invitation they make
    /// is scoped too, and the pending invitations they made, and nothing else (#433, ruling 93).
    /// An owner and an admin are never scoped.
    /// </summary>
    public sealed record OwnInvitations(string Role, bool Scoped, IReadOnlyList<PendingInvitation> Invitations) : MembersPage;
}

/// <summary>A live member as the members page shows them.</summary>
/// <param name="Address">The account's address; null where no account has the membership's id.</param>
/// <param name="SupportReason">A support membership's reason; null for any other.</param>
/// <param name="EndsAt">When the membership ends; null where it does not.</param>
/// <param name="LastActive">The latest last use of the account's sign-ins to the team; null where it has none.</param>
/// <param name="LastRecovered">The account's last recovery; null where it was never recovered.</param>
/// <param name="ByOperator">Whether the operator let a support membership in (a break-glass), not the team.</param>
/// <param name="SupportName">
/// A support membership's name on the support list (its latest row there, which the operator
/// writes), never the person's name, which the web server can write; null for any other membership
/// and where the account was never on the list.
/// </param>
public sealed record Member(
    Guid Membership,
    string Name,
    string Role,
    bool Scoped,
    string? Address,
    string? SupportReason,
    DateTimeOffset? EndsAt,
    DateTimeOffset? LastActive,
    DateTimeOffset? LastRecovered,
    bool ByOperator,
    string? SupportName
);

/// <summary>A pending invitation as the members page shows it.</summary>
/// <param name="GuardianConsent">Whether it carries a guardian's consent: the mark, never when or by whom.</param>
/// <param name="Person">The name of the person it names; null where it names none.</param>
/// <param name="InvitedBy">The name of the person who invited; null where the id names nobody, or there is none.</param>
/// <param name="MayRevoke">Whether the member who reads may revoke it (<see cref="SignInDatabase.MayRevoke"/>).</param>
public sealed record PendingInvitation(
    Guid Invitation,
    string Address,
    string Role,
    bool Scoped,
    bool GuardianConsent,
    string? Person,
    string? InvitedBy,
    DateTimeOffset ExpiresAt,
    bool MayRevoke
);

/// <summary>A person of the team who may be invited again: not removed, with no membership and no pending invitation.</summary>
public sealed record InvitablePerson(Guid Person, string Name);

/// <summary>A person on the support list a team may let in (#434 B9): the list's id and the name teams are shown.</summary>
public sealed record SupportPerson(Guid Id, string Name);
