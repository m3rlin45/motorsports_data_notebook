using Npgsql;

namespace InfernoCloud.Schema;

/// <summary>What a run of the guard found.</summary>
/// <param name="Passed">False when the run must stop: something was changed by hand and is put back.</param>
/// <param name="Lines">What it did, for the run's log.</param>
public sealed record GuardResult(bool Passed, IReadOnlyList<string> Lines);

/// <summary>
/// The <c>guard</c> step (#434 B10; #433, ruling 73; #443 K10.5): holds the database's roles to
/// the roles script before anything is migrated or deployed.
/// </summary>
/// <remarks>
/// <para>
/// It puts right whatever differs from the script, in one transaction. Whether that was a release
/// or a hand is told by a hash of the script that the database records: with a new script the
/// differences are the release's, and the run goes on; with the script the database last saw,
/// somebody changed a role between deploys, so it is put back, named, and the run fails, so that
/// the owner hears of it. The run started again then passes.
/// </para>
/// <para>
/// Two limits, both accepted (#434): a hand change in the same release as a changed script is put
/// right and nobody is told; and the record only finds accidents, since whoever holds this login
/// can write it.
/// </para>
/// <para>The policies join it with the first tables.</para>
/// </remarks>
public static class Guard
{
    private const string ScriptName = "roles";

    /// <summary>Runs the roles script as the setup login.</summary>
    /// <param name="database">A connection pool signed in as the setup login.</param>
    /// <param name="logins">The environment's logins.</param>
    /// <param name="admin">The role the setup login works as (<see cref="Roles.Script"/>).</param>
    /// <exception cref="InvalidOperationException">
    /// A login is not a database user, or the script does not settle: run a second time in the
    /// same transaction it still found something to change, which is the script and the instance
    /// disagreeing about what is there. Nothing is changed in either case.
    /// </exception>
    public static async Task<GuardResult> RunAsync(
        NpgsqlDataSource database,
        Logins logins,
        string admin,
        CancellationToken cancel
    )
    {
        var script = Roles.Script(logins, admin);
        var hash = Roles.Hash(script);
        var lines = new List<string>();

        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // Everything is made as the one role, so that another member of it can manage it later.
        await Execute(connection, "select set_config('role', @admin, true)", cancel, ("admin", admin));
        // A second guard waits this long for the first, and no longer.
        await Execute(connection, "set local lock_timeout = '10s'", cancel);

        var missing = await Texts(
            connection,
            """
            select want.login from unnest(@logins) as want (login)
            where not exists (select from pg_roles r where r.rolname = want.login and r.rolcanlogin)
            """,
            cancel,
            ("logins", logins.All)
        );
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Not a database user: {string.Join(", ", missing)}. A login is made by OpenTofu, never here."
            );
        }

        await Execute(
            connection,
            """
            create schema if not exists setup;
            create table if not exists setup.script (
                name text primary key,
                hash text not null,
                applied_at timestamptz not null default now()
            );
            lock table setup.script in access exclusive mode;
            """,
            cancel
        );
        var recorded = (
            await Texts(connection, "select hash from setup.script where name = @name", cancel, ("name", ScriptName))
        ).SingleOrDefault();

        var changed = 0;
        foreach (var rule in script)
        {
            foreach (var statement in await Statements(connection, rule, cancel))
            {
                await Execute(connection, statement, cancel);
                lines.Add($"{rule.What}: {statement}");
                changed++;
            }
        }

        foreach (var rule in script)
        {
            if (await Statements(connection, rule, cancel) is { Count: > 0 } left)
            {
                throw new InvalidOperationException(
                    $"The roles script does not settle. After it ran, \"{rule.What}\" still asks for: "
                        + string.Join("; ", left)
                );
            }
        }

        if (recorded != hash)
        {
            await Execute(
                connection,
                """
                insert into setup.script (name, hash) values (@name, @hash)
                on conflict (name) do update set hash = excluded.hash, applied_at = now()
                """,
                cancel,
                ("name", ScriptName),
                ("hash", hash)
            );
            await transaction.CommitAsync(cancel);
            lines.Insert(
                0,
                recorded is null
                    ? $"The roles script is new to this database: {changed} change(s) made."
                    : $"The roles script has changed since the last run: {changed} change(s) made."
            );
            return new GuardResult(true, lines);
        }

        if (changed > 0)
        {
            await transaction.CommitAsync(cancel);
            lines.Insert(
                0,
                $"The roles were not as the last run left them, and the script has not changed: "
                    + $"{changed} change(s) made by hand are put back. This run stops; start it again."
            );
            return new GuardResult(false, lines);
        }

        await transaction.RollbackAsync(cancel);
        lines.Add("The roles are as the script says. Nothing changed.");
        return new GuardResult(true, lines);
    }

    private static Task<List<string>> Statements(NpgsqlConnection connection, Rule rule, CancellationToken cancel) =>
        Texts(connection, rule.Query, cancel, rule.Parameters);

    private static async Task<List<string>> Texts(
        NpgsqlConnection connection,
        string query,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = Command(connection, query, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        var texts = new List<string>();
        while (await reader.ReadAsync(cancel))
        {
            texts.Add(reader.GetString(0));
        }

        return texts;
    }

    private static async Task Execute(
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
