namespace InfernoCloud.Data;

/// <summary>
/// The operator's actions, the master tool's half (#434 B9; slice 8, part C): an action asked
/// for and the touch that approves it, and the record of every action. What an action does is the
/// sign-in service's command's (<see cref="SignInDatabase.TakeActionAsync"/>).
/// </summary>
/// <remarks>
/// <para>
/// An action holds the passkey library's state of the assertion that approves it, so an answer
/// approves the one row whose state it was made from: a second action of the same content has a
/// challenge of its own, and an answer to one is refused for the other. It is asked for and
/// approved in one session, within five minutes (0012), and approved once, by the one update that
/// finds it unapproved.
/// </para>
/// <para>
/// The sentence the operator approves is made from the stored row and nothing the page sent
/// (<see cref="OperatorActions.Sentence"/>), and nothing it is made from can change between the
/// asking and the approval: the tool may update an action's approval alone, the command may update
/// only the columns it writes as it runs one and may delete an address but not change it, and
/// nobody may change a support person's name or a team's (Policies.cs). An approval whose address is gone, or
/// whose support person has left the list, or whose team has left the registry, is refused.
/// </para>
/// <para>
/// Lock order, as every step of the tool's: the operator's account first, through the session, then
/// the action. The command never locks an account of the operator's, and takes approved actions
/// alone, so it never waits for the tool, nor the tool for it.
/// </para>
/// </remarks>
public sealed partial class MasterDatabase
{
    /// <summary>
    /// Asks for an action, in a live session of an operator with <see cref="KeysBeforeAnything"/>
    /// keys: <paramref name="begin"/> (the passkey library) makes the options of an assertion by one
    /// of the operator's keys, and the action is written with its state, waiting for the touch,
    /// with its address in a row of its own. A support person named must be on the list now, and a
    /// team named in the registry.
    /// </summary>
    /// <param name="sessionHash">The session's token's hash.</param>
    /// <param name="asked">The action, its values already held to the command's own rules by the caller.</param>
    /// <param name="begin">The passkey library, given the operator and what it may ask of the database.</param>
    /// <returns>The action, the sentence to show before the touch, and the assertion's options.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<MasterStep<ActionOpened>> AskActionAsync(
        byte[] sessionHash,
        ActionAsked asked,
        Func<Guid, IPasskeyLookups, Task<SignInCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<MasterStep<ActionOpened>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, sessionHash) is not { } session)
                {
                    return new MasterStep<ActionOpened>.SignedOut();
                }

                if ((await transaction.ReadOneAsync(MasterSql.KeyCountOf, new OperatorId(session.OperatorId))).Keys < KeysBeforeAnything)
                {
                    return Refuse<ActionOpened>("the operator has fewer keys than the tool asks before anything");
                }

                if (!OperatorActions.Built.Contains(asked.Kind) || OperatorActions.HasAddress(asked.Kind) != asked.Email is not null)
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

                var made = await begin(session.OperatorId, new OperatorKeyLookups(transaction));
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
                        made.State
                    )
                );
                if (asked.Email is { } email)
                {
                    await transaction.RunAsync(MasterSql.AskAddress, new NewActionAddress(id, email, asked.OwnerName));
                }

                // The sentence from the rows as written, as the approval and the command read them.
                var stored =
                    await transaction.ReadOptionalAsync(MasterSql.HoldActionToApprove, new ActionToApprove(id, session.OperatorId, session.Id))
                    ?? throw new DatabaseException("an action written in this transaction was not read back");
                return new MasterStep<ActionOpened>.Done(new ActionOpened(id, SentenceOf(stored), made.OptionsJson));
            },
            cancel
        );

    /// <summary>
    /// Approves an action, in order: the session's account is held, and the session must be live,
    /// of an operator with <see cref="KeysBeforeAnything"/> keys; the action is held, and must be
    /// that operator's, asked in that session, unapproved and unexpired, with its address where its
    /// kind has one, its support person still on the list and its team still in the registry;
    /// <paramref name="verify"/> must accept the answer against the action's own state, by a key of
    /// the operator's, whose counter must rise; then the action is approved with that key. A refusal
    /// writes nothing: the action waits for another touch until it expires.
    /// </summary>
    /// <returns>The sentence approved.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<MasterStep<string>> ApproveActionAsync(
        byte[] sessionHash,
        Guid action,
        Func<string, IPasskeyLookups, Task<AssertedPasskey?>> verify,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<MasterStep<string>>(
            Role,
            async transaction =>
            {
                if (await HeldSessionAsync(transaction, sessionHash) is not { } session)
                {
                    return new MasterStep<string>.SignedOut();
                }

                if ((await transaction.ReadOneAsync(MasterSql.KeyCountOf, new OperatorId(session.OperatorId))).Keys < KeysBeforeAnything)
                {
                    return Refuse<string>("the operator has fewer keys than the tool asks before anything");
                }

                if (
                    await transaction.ReadOptionalAsync(MasterSql.HoldActionToApprove, new ActionToApprove(action, session.OperatorId, session.Id)) is not
                    { } held
                )
                {
                    return Refuse<string>("the action is not waiting for this session's touch: unknown, another's, approved or expired");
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

                if (await verify(held.State, new OperatorKeyLookups(transaction)) is not { } key || key.Account != session.OperatorId)
                {
                    return Refuse<string>("the passkey library refused the answer, or it is another operator's key");
                }

                if (await transaction.ReadOptionalAsync(MasterSql.MoveKeyCount, new PasskeyUse(key.Account, key.CredentialId, key.SignCount)) is not { } used)
                {
                    return Refuse<string>("the key's counter did not rise above the one stored, or the key is gone");
                }

                if (await transaction.RunAsync(MasterSql.ApproveAction, new ActionApproval(action, used.Id)) != 1)
                {
                    throw new DatabaseException("an action held unapproved was not approved");
                }

                return new MasterStep<string>.Done(SentenceOf(held));
            },
            cancel
        );

    /// <summary>
    /// The record, in a live session of an operator with <see cref="KeysBeforeAnything"/> keys: the
    /// operator's own latest actions, and the support list now. Nothing is written.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<MasterStep<ActionRecord>> ActionsAsync(byte[] sessionHash, CancellationToken cancel) =>
        database.InTransactionAsync<MasterStep<ActionRecord>>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(MasterSql.SessionOf, new TokenHash(sessionHash)) is not { } session)
                {
                    return new MasterStep<ActionRecord>.SignedOut();
                }

                if ((await transaction.ReadOneAsync(MasterSql.KeyCountOf, new OperatorId(session.OperatorId))).Keys < KeysBeforeAnything)
                {
                    return Refuse<ActionRecord>("the operator has fewer keys than the tool asks before anything");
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
                held.Reason
            )
        );
}

/// <summary>
/// An action as the tool asks for it (0012): its kind and the columns that kind carries, the
/// address and the owner's name among them; every other column null.
/// </summary>
public sealed record ActionAsked(string Kind, Guid? TeamId, Guid? SupportPersonId, string? Name, string? OwnerName, string? Email, string? Reason, short? Hours);

/// <summary>An action asked for: its id, the sentence the operator approves, and the assertion's options.</summary>
public sealed record ActionOpened(Guid Action, string Sentence, string OptionsJson);

/// <summary>A person on the support list.</summary>
public sealed record ListedPerson(Guid Id, string Name);

/// <summary>An action as the record shows it: what it was for, who asked, when each thing happened, and how it ended.</summary>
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
    string? TeamName
);

/// <summary>The record: the latest actions and the support list now.</summary>
public sealed record ActionRecord(IReadOnlyList<ActionRow> Actions, IReadOnlyList<ListedPerson> SupportList);
