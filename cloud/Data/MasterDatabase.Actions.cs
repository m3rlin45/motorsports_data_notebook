namespace InfernoCloud.Data;

/// <summary>Creates and approves an action in one verified IAP subject's master session.</summary>
/// <remarks>
/// The page receives a fresh confirmation token for the stored action sentence. The database
/// matches its hash, operator, session and action together. Only the first approval of the
/// unexpired row can succeed. The job uses the stored arguments and claims the approval once.
/// Lock order is operator, session, action. The job locks the approved action alone.
/// </remarks>
public sealed partial class MasterDatabase
{
    public Task<MasterStep<ActionOpened>> AskActionAsync(
        string subject,
        byte[] sessionHash,
        ActionAsked asked,
        byte[] confirmationHash,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<MasterStep<ActionOpened>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, subject, sessionHash) is not { } session)
                {
                    return new MasterStep<ActionOpened>.SignedOut();
                }

                if (
                    !OperatorActions.Built.Contains(asked.Kind)
                    || OperatorActions.HasAddress(asked.Kind) != asked.Email is not null
                    || (asked.IsTest && asked.Kind != OperatorActions.MakeTeam)
                )
                {
                    return Refuse<ActionOpened>("not an action the tool asks for");
                }

                if (asked.SupportPersonId is { } person && await transaction.ReadOptionalAsync(MasterSql.NameOnList, new SupportPersonOnList(person)) is null)
                {
                    return Refuse<ActionOpened>("the support person is not on the list");
                }

                if (asked.TeamId is { } team && await transaction.ReadOptionalAsync(MasterSql.TeamOnRegistry, new TeamAt(team)) is null)
                {
                    return Refuse<ActionOpened>("the team is not in the registry");
                }

                var id = Guid.CreateVersion7();
                await transaction.RunAsync(
                    MasterSql.AskAction,
                    new NewAction(
                        id,
                        session.OperatorId,
                        session.Id,
                        asked.Kind,
                        asked.TeamId,
                        asked.SupportPersonId,
                        asked.Name,
                        asked.Reason,
                        asked.Hours,
                        confirmationHash,
                        asked.IsTest
                    )
                );
                if (asked.Email is { } email)
                {
                    await transaction.RunAsync(MasterSql.AskAddress, new NewActionAddress(id, email, asked.OwnerName));
                }

                var stored =
                    await transaction.ReadOptionalAsync(MasterSql.HoldActionToApprove, new ActionToApprove(id, session.OperatorId, session.Id, confirmationHash))
                    ?? throw new DatabaseException("an action written in this transaction was not read back");
                return new MasterStep<ActionOpened>.Done(new ActionOpened(id, SentenceOf(stored)));
            },
            cancel
        );

    public Task<MasterStep<string>> ApproveActionAsync(
        string subject,
        byte[] sessionHash,
        Guid action,
        byte[] confirmationHash,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<MasterStep<string>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, subject, sessionHash) is not { } session)
                {
                    return new MasterStep<string>.SignedOut();
                }

                var approval = new ActionToApprove(action, session.OperatorId, session.Id, confirmationHash);
                if (await transaction.ReadOptionalAsync(MasterSql.HoldActionToApprove, approval) is not { } held)
                {
                    return Refuse<string>("the action is not awaiting this session's confirmation or the confirmation did not match");
                }

                if (OperatorActions.HasAddress(held.Kind) && held.Email is null)
                {
                    return Refuse<string>("the action's address is gone");
                }

                if (held.SupportPersonId is not null && held.ListedName is null)
                {
                    return Refuse<string>("the support person has left the list since the action was asked for");
                }

                if (held.TeamId is not null && held.TeamName is null)
                {
                    return Refuse<string>("the team has left the registry since the action was asked for");
                }

                if (await transaction.RunAsync(MasterSql.ApproveAction, approval) != 1)
                {
                    return Refuse<string>("the action or session expired before approval");
                }

                return new MasterStep<string>.Done(SentenceOf(held));
            },
            cancel
        );

    public Task<MasterStep<ActionRecord>> ActionsAsync(string subject, byte[] sessionHash, CancellationToken cancel) =>
        database.InTransactionAsync<MasterStep<ActionRecord>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, subject, sessionHash) is not { } session)
                {
                    return new MasterStep<ActionRecord>.SignedOut();
                }

                var actions = await transaction.ReadAsync(MasterSql.Actions, new OperatorId(session.OperatorId));
                var list = await transaction.ReadAsync(MasterSql.SupportList, None.Value);
                return new MasterStep<ActionRecord>.Done(new ActionRecord(actions, list));
            },
            cancel
        );

    private static string SentenceOf(ActionHeld held) =>
        OperatorActions.Sentence(
            new OperatorActions.Stored(
                held.Kind,
                held.Name,
                held.OwnerName,
                held.Email,
                held.SupportPersonId,
                held.ListedName,
                held.TeamId,
                held.TeamName,
                held.Hours,
                held.Reason,
                held.IsTest
            )
        );
}

public sealed record ActionAsked(
    string Kind,
    Guid? TeamId,
    Guid? SupportPersonId,
    string? Name,
    string? OwnerName,
    string? Email,
    string? Reason,
    short? Hours,
    bool IsTest = false
);

public sealed record ActionOpened(Guid Action, string Sentence);

public sealed record ListedPerson(Guid Id, string Name);

public sealed record ActionRow(
    Guid Id,
    string Kind,
    string OperatorName,
    string? Name,
    Guid? TeamId,
    string? ListedName,
    string? Reason,
    short? Hours,
    DateTime AskedAt,
    bool IsWaiting,
    DateTime? ApprovedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    string? Outcome,
    string? TeamName,
    bool IsTest
);

public sealed record ActionRecord(IReadOnlyList<ActionRow> Actions, IReadOnlyList<ListedPerson> SupportList);
