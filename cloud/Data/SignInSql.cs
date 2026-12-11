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

    // --- Signing in (#434 B2) ---------------------------------------------------------------------

    /// <summary>An assertion ceremony, holding the passkey library's state: it names no account, no team, no invitation.</summary>
    internal static readonly Statement<NewAssertion, None> BeginAssertion = Statement<NewAssertion, None>.Of(
        """
        insert into account.webauthn_ceremony (id, kind, state, expires_at)
        values (@Id, 'authentication', @State, @ExpiresAt)
        """
    );

    /// <summary>
    /// An assertion ceremony, used: the one update that finds it unused and unexpired, so that of
    /// two answers one has it. It answers the library's state.
    /// </summary>
    internal static readonly Statement<CeremonyId, SpentAssertion> SpendAssertion = Statement<CeremonyId, SpentAssertion>.Of(
        """
        update account.webauthn_ceremony set used_at = now()
        where id = @Ceremony and kind = 'authentication' and invitation_id is null
            and used_at is null and expires_at > now()
        returning state
        """
    );

    /// <summary>
    /// A passkey's counter and last use, written after an assertion: the one update that finds the
    /// account's passkey with a counter the new one rises above, or both at zero (an authenticator
    /// that keeps no counter). It answers the passkey's row.
    /// </summary>
    internal static readonly Statement<PasskeyUse, PasskeyRow> MovePasskeyCount = Statement<PasskeyUse, PasskeyRow>.Of(
        """
        update account.credential set sign_count = @SignCount, last_used_at = now()
        where user_id = @User and credential_id = @CredentialId
            and (sign_count < @SignCount or (sign_count = 0 and @SignCount = 0))
        returning id
        """
    );

    /// <summary>The account's security event for a passkey used on the sign-in host.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordPasskeyUse = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'passkey used', @Detail)"
    );

    /// <summary>A pass of the sign-in host's (#434 B2): for an account, and for a team if it names one.</summary>
    internal static readonly Statement<NewPass, None> MakePass = Statement<NewPass, None>.Of(
        """
        insert into account.page_pass (id, user_id, team_id, pass_hash, expires_at)
        values (@Id, @User, @Team, @PassHash, @ExpiresAt)
        """
    );

    /// <summary>A pass by its hash, whatever it is: the caller says why one is not the pass it needs.</summary>
    internal static readonly Statement<PassAt, PassRow> PassOf = Statement<PassAt, PassRow>.Of(
        "select user_id, team_id, expires_at > now() as is_open, expires_at from account.page_pass where pass_hash = @PassHash"
    );

    /// <summary>
    /// Whether the account has a live membership of the team: not ended, its person not removed,
    /// the team active.
    /// </summary>
    internal static readonly Statement<MemberAt, Taken> LiveMembership = Statement<MemberAt, Taken>.Of(
        """
        select exists (
            select from team.membership m
            join team.person p on p.team_id = @team and p.id = m.person_id and p.removed_at is null
            join operator.team o on o.id = @team and o.status = 'active'
            where m.team_id = @team and m.user_id = @User and (m.ends_at is null or m.ends_at > now())
        ) as is_taken
        """
    );

    /// <summary>The one-time code of a redirect to the web app, with the PKCE challenge it is redeemed against.</summary>
    internal static readonly Statement<NewCode, None> MakeCode = Statement<NewCode, None>.Of(
        """
        insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at)
        values (@Id, @User, @Team, 'web', @CodeHash, @Challenge, @ExpiresAt)
        """
    );

    /// <summary>
    /// The web app's code, used: the one update that finds it unused and unexpired, before the
    /// verifier is compared. It answers the account, the team and the challenge.
    /// </summary>
    internal static readonly Statement<CodeAt, SpentCode> SpendCode = Statement<CodeAt, SpentCode>.Of(
        """
        update account.auth_code set used_at = now()
        where code_hash = @CodeHash and client = 'web' and used_at is null and expires_at > now()
        returning user_id, team_id, pkce_challenge
        """
    );

    /// <summary>A sign-in of an account to a team in a browser, found by its token's hash.</summary>
    internal static readonly Statement<NewSignIn, None> MakeSignIn = Statement<NewSignIn, None>.Of(
        """
        insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
        values (@Id, @User, @Team, 'browser', @CredentialHash, @ExpiresAt)
        """
    );

    /// <summary>A sign-in's last use, in its row of its own: now, when it is made.</summary>
    internal static readonly Statement<SignInId, None> MakeSignInUse = Statement<SignInId, None>.Of(
        "insert into account.sign_in_use (sign_in_id, last_seen_at) values (@SignIn, now())"
    );

    /// <summary>The account's security event for a sign-in made.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordSignIn = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'signed in', @Detail)"
    );

    /// <summary>
    /// A sign-in ended, by its token's hash: the one update that finds it not already ended. It
    /// answers the sign-in and its account.
    /// </summary>
    internal static readonly Statement<TokenAt, EndedSignIn> EndSignIn = Statement<TokenAt, EndedSignIn>.Of(
        """
        update account.sign_in set revoked_at = now()
        where credential_hash = @CredentialHash and revoked_at is null
        returning id, user_id, team_id
        """
    );

    /// <summary>The account's security event for a sign-in ended.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordSignOut = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'signed out', @Detail)"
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

    /// <summary>A passkey of an account, by the passkey's id: what an assertion is verified against.</summary>
    internal static readonly Statement<PasskeyKey, StoredPasskey> PasskeyOfAccount = Statement<PasskeyKey, StoredPasskey>.Of(
        """
        select public_key, sign_count, is_backup_eligible, created_at
        from account.credential where user_id = @Account and credential_id = @CredentialId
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

/// <summary>A passkey of an account, by the passkey's id.</summary>
internal sealed record PasskeyKey(Guid Account, byte[] CredentialId);

/// <summary>An assertion ceremony to begin.</summary>
internal sealed record NewAssertion(Guid Id, string State, DateTimeOffset ExpiresAt);

/// <summary>An assertion ceremony as it was when it was used.</summary>
internal sealed record SpentAssertion(string State);

/// <summary>A passkey's new counter, after an assertion by it.</summary>
internal sealed record PasskeyUse(Guid User, byte[] CredentialId, long SignCount);

/// <summary>A passkey's row.</summary>
internal sealed record PasskeyRow(Guid Id);

/// <summary>A pass to make: for the account, and for a team if one is named.</summary>
internal sealed record NewPass(Guid Id, Guid User, Guid? Team, byte[] PassHash, DateTime ExpiresAt);

/// <summary>A pass, by its hash.</summary>
internal sealed record PassAt(byte[] PassHash);

/// <summary>A pass as its row holds it, and whether it is unexpired now.</summary>
/// <param name="ExpiresAt">When it ends (UTC).</param>
internal sealed record PassRow(Guid UserId, Guid? TeamId, bool IsOpen, DateTime ExpiresAt);

/// <summary>An account in a team.</summary>
internal sealed record MemberAt(Guid Team, Guid User);

/// <summary>A code to make.</summary>
internal sealed record NewCode(Guid Id, Guid User, Guid Team, byte[] CodeHash, byte[] Challenge, DateTimeOffset ExpiresAt);

/// <summary>A code, by its hash.</summary>
internal sealed record CodeAt(byte[] CodeHash);

/// <summary>A code as it was when it was used.</summary>
internal sealed record SpentCode(Guid UserId, Guid TeamId, byte[] PkceChallenge);

/// <summary>A sign-in to make.</summary>
internal sealed record NewSignIn(Guid Id, Guid User, Guid Team, byte[] CredentialHash, DateTimeOffset ExpiresAt);

/// <summary>A sign-in, by its id.</summary>
internal sealed record SignInId(Guid SignIn);

/// <summary>A sign-in, by its token's hash.</summary>
internal sealed record TokenAt(byte[] CredentialHash);

/// <summary>A sign-in as it was when it was ended.</summary>
internal sealed record EndedSignIn(Guid Id, Guid UserId, Guid TeamId);
