namespace InfernoCloud.Data;

public sealed partial class SignInDatabase
{
    public Task<SignInStep<MembersPage>> ReadMembersAsync(Permission asks, byte[] pass, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldPassAsync(transaction, pass) is not { IsOpen: true, TeamId: { } team } held)
                {
                    return Refuse<MembersPage>("the pass is not a team's pass that is unexpired");
                }

                if (await ActingAsync(transaction, asks, team, held.UserId) is not { } actor)
                {
                    return Refuse<MembersPage>("the account has no live membership of the pass's team");
                }

                return new SignInStep<MembersPage>.Done(await MembersPageAsync(transaction, team, actor));
            },
            cancel
        );

    private static async Task<MembersPage> MembersPageAsync(Transaction transaction, Guid team, ActingMemberRow actor)
    {
        if (actor.Role == "engineer")
        {
            var own = await transaction.ReadAsync(SignInSql.PendingInvitationsBy, new InvitationsBy(team, actor.PersonId));
            return new MembersPage.OwnInvitations(actor.Role, actor.Scoped, [.. own.Select(row => InvitationOf(row, actor))]);
        }

        var members = await transaction.ReadAsync(SignInSql.MembersOfTeam, new TeamAt(team));
        var invited = await transaction.ReadAsync(SignInSql.PendingInvitations, new TeamAt(team));
        var people = await transaction.ReadAsync(SignInSql.InvitablePeople, new TeamAt(team));
        var support = await transaction.ReadAsync(SignInSql.SupportPeople, None.Value);
        return new MembersPage.Whole(
            actor.Role,
            [.. members.Select(MemberOf)],
            [.. invited.Select(row => InvitationOf(row, actor))],
            [.. people.Select(row => new InvitablePerson(row.Id, row.Name))],
            [.. support.Select(row => new SupportPerson(row.Id, row.Name))]
        );
    }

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
    /// <param name="asks">The declaration of the step's route, which the acting member is held to under the locks.</param>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="others">
    /// The other accounts the step holds, each once, with <see cref="SignInSql.HoldAccount"/> or
    /// <see cref="SignInSql.HoldAccountWhole"/>, or shares with <see cref="SignInSql.ShareAccount"/>
    /// where it only writes a row that points at the account: that row's key share, taken after the
    /// team's lock, would otherwise wait there on a step that holds the account first.
    /// </param>
    /// <returns>Who acts, or null where the pass is not a live team pass, an account named is gone, the team has no owner, or the account is no live member of it.</returns>
    internal static async Task<ActingMember?> HoldMembersStepAsync(Transaction transaction, Permission asks, byte[] pass, IReadOnlyList<AccountHold> others)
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

        return Admitted(asks, await transaction.ReadOptionalAsync(SignInSql.HoldActingMember, new MemberAt(team, named.UserId))) is { } actor
            ? new ActingMember(named.UserId, team, actor.Id, actor.PersonId, actor.Role, actor.Scoped)
            : null;
    }

    // Who acts, read without a lock; null where the account is no live member of the team.
    private static async Task<ActingMemberRow?> ActingAsync(Transaction transaction, Permission asks, Guid team, Guid account) =>
        Admitted(asks, await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(team, account)));

    private static ActingMemberRow? Admitted(Permission asks, ActingMemberRow? actor) =>
        actor is null || asks.Admits(actor.Role, actor.Scoped)
            ? actor
            : throw new RoleRefused($"the account is {actor.Role}{(actor.Scoped ? ", scoped," : "")} in the pass's team, whom the route does not admit");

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

internal sealed record AccountHold(Guid Account, Statement<AccountId, AccountRow> Hold);

internal sealed record ActingMember(Guid Account, Guid Team, Guid Membership, Guid Person, string Role, bool Scoped);

public abstract record MembersPage
{
    private MembersPage() { }

    public sealed record Whole(
        string Role,
        IReadOnlyList<Member> Members,
        IReadOnlyList<PendingInvitation> Invitations,
        IReadOnlyList<InvitablePerson> People,
        IReadOnlyList<SupportPerson> SupportPeople
    ) : MembersPage;

    // An engineer's: whether they are scoped, so that the page can say every invitation they make is scoped too,
    // and the pending invitations they made, and nothing else (#433, ruling 93). An owner and an admin are never
    // scoped.
    public sealed record OwnInvitations(string Role, bool Scoped, IReadOnlyList<PendingInvitation> Invitations) : MembersPage;
}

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

public sealed record InvitablePerson(Guid Person, string Name);

public sealed record SupportPerson(Guid Id, string Name);
