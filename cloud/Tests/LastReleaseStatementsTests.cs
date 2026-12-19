using InfernoCloud.Data;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The last release's statements (#443 K10.4, K10.5): every statement of a release before this
/// one, as its snapshot of the statements holds it, still prepares and plans on the schema this
/// build's migrations make, and still answers a row of the same columns with the same types. The
/// release before runs on this schema while a deploy rolls out, and after a rollback.
/// </summary>
/// <remarks>
/// <para>The releases are named by <see cref="Variable"/>, as <c>NAME=FOLDER;NAME=FOLDER</c>, each
/// folder a checkout of that release holding at least <c>cloud/Snapshot</c>. On a pull request
/// <c>build-cloud.yml</c> names its base, which staging's old server runs while a deploy rolls
/// out, and the latest published release, which production runs; on master, the release alone. A release
/// whose folder holds no <c>statements.txt</c> (one made before the snapshot) passes, and the test
/// says so. Unset at a desk, the build's own file is planned; unset on GitHub Actions, the test
/// fails, so that a workflow that names nothing does not pass for one that names a release.</para>
/// <para>Each statement is described as <see cref="Snapshot"/> describes one, under its settings,
/// with each argument typed as the file says; then prepared, and its generic plan made
/// (<c>EXPLAIN EXECUTE</c> under <c>plan_cache_mode = force_generic_plan</c>) as the role the data
/// layer sends it under (<see cref="Released.RoleOfFile"/>, by its file). Planning finds what only
/// planning reads, such as the key an <c>ON CONFLICT</c> names, and the executor's check of rights,
/// which planning makes and preparing does not, finds a right on a table or a column that the
/// release used and this one takes away. Nothing is run. What that does not see: a type narrowed on
/// a column a statement only writes (<c>text</c> to <c>varchar(80)</c>), a new column that is not
/// null with no default, a default computed for every row, a check or key that refuses what the
/// statement writes, and a trigger, function or policy that does. The additive gate
/// (<c>cloud/deploy/github/additive.sh</c>) refuses the schema changes of these that it sees; the
/// rest stay with review.</para>
/// </remarks>
[Collection(DatabaseCollection.Name)]
public sealed class LastReleaseStatementsTests(TestCluster cluster)
{
    /// <summary>The releases whose statements are planned: <c>NAME=FOLDER</c>, separated by <c>;</c>.</summary>
    public const string Variable = "INFERNO_RELEASED_STATEMENTS";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string OwnFile => Path.Combine(StatementScan.CloudFolder, Snapshot.Folder, Snapshot.StatementsFile);

    [Fact]
    public async Task EveryStatementOfTheReleasesBeforePlansOnThisSchema()
    {
        var releases = Released.Named(
            Environment.GetEnvironmentVariable(Variable),
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
            OwnFile
        );
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        var found = new List<string>();
        foreach (var (name, statements) in releases)
        {
            if (statements is null)
            {
                Say($"{name} has no cloud/{Snapshot.Folder}/{Snapshot.StatementsFile}: it has no statement to plan.");
                continue;
            }

            var findings = await Released.PlanAsync(database, statements, "", Cancel);
            Say($"{name}: {statements.Count} statement(s) planned, {findings.Count} refused.");
            found.AddRange(findings.Select(finding => $"{name}: {finding}"));
        }

        Assert.True(found.Count == 0, $"A statement of a release before this one does not plan on this schema:\n{string.Join('\n', found)}");
    }

    /// <summary>The build's own statements, read back from its own file, each plan with the row it answers: the file is read whole.</summary>
    [Fact]
    public async Task TheBuildsOwnStatementsAreEachPlannedFromItsFile()
    {
        var statements = Snapshot.ReadStatements(await File.ReadAllTextAsync(OwnFile, Cancel));
        Assert.Equal(StatementScan.OfTheBuild().Statements.Count, statements.Count);
        Assert.Contains(statements, held => held.Row.Count > 1);
        Assert.Contains(statements, held => held.Row.Count == 0);
        Assert.All(statements, held => Assert.Contains(held.File, Released.RoleOfFile.Keys));

        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        Assert.Empty(await Released.PlanAsync(database, statements, "", Cancel));
    }

    /// <summary>
    /// A change the release before cannot run on is found, in each statement it breaks and in no
    /// other, each named with what the database said or with the row that changed.
    /// </summary>
    [Theory]
    [InlineData(
        "a column renamed",
        "alter table account.recovery rename column ended_at to finished_at",
        "SignInSql.EndRecoveries|SignInSql.RecoveryToUse|SignInSql.UseRecovery|SystemSql.SweepRecovery",
        "(42703 column \"ended_at\" does not exist)"
    )]
    [InlineData(
        "a column dropped",
        "alter table team.person drop column name",
        "SignInSql.AuditLog|SignInSql.AuditNames|SignInSql.InvitablePeople|SignInSql.InvitablePerson|SignInSql.InvitationToAccept|SignInSql.MakePerson|SignInSql.MakeSupportTeamPerson|SignInSql.MembersOfTeam|SignInSql.NamesOf|SignInSql.PendingInvitations|SignInSql.PendingInvitationsBy|TeamSql.PersonName",
        "42703"
    )]
    [InlineData(
        "a table renamed",
        "alter table account.page_pass rename to pass",
        "SignInSql.MakePass|SignInSql.PassIsFresh|SignInSql.PassOf|SignInSql.RemovePasses|SignInSql.RemoveTeamPasses|SystemSql.PurgePasses|SystemSql.SweepPass",
        "(42P01 relation \"account.page_pass\" does not exist)"
    )]
    [InlineData(
        "the unique key an insert's conflict names, dropped",
        "alter table account.user_account drop constraint user_account_email_key",
        "SignInSql.MakeAccount",
        "(42P10 there is no unique or exclusion constraint matching the ON CONFLICT specification)"
    )]
    [InlineData(
        "a right on a column taken back from the role that runs the statement",
        "revoke update (used_at) on account.address_change from signin_role",
        "SignInSql.UseAddressChange",
        "(42501 permission denied for table address_change)"
    )]
    [InlineData(
        "a right on a table taken back from the web server's role",
        "revoke select on team.person from team_role",
        "TeamSql.PersonName",
        "(42501 permission denied for table person)"
    )]
    [InlineData(
        "a type narrowed on a column a row answers, and missed where it is only written (SignInSql.MakePerson)",
        "alter table team.person alter column name type character varying(80)",
        "SignInSql.AuditLog|SignInSql.AuditNames|SignInSql.InvitablePeople|SignInSql.InvitablePerson|SignInSql.InvitationToAccept|SignInSql.MembersOfTeam|SignInSql.NamesOf|SignInSql.PendingInvitations|SignInSql.PendingInvitationsBy|TeamSql.PersonName",
        "TeamSql.PersonName (Data/TeamSql.cs): its row was (name text) and is (name character varying(80))"
    )]
    public async Task AChangeTheReleaseBeforeCannotRunOnIsFound(string what, string change, string broken, string said)
    {
        _ = what;
        var statements = Snapshot.ReadStatements(await File.ReadAllTextAsync(OwnFile, Cancel));
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        var findings = await Released.PlanAsync(database, statements, change, Cancel);

        var named = broken.Split('|');
        Assert.Equal(named.Order(StringComparer.Ordinal), findings.Select(finding => finding.Split(' ', 2)[0]).Order(StringComparer.Ordinal));
        Assert.Contains(findings, finding => finding.Contains(said, StringComparison.Ordinal));
        if (said.StartsWith('('))
        {
            Assert.All(findings, finding => Assert.Contains($"({said.Split(' ')[0].TrimStart('(')} ", finding, StringComparison.Ordinal));
        }
    }

    /// <summary>The releases named, each read from its folder, or none where its folder holds no snapshot of the statements.</summary>
    [Fact]
    public void TheReleasesAreNamedByTheVariable()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var (with, without) = (root.CreateSubdirectory("with"), root.CreateSubdirectory("without"));
            Directory.CreateDirectory(Path.Combine(with.FullName, "cloud", Snapshot.Folder));
            File.Copy(OwnFile, Path.Combine(with.FullName, "cloud", Snapshot.Folder, Snapshot.StatementsFile));

            var named = Released.Named($"master={with.FullName};v1.0.0={without.FullName}", inActions: true, OwnFile);
            Assert.Equal(["master", "v1.0.0"], named.Select(release => release.Name));
            Assert.Equal(StatementScan.OfTheBuild().Statements.Count, named[0].Statements!.Count);
            Assert.Null(named[1].Statements);

            var own = Assert.Single(Released.Named(null, inActions: false, OwnFile));
            Assert.Equal("this build", own.Name);
            Assert.NotNull(own.Statements);

            Assert.Throws<InvalidOperationException>(() => Released.Named(null, inActions: true, OwnFile));
            Assert.Throws<InvalidOperationException>(() => Released.Named("", inActions: true, OwnFile));
            Assert.Throws<InvalidOperationException>(() => Released.Named("master", inActions: false, OwnFile));
            Assert.Throws<InvalidOperationException>(() => Released.Named($"={with.FullName}", inActions: false, OwnFile));
            Assert.Throws<InvalidOperationException>(() => Released.Named($"master={Path.Combine(root.FullName, "nowhere")}", inActions: false, OwnFile));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>A statement of a file whose role is not known is refused, not planned as some other role.</summary>
    [Fact]
    public async Task AStatementOfAFileWithNoKnownRoleIsRefused()
    {
        var statements = Snapshot.ReadStatements("A.B\n  file Data/OtherSql.cs\n  arguments X\n    @team uuid\n  row Y\n    one integer\n  text\n    | select 1 as one\n");
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        Assert.Equal(
            ["A.B (Data/OtherSql.cs): no role is known for its file, so it cannot be planned as the role that sends it"],
            await Released.PlanAsync(database, statements, "", Cancel)
        );
    }

    /// <summary>A snapshot of the statements that is not as the snapshot writes it is refused, not read in part.</summary>
    [Theory]
    [InlineData("a line before any statement", "  file Data/SignInSql.cs\n")]
    [InlineData("a part out of order", "A.B\n  arguments X\n  file Data/A.cs\n  row Y\n  text\n    | select 1\n")]
    [InlineData("a part missing", "A.B\n  file Data/A.cs\n  arguments X\n  text\n    | select 1\n")]
    [InlineData("a part the snapshot has not", "A.B\n  file Data/A.cs\n  arguments X\n  rows Y\n  text\n    | select 1\n")]
    [InlineData("no text", "A.B\n  file Data/A.cs\n  arguments X\n  row Y\n  text\n")]
    [InlineData("an argument with no @", "A.B\n  file Data/A.cs\n  arguments X\n    team uuid\n  row Y\n  text\n    | select 1\n")]
    [InlineData("a column with no type", "A.B\n  file Data/A.cs\n  arguments X\n  row Y\n    id\n  text\n    | select 1\n")]
    [InlineData("a line under the file", "A.B\n  file Data/A.cs\n    @team uuid\n  arguments X\n  row Y\n  text\n    | select 1\n")]
    [InlineData("a text line with no space", "A.B\n  file Data/A.cs\n  arguments X\n  row Y\n  text\n    |select 1\n")]
    [InlineData("a line at no indent the snapshot writes", "A.B\n  file Data/A.cs\n  arguments X\n  row Y\n  text\n    | select 1\n   odd\n")]
    public void ASnapshotNotAsWrittenIsRefused(string what, string text)
    {
        _ = what;
        Assert.Throws<FormatException>(() => Snapshot.ReadStatements(text));
    }

    private static void Say(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
}

/// <summary>The releases before this one, and their statements planned on this schema.</summary>
internal static class Released
{
    /// <summary>
    /// The role each statements file's statements are sent under, by the file the snapshot names: the
    /// data layer's own. A statement of a file not here is refused, not planned as another role.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> RoleOfFile = new Dictionary<string, string>
    {
        ["Data/SignInSql.cs"] = SignInDatabase.Role,
        ["Data/SignInAcrossTeamsSql.cs"] = SignInDatabase.Role,
        ["Data/TeamSql.cs"] = TeamDatabase.Role,
        ["Data/SystemSql.cs"] = SystemDatabase.Role,
        ["Data/MasterSql.cs"] = MasterDatabase.Role,
    };

    /// <summary>
    /// The releases <paramref name="named"/> names, each with its statements, or none where its
    /// folder holds no snapshot of them. Unnamed, the build's own file at a desk, and a mistake on
    /// GitHub Actions.
    /// </summary>
    /// <exception cref="InvalidOperationException">The value is not <c>NAME=FOLDER;…</c> with folders that exist, or names nothing on GitHub Actions.</exception>
    public static IReadOnlyList<(string Name, IReadOnlyList<Snapshot.Held>? Statements)> Named(string? named, bool inActions, string ownFile)
    {
        if (string.IsNullOrEmpty(named))
        {
            return inActions
                ? throw new InvalidOperationException(
                    $"{LastReleaseStatementsTests.Variable} names no release, and build-cloud.yml names at least the newest one: a workflow that names nothing would pass unchecked."
                )
                : [("this build", Snapshot.ReadStatements(File.ReadAllText(ownFile)))];
        }

        return
        [
            .. named
                .Split(';')
                .Select(release =>
                {
                    var at = release.IndexOf('=');
                    if (at < 1 || !Directory.Exists(release[(at + 1)..]))
                    {
                        throw new InvalidOperationException(
                            $"{LastReleaseStatementsTests.Variable} holds \"{release}\", which is not NAME=FOLDER with a folder that exists."
                        );
                    }

                    var path = Path.Combine(release[(at + 1)..], "cloud", Snapshot.Folder, Snapshot.StatementsFile);
                    return (release[..at], File.Exists(path) ? Snapshot.ReadStatements(File.ReadAllText(path)) : null);
                }),
        ];
    }

    /// <summary>
    /// What stops each statement from planning on the schema <paramref name="database"/> holds,
    /// after <paramref name="change"/> (a test's, or nothing), in a transaction rolled back: each
    /// finding starts with the statement's name. A statement is described, then prepared and its
    /// generic plan made as the role its file's statements are sent under; none is run.
    /// </summary>
    public static async Task<IReadOnlyList<string>> PlanAsync(
        NpgsqlDataSource database,
        IReadOnlyList<Snapshot.Held> statements,
        string change,
        CancellationToken cancel
    )
    {
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        foreach (var setting in new[] { Snapshot.Settings, "set local plan_cache_mode = force_generic_plan", change }.Where(text => text.Length > 0))
        {
            await RunAsync(connection, setting, cancel);
        }

        static string Row(IEnumerable<(string Name, string Type)> columns) => string.Join(", ", columns.Select(column => $"{column.Name} {column.Type}"));
        var findings = new List<string>();
        foreach (var statement in statements)
        {
            await transaction.SaveAsync("statement", cancel);
            try
            {
                if (!RoleOfFile.TryGetValue(statement.File, out var role))
                {
                    findings.Add($"{statement.Name} ({statement.File}): no role is known for its file, so it cannot be planned as the role that sends it");
                    continue;
                }

                var row = await Snapshot.DescribeAsync(connection, statement.Text, statement.Arguments, cancel);
                if (!row.SequenceEqual(statement.Row))
                {
                    findings.Add($"{statement.Name} ({statement.File}): its row was ({Row(statement.Row)}) and is ({Row(row)})");
                }

                await using var command = new NpgsqlCommand(statement.Text, connection);
                foreach (var (name, type) in statement.Arguments)
                {
                    command.Parameters.Add(new NpgsqlParameter { ParameterName = name, DataTypeName = type });
                }

                await command.PrepareAsync(cancel);
                await using var held = new NpgsqlCommand(
                    "select name, cardinality(parameter_types) from pg_catalog.pg_prepared_statements where not from_sql",
                    connection
                );
                var (prepared, count) = ("", 0);
                await using (var reader = await held.ExecuteReaderAsync(cancel))
                {
                    Assert.True(await reader.ReadAsync(cancel), $"{statement.Name}: the driver holds no statement prepared.");
                    (prepared, count) = (reader.GetString(0), reader.GetInt32(1));
                    Assert.False(await reader.ReadAsync(cancel), $"{statement.Name}: the driver holds more than one statement prepared.");
                }

                await RunAsync(connection, $"set local role {role}", cancel);
                await RunAsync(connection, $"explain execute {prepared}{(count == 0 ? "" : $"({string.Join(", ", Enumerable.Repeat("null", count))})")}", cancel);
            }
            catch (PostgresException refused)
            {
                findings.Add($"{statement.Name} ({statement.File}): the database refuses to plan it ({refused.SqlState} {refused.MessageText})");
            }
            finally
            {
                await transaction.RollbackAsync("statement", cancel);
                connection.UnprepareAll();
            }
        }

        await transaction.RollbackAsync(cancel);
        return findings;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string statement, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
