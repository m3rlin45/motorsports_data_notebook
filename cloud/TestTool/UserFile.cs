using System.Text.Json;

namespace InfernoCloud.TestTool;

/// <summary>
/// The tool's one file: the passkey of each test account it made or recovered, and the fixture.
/// Whoever reads it can sign in as those accounts, so it is made readable by the user alone, each time
/// it is written, and one that others can read is refused.
/// </summary>
public sealed class UserFile
{
    private const UnixFileMode UserAlone = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string path;
    private UserFileContents contents;

    private UserFile(string path, UserFileContents contents)
    {
        this.path = path;
        this.contents = contents;
    }

    /// <summary>In the user's own data folder, outside every checkout.</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "inferno", "staging-test-users.json");

    public static UserFile Open(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new ToolFailure("The tool keeps its file private by the modes of Linux and macOS, and does not run on Windows.");
        }

        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            return new UserFile(path, new UserFileContents([], null));
        }

        if ((File.GetUnixFileMode(path) & ~UserAlone) != 0)
        {
            throw new ToolFailure($"Others may read {path}, which holds passkeys. Delete it, and make a new fixture.");
        }

        try
        {
            return new UserFile(path, JsonSerializer.Deserialize(File.ReadAllBytes(path), ToolJson.Default.UserFileContents) ?? throw new JsonException());
        }
        catch (JsonException)
        {
            throw new ToolFailure($"{path} is not a file of this tool's.");
        }
    }

    public Fixture? Fixture => contents.Fixture;

    public SoftAuthenticator PasskeyOf(string address) =>
        contents.Accounts.FirstOrDefault(each => each.Address == address) is { } account
            ? new SoftAuthenticator(account.Passkey)
            : throw new ToolFailure($"The file holds no passkey of {address}.");

    /// <summary>Keeps the account's passkey, in the place of any it had.</summary>
    public void Keep(string address, SoftAuthenticator passkey) =>
        Write(contents with { Accounts = [.. contents.Accounts.Where(each => each.Address != address), new TestAccount(address, passkey.Save())] });

    public void Keep(Fixture fixture) => Write(contents with { Fixture = fixture });

    // Written whole beside the old one, which it then replaces, so that a run cut short loses no passkey. The
    // mode is the new file's from its making: at no moment can another user open it.
    private void Write(UserFileContents next)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!, UserAlone | UnixFileMode.UserExecute);
        var beside = $"{path}.{Staging.NewId()}";
        try
        {
            using (var file = new FileStream(beside, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UserAlone }))
            {
                JsonSerializer.Serialize(file, next, ToolJson.Default.UserFileContents);
            }

            File.Move(beside, path, overwrite: true);
        }
        catch
        {
            File.Delete(beside);
            throw;
        }

        contents = next;
    }
}

public sealed record Fixture(DateTimeOffset MadeAt, FixtureTeam First, FixtureTeam Second)
{
    public IEnumerable<FixtureTeam> Teams => [First, Second];
}

public sealed record FixtureTeam(Guid Id, string Name, IReadOnlyList<FixtureMember> Members);

public sealed record FixtureMember(string Address, string Role);

internal sealed record TestAccount(string Address, SavedPasskey Passkey);

internal sealed record UserFileContents(IReadOnlyList<TestAccount> Accounts, Fixture? Fixture);
