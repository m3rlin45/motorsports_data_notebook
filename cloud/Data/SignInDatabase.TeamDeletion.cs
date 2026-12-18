namespace InfernoCloud.Data;

// A team deleted by its owner (#433, rulings 107 to 109; #434 B8; #443 K8; 0010): the account's
// page lists the teams it owns that are marked, and restores one, or brings its purge to now,
// with the owner's passkey taken again.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// The teams the pass's account owns that are marked for deletion, deleted or being purged, by
    /// name: what the account's page lists. The account's row is shared first and the pass read
    /// again after, as <see cref="ReadAccountAsync"/> reads them.
    /// </summary>
    /// <param name="pass">The SHA-256 of an account's pass (no team), unexpired.</param>
    /// <returns>The teams, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<IReadOnlyList<MarkedTeamOfAccount>>> ReadTeamsDeletingAsync(byte[] pass, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldPassAsync(transaction, pass) is not { IsOpen: true, TeamId: null } held)
                {
                    return Refuse<IReadOnlyList<MarkedTeamOfAccount>>("the pass is not an account's pass that is unexpired");
                }

                var marked = await transaction.ReadAsync(SignInAcrossTeamsSql.MarkedTeamsOfAccount, new AccountId(held.UserId));
                return new SignInStep<IReadOnlyList<MarkedTeamOfAccount>>.Done([.. marked.Where(team => team.Role == "owner")]);
            },
            cancel
        );

    /// <summary>
    /// A team marked for deletion restored by its owner (#433, ruling 107), in one transaction:
    /// active again, its mark emptied, with the team's audit row and the account's event. See
    /// <see cref="MoveMarkAsync"/> for what it takes, and in which order.
    /// </summary>
    /// <param name="pass">The SHA-256 of the owner's account's pass, made by its passkey within the last two minutes.</param>
    /// <param name="team">The team.</param>
    /// <returns>The team restored, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<MarkMoved>> RestoreTeamAsync(byte[] pass, Guid team, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => MoveMarkAsync(transaction, pass, team, null), cancel);

    /// <summary>
    /// A team marked for deletion purged now by its owner (#433, ruling 107; #434 B8: purge at once
    /// is the owner's alone for a whole team), in one transaction: its 14 days brought to an end now,
    /// so that the job runner's next run purges it, with the team's audit row and the account's
    /// event. The team's name, typed on the page, must be the registry's. See
    /// <see cref="MoveMarkAsync"/>.
    /// </summary>
    /// <param name="pass">The SHA-256 of the owner's account's pass, made by its passkey within the last two minutes.</param>
    /// <param name="team">The team.</param>
    /// <param name="name">The team's name, as typed.</param>
    /// <returns>The team's purge brought to now, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<MarkMoved>> PurgeTeamNowAsync(byte[] pass, Guid team, string name, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => MoveMarkAsync(transaction, pass, team, name), cancel);

    /// <summary>
    /// The restore (no <paramref name="name"/>) or purge now (the name typed), in this order:
    /// <list type="number">
    /// <item>a plain read of the pass names the account, whose row is shared, and the pass is read
    /// again: the account's own (no team), unexpired, and made by its passkey within the last two
    /// minutes (<see cref="SignInSql.PassIsFresh"/>);</item>
    /// <item>the team's row in the registry held (<see cref="SignInSql.HoldRegistryRow"/>), which must
    /// be marked deleted with its 14 days still running;</item>
    /// <item>the team's lock (<see cref="SignInSql.HoldTeam"/>), asked once more where the owner
    /// changed while it waited, and the account's own owner membership of the team
    /// (<see cref="SignInSql.HoldOwnerOfMarkedTeam"/>): the owner alone acts (ruling 107);</item>
    /// <item>for purge now, the name typed, which must be the team's;</item>
    /// <item>the move, one row; the team's audit row and the account's event.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// The registry's row is taken before the team's lock by every step that takes both (the mark,
    /// the restore and purge now), so none of them waits on another in a cycle; the job runner's
    /// claim of a team for the purge takes the row alone. An acceptance of an invitation shares
    /// the row before the team's lock, and the members page's steps take the team's lock and never
    /// the row. The account is shared as a step of signing in shares it: a recovery or a deletion
    /// of the account, which holds it, runs before or after. An account deletion refuses while the
    /// account owns the team, marked or not.
    /// </remarks>
    private static async Task<SignInStep<MarkMoved>> MoveMarkAsync(Transaction transaction, byte[] pass, Guid team, string? name)
    {
        var step = name is null ? "restore" : "purge now";
        if (await HeldPassAsync(transaction, pass) is not { IsOpen: true, TeamId: null } held)
        {
            return Refuse<MarkMoved>("the pass is not an account's pass that is unexpired");
        }

        if (!(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
        {
            return Refuse<MarkMoved>($"the pass was not made within the last two minutes: {step} takes the passkey again");
        }

        var at = new TeamAt(team);
        if (await transaction.ReadOptionalAsync(SignInSql.HoldRegistryRow, at) is not { } registry)
        {
            return Refuse<MarkMoved>("no team in the registry has the id");
        }

        if (registry is not { Status: "deleted", IsRestorable: true })
        {
            return Refuse<MarkMoved>($"the team is {registry.Status}{(registry.Status == "deleted" ? ", its 14 days over" : "")}, not marked with its 14 days running");
        }

        if (
            await transaction.ReadOptionalAsync(SignInSql.HoldTeam, at) is null
            && await transaction.ReadOptionalAsync(SignInSql.HoldTeam, at) is null
        )
        {
            return Refuse<MarkMoved>("the team has no owner");
        }

        var user = held.UserId;
        if (await transaction.ReadOptionalAsync(SignInSql.HoldOwnerOfMarkedTeam, new MemberAt(team, user)) is null)
        {
            return Refuse<MarkMoved>("the account is not the team's owner");
        }

        if (name is not null && name != registry.Name)
        {
            return Refuse<MarkMoved>("the name typed is not the team's");
        }

        // Held since the registry's row was read, and found deleted with its 14 days running by the
        // same clock: the one row moves.
        if (await transaction.RunAsync(name is null ? SignInSql.RestoreTeam : SignInSql.PurgeTeamNow, at) != 1)
        {
            throw new DatabaseException($"the team held for its {step} did not move");
        }

        var audit = new TeamDeletionAudit(team, Guid.CreateVersion7(), user);
        var recorded = new SecurityEvent(Guid.CreateVersion7(), user, $"team {team}");
        if (name is null)
        {
            await transaction.RunAsync(SignInSql.AuditTeamRestored, audit);
            await transaction.RunAsync(SignInSql.RecordTeamRestored, recorded);
        }
        else
        {
            await transaction.RunAsync(SignInSql.AuditTeamPurgeNow, audit);
            await transaction.RunAsync(SignInSql.RecordTeamPurgeNow, recorded);
        }

        return new SignInStep<MarkMoved>.Done(new MarkMoved(user, team));
    }
}

/// <summary>A team's mark moved by its owner: the restore, or purge now.</summary>
/// <param name="Account">The owner's account.</param>
/// <param name="Team">The team.</param>
public sealed record MarkMoved(Guid Account, Guid Team);
