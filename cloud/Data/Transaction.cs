using Dapper;
using Npgsql;

namespace InfernoCloud.Data;

/// <summary>
/// One transaction on the main database, as a role of ours: what the data layer's methods send
/// their statements through (<see cref="MainDatabase.InTransactionAsync{T}"/>). Nothing outside
/// the data layer is handed one.
/// </summary>
internal sealed class Transaction
{
    private readonly NpgsqlConnection connection;
    private readonly NpgsqlTransaction transaction;
    private readonly CancellationToken cancel;

    /// <summary>
    /// How a row's columns are matched to its record: by name, case and underscores aside
    /// (<c>is_taken</c> is <c>IsTaken</c>). Set before any statement is sent, here and nowhere
    /// else, and the rule the statement check reads names by (#443 K10.4: an earlier build's check
    /// ignored underscores where the library did not, and reads threw while the check passed).
    /// </summary>
    static Transaction() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    internal Transaction(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancel)
    {
        this.connection = connection;
        this.transaction = transaction;
        this.cancel = cancel;
    }

    /// <summary>Runs a statement that answers no rows.</summary>
    /// <returns>How many rows it wrote.</returns>
    internal Task<int> RunAsync<TArguments>(Statement<TArguments, None> statement, TArguments arguments)
        where TArguments : notnull => connection.ExecuteAsync(Command(statement.Text, arguments));

    /// <summary>Runs a statement that answers exactly one row.</summary>
    internal Task<TRow> ReadOneAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => connection.QuerySingleAsync<TRow>(Command(statement.Text, arguments));

    /// <summary>Runs a statement that answers one row or none.</summary>
    /// <returns>The row, or null when it answered none.</returns>
    internal async Task<TRow?> ReadOptionalAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull
        where TRow : class => await connection.QuerySingleOrDefaultAsync<TRow>(Command(statement.Text, arguments));

    /// <summary>Runs a statement and reads every row it answers.</summary>
    internal async Task<IReadOnlyList<TRow>> ReadAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments)
        where TArguments : notnull => [.. await connection.QueryAsync<TRow>(Command(statement.Text, arguments))];

    private CommandDefinition Command(string text, object arguments) =>
        new(text, arguments is None ? null : arguments, transaction, cancellationToken: cancel);
}

/// <summary>
/// The database failed a data layer's method in a way its caller has no result for: it could not
/// be reached, or refused a statement. Whatever the method had written is rolled back. The message
/// says what the database said, without the detail that can quote a row's values (a service's
/// connections never ask for it, <see cref="Database.Open"/>), and the driver's own exception is
/// not handed out.
/// </summary>
public sealed class DatabaseException : Exception
{
    internal DatabaseException(string message)
        : base(message) { }
}
