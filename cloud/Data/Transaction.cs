using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Dapper;
using Npgsql;

namespace InfernoCloud.Data;

// One transaction on the main database, as a role of ours: what the data layer's methods send their statements
// through (`MainDatabase.InTransactionAsync{T}`). Nothing outside the data layer is handed one.
internal sealed class Transaction
{
    private readonly NpgsqlConnection connection;
    private readonly NpgsqlTransaction transaction;
    private readonly CancellationToken cancel;
    private readonly string role;

    static Transaction() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    internal static ConstructorInfo? RowConstructor(Type row, string[] columns, Type[] types) =>
        SqlMapper.GetTypeMap(row) is var map && map.FindExplicitConstructor() is { } chosen ? chosen : map.FindConstructor(columns, types);

    internal Transaction(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancel, string role)
    {
        this.connection = connection;
        this.transaction = transaction;
        this.cancel = cancel;
        this.role = role;
    }

    // Whether the work gave the transaction up (`Abandon`): it is rolled back, not committed, when the work
    // returns.
    internal bool Abandoned { get; private set; }

    // A statement declared security-critical has been sent in this transaction. It may
    // affect zero rows. The ledger captures the changes that actually occurred.
    internal bool HasCriticalWrites { get; private set; }

    // Who acts in the transaction, once named (`ActAsAsync`); null until then, and in a transaction that never
    // names one.
    internal Actor? Actor { get; private set; }

    // Names who acts, for the rest of the transaction (#433, ruling 90): the two settings the trigger on a
    // membership reads for its audit row (`audit.actor_kind`, `audit.actor_id`), set by one constant text with the
    // kind and the id as parameters, and local to the transaction, so that they end with it, committed, rolled
    // back or abandoned, and a pooled connection carries nothing to the next transaction. Named once: at the start
    // (`MainDatabase.InTransactionAsync{T}`), or, where the actor is known only from what the transaction reads
    // (an invitation accepted: the account is the passkey's), as soon as it is known and before any membership is
    // written. InvalidOperationException: The transaction has named its actor already.
    internal async Task ActAsAsync(Actor actor)
    {
        if (Actor is { } named)
        {
            throw new InvalidOperationException($"The transaction named its actor ({named.Kind}) already: a transaction has one actor, named once.");
        }

        await using (
            var name = new NpgsqlCommand(
                "select set_config('audit.actor_kind', @kind, true), set_config('audit.actor_id', @id, true)",
                connection,
                transaction
            )
        )
        {
            name.Parameters.AddWithValue("kind", actor.Kind);
            name.Parameters.AddWithValue("id", actor.Id?.ToString() ?? "");
            await name.ExecuteNonQueryAsync(cancel);
        }

        Actor = actor;
    }

    internal async Task NameLedgerOperationAsync(Guid operation)
    {
        await using var name = new NpgsqlCommand("select set_config('recovery.transaction_id', @operation, true)", connection, transaction);
        name.Parameters.AddWithValue("operation", operation.ToString("D"));
        await name.ExecuteNonQueryAsync(cancel);
    }

    internal async Task WaitAtMostAsync(TimeSpan most)
    {
        await using var wait = new NpgsqlCommand("select set_config('lock_timeout', @most, true)", connection, transaction);
        wait.Parameters.AddWithValue("most", $"{(long)most.TotalMilliseconds}ms");
        await wait.ExecuteNonQueryAsync(cancel);
    }

    // Gives the transaction up: it is rolled back when the work returns. For a statement the database refused in a
    // way the work has an answer for, after which the transaction can do nothing more.
    internal void Abandon() => Abandoned = true;

    internal Task<int> RunAsync<TArguments>(Statement<TArguments, None> statement, TArguments arguments)
        where TArguments : notnull => connection.ExecuteAsync(StatementCommand(statement, arguments));

    internal Task<int> RunAsync<TArguments>(MembershipWrite<TArguments> write, TArguments arguments)
        where TArguments : notnull => write.RunAsync(this, arguments);

    internal Task<TRow> ReadOneAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => connection.QuerySingleAsync<TRow>(StatementCommand(statement, arguments));

    internal async Task<TRow?> ReadOptionalAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull
        where TRow : class => await connection.QuerySingleOrDefaultAsync<TRow>(StatementCommand(statement, arguments));

    internal async Task<IReadOnlyList<TRow>> ReadAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => [.. await connection.QueryAsync<TRow>(StatementCommand(statement, arguments))];

    internal Task<TRow> WayInAsync<TRow>([ConstantExpected] string text, object? arguments) =>
        connection.QuerySingleAsync<TRow>(Command(text, arguments));

    // The guard's side effects are transient sign-in use or ordinary retention cleanup.
    // The raw SQL door is reserved for those audited functions.
    internal Task<TRow> WayInWriteAsync<TRow>([ConstantExpected] Security classification, [ConstantExpected] string text, object? arguments) =>
        classification == Security.Ordinary
            ? connection.QuerySingleAsync<TRow>(Command(text, arguments))
            : throw new ArgumentOutOfRangeException(nameof(classification), "The guard's functions may only perform ordinary writes.");

    internal Task<int> RunAsync<TArguments>(Statement<TArguments, None> statement, TArguments arguments, Guid team)
        where TArguments : notnull => connection.ExecuteAsync(StatementCommand(statement, OfTeam(arguments, team)));

    internal Task<TRow> ReadOneAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, Guid team)
        where TArguments : notnull => connection.QuerySingleAsync<TRow>(StatementCommand(statement, OfTeam(arguments, team)));

    internal async Task<TRow?> ReadOptionalAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, Guid team)
        where TArguments : notnull
        where TRow : class => await connection.QuerySingleOrDefaultAsync<TRow>(StatementCommand(statement, OfTeam(arguments, team)));

    internal async Task<IReadOnlyList<TRow>> ReadAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, Guid team)
        where TArguments : notnull => [.. await connection.QueryAsync<TRow>(StatementCommand(statement, OfTeam(arguments, team)))];

    private CommandDefinition StatementCommand<TArguments, TRow>(Statement<TArguments, TRow> statement, object? arguments)
        where TArguments : notnull
    {
        if (statement.Classification == Security.Critical)
        {
            if (role != SignInDatabase.Role)
            {
                throw new InvalidOperationException("A security-critical write requires the sign-in transaction role.");
            }

            HasCriticalWrites = true;
        }

        return Command(statement.Text, arguments);
    }

    private CommandDefinition Command(string text, object? arguments) =>
        new(text, arguments is None ? null : arguments, transaction, cancellationToken: cancel);

    internal const string TeamParameter = "team";

    private static DynamicParameters OfTeam<TArguments>(TArguments arguments, Guid team)
        where TArguments : notnull
    {
        if (NamesNoTeam<TArguments>.Failure is { } failure)
        {
            throw new InvalidOperationException(failure);
        }

        var parameters = new DynamicParameters(arguments is None ? null : arguments);
        parameters.Add(TeamParameter, team);
        return parameters;
    }

    private static class NamesNoTeam<TArguments>
    {
        public static readonly string? Failure = typeof(TArguments)
            .GetProperties()
            .Any(property => string.Equals(property.Name, TeamParameter, StringComparison.OrdinalIgnoreCase))
            ? $"{typeof(TArguments).Name} has a property named team; a team statement is given its team by the guard, never by its arguments."
            : null;
    }
}

// The database failed a data layer's method in a way its caller has no result for: it could not be reached, or
// refused a statement. A lost commit reply can leave its result unknown. The message says what the database said,
// without the detail that can quote a row's values (a service's connections never ask for it, `Database.Open`),
// and the driver's own exception is not handed out.
public class DatabaseException : Exception
{
    internal DatabaseException(string message, string? sqlState = null, string? constraint = null)
        : base(message)
    {
        SqlState = sqlState;
        Constraint = constraint;
    }

    internal string? SqlState { get; }

    internal string? Constraint { get; }

    internal bool IsUniqueViolationOf(string constraint) => SqlState == "23505" && Constraint == constraint;
}


// A ledgered transaction has three distinct failure outcomes. A failed precommit intent
// leaves the change unapplied; a lost commit reply leaves its outcome unknown; a lost
// confirmation after an acknowledged database commit leaves the change applied.
public enum SecurityProtectionOutcome
{
    NotApplied,
    Committed,
    Unknown,
}

public sealed class SecurityProtectionException(SecurityProtectionOutcome outcome, string? reason = null) : DatabaseException(
    reason ?? (outcome switch
    {
        SecurityProtectionOutcome.NotApplied => "the security change was not applied because independent protection could not be confirmed; retry when available",
        SecurityProtectionOutcome.Committed => "the security change committed locally; independent protection is incomplete",
        _ => "the security change's commit outcome is unknown; verify current state before retrying",
    })
)
{
    public SecurityProtectionOutcome Outcome { get; } = outcome;
}
