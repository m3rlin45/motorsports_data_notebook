using System.Data;
using System.Diagnostics.CodeAnalysis;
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
    /// <param name="pool">
    /// The most connections it may hold: a service's (<see cref="ConnectionBudget.ServicePool"/>),
    /// or a command's (<see cref="ConnectionBudget.Command"/>).
    /// </param>
    public static MainDatabase? FromEnvironment(int pool = ConnectionBudget.ServicePool)
    {
        if (DatabaseSettings.FromEnvironment() is not { } settings)
        {
            return null;
        }

        var token = new MetadataToken();
        return new MainDatabase(Database.Open(settings, pool, token.GetAsync), token);
    }

#if DEBUG
    /// <summary>
    /// The database a run at a desk names (<see cref="DatabaseSettings.FromLocal"/>), signed in to
    /// with no password; null where it names none. Called only where the program was told it is
    /// the local environment.
    /// </summary>
    /// <param name="pool">The most connections it may hold, as in <see cref="FromEnvironment"/>.</param>
    public static MainDatabase? FromLocalEnvironment(int pool = ConnectionBudget.ServicePool) =>
        DatabaseSettings.FromLocal(Environment.GetEnvironmentVariable) is { } settings ? Open(settings, pool: pool) : null;
#endif

    /// <summary>The database at <paramref name="settings"/>.</summary>
    /// <param name="settings">Where it is and as whom to sign in.</param>
    /// <param name="password">Asked at each new connection; null where the server asks for none.</param>
    /// <param name="pool">The most connections it may hold, as in <see cref="FromEnvironment"/>.</param>
    public static MainDatabase Open(
        DatabaseSettings settings,
        Func<CancellationToken, ValueTask<string>>? password = null,
        int pool = ConnectionBudget.ServicePool
    ) => new(Database.Open(settings, pool, password), null);

#if DEBUG
    /// <summary>
    /// The database over a pool the tests' cluster made, which signs the pool's connections in
    /// before a test is handed it. The pool is taken in, and nothing is handed out. The tests
    /// build Debug; the published programs are Release and do not have it.
    /// </summary>
    internal static MainDatabase Over(NpgsqlDataSource source) => new(source, null);
#endif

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

    /// <summary>
    /// One transaction as <paramref name="role"/>, which the login takes first thing (a login
    /// inherits nothing, #443 K10.1): committed when <paramref name="work"/> returns, rolled back
    /// when it throws or abandons the transaction (<see cref="Transaction.Abandon"/>). What the
    /// database refuses, or a connection that cannot be had, reaches the caller as a
    /// <see cref="DatabaseException"/>, never as the driver's own.
    /// </summary>
    /// <remarks>
    /// Ordinary transactions are READ COMMITTED and READ WRITE whatever the database's defaults say.
    /// Sign-in host views can instead use one read-only snapshot for authorization and data, without
    /// changing the sign-in's last use.
    /// </remarks>
    /// <param name="role">
    /// The role, a constant of the data layer's: it is written into the statement's text, so the
    /// analyser holds it to a constant as it holds a statement's (<see cref="Statement{TArguments, TRow}"/>).
    /// </param>
    /// <param name="actor">
    /// Who acts, named to the database right after the role, for the transaction only
    /// (<see cref="Transaction.ActAsAsync"/>; #433, ruling 90); null where the work names it once it
    /// knows it, or where it writes no membership.
    /// </param>
    /// <param name="readOnly">Whether to use a read-only snapshot instead of a read-write transaction.</param>
    internal async Task<T> InTransactionAsync<T>(
        [ConstantExpected] string role,
        Func<Transaction, Task<T>> work,
        CancellationToken cancel,
        Actor? actor = null,
        bool readOnly = false
    )
    {
        try
        {
            await using var connection = await source.OpenConnectionAsync(cancel);
            await using var transaction = await connection.BeginTransactionAsync(readOnly ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, cancel);
            await using (
                var take = readOnly
                    ? new NpgsqlCommand($"set transaction read only; set local role {role}", connection, transaction)
                    : new NpgsqlCommand($"set transaction read write; set local role {role}", connection, transaction)
            )
            {
                await take.ExecuteNonQueryAsync(cancel);
            }

            var held = new Transaction(connection, transaction, cancel);
            if (actor is not null)
            {
                await held.ActAsAsync(actor);
            }

            var done = await work(held);
            if (held.Abandoned)
            {
                await transaction.RollbackAsync(cancel);
            }
            else
            {
                await transaction.CommitAsync(cancel);
            }

            return done;
        }
        catch (PostgresException refused)
        {
            throw new DatabaseException($"the database refused ({refused.SqlState} {refused.MessageText})", refused.SqlState, refused.ConstraintName);
        }
        catch (NpgsqlException failed)
        {
            throw new DatabaseException($"the database could not be reached or failed ({failed.Message})");
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        token?.Dispose();
    }
}
