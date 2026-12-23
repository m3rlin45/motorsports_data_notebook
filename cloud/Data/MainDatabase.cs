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

    public bool IndependentSecurityLedgerConfigured => ledger?.HasIndependentBucket == true;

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
    /// changing the sign-in's last use. A ledgered change with independent protection
    /// enabled must have a durable intent before commit and a matching confirmation before
    /// returning success.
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
        var writer = role == SignInDatabase.Role && !readOnly ? ledger : null;
        var operation = new LedgerOperation(Guid.CreateVersion7());
        IReadOnlyList<SecurityLedgerEvent> changes = [];
        var committing = false;
        var committed = false;
        try
        {
            T done;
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

                var held = new Transaction(connection, transaction, cancel, role);
                if (actor is not null)
                {
                    await held.ActAsAsync(actor);
                }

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
                    if (held.HasCriticalWrites && (readOnly || ledgerWork))
                    {
                        throw new SecurityProtectionException(
                            SecurityProtectionOutcome.NotApplied,
                            "a read-only or ledger maintenance transaction may not perform security-critical writes"
                        );
                    }

                    if (writer is not null)
                    {
                        // Inspect every sign-in write transaction, including ledger maintenance.
                        // The declaration cannot suppress protection for a captured change.
                        changes = await held.ReadAsync(SecurityLedgerSql.OfOperation, operation);
                        if (changes.Count > 0 && (!held.HasCriticalWrites || ledgerWork))
                        {
                            throw new SecurityProtectionException(
                                SecurityProtectionOutcome.NotApplied,
                                "an ordinary write produced a security ledger event; the change was not applied"
                            );
                        }

                        // A critical statement that changed no protected state requires no intent.
                        if (writer.HasIndependentBucket && changes.Count > 0)
                        {
                            try
                            {
                                if (!await writer.WriteIntentAsync(new SecurityLedgerOperation(operation.Id, changes), cancel) || cancel.IsCancellationRequested)
                                {
                                    throw new SecurityProtectionException(SecurityProtectionOutcome.NotApplied);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                // No commit was sent. Disposal rolls back every intended
                                // change, even if the intent upload actually reached Osaka.
                                throw new SecurityProtectionException(SecurityProtectionOutcome.NotApplied);
                            }
                        }
                    }
                    committing = true;
                    await transaction.CommitAsync(cancel);
                    committed = true;
                }
            }

            // Only an acknowledged PostgreSQL commit can produce a confirmation here. The
            // durable outbox allows the drain to reconcile a missing commit reply or upload.
            if (writer is not null && changes.Count > 0)
            {
                var copied = await CopyCommittedOperationAsync(writer, new SecurityLedgerOperation(operation.Id, changes), cancel);
                if (!copied.Source)
                {
                    Console.Error.WriteLine("Security ledger source copy incomplete; the scheduled drain will retry.");
                }
                if (writer.HasIndependentBucket && !copied.Independent)
                {
                    throw new SecurityProtectionException(SecurityProtectionOutcome.Committed);
                }
            }

            return done;
        }
        // A constraint violation, serialization failure or deadlock returned by PostgreSQL
        // establishes rollback. Other errors (including server shutdown or lost replies)
        // need not establish whether commit happened.
        catch (PostgresException refused) when (
            committing && !committed && changes.Count > 0
            && (refused.SqlState.StartsWith("23", StringComparison.Ordinal) || refused.SqlState is "40001" or "40P01")
        )
        {
            throw new SecurityProtectionException(
                SecurityProtectionOutcome.NotApplied,
                $"the database refused the security change's commit ({refused.SqlState}); the change was not applied"
            );
        }
        catch (Exception failed) when (committing && changes.Count > 0 && failed is NpgsqlException or OperationCanceledException)
        {
            // A connection loss or cancellation during commit can hide a durable commit.
            // An acknowledged commit followed by an interruption leaves the outbox to reconcile.
            throw new SecurityProtectionException(committed ? SecurityProtectionOutcome.Committed : SecurityProtectionOutcome.Unknown);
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

    // The hourly drain reads only committed rows. It reconstructs the entire operation, even
    // when only some legacy rows lack their copy markers. A retrospective intent is paired with
    // a confirmation; it does not prove that a pre-cutover transaction required an intent.
    // The explicit backfill, used with writers fenced, also covers rows marked by v1.
    public async Task<bool> DrainSecurityLedgerAsync(CancellationToken cancel, bool backfill = false)
    {
        if (ledger is not { } writer || (backfill && !writer.HasIndependentBucket))
        {
            throw new InvalidOperationException("The security ledger drain has no required writer configured.");
        }

        var after = Guid.Empty;
        var allCopied = true;
        while (true)
        {
            var pending = await InTransactionAsync(
                SignInDatabase.Role,
                transaction => transaction.ReadAsync(SecurityLedgerSql.Pending, new LedgerPending(writer.HasIndependentBucket, backfill, after)),
                cancel,
                readOnly: true,
                ledgerWork: true
            );
            if (pending.Count == 0)
            {
                return allCopied;
            }
            foreach (var operation in pending)
            {
                var changes = await InTransactionAsync(
                    SignInDatabase.Role,
                    transaction => transaction.ReadAsync(SecurityLedgerSql.OfOperation, operation),
                    cancel,
                    readOnly: true,
                    ledgerWork: true
                );
                if (changes.Count == 0)
                {
                    return false;
                }

                var complete = new SecurityLedgerOperation(operation.Id, changes);
                if (writer.HasIndependentBucket && !await writer.WriteIntentAsync(complete, cancel))
                {
                    return false;
                }
                var copied = await CopyCommittedOperationAsync(writer, complete, cancel);
                if (writer.HasIndependentBucket && !copied.Independent)
                {
                    return false;
                }
                // Tokyo can remain unavailable without blocking independent confirmations
                // of subsequent operations. Report the failed source copies and retry them
                // on the next run; advancing the cursor avoids looping on the first failure.
                allCopied &= copied.Source;
            }
            after = pending[^1].Id;
        }
    }

    private async Task<LedgerCopies> CopyCommittedOperationAsync(
        ISecurityLedgerWriter writer,
        SecurityLedgerOperation operation,
        CancellationToken cancel
    )
    {
        var copied = await writer.WriteCommittedAsync(operation, cancel);
        try
        {
            // Mark the complete operation in one transaction. A crash before marking
            // simply produces another immutable attempt on retry.
            var marked = await InTransactionAsync(
                SignInDatabase.Role,
                transaction => transaction.RunAsync(SecurityLedgerSql.Mark, new LedgerMark(operation.OperationId, copied.Source, copied.Independent)),
                cancel,
                ledgerWork: true
            );
            return marked == operation.Events.Count ? copied : new LedgerCopies(false, false);
        }
        catch (DatabaseException)
        {
            return new LedgerCopies(false, false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        token?.Dispose();
        ledger?.Dispose();
    }
}
