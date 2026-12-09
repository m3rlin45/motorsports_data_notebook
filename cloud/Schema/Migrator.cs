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
/// The policy script and the catalog test join the same transaction with the first tables.
/// </remarks>
public static class Migrator
{
    /// <summary>The search path a file runs with: none, so every name in a file says its schema.</summary>
    private const string SearchPath = "''";

    /// <summary>Applies the files the database has not seen.</summary>
    /// <param name="database">
    /// A connection pool signed in as the migrator's login, with no statement timeout: a file may
    /// run for longer than the driver's default allows.
    /// </param>
    /// <param name="files">Every file of the schema, applied or not.</param>
    /// <param name="say">Takes each line of the run's log as it happens.</param>
    /// <exception cref="MigrationException">
    /// The files and the database disagree (the database is ahead, a file is missing, a number is
    /// skipped, an applied file was edited), a file failed, or a file left the transaction not as
    /// it found it. Nothing is changed.
    /// </exception>
    public static async Task RunAsync(
        NpgsqlDataSource database,
        IReadOnlyList<MigrationFile> files,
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
            create table if not exists {Roles.OperatorSchema}.schema_version (
                version integer primary key,
                name text not null,
                hash text not null,
                applied_at timestamptz not null default now()
            );
            lock table {Roles.OperatorSchema}.schema_version in access exclusive mode;
            """,
            cancel
        );

        var applied = new List<(int Version, string Name, string Hash)>();
        await using (
            var command = new NpgsqlCommand(
                $"select version, name, hash from {Roles.OperatorSchema}.schema_version order by version",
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
                $"insert into {Roles.OperatorSchema}.schema_version (version, name, hash) values (@version, @name, @hash)",
                connection
            );
            record.Parameters.AddWithValue("version", file.Version);
            record.Parameters.AddWithValue("name", file.Name);
            record.Parameters.AddWithValue("hash", file.Hash);
            await record.ExecuteNonQueryAsync(cancel);
        }

        await transaction.CommitAsync(cancel);
        say(
            files.Count == applied.Count
                ? $"The database is at version {applied.Count}, as the files are. Nothing changed."
                : $"The database is at version {files.Count}."
        );
    }

    /// <summary>
    /// The file inside a block in which PostgreSQL itself refuses COMMIT, ROLLBACK and SAVEPOINT.
    /// Run bare, a file that ended in <c>commit</c> left half a release committed.
    /// </summary>
    private static string Contained(MigrationFile file)
    {
        var quote = $"$file_{file.Hash[..16]}$";
        if (file.Text.Contains(quote, StringComparison.Ordinal))
        {
            throw new MigrationException(
                $"File {file.Version:0000}_{file.Name} contains {quote}, which the runner quotes it with."
            );
        }

        return $"do $run$ begin execute {quote}{file.Text}{quote}; end $run$";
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
