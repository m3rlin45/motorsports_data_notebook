namespace InfernoCloud.Data;

/// <summary>
/// The operator's actions, the sign-in service's half (#434 B9; slice 8, part C): the command
/// operator-action takes an action the master tool approved, does its one step, and writes how it
/// ended (<see cref="MasterDatabase.AskActionAsync"/> for the tool's half).
/// </summary>
/// <remarks>
/// <para>
/// An action is taken in a transaction of its own and started there, before its step: the step is
/// the operator's command's own (make-team, support-person), in the transaction it has always had,
/// and the outcome is written in a third. So an action is done at most once: an execution that
/// stops between its start and its outcome leaves it started with no outcome, never taken again,
/// and the job's log says how far it went. Of two executions at once, each takes another action,
/// or one takes the only one and the other finds none.
/// </para>
/// <para>
/// An action is ended without its step where its approval is over an hour old
/// (<see cref="OperatorActions.StartWithin"/>), where the key that approved it is no longer a live
/// key of a live operator (its keys replaced, or the operator removed, since), and where its kind
/// is one the command does not do. Its address is deleted as it ends, however it ends.
/// </para>
/// </remarks>
public sealed partial class SignInDatabase
{
    /// <summary>
    /// Takes the oldest approved action no execution has started, and starts it under
    /// <paramref name="execution"/>'s name. One that may not be done is ended here, with why.
    /// </summary>
    /// <param name="execution">The job's execution, as Cloud Run names it, or a run's name at a desk.</param>
    /// <returns>The action taken; null where none waits.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<ActionTaken?> TakeActionAsync(string execution, CancellationToken cancel) =>
        database.InTransactionAsync<ActionTaken?>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.TakeAction, None.Value) is not { } waiting)
                {
                    return null;
                }

                if (await transaction.RunAsync(SignInSql.StartAction, new ActionStart(waiting.Id, execution)) != 1)
                {
                    throw new DatabaseException("an action held unstarted was not started");
                }

                var refusal =
                    !OperatorActions.Built.Contains(waiting.Kind) ? "refused: the command does not do this kind of action"
                    : !waiting.IsFresh ? "refused: not started within an hour of its approval, which is over"
                    : !waiting.IsLive ? "refused: the key that approved it is no longer a live key of a live operator"
                    : OperatorActions.HasAddress(waiting.Kind) && waiting.Email is null ? "refused: its address is gone"
                    : null;
                if (refusal is not null)
                {
                    await EndAsync(transaction, waiting.Id, refusal);
                }

                return new ActionTaken(
                    waiting.Id,
                    waiting.Kind,
                    waiting.Name,
                    waiting.TeamId,
                    waiting.SupportPersonId,
                    waiting.Reason,
                    waiting.Hours,
                    refusal is null ? waiting.Email : null,
                    refusal is null ? waiting.OwnerName : null,
                    refusal,
                    waiting.OperatorId,
                    waiting.ApprovedWith,
                    new DateTimeOffset(waiting.AskedAt, TimeSpan.Zero),
                    new DateTimeOffset(waiting.ApprovedAt, TimeSpan.Zero)
                );
            },
            cancel
        );

    /// <summary>A started action, ended with how it ended, and its address deleted.</summary>
    /// <param name="action">The action, started and not yet ended.</param>
    /// <param name="outcome">How it ended, with no address; cut to 1,000 characters.</param>
    /// <returns>Whether it was ended here; false where it had ended already.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<bool> EndActionAsync(Guid action, string outcome, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => EndAsync(transaction, action, outcome), cancel);

    private static async Task<bool> EndAsync(Transaction transaction, Guid action, string outcome)
    {
        var ended = await transaction.RunAsync(SignInSql.EndAction, new ActionEnd(action, outcome.Length > 1000 ? outcome[..997] + "..." : outcome)) == 1;
        await transaction.RunAsync(SignInSql.ClearActionAddress, new ActionKey(action));
        return ended;
    }
}

/// <summary>
/// An action the command took and started: its kind's columns, its address where it has one, and,
/// where it was ended without its step, why (<see cref="Refused"/>; its address is then gone); and
/// who asked for it, the key that approved it and when each was (UTC), for the operator's log.
/// </summary>
public sealed record ActionTaken(
    Guid Id,
    string Kind,
    string? Name,
    Guid? TeamId,
    Guid? SupportPersonId,
    string? Reason,
    short? Hours,
    string? Email,
    string? OwnerName,
    string? Refused,
    Guid Operator,
    Guid ApprovedWith,
    DateTimeOffset AskedAt,
    DateTimeOffset ApprovedAt
);
