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
/// An action is ended without its step if its approval is over an hour old
/// (<see cref="OperatorActions.StartWithin"/>), if it has no IAP confirmation from a live
/// operator, or if its kind is unsupported. Its address is deleted as it ends.
/// </para>
/// </remarks>
public sealed partial class SignInDatabase
{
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
                    : !waiting.IsIapApproval ? "refused: the action was approved before IAP confirmation"
                    : !waiting.IsLive ? "refused: the IAP operator who approved it is no longer active"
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
                    waiting.SessionId,
                    waiting.ApprovedWith,
                    new DateTimeOffset(waiting.AskedAt, TimeSpan.Zero),
                    new DateTimeOffset(waiting.ApprovedAt, TimeSpan.Zero),
                    waiting.IsTest
                );
            },
            cancel
        );

    public Task<bool> EndActionAsync(Guid action, string outcome, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => EndAsync(transaction, action, outcome), cancel);

    private static async Task<bool> EndAsync(Transaction transaction, Guid action, string outcome)
    {
        var ended = await transaction.RunAsync(SignInSql.EndAction, new ActionEnd(action, outcome.Length > 1000 ? outcome[..997] + "..." : outcome)) == 1;
        await transaction.RunAsync(SignInSql.ClearActionAddress, new ActionKey(action));
        return ended;
    }
}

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
    Guid Session,
    Guid? ApprovedWith,
    DateTimeOffset AskedAt,
    DateTimeOffset ApprovedAt,
    bool IsTest
);
