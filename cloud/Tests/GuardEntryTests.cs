using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class GuardEntryTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<TeamOf> OneTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, "alpha", Cancel);
    }

    private static Task<long> People(NpgsqlConnection connection) =>
        connection.ScalarAsync<long>("select count(*) from team.person", Cancel);

    [Fact]
    public async Task AnEntryAnswersWhoTheUserIsInTheTeam()
    {
        var team = await OneTeam();

        var answer = await World.AsServerAsync(
            cluster,
            null,
            async connection =>
            {
                await using var command = new NpgsqlCommand("select person_id, role, scoped, fresh from guard.enter(@hash)", connection);
                command.Parameters.AddWithValue("hash", team.Hash);
                await using var reader = await command.ExecuteReaderAsync(Cancel);
                Assert.True(await reader.ReadAsync(Cancel));
                return (reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3));
            },
            Cancel
        );

        Assert.Equal((team.Person, "owner", false, false), answer);
    }

    [Theory]
    [InlineData("now()", true)]
    [InlineData("now() - interval '4 minutes'", true)]
    [InlineData("now() - interval '6 minutes'", false)]
    [InlineData("null", false)]
    public async Task AnEntryIsFreshForFiveMinutesAfterAnAssertion(string assertedAt, bool fresh)
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync($"update account.sign_in set asserted_at = {assertedAt}", Cancel);

        var answer = await World.AsServerAsync(
            cluster,
            null,
            connection => connection.ScalarAsync<bool>("select fresh from guard.enter(@hash)", Cancel, ("hash", team.Hash)),
            Cancel
        );

        Assert.Equal(fresh, answer);
    }

    [Theory]
    [InlineData("a token nobody was given", "update account.sign_in set credential_hash = sha256(convert_to('another ' || id, 'UTF8'))")]
    [InlineData("an expired sign-in", "update account.sign_in set expires_at = now() - interval '1 second'")]
    [InlineData("a revoked sign-in", "update account.sign_in set revoked_at = now()")]
    [InlineData("a sign-in whose row is gone", "delete from account.sign_in")]
    [InlineData("a sign-in last used 31 days ago", "update account.sign_in_use set last_seen_at = now() - interval '31 days'")]
    [InlineData("a sign-in with no record of its use", "delete from account.sign_in_use")]
    [InlineData("a membership that has ended", "update team.membership set ends_at = now() - interval '1 second' where role = 'engineer'")]
    [InlineData("a member removed from the team", "delete from team.membership where role = 'engineer'")]
    // The person removed and the membership left open: the schema holds removed_at to nothing,
    // an owner's person included, and the guard refuses the member all the same.
    [InlineData("a member whose person the team has removed", "update team.person set removed_at = now() where name = 'An engineer'")]
    [InlineData("a suspended team", "update operator.team set status = 'suspended', status_reason = 'unpaid'")]
    [InlineData("a team in a state the guard does not know", "update operator.team set status = 'archived'")]
    [InlineData("a team struck from the registry", "delete from operator.team")]
    public async Task ATokenThatStandsForNothingIsRefusedAndSeesNothing(string what, string ended)
    {
        var owner = await OneTeam();
        var (_, user) = await World.AddMemberAsync(cluster, owner, "An engineer", "engineer", Cancel);
        var team = owner with { Hash = await World.SignInAsync(cluster, owner.Team, user, Cancel) };
        Assert.Equal(2, await World.AsServerAsync(cluster, team.Hash, People, Cancel));
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(ended, Cancel);
        }

        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => World.EnterAsync(connection, team.Hash, Cancel));
            Assert.True(refused.SqlState == "28000" && refused.MessageText == "guard: refused", $"{what}: {refused.MessageText}");
        }

        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await World.EnterAsync(connection, null, Cancel);
            Assert.Equal(0, await People(connection));
            Assert.True(await connection.ScalarAsync<bool>("select guard.team_id() is null", Cancel));
        }
    }

    private async Task<int> AsWebServer(byte[] hash, string statement)
    {
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await World.EnterAsync(connection, hash, Cancel);
        var rows = await connection.RunAsync(statement, Cancel);
        await transaction.CommitAsync(Cancel);
        return rows;
    }

    private async Task Refused(byte[] hash)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => World.AsServerAsync(cluster, hash, People, Cancel));
        Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));
    }

    [Fact]
    public async Task TheWebServerCanShutAMemberOutByTheirPersonAndNeverAdmitOne()
    {
        var owner = await OneTeam();
        var (_, user) = await World.AddMemberAsync(cluster, owner, "An engineer", "engineer", Cancel);
        var engineer = await World.SignInAsync(cluster, owner.Team, user, Cancel);
        // The owner's request writing the engineer's person, as the web server would.
        async Task Removed(string at) =>
            Assert.Equal(1, await AsWebServer(owner.Hash, $"update team.person set removed_at = {at} where name = 'An engineer'"));
        Assert.Equal(2, await World.AsServerAsync(cluster, engineer, People, Cancel));

        await Removed("now()");
        await Refused(engineer);

        await Removed("null");
        Assert.Equal(2, await World.AsServerAsync(cluster, engineer, People, Cancel));

        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "update team.membership set ends_at = now() - interval '1 second' where team_id = @team and user_id = @user",
                Cancel,
                ("team", owner.Team),
                ("user", user)
            );
        }

        await Refused(engineer);
        await Removed("now()");
        await Refused(engineer);
        await Removed("null");
        await Refused(engineer);
    }

    [Fact]
    public async Task TheTeamsNameIsTheEnteredTeamsAndNothingWithoutAnEntry()
    {
        await World.DeployAsync(cluster, Cancel);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        static Task<string> Name(NpgsqlConnection connection) =>
            connection.ScalarAsync<string>("select coalesce(guard.team_name(), '(nothing)')", Cancel);

        Assert.Equal("alpha", await World.AsServerAsync(cluster, a.Hash, Name, Cancel));
        Assert.Equal("bravo", await World.AsServerAsync(cluster, b.Hash, Name, Cancel));
        Assert.Equal("(nothing)", await World.AsServerAsync(cluster, null, Name, Cancel));
    }

    [Fact]
    public async Task TheTeamsNameIsNothingOnceTheSignInIsRevokedWhileTheRequestRuns()
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();

        await World.AsServerAsync(
            cluster,
            team.Hash,
            async connection =>
            {
                Assert.Equal("alpha", await connection.ScalarAsync<string>("select guard.team_name()", Cancel));

                await look.RunAsync("update account.sign_in set revoked_at = now()", Cancel);

                Assert.True(await connection.ScalarAsync<bool>("select guard.team_name() is null", Cancel));
                return 0;
            },
            Cancel
        );
    }

    [Fact]
    public async Task NeitherTheSignInServiceNorTheSupportReaderMayAskTheTeamsName()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);

        var signIn = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsSignInAsync(cluster, connection => connection.RunAsync("select guard.team_name()", Cancel), Cancel)
        );
        await using var readers = cluster.As(TestCluster.Reader, errorDetail: true);
        await using var reader = await readers.OpenConnectionAsync(Cancel);
        await World.EnterAsReaderAsync(reader, team.Team, Cancel);
        var support = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsReaderAsync(reader, connection => connection.RunAsync("select guard.team_name()", Cancel), Cancel)
        );

        Assert.Equal((PostgresErrorCodes.InsufficientPrivilege, "permission denied for schema guard"), (signIn.SqlState, signIn.MessageText));
        Assert.Equal((PostgresErrorCodes.InsufficientPrivilege, "permission denied for function team_name"), (support.SqlState, support.MessageText));
    }

    [Theory]
    [InlineData("null::bytea")]
    [InlineData("''::bytea")]
    [InlineData("'\\x00'::bytea")]
    [InlineData("sha512('x')")]
    public async Task AHashOfTheWrongShapeIsRefused(string hash)
    {
        await OneTeam();

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsServerAsync(cluster, null, connection => connection.RunAsync($"select * from guard.enter({hash})", Cancel), Cancel)
        );

        Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));
    }

    [Theory]
    [InlineData("update account.sign_in set revoked_at = now()")]
    [InlineData("delete from team.membership")]
    [InlineData("update operator.team set status = 'suspended'")]
    public async Task ASignInEndedWhileARequestRunsIsSeenAtTheRequestsNextStatement(string ended)
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();

        await World.AsServerAsync(
            cluster,
            team.Hash,
            async connection =>
            {
                Assert.Equal(1, await People(connection));

                await look.RunAsync(ended, Cancel);

                Assert.Equal(0, await People(connection));
                var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                    connection.RunAsync("insert into team.person (team_id, name) values (@team, 'late')", Cancel, ("team", team.Team))
                );
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
                return 0;
            },
            Cancel
        );
    }

    [Theory]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task ATransactionThatWouldNotSeeASignInEndIsRefused(System.Data.IsolationLevel level)
    {
        var team = await OneTeam();
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(level, Cancel);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => World.EnterAsync(connection, team.Hash, Cancel));

        Assert.Equal(("28000", "guard: the transaction is not READ COMMITTED"), (refused.SqlState, refused.MessageText));
    }

    [Theory]
    [InlineData("browser", "enter", "enter")]
    [InlineData("cli", "enter_cli", "enter_cli")]
    [InlineData("cli", "enter_cli", "enter")]
    [InlineData("uploader", "enter_uploader", "enter")]
    public async Task ARequestEntersOnce(string kind, string entry, string again)
    {
        await World.DeployAsync(cluster, Cancel);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);

        var first = await World.SignInAsync(cluster, a.Team, a.User, Cancel, kind);

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsServerAsync(cluster, first, connection => connection.RunAsync($"select * from guard.{again}(@hash)", Cancel, ("hash", b.Hash)), Cancel, entry)
        );

        Assert.Equal(("28000", "guard: already entered"), (refused.SqlState, refused.MessageText));
    }

    [Fact]
    public async Task WhatOneTransactionKeptIsDeadInTheNextOnTheSameConnection()
    {
        var team = await OneTeam();
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);
        string kept;
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await World.EnterAsync(connection, team.Hash, Cancel);
            Assert.Equal(1, await People(connection));
            kept = await connection.ScalarAsync<string>("select current_setting('guard.entered')", Cancel);
            await transaction.CommitAsync(Cancel);
        }

        await connection.RunAsync("select set_config('guard.entered', @kept, false)", Cancel, ("kept", kept));

        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await World.EnterAsync(connection, null, Cancel);
            Assert.Equal(kept, await connection.ScalarAsync<string>("select current_setting('guard.entered')", Cancel));
            Assert.True(await connection.ScalarAsync<bool>("select guard.team_id() is null", Cancel));
            Assert.Equal(0, await People(connection));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("anything")]
    [InlineData("{0}")]
    [InlineData("{0}{1}")]
    [InlineData("{0}zz{1}")]
    public async Task AValueTheServerWroteItselfAdmitsItToNothingWithoutAGoodToken(string forged)
    {
        await OneTeam();

        var seen = await World.AsServerAsync(
            cluster,
            null,
            async connection =>
            {
                // The transaction's own stamp, which the server could work out, and the hash
                // of a token nobody was given.
                var stamp = await connection.ScalarAsync<string>(
                    "select to_char(now() at time zone 'utc', 'YYYYMMDDHH24MISSUS') || '|'",
                    Cancel
                );
                var value = string.Format(forged, stamp, Convert.ToHexStringLower(World.MadeUp()));
                await connection.RunAsync("select set_config('guard.entered', @value, true)", Cancel, ("value", value));
                return await People(connection);
            },
            Cancel
        );

        Assert.Equal(0, seen);
    }

    [Theory]
    [InlineData(System.Data.IsolationLevel.RepeatableRead)]
    [InlineData(System.Data.IsolationLevel.Serializable)]
    public async Task AGoodValueTheServerWroteItselfAdmitsNothingInATransactionThatWouldNotSeeASignInEnd(System.Data.IsolationLevel level)
    {
        var team = await OneTeam();
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);

        async Task Forge()
        {
            await World.EnterAsync(connection, null, Cancel);
            var stamp = await connection.ScalarAsync<string>("select to_char(now() at time zone 'utc', 'YYYYMMDDHH24MISSUS') || '|'", Cancel);
            await connection.RunAsync(
                "select set_config('guard.entered', @value, true)",
                Cancel,
                ("value", stamp + Convert.ToHexStringLower(team.Hash))
            );
        }

        await using (var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, Cancel))
        {
            await Forge();
            Assert.Equal(team.Team, await connection.ScalarAsync<Guid>("select guard.team_id()", Cancel));
            Assert.Equal(1, await People(connection));
        }

        await using (var transaction = await connection.BeginTransactionAsync(level, Cancel))
        {
            await Forge();
            Assert.True(await connection.ScalarAsync<bool>("select guard.team_id() is null", Cancel));
            Assert.Equal(0, await People(connection));
        }
    }

    // The one row of the team that every kind of sign-in may read.
    private static Task<long> Teams(NpgsqlConnection connection) =>
        connection.ScalarAsync<long>("select count(*) from team.team", Cancel);

    private Task<long> TeamsKept(string mark, byte[] hash) =>
        World.AsServerAsync(
            cluster,
            null,
            async connection =>
            {
                await World.KeepAsync(connection, mark, hash, Cancel);
                return await Teams(connection);
            },
            Cancel
        );

    [Theory]
    [InlineData("enter", "browser", "", "cli|", "cli")]
    [InlineData("enter", "browser", "", "uploader|", "uploader")]
    [InlineData("enter_cli", "cli", "cli|", "", "browser")]
    [InlineData("enter_cli", "cli", "cli|", "uploader|", "uploader")]
    [InlineData("enter_uploader", "uploader", "uploader|", "", "browser")]
    [InlineData("enter_uploader", "uploader", "uploader|", "cli|", "cli")]
    public async Task AnEntryAdmitsItsOwnKindAloneAndSoDoesWhatItKeeps(string entry, string kind, string mark, string otherMark, string otherKind)
    {
        var team = await OneTeam();
        var own = await World.SignInAsync(cluster, team.Team, team.User, Cancel, kind);
        var other = await World.SignInAsync(cluster, team.Team, team.User, Cancel, otherKind);

        Assert.Equal(1, await World.AsServerAsync(cluster, own, Teams, Cancel, entry));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => World.AsServerAsync(cluster, other, Teams, Cancel, entry));
        Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));

        Assert.Equal((1, 0, 0), (await TeamsKept(mark, own), await TeamsKept(otherMark, own), await TeamsKept(mark, other)));
    }

    [Theory]
    [InlineData("enter", "browser", 30)]
    [InlineData("enter_cli", "cli", 30)]
    [InlineData("enter_uploader", "uploader", 180)]
    public async Task ASignInIsRefusedOnceItsKindsIdleDaysArePast(string entry, string kind, int days)
    {
        var team = await OneTeam();
        var hash = await World.SignInAsync(cluster, team.Team, team.User, Cancel, kind);
        await using var look = cluster.AsSuperuser();
        async Task<bool> AdmittedAfter(int idle)
        {
            await look.RunAsync($"update account.sign_in_use set last_seen_at = now() - interval '{idle} days'", Cancel);
            return await Record.ExceptionAsync(() => World.AsServerAsync(cluster, hash, _ => Task.FromResult(0), Cancel, entry)) is null;
        }

        Assert.Equal((true, false), (await AdmittedAfter(days - 1), await AdmittedAfter(days + 1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AClientsLastUseIsRecordedAndOneThatOnlyReadsCannotWrite(bool readOnly)
    {
        var team = await OneTeam();
        await World.PlantRawFileAsync(cluster, team, Cancel);
        var client = await World.SignInAsync(cluster, team.Team, team.User, Cancel, "cli", readOnly);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync("update account.sign_in_use set last_seen_at = now() - interval '25 hours'", Cancel);
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);

        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await World.EnterAsync(connection, client, Cancel, "enter_cli");
            Assert.Equal(1, await People(connection));
            await transaction.CommitAsync(Cancel);
        }

        Assert.True(
            await look.ScalarAsync<bool>(
                "select u.last_seen_at > now() - interval '1 minute' from account.sign_in_use u join account.sign_in s on s.id = u.sign_in_id where s.kind = 'cli'",
                Cancel
            )
        );
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await World.EnterAsync(connection, client, Cancel, "enter_cli");
            var changed = 0;
            var refused = await Record.ExceptionAsync(async () => changed = await connection.RunAsync("update team.raw_file set state = 'closed'", Cancel));
            Assert.Equal(readOnly ? (PostgresErrorCodes.ReadOnlySqlTransaction, 0) : (null, 1), ((refused as PostgresException)?.SqlState, changed));
        }
    }

    // The entry passed over, by a server that has been taken over (#1158): in a transaction that writes, and in one that
    // turns read-only inside the writing statement, where a row's keys refuse an insert to anyone. The same statements
    // write for a client that may.
    [Theory]
    [InlineData("'on'")]
    [InlineData("set_config('transaction_read_only', 'on', true)")]
    public async Task AClientThatOnlyReadsWritesNothingWhateverTheServerSets(string setting)
    {
        var team = await OneTeam();
        await World.PlantRawFileAsync(cluster, team, Cancel);
        var writer = await World.SignInAsync(cluster, team.Team, team.User, Cancel, "cli");
        var reader = await World.SignInAsync(cluster, team.Team, team.User, Cancel, "cli", readOnly: true);
        await using var look = cluster.AsSuperuser();
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);

        var first = $"(select {setting} as now offset 0) first";
        string[] statements =
        [
            $"update team.raw_file set state = 'closed' from {first} where first.now = 'on'",
            $"delete from team.raw_purge using {first} where first.now = 'on'",
            $"insert into team.audit_outbox (team_id, id, actor_kind, action, target_id, target_kind, detail) select @team, uuidv7(), 'person', 'probe', uuidv7(), 'file', '' from {first} where first.now = 'on'",
        ];
        foreach (var statement in setting == "'on'" ? statements : statements[..2])
        {
            Assert.Equal((0, 1), (await Written(reader), await Written(writer)));

            async Task<long> Written(byte[] hash)
            {
                const string Rows = "select (select count(*) from team.raw_file where state = 'closed') + (select count(*) from team.audit_outbox) - (select count(*) from team.raw_purge)";
                var before = await look.ScalarAsync<long>(Rows, Cancel);
                await using (var transaction = await connection.BeginTransactionAsync(Cancel))
                {
                    await World.EnterAsync(connection, null, Cancel);
                    await World.KeepAsync(connection, "cli|", hash, Cancel);
                    var refused = await Record.ExceptionAsync(() => connection.RunAsync(statement, Cancel, ("team", team.Team)));
                    Assert.True(refused is null or PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege }, refused?.Message);
                    await transaction.CommitAsync(Cancel);
                }

                return await look.ScalarAsync<long>(Rows, Cancel) - before;
            }
        }
    }

    [Fact]
    public async Task AConnectionGoesBackToThePoolWithNothingOfTheRequest()
    {
        await OneTeam();
        await using var database = cluster.As(TestCluster.Logins.Server);
        int first;
        await using (var connection = await database.OpenConnectionAsync(Cancel))
        {
            first = connection.ProcessID;
            await connection.RunAsync($"set role {Roles.Team}", Cancel);
            await connection.RunAsync("select set_config('guard.entered', 'left behind', false)", Cancel);
        }

        await using var again = await database.OpenConnectionAsync(Cancel);

        Assert.Equal(first, again.ProcessID);
        Assert.Equal(TestCluster.Logins.Server, await again.ScalarAsync<string>("select current_user::text", Cancel));
        Assert.Equal("", await again.ScalarAsync<string>("select coalesce(current_setting('guard.entered', true), '')", Cancel));
    }

    private async Task<DateTime> LastSeen(TeamOf team)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<DateTime>(
            "select last_seen_at from account.sign_in_use where sign_in_id = @id",
            Cancel,
            ("id", team.SignIn)
        );
    }

    private async Task Request(TeamOf team, string? first = null)
    {
        await using var database = cluster.As(TestCluster.Logins.Server, TimeSpan.FromSeconds(5), errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        if (first is not null)
        {
            await connection.RunAsync(first, Cancel);
        }

        await World.EnterAsync(connection, team.Hash, Cancel);
        await transaction.CommitAsync(Cancel);
    }

    [Fact]
    public async Task ASignInsLastUseMovesAtMostOnceADay()
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();
        var made = await LastSeen(team);

        await Request(team);
        Assert.Equal(made, await LastSeen(team));

        await look.RunAsync("update account.sign_in_use set last_seen_at = now() - interval '25 hours'", Cancel);
        await Request(team);
        var moved = await LastSeen(team);
        Assert.True(moved > made);

        await Request(team);
        Assert.Equal(moved, await LastSeen(team));
    }

    [Theory]
    [InlineData(29)]
    [InlineData(2)]
    public async Task ASignInLastUsedWithinThirtyDaysIsAdmittedAndItsLastUseMoves(int days)
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync("update account.sign_in_use set last_seen_at = now() - make_interval(days => @days)", Cancel, ("days", days));
        var old = await LastSeen(team);

        // Rolled back: admitted, and nothing moved.
        Assert.Equal(1, await World.AsServerAsync(cluster, team.Hash, People, Cancel));
        Assert.Equal(old, await LastSeen(team));

        await Request(team);

        Assert.True(
            await look.ScalarAsync<bool>(
                "select last_seen_at > now() - interval '1 minute' from account.sign_in_use where sign_in_id = @id",
                Cancel,
                ("id", team.SignIn)
            )
        );
    }

    [Fact]
    public async Task ASignInsLastUseIsNotWrittenByARequestThatOnlyReads()
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync("update account.sign_in_use set last_seen_at = now() - interval '25 hours'", Cancel);
        var old = await LastSeen(team);

        await Request(team, "set transaction read only");

        Assert.Equal(old, await LastSeen(team));
    }

    [Fact]
    public async Task ASignInsLastUseIsNeverWaitedFor()
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync("update account.sign_in_use set last_seen_at = now() - interval '25 hours'", Cancel);
        var old = await LastSeen(team);
        await using var holder = await look.OpenConnectionAsync(Cancel);
        await using (var held = await holder.BeginTransactionAsync(Cancel))
        {
            await holder.RunAsync("select 1 from account.sign_in_use for update", Cancel);

            await Request(team);

            await held.RollbackAsync(Cancel);
        }

        Assert.Equal(old, await LastSeen(team));
    }

    [Fact]
    public async Task ARequestHeldOpenDoesNotKeepTheSignInServiceFromEndingTheSignIn()
    {
        var team = await OneTeam();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync("update account.sign_in_use set last_seen_at = now() - interval '25 hours'", Cancel);

        await World.AsServerAsync(
            cluster,
            team.Hash,
            async connection =>
            {
                Assert.Equal(1, await People(connection));

                await using var signIn = cluster.As(TestCluster.Logins.SignIn, TimeSpan.FromSeconds(5));
                await using var other = await signIn.OpenConnectionAsync(Cancel);
                await using var transaction = await other.BeginTransactionAsync(Cancel);
                await other.RunAsync($"set local role {Roles.SignIn}", Cancel);
                Assert.Equal(1, await other.RunAsync("update account.sign_in set revoked_at = now() where id = @id", Cancel, ("id", team.SignIn)));
                await transaction.CommitAsync(Cancel);

                Assert.Equal(0, await People(connection));
                return 0;
            },
            Cancel
        );
    }
}
