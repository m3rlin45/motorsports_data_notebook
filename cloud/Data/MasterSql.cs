namespace InfernoCloud.Data;

internal static class MasterSql
{

    internal static readonly Statement<OperatorName, OperatorRow> HoldAccountByName = Statement<OperatorName, OperatorRow>.Of(
        "select id from operator.operator_account where name = @Name and removed_at is null for update"
    );

    internal static readonly Statement<NewOperator, None> MakeAccount = Statement<NewOperator, None>.Of(
        "insert into operator.operator_account (id, name) values (@Id, @Name)"
    );

    internal static readonly Statement<OperatorId, KeyCount> KeyCountOf = Statement<OperatorId, KeyCount>.Of(
        "select count(*) as keys from operator.operator_credential where operator_id = @Operator"
    );

    internal static readonly Statement<OperatorId, None> RemoveKeys = Statement<OperatorId, None>.Of(
        "delete from operator.operator_credential where operator_id = @Operator"
    );

    internal static readonly Statement<OperatorId, None> EndSessionsOf = Statement<OperatorId, None>.Of(
        "update operator.operator_session set ended_at = now() where operator_id = @Operator and ended_at is null"
    );

    internal static readonly Statement<NewEnrolment, None> MakeEnrolment = Statement<NewEnrolment, None>.Of(
        """
        insert into operator.operator_enrolment (id, operator_id, token_hash, replaces_keys, created_at, expires_at)
        values (@Id, @Operator, @TokenHash, @ReplacesKeys, @CreatedAt, @ExpiresAt)
        """
    );

    internal static readonly Statement<OperatorId, None> CloseEnrolmentsOf = Statement<OperatorId, None>.Of(
        "update operator.operator_enrolment set used_at = now() where operator_id = @Operator and used_at is null"
    );

    internal static readonly Statement<NewCeremony, None> BeginCeremony = Statement<NewCeremony, None>.Of(
        """
        insert into operator.operator_ceremony (id, kind, state, operator_id, enrolment_id, session_id, approval_id, created_at, expires_at)
        values (@Id, @Kind, @State, @Operator, @Enrolment, @Session, @Approval, @CreatedAt, @ExpiresAt)
        """
    );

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

    internal static readonly Statement<TokenHash, EnrolmentRow> EnrolmentToOpen = Statement<TokenHash, EnrolmentRow>.Of(
        """
        select e.id, e.operator_id, a.name
        from operator.operator_enrolment e
        join operator.operator_account a on a.id = e.operator_id
        where e.token_hash = @Hash and e.used_at is null and e.expires_at > now() and a.removed_at is null
            and not exists (select from operator.operator_credential c where c.operator_id = e.operator_id)
        """
    );

    // An enrolment, held for the rest of the transaction where it is still unused and unexpired; no row otherwise.
    // A second answer to the same enrolment waits here for the first, and then finds it used.
    internal static readonly Statement<EnrolmentId, EnrolmentHeld> HoldEnrolment = Statement<EnrolmentId, EnrolmentHeld>.Of(
        """
        select operator_id from operator.operator_enrolment
        where id = @Enrolment and used_at is null and expires_at > now()
        for update
        """
    );

    internal static readonly Statement<OperatorId, OperatorRow> HoldAccount = Statement<OperatorId, OperatorRow>.Of(
        "select id from operator.operator_account where id = @Operator and removed_at is null for update"
    );

    internal static readonly Statement<AccountId, Taken> AccountExists = Statement<AccountId, Taken>.Of(
        "select exists (select from operator.operator_account where id = @Id and removed_at is null) as is_taken"
    );

    internal static readonly Statement<CredentialKey, KeyOwner> AccountOfKey = Statement<CredentialKey, KeyOwner>.Of(
        "select operator_id from operator.operator_credential where credential_id = @CredentialId"
    );

    internal static readonly Statement<PasskeyKey, StoredPasskey> KeyOfAccount = Statement<PasskeyKey, StoredPasskey>.Of(
        """
        select public_key, sign_count, is_backup_eligible, created_at
        from operator.operator_credential where operator_id = @Account and credential_id = @CredentialId
        """
    );

    internal static readonly Statement<OperatorId, KeptPasskey> KeysForLibrary = Statement<OperatorId, KeptPasskey>.Of(
        """
        select credential_id, public_key, sign_count, is_backup_eligible, created_at
        from operator.operator_credential where operator_id = @Operator
        order by place
        """
    );

    internal static readonly Statement<OperatorId, FreePlace> FreePlaceOf = Statement<OperatorId, FreePlace>.Of(
        """
        select min(p.place)::smallint as place
        from generate_series(1, 4) as p (place)
        where not exists (select from operator.operator_credential c where c.operator_id = @Operator and c.place = p.place)
        """
    );

    internal static readonly Statement<NewKey, None> SaveKey = Statement<NewKey, None>.Of(
        """
        insert into operator.operator_credential (id, operator_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
        values (@Id, @Operator, @Place, @CredentialId, @PublicKey, @SignCount, @IsBackupEligible, @Transports)
        """
    );

    internal static readonly Statement<PasskeyUse, PasskeyRow> MoveKeyCount = Statement<PasskeyUse, PasskeyRow>.Of(
        """
        update operator.operator_credential set sign_count = @SignCount, last_used_at = now()
        where operator_id = @User and credential_id = @CredentialId
            and (sign_count < @SignCount or (sign_count = 0 and @SignCount = 0))
        returning id
        """
    );

    internal static readonly Statement<OperatorId, KeyShown> KeysShown = Statement<OperatorId, KeyShown>.Of(
        "select place, created_at, last_used_at from operator.operator_credential where operator_id = @Operator order by place"
    );

    internal static readonly Statement<NewSession, None> MakeSession = Statement<NewSession, None>.Of(
        """
        insert into operator.operator_session (id, operator_id, token_hash, created_at, expires_at)
        values (@Id, @Operator, @TokenHash, @CreatedAt, @ExpiresAt)
        """
    );

    internal static readonly Statement<TokenHash, OperatorRow> HoldAccountOfSession = Statement<TokenHash, OperatorRow>.Of(
        """
        select a.id
        from operator.operator_session s
        join operator.operator_account a on a.id = s.operator_id
        where s.token_hash = @Hash and a.removed_at is null
        for update of a
        """
    );

    internal static readonly Statement<TokenHash, SessionRow> SessionOf = Statement<TokenHash, SessionRow>.Of(
        """
        select s.id, s.operator_id, a.name
        from operator.operator_session s
        join operator.operator_account a on a.id = s.operator_id
        where s.token_hash = @Hash and s.ended_at is null and s.expires_at > now() and a.removed_at is null
        for share of s
        """
    );

    internal static readonly Statement<TokenHash, None> EndSession = Statement<TokenHash, None>.Of(
        "update operator.operator_session set ended_at = now() where token_hash = @Hash and ended_at is null"
    );

    internal static readonly Statement<None, RegisteredTeam> Teams = Statement<None, RegisteredTeam>.Of(
        "select id, name, status from operator.team order by name, id"
    );

    internal static readonly Statement<SupportPersonOnList, ListedName> NameOnList = Statement<SupportPersonOnList, ListedName>.Of(
        "select name from operator.support_person where id = @Person and removed_at is null"
    );

    internal static readonly Statement<TeamAt, ListedName> TeamOnRegistry = Statement<TeamAt, ListedName>.Of("select name from operator.team where id = @team");

    internal static readonly Statement<None, ListedPerson> SupportList = Statement<None, ListedPerson>.Of(
        "select id, name from operator.support_person where removed_at is null order by name, id"
    );

    internal static readonly Statement<NewAction, None> AskAction = Statement<NewAction, None>.Of(
        """
        insert into operator.operator_action
            (id, operator_id, session_id, kind, team_id, support_person_id, name, reason, hours, state)
        values (@Id, @Operator, @Session, @Kind, @Team, @SupportPerson, @Name, @Reason, @Hours, @State)
        """
    );

    internal static readonly Statement<NewActionAddress, None> AskAddress = Statement<NewActionAddress, None>.Of(
        "insert into operator.operator_action_address (action_id, email, owner_name) values (@Action, @Email, @OwnerName)"
    );

    // An action, held for the rest of the transaction where it waits for its touch: asked by the operator, in the
    // session given, not approved and not expired; with its address, where it has one, the support person's name
    // as the list has it now and the team's as the registry has it. No row otherwise.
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

    internal static readonly Statement<ActionApproval, None> ApproveAction = Statement<ActionApproval, None>.Of(
        "update operator.operator_action set approved_at = now(), approved_with = @Key where id = @Action and approved_at is null"
    );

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
