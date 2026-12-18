namespace InfernoCloud.Data;

/// <summary>
/// The statements of the master tool (#434 B9; slice 8, piece B2), sent as its role
/// (<see cref="MasterDatabase.Role"/>): the operator's own accounts, security keys, enrolments,
/// sessions and the passkey library's ceremonies, and the registry of teams to read. None reads or
/// writes an account of a user's, or a team's rows.
/// </summary>
/// <remarks>
/// An enrolment, a session and a ceremony are written with when they were made and when they end,
/// both from the service's clock (<see cref="MasterDatabase"/>'s lifetimes), and each row's check
/// holds the one to the other (0011), so that no row is written to last longer. Whether one has
/// ended is the database's <c>now()</c>. A ceremony, an enrolment and a session are used or ended
/// by the one update that finds them unused and unexpired, so that of two answers one has it.
/// </remarks>
internal static class MasterSql
{
    // --- The master-enrol command ---------------------------------------------------------------

    /// <summary>The live operator account of the name, held for the rest of the transaction; no row when there is none.</summary>
    internal static readonly Statement<OperatorName, OperatorRow> HoldAccountByName = Statement<OperatorName, OperatorRow>.Of(
        "select id from operator.operator_account where name = @Name and removed_at is null for update"
    );

    /// <summary>A new operator account of the name. Two made at once of one name: the second is refused by the live name's unique index.</summary>
    internal static readonly Statement<NewOperator, None> MakeAccount = Statement<NewOperator, None>.Of(
        "insert into operator.operator_account (id, name) values (@Id, @Name)"
    );

    /// <summary>How many security keys an operator has.</summary>
    internal static readonly Statement<OperatorId, KeyCount> KeyCountOf = Statement<OperatorId, KeyCount>.Of(
        "select count(*) as keys from operator.operator_credential where operator_id = @Operator"
    );

    /// <summary>Every security key of an operator, removed: for an enrolment that replaces them.</summary>
    internal static readonly Statement<OperatorId, None> RemoveKeys = Statement<OperatorId, None>.Of(
        "delete from operator.operator_credential where operator_id = @Operator"
    );

    /// <summary>Every live session of an operator, ended.</summary>
    internal static readonly Statement<OperatorId, None> EndSessionsOf = Statement<OperatorId, None>.Of(
        "update operator.operator_session set ended_at = now() where operator_id = @Operator and ended_at is null"
    );

    /// <summary>An enrolment: the hash of a token made on the operator's machine, good for fifteen minutes.</summary>
    internal static readonly Statement<NewEnrolment, None> MakeEnrolment = Statement<NewEnrolment, None>.Of(
        """
        insert into operator.operator_enrolment (id, operator_id, token_hash, replaces_keys, created_at, expires_at)
        values (@Id, @Operator, @TokenHash, @ReplacesKeys, @CreatedAt, @ExpiresAt)
        """
    );

    /// <summary>
    /// Every enrolment of an operator still unused, closed: a new enrolment, or a key enrolled,
    /// leaves no older link that still opens.
    /// </summary>
    internal static readonly Statement<OperatorId, None> CloseEnrolmentsOf = Statement<OperatorId, None>.Of(
        "update operator.operator_enrolment set used_at = now() where operator_id = @Operator and used_at is null"
    );

    // --- Ceremonies ----------------------------------------------------------------------------

    /// <summary>
    /// A ceremony, holding the passkey library's state, for five minutes: the browser's own timeout.
    /// What it names is held by its kind (0011).
    /// </summary>
    internal static readonly Statement<NewCeremony, None> BeginCeremony = Statement<NewCeremony, None>.Of(
        """
        insert into operator.operator_ceremony (id, kind, state, operator_id, enrolment_id, session_id, approval_id, created_at, expires_at)
        values (@Id, @Kind, @State, @Operator, @Enrolment, @Session, @Approval, @CreatedAt, @ExpiresAt)
        """
    );

    /// <summary>
    /// A ceremony, used: the one update that finds it of the kind, begun in the session given (none
    /// for an enrolment's and a sign-in's), unused and unexpired. It answers the library's state and
    /// what the ceremony names.
    /// </summary>
    internal static readonly Statement<CeremonyToSpend, SpentOperatorCeremony> SpendCeremony = Statement<
        CeremonyToSpend,
        SpentOperatorCeremony
    >.Of(
        """
        update operator.operator_ceremony set used_at = now()
        where id = @Ceremony and kind = @Kind and session_id is not distinct from @Session
            and used_at is null and expires_at > now()
        returning state, operator_id, enrolment_id
        """
    );

    // --- Enrolment -----------------------------------------------------------------------------

    /// <summary>
    /// The enrolment of a token's hash, unused and unexpired, of a live account that has no key: the
    /// account it is for. No row otherwise. Read to open its ceremony; nothing is held.
    /// </summary>
    internal static readonly Statement<TokenHash, EnrolmentRow> EnrolmentToOpen = Statement<TokenHash, EnrolmentRow>.Of(
        """
        select e.id, e.operator_id, a.name
        from operator.operator_enrolment e
        join operator.operator_account a on a.id = e.operator_id
        where e.token_hash = @Hash and e.used_at is null and e.expires_at > now() and a.removed_at is null
            and not exists (select from operator.operator_credential c where c.operator_id = e.operator_id)
        """
    );

    /// <summary>
    /// An enrolment, held for the rest of the transaction where it is still unused and unexpired; no
    /// row otherwise. A second answer to the same enrolment waits here for the first, and then finds
    /// it used.
    /// </summary>
    internal static readonly Statement<EnrolmentId, EnrolmentHeld> HoldEnrolment = Statement<EnrolmentId, EnrolmentHeld>.Of(
        """
        select operator_id from operator.operator_enrolment
        where id = @Enrolment and used_at is null and expires_at > now()
        for update
        """
    );

    // --- Accounts and keys ---------------------------------------------------------------------

    /// <summary>
    /// A live operator account, held for the rest of the transaction: what a key is added to, so
    /// that two keys added at once take places one after the other. No row when it is removed or
    /// gone.
    /// </summary>
    internal static readonly Statement<OperatorId, OperatorRow> HoldAccount = Statement<OperatorId, OperatorRow>.Of(
        "select id from operator.operator_account where id = @Operator and removed_at is null for update"
    );

    /// <summary>Whether a live operator account has the id.</summary>
    internal static readonly Statement<AccountId, Taken> AccountExists = Statement<AccountId, Taken>.Of(
        "select exists (select from operator.operator_account where id = @Id and removed_at is null) as is_taken"
    );

    /// <summary>The operator a security key is of, by the key's credential id; no row when none has it.</summary>
    internal static readonly Statement<CredentialKey, KeyOwner> AccountOfKey = Statement<CredentialKey, KeyOwner>.Of(
        "select operator_id from operator.operator_credential where credential_id = @CredentialId"
    );

    /// <summary>A security key of an operator, by its credential id: what an assertion is verified against.</summary>
    internal static readonly Statement<PasskeyKey, StoredPasskey> KeyOfAccount = Statement<PasskeyKey, StoredPasskey>.Of(
        """
        select public_key, sign_count, is_backup_eligible, created_at
        from operator.operator_credential where operator_id = @Account and credential_id = @CredentialId
        """
    );

    /// <summary>Every security key of an operator, as the library lists them: to ask for one, or to keep a key from being added twice.</summary>
    /// <remarks>
    /// The transports a key's browser reported are kept with it (0011) but not read back: the data
    /// layer reads no array, and an assertion's options that list a key without them let the browser
    /// try every way to it, which a security key on USB or NFC answers either way.
    /// </remarks>
    internal static readonly Statement<OperatorId, KeptPasskey> KeysForLibrary = Statement<OperatorId, KeptPasskey>.Of(
        """
        select credential_id, public_key, sign_count, is_backup_eligible, created_at
        from operator.operator_credential where operator_id = @Operator
        order by place
        """
    );

    /// <summary>
    /// The first free place of an operator's keys, of the four; none when all four are taken. Read
    /// with the account held (<see cref="HoldAccount"/>).
    /// </summary>
    internal static readonly Statement<OperatorId, FreePlace> FreePlaceOf = Statement<OperatorId, FreePlace>.Of(
        """
        select min(p.place)::smallint as place
        from generate_series(1, 4) as p (place)
        where not exists (select from operator.operator_credential c where c.operator_id = @Operator and c.place = p.place)
        """
    );

    /// <summary>A security key the library accepted, saved in its place.</summary>
    internal static readonly Statement<NewKey, None> SaveKey = Statement<NewKey, None>.Of(
        """
        insert into operator.operator_credential (id, operator_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
        values (@Id, @Operator, @Place, @CredentialId, @PublicKey, @SignCount, @IsBackupEligible, @Transports)
        """
    );

    /// <summary>
    /// A key's counter and last use, written after an assertion: the one update that finds the
    /// operator's key with a counter the new one rises above, or both at zero. It answers the key's row.
    /// </summary>
    internal static readonly Statement<PasskeyUse, PasskeyRow> MoveKeyCount = Statement<PasskeyUse, PasskeyRow>.Of(
        """
        update operator.operator_credential set sign_count = @SignCount, last_used_at = now()
        where operator_id = @User and credential_id = @CredentialId
            and (sign_count < @SignCount or (sign_count = 0 and @SignCount = 0))
        returning id
        """
    );

    /// <summary>An operator's keys as the tool shows them: their places and times, never a key's id or public key.</summary>
    internal static readonly Statement<OperatorId, KeyShown> KeysShown = Statement<OperatorId, KeyShown>.Of(
        "select place, created_at, last_used_at from operator.operator_credential where operator_id = @Operator order by place"
    );

    // --- Sessions ------------------------------------------------------------------------------

    /// <summary>A session, for ten minutes and not a second more.</summary>
    internal static readonly Statement<NewSession, None> MakeSession = Statement<NewSession, None>.Of(
        """
        insert into operator.operator_session (id, operator_id, token_hash, created_at, expires_at)
        values (@Id, @Operator, @TokenHash, @CreatedAt, @ExpiresAt)
        """
    );

    /// <summary>
    /// The live operator account a session of a token's hash is of, held for the rest of the
    /// transaction, whether or not the session is live; no row otherwise. A step that writes in a
    /// session holds the account first, as the master-enrol command does, and only then reads the
    /// session (<see cref="SessionOf"/>), which an enrolment that replaced the keys may have ended
    /// while the step waited.
    /// </summary>
    internal static readonly Statement<TokenHash, OperatorRow> HoldAccountOfSession = Statement<TokenHash, OperatorRow>.Of(
        """
        select a.id
        from operator.operator_session s
        join operator.operator_account a on a.id = s.operator_id
        where s.token_hash = @Hash and a.removed_at is null
        for update of a
        """
    );

    /// <summary>
    /// A live session of a token's hash, of a live account: the session, its operator and the
    /// operator's name, and the session's row shared for the rest of the transaction, so that it is
    /// not ended under a step that rests on it. No row otherwise.
    /// </summary>
    internal static readonly Statement<TokenHash, SessionRow> SessionOf = Statement<TokenHash, SessionRow>.Of(
        """
        select s.id, s.operator_id, a.name
        from operator.operator_session s
        join operator.operator_account a on a.id = s.operator_id
        where s.token_hash = @Hash and s.ended_at is null and s.expires_at > now() and a.removed_at is null
        for share of s
        """
    );

    /// <summary>A session, ended, by its token's hash.</summary>
    internal static readonly Statement<TokenHash, None> EndSession = Statement<TokenHash, None>.Of(
        "update operator.operator_session set ended_at = now() where token_hash = @Hash and ended_at is null"
    );

    // --- The registry ----------------------------------------------------------------------------

    /// <summary>Every team of the registry, by name.</summary>
    internal static readonly Statement<None, RegisteredTeam> Teams = Statement<None, RegisteredTeam>.Of(
        "select id, name, status from operator.team order by name, id"
    );

    // --- The operator's actions (part C) --------------------------------------------------------

    /// <summary>A person on the support list now: their name; no row where the id is none of the list's, or was taken off it.</summary>
    internal static readonly Statement<SupportPersonOnList, ListedName> NameOnList = Statement<SupportPersonOnList, ListedName>.Of(
        "select name from operator.support_person where id = @Person and removed_at is null"
    );

    /// <summary>The name of a team of the registry, whatever its status; no row where the registry has none of that id.</summary>
    internal static readonly Statement<TeamAt, ListedName> TeamOnRegistry = Statement<TeamAt, ListedName>.Of("select name from operator.team where id = @team");

    /// <summary>The support list now, by name: whom the tool offers to take off it.</summary>
    internal static readonly Statement<None, ListedPerson> SupportList = Statement<None, ListedPerson>.Of(
        "select id, name from operator.support_person where removed_at is null order by name, id"
    );

    /// <summary>
    /// An action asked for, waiting for its touch: what it is, and the passkey library's state of
    /// the assertion that approves it, for five minutes by the database's clock: when it was asked
    /// is 0012's default, which the tool may not write, and <see cref="HoldActionToApprove"/> counts
    /// the five minutes from it. The tool writes no other column (Policies.cs).
    /// </summary>
    internal static readonly Statement<NewAction, None> AskAction = Statement<NewAction, None>.Of(
        """
        insert into operator.operator_action
            (id, operator_id, session_id, kind, team_id, support_person_id, name, reason, hours, state)
        values (@Id, @Operator, @Session, @Kind, @Team, @SupportPerson, @Name, @Reason, @Hours, @State)
        """
    );

    /// <summary>The address an action is for, and make team's owner's name, in a row of their own (0012).</summary>
    internal static readonly Statement<NewActionAddress, None> AskAddress = Statement<NewActionAddress, None>.Of(
        "insert into operator.operator_action_address (action_id, email, owner_name) values (@Action, @Email, @OwnerName)"
    );

    /// <summary>
    /// An action, held for the rest of the transaction where it waits for its touch: asked by the
    /// operator, in the session given, not approved and not expired; with its address, where it has
    /// one, the support person's name as the list has it now and the team's as the registry has it.
    /// No row otherwise.
    /// </summary>
    internal static readonly Statement<ActionToApprove, ActionHeld> HoldActionToApprove = Statement<ActionToApprove, ActionHeld>.Of(
        """
        select a.kind, a.state, a.name, a.support_person_id, d.email, d.owner_name, p.name as listed_name,
            a.team_id, t.name as team_name, a.hours, a.reason
        from operator.operator_action a
        left join operator.operator_action_address d on d.action_id = a.id
        left join operator.support_person p on p.id = a.support_person_id and p.removed_at is null
        left join operator.team t on t.id = a.team_id
        where a.id = @Action and a.operator_id = @Operator and a.session_id = @Session
            and a.approved_at is null and now() - a.asked_at < interval '5 minutes'
        for update of a
        """
    );

    /// <summary>An action, approved by the key of the row given: the one update that finds it unapproved.</summary>
    internal static readonly Statement<ActionApproval, None> ApproveAction = Statement<ActionApproval, None>.Of(
        "update operator.operator_action set approved_at = now(), approved_with = @Key where id = @Action and approved_at is null"
    );

    /// <summary>
    /// The operator's latest fifty actions, newest first, as the tool shows them: never an address,
    /// which the command clears as it ends one. Another operator's are not the tool's to read (each
    /// is in the operator's log).
    /// </summary>
    internal static readonly Statement<OperatorId, ActionRow> Actions = Statement<OperatorId, ActionRow>.Of(
        """
        select a.id, a.kind, o.name as operator_name, a.name, a.team_id, p.name as listed_name, a.reason, a.hours,
            a.asked_at, a.approved_at is null and now() - a.asked_at < interval '5 minutes' as is_waiting, a.approved_at, a.started_at, a.ended_at, a.outcome,
            t.name as team_name
        from operator.operator_action a
        join operator.operator_account o on o.id = a.operator_id
        left join operator.support_person p on p.id = a.support_person_id
        left join operator.team t on t.id = a.team_id
        where a.operator_id = @Operator
        order by a.asked_at desc, a.id desc
        limit 50
        """
    );
}

internal sealed record OperatorName(string Name);

internal sealed record OperatorRow(Guid Id);

internal sealed record NewOperator(Guid Id, string Name);

internal sealed record OperatorId(Guid Operator);

internal sealed record KeyCount(long Keys);

internal sealed record NewEnrolment(Guid Id, Guid Operator, byte[] TokenHash, bool ReplacesKeys, DateTime CreatedAt, DateTime ExpiresAt);

internal sealed record NewCeremony(
    Guid Id,
    string Kind,
    string State,
    Guid? Operator,
    Guid? Enrolment,
    Guid? Session,
    Guid? Approval,
    DateTime CreatedAt,
    DateTime ExpiresAt
);

internal sealed record CeremonyToSpend(Guid Ceremony, string Kind, Guid? Session);

internal sealed record SpentOperatorCeremony(string State, Guid? OperatorId, Guid? EnrolmentId);

internal sealed record TokenHash(byte[] Hash);

internal sealed record EnrolmentRow(Guid Id, Guid OperatorId, string Name);

internal sealed record EnrolmentId(Guid Enrolment);

internal sealed record EnrolmentHeld(Guid OperatorId);

internal sealed record KeyOwner(Guid OperatorId);

internal sealed record FreePlace(short? Place);

internal sealed record NewKey(
    Guid Id,
    Guid Operator,
    short Place,
    byte[] CredentialId,
    byte[] PublicKey,
    long SignCount,
    bool IsBackupEligible,
    string[]? Transports
);

internal sealed record NewSession(Guid Id, Guid Operator, byte[] TokenHash, DateTime CreatedAt, DateTime ExpiresAt);

internal sealed record SessionRow(Guid Id, Guid OperatorId, string Name);

internal sealed record SupportPersonOnList(Guid Person);

internal sealed record ListedName(string Name);

internal sealed record NewAction(
    Guid Id,
    Guid Operator,
    Guid Session,
    string Kind,
    Guid? Team,
    Guid? SupportPerson,
    string? Name,
    string? Reason,
    short? Hours,
    string State
);

internal sealed record NewActionAddress(Guid Action, string Email, string? OwnerName);

internal sealed record ActionToApprove(Guid Action, Guid Operator, Guid Session);

internal sealed record ActionHeld(
    string Kind,
    string State,
    string? Name,
    Guid? SupportPersonId,
    string? Email,
    string? OwnerName,
    string? ListedName,
    Guid? TeamId,
    string? TeamName,
    short? Hours,
    string? Reason
);

internal sealed record ActionApproval(Guid Action, Guid Key);
