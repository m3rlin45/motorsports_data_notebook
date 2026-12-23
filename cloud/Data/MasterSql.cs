namespace InfernoCloud.Data;

internal static class MasterSql
{
    internal static readonly Statement<NewIapOperator, None> MakeIapAccount = Statement<NewIapOperator, None>.Of(
        """
        insert into operator.operator_account (id, name, iap_subject) values (@Id, @Name, @Subject)
        on conflict (iap_subject) do nothing
        """
    );

    internal static readonly Statement<IapSubject, OperatorRow> HoldIapAccount = Statement<IapSubject, OperatorRow>.Of(
        "select id from operator.operator_account where iap_subject = @Subject and removed_at is null for update"
    );

    internal static readonly Statement<NewSession, None> MakeSession = Statement<NewSession, None>.Of(
        """
        insert into operator.operator_session (id, operator_id, token_hash, created_at, expires_at, is_iap)
        values (@Id, @Operator, @TokenHash, @CreatedAt, @ExpiresAt, true)
        """
    );

    internal static readonly Statement<IapSession, SessionRow> IapSessionOf = Statement<IapSession, SessionRow>.Of(
        """
        select s.id, s.operator_id, a.name
        from operator.operator_session s
        join operator.operator_account a on a.id = s.operator_id
        where a.iap_subject = @Subject and a.removed_at is null and s.token_hash = @Hash
            and s.is_iap and s.ended_at is null and s.expires_at > clock_timestamp()
        for share of s
        """
    );

    internal static readonly Statement<IapSession, None> EndIapSession = Statement<IapSession, None>.Of(
        """
        update operator.operator_session s set ended_at = clock_timestamp()
        from operator.operator_account a
        where a.id = s.operator_id and a.iap_subject = @Subject and s.token_hash = @Hash and s.is_iap and s.ended_at is null
        """
    );

    internal static readonly Statement<None, RegisteredTeam> Teams = Statement<None, RegisteredTeam>.Of(
        "select id, name, status, is_test from operator.team order by name, id"
    );

    internal static readonly Statement<SupportPersonOnList, ListedName> NameOnList = Statement<SupportPersonOnList, ListedName>.Of(
        "select name from operator.support_person where id = @Person and removed_at is null"
    );

    internal static readonly Statement<TeamAt, ListedName> TeamOnRegistry = Statement<TeamAt, ListedName>.Of("select name from operator.team where id = @team");

    internal static readonly Statement<None, ListedPerson> SupportList = Statement<None, ListedPerson>.Of(
        "select id, name from operator.support_person where removed_at is null order by name, id"
    );

    // The newest link held for a test address (#977), refused here once a day old: the job runner that deletes it is hourly.
    internal static readonly Statement<HeldMailOf, HeldLink> NewestHeldLink = Statement<HeldMailOf, HeldLink>.Of(
        """
        select link from operator.held_mail
        where address = @Address and kind = @Kind and now() - created_at < interval '1 day'
        order by created_at desc, id desc
        limit 1
        """
    );

    internal static readonly Statement<NewAction, None> AskAction = Statement<NewAction, None>.Of(
        """
        insert into operator.operator_action
            (id, operator_id, session_id, kind, team_id, support_person_id, name, reason, hours, state, confirmation_hash, is_test)
        values (@Id, @Operator, @Session, @Kind, @Team, @SupportPerson, @Name, @Reason, @Hours, '', @ConfirmationHash, @IsTest)
        """
    );

    internal static readonly Statement<NewActionAddress, None> AskAddress = Statement<NewActionAddress, None>.Of(
        "insert into operator.operator_action_address (action_id, email, owner_name) values (@Action, @Email, @OwnerName)"
    );

    // An unexpired IAP action, held for the rest of the transaction where it waits for approval by the operator in
    // the same session; with its address, where it has one, the support person's name
    // as the list has it now and the team's as the registry has it. No row otherwise.
    internal static readonly Statement<ActionToApprove, ActionHeld> HoldActionToApprove = Statement<ActionToApprove, ActionHeld>.Of(
        """
        select a.kind, a.name, a.support_person_id, d.email, d.owner_name, p.name as listed_name,
            a.team_id, t.name as team_name, a.hours, a.reason, a.is_test
        from operator.operator_action a
        left join operator.operator_action_address d on d.action_id = a.id
        left join operator.support_person p on p.id = a.support_person_id and p.removed_at is null
        left join operator.team t on t.id = a.team_id
        where a.id = @Action and a.operator_id = @Operator and a.session_id = @Session
            and a.confirmation_hash = @ConfirmationHash and a.approved_at is null and a.iap_approved_at is null
            and clock_timestamp() - a.asked_at < interval '5 minutes'
        for update of a
        """
    );

    internal static readonly Statement<ActionToApprove, None> ApproveAction = Statement<ActionToApprove, None>.Of(
        """
        update operator.operator_action set iap_approved_at = clock_timestamp()
        where id = @Action and operator_id = @Operator and session_id = @Session
            and confirmation_hash = @ConfirmationHash and approved_at is null and iap_approved_at is null
            and clock_timestamp() - asked_at < interval '5 minutes'
            and exists (
                select from operator.operator_session s
                where s.id = @Session and s.operator_id = @Operator and s.is_iap
                    and s.expires_at > clock_timestamp() and s.ended_at is null
            )
        """
    );

    internal static readonly Statement<OperatorId, ActionRow> Actions = Statement<OperatorId, ActionRow>.Of(
        """
        select a.id, a.kind, o.name as operator_name, a.name, a.team_id, p.name as listed_name, a.reason, a.hours,
            a.asked_at, a.confirmation_hash is not null and a.iap_approved_at is null
                and now() - a.asked_at < interval '5 minutes' as is_waiting,
            a.iap_approved_at as approved_at, a.started_at, a.ended_at, a.outcome,
            t.name as team_name, a.is_test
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

internal sealed record IapSubject(string Subject);

internal sealed record OperatorRow(Guid Id);

internal sealed record NewIapOperator(Guid Id, string Name, string Subject);

internal sealed record OperatorId(Guid Operator);

internal sealed record IapSession(string Subject, byte[] Hash);

internal sealed record NewSession(Guid Id, Guid Operator, byte[] TokenHash, DateTime CreatedAt, DateTime ExpiresAt);

internal sealed record SessionRow(Guid Id, Guid OperatorId, string Name);

internal sealed record SupportPersonOnList(Guid Person);

internal sealed record ListedName(string Name);

internal sealed record HeldMailOf(string Address, string Kind);

internal sealed record HeldLink(string Link);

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
    byte[] ConfirmationHash,
    bool IsTest
);

internal sealed record NewActionAddress(Guid Action, string Email, string? OwnerName);

internal sealed record ActionToApprove(Guid Action, Guid Operator, Guid Session, byte[] ConfirmationHash);

internal sealed record ActionHeld(
    string Kind,
    string? Name,
    Guid? SupportPersonId,
    string? Email,
    string? OwnerName,
    string? ListedName,
    Guid? TeamId,
    string? TeamName,
    short? Hours,
    string? Reason,
    bool IsTest
);
