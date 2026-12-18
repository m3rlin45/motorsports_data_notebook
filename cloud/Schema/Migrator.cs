using Npgsql;

namespace InfernoCloud.Schema;

/// <summary>
/// The migration did not run: the message says which file or which disagreement, for the run's
/// log. Nothing was changed.
/// </summary>
public sealed class MigrationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The <c>migrate</c> step (#434 B10; #443 K10.5): applies the numbered files the database has
/// not seen, in one transaction, as the role that owns the tables. All of a release or none: a
/// failure anywhere changes nothing, and the old server keeps serving.
/// </summary>
/// <remarks>
/// <para>The one transaction, in order:</para>
/// <list type="number">
/// <item>become the tables' owner, set the lock timeout, lock the version table;</item>
/// <item>stop if the database is ahead of the files, or a released file was edited;</item>
/// <item>the policy script (<see cref="Policies"/>): run only after the files, a policy missing
/// for the migrator let a backfill touch none of its rows and the deploy committed;</item>
/// <item>each pending file;</item>
/// <item>the policy script again, which gives a new table everything;</item>
/// <item>the catalog test (<see cref="Catalog"/>), on the database as the release leaves it;
/// then the policy script's hash is recorded, and the commit.</item>
/// </list>
/// <para>It runs whole at every deploy, with or without a pending file.</para>
/// </remarks>
public static class Migrator
{
    /// <summary>The table of applied files, which is also the deploy's lock.</summary>
    public const string VersionTable = $"{Roles.OperatorSchema}.schema_version";

    /// <summary>
    /// The one row that says which policy script the database last ran: how the <c>guard</c> step
    /// tells a release that changed the script from a grant or a policy changed by hand.
    /// </summary>
    public const string PolicyTable = $"{Roles.OperatorSchema}.policy_script";

    /// <summary>The search path a file runs with: none, so every name in a file says its schema.</summary>
    private const string SearchPath = "''";

    /// <summary>Applies the files the database has not seen.</summary>
    /// <param name="database">
    /// A connection pool signed in as the migrator's login, with no statement timeout: a file may
    /// run for longer than the driver's default allows.
    /// </param>
    /// <param name="files">Every file of the schema, applied or not.</param>
    /// <param name="logins">The environment's logins, which the catalog test holds to the roles script.</param>
    /// <param name="admin">The role the setup login works as (<see cref="Roles.Script"/>).</param>
    /// <param name="say">Takes each line of the run's log as it happens.</param>
    /// <exception cref="MigrationException">
    /// The files and the database disagree (the database is ahead, a file is missing, a number is
    /// skipped, an applied file was edited), a file holds one of the quotes the runner wraps it in
    /// ($run$, or its own $file_ tag) or makes one where it meets them, a file failed, a file
    /// left the transaction not as it found it, a statement of the policy script was refused, or
    /// the catalog test found something. Nothing is changed.
    /// </exception>
    public static async Task RunAsync(
        NpgsqlDataSource database,
        IReadOnlyList<MigrationFile> files,
        Logins logins,
        string admin,
        Action<string> say,
        CancellationToken cancel
    )
    {
        for (var index = 0; index < files.Count; index++)
        {
            if (files[index].Version != index + 1)
            {
                throw new MigrationException(
                    $"The migration files are not numbered 1, 2, 3 with no gap: "
                        + $"number {index + 1} is \"{files[index].Version:0000}_{files[index].Name}\"."
                );
            }
        }

        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // The timeout is set before the lock is asked for: set after, a deploy behind another
        // deploy waited without limit.
        await Execute(
            connection,
            $"""
            set local role {Roles.Migrator};
            set local lock_timeout = '10s';
            set local search_path = {SearchPath};
            """,
            cancel
        );

        // The deploy's lock is this table, which only the migrator's role can lock. An advisory
        // lock would not do: any login can hold one, and a deploy would wait behind it.
        await Execute(
            connection,
            $"""
            create table if not exists {VersionTable} (
                version integer primary key,
                name text not null,
                hash text not null,
                applied_at timestamptz not null default now()
            );
            create table if not exists {PolicyTable} (
                one boolean primary key default true check (one),
                hash text not null,
                applied_at timestamptz not null default now()
            );
            lock table {VersionTable} in access exclusive mode;
            """,
            cancel
        );

        var applied = new List<(int Version, string Name, string Hash)>();
        await using (
            var command = new NpgsqlCommand(
                $"select version, name, hash from {VersionTable} order by version",
                connection
            )
        )
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                applied.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        for (var index = 0; index < applied.Count; index++)
        {
            var (version, name, hash) = applied[index];
            if (version != index + 1)
            {
                throw new MigrationException(
                    $"The database's applied files are not 1, 2, 3 with no gap: number {index + 1} is {version}."
                );
            }

            if (index >= files.Count)
            {
                throw new MigrationException(
                    $"The database is ahead of the files: it has applied {version:0000}_{name}, "
                        + $"and this program has {files.Count} file(s)."
                );
            }

            var file = files[index];
            if (file.Name != name || file.Hash != hash)
            {
                throw new MigrationException(
                    $"File {version:0000} is not the file the database applied "
                        + $"({version:0000}_{name}): a released file is never edited or renamed."
                );
            }
        }

        var policies = Policies.Script();
        var written = await Write(connection, policies, say, cancel);

        var before = await State(connection, cancel);
        foreach (var file in files.Skip(applied.Count))
        {
            say($"Applying {file.Version:0000}_{file.Name}.");
            try
            {
                await Execute(connection, Contained(file), cancel);
            }
            catch (PostgresException failed)
            {
                throw new MigrationException(
                    $"File {file.Version:0000}_{file.Name} failed ({failed.SqlState} {failed.MessageText}"
                        + (failed.Detail is { Length: > 0 } detail ? $" {detail}" : "")
                        + "). Nothing is changed.",
                    failed
                );
            }

            var after = await State(connection, cancel);
            if (after != before)
            {
                throw new MigrationException(
                    $"File {file.Version:0000}_{file.Name} left the transaction as ({after}), not ({before})."
                );
            }

            await using var record = new NpgsqlCommand(
                $"insert into {VersionTable} (version, name, hash) values (@version, @name, @hash)",
                connection
            );
            record.Parameters.AddWithValue("version", file.Version);
            record.Parameters.AddWithValue("name", file.Name);
            record.Parameters.AddWithValue("hash", file.Hash);
            await record.ExecuteNonQueryAsync(cancel);
        }

        written += await Write(connection, policies, say, cancel);
        if (await Script.LeftAsync(connection, policies, cancel) is { } left)
        {
            throw new MigrationException($"The policy script does not settle. After it ran twice, {left}. Nothing is changed.");
        }

        // A policy waits for the columns a later file adds; once the database is at that file it
        // waits no more, and one still held back is a column misnamed, renamed or dropped.
        if (await HeldBackAsync(connection, files.Count, cancel) is { Count: > 0 } held)
        {
            throw new MigrationException(
                $"The policy script holds back {held.Count} policy(ies) for a column that is not there, though the "
                    + $"database is at the file that adds it: {string.Join("; ", held)}. Nothing is changed."
            );
        }

        // The test is of the database as this release leaves it, and of nothing less: it runs
        // inside the transaction, and what it finds keeps the release from being committed.
        var findings = await Catalog.FindingsAsync(connection, logins, admin, cancel);
        if (findings.Count > 0)
        {
            throw new MigrationException(
                $"The catalog test refuses the database as this release leaves it, on {findings.Count} "
                    + $"finding(s): {string.Join("; ", findings)}. Nothing is changed."
            );
        }

        await using (
            var record = new NpgsqlCommand(
                $"""
                insert into {PolicyTable} (hash) values (@hash)
                on conflict (one) do update set hash = excluded.hash, applied_at = now()
                where {PolicyTable}.hash <> excluded.hash
                """,
                connection
            )
        )
        {
            record.Parameters.AddWithValue("hash", Policies.Hash(policies));
            await record.ExecuteNonQueryAsync(cancel);
        }

        await transaction.CommitAsync(cancel);
        say(
            written == 0
                ? "The grants and policies are as the policy script says."
                : $"The policy script made {written} change(s)."
        );
        say("The catalog test passed.");
        say(
            files.Count == applied.Count
                ? $"The database is at version {applied.Count}, as the files are."
                : $"The database is at version {files.Count}."
        );
    }

    /// <summary>
    /// The policies of the policy script (<see cref="Policies.TablePolicies"/>) that wait for a
    /// later file's columns (<see cref="TablePolicy.Later"/>), with the database at or past that
    /// file, and whose table lacks one of them: each named, with the columns it lacks.
    /// </summary>
    private static async Task<List<string>> HeldBackAsync(NpgsqlConnection connection, int version, CancellationToken cancel)
    {
        var held = new List<string>();
        foreach (var policy in Policies.TablePolicies)
        {
            if (policy.Later is not { } later || later.File > version)
            {
                continue;
            }

            await using var command = new NpgsqlCommand(
                """
                select coalesce(string_agg(need.name, ', ' order by need.name), '')
                from unnest(@columns) as need (name)
                where not exists (
                    select from pg_attribute a
                    join pg_class c on c.oid = a.attrelid
                    join pg_namespace n on n.oid = c.relnamespace
                    where n.nspname = @team and c.relname = @table and a.attname = need.name and a.attnum > 0 and not a.attisdropped
                )
                """,
                connection
            );
            command.Parameters.AddWithValue("columns", later.Names);
            command.Parameters.AddWithValue("team", Roles.TeamSchema);
            command.Parameters.AddWithValue("table", policy.Table);
            if (await command.ExecuteScalarAsync(cancel) is string { Length: > 0 } missing)
            {
                held.Add($"{policy.Name} on {Roles.TeamSchema}.{policy.Table} lacks {missing}, which file {later.File:0000} adds");
            }
        }

        return held;
    }

    /// <summary>One pass of the policy script, as the tables' owner.</summary>
    private static async Task<int> Write(
        NpgsqlConnection connection,
        IReadOnlyList<Rule> policies,
        Action<string> say,
        CancellationToken cancel
    )
    {
        try
        {
            return await Script.ApplyAsync(connection, policies, Roles.Migrator, say, cancel);
        }
        catch (RefusedException refused)
        {
            throw new MigrationException(refused.Message, refused.Refused);
        }
    }

    /// <summary>
    /// The file inside a block in which PostgreSQL itself refuses COMMIT, ROLLBACK and SAVEPOINT.
    /// Run bare, a file that ended in <c>commit</c> left half a release committed.
    /// </summary>
    private static string Contained(MigrationFile file)
    {
        // Either quote inside the file would end the runner's own early: the outer one, $run$, as
        // PostgreSQL's "unterminated dollar-quoted string", which does not say what is wrong. Each
        // is looked for where PostgreSQL reads it, so also where the file meets the runner's quotes:
        // a file that begins "run$" or ends "$run" makes $run$ with them.
        const string run = "$run$";
        var quote = $"$file_{file.Hash[..16]}$";
        if ((quote + file.Text + quote).Contains(run, StringComparison.Ordinal))
        {
            throw new MigrationException(
                file.Text.Contains(run, StringComparison.Ordinal)
                    ? $"File {file.Version:0000}_{file.Name} contains {run}, which the runner wraps it in."
                    : $"File {file.Version:0000}_{file.Name} begins or ends so that, between the runner's quotes, it makes {run}, which the runner wraps it in."
            );
        }

        // The inner quote ends the file's text where it first appears after the opening one.
        if ((file.Text + quote).IndexOf(quote, StringComparison.Ordinal) != file.Text.Length)
        {
            throw new MigrationException(
                $"File {file.Version:0000}_{file.Name} contains {quote}, which the runner quotes it with."
            );
        }

        return $"do {run} begin execute {quote}{file.Text}{quote}; end {run}";
    }

    /// <summary>What a file must leave as it found it: the role, the lock timeout and the search path.</summary>
    private static async Task<string> State(NpgsqlConnection connection, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(
            """
            select 'role ' || current_user
                || ', lock timeout ' || current_setting('lock_timeout')
                || ', search path ' || current_setting('search_path')
            """,
            connection
        );
        return (string)(await command.ExecuteScalarAsync(cancel))!;
    }

    private static async Task Execute(NpgsqlConnection connection, string statement, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
