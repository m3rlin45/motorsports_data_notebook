using System.Globalization;
using System.Text;

namespace InfernoCloud.Data;

// Support let in by a team (#434 B9): a person of Inferno Racing on the operator's support list,
// let in to a team as a viewer by its owner or an admin, with a reason and an end at most 72 hours
// away; and the list itself, which the operator's command support-person keeps.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// Support let in to a team, with a team's pass, in one transaction (#434 B9). The reason and
    /// the hours are held to <see cref="SupportGrants"/> first. A plain read of the pass names the
    /// team, of the reader's membership says they are its owner or an admin, and of the support list
    /// names the account of the person picked, which must exist. Then the step's locks are taken
    /// (<see cref="HoldMembersStepAsync"/>), that account held as a removal holds it
    /// (<see cref="SignInSql.HoldAccount"/>), and the actor's role read again; the person is read
    /// again on the list, shared (<see cref="SignInSql.HoldSupportPerson"/>), and the account's
    /// membership of the team, live or ended, held for update. A support membership that has ended
    /// is removed; any other membership refuses the step. Then, named to the database by the
    /// actor's person, so that the trigger's audit row names who let support in, with the reason
    /// and the end: the team's person of this support person, found by the list's id it keeps
    /// (<see cref="SignInSql.SupportTeamPerson"/>, not removed, whether or not a membership still
    /// names it) or else made with it ("Inferno Racing support (name)"), so that a team has one;
    /// the membership (a viewer, never scoped, ending the
    /// hours given after the transaction's start by the database's own clock), and the support
    /// account's event, naming the team and the end. Nobody is mailed.
    /// </summary>
    /// <remarks>
    /// The support account is held before anything is written, as a removal from the list, an
    /// account's deletion and a sign-in that picks the team take it first: a second grant of the
    /// account waits and then finds the membership live; a removal from the list waits, or is
    /// waited for and then found on the list no more; a deletion waits and then deletes the
    /// membership with the rest, or is waited for and then refuses the step, the account gone; a
    /// sign-in that picks the team waits and then finds the membership. The team's lock puts the
    /// step in line with every other step of the members page, so an actor demoted or removed
    /// meanwhile is read as they are after.
    /// </remarks>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="supportPerson">The person on the support list, by the list's id.</param>
    /// <param name="reason">Why, as the team wrote it: what support is to look at.</param>
    /// <param name="hours">How many hours it lasts, 1 to 72.</param>
    /// <returns>The membership made and when it ends, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<SupportGranted>> GrantSupportAsync(byte[] pass, Guid supportPerson, string reason, int hours, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (SupportGrants.Refusal(reason, hours) is { } refused)
                {
                    return Refuse<SupportGranted>(refused);
                }

                if (await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass)) is not { IsOpen: true, TeamId: { } team, UserId: var reader })
                {
                    return Refuse<SupportGranted>("the pass is not a team's pass that is unexpired");
                }

                // Read without a lock, so that a reader who may let nobody in has no account held
                // for them; the step's locks read the role again.
                if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(team, reader)) is not { Role: "owner" or "admin" })
                {
                    return Refuse<SupportGranted>("the pass's account is no live owner or admin of its team");
                }

                // Without a lock as well: the list's row is shared only once the account is held,
                // after it, as a removal from the list takes them.
                if (await transaction.ReadOptionalAsync(SignInSql.SupportPerson, new SupportPersonId(supportPerson)) is not { } listed)
                {
                    return Refuse<SupportGranted>("nobody on the support list has the id");
                }

                if (!(await transaction.ReadOneAsync(SignInSql.AccountExists, new AccountId(listed.UserId))).IsTaken)
                {
                    return Refuse<SupportGranted>("the support person's account is gone");
                }

                if (await HoldMembersStepAsync(transaction, pass, [new AccountHold(listed.UserId, SignInSql.HoldAccount)]) is not { } actor)
                {
                    return Refuse<SupportGranted>("the pass, the support account or the actor's live membership did not hold under the step's locks");
                }

                if (actor.Role is not ("owner" or "admin"))
                {
                    return Refuse<SupportGranted>($"the actor is {actor.Role}, who may let nobody in");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldSupportPerson, new SupportPersonOf(supportPerson, listed.UserId)) is null)
                {
                    return Refuse<SupportGranted>("the support person was taken off the list while the step took its locks");
                }

                var existing = await transaction.ReadOptionalAsync(SignInSql.MembershipOfAccountInTeam, new MemberAt(team, listed.UserId));
                if (existing is { IsEndedSupport: false })
                {
                    return Refuse<SupportGranted>("the support account has a membership of the team that is no ended support membership");
                }

                await transaction.ActAsAsync(Actor.Person(actor.Person));
                if (
                    existing is { } ended
                    && await transaction.RunAsync(SignInSql.DeleteEndedSupportMembership, new MembershipGoneOf(team, ended.Id, listed.UserId)) != 1
                )
                {
                    transaction.Abandon();
                    return Refuse<SupportGranted>("the ended support membership read under the step's locks was not the one removed");
                }

                // Every way into the team the account still holds, ended, as a removal ends them,
                // after the membership and with the account held: a support membership that ended
                // by its time revoked nothing (the guard refuses its sign-ins by its end alone), and
                // the membership made below would make them good again.
                var account = new AccountInTeam(team, listed.UserId);
                var waysIn =
                    (await transaction.ReadAsync(SignInSql.RemoveTeamPasses, account)).Count
                    + (await transaction.ReadAsync(SignInSql.EndTeamCodes, account)).Count
                    + (await transaction.ReadAsync(SignInSql.EndTeamSignIns, account)).Count;

                // The team's person of this support person, found by the list's id it keeps; made,
                // with that id, where there is none (the first grant, or the person removed since).
                Guid person;
                if (await transaction.ReadOptionalAsync(SignInSql.SupportTeamPerson, new SupportPersonAt(team, supportPerson)) is { } kept)
                {
                    person = kept.Id;
                }
                else
                {
                    person = Guid.CreateVersion7();
                    await transaction.RunAsync(
                        SignInSql.MakeSupportTeamPerson,
                        new NewSupportTeamPerson(team, person, SupportGrants.PersonName(listed.Name), supportPerson)
                    );
                }

                var membership = Guid.CreateVersion7();
                await transaction.RunAsync(
                    SignInSql.InsertSupportMembership,
                    new NewSupportMembership(team, membership, person, listed.UserId, reason.Trim(), hours)
                );
                var ends =
                    (await transaction.ReadOneAsync(SignInSql.MembershipEnds, new MembershipOf(team, membership))).EndsAt
                    ?? throw new DatabaseException("a support membership was made with no end");
                var endsAt = new DateTimeOffset(DateTime.SpecifyKind(ends, DateTimeKind.Utc));
                var names = await transaction.ReadOneAsync(SignInSql.NamesOf, new PersonOf(team, actor.Person));
                await transaction.RunAsync(
                    SignInSql.RecordSupportGranted,
                    new SecurityEvent(Guid.CreateVersion7(), listed.UserId, $"let in to {names.TeamName} until {endsAt:yyyy-MM-dd HH:mm} UTC")
                );
                return new SignInStep<SupportGranted>.Done(new SupportGranted(team, membership, listed.UserId, supportPerson, endsAt, existing is not null, waysIn));
            },
            cancel
        );

    /// <summary>
    /// An account put on the support list (the operator's command, #434 B9), by its address, which
    /// must be an account's whose address is verified; the account's row is held, so that two runs
    /// for one account are one after the other, and an account on the list now is refused.
    /// </summary>
    /// <param name="address">The account's address, as an account keeps it.</param>
    /// <param name="name">The name teams are shown.</param>
    /// <returns>The list's row, or why not.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SupportAdding> AddSupportPersonAsync(string address, string name, CancellationToken cancel) =>
        database.InTransactionAsync<SupportAdding>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.RecoverableAccount, new Address(address)) is not { } account)
                {
                    return new SupportAdding.NoAccount();
                }

                if ((await transaction.ReadOneAsync(SignInSql.OnSupportList, new AccountId(account.Id))).IsTaken)
                {
                    return new SupportAdding.AlreadyOnList();
                }

                var id = Guid.CreateVersion7();
                await transaction.RunAsync(SignInSql.AddSupportPerson, new NewSupportPerson(id, account.Id, name));
                return new SupportAdding.Added(id);
            },
            cancel,
            Actor.Operator
        );

    /// <summary>
    /// A person taken off the support list (the operator's command, #434 B9), and let out of every
    /// team at once: a plain read of the list names the account, which is held
    /// (<see cref="SignInSql.HoldAccount"/>) where it still exists; the list's row is held for
    /// update and must still be on the list and that account's; the account's support memberships,
    /// live or ended, are read across teams, and each team's lock taken in the order of the teams'
    /// ids (<see cref="SignInSql.HoldTeam"/>). Then, named to the database as the operator, each
    /// membership is removed, the account's passes for each of those teams removed, its codes used
    /// and its sign-ins ended, an event written to the account for each team, and the row taken
    /// off the list. Last, before the commit, <paramref name="beforeCommit"/> is given the live
    /// break-glasses it ended (the operator's log's entries): what it throws rolls everything back.
    /// A grant takes the same account first, so the two are one after the other.
    /// </summary>
    /// <param name="id">The list's id.</param>
    /// <param name="beforeCommit">Given the live break-glasses ended, an empty list included, before the commit.</param>
    /// <returns>What was ended, or that nobody on the list has the id.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SupportRemoval> RemoveSupportPersonAsync(
        Guid id,
        Func<IReadOnlyList<BreakGlassEndedByRemoval>, Task> beforeCommit,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<SupportRemoval>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.SupportPerson, new SupportPersonId(id)) is not { } listed)
                {
                    return new SupportRemoval.NotOnList();
                }

                var hasAccount = await transaction.ReadOptionalAsync(SignInSql.HoldAccount, new AccountId(listed.UserId)) is not null;
                if (await transaction.ReadOptionalAsync(SignInSql.HoldSupportPersonWhole, new SupportPersonId(id)) is not { } held || held.UserId != listed.UserId)
                {
                    return new SupportRemoval.NotOnList();
                }

                var memberships = await transaction.ReadAsync(SignInAcrossTeamsSql.SupportMembershipsOfAccount, new AccountId(listed.UserId));
                var teams = memberships.GroupBy(each => each.TeamId).OrderBy(each => each.Key).ToList();
                foreach (var team in teams)
                {
                    await transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(team.Key));
                }

                int passes = 0, codes = 0, signIns = 0;
                foreach (var team in teams)
                {
                    foreach (var membership in team)
                    {
                        var gone = await transaction.RunAsync(SignInSql.EndSupportMembership, new MembershipGoneOf(team.Key, membership.Id, listed.UserId));
                        if (gone != 1)
                        {
                            // Rolled back whole: read under the account's hold, it cannot have gone.
                            throw new DatabaseException($"a support membership read under the account's hold was removed {gone} times");
                        }
                    }

                    var account = new AccountInTeam(team.Key, listed.UserId);
                    passes += (await transaction.ReadAsync(SignInSql.RemoveTeamPasses, account)).Count;
                    codes += (await transaction.ReadAsync(SignInSql.EndTeamCodes, account)).Count;
                    signIns += (await transaction.ReadAsync(SignInSql.EndTeamSignIns, account)).Count;
                    if (hasAccount)
                    {
                        await transaction.RunAsync(
                            SignInSql.RecordSupportEnded,
                            new SecurityEvent(Guid.CreateVersion7(), listed.UserId, $"from the team {team.First().TeamName}")
                        );
                    }
                }

                if (await transaction.RunAsync(SignInSql.RemoveSupportPerson, new SupportPersonId(id)) != 1)
                {
                    throw new DatabaseException("the support list's row held for update was not taken off the list");
                }

                List<BreakGlassEndedByRemoval> breakGlasses =
                [
                    .. memberships.Where(each => each.IsBreakGlass).Select(each => new BreakGlassEndedByRemoval(each.TeamId, each.Id, listed.UserId)),
                ];
                await beforeCommit(breakGlasses);
                return new SupportRemoval.Removed(listed.Name, memberships.Count, teams.Count, passes, codes, signIns, breakGlasses.Count);
            },
            cancel,
            Actor.Operator
        );

    /// <summary>The whole support list, those taken off included, oldest first, with no address (the operator's command, #434 B9).</summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<IReadOnlyList<SupportListEntry>> SupportListAsync(CancellationToken cancel) =>
        database.InTransactionAsync<IReadOnlyList<SupportListEntry>>(
            Role,
            async transaction =>
                [
                    .. (await transaction.ReadAsync(SignInSql.SupportList, None.Value)).Select(row => new SupportListEntry(
                        row.Id,
                        row.Name,
                        Utc(row.AddedAt),
                        Utc(row.RemovedAt),
                        row.HasAccount
                    )),
                ],
            cancel
        );
}

/// <summary>What a team's grant of support is held to (#434 B9), here and on the members page.</summary>
public static class SupportGrants
{
    /// <summary>The most hours a grant lasts, which the table's check holds as well.</summary>
    public const int MostHours = 72;

    /// <summary>The hours the members page offers first.</summary>
    public const int UsualHours = 24;

    /// <summary>The fewest characters of a reason, which the table's check holds as well.</summary>
    public const int ReasonLeast = 10;

    /// <summary>The most characters of a reason, as the support reader's entry takes.</summary>
    public const int ReasonMost = 500;

    /// <summary>What the person a grant makes is called: the name on the list, marked as support.</summary>
    public static string PersonName(string listed) => $"Inferno Racing support ({listed})";

    /// <summary>Why a reason or a length is refused, or null where neither is; never the reason itself.</summary>
    public static string? Refusal(string reason, int hours)
    {
        if (hours is < 1 or > MostHours)
        {
            return $"the hours are not 1 to {MostHours}";
        }

        // Counted in characters (runes), as the table's check counts them, so that what passes here
        // is never refused there; and none a reader cannot see: a control character, or a format
        // one (a bidi override, a zero-width mark), as a name in a mail is held (MailText.LinkRefusal).
        var said = reason.Trim();
        var runes = said.EnumerateRunes().ToArray();
        return runes.Length < ReasonLeast || runes.Length > ReasonMost ? $"the reason is not {ReasonLeast} to {ReasonMost} characters"
            : runes.Any(Rune.IsControl) ? "the reason holds a control character"
            : runes.Any(each => Rune.GetUnicodeCategory(each) == UnicodeCategory.Format) ? "the reason holds a format character"
            : null;
    }
}

/// <summary>
/// Support let in: the team, the membership, the support account and its person on the list, when
/// it ends, whether an ended one was replaced, and how many of the account's earlier ways into the
/// team (passes, codes, sign-ins) were ended with it.
/// </summary>
public sealed record SupportGranted(Guid Team, Guid Membership, Guid Account, Guid SupportPerson, DateTimeOffset EndsAt, bool Replaced, int EarlierWaysInEnded);

/// <summary>What came of putting an account on the support list.</summary>
public abstract record SupportAdding
{
    private SupportAdding() { }

    /// <summary>On the list, by the list's id.</summary>
    public sealed record Added(Guid Id) : SupportAdding;

    /// <summary>No account has the address verified.</summary>
    public sealed record NoAccount : SupportAdding;

    /// <summary>The account is on the list already.</summary>
    public sealed record AlreadyOnList : SupportAdding;
}

/// <summary>A live break-glass that a removal from the support list ended: its team, its membership and the support account, for the operator's log.</summary>
public sealed record BreakGlassEndedByRemoval(Guid Team, Guid Membership, Guid Account);

/// <summary>What came of taking a person off the support list.</summary>
public abstract record SupportRemoval
{
    private SupportRemoval() { }

    /// <summary>Taken off: the name, the support memberships removed and their teams, the passes, codes and sign-ins ended there, and how many of the memberships were live break-glasses.</summary>
    public sealed record Removed(string Name, int Memberships, int Teams, int Passes, int Codes, int SignIns, int BreakGlasses) : SupportRemoval;

    /// <summary>Nobody on the list now has the id.</summary>
    public sealed record NotOnList : SupportRemoval;
}

/// <summary>A row of the support list as the command lists it: no address.</summary>
public sealed record SupportListEntry(Guid Id, string Name, DateTimeOffset AddedAt, DateTimeOffset? RemovedAt, bool HasAccount);
