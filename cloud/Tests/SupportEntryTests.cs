using System.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The support reader's entries (#434 B9, step 3): how the guard admits the reader to one team at
/// a time, for an hour, and only once the entry and the team's audit row are committed.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SupportEntryTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Reason = "Looking into a report from the team";

    /// <summary>Two teams and the reader's login, dressed by the deploy; no entry yet.</summary>
    private async Task<(TeamOf A, TeamOf B, NpgsqlDataSource Database, NpgsqlConnection Reader)> TwoTeams()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var database = cluster.As(TestCluster.Reader, errorDetail: true);
        return (a, b, database, await database.OpenConnectionAsync(Cancel));
    }

    /// <summary>What the reader sees, in one statement: the team the guard answers, and its people by team.</summary>
    private static Task<string> Seen(NpgsqlConnection connection, TeamOf a, TeamOf b) =>
        connection.ScalarAsync<string>(
            """
            select format('team %s, people of alpha %s, of bravo %s',
                coalesce(case (select guard.support_team_id()) when @a then 'alpha' when @b then 'bravo' end, 'none'),
                (select count(*) from team.person where team_id = @a),
                (select count(*) from team.person where team_id = @b))
            """,
            Cancel,
            ("a", a.Team),
            ("b", b.Team)
        );

    private const string Nothing = "team none, people of alpha 0, of bravo 0";
    private const string Alpha = "team alpha, people of alpha 1, of bravo 0";
    private const string Bravo = "team bravo, people of alpha 0, of bravo 1";

    /// <summary>The entries and the support reader's audit rows there are, as the superuser sees them.</summary>
    private async Task<string> Recorded()
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select format('entries %s, audit rows %s',
                (select count(*) from operator.support_entry),
                (select count(*) from team.audit_outbox where action = 'support reader entered'))
            """,
            Cancel
        );
    }

    [Fact]
    public async Task AnEntryIsReadFromTheTransactionAfterTheOneThatEntered()
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;

        var inTheSame = await World.AsReaderAsync(
            reader,
            async connection =>
            {
                await connection.RunAsync("select guard.support_enter(@team, @reason)", Cancel, ("team", a.Team), ("reason", Reason));
                return await Seen(connection, a, b);
            },
            Cancel,
            commit: true
        );

        Assert.Equal(Nothing, inTheSame);
        Assert.Equal(Alpha, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));
        Assert.Equal("entries 1, audit rows 1", await Recorded());
    }

    /// <summary>
    /// An entry rolled back leaves no entry and no audit row, and admits to nothing: the reader
    /// cannot read a team and then take back that it did.
    /// </summary>
    [Fact]
    public async Task AnEntryRolledBackLeavesNothingAndAdmitsToNothing()
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;

        await World.AsReaderAsync(
            reader,
            connection => connection.RunAsync("select guard.support_enter(@team, @reason)", Cancel, ("team", a.Team), ("reason", Reason)),
            Cancel,
            commit: false
        );

        Assert.Equal(Nothing, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));
        Assert.Equal("entries 0, audit rows 0", await Recorded());
    }

    [Fact]
    public async Task AnEntryEndsAnHourAfterItWasMade()
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;
        await World.EnterAsReaderAsync(reader, a.Team, Cancel, Reason);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            TimeSpan.FromHours(1),
            await look.ScalarAsync<TimeSpan>("select ends_at - entered_at from operator.support_entry", Cancel)
        );
        Assert.Equal(Alpha, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));

        // By hand: the hour is over.
        await look.RunAsync(
            "update operator.support_entry set entered_at = now() - interval '61 minutes', ends_at = now() - interval '1 minute'",
            Cancel
        );

        Assert.Equal(Nothing, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));
    }

    /// <summary>One team at a time: a later entry, for another team, ends the one before.</summary>
    [Fact]
    public async Task ALaterEntryForAnotherTeamEndsTheOneBefore()
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;
        await World.EnterAsReaderAsync(reader, a.Team, Cancel, Reason);
        Assert.Equal(Alpha, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));

        await World.EnterAsReaderAsync(reader, b.Team, Cancel, Reason);

        Assert.Equal(Bravo, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));
    }

    /// <summary>An entry is its login's: one written for another login admits this one to nothing.</summary>
    [Fact]
    public async Task AnEntryOfAnotherLoginIsNotThisLogins()
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(
                """
                insert into operator.support_entry (team_id, reason, login, entered_at, ends_at)
                values (@a, 'another reader at work', 'another@example.com', now() - interval '1 minute', now() + interval '59 minutes')
                """,
                Cancel,
                ("a", a.Team)
            );
        }

        Assert.Equal(Nothing, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));
    }

    /// <summary>
    /// A transaction that would read on its first snapshot would go on seeing an entry that has
    /// ended: it reads nothing, and cannot enter.
    /// </summary>
    [Theory]
    [InlineData(IsolationLevel.RepeatableRead)]
    [InlineData(IsolationLevel.Serializable)]
    public async Task ATransactionThatWouldNotSeeAnEntryEndReadsNothingAndCannotEnter(IsolationLevel level)
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;
        await World.EnterAsReaderAsync(reader, a.Team, Cancel, Reason);
        Assert.Equal(Alpha, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));

        Assert.Equal(Nothing, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel, level: level));
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsReaderAsync(
                reader,
                connection => connection.RunAsync("select guard.support_enter(@team, @reason)", Cancel, ("team", b.Team), ("reason", Reason)),
                Cancel,
                commit: true,
                level: level
            )
        );

        Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));
        Assert.Equal("entries 1, audit rows 1", await Recorded());
    }

    /// <summary>What the guard refuses to enter, and writes nothing for. <c>@a</c> is a team.</summary>
    [Theory]
    [InlineData("a team that is not in the registry", "uuidv7()", "'Looking into a report from the team'")]
    [InlineData("no team", "null", "'Looking into a report from the team'")]
    [InlineData("a reason of nine characters", "@a", "'nine char'")]
    [InlineData("a reason of eight characters between spaces", "@a", "'    a reason    '")]
    [InlineData("a reason of white space", "@a", "E'          \\t\\n        '")]
    [InlineData("no reason", "@a", "null")]
    [InlineData("a reason of 501 characters", "@a", "repeat('x', 501)")]
    [InlineData("a reason of 501 characters between spaces", "@a", "'  ' || repeat('x', 501) || E'\\n'")]
    public async Task AnEntryIsRefusedForATeamNotInTheRegistryOrWithoutAReason(string what, string team, string reason)
    {
        var (a, _, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsReaderAsync(
                reader,
                connection => connection.RunAsync($"select guard.support_enter({team}, {reason})", Cancel, ("a", a.Team)),
                Cancel,
                commit: true
            )
        );

        Assert.True(refused.SqlState == "28000" && refused.MessageText == "guard: refused", $"{what}: {refused.SqlState} {refused.MessageText}");
        Assert.Equal("entries 0, audit rows 0", await Recorded());
    }

    /// <summary>
    /// A reason is 10 to 500 characters once the spaces around it are taken off; it is kept as it
    /// was given.
    /// </summary>
    [Theory]
    [InlineData("repeat('x', 10)", 10)]
    [InlineData("repeat('x', 500)", 500)]
    [InlineData("'   ' || repeat('x', 500) || E'\\n'", 504)]
    public async Task AReasonOfTenToFiveHundredCharactersIsTaken(string reason, int kept)
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;

        await World.AsReaderAsync(
            reader,
            connection => connection.RunAsync($"select guard.support_enter(@a, {reason})", Cancel, ("a", a.Team)),
            Cancel,
            commit: true
        );

        Assert.Equal(Alpha, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));
        await using var look = cluster.AsSuperuser();
        Assert.Equal(kept, await look.ScalarAsync<int>("select length(reason) from operator.support_entry", Cancel));
    }

    /// <summary>
    /// A team in the registry whose anchor row is gone is refused like any other refusal, and no
    /// entry is left, even where the caller goes on past the refusal and commits.
    /// </summary>
    [Fact]
    public async Task ATeamInTheRegistryWithNoAnchorRowIsRefusedAndLeavesNoEntry()
    {
        var (a, _, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync("delete from team.team where team_id = @a", Cancel, ("a", a.Team));
            Assert.Equal(1L, await look.ScalarAsync<long>("select count(*) from operator.team where id = @a", Cancel, ("a", a.Team)));
        }

        await using (var transaction = await reader.BeginTransactionAsync(Cancel))
        {
            await reader.RunAsync($"set local role {Roles.Support}", Cancel);
            await transaction.SaveAsync("before", Cancel);
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                reader.RunAsync("select guard.support_enter(@a, @reason)", Cancel, ("a", a.Team), ("reason", Reason))
            );
            Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));
            await transaction.RollbackAsync("before", Cancel);
            await transaction.CommitAsync(Cancel);
        }

        Assert.Equal("entries 0, audit rows 0", await Recorded());
    }

    /// <summary>This way in does not depend on the team being active: a suspended team is entered.</summary>
    [Fact]
    public async Task ASuspendedTeamCanBeEntered()
    {
        var (a, b, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync("update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @a", Cancel, ("a", a.Team));
        }

        await World.EnterAsReaderAsync(reader, a.Team, Cancel, Reason);

        Assert.Equal(Alpha, await World.AsReaderAsync(reader, connection => Seen(connection, a, b), Cancel));
    }

    /// <summary>
    /// The entry is told to the team, in its own outbox, with the reason: a support reader
    /// entered. Which login entered is kept in the entry and nowhere in the team's rows.
    /// </summary>
    [Fact]
    public async Task TheEntryIsInTheTeamsAuditOutboxAndNeverNamesTheLogin()
    {
        var (a, _, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;

        await World.EnterAsReaderAsync(reader, a.Team, Cancel, Reason);

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            $"team {a.Team}, actor none, support reader, support reader entered, team {a.Team}, {Reason}",
            await look.ScalarAsync<string>(
                """
                select string_agg(format('team %s, actor %s, %s, %s, %s %s, %s',
                    team_id, coalesce(actor_id::text, 'none'), actor_kind, action, target_kind, target_id, detail), '; ')
                from team.audit_outbox where action like 'support%'
                """,
                Cancel
            )
        );
        Assert.Equal(
            $"{a.Team}, {Reason}, {TestCluster.Reader}",
            await look.ScalarAsync<string>("select format('%s, %s, %s', team_id, reason, login) from operator.support_entry", Cancel)
        );
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>(
                "select count(*) from team.audit_outbox t where t::text like '%' || @login || '%'",
                Cancel,
                ("login", TestCluster.Reader)
            )
        );
    }

    /// <summary>Neither function is the web server's or the sign-in service's to run.</summary>
    [Theory]
    [InlineData("select guard.support_enter(@a, 'Looking into a report from the team')")]
    [InlineData("select guard.support_team_id()")]
    public async Task TheOtherServicesCannotRunTheReadersFunctions(string statement)
    {
        var (a, _, database, reader) = await TwoTeams();
        await using var _database = database;
        await using var _reader = reader;

        var server = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsServerAsync(cluster, a.Hash, connection => connection.RunAsync(statement, Cancel, ("a", a.Team)), Cancel)
        );
        var signIn = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsSignInAsync(cluster, connection => connection.RunAsync(statement, Cancel, ("a", a.Team)), Cancel)
        );

        Assert.Equal(
            (PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.InsufficientPrivilege),
            (server.SqlState, signIn.SqlState)
        );
        Assert.Equal("entries 0, audit rows 0", await Recorded());
    }
}
