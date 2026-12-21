using System.Security.Cryptography;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The tables of enrolling and signing in (#434 B2, B9; #443 K3.1, K3.3; slice 4 of #434): what
/// they hold by themselves, the cap of ten passkeys, what goes with an account, and the sign-in
/// service's limits on them. <see cref="World.MakeTeamAsync"/> walks the flows, so every right
/// they rest on is used there; this is what no flow may do.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SignInTablesTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<TeamOf> OneTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, "alpha", Cancel);
    }

    private Task SignIn(Func<NpgsqlConnection, Task> work) => World.AsSignInAsync(cluster, work, Cancel);

    /// <summary>
    /// Each refused by a rule of its table, whoever writes it (here the server's superuser, on a
    /// team made by the flows).
    /// </summary>
    [Theory]
    // A passkey.
    [InlineData("update account.credential set place = 11", PostgresErrorCodes.CheckViolation, "credential_place_range")]
    [InlineData("update account.credential set place = 0", PostgresErrorCodes.CheckViolation, "credential_place_range")]
    [InlineData(
        "insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible) "
            + "select user_id, place, sha256('another'), public_key, 0, true from account.credential",
        PostgresErrorCodes.UniqueViolation,
        "credential_user_id_place_key"
    )]
    [InlineData(
        "insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible) "
            + "select user_id, 2, credential_id, public_key, 0, true from account.credential",
        PostgresErrorCodes.UniqueViolation,
        "credential_credential_id_key"
    )]
    [InlineData("update account.credential set credential_id = '\\x'", PostgresErrorCodes.CheckViolation, "credential_credential_id_length")]
    [InlineData(
        "update account.credential set credential_id = decode(repeat('00', 1024), 'hex')",
        PostgresErrorCodes.CheckViolation,
        "credential_credential_id_length"
    )]
    [InlineData("update account.credential set sign_count = -1", PostgresErrorCodes.CheckViolation, "credential_sign_count_range")]
    [InlineData("update account.credential set sign_count = 4294967296", PostgresErrorCodes.CheckViolation, "credential_sign_count_range")]
    [InlineData("update account.credential set user_id = uuidv7()", PostgresErrorCodes.ForeignKeyViolation, "credential_user_id_fkey")]
    // A ceremony is bound to an invitation by both of its ids, or by neither.
    [InlineData("update account.webauthn_ceremony set invitation_id = null", PostgresErrorCodes.CheckViolation, "webauthn_ceremony_invitation")]
    [InlineData(
        "update account.webauthn_ceremony set team_id = uuidv7() where team_id is null",
        PostgresErrorCodes.CheckViolation,
        "webauthn_ceremony_invitation"
    )]
    // A pass and a code.
    [InlineData("update account.page_pass set pass_hash = sha224('x')", PostgresErrorCodes.CheckViolation, "page_pass_pass_hash_length")]
    [InlineData(
        "insert into account.page_pass (user_id, pass_hash, expires_at) select user_id, pass_hash, expires_at from account.page_pass",
        PostgresErrorCodes.UniqueViolation,
        "page_pass_pass_hash_key"
    )]
    [InlineData("update account.auth_code set code_hash = sha512('x')", PostgresErrorCodes.CheckViolation, "auth_code_code_hash_length")]
    [InlineData(
        // The challenge as the page sends it (base64url, 43 characters) is not what is kept.
        "update account.auth_code set pkce_challenge = convert_to(rtrim(translate(encode(sha256('verifier'), 'base64'), '+/', '-_'), '='), 'UTF8')",
        PostgresErrorCodes.CheckViolation,
        "auth_code_pkce_challenge_length"
    )]
    [InlineData(
        "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) "
            + "select user_id, team_id, client, code_hash, pkce_challenge, expires_at from account.auth_code",
        PostgresErrorCodes.UniqueViolation,
        "auth_code_code_hash_key"
    )]
    [InlineData("update account.user_security_event set user_id = uuidv7()", PostgresErrorCodes.ForeignKeyViolation, "user_security_event_user_id_fkey")]
    // An invitation.
    [InlineData(
        "update team.invitation set accepted_at = null, email = 'Owner@alpha.example'",
        PostgresErrorCodes.CheckViolation,
        "invitation_email_lower"
    )]
    [InlineData("update team.invitation set email = 'owner@alpha.example'", PostgresErrorCodes.CheckViolation, "invitation_accepted_clears_email")]
    [InlineData("update team.invitation set role = 'boss', invited_by = person_id", PostgresErrorCodes.CheckViolation, "invitation_role")]
    [InlineData("update team.invitation set token_hash = sha224('x')", PostgresErrorCodes.CheckViolation, "invitation_token_hash_length")]
    [InlineData(
        "insert into team.invitation (team_id, role, token_hash, expires_at) select team_id, role, token_hash, expires_at from team.invitation",
        PostgresErrorCodes.UniqueViolation,
        "invitation_token_hash_key"
    )]
    [InlineData("update team.invitation set person_id = uuidv7()", PostgresErrorCodes.ForeignKeyViolation, "invitation_person_fkey")]
    public async Task EachTablesOwnRulesHold(string statement, string state, string constraint)
    {
        await OneTeam();
        await using var look = cluster.AsSuperuser();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel));

        Assert.Equal((state, constraint), (refused.SqlState, refused.ConstraintName));
    }

    /// <summary>Every row that ends has its end: none is written without one.</summary>
    [Fact]
    public async Task NothingThatEndsIsWrittenWithoutItsEnd()
    {
        await OneTeam();
        await using var look = cluster.AsSuperuser();

        (string Table, string Statement)[] inserts =
        [
            ("webauthn_ceremony", "insert into account.webauthn_ceremony (kind, state) values ('authentication', '{}')"),
            ("page_pass", "insert into account.page_pass (user_id, pass_hash) select user_id, sha256('another') from account.page_pass"),
            (
                "auth_code",
                "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge) "
                    + "select user_id, team_id, client, sha256('another'), pkce_challenge from account.auth_code"
            ),
            ("invitation", "insert into team.invitation (team_id, role, token_hash) select team_id, 'viewer', sha256('another') from team.invitation"),
            ("recovery", "insert into account.recovery (user_id, token_hash) select id, sha256('another') from account.user_account"),
            (
                "address_change",
                "insert into account.address_change (user_id, new_email, token_hash) select id, 'new@example.com', sha256('another') from account.user_account"
            ),
        ];
        await Assert.AllAsync(inserts, async insert =>
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(insert.Statement, Cancel));
            Assert.Equal((PostgresErrorCodes.NotNullViolation, insert.Table, "expires_at"), (refused.SqlState, refused.TableName, refused.ColumnName));
        });
    }

    /// <summary>
    /// A user has at most ten passkeys, each in a place of its own (#434 B2): written by the
    /// lowest free place, the eleventh finds none and is refused, and deleting one frees its
    /// place for the next.
    /// </summary>
    [Fact]
    public async Task AUserHasAtMostTenPasskeysAndDeletingOneFreesItsPlace()
    {
        var team = await OneTeam();
        const string Add = """
            insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible)
            values (
                @user,
                (select min(free) from generate_series(1, 10) free
                    where free not in (select place from account.credential where user_id = @user)),
                @credential, '\x00', 0, true
            )
            """;
        Task AddOne() =>
            World.AsAsync(cluster, TestCluster.Logins.SignIn, Roles.SignIn, connection => connection.RunAsync(Add, Cancel, ("user", team.User), ("credential", RandomNumberGenerator.GetBytes(16))), Cancel);

        for (var place = 2; place <= 10; place++)
        {
            await AddOne();
        }

        var eleventh = await Assert.ThrowsAsync<PostgresException>(AddOne);
        Assert.Equal((PostgresErrorCodes.NotNullViolation, "place"), (eleventh.SqlState, eleventh.ColumnName));

        // Deleting a passkey is not a flow of this slice's: done here as the tables' owner.
        await World.AsAsync(
            cluster,
            TestCluster.Logins.Migrator,
            Roles.Migrator,
            connection => connection.RunAsync("delete from account.credential where user_id = @user and place = 4", Cancel, ("user", team.User)),
            Cancel
        );
        await AddOne();
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "1,2,3,4,5,6,7,8,9,10",
            await look.ScalarAsync<string>(
                "select string_agg(place::text, ',' order by place) from account.credential where user_id = @user",
                Cancel,
                ("user", team.User)
            )
        );
    }

    /// <summary>
    /// Deleting an account takes its passkeys, passes, codes, events and sign-ins with it, and
    /// no other account's. A ceremony belongs to no account and stays until it is cleared.
    /// </summary>
    [Fact]
    public async Task AnAccountDeletedTakesItsPasskeysPassesCodesAndEventsWithIt()
    {
        var a = await OneTeam();
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);

        await SignIn(connection => connection.RunAsync("delete from account.user_account where id = @user", Cancel, ("user", a.User)));

        await using var look = cluster.AsSuperuser();
        foreach (var table in new[] { "credential", "page_pass", "auth_code", "user_security_event", "sign_in" })
        {
            Assert.Equal(
                $"{table}: 0, {table}: more",
                $"{table}: {await look.ScalarAsync<long>($"select count(*) from account.{table} where user_id = @user", Cancel, ("user", a.User))}, "
                    + $"{table}: {(await look.ScalarAsync<long>($"select count(*) from account.{table} where user_id = @user", Cancel, ("user", b.User)) > 0 ? "more" : "none")}"
            );
        }

        Assert.Equal(4L, await look.ScalarAsync<long>("select count(*) from account.webauthn_ceremony", Cancel));
    }

    /// <summary>
    /// The person an invitation names, deleted before it is accepted, leaves the invitation with
    /// no person (#443 K3.3: "→ person null"), even when the web server deletes it: the key's
    /// action is the tables' owner's. The address, the role and the token stay.
    /// </summary>
    [Fact]
    public async Task APersonDeletedLeavesTheirPendingInvitationWithNoPerson()
    {
        var team = await OneTeam();
        var (person, invitation) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await SignIn(async connection =>
        {
            await connection.RunAsync("insert into team.person (team_id, id, name) values (@team, @person, 'A driver')", Cancel, ("team", team.Team), ("person", person));
            await connection.RunAsync(
                """
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @id, 'driver@example.com', 'driver', @person, (select o.person_id from team.invitation o where o.team_id = @team and o.role = 'owner'), @hash, now() + interval '7 days')
                """,
                Cancel,
                ("team", team.Team),
                ("id", invitation),
                ("person", person),
                ("hash", World.MadeUp())
            );
        });

        await using (var database = cluster.As(TestCluster.Logins.Server, errorDetail: true))
        await using (var connection = await database.OpenConnectionAsync(Cancel))
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await World.EnterAsync(connection, team.Hash, Cancel);
            Assert.Equal(1, await connection.RunAsync("delete from team.person where id = @person", Cancel, ("person", person)));
            await transaction.CommitAsync(Cancel);
        }

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "driver@example.com driver  pending",
            await look.ScalarAsync<string>(
                "select format('%s %s %s %s', email, role, person_id, coalesce(accepted_at::text, 'pending')) from team.invitation where id = @id",
                Cancel,
                ("id", invitation)
            )
        );
    }

    /// <summary>
    /// What no step of enrolling, signing in, recovering or changing an address asks of the
    /// sign-in service's role, refused for want of the right: a passkey's key, id, owner or place;
    /// a ceremony's state, end or binding; a pass's account or end; a code's challenge or end; an
    /// event changed (the account's page reads them); an invitation's token, role, person or end;
    /// a recovery's or a change of address's account, address, token or times; and deleting any
    /// of them but a passkey and a pass, which a recovery deletes (only an
    /// account's deletion deletes the rest, by its keys), or emptying a table.
    /// </summary>
    [Fact]
    public async Task TheSignInServicesRoleIsRefusedWhatNoFlowAsksOf()
    {
        string[] statements =
        [
            "update account.credential set public_key = public_key",
            "update account.credential set credential_id = credential_id",
            "update account.credential set user_id = user_id",
            "update account.credential set place = place",
            "update account.credential set is_backup_eligible = is_backup_eligible",
            "truncate account.credential",
            "update account.webauthn_ceremony set state = state",
            "update account.webauthn_ceremony set expires_at = expires_at",
            "update account.webauthn_ceremony set invitation_id = invitation_id",
            "update account.webauthn_ceremony set recovery_id = recovery_id",
            "delete from account.webauthn_ceremony",
            // A pass is never changed: the team picked is a second pass.
            "update account.page_pass set team_id = team_id",
            "update account.page_pass set user_id = user_id",
            "update account.page_pass set expires_at = expires_at",
            "truncate account.page_pass",
            "update account.auth_code set pkce_challenge = pkce_challenge",
            "update account.auth_code set expires_at = expires_at",
            "update account.auth_code set team_id = team_id",
            "delete from account.auth_code",
            "update account.user_security_event set kind = kind",
            "delete from account.user_security_event",
            "update team.invitation set token_hash = token_hash",
            "update team.invitation set role = role",
            "update team.invitation set person_id = person_id",
            "update team.invitation set expires_at = expires_at",
            "update team.invitation set team_id = team_id",
            "delete from team.invitation",
            // A recovery is made, used or ended, and nothing else.
            "update account.recovery set user_id = user_id",
            "update account.recovery set token_hash = token_hash",
            "update account.recovery set created_at = created_at",
            "update account.recovery set expires_at = expires_at",
            "delete from account.recovery",
            "truncate account.recovery",
            // A change of address is asked for, made or ended, and nothing else.
            "update account.address_change set user_id = user_id",
            "update account.address_change set new_email = new_email",
            "update account.address_change set token_hash = token_hash",
            "update account.address_change set created_at = created_at",
            "update account.address_change set expires_at = expires_at",
            "delete from account.address_change",
            "truncate account.address_change",
        ];

        await OneTeam();

        await using var database = cluster.As(TestCluster.Logins.SignIn, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);

        await Assert.AllAsync(statements, async statement =>
        {
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => connection.RunAsync(statement, Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        });
    }
}
