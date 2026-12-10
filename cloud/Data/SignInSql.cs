namespace InfernoCloud.Data;

/// <summary>
/// Every statement the sign-in service and its commands send the main database (#443 K10.4), but
/// the few that cross teams by design, which are in <see cref="SignInAcrossTeamsSql"/>. Each is a
/// constant with its argument record and its row record, below it.
/// <para>
/// The form, which the statement check (#443 K10.4, slice 6 of #434) reads: a statement on a team
/// table binds <c>team_id</c> to <c>@team</c>, although the sign-in service's policies would let
/// it reach every team; an insert writes <c>@team</c> to <c>team_id</c> and is one row of
/// <c>values</c>; every id is given, never left to a default (<c>uuidv7()</c> is not a function a
/// statement may call), and so is every time that is not the statement's own (<c>now()</c>).
/// </para>
/// </summary>
internal static class SignInSql
{
    // --- make-team (#434 B9) --------------------------------------------------------------------

    /// <summary>Whether an account has the address.</summary>
    internal static readonly Statement<Address, Taken> AccountOfAddress = Statement<Address, Taken>.Of(
        "select exists (select from account.user_account where email = @Email) as is_taken"
    );

    /// <summary>The team's row in the registry, active.</summary>
    internal static readonly Statement<RegistryRow, None> MakeRegistryRow = Statement<RegistryRow, None>.Of(
        "insert into operator.team (id, name) values (@team, @Name)"
    );

    /// <summary>The team's anchor row, which every row of the team hangs from.</summary>
    internal static readonly Statement<Anchor, None> MakeAnchor = Statement<Anchor, None>.Of(
        "insert into team.team (team_id) values (@team)"
    );

    /// <summary>The team's record of a person, by the name the team writes.</summary>
    internal static readonly Statement<NewPerson, None> MakePerson = Statement<NewPerson, None>.Of(
        "insert into team.person (team_id, id, name) values (@team, @Id, @Name)"
    );

    /// <summary>The owner's invitation, naming the owner's person.</summary>
    internal static readonly Statement<NewInvitation, None> InviteOwner = Statement<NewInvitation, None>.Of(
        """
        insert into team.invitation (team_id, id, email, role, person_id, token_hash, expires_at)
        values (@team, @Id, @Email, 'owner', @Person, @TokenHash, @ExpiresAt)
        """
    );

    /// <summary>The team's audit row for an action of the operator's (#434 B9).</summary>
    internal static readonly Statement<OperatorAudit, None> AuditOperator = Statement<OperatorAudit, None>.Of(
        """
        insert into team.audit_outbox (team_id, id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, 'operator', @Action, @Target, @TargetKind, @Detail)
        """
    );
}

/// <summary>An email address, lower-case.</summary>
internal sealed record Address(string Email);

/// <summary>Whether something is already there.</summary>
internal sealed record Taken(bool IsTaken);

/// <summary>A team's row in the registry.</summary>
internal sealed record RegistryRow(Guid Team, string Name);

/// <summary>A team's anchor row.</summary>
internal sealed record Anchor(Guid Team);

/// <summary>A person of a team.</summary>
internal sealed record NewPerson(Guid Team, Guid Id, string Name);

/// <summary>An invitation to a team, with the hash of its token.</summary>
internal sealed record NewInvitation(Guid Team, Guid Id, string Email, Guid Person, byte[] TokenHash, DateTimeOffset ExpiresAt);

/// <summary>An audit row of the team's for something the operator did.</summary>
internal sealed record OperatorAudit(Guid Team, Guid Id, string Action, Guid Target, string TargetKind, string Detail);
