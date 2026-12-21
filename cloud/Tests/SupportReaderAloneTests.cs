using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The database alone for the support reader (#434 B9, step 3; #443 K10.4): the one role that
/// reads across what the web server's guard keeps apart. Each test signs in under the reader's
/// own login, on the one connection its limit allows, with a committed entry for team A, and
/// does what a careless or a hostile reader might; every team table is asked, by name from the
/// catalog, so a table added later is covered with no line written here.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SupportReaderAloneTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Two teams, the reader's login dressed by the deploy, and its entry for team A.</summary>
    private async Task<(TeamOf A, TeamOf B, NpgsqlDataSource Database, NpgsqlConnection Reader)> EnteredForA()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var database = cluster.As(TestCluster.Reader, errorDetail: true);
        var reader = await database.OpenConnectionAsync(Cancel);
        await World.EnterAsReaderAsync(reader, a.Team, Cancel);
        return (a, b, database, reader);
    }

    /// <summary>How many rows of a table are a team's, and how many are another's.</summary>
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

    /// <summary>Every row of a team's in a table, as text: to see that nothing changed.</summary>
    private static Task<string> Print(NpgsqlDataSource look, string table, Guid team) =>
        look.ScalarAsync<string>(
            $"select coalesce(string_agg(t::text, E'\\n' order by t::text), '') from team.{table} t where team_id = @team",
            Cancel,
            ("team", team)
        );

    [Fact]
    public async Task EnteredForATeamEveryTeamTableShowsThatTeamsRowsAndNoOther()
    {
        var (a, _, database, reader) = await EnteredForA();
        await using var _database = database;
        await using var _reader = reader;
        await using var look = cluster.AsSuperuser();
        var tables = await World.TeamTablesAsync(look, Cancel);
        Assert.Contains("audit_outbox", tables);

        foreach (var table in tables)
        {
            // The test means something only where both teams have rows.
            await using (var all = await look.OpenConnectionAsync(Cancel))
            {
                var (ofA, others) = await Rows(all, table, a.Team);
                Assert.True(ofA > 0 && others > 0, $"team.{table} needs rows of both teams for this test.");
            }

            var seen = await World.AsReaderAsync(reader, connection => Rows(connection, table, a.Team), Cancel);
            Assert.True(seen.Own > 0, $"team.{table}: the reader sees none of the entered team's rows.");
            Assert.Equal(0, seen.Others);
        }
    }

    /// <summary>
    /// What a reader might send toward a team's rows, A's or B's: each refused for want of the
    /// right, whatever the policy would let it see. <c>{0}</c> is the table.
    /// </summary>
    public static readonly TheoryData<string, string> Writes = new()
    {
        { "copy its rows", "insert into team.{0} select * from team.{0}" },
        { "write a row's team", "update team.{0} set team_id = team_id" },
        { "delete its rows", "delete from team.{0}" },
        { "empty the table", "truncate team.{0}" },
        { "lock the rows it reads", "select 1 from team.{0} for share" },
    };

    [Theory]
    [MemberData(nameof(DatabaseAloneTests.Toward), MemberType = typeof(DatabaseAloneTests))]
    [MemberData(nameof(Writes))]
    public async Task EnteredForATeamTheReaderWritesNothingInAnyTeamTable(string what, string statement)
    {
        var (a, b, database, reader) = await EnteredForA();
        await using var _database = database;
        await using var _reader = reader;
        await using var look = cluster.AsSuperuser();

        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            var (beforeA, beforeB) = (await Print(look, table, a.Team), await Print(look, table, b.Team));

            // Committed, so that a statement that got through would show.
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                World.AsReaderAsync(
                    reader,
                    connection => connection.RunAsync(string.Format(statement, table), Cancel, ("a", a.Team), ("b", b.Team)),
                    Cancel,
                    commit: true
                )
            );

            Assert.True(
                refused.SqlState == PostgresErrorCodes.InsufficientPrivilege,
                $"team.{table}, to {what}: {refused.SqlState} {refused.MessageText}"
            );
            Assert.Equal((beforeA, beforeB), (await Print(look, table, a.Team), await Print(look, table, b.Team)));
        }
    }

    [Fact]
    public async Task TheReadersRoleReachesNothingInAccountOrOperatorAndNoFunctionButItsTwo()
    {
        string[] statements =
        [
            "select count(*) from account.user_account",
            // An account's birth date and country are the account's (#434 B7).
            "select birth_date from account.user_account",
            "select country from account.user_account",
            "select count(*) from account.sign_in",
            "select count(*) from account.sign_in_use",
            "select count(*) from account.credential",
            "select count(*) from account.webauthn_ceremony",
            "select count(*) from account.page_pass",
            "select count(*) from account.auth_code",
            "select count(*) from account.user_security_event",
            "select count(*) from account.recovery",
            "select count(*) from account.address_change",
            "select count(*) from operator.team",
            // A way in's token hash, which only the sign-in service reads (#434 B4).
            "select token_hash from team.invitation",
            "select * from team.invitation",
            "select count(*) from team.invitation where token_hash = sha256('x')",
            "select count(*) from team.invitation t where t::text like '%'",
            // Its own entries are the guard's to read and to write.
            "select count(*) from operator.support_entry",
            "insert into operator.support_entry (team_id, reason, login, entered_at, ends_at) "
                + "values (@b, 'written by the reader itself', session_user, now() - interval '1 minute', now() + interval '1 day')",
            "update operator.support_entry set ends_at = ends_at + interval '1 day'",
            // The web server's way in, and the guard's own functions.
            "select * from guard.enter(sha256('x'))",
            "select guard.team_id()",
            "select * from guard.resolve(sha256('x'))",
            "select guard.touch(uuidv7())",
            "select guard.stamp()",
            "create table team.mine (id integer)",
            "create temporary table mine (id integer)",
            "alter table team.person disable row level security",
        ];

        var (_, b, database, reader) = await EnteredForA();
        await using var _database = database;
        await using var _reader = reader;

        await Assert.AllAsync(statements, async statement =>
        {
            var refused = await World.AsReaderAsync(
                reader,
                connection => Assert.ThrowsAsync<PostgresException>(() => connection.RunAsync(statement, Cancel, ("b", b.Team))),
                Cancel
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        });
    }

    /// <summary>
    /// The entered team's invitations it reads, every column but the token's hash: who invited,
    /// the revocation, the scope and the consent with the rest.
    /// </summary>
    [Fact]
    public async Task TheReaderReadsTheEnteredTeamsInvitationsWithoutTheirHash()
    {
        var (a, _, database, reader) = await EnteredForA();
        await using var _database = database;
        await using var _reader = reader;

        var seen = await World.AsReaderAsync(
            reader,
            connection =>
                connection.ScalarAsync<string>(
                    """
                    select string_agg(
                        format('%s %s %s %s %s %s %s %s %s %s', team_id, id, role, person_id, email is null, accepted_at is not null,
                            invited_by is null, revoked_at is null, scoped, guardian_consent_at is null), ',')
                    from team.invitation
                    where created_at <= now() and expires_at > created_at
                    """,
                    Cancel
                ),
            Cancel
        );

        Assert.Equal($"{a.Team} {a.Invitation} owner {a.Person} t t t t f t", seen);
    }

    /// <summary>
    /// The reader's login itself reaches nothing; it can become the support role and no other
    /// role of ours, and cannot be another login. Cloud SQL's role for people it can become, as
    /// any member can: that role holds nothing (the catalog test), so it reaches nothing either.
    /// </summary>
    [Fact]
    public async Task TheReadersLoginReachesNothingUntilItTakesItsRoleAndCanTakeNoOther()
    {
        var (a, _, database, reader) = await EnteredForA();
        await using var _database = database;
        await using var _reader = reader;

        foreach (
            var statement in new[]
            {
                "select count(*) from team.person",
                "select guard.support_team_id()",
                "select guard.support_enter(@a, 'entered without the role')",
                $"set role {Roles.Team}",
                $"set role {Roles.SignIn}",
                $"set role {Roles.Migrator}",
                $"set role {Roles.GuardOwner}",
                $"set role {TestCluster.Admin}",
                $"set session authorization \"{TestCluster.Logins.Server}\"",
                $"set session authorization \"{TestCluster.Logins.Setup}\"",
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => reader.RunAsync(statement, Cancel, ("a", a.Team)));
            Assert.True(refused.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{statement}: {refused.SqlState} {refused.MessageText}");
        }

        await using (var transaction = await reader.BeginTransactionAsync(Cancel))
        {
            await reader.RunAsync($"set local role {Catalog.PersonLogins}", Cancel);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => reader.RunAsync("select count(*) from team.person", Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }

        // The support role it takes is held with no right to give it, and nothing comes to the
        // login by being its member.
        Assert.Equal(
            "f,f,f",
            await reader.ScalarAsync<string>(
                $"""
                select concat_ws(',', pg_has_role(session_user, '{Roles.Support}', 'usage'),
                    pg_has_role(session_user, '{Roles.Support}', 'member with admin option'),
                    has_schema_privilege(session_user, '{Roles.TeamSchema}', 'usage'))
                """,
                Cancel
            )
        );
    }

    /// <summary>
    /// The reader's login has one connection: a second session waits on nothing and is refused,
    /// so the reader cannot hold an entry's transaction open beside another.
    /// </summary>
    [Fact]
    public async Task TheReadersLoginHasOneConnection()
    {
        var (_, _, database, reader) = await EnteredForA();
        await using var _database = database;
        await using var _reader = reader;
        await using var second = cluster.As(TestCluster.Reader, signedIn: false);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => second.ScalarAsync<int>("select 1", Cancel));

        Assert.Equal(PostgresErrorCodes.TooManyConnections, refused.SqlState);
    }
}
