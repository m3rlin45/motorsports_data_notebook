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
        $"""
        insert into team.audit_outbox (team_id, id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, '{Actor.OperatorKind}', @Action, @Target, @TargetKind, @Detail)
        """
    );

    // --- Enrolling by invitation (#434 B2, B7) ---------------------------------------------------

    /// <summary>
    /// The invitation a link names, if it can be accepted now, with what its page shows and the
    /// person it names: pending and unexpired, not revoked, with its address, naming a person the
    /// team has not removed (an invitation that names none is not accepted), of a team that is
    /// active. Whether an account has its address is asked apart (<see cref="AccountOfAddress"/>):
    /// it decides how the invitation is accepted, by a new account or by that account's passkey.
    /// Whether it makes a scoped member and whether it carries a guardian's consent come with it:
    /// the consent decides who under 16 may join by it (#433, ruling 95).
    /// </summary>
    internal static readonly Statement<InvitationAt, AcceptableInvitation> InvitationToAccept = Statement<
        InvitationAt,
        AcceptableInvitation
    >.Of(
        """
        select i.id, i.email, i.role, i.person_id, p.name as person_name, o.name as team_name,
            i.scoped, i.guardian_consent_at is not null as has_consent
        from team.invitation i
        join team.person p on p.team_id = @team and p.id = i.person_id and p.removed_at is null
        join operator.team o on o.id = @team and o.status = 'active'
        where i.team_id = @team and i.token_hash = @TokenHash and i.accepted_at is null and i.expires_at > now()
            and i.revoked_at is null and i.email is not null
        """
    );

    /// <summary>A registration ceremony bound to an invitation, holding the passkey library's state: a new account's passkey.</summary>
    internal static readonly Statement<NewInvitationCeremony, None> BeginRegistration = Statement<NewInvitationCeremony, None>.Of(
        $"""
        insert into account.webauthn_ceremony (id, kind, state, team_id, invitation_id, expires_at)
        values (@Id, '{RegistrationKind}', @State, @team, @Invitation, @ExpiresAt)
        """
    );

    /// <summary>
    /// An assertion ceremony bound to an invitation, holding the passkey library's state: the
    /// passkey of the account that has the invitation's address (#433, ruling 97). Its state names
    /// no account, as a sign-in's does; and a sign-in's finish never uses it
    /// (<see cref="SpendAssertion"/> takes only a ceremony bound to no invitation).
    /// </summary>
    internal static readonly Statement<NewInvitationCeremony, None> BeginInvitationSignIn = Statement<NewInvitationCeremony, None>.Of(
        $"""
        insert into account.webauthn_ceremony (id, kind, state, team_id, invitation_id, expires_at)
        values (@Id, '{InvitationSignInKind}', @State, @team, @Invitation, @ExpiresAt)
        """
    );

    /// <summary>
    /// A ceremony bound to an invitation, of either kind, used: the one update that finds it unused
    /// and unexpired, so that of two answers one has it. It answers its kind, the library's state
    /// and the invitation, which the caller then compares with the one the link names.
    /// </summary>
    internal static readonly Statement<CeremonyId, SpentInvitationCeremony> SpendInvitationCeremony = Statement<
        CeremonyId,
        SpentInvitationCeremony
    >.Of(
        $"""
        update account.webauthn_ceremony set used_at = now()
        where id = @Ceremony and kind in ('{RegistrationKind}', '{InvitationSignInKind}') and invitation_id is not null
            and used_at is null and expires_at > now()
        returning kind, state, team_id, invitation_id
        """
    );

    /// <summary>The kind of an invitation's ceremony that saves a new account's passkey.</summary>
    internal const string RegistrationKind = "registration";

    /// <summary>The kind of an invitation's ceremony answered by the passkey of the account that has its address.</summary>
    internal const string InvitationSignInKind = "invitation sign-in";

    /// <summary>
    /// The invitation accepted and its address cleared: the one update that finds it still
    /// pending, unexpired and not revoked, with its address and its person. It answers the address
    /// it held, the role, the person, whether it makes a scoped member, and the guardian's consent
    /// it carries with who confirmed it, its inviter (PostgreSQL 18's <c>old</c>: the row before
    /// the update).
    /// </summary>
    internal static readonly Statement<InvitationOf, ClosedInvitation> CloseInvitation = Statement<
        InvitationOf,
        ClosedInvitation
    >.Of(
        """
        update team.invitation set accepted_at = now(), email = null
        where team_id = @team and id = @Invitation and accepted_at is null and expires_at > now()
            and revoked_at is null and email is not null and person_id is not null
        returning old.email, role, person_id, scoped, guardian_consent_at, invited_by
        """
    );

    /// <summary>
    /// An account, its address verified by the invitation it was mailed (#434 B2), with the birth
    /// date and the country it declared (#434 B7; #433, ruling 94); no row where an account has the
    /// address already, made meanwhile by another invitation to it: the unique key
    /// decides, once that other's transaction has ended, and the caller refuses.
    /// </summary>
    internal static readonly Statement<NewAccount, AccountRow> MakeAccount = Statement<NewAccount, AccountRow>.Of(
        """
        insert into account.user_account (id, email, email_verified_at, birth_date, country)
        values (@Id, @Email, now(), @BirthDate, @Country)
        on conflict (email) do nothing returning id
        """
    );

    // --- Accepting an invitation with an account that exists (#434 slice 6; #433, ruling 97) ----

    /// <summary>Whether the account has the address: the invitation's, read once the account is held.</summary>
    internal static readonly Statement<AccountAddress, Taken> AccountHasAddress = Statement<AccountAddress, Taken>.Of(
        "select exists (select from account.user_account where id = @Id and email = @Email) as is_taken"
    );

    /// <summary>
    /// Whether the account was born on the day given or before (<see cref="Ages.BornBy"/>), by its
    /// stored birth date; false where it has none. The date stays in the database: the step learns
    /// a bool for each age it asks.
    /// </summary>
    internal static readonly Statement<AccountBornBy, Taken> AccountWasBornBy = Statement<AccountBornBy, Taken>.Of(
        "select exists (select from account.user_account where id = @Id and birth_date <= @BornBy) as is_taken"
    );

    /// <summary>
    /// Whether the team has a membership of the account or of the person, live or ended: either
    /// keeps an invitation from making one, as the table's keys would.
    /// </summary>
    internal static readonly Statement<Joining, Taken> MembershipOfAccountOrPerson = Statement<Joining, Taken>.Of(
        "select exists (select from team.membership where team_id = @team and (user_id = @User or person_id = @Person)) as is_taken"
    );

    /// <summary>The account's security event for a team it joined by an invitation.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordJoin = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'joined', @Detail)"
    );

    /// <summary>
    /// An account's only passkey, in the first of its ten places: its first, at enrolment, or the
    /// one a recovery saves once it has removed every other.
    /// </summary>
    internal static readonly Statement<FirstPasskey, None> AddFirstPasskey = Statement<FirstPasskey, None>.Of(
        """
        insert into account.credential (id, user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
        values (@Id, @User, 1, @CredentialId, @PublicKey, @SignCount, @IsBackupEligible, @Transports)
        """
    );

    /// <summary>
    /// A membership, with the role and the person its invitation names, scoped where it says so
    /// (#433, ruling 96), and with the guardian's consent it carries and who confirmed it (ruling
    /// 95); its audit row is the trigger's, naming the actor the transaction named.
    /// </summary>
    internal static readonly MembershipWrite<NewMembership> MakeMembership = new(
        Statement<NewMembership, None>.Of(
            """
            insert into team.membership (team_id, id, person_id, user_id, role, scoped, guardian_consent_at, guardian_consent_by)
            values (@team, @Id, @Person, @User, @Role, @Scoped, @GuardianConsentAt, @GuardianConsentBy)
            """
        )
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
        "select user_id, team_id, expires_at > now() as is_open, created_at, expires_at from account.page_pass where pass_hash = @PassHash"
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

    // --- An account's row, held (see SignInDatabase) ------------------------------------------

    /// <summary>
    /// An account's row, held against every other step of the account until the transaction ends:
    /// what a recovery takes before anything else, so that no step of signing in runs beside it.
    /// </summary>
    internal static readonly Statement<AccountId, AccountRow> HoldAccount = Statement<AccountId, AccountRow>.Of(
        "select id from account.user_account where id = @Id for no key update"
    );

    /// <summary>
    /// An account's row, held whole until the transaction ends: what a confirmation of a change of
    /// address takes before anything else, since it changes the address, which has a unique key.
    /// It keeps off every step of the account, and a row written that points at the account as
    /// well, from the start, so that the one lock is taken once and never raised.
    /// </summary>
    internal static readonly Statement<AccountId, AccountRow> HoldAccountWhole = Statement<AccountId, AccountRow>.Of(
        "select id from account.user_account where id = @Id for update"
    );

    /// <summary>
    /// An account's row, shared with the other steps of signing in and held against a recovery
    /// until the transaction ends: what a step that turns a pass or a code into the next thing
    /// takes before it reads the pass or the code again.
    /// </summary>
    internal static readonly Statement<AccountId, AccountRow> ShareAccount = Statement<AccountId, AccountRow>.Of(
        "select id from account.user_account where id = @Id for share"
    );

    /// <summary>The account a code is of, read without holding anything; no row when none has the hash.</summary>
    internal static readonly Statement<CodeAt, UserRow> AccountOfCode = Statement<CodeAt, UserRow>.Of(
        "select user_id from account.auth_code where code_hash = @CodeHash"
    );

    // --- Recovery by email (#434, "The email address, and recovery"; slice 5) ------------------

    /// <summary>
    /// The account an address names, if it may be recovered (its address verified), its row held
    /// until the transaction ends (<see cref="HoldAccount"/>), so that two asks for one account
    /// are counted one after the other.
    /// </summary>
    internal static readonly Statement<Address, AccountRow> RecoverableAccount = Statement<Address, AccountRow>.Of(
        "select id from account.user_account where email = @Email and email_verified_at is not null for no key update"
    );

    /// <summary>How many recoveries of the account were made after a time.</summary>
    internal static readonly Statement<RecoveriesOf, Counted> RecoveriesOfAccount = Statement<RecoveriesOf, Counted>.Of(
        "select count(*) as count from account.recovery where user_id = @User and created_at > @Since"
    );

    /// <summary>How many recoveries of every account were made from a time on.</summary>
    internal static readonly Statement<Since, Counted> Recoveries = Statement<Since, Counted>.Of(
        "select count(*) as count from account.recovery where created_at >= @From"
    );

    /// <summary>The account's recoveries neither used nor ended, ended: when a later one is made, and when one is used.</summary>
    internal static readonly Statement<AccountId, None> EndRecoveries = Statement<AccountId, None>.Of(
        "update account.recovery set ended_at = now() where user_id = @Id and used_at is null and ended_at is null"
    );

    /// <summary>A recovery of an account, whose link is mailed to the account's address.</summary>
    internal static readonly Statement<NewRecovery, None> MakeRecovery = Statement<NewRecovery, None>.Of(
        "insert into account.recovery (id, user_id, token_hash, expires_at) values (@Id, @User, @TokenHash, @ExpiresAt)"
    );

    /// <summary>
    /// The recovery a link names, if it can be used now (neither used nor ended, and unexpired),
    /// with its account and the account's address; read without holding anything.
    /// </summary>
    internal static readonly Statement<RecoveryAt, UsableRecovery> RecoveryToUse = Statement<RecoveryAt, UsableRecovery>.Of(
        """
        select r.id, r.user_id, u.email
        from account.recovery r
        join account.user_account u on u.id = r.user_id
        where r.token_hash = @TokenHash and r.used_at is null and r.ended_at is null and r.expires_at > now()
        """
    );

    /// <summary>A registration ceremony bound to a recovery, holding the passkey library's state.</summary>
    internal static readonly Statement<NewRecoveryCeremony, None> BeginRecovery = Statement<NewRecoveryCeremony, None>.Of(
        """
        insert into account.webauthn_ceremony (id, kind, state, recovery_id, expires_at)
        values (@Id, 'recovery', @State, @Recovery, @ExpiresAt)
        """
    );

    /// <summary>
    /// A ceremony bound to a recovery, used: the one update that finds it unused and unexpired, so
    /// that of two answers one has it. It answers the library's state and the recovery, which the
    /// caller then compares with the one the link names.
    /// </summary>
    internal static readonly Statement<CeremonyId, SpentRecoveryCeremony> SpendRecoveryCeremony = Statement<
        CeremonyId,
        SpentRecoveryCeremony
    >.Of(
        """
        update account.webauthn_ceremony set used_at = now()
        where id = @Ceremony and kind = 'recovery' and recovery_id is not null
            and used_at is null and expires_at > now()
        returning state, recovery_id
        """
    );

    /// <summary>
    /// A recovery, used: the one update that finds it of the account, neither used nor ended, and
    /// unexpired. It answers the recovery.
    /// </summary>
    internal static readonly Statement<RecoveryOf, RowId> UseRecovery = Statement<RecoveryOf, RowId>.Of(
        """
        update account.recovery set used_at = now()
        where id = @Id and user_id = @User and used_at is null and ended_at is null and expires_at > now()
        returning id
        """
    );

    /// <summary>Every passkey of the account, removed. It answers each.</summary>
    internal static readonly Statement<AccountId, RowId> RemovePasskeys = Statement<AccountId, RowId>.Of(
        "delete from account.credential where user_id = @Id returning id"
    );

    /// <summary>Every pass of the account, removed. It answers each.</summary>
    internal static readonly Statement<AccountId, RowId> RemovePasses = Statement<AccountId, RowId>.Of(
        "delete from account.page_pass where user_id = @Id returning id"
    );

    /// <summary>Every code of the account not yet redeemed, used. It answers each.</summary>
    internal static readonly Statement<AccountId, RowId> EndCodes = Statement<AccountId, RowId>.Of(
        "update account.auth_code set used_at = now() where user_id = @Id and used_at is null returning id"
    );

    /// <summary>Every sign-in of the account not already ended, ended. It answers each.</summary>
    internal static readonly Statement<AccountId, RowId> EndSignIns = Statement<AccountId, RowId>.Of(
        "update account.sign_in set revoked_at = now() where user_id = @Id and revoked_at is null returning id"
    );

    /// <summary>The account's security event for its recovery.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordRecovery = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'recovered', @Detail)"
    );

    /// <summary>
    /// A team's audit row for a member's account recovered, naming the member's membership, as
    /// the membership's own rows do; written for each team the account is a live member of, one
    /// team a statement. It says how and nothing more: what the recovery removed and ended is the
    /// account's, across its teams, and is in the account's own event.
    /// </summary>
    internal static readonly Statement<RecoveryAudit, None> AuditRecovery = Statement<RecoveryAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @User, '{Actor.UserKind}', 'account recovered', @Membership, 'membership', 'by email')
        """
    );

    // --- The account's page, and a change of its address (#434, slice 5) ------------------------

    /// <summary>The account's address.</summary>
    internal static readonly Statement<AccountId, AddressRow> AddressOfAccount = Statement<AccountId, AddressRow>.Of(
        "select email from account.user_account where id = @Id"
    );

    /// <summary>The account's latest security events, newest first, at most as many as asked for.</summary>
    internal static readonly Statement<EventsOf, EventRow> EventsOfAccount = Statement<EventsOf, EventRow>.Of(
        "select kind, at, detail from account.user_security_event where user_id = @User order by at desc, id desc limit @Most"
    );

    /// <summary>How many changes of address the account asked for after a time.</summary>
    internal static readonly Statement<AddressChangesOf, Counted> AddressChangesOfAccount = Statement<AddressChangesOf, Counted>.Of(
        "select count(*) as count from account.address_change where user_id = @User and created_at > @Since"
    );

    /// <summary>How many changes of address every account asked for from a time on.</summary>
    internal static readonly Statement<Since, Counted> AddressChanges = Statement<Since, Counted>.Of(
        "select count(*) as count from account.address_change where created_at >= @From"
    );

    /// <summary>
    /// The account's changes of address neither used nor ended, ended: when a later one is asked
    /// for, when one is made, and when the account is recovered.
    /// </summary>
    internal static readonly Statement<AccountId, None> EndAddressChanges = Statement<AccountId, None>.Of(
        "update account.address_change set ended_at = now() where user_id = @Id and used_at is null and ended_at is null"
    );

    /// <summary>A change of address asked for, whose link is mailed to the new address.</summary>
    internal static readonly Statement<NewAddressChange, None> MakeAddressChange = Statement<NewAddressChange, None>.Of(
        """
        insert into account.address_change (id, user_id, new_email, token_hash, expires_at)
        values (@Id, @User, @NewEmail, @TokenHash, @ExpiresAt)
        """
    );

    /// <summary>
    /// A change of address asked for an address that cannot be had: ended as it is made, with no
    /// address, and its link mailed to nobody. It counts as an ask, as one that can be had does.
    /// </summary>
    internal static readonly Statement<NewEndedAddressChange, None> MakeEndedAddressChange = Statement<NewEndedAddressChange, None>.Of(
        """
        insert into account.address_change (id, user_id, token_hash, expires_at, ended_at)
        values (@Id, @User, @TokenHash, @ExpiresAt, now())
        """
    );

    /// <summary>
    /// The change of address a link names, if it can be made now (neither used nor ended, and
    /// unexpired), with its account, the address asked for and when it was asked for; read
    /// without holding anything.
    /// </summary>
    internal static readonly Statement<AddressChangeAt, UsableAddressChange> AddressChangeToUse = Statement<
        AddressChangeAt,
        UsableAddressChange
    >.Of(
        """
        select id, user_id, new_email, created_at
        from account.address_change
        where token_hash = @TokenHash and used_at is null and ended_at is null and expires_at > now()
        """
    );

    /// <summary>The account's address, changed, and verified by the link that was mailed to it.</summary>
    internal static readonly Statement<NewAddress, None> ChangeAddress = Statement<NewAddress, None>.Of(
        "update account.user_account set email = @Email, email_verified_at = now() where id = @Id"
    );

    /// <summary>
    /// A change of address, used: the one update that finds it of the account, neither used nor
    /// ended, and unexpired. It answers the change.
    /// </summary>
    internal static readonly Statement<AddressChangeOf, RowId> UseAddressChange = Statement<AddressChangeOf, RowId>.Of(
        """
        update account.address_change set used_at = now()
        where id = @Id and user_id = @User and used_at is null and ended_at is null and expires_at > now()
        returning id
        """
    );

    /// <summary>One change of address, ended unused: one whose address another account took first.</summary>
    internal static readonly Statement<RowId, None> EndAddressChange = Statement<RowId, None>.Of(
        "update account.address_change set ended_at = now() where id = @Id and used_at is null and ended_at is null"
    );

    /// <summary>The account's security event for its address changed. It holds neither address.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordAddressChange = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'address changed', @Detail)"
    );

    /// <summary>
    /// A team's audit row for a member's account given another address (#433, ruling 100), naming
    /// the member's membership, as a recovery's row does, with the address it had and the address
    /// it has; written for each team the account is a live member of, one team a statement, beside
    /// the account's own event, which holds neither.
    /// </summary>
    internal static readonly Statement<AddressAudit, None> AuditAddressChange = Statement<AddressAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @User, '{Actor.UserKind}', 'address changed', @Membership, 'membership', @Detail)
        """
    );

    // --- The members page (#434 B4, B9; slice 6) -----------------------------------------------

    /// <summary>
    /// The account's live membership of the team (not ended, its person not removed, the team
    /// active), its role and whether it is scoped: who acts on the members page, read again in the step's own
    /// transaction, since a pass carries no role. Read without a lock.
    /// </summary>
    internal static readonly Statement<MemberAt, ActingMemberRow> ActingMember = Statement<MemberAt, ActingMemberRow>.Of(
        """
        select m.id, m.person_id, m.role, m.scoped
        from team.membership m
        join team.person p on p.team_id = @team and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = @team and o.status = 'active'
        where m.team_id = @team and m.user_id = @User and (m.ends_at is null or m.ends_at > now())
        """
    );

    /// <summary>
    /// The same, its membership's row shared until the transaction ends: the last lock a step of
    /// the members page takes (<see cref="SignInDatabase.HoldMembersStepAsync"/>), so that the
    /// role it acts by is the one it read.
    /// </summary>
    internal static readonly Statement<MemberAt, ActingMemberRow> HoldActingMember = Statement<MemberAt, ActingMemberRow>.Of(
        """
        select m.id, m.person_id, m.role, m.scoped
        from team.membership m
        join team.person p on p.team_id = @team and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = @team and o.status = 'active'
        where m.team_id = @team and m.user_id = @User and (m.ends_at is null or m.ends_at > now())
        for share of m
        """
    );

    /// <summary>
    /// The team's lock: its owner's membership, held (for no key update) until the transaction
    /// ends, which puts the members page's steps of one team in a line, and a hand-over's update of
    /// the role in that line too (the role's unique index is a partial one, which no key can use,
    /// so the update takes no stronger lock). A plain read of a membership (the guard's, a step of
    /// signing in) never waits on it, and neither does a row that points at it by a key. No row where the team has no owner, and
    /// none where the owner changed while it waited: the row it waited on is then no longer the
    /// owner's, and the new owner's was not the owner's when the statement began, so the caller
    /// asks once more.
    /// </summary>
    internal static readonly Statement<TeamAt, RowId> HoldTeam = Statement<TeamAt, RowId>.Of(
        "select id from team.membership where team_id = @team and role = 'owner' for no key update"
    );

    /// <summary>
    /// The team's live memberships (not ended, the person not removed), oldest first: the person's
    /// name, the role, whether it is scoped, the account's address (none where the account is
    /// gone), a support membership's reason, the end, the account's last activity in this team
    /// (the latest last use of its sign-ins to the team) and the account's last recovery. Nothing
    /// of the account's birth date or country, and nothing of a guardian's consent.
    /// </summary>
    internal static readonly Statement<TeamAt, MemberRow> MembersOfTeam = Statement<TeamAt, MemberRow>.Of(
        """
        select m.id, p.name, m.role, m.scoped, u.email, m.support_reason, m.ends_at,
            (
                select max(s_use.last_seen_at)
                from account.sign_in s
                join account.sign_in_use s_use on s_use.sign_in_id = s.id
                where s.team_id = @team and s.user_id = m.user_id
            ) as last_seen_at,
            (
                select max(e.at) from account.user_security_event e where e.user_id = m.user_id and e.kind = 'recovered'
            ) as recovered_at,
            m.by_operator,
            (
                select s.name from operator.support_person s
                where m.support_reason is not null and s.user_id = m.user_id
                order by s.added_at desc, s.id desc limit 1
            ) as support_name
        from team.membership m
        join team.person p on p.team_id = @team and p.id = m.person_id and p.removed_at is null
        left join account.user_account u on u.id = m.user_id
        where m.team_id = @team and (m.ends_at is null or m.ends_at > now())
        order by m.created_at, m.id
        """
    );

    /// <summary>
    /// The team's pending invitations (not accepted, not revoked, unexpired, still holding their
    /// address), oldest first: the address, the role, its two marks (scoped, a guardian's consent),
    /// the name of the person it names, who invited (the person's id, and their name: none where there is no such
    /// person), and when it expires.
    /// </summary>
    internal static readonly Statement<TeamAt, PendingInvitationRow> PendingInvitations = Statement<TeamAt, PendingInvitationRow>.Of(
        """
        select i.id, i.email, i.role, i.scoped, i.guardian_consent_at is not null as guardian_consent, p.name as person_name, i.invited_by, b.name as invited_by_name, i.expires_at
        from team.invitation i
        left join team.person p on p.team_id = @team and p.id = i.person_id
        left join team.person b on b.team_id = @team and b.id = i.invited_by
        where i.team_id = @team and i.accepted_at is null and i.revoked_at is null and i.expires_at > now()
            and i.email is not null
        order by i.created_at, i.id
        """
    );

    /// <summary>The same, of those one person of the team made: what an engineer is shown (#433, ruling 93).</summary>
    internal static readonly Statement<InvitationsBy, PendingInvitationRow> PendingInvitationsBy = Statement<
        InvitationsBy,
        PendingInvitationRow
    >.Of(
        """
        select i.id, i.email, i.role, i.scoped, i.guardian_consent_at is not null as guardian_consent, p.name as person_name, i.invited_by, b.name as invited_by_name, i.expires_at
        from team.invitation i
        left join team.person p on p.team_id = @team and p.id = i.person_id
        left join team.person b on b.team_id = @team and b.id = i.invited_by
        where i.team_id = @team and i.invited_by = @Person and i.accepted_at is null and i.revoked_at is null
            and i.expires_at > now() and i.email is not null
        order by i.created_at, i.id
        """
    );

    // --- Revoking an invitation (#434, slice 6) ---------------------------------------------------

    /// <summary>
    /// A pending invitation of the team (not accepted, not revoked, unexpired, still holding its
    /// address), by its id: its role and who invited, which decide whether the member who acts may
    /// revoke it (<see cref="SignInDatabase.MayRevoke"/>). Read without a lock, under the members
    /// step's: neither ever changes, and the update that revokes states again that it is pending.
    /// </summary>
    internal static readonly Statement<InvitationOf, InvitationToRevokeRow> InvitationToRevoke = Statement<
        InvitationOf,
        InvitationToRevokeRow
    >.Of(
        """
        select role, invited_by from team.invitation
        where team_id = @team and id = @Invitation and accepted_at is null and revoked_at is null
            and expires_at > now() and email is not null
        """
    );

    /// <summary>
    /// The invitation revoked: the one update that finds it still pending (as
    /// <see cref="InvitationToRevoke"/> states it) and not an owner's, so that of a revocation and
    /// an acceptance one has it (<see cref="CloseInvitation"/> states the same). It keeps the
    /// address: a revoked invitation that holds it is still counted against the address's day
    /// (0006). It answers the invitation's id.
    /// </summary>
    internal static readonly Statement<InvitationOf, RowId> RevokeInvitation = Statement<InvitationOf, RowId>.Of(
        """
        update team.invitation set revoked_at = now()
        where team_id = @team and id = @Invitation and role <> 'owner' and accepted_at is null and revoked_at is null
            and expires_at > now() and email is not null
        returning id
        """
    );

    /// <summary>
    /// The team's audit row for an invitation revoked, naming the member who revoked it by their
    /// person in the team and the invitation by its id; an invitation has no trigger, so the step
    /// writes it, in the transaction that revokes. Its detail is the invitation's role, and never
    /// its address.
    /// </summary>
    internal static readonly Statement<RevocationAudit, None> AuditRevocation = Statement<RevocationAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @Person, '{Actor.PersonKind}', 'invitation revoked', @Invitation, 'invitation', @Detail)
        """
    );

    // --- The team's audit log (#434 B9) ------------------------------------------------------------

    /// <summary>
    /// A page of the team's audit log, newest first, for the members page of an owner or an admin
    /// (built without a ruling: who may read it is the owner's to rule). The reader's role is
    /// checked here as well as by the step (<see cref="ActingMember"/>): an account that is no live
    /// owner or admin of the active team is answered no row. A page holds
    /// <see cref="SignInDatabase.AuditPageSize"/> entries and this asks for one more, which says
    /// that there are older ones; the page after it is asked for with the id of its last entry
    /// (<c>@Before</c>, null for the first). An entry's id is a version 7 UUID, so its order is the
    /// order the entries were written in, and the table's key reads them so. Who acted is named
    /// where they are a person of the team: by that person (<c>person</c>), or by the person of
    /// the account's membership (<c>user</c>), ended or not; the target, by the person of the
    /// membership or the invitation it names, where it still has one. Nothing else is looked up:
    /// the operator, the support reader and a database role are named by their kind alone, and the
    /// reader's login is never read.
    /// </summary>
    internal static readonly Statement<AuditPageAt, AuditEntryRow> AuditLog = Statement<AuditPageAt, AuditEntryRow>.Of(
        $"""
        select a.id, a.at, a.actor_kind,
            case
                when a.actor_kind = '{Actor.PersonKind}' then (
                    select p.name from team.person p where p.team_id = @team and p.id = a.actor_id
                )
                when a.actor_kind = '{Actor.UserKind}' then (
                    select p.name
                    from team.membership m
                    join team.person p on p.team_id = @team and p.id = m.person_id
                    where m.team_id = @team and m.user_id = a.actor_id
                )
            end as actor_name,
            a.action,
            case
                when a.target_kind = 'membership' then (
                    select p.name
                    from team.membership m
                    join team.person p on p.team_id = @team and p.id = m.person_id
                    where m.team_id = @team and m.id = a.target_id
                )
                when a.target_kind = 'invitation' then (
                    select p.name
                    from team.invitation i
                    join team.person p on p.team_id = @team and p.id = i.person_id
                    where i.team_id = @team and i.id = a.target_id
                )
            end as target_name,
            a.detail
        from team.audit_outbox a
        where a.team_id = @team
            and exists (
                select
                from team.membership r
                join team.person rp on rp.team_id = @team and rp.id = r.person_id and rp.removed_at is null
                join operator.team o on o.id = @team and o.status = 'active'
                where r.team_id = @team and r.user_id = @User and r.role in ('owner', 'admin')
                    and (r.ends_at is null or r.ends_at > now())
            )
            and (@Before is null or a.id < @Before)
        order by a.id desc
        limit 51
        """
    );

    /// <summary>
    /// The names of the team's people that a page of the audit log's details name by id
    /// (<see cref="AuditDetails"/>): a person by <c>team.person</c>, removed or not, and an account
    /// by the person of its membership of the team, ended or not. An id of no person or membership
    /// of the team is answered nothing, so it is never named by another team's. The reader's role is
    /// held here as in <see cref="AuditLog"/>: an account that is no live owner or admin of the
    /// active team is answered no row.
    /// </summary>
    internal static readonly Statement<AuditNamesAt, AuditNameRow> AuditNames = Statement<AuditNamesAt, AuditNameRow>.Of(
        $"""
        select p.id, '{AuditDetails.PersonId}' as kind, p.name
        from team.person p
        where p.team_id = @team and p.id = any(@Ids)
            and exists (
                select
                from team.membership r
                join team.person rp on rp.team_id = @team and rp.id = r.person_id and rp.removed_at is null
                join operator.team o on o.id = @team and o.status = 'active'
                where r.team_id = @team and r.user_id = @User and r.role in ('owner', 'admin')
                    and (r.ends_at is null or r.ends_at > now())
            )
        union all
        select m.user_id, '{AuditDetails.AccountId}', p.name
        from team.membership m
        join team.person p on p.team_id = @team and p.id = m.person_id
        where m.team_id = @team and m.user_id = any(@Ids)
            and exists (
                select
                from team.membership r
                join team.person rp on rp.team_id = @team and rp.id = r.person_id and rp.removed_at is null
                join operator.team o on o.id = @team and o.status = 'active'
                where r.team_id = @team and r.user_id = @User and r.role in ('owner', 'admin')
                    and (r.ends_at is null or r.ends_at > now())
            )
        order by 2, 1
        """
    );

    // --- Removing a member (#434 B4, B8; #443 K8; slice 6) -------------------------------------

    /// <summary>
    /// A membership of the team, by its id, whatever its state: its account, its person, its role,
    /// whether the operator opened it (a break-glass, which only the operator ends), and the team's
    /// name. Read once with no lock, to name the account a removal holds, and again
    /// under the step's locks (<see cref="SignInDatabase.HoldMembersStepAsync"/>).
    /// </summary>
    internal static readonly Statement<MembershipOf, TargetRow> TargetMembership = Statement<MembershipOf, TargetRow>.Of(
        """
        select m.user_id, m.person_id, m.role, m.by_operator, o.name as team_name
        from team.membership m
        join operator.team o on o.id = @team
        where m.team_id = @team and m.id = @Membership
        """
    );

    /// <summary>
    /// A membership removed (#434 B4; #433, ruling 91), as it was read under the step's locks: of
    /// that account, with that role, and never the owner's. The trigger writes its audit row,
    /// naming who acted; the caller checks that one row went.
    /// </summary>
    internal static readonly MembershipWrite<MembershipGone> RemoveMembership = new(
        Statement<MembershipGone, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and role = @Role and role <> 'owner'
            """
        )
    );

    /// <summary>Every pass of the account for the team, removed. It answers each.</summary>
    internal static readonly Statement<AccountInTeam, RowId> RemoveTeamPasses = Statement<AccountInTeam, RowId>.Of(
        "delete from account.page_pass where team_id = @team and user_id = @User returning id"
    );

    /// <summary>Every code of the account for the team not yet redeemed, used. It answers each.</summary>
    internal static readonly Statement<AccountInTeam, RowId> EndTeamCodes = Statement<AccountInTeam, RowId>.Of(
        "update account.auth_code set used_at = now() where team_id = @team and user_id = @User and used_at is null returning id"
    );

    /// <summary>
    /// Every sign-in of the account to the team not already ended, ended (#443 K8; the index on
    /// team and account was made for this). It answers each.
    /// </summary>
    internal static readonly Statement<AccountInTeam, RowId> EndTeamSignIns = Statement<AccountInTeam, RowId>.Of(
        "update account.sign_in set revoked_at = now() where team_id = @team and user_id = @User and revoked_at is null returning id"
    );

    /// <summary>
    /// Every pending invitation of the team (not accepted, not revoked, unexpired, still holding
    /// its address, and never an owner's, as <see cref="RevokeInvitation"/> says) to or by a member
    /// removed, revoked: each that names the person, and each to the account's address as it is
    /// now, whomever it names or if it names nobody, so that none brings the account straight back;
    /// and each the person made, whomever it is to (#433, ruling 104). The caller holds the
    /// account, so its address does not change meanwhile; where the account is gone it has no
    /// address, and the person alone decides. The address is read here and goes nowhere else. An
    /// invitation that matches more than once is one row, revoked and answered once. Its address
    /// stays on each invitation: a revoked invitation is still counted against its address's day.
    /// It answers each, with its role, for the team's audit row the caller writes for it
    /// (<see cref="AuditRevocation"/>).
    /// </summary>
    internal static readonly Statement<MemberInvitations, RevokedInvitation> RevokeInvitationsOfMember = Statement<MemberInvitations, RevokedInvitation>.Of(
        """
        update team.invitation set revoked_at = now()
        where team_id = @team
            and (
                person_id = @Person
                or invited_by = @Person
                or email = (select a.email from account.user_account a where a.id = @User)
            )
            and role <> 'owner' and accepted_at is null and revoked_at is null and expires_at > now() and email is not null
        returning id, role
        """
    );

    /// <summary>The account's security event for its membership of a team removed: the team, and not why.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordRemoval = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'removed from team', @Detail)"
    );

    // --- A member's role changed (#434 B4; #433, rulings 91, 103 and 104; slice 6) ------------------

    /// <summary>
    /// A live membership of the team by its id (not ended, its person not removed): its account,
    /// its person, its role, whether it is scoped, whether it is a support membership, and the
    /// team's name, which the member's account is told. Read without a lock to name the account a
    /// change of its role holds, and read again once the step's locks are taken, when it must still
    /// be that account's.
    /// </summary>
    internal static readonly Statement<MembershipOf, TargetMemberRow> MemberOfTeam = Statement<MembershipOf, TargetMemberRow>.Of(
        """
        select m.id, m.user_id, m.person_id, m.role, m.scoped, m.support_reason is not null as is_support, o.name as team_name
        from team.membership m
        join team.person p on p.team_id = @team and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = @team
        where m.team_id = @team and m.id = @Membership and (m.ends_at is null or m.ends_at > now())
        """
    );

    /// <summary>
    /// A member's role changed, by the owner or an admin of the team: never the owner's membership
    /// (a new owner comes by the hand-over alone) and never a support membership, nor to the role
    /// it has; an admin changes an engineer's, a driver's or a viewer's alone (#433, ruling 91).
    /// Every rule the step holds is stated again here, so that the row it changes is the one it
    /// read: one row, or none. A member made an admin is no longer scoped (#433, ruling 103): an
    /// admin sees all of the team's data; any other change leaves the mark as it is. The trigger
    /// writes the audit row, naming who acts.
    /// </summary>
    internal static readonly MembershipWrite<RoleChange> ChangeRole = new(
        Statement<RoleChange, None>.Of(
            """
            update team.membership set role = @Role, scoped = case when @Role = 'admin' then false else scoped end
            where team_id = @team and id = @Id and user_id = @User
                and support_reason is null and (ends_at is null or ends_at > now())
                and role <> 'owner' and role <> @Role and @Role in ('admin', 'engineer', 'driver', 'viewer')
                and (@ActorRole = 'owner' or (@ActorRole = 'admin' and role in ('engineer', 'driver', 'viewer')))
            """
        )
    );

    /// <summary>
    /// Every pending invitation of the team (not accepted, not revoked, unexpired, still holding
    /// its address) that the person made for a role not among those kept, revoked (#433, ruling
    /// 104): a member whose role is lowered keeps only those their new role could have made
    /// (<see cref="SignInDatabase.RolesInvitedBy"/>); an account deleted keeps none, in each of its
    /// teams (<see cref="SignInDatabase.DeleteAccountAsync"/>). Never an owner's, which names
    /// nobody who invited anyway. Its address stays on each, as every revocation keeps it. It
    /// answers each, with its role, for the team's audit row the caller writes for it
    /// (<see cref="AuditRevocation"/>).
    /// </summary>
    internal static readonly Statement<InvitationsMadeBy, RevokedInvitation> RevokeInvitationsMadeBy = Statement<
        InvitationsMadeBy,
        RevokedInvitation
    >.Of(
        """
        update team.invitation set revoked_at = now()
        where team_id = @team and invited_by = @Person and role <> 'owner' and not (role = any(@Kept))
            and accepted_at is null and revoked_at is null and expires_at > now() and email is not null
        returning id, role
        """
    );

    /// <summary>The account's security event for its role in a team changed. It names the team, by its name, and the roles, and nobody who acted.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordRoleChange = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'role changed', @Detail)"
    );

    // --- Inviting a member by mail (#434 B1, B4, B9; #433, rulings 93, 98, 101, 102; slice 6) ---

    /// <summary>
    /// How many invitations the team made from a time on, whatever came of each since (accepted,
    /// revoked or expired): the team's day of invitations (#433, ruling 98).
    /// </summary>
    internal static readonly Statement<TeamSince, Counted> InvitationsOfTeam = Statement<TeamSince, Counted>.Of(
        "select count(*) as count from team.invitation where team_id = @team and created_at >= @From"
    );

    /// <summary>
    /// The team's pending invitations to an address (not accepted, not revoked, unexpired), with
    /// their roles, who made them and the person each names: what a new invitation to the address
    /// replaces, where the member who invites may revoke each (<see cref="SignInDatabase.MayRevoke"/>).
    /// </summary>
    internal static readonly Statement<AddressInTeam, PendingToAddressRow> PendingInvitationsToAddress = Statement<
        AddressInTeam,
        PendingToAddressRow
    >.Of(
        """
        select id, role, invited_by, person_id from team.invitation
        where team_id = @team and email = @Email and accepted_at is null and revoked_at is null and expires_at > now()
        order by id
        """
    );

    /// <summary>
    /// Whether the account that has the address has a membership of the team, live or not: such an
    /// address is not invited (an ended membership's row would refuse the acceptance's, by the key
    /// on a team and an account, until it is swept).
    /// </summary>
    internal static readonly Statement<AddressInTeam, Taken> MembershipOfAddress = Statement<AddressInTeam, Taken>.Of(
        """
        select exists (
            select from team.membership m
            join account.user_account u on u.id = m.user_id
            where m.team_id = @team and u.email = @Email
        ) as is_taken
        """
    );

    /// <summary>
    /// A person of the team who may be invited, by id, with their name: not removed, not a support
    /// person's (#434 B9: that name is support's alone), with no membership (an ended one's row
    /// would refuse the acceptance's, by the key on a team and a person) and no pending invitation
    /// that names them.
    /// </summary>
    internal static readonly Statement<PersonOf, PersonNameRow> InvitablePerson = Statement<PersonOf, PersonNameRow>.Of(
        """
        select p.name from team.person p
        where p.team_id = @team and p.id = @Person and p.removed_at is null and p.support_person_id is null
            and not exists (select from team.membership m where m.team_id = @team and m.person_id = p.id)
            and not exists (
                select from team.invitation i
                where i.team_id = @team and i.person_id = p.id and i.accepted_at is null and i.revoked_at is null
                    and i.expires_at > now()
            )
        """
    );

    /// <summary>
    /// The team's people who may be invited (<see cref="InvitablePerson"/>), by name: what the
    /// members page offers its owner and admins to invite again.
    /// </summary>
    internal static readonly Statement<TeamAt, InvitablePersonRow> InvitablePeople = Statement<TeamAt, InvitablePersonRow>.Of(
        """
        select p.id, p.name from team.person p
        where p.team_id = @team and p.removed_at is null and p.support_person_id is null
            and not exists (select from team.membership m where m.team_id = @team and m.person_id = p.id)
            and not exists (
                select from team.invitation i
                where i.team_id = @team and i.person_id = p.id and i.accepted_at is null and i.revoked_at is null
                    and i.expires_at > now()
            )
        order by p.name, p.id
        """
    );

    /// <summary>
    /// A member's invitation, naming the person and the member who invited (their person, read
    /// under the step's locks and never from a request), of any role but the owner's, which the
    /// statement does not write: a new owner comes by the hand-over alone. Scoped or not (never an
    /// admin: 0007), and a guardian's consent confirmed now where the inviter says so; who
    /// confirmed it is who invited, carried to the membership at acceptance.
    /// </summary>
    internal static readonly Statement<MemberInvitation, None> InviteMember = Statement<MemberInvitation, None>.Of(
        """
        insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at, scoped, guardian_consent_at)
        select @team, @Id, @Email, @Role, @Person, @InvitedBy, @TokenHash, @ExpiresAt, @Scoped, case when @GuardianConsent then now() end
        where @Role <> 'owner'
        """
    );

    /// <summary>
    /// The team's audit row for an invitation made, naming the member who made it by their person
    /// in the team and the invitation by its id; an invitation has no trigger, so the step writes
    /// it, in the transaction that makes it. Its detail is the role and the person it names, and
    /// whether it is scoped or carries a guardian's consent, and never its address.
    /// </summary>
    internal static readonly Statement<InvitationAudit, None> AuditInvitation = Statement<InvitationAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @Person, '{Actor.PersonKind}', 'invitation made', @Invitation, 'invitation', @Detail)
        """
    );

    /// <summary>The team's name and a person's of the team: what a member's invitation is mailed with.</summary>
    internal static readonly Statement<PersonOf, NamesRow> NamesOf = Statement<PersonOf, NamesRow>.Of(
        """
        select o.name as team_name, p.name as person_name
        from team.person p
        join operator.team o on o.id = @team
        where p.team_id = @team and p.id = @Person
        """
    );

    // --- Deleting an account (#434 B8; #443 K8; slice 6) ------------------------------------------

    /// <summary>
    /// Whether a pass was made by its passkey within the last two minutes
    /// (<see cref="PassTimes.FreshFor"/>), by the database's clock, an account's pass or a team's
    /// alike: every pass lasts five minutes from its passkey (<see cref="PassTimes.Lifetime"/>), and
    /// a team's pass ends when its account's does, so a pass with more than three minutes left was
    /// made by a passkey used within two (<see cref="PassFreshness.Of"/> gives the three minutes).
    /// A team's pass is made when the team is picked, so its own time of making says nothing of the
    /// passkey. A step that cannot be undone takes the passkey again, never a pass a sitting has
    /// held for its five minutes.
    /// </summary>
    internal static readonly Statement<PassFreshness, Taken> PassIsFresh = Statement<PassFreshness, Taken>.Of(
        "select exists (select from account.page_pass where pass_hash = @PassHash and expires_at - now() > @LeftSeconds * interval '1 second') as is_taken"
    );

    /// <summary>
    /// The last uses of an account's sign-ins deleted, which have no key to the sign-in and so do
    /// not go by its cascade: what is the account's goes with it (#434 B8). The caller holds the
    /// account and deletes it next, its sign-ins with it.
    /// </summary>
    internal static readonly Statement<AccountId, None> DeleteSignInUsesOfAccount = Statement<AccountId, None>.Of(
        "delete from account.sign_in_use where sign_in_id in (select id from account.sign_in where user_id = @Id)"
    );

    /// <summary>
    /// An account's passkeys, held for update, in the order of their ids: what a deletion of the
    /// account takes after the account's row and before it deletes the row. A sign-in moves its
    /// passkey's counter first and then writes its pass, which shares the account's key; so the
    /// deletion holds the account against its other steps (<see cref="HoldAccount"/>, which that
    /// share passes) and waits here for a sign-in under way to end, rather than take the account
    /// whole first and wait on the passkey while the sign-in waits on the account.
    /// </summary>
    internal static readonly Statement<AccountId, RowId> HoldPasskeysOfAccount = Statement<AccountId, RowId>.Of(
        "select id from account.credential where user_id = @Id order by id for update"
    );

    /// <summary>
    /// The team's audit row for an invitation revoked by an account's own act, its deletion: the
    /// actor is the account (<see cref="Actor.UserKind"/>), as the membership's row the trigger
    /// writes in the same transaction names it. Its detail is the invitation's role, and never its
    /// address.
    /// </summary>
    internal static readonly Statement<AccountRevocationAudit, None> AuditRevocationByAccount = Statement<AccountRevocationAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @User, '{Actor.UserKind}', 'invitation revoked', @Invitation, 'invitation', @Detail)
        """
    );

    /// <summary>
    /// The account deleted, and with it, by their keys' cascade, its passkeys, sign-ins, passes,
    /// codes, events, recoveries and changes of address (0001, 0003 to 0005). The caller holds the
    /// account and has removed its memberships; it checks that one row went.
    /// </summary>
    internal static readonly Statement<AccountId, None> DeleteAccount = Statement<AccountId, None>.Of(
        "delete from account.user_account where id = @Id"
    );

    // --- Several passkeys for one account (#434 B2) ----------------------------------------------

    /// <summary>
    /// The kind of a ceremony that adds a passkey to an account that has one: bound to that account
    /// (its <c>user_id</c>, 0009), and used by <see cref="SpendNewPasskeyCeremony"/> alone. Every
    /// other step's use of a ceremony asks for its own kind or binding, and so finds none of these.
    /// </summary>
    internal const string NewPasskeyKind = "new passkey";

    /// <summary>
    /// An account's passkeys, as its page lists them, in the order of their places: the id, the
    /// name its user gave it (none where none was given), when it was saved and when it was last
    /// used. Never the credential's id or its key.
    /// </summary>
    internal static readonly Statement<AccountId, PasskeyListed> PasskeysOfAccount = Statement<AccountId, PasskeyListed>.Of(
        "select id, label, created_at, last_used_at from account.credential where user_id = @Id order by place"
    );

    /// <summary>
    /// An account's passkeys as the passkey library reads them to make a new one's options: each
    /// is named there, by its credential's id, as one the browser must not make again on an
    /// authenticator that holds it. Its transports, a hint the browser does without, are not read.
    /// </summary>
    internal static readonly Statement<AccountId, KeptPasskey> CredentialsOfAccount = Statement<AccountId, KeptPasskey>.Of(
        """
        select credential_id, public_key, sign_count, is_backup_eligible, created_at
        from account.credential where user_id = @Id order by place
        """
    );

    /// <summary>How many passkeys an account has: what is held to the ten places before a ceremony to add one begins, and again as it is finished.</summary>
    internal static readonly Statement<AccountId, Counted> PasskeysCount = Statement<AccountId, Counted>.Of(
        "select count(*) as count from account.credential where user_id = @Id"
    );

    /// <summary>A registration ceremony bound to an account that has a passkey, holding the passkey library's state: a passkey to add to it.</summary>
    internal static readonly Statement<NewPasskeyCeremony, None> BeginNewPasskey = Statement<NewPasskeyCeremony, None>.Of(
        $"""
        insert into account.webauthn_ceremony (id, kind, state, user_id, expires_at)
        values (@Id, '{NewPasskeyKind}', @State, @User, @ExpiresAt)
        """
    );

    /// <summary>
    /// A ceremony to add a passkey, used: the one update that finds it of that kind, bound to the
    /// pass's account, unused and unexpired, so that of two answers one has it. Another kind's
    /// ceremony, or another account's, is not found and is left as it was.
    /// </summary>
    internal static readonly Statement<CeremonyOf, SpentAssertion> SpendNewPasskeyCeremony = Statement<CeremonyOf, SpentAssertion>.Of(
        $"""
        update account.webauthn_ceremony set used_at = now()
        where id = @Ceremony and kind = '{NewPasskeyKind}' and user_id = @User
            and used_at is null and expires_at > now()
        returning state
        """
    );

    /// <summary>
    /// A passkey added to an account, with the name its user gave it, in the lowest of the ten
    /// places that is free; no row where none is. The caller holds the account, so that two adds
    /// do not find the same place; the place's key on the account holds the ten all the same. No
    /// row either where the credential's id is saved already, by any account: the passkey library
    /// refuses one saved before it looks, so this is one another step saved since or is saving;
    /// the insert waits for that step, and adds nothing where it saved the id.
    /// </summary>
    internal static readonly Statement<NewPasskey, PlaceRow> AddPasskey = Statement<NewPasskey, PlaceRow>.Of(
        """
        insert into account.credential (id, user_id, place, label, credential_id, public_key, sign_count, is_backup_eligible, transports)
        select @Id, @User, min(free.place), @Label, @CredentialId, @PublicKey, @SignCount, @IsBackupEligible, @Transports
        from (values (1), (2), (3), (4), (5), (6), (7), (8), (9), (10)) as free (place)
        where not exists (select from account.credential c where c.user_id = @User and c.place = free.place)
        having min(free.place) is not null
        on conflict (credential_id) do nothing
        returning place
        """
    );

    /// <summary>A passkey of the account given another name: one row, or none where the account has no such passkey.</summary>
    internal static readonly Statement<PasskeyName, RowId> RenamePasskey = Statement<PasskeyName, RowId>.Of(
        "update account.credential set label = @Label where id = @Passkey and user_id = @User returning id"
    );

    /// <summary>
    /// A passkey of the account removed: one row, or none where the account has no such passkey.
    /// The caller holds the account and its passkeys, and has counted them: never the last.
    /// </summary>
    internal static readonly Statement<PasskeyOf, RowId> RemovePasskey = Statement<PasskeyOf, RowId>.Of(
        "delete from account.credential where id = @Passkey and user_id = @User returning id"
    );

    /// <summary>The account's security event for a passkey added: its id, never its name or its credential's id.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordPasskeyAdded = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'passkey added', @Detail)"
    );

    /// <summary>The account's security event for a passkey removed: its id and what was ended with it, never its name or its credential's id.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordPasskeyRemoved = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'passkey removed', @Detail)"
    );

    // --- Handing the team over (#434 B4; #433, rulings 92 and 94; slice 6) ------------------------

    /// <summary>
    /// The owner's membership made an admin's, as a hand-over makes it (#433, ruling 92): of that
    /// account, and the owner's when it is changed, one row or none. The trigger writes the audit
    /// row, naming who acts.
    /// </summary>
    internal static readonly MembershipWrite<OwnerChange> DemoteOwner = new(
        Statement<OwnerChange, None>.Of(
            """
            update team.membership set role = 'admin'
            where team_id = @team and id = @Id and user_id = @User and role = 'owner'
            """
        )
    );

    /// <summary>
    /// A member made the team's owner, after the owner's membership was made an admin's in the same
    /// transaction (<see cref="DemoteOwner"/>): of that account, live, its person not removed, no
    /// support membership, not the owner's already, and the account 18 by its stored birth date
    /// (#433, ruling 94; <see cref="AccountWasBornBy"/>), one row or none (a support membership always
    /// has an end, so the end's clause keeps it out as well). An owner is never scoped and
    /// carries no guardian's consent (0006), so both are cleared in the same update. The trigger
    /// writes the audit row, naming who acts.
    /// </summary>
    internal static readonly MembershipWrite<HeirOfAge> PromoteToOwner = new(
        Statement<HeirOfAge, None>.Of(
            """
            update team.membership m
            set role = 'owner', scoped = false, guardian_consent_at = null, guardian_consent_by = null
            where m.team_id = @team and m.id = @Id and m.user_id = @User
                and m.role <> 'owner' and m.support_reason is null and m.ends_at is null
                and exists (select from team.person p where p.team_id = @team and p.id = m.person_id and p.removed_at is null)
                and exists (
                    select from account.user_account a
                    where a.id = @User and a.birth_date <= @BornBy
                )
            """
        )
    );

    /// <summary>The security event of each account of a hand-over: the team, by its name, and the account's roles before and after; nobody who acted.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordHandOver = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'team handed over', @Detail)"
    );

    // --- Support let in by a team, and the support list (#434 B9) ------------------------------

    /// <summary>
    /// The support list as a team's owner or admin is shown it on the members page: every person on
    /// it now whose account still exists, by name. It is the operator's list, the same for every
    /// team, and names no account's address.
    /// </summary>
    internal static readonly Statement<None, SupportPersonRow> SupportPeople = Statement<None, SupportPersonRow>.Of(
        """
        select s.id, s.name from operator.support_person s
        join account.user_account u on u.id = s.user_id
        where s.removed_at is null
        order by s.name, s.id
        """
    );

    /// <summary>
    /// A person on the support list now, by id, read with no lock: the account a grant holds first.
    /// The grant reads it again, shared, once the account is held (<see cref="HoldSupportPerson"/>).
    /// </summary>
    internal static readonly Statement<SupportPersonId, SupportPersonOfRow> SupportPerson = Statement<SupportPersonId, SupportPersonOfRow>.Of(
        "select user_id, name from operator.support_person where id = @Id and removed_at is null"
    );

    /// <summary>
    /// The same person, still on the list and still of that account, shared until the transaction
    /// ends: a removal from the list, which takes the row for update, waits for the grant, or the
    /// grant for it, and then finds the row gone from the list.
    /// </summary>
    internal static readonly Statement<SupportPersonOf, SupportPersonOfRow> HoldSupportPerson = Statement<SupportPersonOf, SupportPersonOfRow>.Of(
        "select user_id, name from operator.support_person where id = @Id and user_id = @User and removed_at is null for share"
    );

    /// <summary>
    /// The account's membership of the team, live or ended, held for update: whether it is a
    /// support membership that has ended, which a grant replaces.
    /// </summary>
    internal static readonly Statement<MemberAt, AccountMembershipRow> MembershipOfAccountInTeam = Statement<MemberAt, AccountMembershipRow>.Of(
        """
        select m.id, m.support_reason is not null and m.ends_at <= now() as is_ended_support
        from team.membership m
        where m.team_id = @team and m.user_id = @User
        for update
        """
    );

    /// <summary>
    /// The team's person of a support person, not removed: the one a grant made, found by the list's
    /// id it keeps (0008). The grant reads it under the team's lock, which every grant takes, once
    /// the account's ended membership is gone, so a team has one such person at a time. Never one
    /// that an invitation names, of any state, or that a membership names: the web server writes
    /// the column, and could set it on a person invited or a member's; the grant makes another.
    /// </summary>
    internal static readonly Statement<SupportPersonAt, TeamPersonRow> SupportTeamPerson = Statement<SupportPersonAt, TeamPersonRow>.Of(
        """
        select p.id from team.person p
        where p.team_id = @team and p.support_person_id = @SupportPerson and p.removed_at is null
            and not exists (select from team.invitation i where i.team_id = @team and i.person_id = p.id)
            and not exists (select from team.membership m where m.team_id = @team and m.person_id = p.id)
        order by p.id
        limit 1
        """
    );

    /// <summary>The team's person of a support person, named from the list, keeping the list's id.</summary>
    internal static readonly Statement<NewSupportTeamPerson, None> MakeSupportTeamPerson = Statement<NewSupportTeamPerson, None>.Of(
        "insert into team.person (team_id, id, name, support_person_id) values (@team, @Id, @Name, @SupportPerson)"
    );

    /// <summary>
    /// A support membership that has ended, removed so that a new grant can take its keys: of that
    /// account, and ended. The trigger writes its audit row, naming who acts.
    /// </summary>
    internal static readonly MembershipWrite<MembershipGoneOf> DeleteEndedSupportMembership = new(
        Statement<MembershipGoneOf, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and support_reason is not null and ends_at <= now()
            """
        )
    );

    /// <summary>
    /// Support let in by the team: a viewer, never scoped, with the reason, ending the hours given
    /// after the transaction's start, by the database's own arithmetic, which the table's check holds
    /// to 72 hours at most. The sum is taken in UTC, where every function it calls is immutable
    /// (a timestamptz plus an interval is only stable, as it reads the session's time zone). The trigger writes its audit row, naming who acts, with the reason and
    /// the end.
    /// </summary>
    internal static readonly MembershipWrite<NewSupportMembership> InsertSupportMembership = new(
        Statement<NewSupportMembership, None>.Of(
            """
            insert into team.membership (team_id, id, person_id, user_id, role, scoped, support_reason, ends_at)
            values (@team, @Id, @Person, @User, 'viewer', false, @Reason, (now() at time zone 'UTC' + make_interval(hours => @Hours)) at time zone 'UTC')
            """
        )
    );

    /// <summary>When a membership of the team ends; no row where it has gone, null where it does not end.</summary>
    internal static readonly Statement<MembershipOf, EndsRow> MembershipEnds = Statement<MembershipOf, EndsRow>.Of(
        "select ends_at from team.membership where team_id = @team and id = @Membership"
    );

    /// <summary>The support account's security event for a grant: the team, by its name, and the end; nobody who acted.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordSupportGranted = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'let in as support', @Detail)"
    );

    /// <summary>Whether the account is on the support list now.</summary>
    internal static readonly Statement<AccountId, Taken> OnSupportList = Statement<AccountId, Taken>.Of(
        "select exists (select from operator.support_person where user_id = @Id and removed_at is null) as is_taken"
    );

    /// <summary>An account put on the support list, with the name teams are shown.</summary>
    internal static readonly Statement<NewSupportPerson, None> AddSupportPerson = Statement<NewSupportPerson, None>.Of(
        "insert into operator.support_person (id, user_id, name) values (@Id, @User, @Name)"
    );

    /// <summary>
    /// A person on the support list, by id, held for update until the transaction ends: what a
    /// removal from the list takes once the account is held, before any team.
    /// </summary>
    internal static readonly Statement<SupportPersonId, SupportPersonOfRow> HoldSupportPersonWhole = Statement<SupportPersonId, SupportPersonOfRow>.Of(
        "select user_id, name from operator.support_person where id = @Id and removed_at is null for update"
    );

    /// <summary>A person taken off the support list; the row stays.</summary>
    internal static readonly Statement<SupportPersonId, None> RemoveSupportPerson = Statement<SupportPersonId, None>.Of(
        "update operator.support_person set removed_at = now() where id = @Id and removed_at is null"
    );

    /// <summary>The whole support list, those removed included, oldest first: what the command lists, with no address.</summary>
    internal static readonly Statement<None, SupportListRow> SupportList = Statement<None, SupportListRow>.Of(
        """
        select s.id, s.name, s.added_at, s.removed_at, exists (select from account.user_account u where u.id = s.user_id) as has_account
        from operator.support_person s
        order by s.added_at, s.id
        """
    );

    /// <summary>
    /// A support membership of the account in the team, removed, live or ended, as a removal from
    /// the list removes each. The trigger writes its audit row, naming the operator.
    /// </summary>
    internal static readonly MembershipWrite<MembershipGoneOf> EndSupportMembership = new(
        Statement<MembershipGoneOf, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and support_reason is not null
            """
        )
    );

    /// <summary>The account's security event for its support memberships ended by a removal from the list: the teams, by their names.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordSupportEnded = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'support ended', @Detail)"
    );

    // --- The break-glass (#434 B9; #433, rulings 72 and 110) --------------------------------------

    /// <summary>
    /// The team in the registry, by its id: its name and status. A break-glass is opened on an
    /// active team only; a suspended or deleted one is for a later piece.
    /// </summary>
    internal static readonly Statement<TeamAt, RegisteredTeamRow> TeamInRegistry = Statement<TeamAt, RegisteredTeamRow>.Of(
        "select name, status from operator.team where id = @team"
    );

    /// <summary>
    /// The team in the registry, by its id, shared until the transaction ends: its name and the
    /// status read under the hold. An opening of a break-glass takes it after the support account
    /// and before the team's lock, the order a team's deletion mark takes it in (the row for
    /// update, then the team's lock), so a mark under way is waited for and its status read, and a
    /// mark that comes later waits for the opening.
    /// </summary>
    internal static readonly Statement<TeamAt, RegisteredTeamRow> HoldTeamInRegistry = Statement<TeamAt, RegisteredTeamRow>.Of(
        "select name, status from operator.team where id = @team for share"
    );

    /// <summary>
    /// The account's membership of the team, live or ended, held for update, with what an end of a
    /// break-glass asks of it: whether the operator opened it, and whether it is still live.
    /// </summary>
    internal static readonly Statement<MemberAt, OperatorMembershipRow> OperatorMembershipOfAccountInTeam = Statement<MemberAt, OperatorMembershipRow>.Of(
        """
        select m.id, m.by_operator, m.ends_at is null or m.ends_at > now() as is_live
        from team.membership m
        where m.team_id = @team and m.user_id = @User
        for update
        """
    );

    /// <summary>
    /// The team's live owner and admins, with their accounts' addresses, verified: whom a break-glass
    /// is mailed to (#433, ruling 110). Read under the team's lock, which every step of the members
    /// page takes first, so none of them changes meanwhile.
    /// </summary>
    internal static readonly Statement<TeamAt, NoticeRecipientRow> BreakGlassRecipients = Statement<TeamAt, NoticeRecipientRow>.Of(
        """
        select u.id as user_id, u.email
        from team.membership m
        join account.user_account u on u.id = m.user_id
        where m.team_id = @team and m.role in ('owner', 'admin') and (m.ends_at is null or m.ends_at > now())
            and u.email_verified_at is not null
        order by u.id
        """
    );

    /// <summary>
    /// A break-glass: the support account let in as a viewer by the operator, never scoped, with the
    /// reason, ending the hours given after the transaction's start by the database's arithmetic
    /// (<see cref="InsertSupportMembership"/>'s), which the table's check holds to 72 hours. The
    /// trigger writes its audit row, "by the operator", with the reason and the end.
    /// </summary>
    internal static readonly MembershipWrite<NewSupportMembership> InsertOperatorMembership = new(
        Statement<NewSupportMembership, None>.Of(
            """
            insert into team.membership (team_id, id, person_id, user_id, role, scoped, support_reason, by_operator, ends_at)
            values (@team, @Id, @Person, @User, 'viewer', false, @Reason, true, (now() at time zone 'UTC' + make_interval(hours => @Hours)) at time zone 'UTC')
            """
        )
    );

    /// <summary>The support account's security event for a break-glass: the team, by its name, and the end; nobody who acted.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordBreakGlassOpened = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'let in by the operator', @Detail)"
    );

    /// <summary>The security event of an owner or admin mailed of a break-glass: the team and the end. What the day's count of that mail reads.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordBreakGlassTold = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'told of a break-glass', @Detail)"
    );

    /// <summary>
    /// A break-glass ended by the operator: the account's membership of the team, the operator's,
    /// removed, as it was read under the account's hold (live, which the caller checks). The
    /// trigger writes its audit row.
    /// </summary>
    internal static readonly MembershipWrite<MembershipGoneOf> EndOperatorMembership = new(
        Statement<MembershipGoneOf, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and by_operator
            """
        )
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

    // --- A team deleted by its owner (#433, rulings 107 to 109; #434 B8; #443 K8; 0010) -----------
    // The registry's mark, the restore and purge now on the account's page, and what the other
    // steps read of a mark. Each move of the mark is one the trigger operator.team_status_moves
    // allows, and each statement that makes one finds the team as the move needs it or changes
    // nothing.

    /// <summary>
    /// The team's row in the registry, held (for update) until the transaction ends: its name, its
    /// status and whether its 14 days still run. What a step that moves the mark takes after the
    /// account and before the team's lock (<see cref="HoldTeam"/>), so that the restore, purge now,
    /// the mark and the job runner's claim of a team for the purge run one at a time, and an
    /// acceptance of an invitation (<see cref="ShareRegistryRow"/>) runs before or after each.
    /// </summary>
    internal static readonly Statement<TeamAt, RegistryHold> HoldRegistryRow = Statement<TeamAt, RegistryHold>.Of(
        "select name, status, coalesce(purge_after > now(), false) as is_restorable from operator.team where id = @team for update"
    );

    /// <summary>
    /// The registry's row of the team shared (for share) until the transaction ends, and whether
    /// the team is active as it is then: what an acceptance of an invitation takes before it closes
    /// the invitation and takes the team's lock. It waits for any change of the row under way, a
    /// step that holds it (<see cref="HoldRegistryRow"/>) or a plain update of its status, and reads
    /// the status that change left; a mark, or any other change of the row, after it waits for it.
    /// No lock is taken in a cycle: every step that takes the row takes it before the team's lock,
    /// and nothing that holds the team's lock changes the row. No row where the registry has no
    /// such team.
    /// </summary>
    internal static readonly Statement<TeamAt, Taken> ShareRegistryRow = Statement<TeamAt, Taken>.Of(
        "select status = 'active' as is_taken from operator.team where id = @team for share"
    );

    /// <summary>
    /// The account's owner membership of the team, shared until the transaction ends, whatever the
    /// team's status: who may restore a marked team, or purge it now, is its owner (ruling 107).
    /// The step holds the team's lock first (<see cref="HoldTeam"/>), the owner's membership, so
    /// that a hand-over cannot run beside it. No row where the account is not the team's owner.
    /// </summary>
    internal static readonly Statement<MemberAt, RowId> HoldOwnerOfMarkedTeam = Statement<MemberAt, RowId>.Of(
        "select id from team.membership where team_id = @team and user_id = @User and role = 'owner' for share"
    );

    /// <summary>
    /// The team restored: active again, its mark emptied, while its 14 days run. One row, or none
    /// where the team is not marked or its 14 days are over.
    /// </summary>
    internal static readonly Statement<TeamAt, None> RestoreTeam = Statement<TeamAt, None>.Of(
        """
        update operator.team set status = 'active', deleted_at = null, purge_after = null, deleted_by = null
        where id = @team and status = 'deleted' and purge_after > now()
        """
    );

    /// <summary>
    /// The team's purge brought to now: it is purged at the job runner's next run. One row, or none
    /// where the team is not marked or its 14 days are over. Nothing else of the mark changes.
    /// </summary>
    internal static readonly Statement<TeamAt, None> PurgeTeamNow = Statement<TeamAt, None>.Of(
        "update operator.team set purge_after = now() where id = @team and status = 'deleted' and purge_after > now()"
    );

    /// <summary>The account's security event for a team it restored; its detail names the team by id.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordTeamRestored = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'team restored', @Detail)"
    );

    /// <summary>The account's security event for a team whose purge it brought to now; its detail names the team by id.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordTeamPurgeNow = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'team to be purged', @Detail)"
    );

    /// <summary>
    /// Whether the team has any membership at all, ended, removed or a support one included. A team
    /// with no owner has none (the trigger `team.membership_one_owner`); the operator's mark reads
    /// it so that "nobody in the team is told" is found, not assumed.
    /// </summary>
    internal static readonly Statement<TeamAt, Taken> AnyMembershipOfTeam = Statement<TeamAt, Taken>.Of(
        "select exists (select from team.membership where team_id = @team) as is_taken"
    );

    /// <summary>
    /// A marked team's mark: when it was marked, when it is purged, and by which account (none
    /// where the operator marked it, #433, ruling 108). No row where the team is not marked
    /// `deleted`. Read by a step that holds the registry's row.
    /// </summary>
    internal static readonly Statement<TeamAt, TeamMarkRow> MarkOfTeam = Statement<TeamAt, TeamMarkRow>.Of(
        "select deleted_at, purge_after, deleted_by from operator.team where id = @team and status = 'deleted'"
    );

    /// <summary>
    /// Whether the link names an invitation that could be accepted but for its team's mark: pending
    /// and unexpired, not revoked, with its address, of a team that is deleted or being purged. Its
    /// page then says the team cannot be joined now, where an invitation that cannot be accepted
    /// for any other reason says nothing of why.
    /// </summary>
    internal static readonly Statement<InvitationAt, Taken> InvitationOfMarkedTeam = Statement<InvitationAt, Taken>.Of(
        """
        select exists (
            select from team.invitation i
            join operator.team o on o.id = @team and o.status in ('deleted', 'purging')
            where i.team_id = @team and i.token_hash = @TokenHash and i.accepted_at is null and i.expires_at > now()
                and i.revoked_at is null and i.email is not null
        ) as is_taken
        """
    );

    /// <summary>
    /// A team marked for deletion: `deleted`, marked now, purged 14 days on, as the trigger's first
    /// move has it, by the owner's account (ruling 107), or by nobody's for the operator's mark of a
    /// team with no owner (ruling 108), which shares this statement. One row, or none where the team
    /// is not active. The caller holds the registry's row, found active, so one row is what it
    /// finds. The 14 days are counted in UTC, as the trigger counts them, so that the mark is the
    /// same in a session of any time zone, and by functions the statement check takes.
    /// </summary>
    internal static readonly Statement<TeamMark, None> MarkTeam = Statement<TeamMark, None>.Of(
        """
        update operator.team set status = 'deleted', deleted_at = now(),
            purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @User
        where id = @team and status = 'active'
        """
    );

    /// <summary>The owner's account's security event for a team it marked for deletion; its detail names the team by id.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordTeamDeleted = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'team deleted', @Detail)"
    );

    // --- The operator's actions (#434 B9; slice 8, part C) -----------------------------------------

    /// <summary>
    /// The oldest approved action no execution has started, held for the rest of the transaction
    /// and passed over by another that holds it (two executions at once take two actions): what it
    /// is, its address where it has one, whether it was approved within the hour
    /// (<see cref="OperatorActions.StartWithin"/>), whether the key that approved it is still a live
    /// key of a live operator, and, for the operator's log's entry, whose it is, the key's row and
    /// when it was asked and approved. No row when none waits.
    /// </summary>
    internal static readonly Statement<None, ActionWaiting> TakeAction = Statement<None, ActionWaiting>.Of(
        """
        select a.id, a.kind, a.name, a.team_id, a.support_person_id, a.reason, a.hours, d.email, d.owner_name,
            now() - a.approved_at <= interval '1 hour' as is_fresh,
            exists (
                select from operator.operator_credential c
                join operator.operator_account o on o.id = c.operator_id
                where c.id = a.approved_with and c.operator_id = a.operator_id and o.removed_at is null
            ) as is_live,
            a.operator_id, a.approved_with, a.asked_at, a.approved_at
        from operator.operator_action a
        left join operator.operator_action_address d on d.action_id = a.id
        where a.approved_at is not null and a.started_at is null
        order by a.approved_at, a.id
        limit 1
        for update of a skip locked
        """
    );

    /// <summary>An action, started by the execution named: the one update that finds it unstarted.</summary>
    internal static readonly Statement<ActionStart, None> StartAction = Statement<ActionStart, None>.Of(
        "update operator.operator_action set execution = @Execution, started_at = now() where id = @Action and started_at is null"
    );

    /// <summary>A started action, ended with its outcome: the one update that finds it unended.</summary>
    internal static readonly Statement<ActionEnd, None> EndAction = Statement<ActionEnd, None>.Of(
        "update operator.operator_action set ended_at = now(), outcome = @Outcome where id = @Action and started_at is not null and ended_at is null"
    );

    /// <summary>An action's address, deleted: as it ends, the address and the owner's name go.</summary>
    internal static readonly Statement<ActionKey, None> ClearActionAddress = Statement<ActionKey, None>.Of(
        "delete from operator.operator_action_address where action_id = @Action"
    );
}

/// <summary>An email address, lower-case.</summary>
internal sealed record Address(string Email);

/// <summary>Whether something is already there.</summary>
internal sealed record Taken(bool IsTaken);

/// <summary>A marked team's mark: when it was marked, when it is purged, and by which account; none for the operator.</summary>
internal sealed record TeamMarkRow(DateTime DeletedAt, DateTime PurgeAfter, Guid? DeletedBy);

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
/// <param name="Scoped">Whether it makes a scoped member.</param>
/// <param name="HasConsent">Whether it carries a guardian's consent.</param>
internal sealed record AcceptableInvitation(Guid Id, string Email, string Role, Guid PersonId, string PersonName, string TeamName, bool Scoped, bool HasConsent);

/// <summary>A ceremony to begin, of either kind, bound to an invitation of the team.</summary>
internal sealed record NewInvitationCeremony(Guid Team, Guid Id, string State, Guid Invitation, DateTimeOffset ExpiresAt);

/// <summary>A ceremony, by its id.</summary>
internal sealed record CeremonyId(Guid Ceremony);

/// <summary>A ceremony bound to an invitation, of either kind, as it was when it was used.</summary>
internal sealed record SpentInvitationCeremony(string Kind, string State, Guid TeamId, Guid InvitationId);

/// <summary>An invitation of a team, by its id.</summary>
internal sealed record InvitationOf(Guid Team, Guid Invitation);

/// <summary>An invitation as it was before it was accepted.</summary>
/// <param name="GuardianConsentAt">When whoever invited confirmed a guardian's consent; none where it carries none.</param>
/// <param name="InvitedBy">The person of the team who invited: who confirmed the consent; none for an owner's.</param>
internal sealed record ClosedInvitation(string Email, string Role, Guid PersonId, bool Scoped, DateTime? GuardianConsentAt, Guid? InvitedBy);

/// <summary>An account to make, with what it declared.</summary>
internal sealed record NewAccount(Guid Id, string Email, DateOnly BirthDate, string Country);

/// <summary>An account, and a day: the latest a person of some age today was born.</summary>
internal sealed record AccountBornBy(Guid Id, DateOnly BornBy);

/// <summary>An account, and the address it is to have.</summary>
internal sealed record AccountAddress(Guid Id, string Email);

/// <summary>An account joining a team, as the person an invitation names.</summary>
internal sealed record Joining(Guid Team, Guid User, Guid Person);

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
/// <param name="Scoped">Whether the member is held to a scope.</param>
/// <param name="GuardianConsentAt">When a guardian's consent was confirmed, as the invitation carried it; none where it carried none.</param>
/// <param name="GuardianConsentBy">The person who confirmed it; none where there is none.</param>
internal sealed record NewMembership(
    Guid Team,
    Guid Id,
    Guid Person,
    Guid User,
    string Role,
    bool Scoped = false,
    DateTime? GuardianConsentAt = null,
    Guid? GuardianConsentBy = null
);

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
/// <param name="CreatedAt">When it was made (UTC): the start of the transaction that made it.</param>
/// <param name="ExpiresAt">When it ends (UTC).</param>
internal sealed record PassRow(Guid UserId, Guid? TeamId, bool IsOpen, DateTime CreatedAt, DateTime ExpiresAt);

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

/// <summary>An account's row.</summary>
internal sealed record AccountRow(Guid Id);

/// <summary>The account a row is of.</summary>
internal sealed record UserRow(Guid UserId);

/// <summary>A row, by its id.</summary>
internal sealed record RowId(Guid Id);

/// <summary>How many rows there are.</summary>
internal sealed record Counted(long Count);

/// <summary>An account's recoveries made after a time.</summary>
internal sealed record RecoveriesOf(Guid User, DateTimeOffset Since);

/// <summary>A time from which on rows are counted.</summary>
internal sealed record Since(DateTimeOffset From);

/// <summary>A recovery to make: the SHA-256 of its link's token, and when it ends.</summary>
internal sealed record NewRecovery(Guid Id, Guid User, byte[] TokenHash, DateTimeOffset ExpiresAt);

/// <summary>A recovery, by its link's token's hash.</summary>
internal sealed record RecoveryAt(byte[] TokenHash);

/// <summary>A recovery that can be used, its account, and the account's address.</summary>
internal sealed record UsableRecovery(Guid Id, Guid UserId, string Email);

/// <summary>A registration ceremony to begin, bound to a recovery.</summary>
internal sealed record NewRecoveryCeremony(Guid Id, string State, Guid Recovery, DateTimeOffset ExpiresAt);

/// <summary>A ceremony bound to a recovery, as it was when it was used.</summary>
internal sealed record SpentRecoveryCeremony(string State, Guid RecoveryId);

/// <summary>A recovery of an account.</summary>
internal sealed record RecoveryOf(Guid Id, Guid User);

/// <summary>A team's audit row for a member's account recovered.</summary>
internal sealed record RecoveryAudit(Guid Team, Guid Id, Guid User, Guid Membership);

/// <summary>An account's address.</summary>
internal sealed record AddressRow(string Email);

/// <summary>An account's security events, at most as many as asked for.</summary>
internal sealed record EventsOf(Guid User, int Most);

/// <summary>A security event as the account's page shows it.</summary>
/// <param name="At">When it happened (UTC).</param>
internal sealed record EventRow(string Kind, DateTime At, string? Detail);

/// <summary>An account's changes of address asked for after a time.</summary>
internal sealed record AddressChangesOf(Guid User, DateTimeOffset Since);

/// <summary>A change of address to make: the address asked for, the SHA-256 of its link's token, and when it ends.</summary>
internal sealed record NewAddressChange(Guid Id, Guid User, string NewEmail, byte[] TokenHash, DateTimeOffset ExpiresAt);

/// <summary>A change of address to make ended, with no address: the SHA-256 of a token nobody is given, and when it would end.</summary>
internal sealed record NewEndedAddressChange(Guid Id, Guid User, byte[] TokenHash, DateTimeOffset ExpiresAt);

/// <summary>A change of address of an account.</summary>
internal sealed record AddressChangeOf(Guid Id, Guid User);

/// <summary>A change of address, by its link's token's hash.</summary>
internal sealed record AddressChangeAt(byte[] TokenHash);

/// <summary>A change of address that can be made, its account, and the address asked for.</summary>
/// <param name="CreatedAt">When it was asked for (UTC): the start of the transaction that wrote it.</param>
internal sealed record UsableAddressChange(Guid Id, Guid UserId, string NewEmail, DateTime CreatedAt);

/// <summary>An account's new address.</summary>
internal sealed record NewAddress(Guid Id, string Email);

/// <summary>A team's audit row for a member's account given another address: the old address and the new, in its detail.</summary>
internal sealed record AddressAudit(Guid Team, Guid Id, Guid User, Guid Membership, string Detail);

/// <summary>A team, by its id.</summary>
internal sealed record TeamAt(Guid Team);

/// <summary>A page of a team's audit log asked for by an account: the entries older than <paramref name="Before"/>, or the newest where it is null.</summary>
internal sealed record AuditPageAt(Guid Team, Guid User, Guid? Before);

/// <summary>An entry of a team's audit log as the members page shows it.</summary>
/// <param name="At">When it was written (UTC).</param>
/// <param name="ActorKind">Who acted, by kind (<see cref="Actor"/>): <c>person</c>, <c>user</c>, <c>operator</c>, <c>support reader</c>, or <c>database role …</c>.</param>
/// <param name="ActorName">The name of the team's person who acted; null where the kind names no person of the team, or none is found.</param>
/// <param name="TargetName">The name of the person of the membership or invitation it names; null where it names neither, or that has no person now.</param>
/// <param name="Detail">What the entry says besides, as written; null where it says nothing.</param>
internal sealed record AuditEntryRow(Guid Id, DateTime At, string ActorKind, string? ActorName, string Action, string? TargetName, string? Detail);

/// <summary>The team, the reader's account, and the ids a page of the audit log's details name.</summary>
internal sealed record AuditNamesAt(Guid Team, Guid User, Guid[] Ids);

/// <summary>An id a page of the audit log's details name, its kind (<c>person</c> or <c>account</c>), and the name of the team's person it is.</summary>
internal sealed record AuditNameRow(Guid Id, string Kind, string Name);

/// <summary>A membership of the account that acts, its person and its role.</summary>
internal sealed record ActingMemberRow(Guid Id, Guid PersonId, string Role, bool Scoped);

/// <summary>A live membership as the members page shows it.</summary>
/// <param name="Email">The account's address; null where no account has the membership's id.</param>
/// <param name="EndsAt">When it ends (UTC); null where it does not.</param>
/// <param name="LastSeenAt">The latest last use of the account's sign-ins to the team (UTC); null where it has none.</param>
/// <param name="RecoveredAt">The account's last recovery (UTC); null where it was never recovered.</param>
internal sealed record MemberRow(
    Guid Id,
    string Name,
    string Role,
    bool Scoped,
    string? Email,
    string? SupportReason,
    DateTime? EndsAt,
    DateTime? LastSeenAt,
    DateTime? RecoveredAt,
    bool ByOperator,
    string? SupportName
);

/// <summary>The pending invitations one person of a team made.</summary>
internal sealed record InvitationsBy(Guid Team, Guid Person);

/// <summary>A pending invitation as the members page shows it.</summary>
/// <param name="PersonName">The name of the person it names; null where it names none.</param>
/// <param name="InvitedBy">The person who invited; null where there is none (an owner's invitation, the operator's).</param>
/// <param name="InvitedByName">The name of the person who invited; null where the id names nobody, or there is none.</param>
/// <param name="ExpiresAt">When it expires (UTC).</param>
internal sealed record PendingInvitationRow(
    Guid Id,
    string Email,
    string Role,
    bool Scoped,
    bool GuardianConsent,
    string? PersonName,
    Guid? InvitedBy,
    string? InvitedByName,
    DateTime ExpiresAt
);

/// <summary>A pending invitation's role and who invited: what decides who may revoke it.</summary>
/// <param name="InvitedBy">The person who invited; null where there is none.</param>
internal sealed record InvitationToRevokeRow(string Role, Guid? InvitedBy);

/// <summary>A team's audit row for an invitation revoked: who revoked it (their person), the invitation, and its detail.</summary>
internal sealed record RevocationAudit(Guid Team, Guid Id, Guid Person, Guid Invitation, string Detail);

/// <summary>A membership of a team, by its id.</summary>
internal sealed record MembershipOf(Guid Team, Guid Membership);

/// <summary>A membership as a removal reads it: its account, its person, its role, and the team's name.</summary>
internal sealed record TargetRow(Guid UserId, Guid PersonId, string Role, bool ByOperator, string TeamName);

/// <summary>A membership to remove, as it was read under the step's locks.</summary>
internal sealed record MembershipGone(Guid Team, Guid Membership, Guid User, string Role);

/// <summary>An account's rows for one team.</summary>
internal sealed record AccountInTeam(Guid Team, Guid User);

/// <summary>A member removed, as the invitations to and by them are found: the team, their person and their account.</summary>
internal sealed record MemberInvitations(Guid Team, Guid Person, Guid User);

/// <summary>An invitation a removal revoked, and its role.</summary>
internal sealed record RevokedInvitation(Guid Id, string Role);

/// <summary>A live membership whose role a step would change: its account, its person, its role, whether it is scoped, whether it is a support membership, and the team's name.</summary>
internal sealed record TargetMemberRow(Guid Id, Guid UserId, Guid PersonId, string Role, bool Scoped, bool IsSupport, string TeamName);

/// <summary>The pending invitations a person of the team made, but for those of the roles kept.</summary>
internal sealed record InvitationsMadeBy(Guid Team, Guid Person, string[] Kept);

/// <summary>A member's role changed: the membership, its account as read under the step's locks, the new role, and the role of who acts.</summary>
internal sealed record RoleChange(Guid Team, Guid Id, Guid User, string Role, string ActorRole);

/// <summary>A team's rows from a time on.</summary>
internal sealed record TeamSince(Guid Team, DateTimeOffset From);

/// <summary>An address, in one team.</summary>
internal sealed record AddressInTeam(Guid Team, string Email);

/// <summary>A pending invitation to an address: its id, its role, who made it (null where none did, as for an owner's) and the person it names (null where that person is gone).</summary>
internal sealed record PendingToAddressRow(Guid Id, string Role, Guid? InvitedBy, Guid? PersonId);

/// <summary>A person of a team, by id.</summary>
internal sealed record PersonOf(Guid Team, Guid Person);

/// <summary>A person's name.</summary>
internal sealed record PersonNameRow(string Name);

/// <summary>A person of the team who may be invited: their id and name.</summary>
internal sealed record InvitablePersonRow(Guid Id, string Name);

/// <summary>A member's invitation: the address, the role, the person it names, the person who invited, the token's hash, the end, whether it is scoped and whether it carries a guardian's consent.</summary>
internal sealed record MemberInvitation(
    Guid Team,
    Guid Id,
    string Email,
    string Role,
    Guid Person,
    Guid InvitedBy,
    byte[] TokenHash,
    DateTimeOffset ExpiresAt,
    bool Scoped = false,
    bool GuardianConsent = false
);

/// <summary>A team's audit row for an invitation made: who made it (their person), the invitation, and its detail.</summary>
internal sealed record InvitationAudit(Guid Team, Guid Id, Guid Person, Guid Invitation, string Detail);

/// <summary>A team's name and a person's of it.</summary>
internal sealed record NamesRow(string TeamName, string PersonName);

/// <summary>A team's audit row for an invitation revoked by an account's own act: the account, the invitation, and its detail.</summary>
internal sealed record AccountRevocationAudit(Guid Team, Guid Id, Guid User, Guid Invitation, string Detail);

/// <summary>A pass, and the time it must have left to have been made by its passkey within <see cref="PassTimes.FreshFor"/>.</summary>
internal sealed record PassFreshness(byte[] PassHash, int LeftSeconds)
{
    /// <summary>The pass, with what is left of <see cref="PassTimes.Lifetime"/> after <see cref="PassTimes.FreshFor"/>, in whole seconds.</summary>
    public static PassFreshness Of(byte[] pass) => new(pass, (int)(PassTimes.Lifetime - PassTimes.FreshFor).TotalSeconds);
}

/// <summary>A membership a hand-over changes: the team, the membership, and its account as read under the step's locks.</summary>
internal sealed record OwnerChange(Guid Team, Guid Id, Guid User);

/// <summary>The membership a hand-over makes the owner's, its account as read under the step's locks, and the day a person of 18 today was born.</summary>
internal sealed record HeirOfAge(Guid Team, Guid Id, Guid User, DateOnly BornBy);

/// <summary>A person on the support list, by id.</summary>
internal sealed record SupportPersonId(Guid Id);

/// <summary>A person on the support list, by id, and the account it must still be.</summary>
internal sealed record SupportPersonOf(Guid Id, Guid User);

/// <summary>A person on the support list as a team is shown it: the id and the name.</summary>
internal sealed record SupportPersonRow(Guid Id, string Name);

/// <summary>A person on the support list: the account and the name.</summary>
internal sealed record SupportPersonOfRow(Guid UserId, string Name);

/// <summary>A person on the support list as the command lists it, with whether the account still exists.</summary>
/// <param name="AddedAt">When it was put on the list (UTC).</param>
/// <param name="RemovedAt">When it was taken off (UTC); null while it is on.</param>
internal sealed record SupportListRow(Guid Id, string Name, DateTime AddedAt, DateTime? RemovedAt, bool HasAccount);

/// <summary>An account put on the support list.</summary>
internal sealed record NewSupportPerson(Guid Id, Guid User, string Name);

/// <summary>An account's membership of a team, live or ended, as a grant reads it under its locks.</summary>
/// <param name="IsEndedSupport">Whether it is a support membership that has ended.</param>
internal sealed record AccountMembershipRow(Guid Id, bool IsEndedSupport);

internal sealed record SupportPersonAt(Guid Team, Guid SupportPerson);

internal sealed record TeamPersonRow(Guid Id);

internal sealed record NewSupportTeamPerson(Guid Team, Guid Id, string Name, Guid SupportPerson);

/// <summary>A membership of a team to remove, of that account.</summary>
internal sealed record MembershipGoneOf(Guid Team, Guid Membership, Guid User);

/// <summary>Support to let in: the membership, its person and account, the reason, and how many hours it lasts.</summary>
internal sealed record NewSupportMembership(Guid Team, Guid Id, Guid Person, Guid User, string Reason, int Hours);

/// <summary>When a membership ends (UTC); null where it does not.</summary>
internal sealed record EndsRow(DateTime? EndsAt);

/// <summary>A ceremony, and the account it must be bound to.</summary>
internal sealed record CeremonyOf(Guid Ceremony, Guid User);

/// <summary>A ceremony to add a passkey to an account, holding the passkey library's state.</summary>
internal sealed record NewPasskeyCeremony(Guid Id, string State, Guid User, DateTimeOffset ExpiresAt);

/// <summary>A passkey to add to an account, with the name its user gave it (none where none was given).</summary>
internal sealed record NewPasskey(
    Guid Id,
    Guid User,
    string? Label,
    byte[] CredentialId,
    byte[] PublicKey,
    long SignCount,
    bool IsBackupEligible,
    string[]? Transports
);

/// <summary>The place a passkey was saved in, 1 to 10.</summary>
internal sealed record PlaceRow(short Place);

/// <summary>A passkey of an account, and the name to give it.</summary>
internal sealed record PasskeyName(Guid User, Guid Passkey, string Label);

/// <summary>A passkey of an account, by its row's id.</summary>
internal sealed record PasskeyOf(Guid User, Guid Passkey);

/// <summary>A passkey as an account's page lists it: its row's id, its name, when it was saved and when it was last used (UTC).</summary>
internal sealed record PasskeyListed(Guid Id, string? Label, DateTime CreatedAt, DateTime? LastUsedAt);

/// <summary>A team in the registry: its name and status.</summary>
internal sealed record RegisteredTeamRow(string Name, string Status);

/// <summary>An account's membership of a team, for the end of a break-glass: whether the operator opened it, and whether it is live.</summary>
internal sealed record OperatorMembershipRow(Guid Id, bool ByOperator, bool IsLive);

/// <summary>An owner or admin to mail of a break-glass: the account and its address.</summary>
internal sealed record NoticeRecipientRow(Guid UserId, string Email);

/// <summary>A team's row in the registry, held.</summary>
/// <param name="Name">The team's name.</param>
/// <param name="Status">Its status.</param>
/// <param name="IsRestorable">Whether it is marked and its 14 days still run: false for a team that is not marked.</param>
internal sealed record RegistryHold(string Name, string Status, bool IsRestorable);

/// <summary>A team's mark: the team, and the account of its owner, who marks it; none for the operator's mark of a team with no owner.</summary>
internal sealed record TeamMark(Guid Team, Guid? User);

/// <summary>An approved action waiting for the command, as it takes it.</summary>
internal sealed record ActionWaiting(
    Guid Id,
    string Kind,
    string? Name,
    Guid? TeamId,
    Guid? SupportPersonId,
    string? Reason,
    short? Hours,
    string? Email,
    string? OwnerName,
    bool IsFresh,
    bool IsLive,
    Guid OperatorId,
    Guid ApprovedWith,
    DateTime AskedAt,
    DateTime ApprovedAt
);

/// <summary>An action to start, by the execution that does it.</summary>
internal sealed record ActionStart(Guid Action, string Execution);

/// <summary>A started action to end, with how it ended.</summary>
internal sealed record ActionEnd(Guid Action, string Outcome);

/// <summary>An action, by its id.</summary>
internal sealed record ActionKey(Guid Action);
