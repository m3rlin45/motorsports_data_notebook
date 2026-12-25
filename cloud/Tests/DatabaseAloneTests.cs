using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

// The database alone (#443 K10.4, the third check): what keeps one team's rows from another is in the database,
// and holds with no statement of the web server's. Each check is a transaction under the web server's own login
// and role that hands the guard a token's hash and then does what a careless or a hostile server might; every team
// table is asked, by name from the catalog, so a table added later is covered with no line written here.
[Collection(DatabaseCollection.Name)]
public sealed class DatabaseAloneTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<(TeamOf A, TeamOf B)> TwoTeams()
    {
        await World.DeployAsync(cluster, Cancel);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.PlantRawFileAsync(cluster, a, Cancel);
        await World.PlantRawFileAsync(cluster, b, Cancel);
        return (a, b);
    }

    private static async Task<(long Own, long Others)> Rows(NpgsqlConnection connection, string table, Guid team)
    {
        await using var command = new NpgsqlCommand(
            $"select count(*) filter (where team_id = @team), count(*) filter (where team_id <> @team) from team.{table}",
            connection
        );
        command.Parameters.AddWithValue("team", team);
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        await reader.ReadAsync(Cancel);
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static Task<string> Print(NpgsqlDataSource look, string table, Guid team) =>
        look.ScalarAsync<string>(
            $"select coalesce(string_agg(t::text, E'\\n' order by t::text), '') from team.{table} t where team_id = @team",
            Cancel,
            ("team", team)
        );

    [Theory]
    [InlineData("enter", "browser")]
    [InlineData("enter_client", "client")]
    public async Task EnteredForATeamEveryTeamTableShowsThatTeamsRowsAndNoOther(string entry, string kind)
    {
        var (a, b) = await TwoTeams();
        a = a with { Hash = await World.SignInAsync(cluster, a.Team, a.User, Cancel, kind) };
        b = b with { Hash = await World.SignInAsync(cluster, b.Team, b.User, Cancel, kind) };
        await using var look = cluster.AsSuperuser();
        var tables = await World.TeamTablesAsync(look, Cancel);
        Assert.Contains("membership", tables);

        foreach (var table in tables)
        {
            // The test means something only where both teams have rows: a new team table adds
            // its rows to what World makes.
            await using (var all = await look.OpenConnectionAsync(Cancel))
            {
                var (ofA, others) = await Rows(all, table, a.Team);
                Assert.True(ofA > 0 && others > 0, $"team.{table} needs rows of both teams for this test.");
            }

            if (table == "device")
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                    World.AsServerAsync(cluster, a.Hash, connection => Rows(connection, table, a.Team), Cancel, entry)
                );
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
                continue;
            }

            var seen = await World.AsServerAsync(cluster, a.Hash, connection => Rows(connection, table, a.Team), Cancel, entry);
            Assert.True(seen.Own > 0, $"team.{table}: an entered request sees none of its own team's rows.");
            Assert.Equal(0, seen.Others);

            var other = await World.AsServerAsync(cluster, b.Hash, connection => Rows(connection, table, b.Team), Cancel, entry);
            Assert.True(other.Own > 0);
            Assert.Equal(0, other.Others);
        }
    }

    public static readonly TheoryData<string, string> Toward = new()
    {
        { "delete the other team's rows", "delete from team.{0} where team_id = @b" },
        { "delete every row", "delete from team.{0}" },
        { "move its own rows to the other team", "update team.{0} set team_id = @b where team_id = @a" },
        { "claim the other team's rows", "update team.{0} set team_id = @a where team_id = @b" },
        {
            "write a row of its own under the other team",
            """
            insert into team.{0}
            select (jsonb_populate_record(null::team.{0}, to_jsonb(t) || jsonb_build_object('team_id', @b, 'id', uuidv7()))).*
            from team.{0} t limit 1
            """
        },
        { "lock the other team's rows", "select 1 from team.{0} where team_id = @b for update" },
    };

    [Theory]
    [MemberData(nameof(Toward))]
    public async Task EnteredForATeamNoStatementReachesAnotherTeamsRows(string what, string statement)
    {
        var (a, b) = await TwoTeams();
        await using var look = cluster.AsSuperuser();

        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            var before = await Print(look, table, b.Team);
            Assert.NotEqual("", before);

            await using (var database = cluster.As(TestCluster.Logins.Server, errorDetail: true))
            await using (var connection = await database.OpenConnectionAsync(Cancel))
            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                await World.EnterAsync(connection, a.Hash, Cancel);
                try
                {
                    // Contents do not show a lock, and the commit releases it: so no row of the other
                    // team's comes back, and before the commit a second connection can lock them all.
                    Assert.Null(
                        await connection.ScalarAsync<object?>(string.Format(statement, table), Cancel, ("a", a.Team), ("b", b.Team))
                    );
                    var locked = await look.ScalarAsync<long>(
                        $"""
                        select (select count(*) from team.{table} where team_id = @b)
                             - (select count(*) from (select from team.{table} where team_id = @b for update skip locked) free)
                        """,
                        Cancel,
                        ("b", b.Team)
                    );
                    Assert.True(locked == 0, $"team.{table}, to {what}: {locked} of the other team's rows are locked.");
                    await transaction.CommitAsync(Cancel);
                }
                catch (PostgresException refused)
                {
                    // Refused for want of the right or by the policy's check; or, where the
                    // statement is allowed on the request's own rows, by a key of theirs (a
                    // person a membership points at is not deleted). Never for another reason,
                    // which would be the statement's own mistake.
                    Assert.True(
                        refused.SqlState is PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.RestrictViolation,
                        $"team.{table}, to {what}: {refused.SqlState} {refused.MessageText}"
                    );
                }
            }

            Assert.Equal(before, await Print(look, table, b.Team));
        }
    }

    [Fact]
    public async Task EnteredForATeamARowsTeamCannotBeWrittenInAnyTable()
    {
        var (a, _) = await TwoTeams();
        await using var look = cluster.AsSuperuser();

        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                World.AsServerAsync(
                    cluster,
                    a.Hash,
                    connection => connection.RunAsync($"update team.{table} set team_id = team_id", Cancel),
                    Cancel
                )
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    public async Task WithNothingEnteredEveryTeamTableIsEmptyAndTakesNoRow()
    {
        var (a, _) = await TwoTeams();
        await using var look = cluster.AsSuperuser();

        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            if (table == "device")
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                    World.AsServerAsync(cluster, null, connection => Rows(connection, table, a.Team), Cancel)
                );
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
                continue;
            }

            var seen = await World.AsServerAsync(cluster, null, connection => Rows(connection, table, a.Team), Cancel);
            Assert.Equal((0, 0), seen);
        }

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsServerAsync(
                cluster,
                null,
                connection =>
                    connection.RunAsync(
                        "insert into team.person (team_id, name) values (@team, 'nobody')",
                        Cancel,
                        ("team", a.Team)
                    ),
                Cancel
            )
        );
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task TheWebServersLoginReachesNothingUntilItTakesItsRoleAndCanTakeNoOther()
    {
        await TwoTeams();
        await using var database = cluster.As(TestCluster.Logins.Server);

        foreach (
            var statement in new[]
            {
                "select count(*) from team.person",
                "select * from guard.enter(sha256('x'))",
                "select * from guard.enter_client(sha256('x'))",
                $"set role {Roles.SignIn}",
                $"set role {Roles.Migrator}",
                $"set role {Roles.GuardOwner}",
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => database.RunAsync(statement, Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    public async Task TheWebServersRoleIsRefusedWhatIsNotItsOwn()
    {
        string[] statements =
        [
            "select count(*) from account.sign_in",
            "select count(*) from account.user_account",
            "select count(*) from operator.team",
            "select count(*) from account.credential",
            "select count(*) from account.webauthn_ceremony",
            "select count(*) from account.page_pass",
            "select count(*) from account.auth_code",
            "select count(*) from account.user_security_event",
            "select count(*) from account.recovery",
            "select count(*) from account.address_change",
            "select birth_date from account.user_account",
            "select country from account.user_account",
            // An invitation it reads without its token's hash, and writes none (#434 B4).
            "select token_hash from team.device",
            "select session_url from team.device_upload",
            "select sha256 from team.device_upload",
            "select token_hash from team.invitation",
            "select * from team.invitation",
            "select count(*) from team.invitation where token_hash = sha256('x')",
            "insert into team.invitation (team_id, email, role, token_hash, expires_at) "
                + "values (guard.team_id(), 'friend@example.com', 'owner', sha256('x'), now() + interval '1 day')",
            "update team.invitation set expires_at = now() + interval '1 year'",
            "update team.invitation set accepted_at = null",
            "update team.invitation set revoked_at = now()",
            "update team.invitation set scoped = true",
            "update team.invitation set invited_by = person_id",
            "update team.invitation set guardian_consent_at = now()",
            "delete from team.invitation",
            "select * from guard.resolve(sha256('x'))",
            "select guard.touch(uuidv7())",
            "select guard.stamp()",
            "insert into team.membership select * from team.membership",
            "update team.membership set role = 'owner'",
            "update team.membership set guardian_consent_at = now(), guardian_consent_by = person_id",
            "delete from team.membership",
            "insert into team.team values (uuidv7())",
            "delete from team.team",
            "update team.audit_outbox set detail = 'nothing happened'",
            "delete from team.audit_outbox",
            "truncate team.person",
            "create table team.mine (id integer)",
            "alter table team.person disable row level security",
        ];

        var (a, _) = await TwoTeams();

        await Assert.AllAsync(statements, async statement =>
        {
            var refused = await World.AsServerAsync(
                cluster,
                a.Hash,
                connection => Assert.ThrowsAsync<PostgresException>(() => connection.RunAsync(statement, Cancel)),
                Cancel
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        });
    }

    [Fact]
    public async Task TheWebServersRoleReadsItsTeamsInvitationsWithoutTheirHash()
    {
        var (a, _) = await TwoTeams();

        var seen = await World.AsServerAsync(
            cluster,
            a.Hash,
            connection =>
                connection.ScalarAsync<string>(
                    """
                    select string_agg(
                        format('%s %s %s %s %s %s %s %s %s', id, role, person_id, email is null, accepted_at is not null,
                            invited_by is null, revoked_at is null, scoped, guardian_consent_at is null), ',')
                    from team.invitation
                    """,
                    Cancel
                ),
            Cancel
        );

        Assert.Equal($"{a.Invitation} owner {a.Person} t t t t f t", seen);
    }

    [Fact]
    public async Task TheWebServersRoleWritesItsOwnTeamsOrdinaryRowsAndAddsToTheAuditOutbox()
    {
        var (a, _) = await TwoTeams();

        var written = await World.AsServerAsync(
            cluster,
            a.Hash,
            async connection =>
            {
                var made = await connection.RunAsync(
                    "insert into team.person (team_id, name) values (@team, 'A driver')",
                    Cancel,
                    ("team", a.Team)
                );
                var renamed = await connection.RunAsync("update team.person set name = 'The driver' where name = 'A driver'", Cancel);
                var removed = await connection.RunAsync("delete from team.person where name = 'The driver'", Cancel);
                var told = await connection.RunAsync(
                    "insert into team.audit_outbox (team_id, actor_kind, action) values (@team, 'user', 'a thing done')",
                    Cancel,
                    ("team", a.Team)
                );
                return (made, renamed, removed, told);
            },
            Cancel
        );

        Assert.Equal((1, 1, 1, 1), written);
    }

    [Fact]
    public async Task TheSignInServicesRoleCannotEnterATeamOrReadItsOrdinaryRowsBeyondPeople()
    {
        var (a, _) = await TwoTeams();

        long read = 0;
        await World.AsSignInAsync(cluster, async connection => read = await connection.ScalarAsync<long>("select count(*) from team.audit_outbox", Cancel), Cancel);
        Assert.True(read >= 2);
        foreach (
            var statement in new[]
            {
                "select * from guard.enter(@hash)",
                "select * from guard.enter_client(@hash)",
                "select guard.team_id()",
                "update team.audit_outbox set detail = 'nothing happened'",
                "delete from team.audit_outbox",
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                World.AsSignInAsync(cluster, connection => connection.RunAsync(statement, Cancel, ("hash", a.Hash)), Cancel)
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }
}
