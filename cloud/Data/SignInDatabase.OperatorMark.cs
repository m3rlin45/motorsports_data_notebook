namespace InfernoCloud.Data;

// A team with no owner marked for deletion, and restored, by the operator (#433, ruling 108;
// #434 B8; 0010): the operator's command (delete-team) for a team nobody in it can delete, since a
// team is deleted and restored by its owner alone (ruling 107), with the same 14 days before the
// job runner purges it.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// A team with no owner marked for deletion by the operator (#433, ruling 108), in one
    /// transaction, in this order:
    /// <list type="number">
    /// <item>the team's row in the registry held (<see cref="SignInSql.HoldRegistryRow"/>), which must
    /// be active;</item>
    /// <item>the team's lock (<see cref="SignInSql.HoldTeam"/>), which must find no owner: a team has an
    /// owner while any membership of it has the role, whether or not its person is removed, and a
    /// team with an owner is its owner's to delete (ruling 107);</item>
    /// <item>no membership of the team at all, which the trigger <c>team.membership_one_owner</c> already
    /// makes so of a team with no owner: nobody in the team is there to be told;</item>
    /// <item>the name given, which must be the registry's name of the team;</item>
    /// <item>the mark, one row (<see cref="SignInSql.MarkTeam"/>), by no account, with the operator named
    /// as who acts so that the registry's trigger writes the team's audit row
    /// (<c>operator.team_mark_audit</c>) naming the operator;</item>
    /// <item><paramref name="beforeCommit"/>, given the mark as made (the operator's log's entry): what
    /// it throws rolls it all back.</item>
    /// </list>
    /// Nobody is told: the team has no member. Its pending invitations stay as they are, and none
    /// can be accepted while it is marked.
    /// </summary>
    /// <remarks>
    /// The registry's row is taken before the team's lock, as every step that takes both takes them
    /// (the owner's mark, the restore and purge now). The one way a team with no owner gains one is an
    /// invitation accepted, by a new account or one that exists, and an acceptance shares the
    /// registry's row before it writes the membership: one under way is waited for, and the team's
    /// lock then finds its owner; one that comes after waits for the mark and finds the team marked.
    /// </remarks>
    /// <param name="team">The team.</param>
    /// <param name="name">The team's name, as the operator gave it.</param>
    /// <param name="beforeCommit">What is done with the mark before it is committed.</param>
    /// <returns>The team marked, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<OperatorMarkMoved>> MarkTeamByOperatorAsync(
        Guid team,
        string name,
        Func<OperatorMarkMoved, Task> beforeCommit,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var at = new TeamAt(team);
                if (await transaction.ReadOptionalAsync(SignInSql.HoldRegistryRow, at) is not { } registry)
                {
                    return Refuse<OperatorMarkMoved>("no team in the registry has the id");
                }

                if (registry.Status != "active")
                {
                    return Refuse<OperatorMarkMoved>($"the team is {registry.Status}, not active");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldTeam, at) is not null)
                {
                    return Refuse<OperatorMarkMoved>("the team has an owner, who alone deletes it");
                }

                if ((await transaction.ReadOneAsync(SignInSql.AnyMembershipOfTeam, at)).IsTaken)
                {
                    return Refuse<OperatorMarkMoved>("the team has members and no owner");
                }

                if (name != registry.Name)
                {
                    return Refuse<OperatorMarkMoved>("the name given is not the team's");
                }

                // Held since the registry's row was read, and found active: the one row moves, and
                // the registry's trigger writes the team's audit row, naming the operator.
                await transaction.ActAsAsync(Actor.Operator);
                if (await transaction.RunAsync(SignInSql.MarkTeam, new TeamMark(team, null)) != 1)
                {
                    throw new DatabaseException("the team held for its mark did not move");
                }

                var mark = await transaction.ReadOneAsync(SignInSql.MarkOfTeam, at);
                var made = new OperatorMarkMoved(team, registry.Name, Utc(mark.DeletedAt), Utc(mark.PurgeAfter));
                await beforeCommit(made);
                return new SignInStep<OperatorMarkMoved>.Done(made);
            },
            cancel
        );

    /// <summary>
    /// A team the operator marked restored by the operator, in one transaction, in this order:
    /// <list type="number">
    /// <item>the team's row in the registry held, which must be marked deleted with its 14 days still
    /// running;</item>
    /// <item>its mark, which must be the operator's (by no account): a team its owner marked is the
    /// owner's to restore (ruling 107);</item>
    /// <item>the team's lock, which must still find no owner;</item>
    /// <item>the restore, one row (<see cref="SignInSql.RestoreTeam"/>), with the operator named as who
    /// acts, so that the registry's trigger writes the team's audit row;</item>
    /// <item><paramref name="beforeCommit"/>, given the mark as it was: what it throws rolls it all
    /// back.</item>
    /// </list>
    /// Nobody is told, as at the mark: the team has no member. A membership of the team is not
    /// looked for here as it is at the mark: a team with none can have none (the trigger
    /// <c>team.membership_one_owner</c>), and a restore refused for one would leave the team to its
    /// purge, where a restore can be undone.
    /// </summary>
    /// <param name="team">The team.</param>
    /// <param name="beforeCommit">What is done with the restore before it is committed.</param>
    /// <returns>The team restored, with the mark it had, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<OperatorMarkMoved>> RestoreTeamByOperatorAsync(Guid team, Func<OperatorMarkMoved, Task> beforeCommit, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var at = new TeamAt(team);
                if (await transaction.ReadOptionalAsync(SignInSql.HoldRegistryRow, at) is not { } registry)
                {
                    return Refuse<OperatorMarkMoved>("no team in the registry has the id");
                }

                if (registry is not { Status: "deleted", IsRestorable: true })
                {
                    return Refuse<OperatorMarkMoved>(
                        $"the team is {registry.Status}{(registry.Status == "deleted" ? ", its 14 days over" : "")}, not marked with its 14 days running"
                    );
                }

                var mark = await transaction.ReadOneAsync(SignInSql.MarkOfTeam, at);
                if (mark.DeletedBy is not null)
                {
                    return Refuse<OperatorMarkMoved>("the team was marked by its owner, who alone restores it");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.HoldTeam, at) is not null)
                {
                    return Refuse<OperatorMarkMoved>("the team has an owner, who alone restores it");
                }

                await transaction.ActAsAsync(Actor.Operator);
                if (await transaction.RunAsync(SignInSql.RestoreTeam, at) != 1)
                {
                    throw new DatabaseException("the team held for its restore did not move");
                }

                var made = new OperatorMarkMoved(team, registry.Name, Utc(mark.DeletedAt), Utc(mark.PurgeAfter));
                await beforeCommit(made);
                return new SignInStep<OperatorMarkMoved>.Done(made);
            },
            cancel
        );
}

/// <summary>
/// A team's mark made or taken away by the operator (#433, ruling 108): the team, its name, and the
/// mark, as made, or as it was before the restore.
/// </summary>
/// <param name="Team">The team.</param>
/// <param name="TeamName">The team's name in the registry.</param>
/// <param name="MarkedAt">When the team was marked.</param>
/// <param name="PurgeAfter">When the 14 days end.</param>
public sealed record OperatorMarkMoved(Guid Team, string TeamName, DateTimeOffset MarkedAt, DateTimeOffset PurgeAfter);
