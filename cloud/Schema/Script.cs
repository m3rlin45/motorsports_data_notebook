using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace InfernoCloud.Schema;

/// <summary>
/// One rule of a script: something that must hold in the database, written as a query that
/// answers the statements that would make it hold. A rule that holds answers no row.
/// </summary>
/// <param name="What">The rule in words, for the run's log.</param>
/// <param name="Query">A query of one text column: the statements to run, in order.</param>
/// <param name="Parameters">The query's named parameters.</param>
public sealed record Rule(string What, string Query, params (string Name, object Value)[] Parameters)
{
    /// <summary>
    /// The role the rule's statements run as, where that is not the role the script itself runs
    /// as: a grant on a thing is its owner's to give.
    /// </summary>
    public string? As { get; init; }
}

/// <summary>A statement of a rule was refused by the database.</summary>
internal sealed class RefusedException(Rule rule, string statement, PostgresException refused)
    : Exception(
        $"Refused ({refused.SqlState} {refused.MessageText}"
            + (refused.Detail is { Length: > 0 } detail ? $" {detail}" : "")
            + $") while putting right \"{rule.What}\": {statement}. Nothing is changed.",
        refused
    )
{
    public PostgresException Refused { get; } = refused;
}

/// <summary>
/// How a script of rules is run (the roles script, <see cref="Roles"/>; the policy script,
/// <see cref="Policies"/>): each rule's query is asked, and what it answers is run. A script
/// changes only what differs, so a run that finds everything in place changes nothing and takes
/// no lock (#443 K10.2: stated again at every deploy, it locked every table and failed behind one
/// open request).
/// </summary>
internal static class Script
{
    /// <summary>
    /// What tells one version of a script from another: the database records it, and that is how
    /// a release that changed the script is told from a change made by hand.
    /// </summary>
    public static string Hash(IReadOnlyList<Rule> script)
    {
        var text = new StringBuilder();
        foreach (var rule in script)
        {
            text.Append(rule.What).Append('\n').Append(rule.Query).Append('\n');
            if (rule.As is { } role)
            {
                text.Append("as ").Append(role).Append('\n');
            }

            foreach (var (name, value) in rule.Parameters)
            {
                var written = value is Array many ? string.Join(",", many.Cast<object>()) : value.ToString();
                text.Append(name).Append('=').Append(written).Append('\n');
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>Runs what each rule asks for, saying each statement first.</summary>
    /// <param name="home">The role the script runs as, which a rule with a role of its own comes back to.</param>
    /// <returns>How many statements were run.</returns>
    /// <exception cref="RefusedException">The database refused a statement.</exception>
    public static async Task<int> ApplyAsync(
        NpgsqlConnection connection,
        IReadOnlyList<Rule> script,
        string home,
        Action<string> say,
        CancellationToken cancel
    )
    {
        var changed = 0;
        foreach (var rule in script)
        {
            var statements = await Texts(connection, rule.Query, cancel, rule.Parameters);
            if (statements.Count == 0)
            {
                continue;
            }

            await Become(connection, rule.As ?? home, cancel);
            foreach (var statement in statements)
            {
                say($"{rule.What}: {statement}");
                try
                {
                    await Execute(connection, statement, cancel);
                }
                catch (PostgresException refused)
                {
                    throw new RefusedException(rule, statement, refused);
                }

                changed++;
            }

            await Become(connection, home, cancel);
        }

        return changed;
    }

    /// <summary>
    /// What the script still asks for: after a run, nothing, or the script and the database
    /// disagree about what is there and it would "repair" at every deploy.
    /// </summary>
    /// <returns>Null when every rule holds; otherwise the first that does not, with its statements.</returns>
    public static async Task<string?> LeftAsync(
        NpgsqlConnection connection,
        IReadOnlyList<Rule> script,
        CancellationToken cancel
    )
    {
        foreach (var rule in script)
        {
            if (await Texts(connection, rule.Query, cancel, rule.Parameters) is { Count: > 0 } left)
            {
                return $"\"{rule.What}\" still asks for: {string.Join("; ", left)}";
            }
        }

        return null;
    }

    /// <summary>Takes a role for the rest of the transaction.</summary>
    public static Task Become(NpgsqlConnection connection, string role, CancellationToken cancel) =>
        Execute(connection, "select set_config('role', @role, true)", cancel, ("role", role));

    /// <summary>The answers of a query of one text column.</summary>
    public static async Task<List<string>> Texts(
        NpgsqlConnection connection,
        string query,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        var texts = new List<string>();
        await using var command = Command(connection, query, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            texts.Add(reader.GetString(0));
        }

        return texts;
    }

    public static async Task Execute(
        NpgsqlConnection connection,
        string statement,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = Command(connection, statement, parameters);
        await command.ExecuteNonQueryAsync(cancel);
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection,
        string text,
        (string Name, object Value)[] parameters
    )
    {
        var command = new NpgsqlCommand(text, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
