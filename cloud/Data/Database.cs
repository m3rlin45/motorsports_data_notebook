using Npgsql;

namespace InfernoCloud.Data;

public static class Database
{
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
