using System.Data;
using System.Diagnostics.CodeAnalysis;
using Npgsql;

namespace InfernoCloud.Data;

public sealed class MainDatabase : IAsyncDisposable
{
    private readonly NpgsqlDataSource source;
    private readonly MetadataToken? token;
    private ISecurityLedgerWriter? ledger;

    private MainDatabase(NpgsqlDataSource source, MetadataToken? token)
    {
        this.source = source;
        this.token = token;
    }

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

    // Signs in and asks the database for an answer, which is what `/health` reports. Null when it answered;
    // otherwise why it did not, for the service's own log. The reason names the login and the database and is
    // never part of a public answer.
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

    public void ConfigureSecurityLedger(ISecurityLedgerWriter writer)
    {
        if (ledger is not null)
        {
            throw new InvalidOperationException("The security ledger writer is already configured.");
        }
        ledger = writer;
    }

    public bool SecurityLedgerConfigured => ledger is not null;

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
        bool readOnly = false,
        bool ledgerWork = false
    )
    {
        try
        {
            T done;
            IReadOnlyList<SecurityLedgerEvent> changes = [];
            var writer = role == SignInDatabase.Role && !readOnly && !ledgerWork ? ledger : null;
            await using (var connection = await source.OpenConnectionAsync(cancel))
            await using (var transaction = await connection.BeginTransactionAsync(readOnly ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, cancel))
            {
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

                var operation = new LedgerOperation(Guid.CreateVersion7());
                if (writer is not null)
                {
                    await held.NameLedgerOperationAsync(operation.Id);
                }

                done = await work(held);
                if (held.Abandoned)
                {
                    await transaction.RollbackAsync(cancel);
                }
                else
                {
                    if (writer is not null)
                    {
                        changes = await held.ReadAsync(SecurityLedgerSql.OfOperation, operation);
                        if (
                            writer.HasIndependentBucket
                            && changes.Count > 0
                            && !SecurityLedgerEvent.MayProceedWithPending(changes)
                            && (await held.ReadOneAsync(SecurityLedgerSql.HasPreviousPending, operation)).IsTaken
                        )
                        {
                            throw new SecurityProtectionException(locallyApplied: false);
                        }
                    }
                    await transaction.CommitAsync(cancel);
                }
            }

            // Never make a local revocation wait for external storage before committing. The
            // outbox and the mutation committed together. A refused or uncertain commit has no
            // success response, and a later drain reads only transactions that actually committed.
            if (writer is not null && changes.Count > 0 && !await CopySecurityEventsAsync(writer, changes, cancel))
            {
                if (writer.HasIndependentBucket)
                {
                    throw new SecurityProtectionException(locallyApplied: true);
                }
                Console.Error.WriteLine("Security ledger source copy incomplete; the scheduled drain will retry.");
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

    // The hourly drain retries committed outbox records after a failed request, lost commit
    // reply or stopped container. A duplicate immutable upload never substitutes for a copy
    // confirmation, and replay deduplicates by event ID.
    public async Task<bool> DrainSecurityLedgerAsync(CancellationToken cancel)
    {
        if (ledger is not { } writer)
        {
            throw new InvalidOperationException("No security ledger writer is configured.");
        }
        while (true)
        {
            var pending = await InTransactionAsync(
                SignInDatabase.Role,
                transaction => transaction.ReadAsync(SecurityLedgerSql.Pending, new LedgerPending(writer.HasIndependentBucket)),
                cancel,
                readOnly: true,
                ledgerWork: true
            );
            if (pending.Count == 0)
            {
                return true;
            }
            if (!await CopySecurityEventsAsync(writer, pending, cancel))
            {
                return false;
            }
        }
    }

    private async Task<bool> CopySecurityEventsAsync(ISecurityLedgerWriter writer, IReadOnlyList<SecurityLedgerEvent> changes, CancellationToken cancel)
    {
        foreach (var change in changes)
        {
            var copied = await writer.WriteAsync(change, cancel);
            try
            {
                // A crash before marking simply produces another immutable copy on retry.
                await InTransactionAsync(
                    SignInDatabase.Role,
                    transaction => transaction.RunAsync(SecurityLedgerSql.Mark, new LedgerMark(change.Id, copied.Source, copied.Independent)),
                    cancel,
                    ledgerWork: true
                );
            }
            catch (DatabaseException)
            {
                return false;
            }
            if ((!copied.Source && change.CopiedAt is null) || (writer.HasIndependentBucket && !copied.Independent && change.ProtectedAt is null))
            {
                return false;
            }
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        token?.Dispose();
        ledger?.Dispose();
    }
}
