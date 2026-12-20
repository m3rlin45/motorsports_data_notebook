using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The <c>migrate</c> step on a real PostgreSQL 18 (#434 B10; #443 K10.5): the numbered files in
/// one transaction, all of a release or none.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MigratorTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly MigrationFile First = TestFiles.First;

    private static readonly MigrationFile Second = TestFiles.Second;

    /// <summary>A new instance after its first <c>guard</c>.</summary>
    private async Task SetUp()
    {
        await cluster.ResetAsync(Cancel);
        await using var setup = cluster.As(TestCluster.Logins.Setup);
        Assert.True(await Guard.RunAsync(setup, TestCluster.Logins, TestCluster.Admin, _ => { }, Cancel));
    }

    private async Task<IReadOnlyList<string>> Migrate(params MigrationFile[] files)
    {
        var said = new List<string>();
        await using var migrator = cluster.As(TestCluster.Logins.Migrator, TimeSpan.Zero, errorDetail: true);
        await Migrator.RunAsync(migrator, files, TestCluster.Logins, TestCluster.Admin, said.Add, Cancel);
        return said;
    }

    private static void AssertFileRefused(MigrationException failure, string file, string sqlState)
    {
        var refused = Assert.IsType<PostgresException>(failure.InnerException);
        Assert.Equal(sqlState, refused.SqlState);
        Assert.False(string.IsNullOrWhiteSpace(refused.MessageText));
        Assert.StartsWith($"File {file} failed ({sqlState} {refused.MessageText}", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith("). Nothing is changed.", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>What a run said of the files and the version, without the policy script's lines.</summary>
    private static string[] OfTheFiles(IReadOnlyList<string> lines) =>
        [
            .. lines.Where(line =>
                line.StartsWith("Applying ", StringComparison.Ordinal)
                || line.StartsWith("The database is ", StringComparison.Ordinal)
            ),
        ];

    private const string OwnTables = "operator.policy_script:migrator,operator.schema_version:migrator";

    private async Task<string> Tables()
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select coalesce(string_agg(schemaname || '.' || tablename || ':' || tableowner, ',' order by schemaname, tablename), '')
            from pg_tables where schemaname in ('operator', 'team')
            """,
            Cancel
        );
    }

    [Fact]
    public async Task WithNoFileItMakesTheVersionTableAndNothingElse()
    {
        await SetUp();

        var lines = await Migrate();

        Assert.Equal(["The database is at version 0, as the files are."], OfTheFiles(lines));
        Assert.Equal(OwnTables, await Tables());
    }

    [Fact]
    public async Task FilesAreAppliedInOrderOnceAndRecordedWithTheirHashes()
    {
        await SetUp();

        var lines = await Migrate(First, Second);

        Assert.Equal(["Applying 0001_first.", "Applying 0002_second.", "The database is at version 2."], OfTheFiles(lines));
        Assert.Equal($"{OwnTables},team.first:migrator,team.second:migrator,team.team:migrator", await Tables());
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            $"1 first {First.Hash},2 second {Second.Hash}",
            await look.ScalarAsync<string>(
                "select string_agg(concat_ws(' ', version, name, hash), ',' order by version) from operator.schema_version",
                Cancel
            )
        );

        Assert.Equal(
            [
                "The grants and policies are as the policy script says.",
                "The catalog test passed.",
                "The database is at version 2, as the files are.",
            ],
            await Migrate(First, Second)
        );
    }

    [Fact]
    public async Task AFileThatFailsLeavesNothingOfTheRelease()
    {
        await SetUp();
        await Migrate(First);
        var broken = new MigrationFile(3, "broken", "create table team.third (id integer); select 1 / 0;");

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(First, Second, broken));

        AssertFileRefused(failure, "0003_broken", PostgresErrorCodes.DivisionByZero);
        Assert.Equal($"{OwnTables},team.first:migrator,team.team:migrator", await Tables());
    }

    [Theory]
    [InlineData("create table team.kept (id integer); commit;")]
    [InlineData("create table team.kept (id integer); rollback;")]
    [InlineData("create table team.kept (id integer); savepoint mine;")]
    [InlineData("create table team.kept (id integer); end; create table team.after (id integer);")]
    public async Task AFileCannotEndTheTransaction(string text)
    {
        await SetUp();

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(new MigrationFile(1, "ends", text)));

        AssertFileRefused(failure, "0001_ends", PostgresErrorCodes.FeatureNotSupported);
        Assert.Equal("", await Tables());
    }

    /// <summary>
    /// The runner wraps a file in its own two dollar quotes: a file holding the outer one,
    /// even in a comment, is refused by name, and not by PostgreSQL's "unterminated
    /// dollar-quoted string" (#625).
    /// </summary>
    [Theory]
    [InlineData("create table team.quoted (id integer); select $run$ text $run$;")]
    [InlineData("-- the runner's $run$\ncreate table team.quoted (id integer);")]
    public async Task AFileHoldingTheRunnersOuterQuoteIsRefusedByName(string text)
    {
        await SetUp();

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(new MigrationFile(1, "quotes", text)));

        Assert.Equal("File 0001_quotes contains $run$, which the runner wraps it in.", failure.Message);
        Assert.Null(failure.InnerException);
        Assert.Equal("", await Tables());
    }

    /// <summary>
    /// The outer quote can also be made where the file meets the runner's inner quote: a file
    /// that begins "run$", or ends "$run" (a last comment with no newline after it).
    /// </summary>
    [Theory]
    [InlineData("run$ create table team.quoted (id integer);")]
    [InlineData("create table team.quoted (id integer); -- $run")]
    public async Task AFileMakingTheRunnersOuterQuoteAtItsEdgesIsRefusedByName(string text)
    {
        await SetUp();

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(new MigrationFile(1, "edges", text)));

        Assert.Equal(
            "File 0001_edges begins or ends so that, between the runner's quotes, it makes $run$, which the runner wraps it in.",
            failure.Message
        );
        Assert.Null(failure.InnerException);
        Assert.Equal("", await Tables());
    }

    [Theory]
    [InlineData("set local role none;", "role")]
    [InlineData("set local search_path = operator;", "search path")]
    [InlineData("set local lock_timeout = 0;", "lock timeout")]
    public async Task AFileMustLeaveTheRoleTheTimeoutAndTheSearchPathAsItFoundThem(string text, string what)
    {
        await SetUp();

        var failure = await Assert.ThrowsAsync<MigrationException>(() =>
            Migrate(new MigrationFile(1, "wanders", text))
        );

        Assert.Contains("0001_wanders left the transaction as", failure.Message);
        Assert.Contains(what, failure.Message);
        Assert.Equal("", await Tables());
    }

    [Fact]
    public async Task AFileRunsWithNoSearchPath_SoEveryNameSaysItsSchema()
    {
        await SetUp();

        var failure = await Assert.ThrowsAsync<MigrationException>(() =>
            Migrate(new MigrationFile(1, "unqualified", "create table somewhere (id integer);"))
        );

        AssertFileRefused(failure, "0001_unqualified", PostgresErrorCodes.InvalidSchemaName);
    }

    [Fact]
    public async Task AnAppliedFileThatWasEditedOrRenamedStopsTheRun()
    {
        await SetUp();
        await Migrate(First);

        var edited = await Assert.ThrowsAsync<MigrationException>(() =>
            Migrate(First with { Text = First.Text + " -- tidied" }, Second)
        );
        var renamed = await Assert.ThrowsAsync<MigrationException>(() => Migrate(First with { Name = "start" }, Second));

        Assert.Contains("a released file is never edited or renamed", edited.Message);
        Assert.Contains("a released file is never edited or renamed", renamed.Message);
        Assert.Equal($"{OwnTables},team.first:migrator,team.team:migrator", await Tables());
    }

    [Fact]
    public async Task ADatabaseAheadOfTheFilesStopsTheRun()
    {
        await SetUp();
        await Migrate(First, Second);

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(First));

        Assert.Contains("The database is ahead of the files: it has applied 0002_second", failure.Message);
    }

    [Fact]
    public async Task FilesWithAGapInTheirNumbersStopTheRunBeforeItConnects()
    {
        await SetUp();

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(First, Second with { Version = 3 }));

        Assert.Contains("not numbered 1, 2, 3 with no gap", failure.Message);
        Assert.Equal("", await Tables());
    }

    /// <summary>The deploy's lock is the version table, which no other login can take or read.</summary>
    [Fact]
    public async Task OnlyTheMigratorsRoleReachesTheVersionTable()
    {
        await SetUp();
        await Migrate(First);
        await using var server = cluster.As(TestCluster.Logins.Server);

        foreach (var statement in new[] { "select * from operator.schema_version", "lock table operator.schema_version" })
        {
            // A lock is taken inside a transaction, as the runner takes it.
            await using var connection = await server.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await using var command = new NpgsqlCommand(statement, connection);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    public async Task TheFilesThisProgramShipsApplyToANewInstance()
    {
        await SetUp();
        var shipped = MigrationFile.Shipped();

        var lines = await Migrate([.. shipped]);

        Assert.Equal(
            shipped.Count == 0
                ? "The database is at version 0, as the files are."
                : $"The database is at version {shipped.Count}.",
            lines[^1]
        );
    }

    [Theory]
    [InlineData("0001_account.sql", 1, "account")]
    [InlineData("0042_team_people_and_access.sql", 42, "team_people_and_access")]
    public void AFileIsNamedByItsNumberAndWhatItAdds(string fileName, int version, string name)
    {
        var file = MigrationFile.Parse(fileName, "select 1;");

        Assert.Equal((version, name), (file.Version, file.Name));
    }

    [Theory]
    [InlineData("1_account.sql")]
    [InlineData("0001-account.sql")]
    [InlineData("0001_Account.sql")]
    [InlineData("0001_account.sql.orig")]
    [InlineData("account.sql")]
    public void AnyOtherNameIsRefused(string fileName) =>
        Assert.Throws<FormatException>(() => MigrationFile.Parse(fileName, "select 1;"));
}
