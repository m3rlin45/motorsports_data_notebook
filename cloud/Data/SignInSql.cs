namespace InfernoCloud.Data;

internal static class SignInSql
{

    internal static readonly Statement<Address, Taken> AccountOfAddress = Statement<Address, Taken>.Of(
        "select exists (select from account.user_account where email = @Email) as is_taken"
    );

    internal static readonly Statement<RegistryRow, None> MakeRegistryRow = Statement<RegistryRow, None>.Of(
        "insert into operator.team (id, name, is_test) values (@team, @Name, @IsTest)"
    );

    internal static readonly Statement<Anchor, None> MakeAnchor = Statement<Anchor, None>.Of(
        "insert into team.team (team_id) values (@team)"
    );

    internal static readonly Statement<NewPerson, None> MakePerson = Statement<NewPerson, None>.Of(
        "insert into team.person (team_id, id, name) values (@team, @Id, @Name)"
    );

    internal static readonly Statement<NewInvitation, None> InviteOwner = Statement<NewInvitation, None>.Of(
        """
        insert into team.invitation (team_id, id, email, role, person_id, token_hash, expires_at)
        values (@team, @Id, @Email, 'owner', @Person, @TokenHash, @ExpiresAt)
        """
    );

    internal static readonly Statement<OperatorAudit, None> AuditOperator = Statement<OperatorAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, '{Actor.OperatorKind}', @Action, @Target, @TargetKind, @Detail)
        """
    );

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

    internal static readonly Statement<NewInvitationCeremony, None> BeginRegistration = Statement<NewInvitationCeremony, None>.Of(
        $"""
        insert into account.webauthn_ceremony (id, kind, state, team_id, invitation_id, expires_at)
        values (@Id, '{RegistrationKind}', @State, @team, @Invitation, @ExpiresAt)
        """
    );

    internal static readonly Statement<NewInvitationCeremony, None> BeginInvitationSignIn = Statement<NewInvitationCeremony, None>.Of(
        $"""
        insert into account.webauthn_ceremony (id, kind, state, team_id, invitation_id, expires_at)
        values (@Id, '{InvitationSignInKind}', @State, @team, @Invitation, @ExpiresAt)
        """
    );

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

    internal const string RegistrationKind = "registration";

    internal const string InvitationSignInKind = "invitation sign-in";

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

    internal static readonly Statement<NewAccount, AccountRow> MakeAccount = Statement<NewAccount, AccountRow>.Of(
        """
        insert into account.user_account (id, email, email_verified_at, birth_date, country, is_test)
        values (@Id, @Email, now(), @BirthDate, @Country, (select is_test from operator.team where id = @team))
        on conflict (email) do nothing returning id
        """
    );

    internal static readonly Statement<AccountAddress, Taken> AccountHasAddress = Statement<AccountAddress, Taken>.Of(
        "select exists (select from account.user_account where id = @Id and email = @Email) as is_taken"
    );

    internal static readonly Statement<AccountBornBy, Taken> AccountWasBornBy = Statement<AccountBornBy, Taken>.Of(
        "select exists (select from account.user_account where id = @Id and birth_date <= @BornBy) as is_taken"
    );

    internal static readonly Statement<Joining, Taken> MembershipOfAccountOrPerson = Statement<Joining, Taken>.Of(
        "select exists (select from team.membership where team_id = @team and (user_id = @User or person_id = @Person)) as is_taken"
    );

    internal static readonly Statement<SecurityEvent, None> RecordJoin = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'joined', @Detail)"
    );

    internal static readonly Statement<FirstPasskey, None> AddFirstPasskey = Statement<FirstPasskey, None>.Of(
        """
        insert into account.credential (id, user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
        values (@Id, @User, 1, @CredentialId, @PublicKey, @SignCount, @IsBackupEligible, @Transports)
        """
    );

    internal static readonly MembershipWrite<NewMembership> MakeMembership = new(
        Statement<NewMembership, None>.Of(
            """
            insert into team.membership (team_id, id, person_id, user_id, role, scoped, guardian_consent_at, guardian_consent_by)
            values (@team, @Id, @Person, @User, @Role, @Scoped, @GuardianConsentAt, @GuardianConsentBy)
            """
        )
    );

    internal static readonly Statement<SecurityEvent, None> RecordEnrolment = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'enrolled', @Detail)"
    );

    internal static readonly Statement<NewAssertion, None> BeginAssertion = Statement<NewAssertion, None>.Of(
        """
        insert into account.webauthn_ceremony (id, kind, state, expires_at)
        values (@Id, 'authentication', @State, @ExpiresAt)
        """
    );

    internal static readonly Statement<CeremonyId, SpentAssertion> SpendAssertion = Statement<CeremonyId, SpentAssertion>.Of(
        """
        update account.webauthn_ceremony set used_at = now()
        where id = @Ceremony and kind = 'authentication' and invitation_id is null
            and used_at is null and expires_at > now()
        returning state
        """
    );

    internal static readonly Statement<PasskeyUse, PasskeyRow> MovePasskeyCount = Statement<PasskeyUse, PasskeyRow>.Of(
        """
        update account.credential set sign_count = @SignCount, last_used_at = now()
        where user_id = @User and credential_id = @CredentialId
            and (sign_count < @SignCount or (sign_count = 0 and @SignCount = 0))
        returning id
        """
    );

    internal static readonly Statement<SecurityEvent, None> RecordPasskeyUse = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'passkey used', @Detail)"
    );

    internal static readonly Statement<NewPass, None> MakePass = Statement<NewPass, None>.Of(
        """
        insert into account.page_pass (id, user_id, team_id, pass_hash, expires_at)
        values (@Id, @User, @Team, @PassHash, @ExpiresAt)
        """
    );

    internal static readonly Statement<PassAt, PassRow> PassOf = Statement<PassAt, PassRow>.Of(
        "select user_id, team_id, expires_at > now() as is_open, created_at, expires_at from account.page_pass where pass_hash = @PassHash"
    );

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

    internal static readonly Statement<NewCode, None> MakeCode = Statement<NewCode, None>.Of(
        """
        insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at, view_hash)
        values (@Id, @User, @Team, 'web', @CodeHash, @Challenge, @ExpiresAt, @ViewHash)
        """
    );

    internal static readonly Statement<CodeAt, SpentCode> SpendCode = Statement<CodeAt, SpentCode>.Of(
        """
        update account.auth_code set used_at = now()
        where code_hash = @CodeHash and client = 'web' and used_at is null and expires_at > now()
        returning user_id, team_id, pkce_challenge, view_hash, device_name, read_only, client
        """
    );

    /// <summary>A linked program's code (#971): a support membership's account makes none.</summary>
    internal static readonly Statement<NewClientCode, None> MakeClientCode = Statement<NewClientCode, None>.Of(
        """
        insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at, view_hash, device_name, read_only)
        select @Id, m.user_id, m.team_id, @Kind, @CodeHash, @Challenge, @ExpiresAt, @ViewHash, @Name, @ReadOnly
        from team.membership m where m.team_id = @team and m.user_id = @User and m.support_reason is null
        """
    );

    internal static readonly Statement<CodeAt, SpentCode> SpendClientCode = Statement<CodeAt, SpentCode>.Of(
        """
        update account.auth_code set used_at = now()
        where code_hash = @CodeHash and client in ('cli', 'uploader') and used_at is null and expires_at > now()
        returning user_id, team_id, pkce_challenge, view_hash, device_name, read_only, client
        """
    );

    /// <summary>An uploader's has no fixed end (#969): it goes on until it is ended or is not used for 180 days.</summary>
    internal static readonly Statement<NewClientSignIn, None> MakeClientSignIn = Statement<NewClientSignIn, None>.Of(
        """
        insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at, view_hash, view_binding_hash, device_name, read_only)
        values (@Id, @User, @Team, @Kind, @CredentialHash, case @Kind when 'uploader' then 'infinity' else @ExpiresAt end, @ViewHash, @ViewBindingHash, @Name, @ReadOnly)
        """
    );

    internal static readonly Statement<ClientEvent, None> RecordClientLinked = Statement<ClientEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, @Kind || ' linked', @Detail)"
    );

    /// <summary>The live linked programs of an account in every team, or of one team, each with its person's name in the team asked from.</summary>
    internal static readonly Statement<ClientsOf, ClientRow> LinkedClients = Statement<ClientsOf, ClientRow>.Of(
        """
        select s.id, s.team_id, s.kind, s.device_name, s.read_only, p.name as person, s.created_at, u.last_seen_at
        from account.sign_in s
        join account.sign_in_use u on u.sign_in_id = s.id
        join operator.team t on t.id = s.team_id and t.status = 'active'
        left join team.membership m on m.team_id = @team and m.user_id = s.user_id
        left join team.person p on p.team_id = @team and p.id = m.person_id
        where s.kind in ('cli', 'uploader') and s.revoked_at is null and s.expires_at > now()
          and now() - u.last_seen_at < case s.kind when 'uploader' then interval '180 days' else interval '30 days' end and (s.user_id = @User or s.team_id = @InTeam)
        order by s.created_at, s.id
        """
    );

    internal static readonly Statement<ClientToEnd, EndedClient> EndClient = Statement<ClientToEnd, EndedClient>.Of(
        """
        update account.sign_in set revoked_at = now()
        where id = @Id and kind in ('cli', 'uploader') and revoked_at is null and (user_id = @User or team_id = @InTeam)
        returning user_id, team_id, kind, device_name
        """
    );

    internal static readonly Statement<NewSignIn, None> MakeSignIn = Statement<NewSignIn, None>.Of(
        """
        insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at, view_hash, view_binding_hash)
        values (@Id, @User, @Team, 'browser', @CredentialHash, @ExpiresAt, @ViewHash, @ViewBindingHash)
        """
    );

    internal static readonly Statement<SignInId, None> MakeSignInUse = Statement<SignInId, None>.Of(
        "insert into account.sign_in_use (sign_in_id, last_seen_at) values (@SignIn, now())"
    );

    /// <summary>
    /// A redeemed view with its proof, while the sign-in remains live: a browser's, or a linked client's (#972)
    /// where the request brought the client's token, which must be the view's own.
    /// </summary>
    internal static readonly Statement<ViewAt, ViewSessionRow> ViewSession = Statement<ViewAt, ViewSessionRow>.Of(
        """
        select s.user_id, s.team_id, t.name as team_name
        from account.sign_in s
        join account.sign_in_use u on u.sign_in_id = s.id
        join operator.team t on t.id = s.team_id and t.status = 'active'
        where s.view_hash = @ViewHash and s.view_binding_hash = @BindingHash
          and s.kind = case when @Client is null then 'browser' else 'cli' end and (@Client is null or s.credential_hash = @Client)
          and s.revoked_at is null and s.expires_at > now()
          and now() - u.last_seen_at < interval '30 days'
        """
    );

    /// <summary>The account's security event for a sign-in made.</summary>
    internal static readonly Statement<SecurityEvent, None> RecordSignIn = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'signed in', @Detail)"
    );

    internal static readonly Statement<TokenAt, EndedSignIn> EndSignIn = Statement<TokenAt, EndedSignIn>.Of(
        """
        update account.sign_in set revoked_at = now()
        where credential_hash = @CredentialHash and revoked_at is null
        returning id, user_id, team_id, kind
        """
    );

    internal static readonly Statement<SecurityEvent, None> RecordSignOut = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'signed out', @Detail)"
    );

    internal static readonly Statement<AccountId, AccountRow> HoldAccount = Statement<AccountId, AccountRow>.Of(
        "select id from account.user_account where id = @Id for no key update"
    );

    internal static readonly Statement<AccountId, AccountRow> HoldAccountWhole = Statement<AccountId, AccountRow>.Of(
        "select id from account.user_account where id = @Id for update"
    );

    internal static readonly Statement<AccountId, AccountRow> ShareAccount = Statement<AccountId, AccountRow>.Of(
        "select id from account.user_account where id = @Id for share"
    );

    internal static readonly Statement<CodeAt, UserRow> AccountOfCode = Statement<CodeAt, UserRow>.Of(
        "select user_id from account.auth_code where code_hash = @CodeHash"
    );

    internal static readonly Statement<Address, AccountRow> RecoverableAccount = Statement<Address, AccountRow>.Of(
        "select id from account.user_account where email = @Email and email_verified_at is not null for no key update"
    );

    internal static readonly Statement<RecoveriesOf, Counted> RecoveriesOfAccount = Statement<RecoveriesOf, Counted>.Of(
        "select count(*) as count from account.recovery where user_id = @User and created_at > @Since"
    );

    internal static readonly Statement<Since, Counted> Recoveries = Statement<Since, Counted>.Of(
        "select count(*) as count from account.recovery where created_at >= @From"
    );

    internal static readonly Statement<AccountId, None> EndRecoveries = Statement<AccountId, None>.Of(
        "update account.recovery set ended_at = now() where user_id = @Id and used_at is null and ended_at is null"
    );

    internal static readonly Statement<NewRecovery, None> MakeRecovery = Statement<NewRecovery, None>.Of(
        "insert into account.recovery (id, user_id, token_hash, expires_at) values (@Id, @User, @TokenHash, @ExpiresAt)"
    );

    internal static readonly Statement<RecoveryAt, UsableRecovery> RecoveryToUse = Statement<RecoveryAt, UsableRecovery>.Of(
        """
        select r.id, r.user_id, u.email
        from account.recovery r
        join account.user_account u on u.id = r.user_id
        where r.token_hash = @TokenHash and r.used_at is null and r.ended_at is null and r.expires_at > now()
        """
    );

    internal static readonly Statement<NewRecoveryCeremony, None> BeginRecovery = Statement<NewRecoveryCeremony, None>.Of(
        """
        insert into account.webauthn_ceremony (id, kind, state, recovery_id, expires_at)
        values (@Id, 'recovery', @State, @Recovery, @ExpiresAt)
        """
    );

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

    internal static readonly Statement<RecoveryOf, RowId> UseRecovery = Statement<RecoveryOf, RowId>.Of(
        """
        update account.recovery set used_at = now()
        where id = @Id and user_id = @User and used_at is null and ended_at is null and expires_at > now()
        returning id
        """
    );

    internal static readonly Statement<AccountId, RowId> RemovePasskeys = Statement<AccountId, RowId>.Of(
        "delete from account.credential where user_id = @Id returning id"
    );

    internal static readonly Statement<AccountId, RowId> RemovePasses = Statement<AccountId, RowId>.Of(
        "delete from account.page_pass where user_id = @Id returning id"
    );

    internal static readonly Statement<AccountId, RowId> EndCodes = Statement<AccountId, RowId>.Of(
        "update account.auth_code set used_at = now() where user_id = @Id and used_at is null returning id"
    );

    internal static readonly Statement<AccountId, SignInEnded> EndSignIns = Statement<AccountId, SignInEnded>.Of(
        "update account.sign_in set revoked_at = now() where user_id = @Id and revoked_at is null returning id, kind"
    );

    internal static readonly Statement<SecurityEvent, None> RecordRecovery = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'recovered', @Detail)"
    );

    internal static readonly Statement<RecoveryAudit, None> AuditRecovery = Statement<RecoveryAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @User, '{Actor.UserKind}', 'account recovered', @Membership, 'membership', 'by email')
        """
    );

    internal static readonly Statement<AccountId, AddressRow> AddressOfAccount = Statement<AccountId, AddressRow>.Of(
        "select email, is_test from account.user_account where id = @Id"
    );

    internal static readonly Statement<EventsOf, EventRow> EventsOfAccount = Statement<EventsOf, EventRow>.Of(
        """
        select e.id, e.kind, e.at, e.detail
        from account.user_security_event e
        where e.user_id = @User
            and (
                @Before is null
                or (e.at, e.id) < (select b.at, b.id from account.user_security_event b where b.id = @Before and b.user_id = @User)
            )
        order by e.at desc, e.id desc
        limit @Most
        """
    );

    internal static readonly Statement<AddressChangesOf, Counted> AddressChangesOfAccount = Statement<AddressChangesOf, Counted>.Of(
        "select count(*) as count from account.address_change where user_id = @User and created_at > @Since"
    );

    internal static readonly Statement<Since, Counted> AddressChanges = Statement<Since, Counted>.Of(
        "select count(*) as count from account.address_change where created_at >= @From"
    );

    internal static readonly Statement<AccountId, None> EndAddressChanges = Statement<AccountId, None>.Of(
        "update account.address_change set ended_at = now() where user_id = @Id and used_at is null and ended_at is null"
    );

    internal static readonly Statement<NewAddressChange, None> MakeAddressChange = Statement<NewAddressChange, None>.Of(
        """
        insert into account.address_change (id, user_id, new_email, token_hash, expires_at)
        values (@Id, @User, @NewEmail, @TokenHash, @ExpiresAt)
        """
    );

    internal static readonly Statement<NewEndedAddressChange, None> MakeEndedAddressChange = Statement<NewEndedAddressChange, None>.Of(
        """
        insert into account.address_change (id, user_id, token_hash, expires_at, ended_at)
        values (@Id, @User, @TokenHash, @ExpiresAt, now())
        """
    );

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

    internal static readonly Statement<NewAddress, None> ChangeAddress = Statement<NewAddress, None>.Of(
        "update account.user_account set email = @Email, email_verified_at = now() where id = @Id"
    );

    internal static readonly Statement<AddressChangeOf, RowId> UseAddressChange = Statement<AddressChangeOf, RowId>.Of(
        """
        update account.address_change set used_at = now()
        where id = @Id and user_id = @User and used_at is null and ended_at is null and expires_at > now()
        returning id
        """
    );

    internal static readonly Statement<RowId, None> EndAddressChange = Statement<RowId, None>.Of(
        "update account.address_change set ended_at = now() where id = @Id and used_at is null and ended_at is null"
    );

    internal static readonly Statement<SecurityEvent, None> RecordAddressChange = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'address changed', @Detail)"
    );

    internal static readonly Statement<AddressAudit, None> AuditAddressChange = Statement<AddressAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @User, '{Actor.UserKind}', 'address changed', @Membership, 'membership', @Detail)
        """
    );

    internal static readonly Statement<MemberAt, ActingMemberRow> ActingMember = Statement<MemberAt, ActingMemberRow>.Of(
        """
        select m.id, m.person_id, m.role, m.scoped
        from team.membership m
        join team.person p on p.team_id = @team and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = @team and o.status = 'active'
        where m.team_id = @team and m.user_id = @User and (m.ends_at is null or m.ends_at > now())
        """
    );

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

    internal static readonly Statement<TeamAt, RowId> HoldTeam = Statement<TeamAt, RowId>.Of(
        "select id from team.membership where team_id = @team and role = 'owner' for no key update"
    );

    internal static readonly Statement<TeamAt, MemberRow> MembersOfTeam = Statement<TeamAt, MemberRow>.Of(
        """
        select m.id, p.name, m.role, m.scoped, u.email, m.support_reason, m.ends_at,
            (
                select max(s_use.last_seen_at)
                from account.sign_in s
                join account.sign_in_use s_use on s_use.sign_in_id = s.id
                where s.team_id = @team and s.user_id = m.user_id and s.kind = 'browser'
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

    internal static readonly Statement<InvitationOf, RowId> RevokeInvitation = Statement<InvitationOf, RowId>.Of(
        """
        update team.invitation set revoked_at = now()
        where team_id = @team and id = @Invitation and role <> 'owner' and accepted_at is null and revoked_at is null
            and expires_at > now() and email is not null
        returning id
        """
    );

    // The team's audit row for an invitation revoked, naming the member who revoked it by their person in the team
    // and the invitation by its id; an invitation has no trigger, so the step writes it, in the transaction that
    // revokes. Its detail is the invitation's role, and never its address.
    internal static readonly Statement<RevocationAudit, None> AuditRevocation = Statement<RevocationAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @Person, '{Actor.PersonKind}', 'invitation revoked', @Invitation, 'invitation', @Detail)
        """
    );

    // A page of the team's audit log, newest first, for the members page of an owner or an admin (built without a
    // ruling: who may read it is the owner's to rule). The reader's role is checked here as well as by the step
    // (`ActingMember`): an account that is no live owner or admin of the active team is answered no row. A page
    // holds `SignInDatabase.AuditPageSize` entries and this asks for one more, which says that there are older
    // ones; the page after it is asked for with the id of its last entry (`@Before`, null for the first). An
    // entry's id is a version 7 UUID, so its order is the order the entries were written in, and the table's key
    // reads them so. Who acted is named where they are a person of the team: by that person (`person`), or by the
    // person of the account's membership (`user`), ended or not; the target, by the person of the membership or
    // the invitation it names, where it still has one. Nothing else is looked up: the operator, the support reader
    // and a database role are named by their kind alone, and the reader's login is never read.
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

    internal static readonly Statement<MembershipOf, TargetRow> TargetMembership = Statement<MembershipOf, TargetRow>.Of(
        """
        select m.user_id, m.person_id, m.role, m.by_operator, o.name as team_name
        from team.membership m
        join operator.team o on o.id = @team
        where m.team_id = @team and m.id = @Membership
        """
    );

    internal static readonly MembershipWrite<MembershipGone> RemoveMembership = new(
        Statement<MembershipGone, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and role = @Role and role <> 'owner'
            """
        )
    );

    internal static readonly Statement<AccountInTeam, RowId> RemoveTeamPasses = Statement<AccountInTeam, RowId>.Of(
        "delete from account.page_pass where team_id = @team and user_id = @User returning id"
    );

    internal static readonly Statement<AccountInTeam, RowId> EndTeamCodes = Statement<AccountInTeam, RowId>.Of(
        "update account.auth_code set used_at = now() where team_id = @team and user_id = @User and used_at is null returning id"
    );

    internal static readonly Statement<AccountInTeam, SignInEnded> EndTeamSignIns = Statement<AccountInTeam, SignInEnded>.Of(
        "update account.sign_in set revoked_at = now() where team_id = @team and user_id = @User and revoked_at is null returning id, kind"
    );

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

    internal static readonly Statement<SecurityEvent, None> RecordRemoval = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'removed from team', @Detail)"
    );

    internal static readonly Statement<MembershipOf, TargetMemberRow> MemberOfTeam = Statement<MembershipOf, TargetMemberRow>.Of(
        """
        select m.id, m.user_id, m.person_id, m.role, m.scoped, m.support_reason is not null as is_support, o.name as team_name
        from team.membership m
        join team.person p on p.team_id = @team and p.id = m.person_id and p.removed_at is null
        join operator.team o on o.id = @team
        where m.team_id = @team and m.id = @Membership and (m.ends_at is null or m.ends_at > now())
        """
    );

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

    // Every pending invitation of the team (not accepted, not revoked, unexpired, still holding its address) that
    // the person made for a role not among those kept, revoked (#433, ruling 104): a member whose role is lowered
    // keeps only those their new role could have made (`SignInDatabase.RolesInvitedBy`); an account deleted keeps
    // none, in each of its teams (`SignInDatabase.DeleteAccountAsync`). Never an owner's, which names nobody who
    // invited anyway. Its address stays on each, as every revocation keeps it. It answers each, with its role, for
    // the team's audit row the caller writes for it (`AuditRevocation`).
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

    internal static readonly Statement<SecurityEvent, None> RecordRoleChange = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'role changed', @Detail)"
    );

    internal static readonly Statement<TeamSince, Counted> InvitationsOfTeam = Statement<TeamSince, Counted>.Of(
        "select count(*) as count from team.invitation where team_id = @team and created_at >= @From"
    );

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

    internal static readonly Statement<AddressInTeam, Taken> MembershipOfAddress = Statement<AddressInTeam, Taken>.Of(
        """
        select exists (
            select from team.membership m
            join account.user_account u on u.id = m.user_id
            where m.team_id = @team and u.email = @Email
        ) as is_taken
        """
    );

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

    internal static readonly Statement<MemberInvitation, None> InviteMember = Statement<MemberInvitation, None>.Of(
        """
        insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at, scoped, guardian_consent_at)
        select @team, @Id, @Email, @Role, @Person, @InvitedBy, @TokenHash, @ExpiresAt, @Scoped, case when @GuardianConsent then now() end
        where @Role <> 'owner'
        """
    );

    internal static readonly Statement<InvitationAudit, None> AuditInvitation = Statement<InvitationAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @Person, '{Actor.PersonKind}', 'invitation made', @Invitation, 'invitation', @Detail)
        """
    );

    internal static readonly Statement<PersonOf, NamesRow> NamesOf = Statement<PersonOf, NamesRow>.Of(
        """
        select o.name as team_name, p.name as person_name
        from team.person p
        join operator.team o on o.id = @team
        where p.team_id = @team and p.id = @Person
        """
    );

    internal static readonly Statement<PassFreshness, Taken> PassIsFresh = Statement<PassFreshness, Taken>.Of(
        "select exists (select from account.page_pass where pass_hash = @PassHash and expires_at - now() > @LeftSeconds * interval '1 second') as is_taken"
    );

    internal static readonly Statement<TeamAt, UploadDeviceRow> ListUploadDevices = Statement<TeamAt, UploadDeviceRow>.Of(
        """
        select id, name, created_at, last_seen_at
        from team.device
        where team_id = @team and revoked_at is null and now() - last_seen_at < interval '180 days'
        order by name, id
        """
    );

    internal static readonly Statement<NewUploadDevice, None> ApproveUploadDevice = Statement<NewUploadDevice, None>.Of(
        """
        insert into team.device (team_id, id, membership_id, token_hash, name)
        values (@team, @Id, @Membership, @TokenHash, @Name)
        on conflict (team_id, token_hash) do nothing
        """
    );

    internal static readonly Statement<UploadDeviceAt, None> RevokeUploadDevice = Statement<UploadDeviceAt, None>.Of(
        """
        update team.device set revoked_at = now()
        where team_id = @team and id = @Id and revoked_at is null
        """
    );

    internal static readonly Statement<PersonAudit, None> AuditByPerson = Statement<PersonAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @Person, '{Actor.PersonKind}', @Action, @Target, @TargetKind, @Detail)
        """
    );

    internal static readonly Statement<AccountId, None> DeleteSignInUsesOfAccount = Statement<AccountId, None>.Of(
        "delete from account.sign_in_use where sign_in_id in (select id from account.sign_in where user_id = @Id)"
    );

    internal static readonly Statement<AccountId, RowId> HoldPasskeysOfAccount = Statement<AccountId, RowId>.Of(
        "select id from account.credential where user_id = @Id order by id for update"
    );

    internal static readonly Statement<AccountRevocationAudit, None> AuditRevocationByAccount = Statement<AccountRevocationAudit, None>.Of(
        $"""
        insert into team.audit_outbox (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail)
        values (@team, @Id, @User, '{Actor.UserKind}', 'invitation revoked', @Invitation, 'invitation', @Detail)
        """
    );

    internal static readonly Statement<AccountId, None> DeleteAccount = Statement<AccountId, None>.Of(
        "delete from account.user_account where id = @Id"
    );

    internal const string NewPasskeyKind = "new passkey";

    internal static readonly Statement<AccountId, PasskeyListed> PasskeysOfAccount = Statement<AccountId, PasskeyListed>.Of(
        "select id, label, created_at, last_used_at from account.credential where user_id = @Id order by place"
    );

    internal static readonly Statement<AccountId, KeptPasskey> CredentialsOfAccount = Statement<AccountId, KeptPasskey>.Of(
        """
        select credential_id, public_key, sign_count, is_backup_eligible, created_at
        from account.credential where user_id = @Id order by place
        """
    );

    internal static readonly Statement<AccountId, Counted> PasskeysCount = Statement<AccountId, Counted>.Of(
        "select count(*) as count from account.credential where user_id = @Id"
    );

    internal static readonly Statement<NewPasskeyCeremony, None> BeginNewPasskey = Statement<NewPasskeyCeremony, None>.Of(
        $"""
        insert into account.webauthn_ceremony (id, kind, state, user_id, expires_at)
        values (@Id, '{NewPasskeyKind}', @State, @User, @ExpiresAt)
        """
    );

    internal static readonly Statement<CeremonyOf, SpentAssertion> SpendNewPasskeyCeremony = Statement<CeremonyOf, SpentAssertion>.Of(
        $"""
        update account.webauthn_ceremony set used_at = now()
        where id = @Ceremony and kind = '{NewPasskeyKind}' and user_id = @User
            and used_at is null and expires_at > now()
        returning state
        """
    );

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

    internal static readonly Statement<PasskeyName, RowId> RenamePasskey = Statement<PasskeyName, RowId>.Of(
        "update account.credential set label = @Label where id = @Passkey and user_id = @User returning id"
    );

    internal static readonly Statement<PasskeyOf, RowId> RemovePasskey = Statement<PasskeyOf, RowId>.Of(
        "delete from account.credential where id = @Passkey and user_id = @User returning id"
    );

    internal static readonly Statement<SecurityEvent, None> RecordPasskeyAdded = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'passkey added', @Detail)"
    );

    internal static readonly Statement<SecurityEvent, None> RecordPasskeyRemoved = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'passkey removed', @Detail)"
    );

    internal static readonly MembershipWrite<OwnerChange> DemoteOwner = new(
        Statement<OwnerChange, None>.Of(
            """
            update team.membership set role = 'admin'
            where team_id = @team and id = @Id and user_id = @User and role = 'owner'
            """
        )
    );

    // A member made the team's owner, after the owner's membership was made an admin's in the same transaction
    // (`DemoteOwner`): of that account, live, its person not removed, no support membership, not the owner's
    // already, and the account 18 by its stored birth date (#433, ruling 94; `AccountWasBornBy`), one row or none
    // (a support membership always has an end, so the end's clause keeps it out as well). An owner is never scoped
    // and carries no guardian's consent (0006), so both are cleared in the same update. The trigger writes the
    // audit row, naming who acts.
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

    internal static readonly Statement<SecurityEvent, None> RecordHandOver = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'team handed over', @Detail)"
    );

    internal static readonly Statement<None, SupportPersonRow> SupportPeople = Statement<None, SupportPersonRow>.Of(
        """
        select s.id, s.name from operator.support_person s
        join account.user_account u on u.id = s.user_id
        where s.removed_at is null
        order by s.name, s.id
        """
    );

    internal static readonly Statement<SupportPersonId, ListedSupportPerson> SupportPerson = Statement<SupportPersonId, ListedSupportPerson>.Of(
        """
        select s.user_id, s.name, exists (select from account.user_account u where u.id = s.user_id and u.is_test) as is_test
        from operator.support_person s
        where s.id = @Id and s.removed_at is null
        """
    );

    internal static readonly Statement<SupportPersonOf, SupportPersonOfRow> HoldSupportPerson = Statement<SupportPersonOf, SupportPersonOfRow>.Of(
        "select user_id, name from operator.support_person where id = @Id and user_id = @User and removed_at is null for share"
    );

    internal static readonly Statement<MemberAt, AccountMembershipRow> MembershipOfAccountInTeam = Statement<MemberAt, AccountMembershipRow>.Of(
        """
        select m.id, m.support_reason is not null and m.ends_at <= now() as is_ended_support
        from team.membership m
        where m.team_id = @team and m.user_id = @User
        for update
        """
    );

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

    internal static readonly Statement<NewSupportTeamPerson, None> MakeSupportTeamPerson = Statement<NewSupportTeamPerson, None>.Of(
        "insert into team.person (team_id, id, name, support_person_id) values (@team, @Id, @Name, @SupportPerson)"
    );

    internal static readonly MembershipWrite<MembershipGoneOf> DeleteEndedSupportMembership = new(
        Statement<MembershipGoneOf, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and support_reason is not null and ends_at <= now()
            """
        )
    );

    // Support let in by the team: a viewer, never scoped, with the reason, ending the hours given after the
    // transaction's start, by the database's own arithmetic, which the table's check holds to 72 hours at most.
    // The sum is taken in UTC, where every function it calls is immutable (a timestamptz plus an interval is only
    // stable, as it reads the session's time zone). The trigger writes its audit row, naming who acts, with the
    // reason and the end.
    internal static readonly MembershipWrite<NewSupportMembership> InsertSupportMembership = new(
        Statement<NewSupportMembership, None>.Of(
            """
            insert into team.membership (team_id, id, person_id, user_id, role, scoped, support_reason, ends_at)
            values (@team, @Id, @Person, @User, 'viewer', false, @Reason, (now() at time zone 'UTC' + make_interval(hours => @Hours)) at time zone 'UTC')
            """
        )
    );

    internal static readonly Statement<MembershipOf, EndsRow> MembershipEnds = Statement<MembershipOf, EndsRow>.Of(
        "select ends_at from team.membership where team_id = @team and id = @Membership"
    );

    internal static readonly Statement<SecurityEvent, None> RecordSupportGranted = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'let in as support', @Detail)"
    );

    internal static readonly Statement<AccountId, Taken> OnSupportList = Statement<AccountId, Taken>.Of(
        "select exists (select from operator.support_person where user_id = @Id and removed_at is null) as is_taken"
    );

    internal static readonly Statement<NewSupportPerson, None> AddSupportPerson = Statement<NewSupportPerson, None>.Of(
        "insert into operator.support_person (id, user_id, name) values (@Id, @User, @Name)"
    );

    internal static readonly Statement<SupportPersonId, SupportPersonOfRow> HoldSupportPersonWhole = Statement<SupportPersonId, SupportPersonOfRow>.Of(
        "select user_id, name from operator.support_person where id = @Id and removed_at is null for update"
    );

    internal static readonly Statement<SupportPersonId, None> RemoveSupportPerson = Statement<SupportPersonId, None>.Of(
        "update operator.support_person set removed_at = now() where id = @Id and removed_at is null"
    );

    internal static readonly Statement<None, SupportListRow> SupportList = Statement<None, SupportListRow>.Of(
        """
        select s.id, s.name, s.added_at, s.removed_at, exists (select from account.user_account u where u.id = s.user_id) as has_account
        from operator.support_person s
        order by s.added_at, s.id
        """
    );

    internal static readonly MembershipWrite<MembershipGoneOf> EndSupportMembership = new(
        Statement<MembershipGoneOf, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and support_reason is not null
            """
        )
    );

    internal static readonly Statement<SecurityEvent, None> RecordSupportEnded = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'support ended', @Detail)"
    );

    internal static readonly Statement<TeamAt, RegisteredTeamRow> TeamInRegistry = Statement<TeamAt, RegisteredTeamRow>.Of(
        "select name, status, is_test from operator.team where id = @team"
    );

    internal static readonly Statement<TeamAt, RegisteredTeamRow> HoldTeamInRegistry = Statement<TeamAt, RegisteredTeamRow>.Of(
        "select name, status, is_test from operator.team where id = @team for share"
    );

    internal static readonly Statement<MemberAt, OperatorMembershipRow> OperatorMembershipOfAccountInTeam = Statement<MemberAt, OperatorMembershipRow>.Of(
        """
        select m.id, m.by_operator, m.ends_at is null or m.ends_at > now() as is_live
        from team.membership m
        where m.team_id = @team and m.user_id = @User
        for update
        """
    );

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

    // A break-glass: the support account let in as a viewer by the operator, never scoped, with the reason, ending
    // the hours given after the transaction's start by the database's arithmetic (`InsertSupportMembership`'s),
    // which the table's check holds to 72 hours. The trigger writes its audit row, "by the operator", with the
    // reason and the end.
    internal static readonly MembershipWrite<NewSupportMembership> InsertOperatorMembership = new(
        Statement<NewSupportMembership, None>.Of(
            """
            insert into team.membership (team_id, id, person_id, user_id, role, scoped, support_reason, by_operator, ends_at)
            values (@team, @Id, @Person, @User, 'viewer', false, @Reason, true, (now() at time zone 'UTC' + make_interval(hours => @Hours)) at time zone 'UTC')
            """
        )
    );

    internal static readonly Statement<SecurityEvent, None> RecordBreakGlassOpened = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'let in by the operator', @Detail)"
    );

    internal static readonly Statement<SecurityEvent, None> RecordBreakGlassTold = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'told of a break-glass', @Detail)"
    );

    internal static readonly MembershipWrite<MembershipGoneOf> EndOperatorMembership = new(
        Statement<MembershipGoneOf, None>.Of(
            """
            delete from team.membership
            where team_id = @team and id = @Membership and user_id = @User and by_operator
            """
        )
    );

    internal static readonly Statement<AccountId, Taken> AccountExists = Statement<AccountId, Taken>.Of(
        "select exists (select from account.user_account where id = @Id) as is_taken"
    );

    internal static readonly Statement<CredentialKey, CredentialOwner> AccountOfCredential = Statement<
        CredentialKey,
        CredentialOwner
    >.Of("select user_id from account.credential where credential_id = @CredentialId");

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

    internal static readonly Statement<TeamAt, RegistryHold> HoldRegistryRow = Statement<TeamAt, RegistryHold>.Of(
        "select name, status, coalesce(purge_after > now(), false) as is_restorable from operator.team where id = @team for update"
    );

    internal static readonly Statement<TeamAt, Taken> ShareRegistryRow = Statement<TeamAt, Taken>.Of(
        "select status = 'active' as is_taken from operator.team where id = @team for share"
    );

    internal static readonly Statement<MemberAt, RowId> HoldOwnerOfMarkedTeam = Statement<MemberAt, RowId>.Of(
        "select id from team.membership where team_id = @team and user_id = @User and role = 'owner' for share"
    );

    internal static readonly Statement<TeamAt, None> RestoreTeam = Statement<TeamAt, None>.Of(
        """
        update operator.team set status = 'active', deleted_at = null, purge_after = null, deleted_by = null
        where id = @team and status = 'deleted' and purge_after > now()
        """
    );

    internal static readonly Statement<TeamAt, None> PurgeTeamNow = Statement<TeamAt, None>.Of(
        "update operator.team set purge_after = now() where id = @team and status = 'deleted' and purge_after > now()"
    );

    internal static readonly Statement<SecurityEvent, None> RecordTeamRestored = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'team restored', @Detail)"
    );

    internal static readonly Statement<SecurityEvent, None> RecordTeamPurgeNow = Statement<SecurityEvent, None>.Of(
        "insert into account.user_security_event (id, user_id, kind, detail) values (@Id, @User, 'team to be purged', @Detail)"
    );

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

    internal static readonly Statement<None, ActionWaiting> TakeAction = Statement<None, ActionWaiting>.Of(
        """
        select a.id, a.kind, a.name, a.team_id, a.support_person_id, a.reason, a.hours, d.email, d.owner_name,
            clock_timestamp() - coalesce(a.iap_approved_at, a.approved_at) <= interval '1 hour' as is_fresh,
            exists (
                select from operator.operator_account o
                where o.id = a.operator_id and o.iap_subject is not null and o.removed_at is null
            ) as is_live,
            a.operator_id, a.session_id, a.approved_with, a.iap_approved_at is not null as is_iap_approval,
            a.asked_at, coalesce(a.iap_approved_at, a.approved_at) as approved_at
        from operator.operator_action a
        left join operator.operator_action_address d on d.action_id = a.id
        where (a.iap_approved_at is not null or a.approved_at is not null) and a.started_at is null
        order by coalesce(a.iap_approved_at, a.approved_at), a.id
        limit 1
        for update of a skip locked
        """
    );

    internal static readonly Statement<ActionStart, None> StartAction = Statement<ActionStart, None>.Of(
        "update operator.operator_action set execution = @Execution, started_at = clock_timestamp() where id = @Action and started_at is null"
    );

    internal static readonly Statement<ActionEnd, None> EndAction = Statement<ActionEnd, None>.Of(
        "update operator.operator_action set ended_at = clock_timestamp(), outcome = @Outcome where id = @Action and started_at is not null and ended_at is null"
    );

    internal static readonly Statement<ActionKey, None> ClearActionAddress = Statement<ActionKey, None>.Of(
        "delete from operator.operator_action_address where action_id = @Action"
    );
}

internal sealed record Address(string Email);

internal sealed record Taken(bool IsTaken);

internal sealed record RegistryRow(Guid Team, string Name, bool IsTest);

internal sealed record Anchor(Guid Team);

internal sealed record NewPerson(Guid Team, Guid Id, string Name);

internal sealed record NewInvitation(Guid Team, Guid Id, string Email, Guid Person, byte[] TokenHash, DateTimeOffset ExpiresAt);

internal sealed record OperatorAudit(Guid Team, Guid Id, string Action, Guid Target, string TargetKind, string Detail);

internal sealed record InvitationAt(Guid Team, byte[] TokenHash);

internal sealed record AcceptableInvitation(Guid Id, string Email, string Role, Guid PersonId, string PersonName, string TeamName, bool Scoped, bool HasConsent);

internal sealed record NewInvitationCeremony(Guid Team, Guid Id, string State, Guid Invitation, DateTimeOffset ExpiresAt);

internal sealed record CeremonyId(Guid Ceremony);

internal sealed record SpentInvitationCeremony(string Kind, string State, Guid TeamId, Guid InvitationId);

internal sealed record InvitationOf(Guid Team, Guid Invitation);

internal sealed record ClosedInvitation(string Email, string Role, Guid PersonId, bool Scoped, DateTime? GuardianConsentAt, Guid? InvitedBy);

internal sealed record NewAccount(Guid Team, Guid Id, string Email, DateOnly BirthDate, string Country);

internal sealed record AccountBornBy(Guid Id, DateOnly BornBy);

internal sealed record AccountAddress(Guid Id, string Email);

internal sealed record Joining(Guid Team, Guid User, Guid Person);

internal sealed record FirstPasskey(
    Guid Id,
    Guid User,
    byte[] CredentialId,
    byte[] PublicKey,
    long SignCount,
    bool IsBackupEligible,
    string[]? Transports
);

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

internal sealed record SecurityEvent(Guid Id, Guid User, string Detail);

internal sealed record AccountId(Guid Id);

internal sealed record CredentialKey(byte[] CredentialId);

internal sealed record CredentialOwner(Guid UserId);

internal sealed record PasskeyKey(Guid Account, byte[] CredentialId);

internal sealed record NewAssertion(Guid Id, string State, DateTimeOffset ExpiresAt);

internal sealed record SpentAssertion(string State);

internal sealed record PasskeyUse(Guid User, byte[] CredentialId, long SignCount);

internal sealed record PasskeyRow(Guid Id);

internal sealed record NewPass(Guid Id, Guid User, Guid? Team, byte[] PassHash, DateTime ExpiresAt);

internal sealed record PassAt(byte[] PassHash);

internal sealed record PassRow(Guid UserId, Guid? TeamId, bool IsOpen, DateTime CreatedAt, DateTime ExpiresAt);

internal sealed record MemberAt(Guid Team, Guid User);

/// <summary>A code to make.</summary>
internal sealed record NewCode(Guid Id, Guid User, Guid Team, byte[] CodeHash, byte[] Challenge, DateTimeOffset ExpiresAt, byte[]? ViewHash = null);

internal sealed record CodeAt(byte[] CodeHash);

/// <summary>A code as it was when it was used.</summary>
internal sealed record SpentCode(Guid UserId, Guid TeamId, byte[] PkceChallenge, byte[]? ViewHash, string? DeviceName, bool? ReadOnly, string Client);

internal sealed record NewClientCode(
    Guid Id, Guid User, Guid Team, byte[] CodeHash, byte[] Challenge, DateTimeOffset ExpiresAt, byte[] ViewHash, string Kind, string Name, bool ReadOnly
);

internal sealed record NewClientSignIn(
    Guid Id, Guid User, Guid Team, byte[] CredentialHash, DateTimeOffset ExpiresAt, byte[]? ViewHash, byte[]? ViewBindingHash, string Kind, string Name, bool ReadOnly
);

internal sealed record ClientEvent(Guid Id, Guid User, string Kind, string Detail);

/// <summary>Whose clients: an account's, or every one of a team. The other is null.</summary>
internal sealed record ClientsOf(Guid Team, Guid? User, Guid? InTeam);

internal sealed record ClientRow(Guid Id, Guid TeamId, string Kind, string DeviceName, bool ReadOnly, string? Person, DateTime CreatedAt, DateTime LastSeenAt);

internal sealed record ClientToEnd(Guid Id, Guid User, Guid? InTeam);

internal sealed record EndedClient(Guid UserId, Guid TeamId, string Kind, string DeviceName);

/// <summary>A sign-in to make.</summary>
internal sealed record NewSignIn(
    Guid Id, Guid User, Guid Team, byte[] CredentialHash, DateTimeOffset ExpiresAt, byte[]? ViewHash = null, byte[]? ViewBindingHash = null
);

internal sealed record ViewAt(byte[] ViewHash, byte[] BindingHash, byte[]? Client = null);

internal sealed record ViewSessionRow(Guid UserId, Guid TeamId, string TeamName);

internal sealed record SignInId(Guid SignIn);

internal sealed record TokenAt(byte[] CredentialHash);

internal sealed record EndedSignIn(Guid Id, Guid UserId, Guid TeamId, string Kind);

internal sealed record SignInEnded(Guid Id, string Kind);

internal sealed record AccountRow(Guid Id);

internal sealed record UserRow(Guid UserId);

internal sealed record RowId(Guid Id);

internal sealed record Counted(long Count);

internal sealed record RecoveriesOf(Guid User, DateTimeOffset Since);

internal sealed record Since(DateTimeOffset From);

internal sealed record NewRecovery(Guid Id, Guid User, byte[] TokenHash, DateTimeOffset ExpiresAt);

internal sealed record RecoveryAt(byte[] TokenHash);

internal sealed record UsableRecovery(Guid Id, Guid UserId, string Email);

internal sealed record NewRecoveryCeremony(Guid Id, string State, Guid Recovery, DateTimeOffset ExpiresAt);

internal sealed record SpentRecoveryCeremony(string State, Guid RecoveryId);

internal sealed record RecoveryOf(Guid Id, Guid User);

internal sealed record RecoveryAudit(Guid Team, Guid Id, Guid User, Guid Membership);

internal sealed record AddressRow(string Email, bool IsTest);

internal sealed record EventsOf(Guid User, Guid? Before, int Most);

internal sealed record EventRow(Guid Id, string Kind, DateTime At, string? Detail);

internal sealed record AddressChangesOf(Guid User, DateTimeOffset Since);

internal sealed record NewAddressChange(Guid Id, Guid User, string NewEmail, byte[] TokenHash, DateTimeOffset ExpiresAt);

internal sealed record NewEndedAddressChange(Guid Id, Guid User, byte[] TokenHash, DateTimeOffset ExpiresAt);

internal sealed record AddressChangeOf(Guid Id, Guid User);

internal sealed record AddressChangeAt(byte[] TokenHash);

internal sealed record UsableAddressChange(Guid Id, Guid UserId, string NewEmail, DateTime CreatedAt);

internal sealed record NewAddress(Guid Id, string Email);

internal sealed record AddressAudit(Guid Team, Guid Id, Guid User, Guid Membership, string Detail);

internal sealed record TeamAt(Guid Team);

internal sealed record AuditPageAt(Guid Team, Guid User, Guid? Before);

internal sealed record AuditEntryRow(Guid Id, DateTime At, string ActorKind, string? ActorName, string Action, string? TargetName, string? Detail);

internal sealed record AuditNamesAt(Guid Team, Guid User, Guid[] Ids);

internal sealed record AuditNameRow(Guid Id, string Kind, string Name);

internal sealed record ActingMemberRow(Guid Id, Guid PersonId, string Role, bool Scoped);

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

internal sealed record InvitationsBy(Guid Team, Guid Person);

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

internal sealed record InvitationToRevokeRow(string Role, Guid? InvitedBy);

internal sealed record RevocationAudit(Guid Team, Guid Id, Guid Person, Guid Invitation, string Detail);

internal sealed record MembershipOf(Guid Team, Guid Membership);

internal sealed record TargetRow(Guid UserId, Guid PersonId, string Role, bool ByOperator, string TeamName);

internal sealed record MembershipGone(Guid Team, Guid Membership, Guid User, string Role);

internal sealed record AccountInTeam(Guid Team, Guid User);

internal sealed record MemberInvitations(Guid Team, Guid Person, Guid User);

internal sealed record RevokedInvitation(Guid Id, string Role);

internal sealed record TargetMemberRow(Guid Id, Guid UserId, Guid PersonId, string Role, bool Scoped, bool IsSupport, string TeamName);

internal sealed record InvitationsMadeBy(Guid Team, Guid Person, string[] Kept);

internal sealed record RoleChange(Guid Team, Guid Id, Guid User, string Role, string ActorRole);

internal sealed record TeamSince(Guid Team, DateTimeOffset From);

internal sealed record AddressInTeam(Guid Team, string Email);

internal sealed record PendingToAddressRow(Guid Id, string Role, Guid? InvitedBy, Guid? PersonId);

internal sealed record PersonOf(Guid Team, Guid Person);

internal sealed record PersonNameRow(string Name);

internal sealed record InvitablePersonRow(Guid Id, string Name);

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

internal sealed record InvitationAudit(Guid Team, Guid Id, Guid Person, Guid Invitation, string Detail);

internal sealed record NamesRow(string TeamName, string PersonName);

internal sealed record AccountRevocationAudit(Guid Team, Guid Id, Guid User, Guid Invitation, string Detail);

internal sealed record UploadDeviceRow(Guid Id, string Name, DateTime CreatedAt, DateTime LastSeenAt);

internal sealed record NewUploadDevice(Guid Team, Guid Id, Guid Membership, byte[] TokenHash, string Name);

internal sealed record UploadDeviceAt(Guid Team, Guid Id);

internal sealed record PersonAudit(Guid Team, Guid Id, Guid Person, Guid Target, string TargetKind, string Action, string Detail);

internal sealed record PassFreshness(byte[] PassHash, int LeftSeconds)
{
    public static PassFreshness Of(byte[] pass) => new(pass, (int)(PassTimes.Lifetime - PassTimes.FreshFor).TotalSeconds);
}

internal sealed record OwnerChange(Guid Team, Guid Id, Guid User);

internal sealed record HeirOfAge(Guid Team, Guid Id, Guid User, DateOnly BornBy);

internal sealed record SupportPersonId(Guid Id);

internal sealed record SupportPersonOf(Guid Id, Guid User);

internal sealed record SupportPersonRow(Guid Id, string Name);

internal sealed record ListedSupportPerson(Guid UserId, string Name, bool IsTest);

internal sealed record SupportPersonOfRow(Guid UserId, string Name);

internal sealed record SupportListRow(Guid Id, string Name, DateTime AddedAt, DateTime? RemovedAt, bool HasAccount);

internal sealed record NewSupportPerson(Guid Id, Guid User, string Name);

internal sealed record AccountMembershipRow(Guid Id, bool IsEndedSupport);

internal sealed record SupportPersonAt(Guid Team, Guid SupportPerson);

internal sealed record TeamPersonRow(Guid Id);

internal sealed record NewSupportTeamPerson(Guid Team, Guid Id, string Name, Guid SupportPerson);

internal sealed record MembershipGoneOf(Guid Team, Guid Membership, Guid User);

internal sealed record NewSupportMembership(Guid Team, Guid Id, Guid Person, Guid User, string Reason, int Hours);

internal sealed record EndsRow(DateTime? EndsAt);

internal sealed record CeremonyOf(Guid Ceremony, Guid User);

internal sealed record NewPasskeyCeremony(Guid Id, string State, Guid User, DateTimeOffset ExpiresAt);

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

internal sealed record PlaceRow(short Place);

internal sealed record PasskeyName(Guid User, Guid Passkey, string Label);

internal sealed record PasskeyOf(Guid User, Guid Passkey);

internal sealed record PasskeyListed(Guid Id, string? Label, DateTime CreatedAt, DateTime? LastUsedAt);

internal sealed record RegisteredTeamRow(string Name, string Status, bool IsTest);

internal sealed record OperatorMembershipRow(Guid Id, bool ByOperator, bool IsLive);

internal sealed record NoticeRecipientRow(Guid UserId, string Email);

internal sealed record RegistryHold(string Name, string Status, bool IsRestorable);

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
    Guid SessionId,
    Guid? ApprovedWith,
    bool IsIapApproval,
    DateTime AskedAt,
    DateTime ApprovedAt
);

internal sealed record ActionStart(Guid Action, string Execution);

internal sealed record ActionEnd(Guid Action, string Outcome);

internal sealed record ActionKey(Guid Action);
