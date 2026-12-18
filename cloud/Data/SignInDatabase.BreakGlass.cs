namespace InfernoCloud.Data;

// The break-glass (#434 B9; #433, rulings 72 and 110): the operator lets a person of the support
// list into a team as a viewer, without the team's consent, by the operator's command; the team's
// owner and admins are mailed, and the operator's log holds an entry the operator cannot take back
// once its retention is locked. Only the operator ends it before its time.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// A break-glass opened, in one transaction, named to the database as the operator from the
    /// start (so the trigger's audit row says "by the operator", with the reason and the end). The
    /// reason and the hours are held to <see cref="SupportGrants"/> first. A plain read of the list
    /// names the support person's account, which must exist. Then that account is held
    /// (<see cref="SignInSql.HoldAccount"/>), the person read again on the list, shared
    /// (<see cref="SignInSql.HoldSupportPerson"/>), the team's row in the registry shared and its
    /// status read under it (active only, <see cref="SignInSql.HoldTeamInRegistry"/>), and the
    /// team's lock taken (<see cref="SignInSql.HoldTeam"/>): a team with no owner has none, and
    /// is refused. The account's membership of the team, live or ended, is held for update: a live
    /// one refuses (the account is in already, by the team's grant or the operator's); an ended
    /// support membership is removed, and every pass, code and sign-in the account still holds for
    /// the team ended, as a team's grant does. A new team person is made for the support person
    /// (<see cref="SignInSql.MakeSupportTeamPerson"/>), never one found as a grant finds it: a person
    /// the web server can see, it can remove while the opening is under way, before the trigger
    /// that keeps a break-glass's person (`team.person_break_glass_kept`) can see the membership;
    /// a person made here is seen only with its membership, once both are committed. Then the team's
    /// live owner and admins with a verified address are read, whom it is mailed to; with the day's
    /// invitations and those already told of a break-glass, which share a ceiling, they must not
    /// pass it (<paramref name="invitationsAtMost"/>), or nothing is made. Then the membership (a viewer, never
    /// scoped, by_operator, ending the hours given after the transaction's start by the database's
    /// arithmetic), the support account's event, and each recipient's event, which is what the day's
    /// count reads. Last, before the commit, <paramref name="beforeCommit"/>: the operator's log
    /// entry and the mail. What it throws rolls everything back.
    /// </summary>
    /// <remarks>
    /// The support account is held first, as a team's grant, a removal from the list, the account's
    /// deletion and a sign-in that picks the team hold it first; then the team's lock, which a grant
    /// takes after the account as well (<see cref="HoldMembersStepAsync"/>), so a grant of the same
    /// account and a break-glass are one after the other and the second finds the first's
    /// membership live. A step of the members page takes the team's lock first and its accounts
    /// after only when it names them, never the support account unless it removes that membership.
    /// The registry's row is shared between the account and the team's lock, as a team's deletion
    /// mark takes it for update before the team's lock: a mark and an opening are one after the
    /// other, and no grant or step of the members page takes the registry's row, so it makes no
    /// circle with them.
    /// </remarks>
    /// <param name="team">The team, by its id.</param>
    /// <param name="supportPerson">The person on the support list, by the list's id.</param>
    /// <param name="reason">Why, as the operator wrote it.</param>
    /// <param name="hours">How many hours it lasts, 1 to 72.</param>
    /// <param name="dayFrom">The start of the UTC day, from which the day's invitations and notices are counted.</param>
    /// <param name="invitationsAtMost">How many invitations and owners and admins told of a break-glass the environment mails in the day, this one's included.</param>
    /// <param name="beforeCommit">What is done before the commit: the log's entry and the mail.</param>
    /// <returns>The membership made and whom to tell, or a refusal with its reason for the log, with nothing written.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<BreakGlassOpened>> OpenBreakGlassAsync(
        Guid team,
        Guid supportPerson,
        string reason,
        int hours,
        DateTimeOffset dayFrom,
        int invitationsAtMost,
        Func<BreakGlassOpened, Task> beforeCommit,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (SupportGrants.Refusal(reason, hours) is { } refused)
                {
                    return Refuse<BreakGlassOpened>(refused);
                }

                if (await transaction.ReadOptionalAsync(SignInSql.SupportPerson, new SupportPersonId(supportPerson)) is not { } listed)
                {
                    return Refuse<BreakGlassOpened>("nobody on the support list has the id");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldAccount, new AccountId(listed.UserId)) is null)
                {
                    return Refuse<BreakGlassOpened>("the support person's account is gone");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldSupportPerson, new SupportPersonOf(supportPerson, listed.UserId)) is null)
                {
                    return Refuse<BreakGlassOpened>("the support person was taken off the list while the step took its locks");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldTeamInRegistry, new TeamAt(team)) is not { } registered)
                {
                    return Refuse<BreakGlassOpened>("no team has the id");
                }

                if (registered.Status != "active")
                {
                    return Refuse<BreakGlassOpened>($"the team is {registered.Status}, and a break-glass is opened on an active team only");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(team)) is null)
                {
                    return Refuse<BreakGlassOpened>("the team has no owner, so it can take no member");
                }

                var existing = await transaction.ReadOptionalAsync(SignInSql.MembershipOfAccountInTeam, new MemberAt(team, listed.UserId));
                if (existing is { IsEndedSupport: false })
                {
                    return Refuse<BreakGlassOpened>("the support account has a membership of the team that is no ended support membership");
                }

                // Whom it is mailed to, and whether the day's invitations have room, before anything
                // is written.
                var recipients = await transaction.ReadAsync(SignInSql.BreakGlassRecipients, new TeamAt(team));
                if (recipients.Count == 0)
                {
                    return Refuse<BreakGlassOpened>("none of the team's owner and admins has a verified address to be mailed at");
                }

                var made = (await transaction.ReadOneAsync(SignInAcrossTeamsSql.Invitations, new Since(dayFrom))).Count;
                if (made + recipients.Count > invitationsAtMost)
                {
                    return Refuse<BreakGlassOpened>(
                        $"this environment has made {made} invitations and break-glass notices in the UTC day, and this one would mail {recipients.Count}: more than the {invitationsAtMost} it mails"
                    );
                }

                if (
                    existing is { } ended
                    && await transaction.RunAsync(SignInSql.DeleteEndedSupportMembership, new MembershipGoneOf(team, ended.Id, listed.UserId)) != 1
                )
                {
                    transaction.Abandon();
                    return Refuse<BreakGlassOpened>("the ended support membership read under the account's hold was not the one removed");
                }

                // Every way into the team the account still holds, ended, as a team's grant ends them.
                var account = new AccountInTeam(team, listed.UserId);
                var waysIn =
                    (await transaction.ReadAsync(SignInSql.RemoveTeamPasses, account)).Count
                    + (await transaction.ReadAsync(SignInSql.EndTeamCodes, account)).Count
                    + (await transaction.ReadAsync(SignInSql.EndTeamSignIns, account)).Count;

                var person = Guid.CreateVersion7();
                await transaction.RunAsync(
                    SignInSql.MakeSupportTeamPerson,
                    new NewSupportTeamPerson(team, person, SupportGrants.PersonName(listed.Name), supportPerson)
                );

                var membership = Guid.CreateVersion7();
                await transaction.RunAsync(
                    SignInSql.InsertOperatorMembership,
                    new NewSupportMembership(team, membership, person, listed.UserId, reason.Trim(), hours)
                );
                var ends =
                    (await transaction.ReadOneAsync(SignInSql.MembershipEnds, new MembershipOf(team, membership))).EndsAt
                    ?? throw new DatabaseException("a break-glass was made with no end");
                var endsAt = new DateTimeOffset(DateTime.SpecifyKind(ends, DateTimeKind.Utc));
                var until = $"until {endsAt:yyyy-MM-dd HH:mm} UTC";
                await transaction.RunAsync(
                    SignInSql.RecordBreakGlassOpened,
                    new SecurityEvent(Guid.CreateVersion7(), listed.UserId, $"let in to {registered.Name} by Inferno Racing {until}")
                );
                foreach (var recipient in recipients)
                {
                    await transaction.RunAsync(
                        SignInSql.RecordBreakGlassTold,
                        new SecurityEvent(Guid.CreateVersion7(), recipient.UserId, $"Inferno Racing let support in to {registered.Name} {until}")
                    );
                }

                var opened = new BreakGlassOpened(
                    team,
                    registered.Name,
                    membership,
                    listed.UserId,
                    supportPerson,
                    listed.Name,
                    endsAt,
                    existing is not null,
                    waysIn,
                    [.. recipients.Select(each => each.Email)]
                );
                await beforeCommit(opened);
                return new SignInStep<BreakGlassOpened>.Done(opened);
            },
            cancel,
            Actor.Operator
        );

    /// <summary>
    /// A break-glass ended by the operator, in one transaction named to the database as the
    /// operator: a plain read of the list names the support person's account, which is held
    /// (<see cref="SignInSql.HoldAccount"/>); then the team's lock (<see cref="SignInSql.HoldTeam"/>),
    /// and the account's membership of the team held for update, which must be live and the
    /// operator's: a team's own grant is the team's to end. It is removed, the account's passes for
    /// the team removed, its codes used and its sign-ins ended, as a removal does, and the account's
    /// event written. Last, before the commit, <paramref name="beforeCommit"/>: the operator's log
    /// entry; what it throws rolls everything back.
    /// </summary>
    /// <remarks>
    /// The account first and the team's lock after, as the opening takes them. A sign-in that picks
    /// the team holds the account first too, so it waits and then finds no membership, or is waited
    /// for, and what it made is ended with the rest.
    /// </remarks>
    /// <param name="team">The team, by its id.</param>
    /// <param name="supportPerson">The person on the support list, by the list's id.</param>
    /// <param name="beforeCommit">What is done before the commit: the log's entry.</param>
    /// <returns>What was ended, or a refusal with its reason for the log, with nothing written.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<BreakGlassEnded>> EndBreakGlassAsync(Guid team, Guid supportPerson, Func<BreakGlassEnded, Task> beforeCommit, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.SupportPerson, new SupportPersonId(supportPerson)) is not { } listed)
                {
                    return Refuse<BreakGlassEnded>("nobody on the support list has the id (taking a person off the list ends every break-glass of theirs)");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldAccount, new AccountId(listed.UserId)) is null)
                {
                    return Refuse<BreakGlassEnded>("the support person's account is gone, and its memberships with it");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.TeamInRegistry, new TeamAt(team)) is not { } registered)
                {
                    return Refuse<BreakGlassEnded>("no team has the id");
                }

                await transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(team));
                var held = await transaction.ReadOptionalAsync(SignInSql.OperatorMembershipOfAccountInTeam, new MemberAt(team, listed.UserId));
                switch (held)
                {
                    case null:
                        return Refuse<BreakGlassEnded>("the support account has no membership of the team");
                    case { ByOperator: false }:
                        return Refuse<BreakGlassEnded>("the support account's membership of the team is the team's own, which the team ends");
                    case { IsLive: false }:
                        return Refuse<BreakGlassEnded>("the break-glass has ended already");
                }

                if (await transaction.RunAsync(SignInSql.EndOperatorMembership, new MembershipGoneOf(team, held.Id, listed.UserId)) != 1)
                {
                    transaction.Abandon();
                    return Refuse<BreakGlassEnded>("the break-glass read under the account's hold was not the one removed");
                }

                var account = new AccountInTeam(team, listed.UserId);
                var passes = (await transaction.ReadAsync(SignInSql.RemoveTeamPasses, account)).Count;
                var codes = (await transaction.ReadAsync(SignInSql.EndTeamCodes, account)).Count;
                var signIns = (await transaction.ReadAsync(SignInSql.EndTeamSignIns, account)).Count;
                await transaction.RunAsync(
                    SignInSql.RecordSupportEnded,
                    new SecurityEvent(Guid.CreateVersion7(), listed.UserId, $"from the team {registered.Name}")
                );

                var ended = new BreakGlassEnded(team, registered.Name, held.Id, listed.UserId, supportPerson, passes, codes, signIns);
                await beforeCommit(ended);
                return new SignInStep<BreakGlassEnded>.Done(ended);
            },
            cancel,
            Actor.Operator
        );
}

/// <summary>
/// A break-glass opened: the team and its name, the membership, the support account and its person
/// on the list with the list's name, when it ends, whether an ended support membership was replaced,
/// how many of the account's earlier ways in were ended, and the addresses of the owner and admins
/// to mail, which are never printed.
/// </summary>
public sealed record BreakGlassOpened(
    Guid Team,
    string TeamName,
    Guid Membership,
    Guid Account,
    Guid SupportPerson,
    string SupportName,
    DateTimeOffset EndsAt,
    bool Replaced,
    int EarlierWaysInEnded,
    IReadOnlyList<string> Recipients
);

/// <summary>A break-glass ended: the team and its name, the membership, the support account and its person on the list, and the passes, codes and sign-ins ended.</summary>
public sealed record BreakGlassEnded(Guid Team, string TeamName, Guid Membership, Guid Account, Guid SupportPerson, int Passes, int Codes, int SignIns);
