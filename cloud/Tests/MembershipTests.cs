using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

// What the first tables hold by themselves (#434 B4, B9; #443 K3): one owner, the shapes of a membership, the
// audit entry of every write to one, and the purge of a team by its anchor row. Written as the sign-in service
// writes, under its login and role.
[Collection(DatabaseCollection.Name)]
public sealed class MembershipTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<TeamOf> OneTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, "alpha", Cancel);
    }

    private Task SignIn(Func<NpgsqlConnection, Task> work) => World.AsSignInAsync(cluster, work, Cancel);

    private async Task<string> Audit(Guid team)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select coalesce(string_agg(concat_ws(' | ', actor_kind, coalesce(actor_id::text, '-'), action, target_kind, detail), E'\n' order by id), '')
            from team.audit_outbox where team_id = @team
            """,
            Cancel,
            ("team", team)
        );
    }

    [Fact]
    public async Task ATeamWithMembersHasExactlyOneOwnerWhenATransactionCommits()
    {
        var team = await OneTeam();
        var (engineer, _) = await World.AddMemberAsync(cluster, team, "An engineer", "engineer", Cancel);

        // The owner cannot leave while a member remains, nor step down with nobody stepping up.
        foreach (var statement in new[] { "delete from team.membership where role = 'owner'", "update team.membership set role = 'admin' where role = 'owner'" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => SignIn(connection => connection.RunAsync(statement, Cancel)));
            Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
            Assert.Equal($"team {team.Team} would have 0 owners", refused.MessageText);
        }

        var second = await Assert.ThrowsAsync<PostgresException>(() =>
            SignIn(connection => connection.RunAsync("update team.membership set role = 'owner' where id = @id", Cancel, ("id", engineer)))
        );
        Assert.Equal(PostgresErrorCodes.UniqueViolation, second.SqlState);

        // A hand-over is one transaction: the owner steps down, then the other steps up.
        await SignIn(async connection =>
        {
            await connection.RunAsync("update team.membership set role = 'admin' where id = @id", Cancel, ("id", team.Membership));
            await connection.RunAsync("update team.membership set role = 'owner' where id = @id", Cancel, ("id", engineer));
        });

        await SignIn(async connection =>
        {
            await connection.RunAsync("delete from team.membership where id = @id", Cancel, ("id", team.Membership));
            await connection.RunAsync("delete from team.membership where id = @id", Cancel, ("id", engineer));
        });
    }

    [Theory]
    [InlineData("role", "'manager'", "membership_role")]
    [InlineData("scoped", "true", "membership_owner_shape")]
    [InlineData("ends_at", "now() + interval '1 day'", "membership_owner_shape")]
    [InlineData("by_operator", "true", "membership_support_shape")]
    public async Task AMembershipOfAShapeThatMeansNothingIsRefused(string column, string value, string constraint)
    {
        var team = await OneTeam();

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsAsync(
                cluster,
                TestCluster.Logins.Migrator,
                Roles.Migrator,
                connection => connection.RunAsync($"update team.membership set {column} = {value} where id = @id", Cancel, ("id", team.Membership)),
                Cancel
            )
        );

        Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (refused.SqlState, refused.ConstraintName));
    }

    [Theory]
    [InlineData("'viewer'", "false", "now() + interval '72 hours'", "'The owner asked for help with an upload'", true)]
    [InlineData("'viewer'", "false", "now() + interval '73 hours'", "'The owner asked for help with an upload'", false)]
    [InlineData("'viewer'", "false", "null", "'The owner asked for help with an upload'", false)]
    [InlineData("'viewer'", "false", "now() + interval '1 hour'", "'help'", false)]
    [InlineData("'viewer'", "true", "now() + interval '1 hour'", "'The owner asked for help with an upload'", false)]
    [InlineData("'engineer'", "false", "now() + interval '1 hour'", "'The owner asked for help with an upload'", false)]
    public async Task ASupportMembershipHasOneShape(string role, string scoped, string endsAt, string reason, bool accepted)
    {
        var team = await OneTeam();
        var (person, user) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        Task Insert() =>
            SignIn(async connection =>
            {
                await connection.RunAsync("insert into account.user_account (id, email) values (@user, 'support@example.com')", Cancel, ("user", user));
                await connection.RunAsync("insert into team.person (team_id, id, name) values (@team, @person, 'Support')", Cancel, ("team", team.Team), ("person", person));
                await connection.RunAsync(
                    $"""
                    insert into team.membership (team_id, person_id, user_id, role, scoped, ends_at, support_reason, by_operator)
                    values (@team, @person, @user, {role}, {scoped}, {endsAt}, {reason}, true)
                    """,
                    Cancel,
                    ("team", team.Team),
                    ("person", person),
                    ("user", user)
                );
            });

        if (accepted)
        {
            await Insert();
        }
        else
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(Insert);
            Assert.Equal((PostgresErrorCodes.CheckViolation, "membership_support_shape"), (refused.SqlState, refused.ConstraintName));
        }
    }

    [Fact]
    public async Task EveryWriteToAMembershipLeavesAnAuditEntryInItsTransaction()
    {
        var team = await OneTeam();
        var actor = Guid.CreateVersion7();
        var (person, user, membership) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

        await SignIn(async connection =>
        {
            // Who acts is what the writer says of itself for the transaction.
            await connection.RunAsync("select set_config('audit.actor_id', @actor, true), set_config('audit.actor_kind', 'user', true)", Cancel, ("actor", actor.ToString()));
            await connection.RunAsync("insert into account.user_account (id, email) values (@user, 'driver@example.com')", Cancel, ("user", user));
            await connection.RunAsync("insert into team.person (team_id, id, name) values (@team, @person, 'A driver')", Cancel, ("team", team.Team), ("person", person));
            await connection.RunAsync(
                "insert into team.membership (team_id, id, person_id, user_id, role, scoped) values (@team, @id, @person, @user, 'driver', true)",
                Cancel,
                ("team", team.Team),
                ("id", membership),
                ("person", person),
                ("user", user)
            );
            await connection.RunAsync("update team.membership set role = 'engineer', scoped = false where id = @id", Cancel, ("id", membership));
        });
        await SignIn(connection => connection.RunAsync("delete from team.membership where id = @id", Cancel, ("id", membership)));

        Assert.Equal(
            $"""
            operator | - | team made | team | owner's person {team.Person}, invited by invitation {team.Invitation}
            user | {team.User} | membership made | membership | user {team.User}, person {team.Person}, role owner
            user | {actor} | membership made | membership | user {user}, person {person}, role driver, scoped
            user | {actor} | membership changed | membership | user {user}, person {person}, role engineer
            database role signin_role | - | membership removed | membership | user {user}, person {person}, role engineer
            """.ReplaceLineEndings("\n"),
            await Audit(team.Team)
        );

        // A write that is rolled back leaves no entry.
        await using var database = cluster.As(TestCluster.Logins.SignIn);
        await using (var connection = await database.OpenConnectionAsync(Cancel))
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
            await connection.RunAsync("update team.membership set scoped = false", Cancel);
            await transaction.RollbackAsync(Cancel);
        }

        Assert.Equal(5, (await Audit(team.Team)).Split('\n').Length);
    }

    [Fact]
    public async Task DeletingATeamsAnchorRowIsThePurgeOfItsRowsAndOfNoOtherTeams()
    {
        var a = await OneTeam();
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.AddMemberAsync(cluster, a, "An engineer", "engineer", Cancel);
        await using var look = cluster.AsSuperuser();
        var tables = await World.TeamTablesAsync(look, Cancel);

        await World.PlantRawFileAsync(cluster, a, Cancel);
        await World.PlantRawFileAsync(cluster, b, Cancel);

        // As the tables' owner, which row-level security is forced on like anyone.
        await World.AsAsync(
            cluster,
            TestCluster.Logins.Migrator,
            Roles.Migrator,
            async connection => Assert.Equal(1, await connection.RunAsync("delete from team.team where team_id = @team", Cancel, ("team", a.Team))),
            Cancel
        );

        foreach (var table in tables)
        {
            Assert.Equal(0L, await look.ScalarAsync<long>($"select count(*) from team.{table} where team_id = @team", Cancel, ("team", a.Team)));
            Assert.True(await look.ScalarAsync<long>($"select count(*) from team.{table} where team_id = @team", Cancel, ("team", b.Team)) > 0);
        }
    }

    [Theory]
    [InlineData("insert into account.user_account (email) values ('Owner@alpha.example')", PostgresErrorCodes.CheckViolation, "user_account_email_lower")]
    [InlineData("insert into account.user_account (email) values ('owner@alpha.example')", PostgresErrorCodes.UniqueViolation, "user_account_email_key")]
    [InlineData(
        "insert into account.sign_in (user_id, team_id, kind, credential_hash, expires_at) select user_id, team_id, kind, credential_hash, expires_at from account.sign_in",
        PostgresErrorCodes.UniqueViolation,
        "sign_in_credential_hash_key"
    )]
    [InlineData("update account.sign_in set credential_hash = 'short'", PostgresErrorCodes.CheckViolation, "sign_in_credential_hash_length")]
    [InlineData("update account.sign_in set user_id = uuidv7()", PostgresErrorCodes.ForeignKeyViolation, "sign_in_user_id_fkey")]
    [InlineData("delete from team.person", PostgresErrorCodes.RestrictViolation, "membership_person_fkey")]
    [InlineData(
        """
        insert into account.user_account (email) values ('viewer@alpha.example');
        insert into team.membership (team_id, person_id, user_id, role)
        select m.team_id, m.person_id, a.id, 'viewer' from team.membership m join account.user_account a on a.email = 'viewer@alpha.example'
        """,
        PostgresErrorCodes.UniqueViolation,
        "membership_person_key"
    )]
    public async Task AnAccountsAndAWayInsOwnRulesAreTheTables(string statement, string state, string constraint)
    {
        await OneTeam();
        await using var look = cluster.AsSuperuser();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel));

        Assert.Equal((state, constraint), (refused.SqlState, refused.ConstraintName));
    }

    [Fact]
    public async Task AnAccountDeletedTakesItsSignInsWithIt()
    {
        var team = await OneTeam();
        var (_, user) = await World.AddMemberAsync(cluster, team, "An engineer", "engineer", Cancel);
        await World.SignInAsync(cluster, team.Team, user, Cancel);

        await SignIn(connection => connection.RunAsync("delete from account.user_account where id = @user", Cancel, ("user", user)));

        await using var look = cluster.AsSuperuser();
        Assert.Equal(1L, await look.ScalarAsync<long>("select count(*) from account.sign_in", Cancel));
    }
}
