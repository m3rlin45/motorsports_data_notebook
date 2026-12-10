using Npgsql;

namespace InfernoCloud.Data;

/// <summary>
/// A service's own way to the main database, and the only thing of the data layer a service
/// holds. The connections stay inside it: nothing outside the data layer is handed one, nor the
/// pool they come from, so that no code but the data layer's can send the database a statement
/// (#443 K10.4, the reference check).
/// </summary>
public sealed class MainDatabase : IAsyncDisposable
{
    private readonly NpgsqlDataSource source;
    private readonly MetadataToken? token;

    private MainDatabase(NpgsqlDataSource source, MetadataToken? token)
    {
        this.source = source;
        this.token = token;
    }

    /// <summary>
    /// The database the environment names, signed in to as the program's own service account; or
    /// null where the environment has none (production, until its switch is on).
    /// </summary>
    public static MainDatabase? FromEnvironment()
    {
        if (DatabaseSettings.FromEnvironment() is not { } settings)
        {
            return null;
        }

        var token = new MetadataToken();
        return new MainDatabase(Database.Open(settings, ConnectionBudget.ServicePool, token.GetAsync), token);
    }

    /// <summary>The database at <paramref name="settings"/>, with a service's pool.</summary>
    /// <param name="settings">Where it is and as whom to sign in.</param>
    /// <param name="password">Asked at each new connection; null where the server asks for none.</param>
    public static MainDatabase Open(DatabaseSettings settings, Func<CancellationToken, ValueTask<string>>? password = null) =>
        new(Database.Open(settings, ConnectionBudget.ServicePool, password), null);

    /// <summary>
    /// Signs in and asks the database for an answer, which is what <c>/health</c> reports.
    /// </summary>
    /// <returns>
    /// Null when it answered; otherwise why it did not, for the service's own log. The reason
    /// names the login and the database and is never part of a public answer.
    /// </returns>
    public async Task<Exception?> SignInAsync(CancellationToken cancel)
    {
        try
        {
            await using var command = source.CreateCommand("select 1");
            await command.ExecuteScalarAsync(cancel);
            return null;
        }
        catch (NpgsqlException refused)
        {
            return refused;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        token?.Dispose();
    }
}
