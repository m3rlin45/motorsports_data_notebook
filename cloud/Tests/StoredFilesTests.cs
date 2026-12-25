using System.Text.RegularExpressions;

namespace InfernoCloud.Tests;

/// <summary>
/// Every kind of file stored for a team has its deletion, its purge and what finds the leftovers written down
/// (#1117). A new kind fails here until it has them.
/// </summary>
public sealed partial class StoredFilesTests
{
    [GeneratedRegex("""\$"(?:t/\{\w+:D\}/(?<kind>\w+)|(?<kind>\w+)/\{\w+:D\}/)""")]
    private static partial Regex Place();

    [GeneratedRegex("""^\| `(?<kind>\w+)` \|(?: [^|\s][^|]*\|){3}$""", RegexOptions.Multiline)]
    private static partial Regex Row();

    [Fact]
    public void EveryKindOfStoredFileSaysHowItGoes()
    {
        var root = RepositoryRoot();
        string[] programs = ["Data", "Jobs", "Server", "Service", "SignIn", "Worker"];
        var kinds = programs.SelectMany(program => Directory.EnumerateFiles(Path.Combine(root, "cloud", program), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => Place().Matches(File.ReadAllText(path))).Select(found => found.Groups["kind"].Value).Distinct().Order(StringComparer.Ordinal);
        var section = File.ReadAllText(Path.Combine(root, "infra", "README.md")).Split("## Stored files", 2)[1].Split("\n## ", 2)[0];
        Assert.Equal(Row().Matches(section).Select(row => row.Groups["kind"].Value).Order(StringComparer.Ordinal), kinds);
    }

    private static string RepositoryRoot()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "infra", "README.md")))
        {
            at = at.Parent ?? throw new InvalidOperationException("no repository above the tests");
        }

        return at.FullName;
    }
}
