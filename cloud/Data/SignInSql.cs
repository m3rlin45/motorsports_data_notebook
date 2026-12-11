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

    // --- Enrolling by invitation (#434 B2, B7) ---------------------------------------------------

    /// <summary>
    /// The invitation a link names, if it can be accepted now, with what its page shows: pending
    /// and unexpired, with its address, naming a person the team has not removed (an invitation
    /// that names none is not accepted), of a team that is active, its address no account's.
    /// </summary>
    internal static readonly Statement<InvitationAt, AcceptableInvitation> InvitationToAccept = Statement<
        InvitationAt,
        AcceptableInvitation
    >.Of(
        """
        select i.id, i.email, i.role, p.name as person_name, o.name as team_name
        from team.invitation i
        join team.person p on p.team_id = @team and p.id = i.person_id and p.removed_at is null
        join operator.team o on o.id = @team and o.status = 'active'
        where i.team_id = @team and i.token_hash = @TokenHash and i.accepted_at is null and i.expires_at > now()
            and i.email is not null
            and not exists (select from account.user_account u where u.email = i.email)
        """
    );

    /// <summary>A registration ceremony bound to an invitation, holding the passkey library's state.</summary>
    internal static readonly Statement<NewRegistration, None> BeginRegistration = Statement<NewRegistration, None>.Of(
        """
        insert into account.webauthn_ceremony (id, kind, state, team_id, invitation_id, expires_at)
        values (@Id, 'registration', @State, @team, @Invitation, @ExpiresAt)
        """
    );

    /// <summary>
    /// A registration ceremony bound to an invitation, used: the one update that finds it unused
    /// and unexpired, so that of two answers one has it. It answers the library's state and the
    /// invitation, which the caller then compares with the one the link names.
    /// </summary>
    internal static readonly Statement<CeremonyId, SpentRegistration> SpendRegistration = Statement<
        CeremonyId,
        SpentRegistration
    >.Of(
        """
        update account.webauthn_ceremony set used_at = now()
        where id = @Ceremony and kind = 'registration' and invitation_id is not null
            and used_at is null and expires_at > now()
        returning state, team_id, invitation_id
        """
    );

    /// <summary>
    /// The invitation accepted and its address cleared: the one update that finds it still
    /// pending and unexpired, with its address and its person. It answers the address it held, the
    /// role and the person (PostgreSQL 18's <c>old</c>: the row before the update).
    /// </summary>
    internal static readonly Statement<InvitationOf, ClosedInvitation> CloseInvitation = Statement<
        InvitationOf,
        ClosedInvitation
    >.Of(
        """
        update team.invitation set accepted_at = now(), email = null
        where team_id = @team and id = @Invitation and accepted_at is null and expires_at > now()
            and email is not null and person_id is not null
        returning old.email, role, person_id
        """
    );

    /// <summary>An account, its address verified by the invitation it was mailed (#434 B2).</summary>
    internal static readonly Statement<NewAccount, None> MakeAccount = Statement<NewAccount, None>.Of(
        "insert into account.user_account (id, email, email_verified_at) values (@Id, @Email, now())"
    );

    /// <summary>An account's first passkey, in the first of its ten places.</summary>
    internal static readonly Statement<FirstPasskey, None> AddFirstPasskey = Statement<FirstPasskey, None>.Of(
        """
        insert into account.credential (id, user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
        values (@Id, @User, 1, @CredentialId, @PublicKey, @SignCount, @IsBackupEligible, @Transports)
        """
    );

    /// <summary>A membership, with the role and the person its invitation names; its audit row is the trigger's.</summary>
    internal static readonly Statement<NewMembership, None> MakeMembership = Statement<NewMembership, None>.Of(
        "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @Id, @Person, @User, @Role)"
    );

    /// <summary>The account's security event for its enrolment.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordEnrolment = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'enrolled', @Detail)"
    );

    // --- What the passkey library asks of the database (PasskeyLookups) -------------------------

    /// <summary>Whether an account has the id.</summary>
    internal static readonly Statement<AccountId, Taken> AccountExists = Statement<AccountId, Taken>.Of(
        "select exists (select from account.user_account where id = @Id) as is_taken"
    );

    /// <summary>The account a passkey is of, by the passkey's id; no row when none has it.</summary>
    internal static readonly Statement<CredentialKey, CredentialOwner> AccountOfCredential = Statement<
        CredentialKey,
        CredentialOwner
    >.Of("select user_id from account.credential where credential_id = @CredentialId");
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

/// <summary>An invitation as its link names it: its team and the SHA-256 of its token.</summary>
internal sealed record InvitationAt(Guid Team, byte[] TokenHash);

/// <summary>An invitation that can be accepted, with what its page shows.</summary>
internal sealed record AcceptableInvitation(Guid Id, string Email, string Role, string PersonName, string TeamName);

/// <summary>A registration ceremony to begin, bound to an invitation of the team.</summary>
internal sealed record NewRegistration(Guid Team, Guid Id, string State, Guid Invitation, DateTimeOffset ExpiresAt);

/// <summary>A ceremony, by its id.</summary>
internal sealed record CeremonyId(Guid Ceremony);

/// <summary>A registration ceremony as it was when it was used.</summary>
internal sealed record SpentRegistration(string State, Guid TeamId, Guid InvitationId);

/// <summary>An invitation of a team, by its id.</summary>
internal sealed record InvitationOf(Guid Team, Guid Invitation);

/// <summary>An invitation as it was before it was accepted.</summary>
internal sealed record ClosedInvitation(string Email, string Role, Guid PersonId);

/// <summary>An account to make.</summary>
internal sealed record NewAccount(Guid Id, string Email);

/// <summary>An account's first passkey.</summary>
internal sealed record FirstPasskey(
    Guid Id,
    Guid User,
    byte[] CredentialId,
    byte[] PublicKey,
    long SignCount,
    bool IsBackupEligible,
    string[]? Transports
);

/// <summary>A membership to make.</summary>
internal sealed record NewMembership(Guid Team, Guid Id, Guid Person, Guid User, string Role);

/// <summary>A security event of an account.</summary>
internal sealed record SecurityEvent(Guid Id, Guid User, string Detail);

/// <summary>An account, by its id.</summary>
internal sealed record AccountId(Guid Id);

/// <summary>A passkey, by its id.</summary>
internal sealed record CredentialKey(byte[] CredentialId);

/// <summary>The account a passkey is of.</summary>
internal sealed record CredentialOwner(Guid UserId);
