namespace InfernoCloud.Data;

// A team marked for deletion by its owner (#433, rulings 20, 107 and 109; #434 B8; 0010): the
// owner's step on the members page that shuts the team to everyone in it, for 14 days in which the
// owner can restore it on the account's page, before it is purged.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// The pass's team marked for deletion by its owner, with a team's pass the owner's passkey made
    /// within the last two minutes and the team's name as typed, in one transaction, in this order:
    /// <list type="number">
    /// <item>plain reads, which refuse before anything is held: the pass, a team's and unexpired;
    /// the account's live membership of the team, the owner's; the pass made by the passkey within
    /// two minutes (<see cref="SignInSql.PassIsFresh"/>);</item>
    /// <item>the account shared and the pass read again, still the same team's and account's
    /// (<see cref="HeldPassAsync"/>);</item>
    /// <item>the team's row in the registry held (<see cref="SignInSql.HoldRegistryRow"/>), which
    /// must be active;</item>
    /// <item>the team's lock (<see cref="SignInSql.HoldTeam"/>), asked once more where the owner
    /// changed while it waited, then the account's live membership of the team, shared
    /// (<see cref="SignInSql.HoldActingMember"/>), which must still be the owner's (ruling 107: the
    /// owner alone deletes the team);</item>
    /// <item>the name typed, which must be the registry's name of the team;</item>
    /// <item>the owner's person named as who acts (<see cref="Transaction.ActAsAsync"/>), as every
    /// step of the members page names it; the mark, one row (<see cref="SignInSql.MarkTeam"/>),
    /// whose audit row the registry's trigger writes (`operator.team_mark_audit`), naming that
    /// person; and the owner's account's event.</item>
    /// </list>
    /// Nothing else is written. The team's sign-ins, passes, codes and pending invitations stay as
    /// they are: every way in reads the team's status, and admits nobody to a marked team (the
    /// guard, a support membership alone while the 14 days run; a team's pass, a code's redemption,
    /// an invitation's acceptance, the team chooser), so that a restore gives the team back as it
    /// was.
    /// </summary>
    /// <remarks>
    /// The registry's row is taken before the team's lock, as the restore and purge now take it
    /// (<see cref="MoveMarkAsync"/>), so none of them waits on another in a cycle. An acceptance of
    /// an invitation shares the row before the team's lock: it runs before the mark, whose team it
    /// joins, or after, and is refused. A step of the members page takes the team's lock and never
    /// the row: one under way is waited for; one that waits for the mark then reads its actor's
    /// membership in an active team, finds none, and is refused. A hand-over moves the team's lock:
    /// a mark that waited for it asks again, and finds its account an admin. The owner's account
    /// is shared as every step of signing in shares it: its recovery or deletion runs before or
    /// after, and a deletion is refused while the account owns the team, marked or not.
    /// </remarks>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="name">The team's name, as typed on the page.</param>
    /// <returns>The team marked, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<TeamMarked>> MarkTeamAsync(byte[] pass, string name, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => MarkTeamAsync(transaction, pass, name), cancel);

    /// <summary>The mark, in a transaction of the sign-in service's (<see cref="MarkTeamAsync(byte[], string, CancellationToken)"/>).</summary>
    internal static async Task<SignInStep<TeamMarked>> MarkTeamAsync(Transaction transaction, byte[] pass, string name)
    {
        if (await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass)) is not { IsOpen: true, TeamId: { } team, UserId: var user })
        {
            return Refuse<TeamMarked>("the pass is not a team's pass that is unexpired");
        }

        // Read without a lock, so that nobody but the owner, with a pass made just now, holds the
        // registry's row against the team's acceptances.
        if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(team, user)) is not { Role: "owner" })
        {
            return Refuse<TeamMarked>("the pass's account is not the owner of an active team");
        }

        if (!(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
        {
            return Refuse<TeamMarked>("the pass was not made by its passkey within the last two minutes: a team's deletion takes the passkey again");
        }

        if (await HeldPassAsync(transaction, pass) is not { IsOpen: true } held || held.TeamId != team || held.UserId != user)
        {
            return Refuse<TeamMarked>("the pass went, or ended, while the account was shared");
        }

        var at = new TeamAt(team);
        if (await transaction.ReadOptionalAsync(SignInSql.HoldRegistryRow, at) is not { Status: "active" } registry)
        {
            return Refuse<TeamMarked>("the team is not active");
        }

        if (
            await transaction.ReadOptionalAsync(SignInSql.HoldTeam, at) is null
            && await transaction.ReadOptionalAsync(SignInSql.HoldTeam, at) is null
        )
        {
            return Refuse<TeamMarked>("the team has no owner");
        }

        if (await transaction.ReadOptionalAsync(SignInSql.HoldActingMember, new MemberAt(team, user)) is not { Role: "owner" } owner)
        {
            return Refuse<TeamMarked>("the account is no longer the team's owner under the step's locks");
        }

        if (name != registry.Name)
        {
            return Refuse<TeamMarked>("the name typed is not the team's");
        }

        // Held since the registry's row was read, and found active: the one row moves, and the
        // registry's trigger writes the team's audit row, naming who acts.
        await transaction.ActAsAsync(Actor.Person(owner.PersonId));
        if (await transaction.RunAsync(SignInSql.MarkTeam, new TeamMark(team, user)) != 1)
        {
            throw new DatabaseException("the team held for its mark did not move");
        }

        await transaction.RunAsync(SignInSql.RecordTeamDeleted, new SecurityEvent(Guid.CreateVersion7(), user, $"team {team}"));
        return new SignInStep<TeamMarked>.Done(new TeamMarked(user, team));
    }
}

/// <summary>A team marked for deletion by its owner.</summary>
/// <param name="Account">The owner's account.</param>
/// <param name="Team">The team.</param>
public sealed record TeamMarked(Guid Account, Guid Team);
