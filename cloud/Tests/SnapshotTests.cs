using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// Compare against a database migrated from empty. `just cloud-snapshot` rewrites the expected files.
[Collection(DatabaseCollection.Name)]
public sealed class SnapshotTests(TestCluster cluster)
{
    public const string WriteVariable = "INFERNO_WRITE_SNAPSHOT";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheSchemaSnapshotIsWhatTheMigrationsMake()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        Hold(Snapshot.SchemaFile, await Snapshot.SchemaAsync(database, Cancel));
    }

    [Fact]
    public async Task TheStatementsSnapshotIsWhatTheBuildSends()
    {
        var (statements, made) = StatementScan.OfTheBuild();
        Assert.Empty(made);
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();

        var fresh = await Snapshot.StatementsAsync(database, statements, Cancel);

        static string Key(string name, string file, string text, Security? classification, IEnumerable<(string Name, string Type)> arguments) =>
            $"{name} | {file} | {classification} | {string.Join(", ", arguments.Select(argument => $"{argument.Name} {argument.Type}").Order(StringComparer.Ordinal))} | {text}";
        Assert.Equal(
            statements
                .Select(found =>
                    Key(
                        found.Name,
                        found.File.Replace('\\', '/'),
                        found.Text,
                        found.Classification,
                        StatementCheck.ArgumentsOf(found).Select(argument => (argument.Name, StatementCheck.SentAs[argument.Type]))
                    )
                )
                .Order(StringComparer.Ordinal),
            Snapshot.ReadStatements(fresh).Select(held => Key(held.Name, held.File, held.Text, held.Classification, held.Arguments)).Order(StringComparer.Ordinal)
        );
        Hold(Snapshot.StatementsFile, fresh);
    }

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
