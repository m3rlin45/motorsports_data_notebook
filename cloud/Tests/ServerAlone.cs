using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

internal enum Sender
{
    Server,

    SignIn,

    /// <summary>The job runner: its login and role, in a transaction of <see cref="MainDatabase.InTransactionAsync{T}"/>, as <see cref="SystemDatabase"/> takes one.</summary>
    System,

    // The master tool: its login and role, in a transaction of `MainDatabase.InTransactionAsync{T}`, as
    // `MasterDatabase` takes one; held to its operator (`TwoTeams.OtherOf`).
    Master,
}

internal sealed record OperatorSide(
    string Name,
    string Subject,
    Guid Account,
    Guid Session,
    byte[] SessionHash,
    byte[] ConfirmationHash,
    Guid Action,
    Guid Waiting,
    Guid Running
)
{
    public static OperatorSide Of(string name, string subject) =>
        new(name, subject, Guid.CreateVersion7(), Guid.CreateVersion7(), World.MadeUp(), World.MadeUp(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

    public string TeamName => $"Team of {Name}";

    /// <summary>The address of that team's owner, and of the account the started action puts on the support list.</summary>
    public string Address => $"{Name.Replace(' ', '-')}@operators.example";
}

// One side of the planted world (`TwoTeams`): a team, its owner's account with what a way in rests on, and an
// account that is no member. Each side's rows in the team tables have the ids of the other side's (the keys are
// `(team_id, id)`, so ids can be shared) and other contents: a name, an address, a role. Rows outside the team
// tables have ids of their own.
internal sealed record Side(
    string Name,
    Guid Team,
    Guid Owner,
    Guid Joiner,
    string InvitedRole,
    Guid SignIn,
    byte[] SignInHash,
    Guid Credential,
    byte[] CredentialId,
    byte[] PublicKey,
    Guid AccountPass,
    byte[] AccountPassHash,
    Guid TeamPass,
    byte[] TeamPassHash,
    Guid Code,
    byte[] CodeHash,
    byte[] Challenge,
    Guid Registration,
    Guid Assertion,
    Guid RecoveryCeremony,
    Guid Event,
    Guid Recovery,
    byte[] RecoveryHash,
    Guid AddressChange,
    byte[] AddressChangeHash,
    Guid NewPasskeyCeremony
)
{
    public byte[] ViewHash { get; } = World.MadeUp();

    public byte[] ViewBindingHash { get; } = World.MadeUp();

    /// <summary>The owner's address.</summary>
    public string OwnerAddress => $"owner@{Name}.example";

    public string InvitedAddress => $"invited@{Name}.example";

    public static Side Of(string name, string invitedRole) =>
        new(
            name,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            invitedRole,
            Guid.CreateVersion7(),
            World.MadeUp(),
            Guid.CreateVersion7(),
            RandomNumberGenerator.GetBytes(16),
            RandomNumberGenerator.GetBytes(77),
            Guid.CreateVersion7(),
            World.MadeUp(),
            Guid.CreateVersion7(),
            World.MadeUp(),
            Guid.CreateVersion7(),
            World.MadeUp(),
            World.MadeUp(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            World.MadeUp(),
            Guid.CreateVersion7(),
            World.MadeUp(),
            Guid.CreateVersion7()
        );
}

internal sealed record TwoTeams(
    Side A,
    Side B,
    Guid First,
    Guid Second,
    Guid OwnerPerson,
    Guid InvitedPerson,
    Guid FirstPerson,
    Guid SecondPerson,
    Guid FormerPerson,
    Guid OwnerMembership,
    Guid FirstMembership,
    Guid SecondMembership,
    Guid Invitation,
    byte[] InvitationHash,
    Guid Audit,
    DateTime When,
    Guid SupportAccount,
    Guid SupportPerson,
    Guid SupportTeamPerson,
    Guid SupportMembership,
    Guid SupportEndedPerson,
    OperatorSide OperatorOne,
    OperatorSide OperatorTwo
)
{
    public DateTime Later => When.AddHours(1);

    public DateTime DayBefore => When.AddDays(-1);

    public Guid Upload { get; } = Guid.CreateVersion7();
    public Guid ExpiredUpload { get; } = Guid.CreateVersion7();
    public Guid StoredUpload { get; } = Guid.CreateVersion7();
    public Guid DeletedUpload { get; } = Guid.CreateVersion7();
    public static string StoredHash => new('e', 64);
    public static string DeletedHash => new('f', 64);
    public Guid PurgedUpload { get; } = Guid.CreateVersion7();
    public static string PurgedHash => new('d', 64);
    public static string OtherPurgedHash => new('9', 64);
    public Guid Device { get; } = Guid.CreateVersion7();
    public Guid DeviceUpload { get; } = Guid.CreateVersion7();
    public static string DeviceUploadHash => new('c', 64);
    public static string RawHash => new('a', 64);
    public static string ExpiredHash => new('b', 64);

    public static TwoTeams New() =>
        new(
            Side.Of("alpha", "driver"),
            Side.Of("bravo", "engineer"),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            World.MadeUp(),
            Guid.CreateVersion7(),
            // To the second, so that what the database gives back is what was written.
            new DateTime(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            OperatorSide.Of("Operator one", "accounts.google.com:10001"),
            OperatorSide.Of("Operator two", "accounts.google.com:10002")
        );

    // Every row of the tables of `account`, `operator` and `team` taken away, and the world written again, in one
    // transaction: what each run of a statement starts from.
    public async Task PlantAsync(NpgsqlDataSource superuser, Tables tables, CancellationToken cancel)
    {
        await using var connection = await superuser.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await connection.RunAsync($"truncate {string.Join(", ", tables.All.Select(table => table.Name))}", cancel);
        await connection.RunAsync(
            "insert into account.user_account (id, email, birth_date, country) values (@first, 'first@members.example', date '1990-01-01', 'JP'), (@second, 'second@members.example', null, null)",
            cancel,
            ("first", First),
            ("second", Second)
        );

        await connection.RunAsync(
            """
            insert into account.user_account (id, email, email_verified_at) values (@account, 'support@members.example', @when);
            insert into operator.support_person (id, user_id, name, added_at) values (@person, @account, 'Support of the list', @when);
            """,
            cancel,
            ("account", SupportAccount),
            ("person", SupportPerson),
            ("when", When)
        );
        foreach (var side in new[] { A, B })
        {
            await connection.RunAsync(
                """
                insert into operator.team (id, name) values (@team, @name);
                insert into team.team (team_id) values (@team);
                insert into team.person (team_id, id, name) values
                    (@team, @ownerPerson, 'Owner of ' || @name),
                    (@team, @invitedPerson, 'Invited to ' || @name),
                    (@team, @firstPerson, 'First member of ' || @name),
                    (@team, @secondPerson, 'Second member of ' || @name),
                    (@team, @formerPerson, 'Former member of ' || @name);
                insert into team.person (team_id, id, name, support_person_id) values
                    (@team, @supportTeamPerson, 'Inferno Racing support (Support of the list)', @supportPerson),
                    (@team, @supportEndedPerson, 'Inferno Racing support (earlier)', null);
                insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state)
                values (@team, @upload, @rawHash, 100, @name || '.xrk', @ownerPerson, @when, @when + interval '24 hours', 'uploading'),
                       (@team, @expiredUpload, @expiredHash, 200, @name || '.xrz', @ownerPerson, @when - interval '25 hours', @when - interval '1 hour', 'uploading');
                insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at, deleted_at)
                values (@team, @storedUpload, @storedHash, 10, @name || '-stored.xrk', @ownerPerson, @when, @when + interval '24 hours', 'stored', @when, null),
                       (@team, @deletedUpload, @deletedHash, 10, @name || '-deleted.xrk', @ownerPerson, @when, @when + interval '24 hours', 'stored', @when, @when);
                update team.raw_file set import_state = 'failed', import_reason = 'stopped', import_at = @when where team_id = @team and id = @storedUpload;
                insert into team.raw_purge (team_id, id, sha256) values (@team, @purgedUpload, @purgedHash);
                insert into team.recording (team_id, id, fingerprint, clock_source, duration_ms, samples) values (@team, @storedUpload, @storedHash, 'gps', 1000, 10);
                insert into team.recording_source (team_id, id, raw_file_id, ord, recording_id) values (@team, @storedUpload, @storedUpload, 0, @storedUpload);
                insert into account.user_account (id, email, email_verified_at, birth_date, country) values
                    (@owner, 'owner@' || @name || '.example', @when, date '1985-07-21', 'JP'),
                    (@joiner, 'joiner@' || @name || '.example', @when, null, null);
                insert into team.membership (team_id, id, person_id, user_id, role) values
                    (@team, @ownerMembership, @ownerPerson, @owner, 'owner'),
                    (@team, @firstMembership, @firstPerson, @first, 'driver'),
                    (@team, @secondMembership, @secondPerson, @second, 'viewer');
                insert into team.car (team_id, id, name, manufacturer, model, model_year, chassis_number, retired_at, deleted_at, row_version) values (@team, @upload, 'Car', null, null, null, null, null, null, 1);
                insert into team.event (team_id, id, name, kind, time_zone, starts_on, ends_on, deleted_at, row_version) values (@team, @upload, 'Meeting', 'practice', 'Asia/Tokyo', '2026-01-01', '2026-01-02', null, 1);
                insert into team.session (team_id, id, event_id, name, kind, ord, venue_day, track_condition, planned_start, planned_end, actual_start, actual_end, deleted_at, row_version) values (@team, @upload, @upload, 'Session', 'practice', 1, null, null, null, null, null, null, null, 1);
                insert into team.stint (team_id, id, session_id, ord, state, car_id, driver_id, planned_start, planned_end, pit_out_at, pit_in_at, track_condition, deleted_at, row_version) values (@team, @upload, @upload, 1, 'planned', @upload, @ownerPerson, null, null, null, null, null, null, 1);
                insert into team.setup_template (team_id, id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, 'x', 1, 'x', 'x', null, null, null, 1);
                insert into team.setup_field (team_id, id, template_id, key, label_en, section, display_order, field_position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, @upload, 'x', 'x', 'x', 1, 'x', 'x', 'x', 'x', 'x', 'x', 1, 1, 1, '{}', '{}', null, null, null, 1);
                insert into team.measurement_template (team_id, id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, 'x', 1, 'x', 'x', null, null, null, 1);
                insert into team.measurement_field (team_id, id, template_id, key, label_en, section, display_order, field_position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, @upload, 'x', 'x', 'x', 1, 'x', 'x', 'x', 'x', 'x', 'x', 1, 1, 1, '{}', '{}', null, null, null, 1);
                insert into team.setup_version (team_id, id, car_id, template_id, recorded_at, author_id, label, forked_from_id, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, @upload, @upload, @when, null, 'x', null, null, null, null, 1);
                insert into team.setup_value (team_id, id, template_id, setup_version_id, field_id, field_position, number_value, text_value, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, @upload, @upload, @upload, 'x', 1, null, null, null, null, 1);
                update team.stint set setup_version_id = @upload where team_id = @team and id = @upload;
                insert into team.note (team_id, id, event_id, session_id, stint_id, car_id, setup_version_id, body, author_id, recorded_at, deleted_at, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, null, null, @upload, null, null, 'x', null, @when, null, null, null, null, 1);
                insert into team.measurement_group (team_id, id, template_id, stint_id, session_id, measured_at, phase, author_id, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, @upload, @upload, null, @when, 'x', null, null, null, null, 1);
                insert into team.measurement (team_id, id, group_id, template_id, field_id, field_position, value, unit, supersedes_id, client_at, client_clock_offset_ms, entered_by, row_version)
                    values (@team, @upload, @upload, @upload, @upload, 'x', 1, 'x', null, null, null, null, 1);

                insert into team.race_receipt(team_id,id,membership_id,subject,kind,digest,status,data_version)
                    values (@team,@purgedUpload,@ownerMembership,@expiredUpload,'car','','purged',1);
                insert into team.logger (team_id, id, serial, entered_by) values (@team, @upload, 'x', null);
                insert into team.channel_profile (team_id, id, name, entered_by) values (@team, @upload, 'x', null);
                insert into team.channel_profile_version (team_id, id, profile_id, revision, entered_by) values (@team, @upload, @upload, 1, null);
                insert into team.channel_preference (team_id, id, version_id, standard, source_name, unit, entered_by) values (@team, @upload, @upload, 'x', 'x', 'x', null);
                insert into team.car_profile (team_id, id, car_id, profile_id, revision, entered_by) values (@team, @upload, @upload, null, 1, null);
                insert into team.recording_mapping (team_id, id, recording_id, version_id, revision, entered_by) values (@team, @upload, @storedUpload, null, 1, null);
                insert into team.recording_channel_override (team_id, id, recording_id, standard, raw_name, revision, entered_by) values (@team, @upload, @storedUpload, 'x', 'x', 1, null);
                insert into team.recording_clock_correction (team_id, id, recording_id, offset_ms, revision, explanation, entered_by, received_at) values (@team, @upload, @storedUpload, 1, 1, 'x', null, @when);
                insert into team.stint_logger (team_id, id, stint_id, car_id, logger_id, revision, entered_by) values (@team, @upload, @upload, @upload, @upload, 1, null);
                insert into team.pit_period (team_id, id, period_key, entered_by) values (@team, @upload, 'x', null);
                insert into team.pit_fragment (team_id, id, period_id, recording_id, revision, start_ms, end_ms, entered_by) values (@team, @upload, @upload, @storedUpload, 1, 0, 1, null);
                insert into team.pit_review (team_id, id, period_id, revision, decision, stint_id, car_id, logger_id, reviewed_set, explanation, entered_by) values (@team, @upload, @upload, 1, 'held', null, null, null, 'x', 'x', null);
                insert into team.pit_review (team_id, id, period_id, revision, decision, stint_id, car_id, logger_id, reviewed_set, explanation, entered_by) values (@team, @storedUpload, @upload, 2, 'held', null, null, null, 'x', 'x', null);
                insert into team.pit_approval (team_id, id, review_id, fragment_id, clock_revision, entered_by) values (@team, @upload, @upload, @upload, 1, null);
                insert into team.entered_stamp (team_id, id, kind, row_key, data_version) values (@team, @upload, 'car', repeat('a',64), 1);
                insert into team.race_scope (team_id,id,member_id,car_id) values (@team,@upload,@firstMembership,@upload);
                insert into team.race_receipt (team_id,id,membership_id,author,subject,kind,digest,data_version)
                    values (@team,@upload,@ownerMembership,@ownerPerson,@upload,'car',@name,1);
                insert into team.device (team_id, id, membership_id, name, token_hash, created_at, last_seen_at)
                values (@team, @device, @ownerMembership, 'Uploader of ' || @name, @deviceHash, @when, @when);
                insert into team.device_upload (team_id, id, device_id, sha256, size, name, modified_ms, created_at, expires_at, state)
                values (@team, @deviceUpload, @device, @deviceUploadHash, 25, @name || '-device.xrk', 0, @when, @when + interval '24 hours', 'uploading');
                insert into team.membership (team_id, id, person_id, user_id, role, created_at, support_reason, by_operator, ends_at)
                values (@team, @supportMembership, @supportEndedPerson, @supportAccount, 'viewer', @when - interval '2 days',
                    'Looking at ' || @name || '''s lap times', true, @when - interval '1 day');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @invitation, 'invited@' || @name || '.example', @invitedRole, @invitedPerson, @ownerPerson, @invitationHash, @later);
                -- The trigger's entries for the memberships planted go: the log holds the one entry
                -- the samples know (ServerAloneSamples/AuditLogSamples.cs).
                delete from team.audit_outbox where team_id = @team;
                insert into team.audit_outbox (team_id, id, at, actor_kind, action, detail) values (@team, @audit, @when, 'operator', 'team made', @name);
                insert into account.credential (id, user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports, created_at)
                values (@credential, @owner, 1, @credentialId, @publicKey, 5, true, '{internal}', @when);
                insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at, view_hash, view_binding_hash)
                values (@signIn, @owner, @team, 'browser', @signInHash, @later, @viewHash, @viewBindingHash);
                insert into account.sign_in (id, user_id, team_id, kind, device_name, read_only, credential_hash, created_at, expires_at)
                values (@registration, @first, @team, 'cli', 'Client of ' || @name, true, @recoveryHash, @when, @later);
                insert into account.auth_code (user_id, team_id, client, device_name, read_only, code_hash, pkce_challenge, expires_at, view_hash)
                values (@first, @team, 'cli', 'Client of ' || @name, true, @addressChangeHash, @challenge, now() + interval '10 minutes', @viewHash);
                insert into account.sign_in_use (sign_in_id, last_seen_at) values (@signIn, @when), (@registration, @when);
                insert into account.page_pass (id, user_id, team_id, pass_hash, created_at, expires_at) values
                    (@accountPass, @owner, null, @accountPassHash, @when, @later),
                    (@teamPass, @owner, @team, @teamPassHash, @when, @later);
                insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at, view_hash)
                values (@code, @owner, @team, 'web', @codeHash, @challenge, @later, @viewHash);
                insert into account.recovery (id, user_id, token_hash, expires_at) values (@recovery, @owner, @recoveryHash, @later);
                insert into account.webauthn_ceremony (id, kind, state, team_id, invitation_id, recovery_id, user_id, expires_at) values
                    (@registration, 'registration', 'registration of ' || @name, @team, @invitation, null, null, @later),
                    (@assertion, 'authentication', 'assertion of ' || @name, null, null, null, null, @later),
                    (@recoveryCeremony, 'recovery', 'recovery of ' || @name, null, null, @recovery, null, @later),
                    (@newPasskeyCeremony, 'new passkey', 'new passkey of ' || @name, null, null, null, @owner, @later);
                insert into account.user_security_event (id, user_id, kind, at, detail) values (@event, @owner, 'enrolled', @when, @name);
                insert into account.user_security_event (user_id, kind, at, detail) values (@joiner, 'told of a break-glass', @when, @name);
                insert into account.address_change (id, user_id, new_email, token_hash, created_at, expires_at)
                values (@addressChange, @owner, 'new@' || @name || '.example', @addressChangeHash, @when, @later);
                """,
                cancel,
                ("team", side.Team),
                ("upload", Upload),
                ("expiredUpload", ExpiredUpload),
                ("storedUpload", StoredUpload),
                ("deletedUpload", DeletedUpload),
                ("storedHash", StoredHash),
                ("deletedHash", DeletedHash),
                ("purgedHash", PurgedHash),
                ("purgedUpload", PurgedUpload),
                ("device", Device),
                ("deviceHash", side.SignInHash),
                ("deviceUpload", DeviceUpload),
                ("deviceUploadHash", DeviceUploadHash),
                ("rawHash", RawHash),
                ("expiredHash", ExpiredHash),
                ("name", side.Name),
                ("owner", side.Owner),
                ("joiner", side.Joiner),
                ("first", First),
                ("second", Second),
                ("ownerPerson", OwnerPerson),
                ("invitedPerson", InvitedPerson),
                ("firstPerson", FirstPerson),
                ("secondPerson", SecondPerson),
                ("formerPerson", FormerPerson),
                ("supportTeamPerson", SupportTeamPerson),
                ("supportPerson", SupportPerson),
                ("supportAccount", SupportAccount),
                ("supportMembership", SupportMembership),
                ("supportEndedPerson", SupportEndedPerson),
                ("ownerMembership", OwnerMembership),
                ("firstMembership", FirstMembership),
                ("secondMembership", SecondMembership),
                ("invitation", Invitation),
                ("invitationHash", InvitationHash),
                ("invitedRole", side.InvitedRole),
                ("audit", Audit),
                ("credential", side.Credential),
                ("credentialId", side.CredentialId),
                ("publicKey", side.PublicKey),
                ("signIn", side.SignIn),
                ("signInHash", side.SignInHash),
                ("viewHash", side.ViewHash),
                ("viewBindingHash", side.ViewBindingHash),
                ("accountPass", side.AccountPass),
                ("accountPassHash", side.AccountPassHash),
                ("teamPass", side.TeamPass),
                ("teamPassHash", side.TeamPassHash),
                ("code", side.Code),
                ("codeHash", side.CodeHash),
                ("challenge", side.Challenge),
                ("recovery", side.Recovery),
                ("recoveryHash", side.RecoveryHash),
                ("registration", side.Registration),
                ("assertion", side.Assertion),
                ("recoveryCeremony", side.RecoveryCeremony),
                ("newPasskeyCeremony", side.NewPasskeyCeremony),
                ("event", side.Event),
                ("addressChange", side.AddressChange),
                ("addressChangeHash", side.AddressChangeHash),
                ("when", When),
                ("later", Later)
            );
        }

        await connection.RunAsync("insert into team.raw_purge (team_id, sha256) values (@team, @digest)", cancel,
            ("team", B.Team), ("digest", OtherPurgedHash));

        foreach (var side in new[] { OperatorOne, OperatorTwo })
        {
            await connection.RunAsync(
                """
                insert into operator.operator_account (id, name, iap_subject, created_at) values (@account, @name, @subject, @when);
                insert into operator.operator_session (id, operator_id, token_hash, created_at, expires_at, is_iap)
                values (@session, @account, @sessionHash, now(), now() + interval '10 minutes', true);
                insert into operator.operator_action (id, operator_id, session_id, kind, name, state, asked_at, confirmation_hash)
                values (@action, @account, @session, 'make team', @teamName, '', @later - interval '5 minutes', @confirmationHash);
                insert into operator.operator_action
                    (id, operator_id, session_id, kind, support_person_id, state, asked_at, iap_approved_at, confirmation_hash)
                values (@waiting, @account, @session, 'support person remove', @supportPerson, '',
                    @when - interval '1 minute', @when + make_interval(secs => @order), @confirmationHash);
                insert into operator.operator_action
                    (id, operator_id, session_id, kind, name, state, asked_at, iap_approved_at, confirmation_hash, execution, started_at)
                values (@running, @account, @session, 'support person add', 'Support of ' || @name, '',
                    @when - interval '3 minutes', @when - interval '2 minutes', @confirmationHash, 'planted execution', @when - interval '1 minute');
                insert into operator.operator_action_address (action_id, email, owner_name)
                values (@action, @address, 'Owner of the team'), (@running, @address, null);
                """,
                cancel,
                ("account", side.Account),
                ("name", side.Name),
                ("when", When),
                ("subject", side.Subject),
                ("session", side.Session),
                ("sessionHash", side.SessionHash),
                ("confirmationHash", side.ConfirmationHash),
                ("action", side.Action),
                ("waiting", side.Waiting),
                ("running", side.Running),
                ("teamName", side.TeamName),
                ("address", side.Address),
                ("supportPerson", SupportPerson),
                ("later", Later),
                // The first operator's approval the older: the command takes it first.
                ("order", side == OperatorOne ? 0 : 1)
            );
        }

        // The second account's person is removed in A and not in B: a membership asked of A that
        // found its person by id alone would find B's twin, who is not removed.
        await connection.RunAsync(
            "update team.person set removed_at = @when where team_id = @team and id = @person",
            cancel,
            ("when", When),
            ("team", A.Team),
            ("person", SecondPerson)
        );
        await transaction.CommitAsync(cancel);
    }

    public OtherSide OtherOf(bool crossesTeams, Sender sender) =>
        sender == Sender.Master ? new OtherSide(null, [OperatorTwo.Account])
        : crossesTeams ? new OtherSide(null, [Second])
        : new OtherSide(B.Team, [B.Team, B.Owner, B.Joiner]);
}

internal sealed record OtherSide(Guid? Team, Guid[] Seeds)
{
    public HashSet<Row> Of(IReadOnlyCollection<Row> rows)
    {
        var ids = Seeds.Select(seed => seed.ToString("D")).ToHashSet(StringComparer.Ordinal);
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var row in rows.Where(row => !row.InTeam && row.Names(ids)))
            {
                grew |= row.Values.TryGetValue("id", out var id) && id is not null && ids.Add(id);
            }
        }

        var team = Team?.ToString("D");
        return [.. rows.Where(row => (row.InTeam && team is not null && row.Values.GetValueOrDefault("team_id") == team) || row.Names(ids))];
    }
}

internal sealed record Table(string Name, bool InTeam, string[] Key);

internal sealed record Tables(IReadOnlyList<Table> All)
{
    public static async Task<Tables> ReadAsync(NpgsqlDataSource superuser, CancellationToken cancel)
    {
        var all = new List<Table>();
        await using var command = superuser.CreateCommand(
            $"""
            select format('%I.%I', n.nspname, c.relname), n.nspname = '{Roles.TeamSchema}',
                coalesce((
                    select array_agg(a.attname::text order by k.ord)
                    from pg_catalog.pg_index i
                    cross join lateral unnest(i.indkey::int2[]) with ordinality as k (attnum, ord)
                    join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum = k.attnum
                    where i.indrelid = c.oid and i.indisprimary
                ), '{"{}"}')
            from pg_catalog.pg_class c
            join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('{Roles.AccountSchema}', '{Roles.OperatorSchema}', '{Roles.TeamSchema}') and c.relkind in ('r', 'p')
            order by 1
            """
        );
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            all.Add(new Table(reader.GetString(0), reader.GetBoolean(1), reader.GetFieldValue<string[]>(2)));
        }

        return new Tables(all);
    }

    public IEnumerable<Table> Team => All.Where(table => table.InTeam);

    public async Task<IReadOnlyList<Row>> RowsAsync(NpgsqlDataSource superuser, CancellationToken cancel)
    {
        var rows = new List<Row>();
        await using var command = superuser.CreateCommand(
            string.Join("\nunion all\n", All.Select((table, index) => $"select {index}, to_jsonb(t)::text from {table.Name} t"))
        );
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            rows.Add(Row.Of(All[reader.GetInt32(0)], reader.GetString(1)));
        }

        return rows;
    }
}

internal sealed record Row(string Table, bool InTeam, string Key, string Text, IReadOnlyDictionary<string, string?> Values)
{
    public static Row Of(Table table, string text)
    {
        using var json = JsonDocument.Parse(text);
        var values = json.RootElement.EnumerateObject()
            .ToDictionary(column => column.Name, column => column.Value.ValueKind == JsonValueKind.String ? column.Value.GetString() : null, StringComparer.Ordinal);
        var key = table.Key.Length == 0 ? text : string.Join(", ", table.Key.Select(column => json.RootElement.GetProperty(column).GetRawText()));
        return new Row(table.Name, table.InTeam, key, text, values);
    }

    public bool Names(IReadOnlySet<string> ids) => Values.Values.Any(value => value is not null && ids.Contains(value));

    public override string ToString() => $"{Table} {Text}";

    public bool Equals(Row? other) => other is not null && Table == other.Table && Text == other.Text;

    public override int GetHashCode() => HashCode.Combine(Table, Text);
}

internal sealed record Answered(IReadOnlyList<string> Rows, IReadOnlyList<string> Values, int? Written)
{
    public string Shown => Written is { } written ? $"{written} row(s) written" : $"[{string.Join("; ", Rows.Order(StringComparer.Ordinal))}]";

    // Whether it reached a row: wrote one, or answered one that holds something. A row of nothing but false, zero
    // or null (an `exists` that found nothing, a count of none) reaches none.
    public bool Reached => Written > 0 || Rows.Count > 0 && Values.Any(value => value is not ("false" or "0" or "null"));

    public static Answered OfRows<TRow>(IEnumerable<TRow> rows)
    {
        var printed = rows.Select(row => Printed(row!)).ToList();
        return new Answered([.. printed.Select(row => string.Join(", ", row.Select(pair => $"{pair.Name}={pair.Value}")))], [.. printed.SelectMany(row => row.Select(pair => pair.Value))], null);
    }

    public static Answered OfWritten(int written) => new([], [], written);

    private static List<(string Name, string Value)> Printed(object row) =>
        [
            .. row.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
                .Select(property => (property.Name, Value(property.GetValue(row)))),
        ];

    private static string Value(object? value) =>
        value switch
        {
            null => "null",
            byte[] bytes => $"\\x{Convert.ToHexStringLower(bytes)}",
            string[] texts => $"{{{string.Join(",", texts)}}}",
            Guid id => id.ToString("D"),
            bool flag => flag ? "true" : "false",
            DateTime moment => moment.ToString("O", CultureInfo.InvariantCulture),
            IFormattable other => other.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "null",
        };
}

// The services' ways to the database, one pool of one connection each, as a run sends a statement; and the
// superuser, for what a sample must find before its statement is sent.
internal sealed class Senders(
    MainDatabase server,
    MainDatabase signIn,
    MainDatabase system,
    MainDatabase master,
    NpgsqlDataSource superuser,
    byte[] hash,
    CancellationToken cancel
)
{
    public async Task<T> AsServerAsync<T>(Func<TeamRequest, Task<T>> work) =>
        await new TeamDatabase(server).InRequestAsync(hash, Permissions.SessionRead, work, cancel) switch
        {
            Entry<T>.Admitted admitted => admitted.Answer,
            _ => throw new InvalidOperationException("the guard did not admit the planted sign-in"),
        };

    public Task<T> AsSignInAsync<T>(Func<Transaction, Task<T>> work) => signIn.InTransactionAsync(SignInDatabase.Role, work, cancel);

    public Task<T> AsSystemAsync<T>(Func<Transaction, Task<T>> work) => system.InTransactionAsync(SystemDatabase.Role, work, cancel);

    public Task<T> AsMasterAsync<T>(Func<Transaction, Task<T>> work) => master.InTransactionAsync(MasterDatabase.Role, work, cancel);

    public Task AsSuperuserAsync(string text, params (string Name, object Value)[] arguments) => superuser.RunAsync(text, cancel, arguments);
}

/// <summary>
/// The server alone (#443 K10.4): with row-level security switched off, every
/// statement the services can send is run as the role that sends it, on a world of two teams that
/// share their ids, and must still touch its own team alone.
/// </summary>
/// <remarks>
/// <para>Each run of a sample starts from the world planted again (<see cref="TwoTeams.PlantAsync"/>),
/// is committed, and is held to:</para>
/// <list type="bullet">
/// <item>what the sample says it answers or writes, which is also what it answered with the policies
/// on (the same run, before they were switched off);</item>
/// <item>no row of the other side's in its answer: no value that only the other side's rows hold;</item>
/// <item>nothing of the other side's changed: its rows, read by the superuser, the same before and
/// after; and with the policies on and off, the same rows of each table added, removed and changed;</item>
/// <item>a row reached by at least one run of the sample; an error, or no rows, is a failure.</item>
/// </list>
/// <para>A statement of the file that crosses teams by design is held to its account and not its
/// team: the other side is the second account, which is a member of both teams.</para>
/// </remarks>
internal static class ServerAlone
{
    /// <summary>Who sends the statements of a file, by the file; null for a file the proof does not know.</summary>
    public static Sender? SenderOf(FoundStatement statement) =>
        statement.CrossesTeams ? Sender.SignIn
        : statement.File == Path.Combine("Data", "ReviewSql.cs") ? Sender.Server
        : statement.File == Path.Combine("Data", "RaceSql.cs") ? Sender.Server
        : statement.File == Path.Combine("Data", "SheetSql.cs") ? Sender.Server
        : statement.File == Path.Combine("Data", "TeamSql.cs") ? Sender.Server
        : statement.File == Path.Combine("Data", "SignInSql.cs") ? Sender.SignIn
        : statement.File == Path.Combine("Data", "SystemSql.cs") ? Sender.System
        : statement.File == Path.Combine("Data", "MasterSql.cs") ? Sender.Master
        : null;

    public static string? NameOf(object statement) => Fields.Value.GetValueOrDefault(statement);

    private static readonly Lazy<Dictionary<object, string>> Fields = new(() =>
        StatementScan
            .OursByTheManifests()
            .Select(name => System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name)))
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.ContainsGenericParameters)
            .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(field =>
                field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() is var kind && (kind == typeof(Statement<,>) || kind == typeof(MembershipWrite<>))
            )
            .ToDictionary(field => field.GetValue(null)!, field => $"{field.DeclaringType!.Name}.{field.Name}", ReferenceEqualityComparer.Instance)
    );

    // Row-level security switched off and not forced on every table of `team`, found from the catalog: in the
    // tests' throwaway database only, which the next test deploys again. The team tables it was switched off on.
    public static async Task<string[]> SwitchOffAsync(NpgsqlDataSource superuser, Tables tables, CancellationToken cancel)
    {
        var team = tables.Team.Select(table => table.Name).ToArray();
        foreach (var table in team)
        {
            await superuser.RunAsync($"alter table {table} disable row level security, no force row level security", cancel);
        }

        return team;
    }

    /// <summary>The team tables on which row-level security is on or forced, from the catalog.</summary>
    public static Task<string[]> StillOnAsync(NpgsqlDataSource superuser, CancellationToken cancel) =>
        superuser.ScalarAsync<string[]>(
            $"""
            select coalesce(array_agg(format('%I.%I', n.nspname, c.relname) order by c.relname), '{"{}"}')
            from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            where n.nspname = '{Roles.TeamSchema}' and c.relkind in ('r', 'p') and (c.relrowsecurity or c.relforcerowsecurity)
            """,
            cancel
        );

    public sealed record Ran(string Answer, string Changed);

    public static async Task<IReadOnlyList<Ran>> RunAsync(
        Sample sample,
        string name,
        Sender sender,
        bool crossesTeams,
        TwoTeams world,
        Tables tables,
        NpgsqlDataSource superuser,
        Senders senders,
        IReadOnlyList<Ran>? on,
        List<string> problems,
        CancellationToken cancel
    )
    {
        var policies = on is null ? "policies on" : "policies off";
        void Problem(int run, string what) => problems.Add($"{name} (run {run + 1}, {policies}): {what}");

        var other = world.OtherOf(crossesTeams, sender);
        var ran = new List<Ran>();
        var reached = false;
        for (var run = 0; run < sample.Runs; run++)
        {
            await world.PlantAsync(superuser, tables, cancel);
            await sample.PrepareAsync(senders, run);
            var before = await tables.RowsAsync(superuser, cancel);
            Answered answer;
            try
            {
                answer = await sample.SendAsync(senders, sender, run);
            }
            catch (Exception failed) when (failed is DatabaseException or InvalidOperationException)
            {
                Problem(run, $"it failed: {failed.Message}");
                ran.Add(new Ran("failed", ""));
                continue;
            }

            var after = await tables.RowsAsync(superuser, cancel);
            var all = before.Concat(after).ToHashSet();
            var others = other.Of(all);
            var changed = Changed(before, after);
            ran.Add(new Ran(answer.Shown, changed));
            reached |= answer.Reached;
            if (answer.Rows.Count == 0 && answer.Written is null or 0)
            {
                Problem(run, "it answered no rows and wrote none, which proves nothing");
            }

            if (answer.Shown != sample.Expected(run).Shown)
            {
                Problem(run, $"it answered {answer.Shown}, and the sample says {sample.Expected(run).Shown}");
            }

            if (on is not null && on[run].Answer != answer.Shown)
            {
                Problem(run, $"it answered {answer.Shown}, and with the policies on {on[run].Answer}");
            }

            if (on is not null && on[run].Changed != changed)
            {
                Problem(run, $"it changed {Said(changed)}, and with the policies on {Said(on[run].Changed)}");
            }

            // A value only the other side's rows hold, in what it answered: a row of the other side's.
            var theirs = others.SelectMany(row => row.Values.Values).OfType<string>().ToHashSet(StringComparer.Ordinal);
            theirs.ExceptWith(all.Except(others).SelectMany(row => row.Values.Values).OfType<string>());
            foreach (var shown in answer.Values.Where(theirs.Contains).Distinct())
            {
                Problem(run, $"it answered {shown}, which only the other side's rows hold");
            }

            var gone = before.Where(others.Contains).Except(after).ToList();
            var come = after.Where(others.Contains).Except(before).ToList();
            foreach (var row in gone)
            {
                Problem(run, $"the other side's row {row} is gone or changed");
            }

            foreach (var row in come)
            {
                Problem(run, $"the other side's row {row} was written");
            }
        }

        if (!reached)
        {
            problems.Add($"{name} ({policies}): no run of its sample reached a row, so the sample proves nothing");
        }

        return ran;

        static string Said(string changed) => changed.Length == 0 ? "nothing" : changed;
    }

    private static string Changed(IReadOnlyList<Row> before, IReadOnlyList<Row> after)
    {
        var was = before.ToDictionary(row => (row.Table, row.Key), row => row.Text);
        var now = after.ToDictionary(row => (row.Table, row.Key), row => row.Text);
        return string.Join(
            "; ",
            was.Keys.Union(now.Keys)
                .GroupBy(key => key.Table)
                .OrderBy(table => table.Key, StringComparer.Ordinal)
                .Select(table =>
                    (
                        table.Key,
                        Added: table.Count(key => !was.ContainsKey(key)),
                        Removed: table.Count(key => !now.ContainsKey(key)),
                        Changed: table.Count(key => was.TryGetValue(key, out var old) && now.TryGetValue(key, out var made) && old != made)
                    )
                )
                .Where(counted => counted.Added + counted.Removed + counted.Changed > 0)
                .Select(counted => $"{counted.Key}: {counted.Added} added, {counted.Removed} removed, {counted.Changed} changed")
        );
    }
}
