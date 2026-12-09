using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace InfernoCloud.Schema;

/// <summary>
/// One numbered SQL file of the schema (#443 K10.5): <c>0007_what_it_adds.sql</c>. One database
/// has one version, so the files are one stream, and a file that has been released is never
/// edited: the database keeps each applied file's hash and the runner refuses a file that no
/// longer matches.
/// </summary>
/// <param name="Version">The file's number: 1 for the first, with no gap.</param>
/// <param name="Name">The rest of the file's name, without <c>.sql</c>.</param>
/// <param name="Text">The file, as it is run.</param>
public sealed partial record MigrationFile(int Version, string Name, string Text)
{
    /// <summary>The hash the database records for the file.</summary>
    public string Hash => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Text)));

    /// <summary>The files that travel inside this program, in order.</summary>
    public static IReadOnlyList<MigrationFile> Shipped()
    {
        var assembly = typeof(MigrationFile).Assembly;
        return
        [
            .. assembly
                .GetManifestResourceNames()
                .Where(name => name.EndsWith(".sql", StringComparison.Ordinal))
                .Select(name => Parse(name, Read(assembly, name)))
                .OrderBy(file => file.Version),
        ];
    }

    /// <summary>A file from its name and its text.</summary>
    /// <exception cref="FormatException">The name is not four digits, an underscore and a name.</exception>
    public static MigrationFile Parse(string fileName, string text) =>
        FileName().Match(fileName) is { Success: true } match
            ? new MigrationFile(int.Parse(match.Groups[1].ValueSpan), match.Groups[2].Value, text)
            : throw new FormatException(
                $"\"{fileName}\" is not a migration file's name: four digits, an underscore, "
                    + "lower-case words joined by underscores, and .sql."
            );

    private static string Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"^(\d{4})_([a-z0-9]+(?:_[a-z0-9]+)*)\.sql$")]
    private static partial Regex FileName();
}
