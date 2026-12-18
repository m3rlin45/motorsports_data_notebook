using System.Data;
using System.Text;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The committed snapshot of the schema and of the statements (#443 K10.4, K10.5): two texts in
/// <c>cloud/Snapshot/</c>, written by <c>just cloud-snapshot</c> and held by <see cref="SnapshotTests"/>,
/// so that a pull request that changes a table or a statement shows the change as a plain diff.
/// </summary>
/// <remarks>
/// <para><b>The schema</b> (<see cref="SchemaFile"/>) is every table of our schemas as a database
/// migrated from empty by the real <c>migrate</c> reports it: each table's columns in order, with
/// type, collation, nullability, default or generation; its constraints by name, as PostgreSQL
/// writes them back (a column's not-null is on its column line, not a constraint of its own); and
/// its indexes by name that no constraint owns, as PostgreSQL writes them back. The policies, the
/// grants, the functions and the triggers (a constraint trigger included) are the policy script's,
/// held by the catalog test, and are not here.</para>
/// <para><b>The statements</b> (<see cref="StatementsFile"/>) are every statement of the build
/// (<see cref="StatementScan.OfTheBuild"/>), by name: the file it is written in, its argument record
/// with each argument as the data layer sends it (<see cref="StatementCheck.ArgumentsOf"/>, typed by
/// <see cref="StatementCheck.SentAs"/>), its row record with each column it answers in order and its
/// type as the database describes it, and its text, a line of the file for each of its lines. That
/// is all that planning a statement needs, so a later schema can be asked whether it still takes
/// these statements without building the commit that sent them (<see cref="ReadStatements"/>).</para>
/// <para>Each is sorted, by name and by position, and written under settings that make PostgreSQL
/// write a definition the same way on any server (no search path, so every name outside
/// <c>pg_catalog</c> says its schema): no object id, no version and no time is in either. A table
/// or a statement is a line at the start of the text and what it holds is indented under it, so
/// that a diff's hunk names the table or the statement a changed line belongs to.</para>
/// </remarks>
internal static class Snapshot
{
    /// <summary>The snapshot's folder in <c>cloud/</c>.</summary>
    public const string Folder = "Snapshot";

    public const string SchemaFile = "schema.txt";

    public const string StatementsFile = "statements.txt";

    /// <summary>What writes both afresh.</summary>
    public const string Recipe = "just cloud-snapshot";

    /// <summary>What a line of a statement's text starts with in the file.</summary>
    private const string TextLine = "    |";

    /// <summary>Our schemas: the roles script's, and the guard step's own record.</summary>
    private static readonly string[] Schemas = [.. Roles.Schemas.Select(schema => schema.Schema), Roles.SetupSchema];

    /// <summary>Settings under which the server writes a definition, a type and a constant the same way anywhere.</summary>
    internal const string Settings = """
        set local search_path = '';
        set local datestyle = 'ISO, YMD';
        set local intervalstyle = 'postgres';
        set local timezone = 'UTC';
        set local extra_float_digits = 1;
        """;

    /// <summary>The schema, as the database <paramref name="database"/> reaches reports it.</summary>
    /// <param name="database">A superuser's way to a database migrated from empty by the real <c>migrate</c>.</param>
    public static async Task<string> SchemaAsync(NpgsqlDataSource database, CancellationToken cancel)
    {
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await RunAsync(connection, Settings, cancel);

        // Each line with its table and where it goes: columns (0) by position, constraints (1) and
        // indexes (2) by name. The order is the snapshot's own, made here and not by the server's
        // collation, which differs between servers.
        var lines = new List<(string Table, int Part, int Position, string Name, string Line)>();
        var tables = new SortedSet<string>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand(
            """
            with tab as (
                select c.oid, format('%I.%I', n.nspname, c.relname) as name
                from pg_catalog.pg_class c
                join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                where n.nspname::text = any(@schemas) and c.relkind in ('r', 'p')
            )
            select tab.name, -1, 0, '', '' from tab
            union all
            select tab.name, 0, a.attnum, a.attname::text,
                format('column %I %s', a.attname, pg_catalog.format_type(a.atttypid, a.atttypmod))
                || case when a.attcollation <> t.typcollation then ' collate ' || a.attcollation::regcollation::text else '' end
                || case when a.attnotnull then ' not null' else '' end
                || case a.attidentity when 'a' then ' generated always as identity' when 'd' then ' generated by default as identity' else '' end
                || case
                    when a.attgenerated = 's' then format(' generated always as (%s) stored', pg_catalog.pg_get_expr(d.adbin, d.adrelid))
                    when a.attgenerated = 'v' then format(' generated always as (%s) virtual', pg_catalog.pg_get_expr(d.adbin, d.adrelid))
                    when d.adbin is not null then ' default ' || pg_catalog.pg_get_expr(d.adbin, d.adrelid)
                    else ''
                end
            from tab
            join pg_catalog.pg_attribute a on a.attrelid = tab.oid and a.attnum > 0 and not a.attisdropped
            join pg_catalog.pg_type t on t.oid = a.atttypid
            left join pg_catalog.pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum
            union all
            select tab.name, 1, 0, k.conname::text, format('constraint %I %s', k.conname, pg_catalog.pg_get_constraintdef(k.oid))
            from tab
            join pg_catalog.pg_constraint k on k.conrelid = tab.oid and k.contype not in ('n', 't')
            union all
            select tab.name, 2, 0, ic.relname::text, pg_catalog.pg_get_indexdef(i.indexrelid)
            from tab
            join pg_catalog.pg_index i on i.indrelid = tab.oid
            join pg_catalog.pg_class ic on ic.oid = i.indexrelid
            where not exists (select from pg_catalog.pg_constraint k where k.conrelid = tab.oid and k.conindid = i.indexrelid)
            """,
            connection
        );
        command.Parameters.AddWithValue("schemas", Schemas);
        await using (var reader = await command.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                var table = reader.GetString(0);
                tables.Add(table);
                if (reader.GetInt32(1) >= 0)
                {
                    lines.Add((table, reader.GetInt32(1), reader.GetInt16(2), reader.GetString(3), reader.GetString(4)));
                }
            }
        }

        await transaction.RollbackAsync(cancel);

        var text = new StringBuilder(
            $"""
            # The schema as a database migrated from empty reports it (#443 K10.5): every table of our
            # schemas, with its columns in order, its constraints and the indexes no constraint owns.
            # Written by `{Recipe}` and held by SnapshotTests; never edited by hand.

            """
        );
        foreach (var table in tables)
        {
            text.Append('\n').Append(table).Append('\n');
            foreach (
                var (_, _, _, _, line) in lines
                    .Where(line => line.Table == table)
                    .OrderBy(line => line.Part)
                    .ThenBy(line => line.Position)
                    .ThenBy(line => line.Name, StringComparer.Ordinal)
            )
            {
                text.Append("  ").Append(line).Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>The statements, each described by the database <paramref name="database"/> reaches.</summary>
    /// <param name="database">A superuser's way to a database migrated from empty by the real <c>migrate</c>.</param>
    public static async Task<string> StatementsAsync(NpgsqlDataSource database, IEnumerable<FoundStatement> statements, CancellationToken cancel)
    {
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await RunAsync(connection, Settings, cancel);

        var text = new StringBuilder(
            $"""
            # Every statement of the build (#443 K10.4), by name: its file; its arguments as the data layer
            # sends them, with the type each is sent as; its row's columns in order, with the type the
            # database describes; its text, each line after "| ". Written by `{Recipe}` and held by
            # SnapshotTests; never edited by hand.

            """
        );
        foreach (
            var statement in statements
                .OrderBy(statement => statement.Name, StringComparer.Ordinal)
                .ThenBy(statement => statement.File, StringComparer.Ordinal)
                .ThenBy(statement => statement.Text, StringComparer.Ordinal)
        )
        {
            var arguments = StatementCheck.ArgumentsOf(statement);
            var sent = arguments.Select(argument =>
                (
                    argument.Name,
                    StatementCheck.SentAs.TryGetValue(argument.Type, out var type)
                        ? type
                        : throw new InvalidOperationException(
                            $"{statement}: its argument {argument.Name} is a {argument.Type.Name}, which the statement check does not know how the driver sends."
                        )
                )
            );

            IReadOnlyList<(string Name, string Type)> columns;
            try
            {
                columns = await DescribeAsync(connection, statement.Text, sent, cancel);
            }
            catch (PostgresException refused)
            {
                throw new InvalidOperationException(
                    $"{statement}: the database refuses to describe it ({refused.SqlState} {refused.MessageText}); the statement check says why.",
                    refused
                );
            }

            text.Append('\n').Append(statement.Name).Append('\n');
            text.Append("  file ").Append(statement.File.Replace('\\', '/')).Append('\n');
            text.Append("  arguments ").Append(statement.Arguments.Name).Append('\n');
            var byName = arguments.OrderBy(argument => argument.Name, StringComparer.OrdinalIgnoreCase).ThenBy(argument => argument.Name, StringComparer.Ordinal);
            foreach (var (name, type) in byName)
            {
                text.Append("    @").Append(name).Append(' ').Append(StatementCheck.SentAs[type]).Append('\n');
            }

            text.Append("  row ").Append(statement.Row?.Name ?? "(none held)").Append('\n');
            foreach (var (name, type) in columns)
            {
                text.Append("    ").Append(name).Append(' ').Append(type).Append('\n');
            }

            text.Append("  text\n");
            foreach (var line in statement.Text.Split('\n'))
            {
                text.Append(TextLine).Append(line.Length == 0 ? "" : $" {line}").Append('\n');
            }
        }

        await transaction.RollbackAsync(cancel);
        return text.ToString();
    }

    /// <summary>
    /// The columns of the row a statement answers, each as the server describes it, its type named
    /// as the driver names it with its modifier (character varying(80), numeric(10, 2)): the
    /// statement is parsed and described with each argument typed as given, and not run.
    /// </summary>
    /// <exception cref="PostgresException">The database refuses to prepare it.</exception>
    internal static async Task<IReadOnlyList<(string Name, string Type)>> DescribeAsync(
        NpgsqlConnection connection,
        string text,
        IEnumerable<(string Name, string Type)> arguments,
        CancellationToken cancel
    )
    {
        await using var command = new NpgsqlCommand(text, connection);
        foreach (var (name, type) in arguments)
        {
            command.Parameters.Add(new NpgsqlParameter { ParameterName = name, DataTypeName = type });
        }

        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancel);
        return [.. Enumerable.Range(0, reader.FieldCount).Select(at => (reader.GetName(at), reader.GetDataTypeName(at)))];
    }

    /// <summary>A statement as the snapshot of the statements holds it: what planning it needs, and the row it answered.</summary>
    /// <param name="Arguments">Each argument's name and the type it is sent as.</param>
    /// <param name="RowName">The record its row was read into.</param>
    /// <param name="Row">Each column of its row in order, with the type the database described.</param>
    internal sealed record Held(
        string Name,
        string File,
        string Text,
        IReadOnlyList<(string Name, string Type)> Arguments,
        string RowName,
        IReadOnlyList<(string Name, string Type)> Row
    );

    /// <summary>
    /// The statements read back from the snapshot's text: the shape a later check plans them by,
    /// against a schema newer than theirs, with no build of the commit that sent them. Each is
    /// prepared with its arguments typed as written, as the statement check prepares one, and its
    /// row set beside the one it answered.
    /// </summary>
    /// <exception cref="FormatException">
    /// A line is not one the snapshot writes, or a statement lacks a part: a file read wrongly would
    /// plan less than it holds.
    /// </exception>
    public static IReadOnlyList<Held> ReadStatements(string snapshot)
    {
        string[] parts = ["file", "arguments", "row", "text"];
        var held = new List<Held>();
        var number = 0;
        string? name = null;
        var said = new Dictionary<string, string>();
        List<(string, string)> arguments = [];
        List<(string, string)> row = [];
        List<string> lines = [];
        var part = -1;
        FormatException Wrong(string why) => new($"Line {number} of the statements' snapshot {why}.");
        void Close()
        {
            if (name is null)
            {
                return;
            }

            if (part != parts.Length - 1 || lines.Count == 0)
            {
                throw Wrong($"follows {name}, which is not whole: a statement has its {string.Join(", ", parts)}, each once and in that order");
            }

            held.Add(new Held(name, said["file"], string.Join('\n', lines), arguments, said["row"], row));
        }

        foreach (var line in snapshot.ReplaceLineEndings("\n").Split('\n'))
        {
            number++;
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (Heads(line))
            {
                Close();
                (name, said, arguments, row, lines, part) = (line, [], [], [], [], -1);
            }
            else if (name is null)
            {
                throw Wrong("comes before any statement");
            }
            else if (line.StartsWith(TextLine, StringComparison.Ordinal))
            {
                if (parts[Math.Max(part, 0)] != "text" || (line.Length > TextLine.Length && line[TextLine.Length] != ' '))
                {
                    throw Wrong("is not a line of a statement's text");
                }

                lines.Add(line.Length == TextLine.Length ? "" : line[(TextLine.Length + 1)..]);
            }
            else if (line.StartsWith("    ", StringComparison.Ordinal))
            {
                var words = line[4..].Split(' ', 2);
                if (words.Length != 2 || words[0].Length == 0 || words[1].Length == 0 || part < 0)
                {
                    throw Wrong("is not a name and a type");
                }

                switch (parts[part])
                {
                    case "arguments" when words[0].StartsWith('@') && words[0].Length > 1:
                        arguments.Add((words[0][1..], words[1]));
                        break;
                    case "row":
                        row.Add((words[0], words[1]));
                        break;
                    default:
                        throw Wrong($"is not one of the {parts[part]}'s lines");
                }
            }
            else if (line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("   ", StringComparison.Ordinal))
            {
                var words = line[2..].Split(' ', 2);
                part++;
                if (part >= parts.Length || words[0] != parts[part] || (words.Length == 2) != (parts[part] != "text") || words is [_, ""])
                {
                    throw Wrong($"is not the {(part < parts.Length ? parts[part] : "next statement")} of {name}");
                }

                said[parts[part]] = words.Length == 2 ? words[1] : "";
            }
            else
            {
                throw Wrong("is not one the snapshot writes");
            }
        }

        Close();
        return held;
    }

    /// <summary>
    /// The lines a committed snapshot and a fresh one differ by, each under the table or the
    /// statement it belongs to: "-" for a line only the committed one has, "+" for one only the
    /// fresh one has.
    /// </summary>
    public static string Differences(string committed, string fresh)
    {
        var (a, b) = (committed.ReplaceLineEndings("\n").Split('\n'), fresh.Split('\n'));
        // The longest run of lines the two have in common, in order, from each pair of starts.
        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var said = new StringBuilder();
        var (heading, told) = ("", "");
        void Say(char sign, string line)
        {
            if (Heads(line))
            {
                // A table or a statement only one side has: its own lines follow under it.
                said.Append(sign).Append(' ').Append(line).Append('\n');
                (heading, told) = (line, line);
                return;
            }

            if (heading != told)
            {
                said.Append(heading).Append(":\n");
                told = heading;
            }

            said.Append(sign).Append(' ').Append(line).Append('\n');
        }

        var (x, y) = (0, 0);
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                if (Heads(a[x]))
                {
                    heading = a[x];
                }

                (x, y) = (x + 1, y + 1);
            }
            else if (x < a.Length && (y == b.Length || common[x + 1, y] >= common[x, y + 1]))
            {
                Say('-', a[x]);
                x++;
            }
            else
            {
                Say('+', b[y]);
                y++;
            }
        }

        return said.ToString();
    }

    /// <summary>Whether a line of a snapshot is a table's or a statement's own, which what follows is indented under.</summary>
    private static bool Heads(string line) => line.Length > 0 && !line.StartsWith(' ') && !line.StartsWith('#');

    private static async Task RunAsync(NpgsqlConnection connection, string statement, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync(cancel);
    }
}
