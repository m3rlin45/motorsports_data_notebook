namespace InfernoCloud.Data;

/// <summary>
/// Where a program's database is and which login it signs in as (#434 B4, B10). On Cloud Run the
/// three values are set on the service or the job by OpenTofu, and only in an environment that has
/// a database: production runs the same image with none of them until its switch is on (#433,
/// ruling 57), so a program must start and answer without them.
/// </summary>
/// <param name="Host">
/// A folder holding the server's Unix socket (on Cloud Run, <c>/cloudsql/&lt;project&gt;:&lt;region&gt;:&lt;instance&gt;</c>,
/// which is Google's proxy), or a host name (a local server, the tests).
/// </param>
/// <param name="Database">The database's name.</param>
/// <param name="User">
/// The login. On Cloud SQL it is the program's service account, written without its
/// <c>.gserviceaccount.com</c>.
/// </param>
/// <param name="Port">The server's port: PostgreSQL's own unless a test says otherwise.</param>
public sealed record DatabaseSettings(string Host, string Database, string User, int Port = 5432)
{
    /// <summary>The variable that names the Cloud SQL instance, as Cloud Run mounts its socket.</summary>
    public const string InstanceVariable = "DATABASE_INSTANCE";

    /// <summary>The variable that names the database.</summary>
    public const string NameVariable = "DATABASE_NAME";

    /// <summary>The variable that names the login.</summary>
    public const string UserVariable = "DATABASE_USER";

    /// <summary>
    /// The settings Cloud Run gave this program, or null where the environment has no database.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The instance is named and the database or the login is not: half a configuration is a
    /// mistake in the infrastructure, never "no database".
    /// </exception>
    public static DatabaseSettings? FromEnvironment() => From(Environment.GetEnvironmentVariable);

    /// <summary><see cref="FromEnvironment"/>, reading the variables through <paramref name="read"/>.</summary>
    public static DatabaseSettings? From(Func<string, string?> read)
    {
        if (read(InstanceVariable) is not { Length: > 0 } instance)
        {
            return null;
        }

        string Required(string name) =>
            read(name) is { Length: > 0 } value
                ? value
                : throw new InvalidOperationException(
                    $"{InstanceVariable} names a database instance and {name} is not set."
                );

        return new DatabaseSettings($"/cloudsql/{instance}", Required(NameVariable), Required(UserVariable));
    }

#if DEBUG
    /// <summary>The variable that names a local server's host, read only by a desk's run.</summary>
    public const string HostVariable = "DATABASE_HOST";

    /// <summary>The variable that names a local server's port, read only by a desk's run.</summary>
    public const string PortVariable = "DATABASE_PORT";

    /// <summary>
    /// The settings of a run at a desk (<c>INFERNO_ENVIRONMENT=local</c>): a PostgreSQL by host and
    /// port, the throwaway one the tests use or another, signed in to with no password. Only the
    /// local run reads these, never <see cref="FromEnvironment"/>; null where no host is named.
    /// Compiled into a Debug build only, like the local environment: the published image has no
    /// way to a database without the metadata server's token.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A host is named and the database, the login or a port that is a number is not.
    /// </exception>
    public static DatabaseSettings? FromLocal(Func<string, string?> read)
    {
        if (read(HostVariable) is not { Length: > 0 } host)
        {
            return null;
        }

        string Required(string name) =>
            read(name) is { Length: > 0 } value
                ? value
                : throw new InvalidOperationException($"{HostVariable} names a local database and {name} is not set.");

        var port = read(PortVariable) switch
        {
            null or "" => 5432,
            var given when int.TryParse(given, out var number) && number is > 0 and < 65536 => number,
            var other => throw new InvalidOperationException($"{PortVariable} is '{other}', which is not a port."),
        };
        return new DatabaseSettings(host, Required(NameVariable), Required(UserVariable), port);
    }
#endif
}
