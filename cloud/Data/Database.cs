using Npgsql;

namespace InfernoCloud.Data;

/// <summary>Opens a program's connections to the main database (#434 B10).</summary>
public static class Database
{
    /// <summary>
    /// A pool of connections for one program.
    /// </summary>
    /// <param name="settings">Where the database is and which login to use.</param>
    /// <param name="poolSize">
    /// The most connections this process may hold. It is always given: the driver's own default is
    /// 100, and the smallest instance has about 25 for every program together.
    /// </param>
    /// <param name="password">
    /// What to sign in with, asked at each new connection: on Cloud SQL the service account's
    /// token (<see cref="MetadataToken"/>). Null for a server that asks for none (the tests').
    /// </param>
    /// <param name="commandTimeout">
    /// How long a statement may run; null leaves the driver's 30 seconds. The migrator passes
    /// <see cref="TimeSpan.Zero"/>, for no limit: a migration file may take longer.
    /// </param>
    /// <param name="errorDetail">
    /// Whether an error carries the database's own detail, which can quote a row's values. Off
    /// for a service. On for the run's two steps: theirs name roles and tables, never a team's
    /// rows, and the detail is what says why a statement was refused.
    /// </param>
    public static NpgsqlDataSource Open(
        DatabaseSettings settings,
        int poolSize,
        Func<CancellationToken, ValueTask<string>>? password = null,
        TimeSpan? commandTimeout = null,
        bool errorDetail = false
    )
    {
        var text = new NpgsqlConnectionStringBuilder
        {
            Host = settings.Host,
            Port = settings.Port,
            Database = settings.Database,
            Username = settings.User,
            MaxPoolSize = poolSize,
            // A connection goes through Google's proxy, by a socket inside the container: the
            // proxy encrypts what leaves it, and there is nothing of ours to encrypt before it.
            SslMode = SslMode.Disable,
            // What a request set on a connection is put back before the next one gets it. This is
            // the driver's default; it is written here because the guard rests on it (#433, ruling 64).
            NoResetOnClose = false,
            IncludeErrorDetail = errorDetail,
        };
        if (commandTimeout is { } timeout)
        {
            text.CommandTimeout = (int)timeout.TotalSeconds;
        }

        var builder = new NpgsqlDataSourceBuilder(text.ConnectionString);
        if (password is not null)
        {
            // Asked once per connection opened, not per use of one, and never in the background.
            builder.UsePasswordProvider(
                _ => password(CancellationToken.None).AsTask().GetAwaiter().GetResult(),
                (_, cancel) => password(cancel)
            );
        }

        return builder.Build();
    }
}
