namespace InfernoCloud.Tests;

/// <summary>
/// The committed snapshot (#443 K10.4, K10.5; <see cref="Snapshot"/>) is what a database migrated
/// from empty by the real <c>migrate</c> reports and what the build sends: a pull request that
/// changes a migration or a statement changes the snapshot with it, and shows the change as a
/// plain diff. Stale, a test fails with the lines that differ and the recipe that writes it afresh.
/// </summary>
/// <remarks>
/// <c>just cloud-snapshot</c> runs these tests with <see cref="WriteVariable"/> set, and each then
/// writes its file in <c>cloud/Snapshot/</c> in place of comparing it.
/// </remarks>
[Collection(DatabaseCollection.Name)]
public sealed class SnapshotTests(TestCluster cluster)
{
    /// <summary>The variable that has each test write its file afresh: <c>just cloud-snapshot</c> sets it.</summary>
    public const string WriteVariable = "INFERNO_WRITE_SNAPSHOT";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheSchemaSnapshotIsWhatTheMigrationsMake()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        Hold(Snapshot.SchemaFile, await Snapshot.SchemaAsync(database, Cancel));
    }

    /// <summary>
    /// The statements' snapshot is the build's, and it holds what planning each needs: read back,
    /// it gives every statement's name, file and text exactly, and its arguments with the types
    /// the statement check sends them as.
    /// </summary>
    [Fact]
    public async Task TheStatementsSnapshotIsWhatTheBuildSends()
    {
        var (statements, made) = StatementScan.OfTheBuild();
        Assert.Empty(made);
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        var fresh = await Snapshot.StatementsAsync(database, statements, Cancel);

        static string Key(string name, string file, string text, IEnumerable<(string Name, string Type)> arguments) =>
            $"{name} | {file} | {string.Join(", ", arguments.Select(argument => $"{argument.Name} {argument.Type}").Order(StringComparer.Ordinal))} | {text}";
        Assert.Equal(
            statements
                .Select(found =>
                    Key(
                        found.Name,
                        found.File.Replace('\\', '/'),
                        found.Text,
                        StatementCheck.ArgumentsOf(found).Select(argument => (argument.Name, StatementCheck.SentAs[argument.Type]))
                    )
                )
                .Order(StringComparer.Ordinal),
            Snapshot.ReadStatements(fresh).Select(held => Key(held.Name, held.File, held.Text, held.Arguments)).Order(StringComparer.Ordinal)
        );
        Hold(Snapshot.StatementsFile, fresh);
    }

    /// <summary>The committed file held to the fresh text; or, with <see cref="WriteVariable"/> set, written afresh.</summary>
    private static void Hold(string name, string fresh)
    {
        var shown = $"cloud/{Snapshot.Folder}/{name}";
        var path = Path.Combine(StatementScan.CloudFolder, Snapshot.Folder, name);
        if (Environment.GetEnvironmentVariable(WriteVariable) is { Length: > 0 })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, fresh);
            TestContext.Current.TestOutputHelper?.WriteLine($"Wrote {shown}.");
            return;
        }

        Assert.True(File.Exists(path), $"{shown} is missing: `{Snapshot.Recipe}` writes it.");
        var committed = File.ReadAllText(path).ReplaceLineEndings("\n");
        Assert.True(
            committed == fresh,
            $"{shown} is stale: `{Snapshot.Recipe}` writes it afresh, to be committed with the change that made it stale. "
                + $"The committed file and a fresh one differ by:\n{Snapshot.Differences(committed, fresh)}"
        );
    }
}
