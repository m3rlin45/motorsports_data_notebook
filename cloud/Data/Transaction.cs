using System.Diagnostics.CodeAnalysis;
using System.Reflection;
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

    /// <summary>
    /// The constructor a row record is read through, given the columns a statement answers and the
    /// types the driver reads them as, as the library picks it for every read here: by position, by
    /// name (case and underscores aside) and by type; null when it would pick none, and the read
    /// would throw. The statement check (#443 K10.4) asks this, so that it and the reads hold row
    /// records to one rule. A constructor of no parameters means the record would be read by its
    /// members, where a column that names none is dropped unseen.
    /// </summary>
    internal static ConstructorInfo? RowConstructor(Type row, string[] columns, Type[] types) =>
        SqlMapper.GetTypeMap(row) is var map && map.FindExplicitConstructor() is { } chosen ? chosen : map.FindConstructor(columns, types);

    internal Transaction(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancel)
    {
        this.connection = connection;
        this.transaction = transaction;
        this.cancel = cancel;
    }

    /// <summary>
    /// Whether the work gave the transaction up (<see cref="Abandon"/>): it is rolled back, not
    /// committed, when the work returns.
    /// </summary>
    internal bool Abandoned { get; private set; }

    /// <summary>
    /// Who acts in the transaction, once named (<see cref="ActAsAsync"/>); null until then, and in a
    /// transaction that never names one.
    /// </summary>
    internal Actor? Actor { get; private set; }

    /// <summary>
    /// Names who acts, for the rest of the transaction (#433, ruling 90): the two settings the
    /// trigger on a membership reads for its audit row (<c>audit.actor_kind</c>,
    /// <c>audit.actor_id</c>), set by one constant text with the kind and the id as parameters, and
    /// local to the transaction, so that they end with it, committed, rolled back or abandoned,
    /// and a pooled connection carries nothing to the next transaction. Named once: at the start
    /// (<see cref="MainDatabase.InTransactionAsync{T}"/>), or, where the actor is known only from
    /// what the transaction reads (an invitation accepted: the account is the passkey's), as soon
    /// as it is known and before any membership is written.
    /// </summary>
    /// <exception cref="InvalidOperationException">The transaction has named its actor already.</exception>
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

    /// <summary>
    /// The longest each later statement of the transaction waits for a row, or anything else,
    /// another transaction holds: past it the statement is refused (`55P03`, lock not available)
    /// and the transaction with it. Set by one constant text with the time as a parameter, local to
    /// the transaction, so that a pooled connection carries nothing to the next one.
    /// </summary>
    /// <param name="most">The longest wait, in whole milliseconds.</param>
    internal async Task WaitAtMostAsync(TimeSpan most)
    {
        await using var wait = new NpgsqlCommand("select set_config('lock_timeout', @most, true)", connection, transaction);
        wait.Parameters.AddWithValue("most", $"{(long)most.TotalMilliseconds}ms");
        await wait.ExecuteNonQueryAsync(cancel);
    }

    /// <summary>
    /// Gives the transaction up: it is rolled back when the work returns. For a statement the
    /// database refused in a way the work has an answer for, after which the transaction can do
    /// nothing more.
    /// </summary>
    internal void Abandon() => Abandoned = true;

    /// <summary>Runs a statement that answers no rows.</summary>
    /// <returns>How many rows it wrote.</returns>
    internal Task<int> RunAsync<TArguments>(Statement<TArguments, None> statement, TArguments arguments)
        where TArguments : notnull => connection.ExecuteAsync(Command(statement.Text, arguments));

    /// <summary>
    /// Runs a statement that writes a membership, once the transaction has named who acts: the
    /// trigger's audit row names that actor.
    /// </summary>
    /// <returns>How many rows it wrote.</returns>
    /// <exception cref="InvalidOperationException">The transaction has named no actor; nothing is sent.</exception>
    internal Task<int> RunAsync<TArguments>(MembershipWrite<TArguments> write, TArguments arguments)
        where TArguments : notnull => write.RunAsync(this, arguments);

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

    /// <summary>
    /// Runs one of the way in's own statements, which answers exactly one row: the guard's calls,
    /// constants of <see cref="TeamDatabase"/>, and the job runner's one (<see cref="SystemDatabase"/>), as a role is one of
    /// <see cref="MainDatabase.InTransactionAsync{T}"/>'s. Nothing else sends text that is not a
    /// <see cref="Statement{TArguments, TRow}"/>.
    /// </summary>
    internal Task<TRow> WayInAsync<TRow>([ConstantExpected] string text, object? arguments) =>
        connection.QuerySingleAsync<TRow>(Command(text, arguments));

    /// <summary>Runs a statement on a team's tables that answers no rows, given the team (<see cref="TeamRequest"/>).</summary>
    internal Task<int> RunAsync<TArguments>(Statement<TArguments, None> statement, TArguments arguments, Guid team)
        where TArguments : notnull => connection.ExecuteAsync(Command(statement.Text, OfTeam(arguments, team)));

    /// <summary>Runs a statement on a team's tables that answers exactly one row, given the team.</summary>
    internal Task<TRow> ReadOneAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, Guid team)
        where TArguments : notnull => connection.QuerySingleAsync<TRow>(Command(statement.Text, OfTeam(arguments, team)));

    /// <summary>Runs a statement on a team's tables that answers one row or none, given the team.</summary>
    internal async Task<TRow?> ReadOptionalAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, Guid team)
        where TArguments : notnull
        where TRow : class => await connection.QuerySingleOrDefaultAsync<TRow>(Command(statement.Text, OfTeam(arguments, team)));

    /// <summary>Runs a statement on a team's tables and reads every row it answers, given the team.</summary>
    internal async Task<IReadOnlyList<TRow>> ReadAsync<TArguments, TRow>(Statement<TArguments, TRow> statement, TArguments arguments, Guid team)
        where TArguments : notnull => [.. await connection.QueryAsync<TRow>(Command(statement.Text, OfTeam(arguments, team)))];

    private CommandDefinition Command(string text, object? arguments) =>
        new(text, arguments is None ? null : arguments, transaction, cancellationToken: cancel);

    /// <summary>The parameter a team statement is given its team by.</summary>
    internal const string TeamParameter = "team";

    /// <summary>
    /// The statement's arguments with <c>@team</c> beside them. The arguments' record names no
    /// team of its own: the team is the one the guard resolved, never a value a caller chose.
    /// </summary>
    /// <exception cref="InvalidOperationException">The arguments' record has a property named team.</exception>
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

    /// <summary>Whether a record of arguments names a team, read once a record.</summary>
    private static class NamesNoTeam<TArguments>
    {
        public static readonly string? Failure = typeof(TArguments)
            .GetProperties()
            .Any(property => string.Equals(property.Name, TeamParameter, StringComparison.OrdinalIgnoreCase))
            ? $"{typeof(TArguments).Name} has a property named team; a team statement is given its team by the guard, never by its arguments."
            : null;
    }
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
    internal DatabaseException(string message, string? sqlState = null, string? constraint = null)
        : base(message)
    {
        SqlState = sqlState;
        Constraint = constraint;
    }

    /// <summary>The SQLSTATE of a statement the database refused; null where it could not be reached.</summary>
    internal string? SqlState { get; }

    /// <summary>The constraint a refusal names, where it names one: a name of ours, never a row's value.</summary>
    internal string? Constraint { get; }

    /// <summary>Whether the database refused a row for the unique key named.</summary>
    internal bool IsUniqueViolationOf(string constraint) => SqlState == "23505" && Constraint == constraint;
}
