namespace InfernoCloud.SignIn;

/// <summary>
/// Where the environment keeps its mail key (#434, slice 5): the resource name of a secret in
/// Secret Manager, <c>projects/PROJECT/secrets/SECRET</c>, whose latest version is the key. The
/// name is all a program is told; the key itself is read at the first send, by the program's own
/// account, and is never in the repository, the OpenTofu state, an environment variable, a job's
/// arguments or a log.
/// <para>
/// A program learns it as it learns the database (<c>DatabaseSettings</c>): set on a service's
/// revision by the deploy step and on a job by OpenTofu, and only where the environment has what
/// #434 adds. Absent (production until its switch), no sender is built, and a command that needs
/// mail says so and fails.
/// </para>
/// </summary>
public sealed class MailKeySecret
{
    /// <summary>The variable that names the secret.</summary>
    public const string Variable = "MAIL_KEY_SECRET";

    private MailKeySecret(string name) => Name = name;

    /// <summary>The secret's resource name, as it goes into Secret Manager's address: <c>projects/PROJECT/secrets/SECRET</c>.</summary>
    public string Name { get; }

    /// <summary>The secret this program was told, or null where the environment has none.</summary>
    /// <exception cref="InvalidOperationException">
    /// The variable is set to what is not a secret's resource name: a mistake in the
    /// infrastructure, never "no mail key".
    /// </exception>
    public static MailKeySecret? FromEnvironment() => From(Environment.GetEnvironmentVariable);

    /// <summary><see cref="FromEnvironment"/>, reading the variable through <paramref name="read"/>.</summary>
    public static MailKeySecret? From(Func<string, string?> read) =>
        read(Variable) switch
        {
            null or "" => null,
            var name when IsName(name) => new MailKeySecret(name),
            _ => throw new InvalidOperationException($"{Variable} is set and is not a secret's resource name (projects/PROJECT/secrets/SECRET)."),
        };

    /// <summary>
    /// A secret's resource name, which goes into a URL's path as it is, so held to its form: a
    /// project's id (6 to 30 lower-case letters, digits and hyphens, a letter first, no hyphen
    /// last) and a secret's id (1 to 255 ASCII letters, digits, hyphens and underscores).
    /// </summary>
    private static bool IsName(string name) =>
        name.Split('/') is ["projects", var project, "secrets", var secret]
        && project.Length is >= 6 and <= 30
        && char.IsAsciiLetterLower(project[0])
        && project[^1] != '-'
        && project.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
        && secret.Length is >= 1 and <= 255
        && secret.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
