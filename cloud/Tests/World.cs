using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>A team as the tests make one: its owner, enrolled by the owner's invitation, and signed in.</summary>
internal sealed record TeamOf(Guid Team, Guid User, Guid Person, Guid Membership, Guid SignIn, byte[] Hash, Guid Invitation, byte[] Credential);

internal static class World
{
    public static async Task DeployAsync(TestCluster cluster, CancellationToken cancel, bool reader = false)
    {
        if (await cluster.RestoreDeployAsync(reader, cancel))
        {
            return;
        }

        await DeployFreshAsync(cluster, cancel, reader);
        await cluster.SaveDeployAsync(reader, cancel);
    }

    public static async Task DeployFreshAsync(TestCluster cluster, CancellationToken cancel, bool reader = false)
    {
        await cluster.ResetAsync(cancel);
        if (reader)
        {
            await cluster.AddReaderAsync(cancel);
        }

        await using (var setup = cluster.As(TestCluster.Logins.Setup))
        {
            Assert.True(await Guard.RunAsync(setup, TestCluster.Logins, TestCluster.Admin, _ => { }, cancel));
        }

        await using var migrator = cluster.As(TestCluster.Logins.Migrator, TimeSpan.Zero, errorDetail: true);
        await Migrator.RunAsync(migrator, MigrationFile.Shipped(), TestCluster.Logins, TestCluster.Admin, _ => { }, cancel);
    }

    public static readonly Func<TeamMaking.Made, Task> Unmailed = _ => Task.CompletedTask;

    public static readonly Func<IPasskeyLookups, Task<SignInCeremony>> NoSignIn = _ =>
        throw new InvalidOperationException("An account has the invitation's address, which this test does not make.");

    public static readonly Func<string, IPasskeyLookups, Task<AssertedPasskey?>> NoAssertion = (_, _) =>
        throw new InvalidOperationException("An invitation's assertion was answered, which this test does not open.");

    public static readonly Declared Adult = new(new DateOnly(1985, 7, 21), "JP");

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static byte[] MadeUp() => SHA256.HashData(Guid.NewGuid().ToByteArray());

    public static async Task<TeamOf> MakeTeamAsync(TestCluster cluster, string name, CancellationToken cancel, bool isTest = false)
    {
        var address = isTest ? $"{name}@{TestAddresses.Domain}" : OwnerAddress(name);
        var invited = MadeUp();
        TeamMaking.Made team;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            team = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam(name, $"Owner of {name}", address, invited, DateTimeOffset.UtcNow.AddDays(7), TestTeam: isTest ? Guid.CreateVersion7() : null),
                    Unmailed,
                    cancel
                )
            );
        }

        // Enrolling, by the data layer's own methods, which the sign-in service's routes call: a
        // registration ceremony bound to the invitation, used once; the account, its address
        // verified by the invitation; its first passkey; the membership the invitation names; the
        // invitation accepted and its address cleared; a security event; the account's pass. The
        // passkey library is stood in for: the state is the account's id, and the answer is taken
        // as it is.
        var credential = RandomNumberGenerator.GetBytes(16);
        InvitationAcceptance.Accepted enrolled;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            var key = new InvitationKey(team.Team, invited);
            var opened = Assert.IsType<InvitationOpening.Opened>(
                await signIn.OpenInvitationAsync(
                    key,
                    DateTimeOffset.UtcNow.AddMinutes(5),
                    (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                    NoSignIn,
                    cancel
                )
            );
            enrolled = Assert.IsType<InvitationAcceptance.Accepted>(
                await signIn.AcceptInvitationAsync(
                    key,
                    opened.Ceremony,
                    World.Adult,
                    World.Today,
                    (state, _) =>
                        Task.FromResult<VerifiedPasskey?>(
                            new VerifiedPasskey(Guid.Parse(state), credential, RandomNumberGenerator.GetBytes(77), 0, true, ["internal", "hybrid"])
                        ),
                    NoAssertion,
                    new PassToMake(MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                    cancel
                )
            );
        }

        // Signing in, by the data layer's own methods, which the sign-in service's routes call: an
        // assertion ceremony, which names nobody, used once; the passkey's counter and last use;
        // a security event; the account's pass and its teams; a pass for the team picked, which
        // ends when the first does; the code of the redirect, with the PKCE challenge; the code
        // redeemed with the verifier, which makes the sign-in, its last use and a security event.
        // The passkey library is stood in for: the answer is taken as the owner's passkey with a
        // counter of 1.
        var hash = MadeUp();
        SignInMade signedIn;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            var opened = await signIn.OpenSignInAsync(
                DateTimeOffset.UtcNow.AddMinutes(5),
                _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                cancel
            );
            var (pass, teamPass, code, challenge) = (MadeUp(), MadeUp(), MadeUp(), SHA256.HashData(RandomNumberGenerator.GetBytes(32)));
            var finished = Assert.IsType<SignInStep<SignedIn>.Done>(
                await signIn.FinishSignInAsync(
                    opened.Ceremony,
                    (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(enrolled.Account, credential, 1)),
                    new PassToMake(pass, DateTimeOffset.UtcNow.AddMinutes(5)),
                    cancel
                )
            );
            var only = Assert.Single(finished.Made.Teams);
            Assert.Equal((team.Team, name, "owner"), (only.Id, only.Name, only.Role));

            var page = Assert.IsType<SignInStep<AccountPage>.Done>(await signIn.ReadAccountAsync(pass, SignIn.SignInApi.EventsShown, cancel)).Made;
            Assert.Equal((address, "passkey used, enrolled"), (page.Address, string.Join(", ", page.Events.Select(each => each.Kind))));
            Assert.IsType<SignInStep<PassOfTeam>.Done>(await signIn.PickTeamAsync(pass, team.Team, teamPass, cancel));
            Assert.IsType<SignInStep<PassOfTeam>.Done>(
                await signIn.MakeCodeAsync(teamPass, new CodeToMake(code, challenge, DateTimeOffset.UtcNow.AddSeconds(60)), cancel)
            );
            signedIn = Assert.IsType<SignInStep<SignInMade>.Done>(
                    await signIn.RedeemCodeAsync(code, challenge, new SessionToMake(hash, DateTimeOffset.UtcNow.AddDays(90)), cancel)
                )
                .Made;
        }

        var made = new TeamOf(
            team.Team,
            enrolled.Account,
            team.Person,
            enrolled.Membership,
            signedIn.SignIn,
            hash,
            team.Invitation,
            credential
        );
        return made;
    }

    public static async Task PlantRawFileAsync(TestCluster cluster, TeamOf team, CancellationToken cancel)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            """
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state)
            values (@team, uuidv7(), repeat('a', 64), 512, 'session.xrk', @person, now(), now() + interval '24 hours', 'uploading');
            insert into team.car (team_id, id, name, manufacturer, model, model_year, chassis_number, retired_at, deleted_at, row_version) values (@team, '00000000-0000-7000-8000-0000000000fd', 'Car', null, null, null, null, null, null, 1);
            insert into team.event (team_id, id, name, kind, time_zone, starts_on, ends_on, deleted_at, row_version) values (@team, '00000000-0000-7000-8000-0000000000fd', 'Meeting', 'practice', 'Asia/Tokyo', '2026-01-01', '2026-01-02', null, 1);
            insert into team.session (team_id, id, event_id, name, kind, ord, venue_day, track_condition, planned_start, planned_end, actual_start, actual_end, deleted_at, row_version) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 'Session', 'practice', 1, null, null, null, null, null, null, null, 1);
            insert into team.stint (team_id, id, session_id, ord, state, car_id, driver_id, planned_start, planned_end, pit_out_at, pit_in_at, track_condition, deleted_at, row_version) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 1, 'planned', '00000000-0000-7000-8000-0000000000fd', null, null, null, null, null, null, null, 1);

            insert into team.race_scope (team_id,member_id,car_id)
                values (@team,@member,'00000000-0000-7000-8000-0000000000fd');
            insert into team.race_receipt (team_id,id,membership_id,subject,kind,digest,data_version)
                values (@team,'00000000-0000-7000-8000-0000000000fd',@member,'00000000-0000-7000-8000-0000000000fd','car','test',1);
            insert into team.raw_purge (team_id, sha256) values (@team, repeat('d', 64));
            insert into team.recording (team_id, id, fingerprint, clock_source, duration_ms, samples) values (@team, '00000000-0000-7000-8000-0000000000fd', repeat('e', 64), 'gps', 1000, 10);
            insert into team.recording_source (team_id, raw_file_id, ord, recording_id)
                select r.team_id, f.id, 0, r.id from team.recording r join team.raw_file f using (team_id) where r.team_id = @team;
            insert into team.logger (team_id, id, serial, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', 'x', null);
            insert into team.channel_profile (team_id, id, name, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', 'x', null);
            insert into team.channel_profile_version (team_id, id, profile_id, revision, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 1, null);
            insert into team.channel_preference (team_id, id, version_id, standard, source_name, unit, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 'x', 'x', 'x', null);
            insert into team.car_profile (team_id, id, car_id, profile_id, revision, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', null, 1, null);
            insert into team.recording_mapping (team_id, id, recording_id, version_id, revision, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', null, 1, null);
            insert into team.recording_channel_override (team_id, id, recording_id, standard, raw_name, revision, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 'x', 'x', 1, null);
            insert into team.recording_clock_correction (team_id, id, recording_id, offset_ms, revision, explanation, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 1, 1, 'x', null);
            insert into team.stint_logger (team_id, id, stint_id, car_id, logger_id, revision, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 1, null);
            insert into team.pit_period (team_id, id, period_key, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', 'x', null);
            insert into team.pit_fragment (team_id, id, period_id, recording_id, revision, start_ms, end_ms, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 1, 0, 1, null);
            insert into team.pit_review (team_id, id, period_id, revision, decision, stint_id, car_id, logger_id, reviewed_set, explanation, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 1, 'held', null, null, null, 'x', 'x', null);
            insert into team.pit_approval (team_id, id, review_id, fragment_id, clock_revision, entered_by) values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 1, null);
            insert into team.entered_stamp (team_id, kind, row_key, data_version) values (@team, 'car', repeat('a',64), 1);
            insert into team.setup_template (team_id, id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', 'x', 1, 'x', 'x', null, null, null, 1);
            insert into team.setup_field (team_id, id, template_id, key, label_en, section, display_order, field_position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 'x', 'x', 'x', 1, 'x', 'x', 'x', 'x', 'x', 'x', 1, 1, 1, '{}', '{}', null, null, null, 1);
            insert into team.measurement_template (team_id, id, template_key, version, name, description, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', 'x', 1, 'x', 'x', null, null, null, 1);
            insert into team.measurement_field (team_id, id, template_id, key, label_en, section, display_order, field_position, type, scope, canonical_unit, default_unit, custom_unit_label, minimum, maximum, step, codes, labels_en, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 'x', 'x', 'x', 1, 'x', 'x', 'x', 'x', 'x', 'x', 1, 1, 1, '{}', '{}', null, null, null, 1);
            insert into team.setup_version (team_id, id, car_id, template_id, recorded_at, author_id, label, forked_from_id, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '2026-01-01 00:00+00', null, 'x', null, null, null, null, 1);
            insert into team.setup_value (team_id, id, template_id, setup_version_id, field_id, field_position, number_value, text_value, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 'x', 1, null, null, null, null, 1);
            update team.stint set setup_version_id = '00000000-0000-7000-8000-0000000000fd' where team_id = @team and id = '00000000-0000-7000-8000-0000000000fd';
            insert into team.note (team_id, id, event_id, session_id, stint_id, car_id, setup_version_id, body, author_id, recorded_at, deleted_at, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', null, null, '00000000-0000-7000-8000-0000000000fd', null, null, 'x', null, '2026-01-01 00:00+00', null, null, null, null, 1);
            insert into team.measurement_group (team_id, id, template_id, stint_id, session_id, measured_at, phase, author_id, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', null, '2026-01-01 00:00+00', 'x', null, null, null, null, 1);
            insert into team.measurement (team_id, id, group_id, template_id, field_id, field_position, value, unit, supersedes_id, client_at, client_clock_offset_ms, entered_by, row_version)
                values (@team, '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', '00000000-0000-7000-8000-0000000000fd', 'x', 1, 'x', null, null, null, null, 1);
            """,
            cancel,
            ("team", team.Team),
            ("member", team.Membership), ("person", team.Person)
        );
        await hand.RunAsync(
            """
            with linked as (
                insert into team.device (team_id, id, membership_id, token_hash, name)
                values (@team, uuidv7(), @membership, @hash, 'Track laptop') returning id
            )
            insert into team.device_upload (team_id, id, device_id, sha256, size, name, modified_ms, created_at, expires_at, state)
            select @team, uuidv7(), id, repeat('b', 64), 256, 'other.xrz', 0, now(), now() + interval '24 hours', 'uploading'
            from linked
            """,
            cancel,
            ("team", team.Team),
            ("membership", team.Membership),
            ("hash", MadeUp())
        );
    }

    public static async Task<(Guid Membership, Guid User)> AddMemberAsync(
        TestCluster cluster,
        TeamOf team,
        string name,
        string role,
        CancellationToken cancel
    )
    {
        var user = Guid.CreateVersion7();
        await AsSignInAsync(
            cluster,
            connection =>
                connection.RunAsync(
                    "insert into account.user_account (id, email, birth_date, country) values (@user, @email, @born, @country)",
                    cancel,
                    ("user", user),
                    ("email", $"member@{user:N}.example"),
                    ("born", Adult.BirthDate),
                    ("country", Adult.Country)
                ),
            cancel
        );
        return (await JoinAsync(cluster, team.Team, user, name, role, cancel), user);
    }

    public static async Task<Guid> JoinAsync(TestCluster cluster, Guid team, Guid user, string name, string role, CancellationToken cancel)
    {
        var (person, membership) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync(
                    "insert into team.person (team_id, id, name) values (@team, @person, @name)",
                    cancel,
                    ("team", team),
                    ("person", person),
                    ("name", name)
                );
                await connection.RunAsync(
                    "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @id, @person, @user, @role)",
                    cancel,
                    ("team", team),
                    ("id", membership),
                    ("person", person),
                    ("user", user),
                    ("role", role)
                );
            },
            cancel
        );
        return membership;
    }

    public static string OwnerAddress(string team) => $"owner@{team}.example";

    // A recovery asked for an address (#434, slice 5), by the data layer's own method, which the sign-in service's
    // route calls, with production's limits unless given others. What came of it, and the hash of the link's token
    // (the token itself is never needed by the data layer).
    public static async Task<(RecoveryAsking Asking, byte[] Link)> AskRecoveryAsync(
        TestCluster cluster,
        string address,
        CancellationToken cancel,
        int? perDay = null,
        int? perDayAtMost = null,
        DateTimeOffset? accountSince = null,
        DateTimeOffset? dayFrom = null
    )
    {
        var (link, now) = (MadeUp(), DateTimeOffset.UtcNow);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var asking = await new SignInDatabase(database).AskRecoveryAsync(
            new RecoveryToMake(
                address,
                link,
                now + SignIn.Recovery.Lifetime,
                accountSince ?? now - SignIn.Recovery.Window,
                SignIn.Recovery.PerAddress,
                dayFrom ?? SignIn.Asks.DayOf(now),
                perDay ?? SignIn.MailDay.Production.Recoveries,
                perDayAtMost ?? SignIn.MailDay.Production.RecoveriesAtMost
            ),
            cancel
        );
        return (asking, link);
    }

    public static async Task PlantRecoveriesAsync(TestCluster cluster, Guid user, int count, CancellationToken cancel)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            """
            insert into account.recovery (user_id, token_hash, expires_at, ended_at)
            select @user, sha256(convert_to(gen_random_uuid()::text, 'UTF8')), now() + interval '30 minutes', now()
            from generate_series(1, @count)
            """,
            cancel,
            ("user", user),
            ("count", count)
        );
    }

    public static async Task<RecoveryOpening> OpenRecoveryAsync(TestCluster cluster, byte[] link, CancellationToken cancel)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).OpenRecoveryAsync(
            link,
            DateTimeOffset.UtcNow.AddMinutes(5),
            (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
            cancel
        );
    }

    public static async Task<SignInStep<Recovered>> FinishRecoveryAsync(
        TestCluster cluster,
        byte[] link,
        Guid ceremony,
        byte[] credential,
        CancellationToken cancel,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>>? verify = null
    )
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).FinishRecoveryAsync(
            link,
            ceremony,
            verify ?? ((state, _) => Task.FromResult<VerifiedPasskey?>(NewPasskey(Guid.Parse(state), credential))),
            cancel
        );
    }

    public static VerifiedPasskey NewPasskey(Guid account, byte[] credential) =>
        new(account, credential, RandomNumberGenerator.GetBytes(77), 0, true, ["internal", "hybrid"]);

    public static async Task<Recovered> RecoverAsync(TestCluster cluster, string address, byte[] credential, CancellationToken cancel)
    {
        var (asking, link) = await AskRecoveryAsync(cluster, address, cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var opened = Assert.IsType<RecoveryOpening.Opened>(await OpenRecoveryAsync(cluster, link, cancel));
        return Assert.IsType<SignInStep<Recovered>.Done>(await FinishRecoveryAsync(cluster, link, opened.Ceremony, credential, cancel)).Made;
    }

    public static async Task<byte[]> AccountPassAsync(
        TestCluster cluster,
        Guid user,
        byte[] credential,
        CancellationToken cancel,
        TimeSpan? lasts = null
    )
    {
        long count;
        await using (var look = cluster.AsSuperuser())
        {
            count = await look.ScalarAsync<long>(
                "select sign_count from account.credential where user_id = @user and credential_id = @credential",
                cancel,
                ("user", user),
                ("credential", credential)
            );
        }

        var pass = MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var opened = await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), cancel);
        Assert.IsType<SignInStep<SignedIn>.Done>(
            await signIn.FinishSignInAsync(
                opened.Ceremony,
                (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(user, credential, (uint)(count + 1))),
                new PassToMake(pass, DateTimeOffset.UtcNow + (lasts ?? SignIn.SignInApi.PassLifetime)),
                cancel
            )
        );
        return pass;
    }

    public static async Task<SignInStep<PasskeyAdded>> AddPasskeyAsync(
        TestCluster cluster,
        Guid user,
        byte[] by,
        byte[] credential,
        CancellationToken cancel,
        string? label = null
    )
    {
        var pass = await AccountPassAsync(cluster, user, by, cancel);
        string address;
        await using (var look = cluster.AsSuperuser())
        {
            address = await look.ScalarAsync<string>("select email from account.user_account where id = @user", cancel, ("user", user));
        }

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var opened = Assert.IsType<SignInStep<NewPasskeyOpening>.Done>(
            await signIn.BeginNewPasskeyAsync(
                pass,
                address,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                cancel
            )
        );
        return await signIn.AddPasskeyAsync(
            pass,
            opened.Made.Ceremony,
            label,
            (state, _) => Task.FromResult<VerifiedPasskey?>(NewPasskey(Guid.Parse(state), credential)),
            cancel
        );
    }

    public static async Task<(AddressAsking Asking, byte[] Link)> AskAddressChangeAsync(
        TestCluster cluster,
        byte[] pass,
        string address,
        CancellationToken cancel,
        int? perDay = null,
        DateTimeOffset? accountSince = null,
        DateTimeOffset? dayFrom = null
    )
    {
        var (link, now) = (MadeUp(), DateTimeOffset.UtcNow);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var asking = await new SignInDatabase(database).AskAddressChangeAsync(
            new AddressChangeToMake(
                pass,
                address,
                link,
                now + SignIn.AddressChange.Lifetime,
                accountSince ?? now - SignIn.AddressChange.Window,
                SignIn.AddressChange.PerAccount,
                dayFrom ?? SignIn.Asks.DayOf(now),
                perDay ?? SignIn.MailDay.Production.AddressChanges
            ),
            cancel
        );
        return (asking, link);
    }

    public static async Task<SignInStep<AddressChanged>> ConfirmAddressAsync(
        TestCluster cluster,
        byte[] pass,
        byte[] link,
        CancellationToken cancel,
        Func<AddressChanged, Task>? beforeCommit = null
    )
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).ConfirmAddressAsync(pass, link, beforeCommit ?? (_ => Task.CompletedTask), cancel);
    }

    public static async Task<AddressChanged> ChangeAddressAsync(TestCluster cluster, TeamOf team, string address, CancellationToken cancel)
    {
        var pass = await AccountPassAsync(cluster, team.User, team.Credential, cancel);
        var (asking, link) = await AskAddressChangeAsync(cluster, pass, address, cancel);
        Assert.IsType<AddressAsking.Made>(asking);
        var confirming = await AccountPassAsync(cluster, team.User, team.Credential, cancel);
        return Assert.IsType<SignInStep<AddressChanged>.Done>(await ConfirmAddressAsync(cluster, confirming, link, cancel)).Made;
    }

    public static async Task PlantAddressChangesAsync(TestCluster cluster, Guid user, int count, CancellationToken cancel)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            """
            insert into account.address_change (user_id, new_email, token_hash, expires_at, ended_at)
            select @user, 'planted' || n || '@example.com', sha256(convert_to(gen_random_uuid()::text, 'UTF8')), now() + interval '30 minutes', now()
            from generate_series(1, @count) n
            """,
            cancel,
            ("user", user),
            ("count", count)
        );
    }

    public static async Task<byte[]> SignInAsync(
        TestCluster cluster,
        Guid team,
        Guid user,
        CancellationToken cancel,
        string kind = "browser",
        bool readOnly = false,
        byte[]? known = null
    )
    {
        var (id, hash) = (Guid.CreateVersion7(), known ?? MadeUp());
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync(
                    """
                    insert into account.sign_in (id, user_id, team_id, kind, device_name, read_only, credential_hash, expires_at)
                    values (@id, @user, @team, @kind, case when @kind <> 'browser' then 'A laptop' end, @only, @hash, case @kind when 'uploader' then 'infinity' else now() + interval '90 days' end)
                    """,
                    cancel,
                    ("kind", kind),
                    ("only", readOnly),
                    ("id", id),
                    ("user", user),
                    ("team", team),
                    ("hash", hash)
                );
                await connection.RunAsync("insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now())", cancel, ("id", id));
            },
            cancel
        );
        return hash;
    }

    public static Task AsSignInAsync(TestCluster cluster, Func<NpgsqlConnection, Task> work, CancellationToken cancel) =>
        AsAsync(cluster, TestCluster.Logins.SignIn, Roles.SignIn, work, cancel);

    public static async Task AsAsync(
        TestCluster cluster,
        string login,
        string role,
        Func<NpgsqlConnection, Task> work,
        CancellationToken cancel
    )
    {
        await using var database = cluster.As(login, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await connection.RunAsync($"set local role {role}", cancel);
        await work(connection);
        await transaction.CommitAsync(cancel);
    }

    // One transaction as the web server would run a request, without a statement of the server's own: its login,
    // become its role, hand the guard the token's hash. Rolled back.
    public static async Task<T> AsServerAsync<T>(
        TestCluster cluster,
        byte[]? hash,
        Func<NpgsqlConnection, Task<T>> work,
        CancellationToken cancel,
        string entry = "enter"
    )
    {
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await EnterAsync(connection, hash, cancel, entry);
        return await work(connection);
    }

    public static async Task<T> AsReaderAsync<T>(
        NpgsqlConnection reader,
        Func<NpgsqlConnection, Task<T>> work,
        CancellationToken cancel,
        bool commit = false,
        System.Data.IsolationLevel level = System.Data.IsolationLevel.ReadCommitted
    )
    {
        await using var transaction = await reader.BeginTransactionAsync(level, cancel);
        await reader.RunAsync($"set local role {Roles.Support}", cancel);
        var done = await work(reader);
        if (commit)
        {
            await transaction.CommitAsync(cancel);
        }
        else
        {
            await transaction.RollbackAsync(cancel);
        }

        return done;
    }

    public static Task EnterAsReaderAsync(NpgsqlConnection reader, Guid team, CancellationToken cancel, string reason = "Looking into a report from the team") =>
        AsReaderAsync(
            reader,
            connection => connection.RunAsync("select guard.support_enter(@team, @reason)", cancel, ("team", team), ("reason", reason)),
            cancel,
            commit: true
        );

    /// <summary>The first statements of a request, inside a transaction already begun.</summary>
    public static async Task EnterAsync(NpgsqlConnection connection, byte[]? hash, CancellationToken cancel, string entry = "enter")
    {
        await connection.RunAsync($"set local role {Roles.Team}", cancel);
        if (hash is not null)
        {
            await connection.RunAsync($"select * from guard.{entry}(@hash)", cancel, ("hash", hash));
        }
    }

    // What an entry keeps, written by hand in a transaction that has entered nothing, as a server that has been taken over can.
    public static Task KeepAsync(NpgsqlConnection connection, string mark, byte[] hash, CancellationToken cancel) =>
        connection.RunAsync(
            "select set_config('guard.entered', to_char(now() at time zone 'utc', 'YYYYMMDDHH24MISSUS') || '|' || @kept, true)",
            cancel,
            ("kept", mark + Convert.ToHexStringLower(hash))
        );

    public static async Task<string[]> TeamTablesAsync(NpgsqlDataSource look, CancellationToken cancel) =>
        await look.ScalarAsync<string[]>(
            """
            select array_agg(c.relname::text order by c.relname)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'team' and c.relkind in ('r', 'p')
            """,
            cancel
        );

    public static async Task<int> RunAsync(
        this NpgsqlConnection connection,
        string statement,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = new NpgsqlCommand(statement, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(cancel);
    }

    public static async Task<T> ScalarAsync<T>(
        this NpgsqlConnection connection,
        string query,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = new NpgsqlCommand(query, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(cancel))!;
    }
}
