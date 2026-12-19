using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>What a finding of the statement check is about, one kind each, so that a test can say why a statement is refused.</summary>
internal enum StatementRule
{
    /// <summary>An argument the check cannot type as the driver sends it.</summary>
    Argument,

    /// <summary>A placeholder that names no argument, or an argument named by position.</summary>
    Placeholder,

    /// <summary>The database refused to prepare the statement: a name the migrations do not make, a type that does not fit.</summary>
    Prepared,

    /// <summary>More than one statement in one text.</summary>
    OneStatement,

    /// <summary>The columns it answers and its row record, by the data layer's rule (Dapper's).</summary>
    Row,

    /// <summary>It has no plan (a utility statement), or the database refused to plan it.</summary>
    Planned,

    /// <summary>It calls a function that is not an immutable built-in, <c>now</c> or <c>clock_timestamp</c>.</summary>
    Function,

    /// <summary>A node reads a team table with no <c>team_id = @team</c> among its own conditions.</summary>
    Read,

    /// <summary>The same, where its condition is a correlated <c>n.team_id = s.team_id</c>: refused on purpose.</summary>
    Correlated,

    /// <summary>The same, where <c>team_id</c> is compared with an argument that is not <c>@team</c>.</summary>
    OtherArgument,

    /// <summary>An insert into a team table that does not write <c>@team</c> to <c>team_id</c>.</summary>
    Insert,

    /// <summary>The same, by a multi-row <c>VALUES</c>: refused on purpose.</summary>
    MultiRowValues,

    /// <summary>The same, by an <c>insert … select</c> whose rows come through a subquery (<c>order by … limit</c>): refused on purpose.</summary>
    InsertSubquery,

    /// <summary>An <c>ON CONFLICT</c> on a team table whose target does not include <c>team_id</c>.</summary>
    Conflict,

    /// <summary>A <c>MERGE</c>.</summary>
    Merge,

    /// <summary>An update that writes a team table's <c>team_id</c>, which moves a row to another team.</summary>
    TeamWritten,

    /// <summary>A statement of the file of those that cross teams which does not need to.</summary>
    NeedlessCrossing,

    /// <summary>
    /// A statement that writes <c>team.membership</c> and is not a <see cref="MembershipWrite{TArguments}"/>,
    /// which only a transaction that has named who acts sends; or one made a membership's that writes none.
    /// </summary>
    MembershipWrite,
}

/// <summary>One thing the statement check refuses in one statement.</summary>
internal sealed record Finding(FoundStatement Statement, StatementRule Rule, string What)
{
    public override string ToString() => $"{Statement}: {What}";
}

/// <summary>
/// The statement check (#443 K10.4): every statement planned as the tables' owner on a database
/// migrated from empty, and its generic plan read node by node.
/// </summary>
/// <remarks>
/// <para><b>How a statement is planned.</b> On one connection, in one transaction that is rolled back:</para>
/// <list type="number">
/// <item>Every routine but an immutable built-in, <c>now()</c> and <c>clock_timestamp()</c> is taken
/// from <c>public</c> and from the planning role, and the planning role's right to update a team table
/// is narrowed to every column but <c>team_id</c>. PostgreSQL's executor checks both when it readies a
/// plan, which <c>EXPLAIN</c> does: so a function anywhere in the statement (an operator's, a column's
/// default, one an inlined SQL function would have called, one inside a subplan) is refused by the
/// database itself, by name, and so is an update that writes <c>team_id</c>. A function written as SQL
/// syntax (<c>CURRENT_USER</c>, <c>CURRENT_TIMESTAMP</c>, …) is no call of a routine and has no right
/// checked: it is read from the plan's text.</item>
/// <item>Each statement, inside a savepoint, as <see cref="Roles.Migrator"/>: the owner of every table,
/// whose one policy is <c>true</c>, so no policy's condition is in the plan to be taken for the
/// statement's own. The driver prepares it with each argument typed as the driver sends it
/// (<see cref="SentAs"/>), which also rewrites its <c>@name</c>s to <c>$n</c>; the text the server
/// holds is set beside the statement's to learn which <c>$n</c> is which argument.</item>
/// <item>Its columns, described by the server, are held to its row record by the data layer's own rule
/// (<see cref="Transaction.RowConstructor"/>).</item>
/// <item>Its plan: <c>EXPLAIN (VERBOSE, FORMAT JSON) EXECUTE</c> under <c>plan_cache_mode =
/// force_generic_plan</c>, the generic plan, made with no argument's value (a plan made with sample
/// values folds conditions away: <c>coalesce(@x, @team)</c> and <c>… or @flag</c> passed a check that
/// read one).</item>
/// </list>
/// <para><b>How a plan is read.</b> Every node that reads a table of <c>team</c> (a scan of any kind:
/// sequential, index, index-only, bitmap heap, TID, sample) needs <c>alias.team_id = $team</c> as one of
/// the conjuncts of its own conditions (index condition, recheck condition, filter, TID condition):
/// not under an <c>OR</c>, not through a function or a cast, not compared with another argument or
/// another table's <c>team_id</c>. A join's conditions are the join's and are not the scan's. Subplans,
/// init plans and common table expressions are nodes of the same tree. Every insert into a team table
/// writes exactly <c>$team</c> as <c>team_id</c> (read from the row its child hands it, which lists every
/// column in order); every index that decides its <c>ON CONFLICT</c> (the target's, or with no target
/// every unique or exclusion index of the table) includes <c>team_id</c>; a <c>MERGE</c> is refused.</para>
/// <para><b>The file that crosses teams.</b> A statement written in
/// <see cref="StatementScan.AcrossTeamsFile"/> is spared the reading rule (a node that reads a team
/// table unbound) and nothing else, and is refused if no node of it needs sparing.</para>
/// <para><b>A membership's statement.</b> A statement with a node that writes <c>team.membership</c>,
/// wherever in the tree, must be made a <see cref="MembershipWrite{TArguments}"/> as it is made
/// (<see cref="FoundStatement.IsMembershipWrite"/>), which only a transaction that has named who
/// acts sends (#433, ruling 90); and one made so must write a membership. A membership written by a
/// cascade is in no plan: the one cascade to it is a team's purge, for which the trigger writes no
/// row.</para>
/// <para>What it does not see: the functions behind a cast through text (an I/O conversion) and the
/// other expressions that call a routine with no right checked (XML and SQL/JSON constructors,
/// <c>TABLESAMPLE</c> methods, which read no table), triggers (the policy script's), and reflection
/// round the data layer.</para>
/// <para>What it does not hold, by ruling: the way in's own texts (<see cref="TeamDatabase"/>'s
/// <c>guard.enter</c>, <c>guard.team_id()</c>, <c>guard.team_name()</c>, and
/// <see cref="SystemDatabase"/>'s <c>guard.operator_forget()</c> and <c>guard.support_forget()</c>, #674, #678) are no statements. The data
/// layer sends them through <c>Transaction.WayInAsync</c> beside <c>set local role</c>, so the
/// function rule never meets them and none is exempted; what holds them is the list of the data
/// layer's doors (<see cref="StatementScan.DoorsOfTheBuild"/>): the way in called by
/// <see cref="TeamDatabase"/> and <see cref="SystemDatabase"/> alone, each text a literal, the list held exactly by
/// <c>StatementCheckTests.RawTextLeavesTheDataLayerOnlyByItsNamedDoors</c>. Every statement in a
/// statements file takes <c>@team</c>: one whose record names no team is planned with the team the
/// request's transaction adds beside it (<c>Transaction.OfTeam</c>, a <see cref="Guid"/>). And #443 K10.4's rule that an edit carries its version check
/// is left out while no table has a <c>row_version</c> column: the first table that has one brings
/// the rule (an update or delete of it needs <c>row_version = @…</c> among its own conditions, read as
/// the team binding is) and its planted escapes, in the same commit.</para>
/// </remarks>
internal static class StatementCheck
{
    /// <summary>The column every team table holds its team in.</summary>
    private const string TeamColumn = "team_id";

    /// <summary>The argument a statement binds its team with.</summary>
    private const string TeamArgument = "Team";

    /// <summary>The team table whose every write leaves an audit row naming who acted (<see cref="StatementRule.MembershipWrite"/>).</summary>
    private const string MembershipTable = "membership";

    /// <summary>
    /// How the driver sends an argument of each type the data layer's records hold, as Dapper hands it
    /// to Npgsql: a type is added here with a line of its test (<c>StatementCheckTests</c>, which sends
    /// each through the data layer and asks the server). A <see cref="DateTime"/> is sent as the type
    /// its kind says; the data layer's are UTC (each is read from a <c>timestamptz</c>), which is sent
    /// as one.
    /// </summary>
    public static readonly IReadOnlyDictionary<Type, string> SentAs = new Dictionary<Type, string>
    {
        [typeof(Guid)] = "uuid",
        [typeof(string)] = "text",
        [typeof(byte[])] = "bytea",
        [typeof(bool)] = "boolean",
        [typeof(short)] = "smallint",
        [typeof(int)] = "integer",
        [typeof(long)] = "bigint",
        [typeof(DateTimeOffset)] = "timestamptz",
        [typeof(DateTime)] = "timestamptz",
        [typeof(DateOnly)] = "date",
        [typeof(string[])] = "text[]",
        [typeof(Guid[])] = "uuid[]",
    };

    /// <summary>
    /// The routines a statement may call: an immutable built-in (in <c>pg_catalog</c>, made by initdb:
    /// an object id under 16384), <c>now()</c> and <c>clock_timestamp()</c>.
    /// </summary>
    private const string Allowed = """
        (p.pronamespace = 'pg_catalog'::regnamespace and p.oid < 16384 and p.provolatile = 'i')
        or p.oid in ('pg_catalog.now()'::regprocedure, 'pg_catalog.clock_timestamp()'::regprocedure)
        """;

    /// <summary>Plans every statement on the database <paramref name="database"/> reaches, as a superuser.</summary>
    /// <param name="database">A superuser's way to a database migrated from empty by the real <c>migrate</c>.</param>
    public static async Task<IReadOnlyList<Finding>> RunAsync(
        NpgsqlDataSource database,
        IEnumerable<FoundStatement> statements,
        CancellationToken cancel
    )
    {
        var findings = new List<Finding>();
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await RunAsync(
            connection,
            $"""
            set local search_path = '';
            set local plan_cache_mode = force_generic_plan;
            do $do$
            declare
                routine regprocedure;
                tab regclass;
                columns text;
            begin
                for routine in select p.oid::regprocedure from pg_catalog.pg_proc p where not ({Allowed}) loop
                    execute format('revoke all on routine %s from public, %I', routine, '{Roles.Migrator}');
                end loop;
                for tab, columns in
                    select c.oid::regclass, string_agg(quote_ident(a.attname), ', ' order by a.attnum)
                    from pg_catalog.pg_class c
                    join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                    left join pg_catalog.pg_attribute a
                        on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped and a.attname <> '{TeamColumn}'
                    where n.nspname = '{Roles.TeamSchema}' and c.relkind in ('r', 'p')
                    group by c.oid
                loop
                    execute format('revoke update on table %s from %I', tab, '{Roles.Migrator}');
                    if columns is not null then
                        execute format('grant update (%s) on table %s to %I', columns, tab, '{Roles.Migrator}');
                    end if;
                end loop;
            end
            $do$;
            """,
            cancel
        );

        // The planning role is held off every other routine and every team's team_id, or the check
        // does not run: a right it kept by a membership would let a statement through unseen.
        var kept = await ScalarAsync<string?>(
            connection,
            $"""
            select string_agg(x, ', ' order by x) from (
                select p.oid::regprocedure::text as x from pg_catalog.pg_proc p
                where has_function_privilege('{Roles.Migrator}', p.oid, 'execute') and not ({Allowed})
                union all
                select format('update of %s.team_id', c.oid::regclass) from pg_catalog.pg_class c
                join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attname = '{TeamColumn}' and not a.attisdropped
                where n.nspname = '{Roles.TeamSchema}' and c.relkind in ('r', 'p')
                    and has_column_privilege('{Roles.Migrator}', c.oid, a.attnum, 'update')
            ) kept
            """,
            cancel
        );
        if (kept is not null)
        {
            throw new InvalidOperationException($"The statement check could not hold {Roles.Migrator} off {kept}.");
        }

        var tables = await TeamTablesAsync(connection, cancel);
        foreach (var statement in statements)
        {
            await transaction.SaveAsync("statement", cancel);
            try
            {
                await PlanAsync(connection, statement, tables, findings, cancel);
            }
            finally
            {
                await transaction.RollbackAsync("statement", cancel);
                await transaction.ReleaseAsync("statement", cancel);
                connection.UnprepareAll();
            }
        }

        await transaction.RollbackAsync(cancel);
        return findings;
    }

    /// <summary>What the check knows of the team tables: their columns in order, and their indexes.</summary>
    private sealed record TeamTables(IReadOnlyDictionary<string, string[]> Columns, IReadOnlyList<TeamIndex> Indexes);

    /// <summary>An index of a team table, with its columns in order (an expression's is empty); unique or exclusion, it can be what an <c>ON CONFLICT</c> is decided by.</summary>
    private sealed record TeamIndex(string Name, string Table, bool Arbiter, string[] Columns);

    private static async Task<TeamTables> TeamTablesAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        var columns = await PairsAsync(
            connection,
            $"""
            select c.relname::text, array_agg(case when a.attisdropped then '' else a.attname::text end order by a.attnum)
            from pg_catalog.pg_class c
            join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0
            where n.nspname = '{Roles.TeamSchema}' and c.relkind in ('r', 'p')
            group by c.relname
            """,
            cancel
        );
        var indexes = new List<TeamIndex>();
        await using var command = new NpgsqlCommand(
            $"""
            select ic.relname::text, tc.relname::text, i.indisunique or i.indisexclusion,
                array_agg(coalesce(a.attname::text, '') order by k.ord)
            from pg_catalog.pg_index i
            join pg_catalog.pg_class ic on ic.oid = i.indexrelid
            join pg_catalog.pg_class tc on tc.oid = i.indrelid
            join pg_catalog.pg_namespace n on n.oid = ic.relnamespace
            cross join lateral unnest(i.indkey::int2[]) with ordinality as k (attnum, ord)
            left join pg_catalog.pg_attribute a on a.attrelid = i.indrelid and a.attnum = k.attnum
            where n.nspname = '{Roles.TeamSchema}'
            group by ic.relname, tc.relname, i.indisunique, i.indisexclusion
            """,
            connection
        );
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            indexes.Add(new TeamIndex(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetFieldValue<string[]>(3)));
        }

        return new TeamTables(columns, indexes);
    }

    /// <summary>
    /// A statement's arguments as the data layer sends them: its record's readable properties, as
    /// the library sends them; and, where it names no team, the team the request's transaction adds
    /// beside them (Transaction.OfTeam, a Guid), as a statement of TeamSql is sent. A statement sent
    /// without one leaves @team unbound and fails, closed. The snapshot of the statements writes the
    /// same list (<see cref="Snapshot"/>).
    /// </summary>
    internal static List<(string Name, Type Type)> ArgumentsOf(FoundStatement statement)
    {
        var arguments = statement
            .Arguments.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
            .Select(property => (property.Name, Type: Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType))
            .ToList();
        if (!arguments.Any(argument => argument.Name.Equals(Transaction.TeamParameter, StringComparison.OrdinalIgnoreCase)))
        {
            arguments.Add((Transaction.TeamParameter, typeof(Guid)));
        }

        return arguments;
    }

    /// <summary>One statement, inside its savepoint.</summary>
    private static async Task PlanAsync(
        NpgsqlConnection connection,
        FoundStatement statement,
        TeamTables tables,
        List<Finding> findings,
        CancellationToken cancel
    )
    {
        void Find(StatementRule rule, string what) => findings.Add(new Finding(statement, rule, what));

        var arguments = ArgumentsOf(statement);

        var typed = true;
        foreach (var (argument, type) in arguments)
        {
            if (!SentAs.ContainsKey(type))
            {
                Find(
                    StatementRule.Argument,
                    $"its argument {argument} is a {type.Name}, which the check does not know how the driver sends: add it to StatementCheck.SentAs, with its test"
                );
                typed = false;
            }
        }

        foreach (var twins in arguments.GroupBy(argument => argument.Name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            Find(StatementRule.Argument, $"its arguments {string.Join(" and ", twins.Select(twin => twin.Name))} differ only in case, and the driver finds a placeholder's argument case aside");
            typed = false;
        }

        foreach (var position in Lexed(statement.Text).Where(token => token.StartsWith('$')))
        {
            Find(StatementRule.Placeholder, $"it names an argument by position ({position}): a statement names each by @name");
            typed = false;
        }

        if (!typed)
        {
            return;
        }

        await using var command = new NpgsqlCommand(statement.Text, connection);
        foreach (var (argument, type) in arguments)
        {
            command.Parameters.Add(new NpgsqlParameter { ParameterName = argument, DataTypeName = SentAs[type] });
        }

        await RunAsync(connection, $"set local role {Roles.Migrator}", cancel);
        try
        {
            await command.PrepareAsync(cancel);
        }
        catch (PostgresException refused)
        {
            Find(StatementRule.Prepared, $"the database refuses to prepare it ({refused.SqlState} {refused.MessageText})");
            return;
        }

        var (names, types) = await ColumnsAsync(command, cancel);
        await RunAsync(connection, "set local role none", cancel);
        var prepared = await PreparedAsync(connection, cancel);
        if (prepared.Count != 1)
        {
            Find(StatementRule.OneStatement, $"it is {prepared.Count} statements, where a statement is one");
            return;
        }

        var (name, sent, count) = prepared[0];
        if (Align(statement.Text, sent) is not { } placed)
        {
            Find(StatementRule.Placeholder, $"the driver sent it changed in a way the check does not know: {sent}");
            return;
        }

        foreach (var left in Lexed(sent).Where(token => token.StartsWith('@')))
        {
            Find(StatementRule.Placeholder, $"{left} names no argument of {statement.Arguments.Name}: the driver sent it as it is written");
        }

        CheckRow(statement, names, types, Find);

        await RunAsync(connection, $"set local role {Roles.Migrator}", cancel);
        string plan;
        try
        {
            plan = (await ScalarAsync<string?>(
                connection,
                $"explain (verbose, format json) execute {name}{(count == 0 ? "" : $"({string.Join(", ", Enumerable.Repeat("null", count))})")}",
                cancel
            ))!;
        }
        catch (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            var function = Regex.Match(refused.MessageText, "^permission denied for (?:function|aggregate|procedure|routine) (.+)$");
            var table = Regex.Match(refused.MessageText, "^permission denied for table (.+)$");
            if (function.Success)
            {
                Find(StatementRule.Function, $"it calls {function.Groups[1].Value}, which is not an immutable built-in, now or clock_timestamp");
            }
            else if (table.Success && tables.Columns.ContainsKey(table.Groups[1].Value))
            {
                Find(StatementRule.TeamWritten, $"it updates team_id of {Roles.TeamSchema}.{table.Groups[1].Value}, which moves a row to another team");
            }
            else
            {
                Find(StatementRule.Planned, $"the database refuses to plan it ({refused.SqlState} {refused.MessageText})");
            }

            return;
        }
        catch (PostgresException refused)
        {
            Find(StatementRule.Planned, $"the database refuses to plan it ({refused.SqlState} {refused.MessageText})");
            return;
        }

        using var json = JsonDocument.Parse(plan);
        if (json.RootElement is not { ValueKind: JsonValueKind.Array } root || root.GetArrayLength() != 1 || root[0].ValueKind != JsonValueKind.Object || !root[0].TryGetProperty("Plan", out var top))
        {
            Find(StatementRule.Planned, $"it has no plan, as a statement that reads or writes rows has ({plan.ReplaceLineEndings(" ")})");
            return;
        }

        var team = placed.Where(pair => pair.Value.Equals(TeamArgument, StringComparison.OrdinalIgnoreCase)).Select(pair => (int?)pair.Key).FirstOrDefault();
        var reading = new Reading(team, placed, tables);
        reading.Node(top, "");
        foreach (var written in Syntax(root).Distinct())
        {
            reading.Refusals.Add(
                (
                    StatementRule.Function,
                    $"it calls {written}, a function written as SQL syntax, which is not an immutable built-in, now or clock_timestamp (the statement's time is now(); any other time is an argument)"
                )
            );
        }
        if (reading.MembershipWrites.Count > 0 && !statement.IsMembershipWrite)
        {
            Find(
                StatementRule.MembershipWrite,
                $"{reading.MembershipWrites[0]}: it writes a membership, whose audit row names who acted, and is a plain statement: make it a MembershipWrite, which only a transaction that has named its actor sends"
            );
        }
        else if (reading.MembershipWrites.Count == 0 && statement.IsMembershipWrite)
        {
            Find(StatementRule.MembershipWrite, "it is made a MembershipWrite and writes no membership: it is a plain statement");
        }

        if (statement.CrossesTeams)
        {
            if (reading.Unbound.Count == 0)
            {
                Find(
                    StatementRule.NeedlessCrossing,
                    $"it is in {StatementScan.AcrossTeamsFile}, the file of the statements that cross teams by design, and it reads no team table that is not bound to @team: it belongs with the service's other statements"
                );
            }
        }
        else
        {
            findings.AddRange(reading.Unbound.Select(found => new Finding(statement, found.Rule, found.What)));
        }

        findings.AddRange(reading.Refusals.Select(found => new Finding(statement, found.Rule, found.What)));
    }

    /// <summary>The columns a prepared statement answers, as the server describes them, with the types the driver reads them as.</summary>
    private static async Task<(string[] Names, Type[] Types)> ColumnsAsync(NpgsqlCommand command, CancellationToken cancel)
    {
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancel);
        var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var types = Enumerable.Range(0, reader.FieldCount).Select(reader.GetFieldType).ToArray();
        return (names, types);
    }

    /// <summary>A statement's columns against its row record, by the rule the data layer reads rows by.</summary>
    private static void CheckRow(FoundStatement statement, string[] names, Type[] types, Action<StatementRule, string> find)
    {
        var columns = string.Join(", ", names.Zip(types, (name, type) => $"{name} {type.Name}"));
        if (statement.Row is not { } row)
        {
            return;
        }

        if (row == typeof(None))
        {
            if (names.Length > 0)
            {
                find(StatementRule.Row, $"it answers columns ({columns}) and its row record is None");
            }

            return;
        }

        if (names.Length == 0)
        {
            find(StatementRule.Row, $"it answers no columns and its row record is {row.Name}");
            return;
        }

        switch (Transaction.RowConstructor(row, names, types))
        {
            case null:
                find(
                    StatementRule.Row,
                    $"no constructor of {row.Name} takes its columns ({columns}) in their order, by the data layer's rule (by name, case and underscores aside, and by type)"
                );
                break;
            case { } constructor when constructor.GetParameters().Length != names.Length:
                find(
                    StatementRule.Row,
                    $"{row.Name} would be read through a constructor of {constructor.GetParameters().Length} parameters, by members, where a column that names none is dropped unseen"
                );
                break;
        }
    }

    /// <summary>The statements the connection holds prepared: the driver's, with the text the server holds and the number of arguments.</summary>
    private static async Task<List<(string Name, string Text, int Count)>> PreparedAsync(NpgsqlConnection connection, CancellationToken cancel)
    {
        var prepared = new List<(string, string, int)>();
        await using var command = new NpgsqlCommand(
            "select name, statement, cardinality(parameter_types) from pg_catalog.pg_prepared_statements where not from_sql order by name",
            connection
        );
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            prepared.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return prepared;
    }

    /// <summary>
    /// Which <c>$n</c> the driver made of which <c>@name</c>: the text it sent set beside the text as
    /// written, which differ only where it put a number for a name (and in a trailing semicolon or
    /// space it leaves off). Null when they differ in any other way.
    /// </summary>
    internal static Dictionary<int, string>? Align(string written, string sent)
    {
        var placed = new Dictionary<int, string>();
        var (at, to) = (0, 0);
        while (to < sent.Length)
        {
            if (at < written.Length && written[at] == sent[to])
            {
                (at, to) = (at + 1, to + 1);
                continue;
            }

            if (at >= written.Length || written[at] != '@' || sent[to] != '$')
            {
                return null;
            }

            var name = Regex.Match(written[(at + 1)..], @"^[\p{L}\p{N}_.]+").Value;
            var number = Regex.Match(sent[(to + 1)..], @"^[0-9]+").Value;
            if (name.Length == 0 || number.Length == 0)
            {
                return null;
            }

            if (placed.TryGetValue(int.Parse(number), out var known) && !known.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            placed[int.Parse(number)] = name;
            (at, to) = (at + 1 + name.Length, to + 1 + number.Length);
        }

        return written[at..].All(c => char.IsWhiteSpace(c) || c == ';') ? placed : null;
    }

    /// <summary>
    /// The placeholders of a text as PostgreSQL's lexer would leave them outside literals, quoted
    /// names and comments: <c>@name</c>, and <c>$n</c>.
    /// </summary>
    internal static IEnumerable<string> Lexed(string text)
    {
        var at = 0;
        while (at < text.Length)
        {
            var c = text[at];
            var next = at + 1 < text.Length ? text[at + 1] : '\0';
            if (c == '\'' || c == '"')
            {
                var escapes = c == '\'' && at > 0 && (text[at - 1] == 'E' || text[at - 1] == 'e');
                at++;
                while (at < text.Length)
                {
                    if (escapes && text[at] == '\\')
                    {
                        at += 2;
                        continue;
                    }

                    if (text[at] == c)
                    {
                        if (at + 1 < text.Length && text[at + 1] == c)
                        {
                            at += 2;
                            continue;
                        }

                        break;
                    }

                    at++;
                }

                at++;
            }
            else if (c == '-' && next == '-')
            {
                at = text.IndexOf('\n', at) is var end and >= 0 ? end + 1 : text.Length;
            }
            else if (c == '/' && next == '*')
            {
                var depth = 0;
                do
                {
                    if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '*')
                    {
                        (depth, at) = (depth + 1, at + 2);
                    }
                    else if (text[at] == '*' && at + 1 < text.Length && text[at + 1] == '/')
                    {
                        (depth, at) = (depth - 1, at + 2);
                    }
                    else
                    {
                        at++;
                    }
                } while (depth > 0 && at < text.Length);
            }
            else if (c == '$' && Regex.Match(text[at..], @"^\$([\p{L}_][\p{L}\p{N}_]*)?\$") is { Success: true } tag)
            {
                var end = text.IndexOf(tag.Value, at + tag.Length, StringComparison.Ordinal);
                at = end < 0 ? text.Length : end + tag.Length;
            }
            else if ((c == '@' && (char.IsLetter(next) || next == '_')) || (c == '$' && char.IsAsciiDigit(next)))
            {
                var token = Regex.Match(text[at..], c == '@' ? @"^@[\p{L}\p{N}_]+" : @"^\$[0-9]+").Value;
                yield return token;
                at += token.Length;
            }
            else
            {
                at++;
            }
        }
    }

    /// <summary>A generic plan, read node by node.</summary>
    private sealed class Reading(int? team, IReadOnlyDictionary<int, string> placed, TeamTables tables)
    {
        /// <summary>The nodes that read a team table not bound to <c>@team</c>: what a statement of the file that crosses teams is spared, and all it is spared.</summary>
        public List<(StatementRule Rule, string What)> Unbound { get; } = [];

        /// <summary>What is refused of every statement.</summary>
        public List<(StatementRule Rule, string What)> Refusals { get; } = [];

        /// <summary>The nodes that write <c>team.membership</c>, whose trigger writes an audit row naming who acted.</summary>
        public List<string> MembershipWrites { get; } = [];

        public void Node(JsonElement node, string within)
        {
            var kind = node.GetProperty("Node Type").GetString();
            if (node.TryGetProperty("Subplan Name", out var subplan))
            {
                within = $"{within}, in {subplan.GetString()}";
            }

            var inTeam = node.TryGetProperty("Schema", out var schema) && schema.GetString() == Roles.TeamSchema;
            var relation = node.TryGetProperty("Relation Name", out var name) ? name.GetString()! : null;
            var alias = node.TryGetProperty("Alias", out var given) ? given.GetString()! : relation;
            var label = relation is null ? $"{kind}{within}" : $"{kind} on {node.GetProperty("Schema").GetString()}.{relation} {alias}{within}";
            if (kind == "ModifyTable")
            {
                var operation = node.GetProperty("Operation").GetString();
                if (operation == "Merge")
                {
                    Refusals.Add((StatementRule.Merge, $"{label}: it is a MERGE, which the check refuses"));
                }
                else if (operation == "Insert" && inTeam)
                {
                    Insert(node, relation!, label);
                }

                if (inTeam && relation == MembershipTable)
                {
                    MembershipWrites.Add(label);
                }

                if (inTeam && node.TryGetProperty("Conflict Resolution", out _))
                {
                    // With no target, every unique or exclusion index of the table decides a conflict.
                    var arbiters = node.TryGetProperty("Conflict Arbiter Indexes", out var named) && named.GetArrayLength() > 0
                        ? named.EnumerateArray().Select(index => index.GetString()!).ToList()
                        : tables.Indexes.Where(index => index.Table == relation && index.Arbiter).Select(index => index.Name).ToList();
                    foreach (var index in arbiters)
                    {
                        if (tables.Indexes.FirstOrDefault(known => known.Name == index) is not { } known || !known.Columns.Contains(TeamColumn))
                        {
                            Refusals.Add((StatementRule.Conflict, $"{label}: its ON CONFLICT is decided by {index}, which does not include team_id"));
                        }
                    }
                }
            }
            else if (relation is not null && inTeam)
            {
                Read(node, alias!, label);
            }

            if (node.TryGetProperty("Plans", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    Node(child, within);
                }
            }
        }

        /// <summary>A node that reads a team table: one of its own conditions' conjuncts is <c>alias.team_id = $team</c>.</summary>
        private void Read(JsonElement node, string alias, string label)
        {
            var conjuncts = new[] { "Index Cond", "Recheck Cond", "Filter", "TID Cond" }
                .Where(field => node.TryGetProperty(field, out _))
                .SelectMany(field => Conjuncts(node.GetProperty(field).GetString()!))
                .ToList();
            var compared = conjuncts.Select(conjunct => Compared(conjunct, alias)).Where(other => other is not null).Select(other => other!).ToList();
            if (team is { } number && compared.Contains($"${number}"))
            {
                return;
            }

            if (compared.FirstOrDefault(other => other.EndsWith($".{TeamColumn}", StringComparison.Ordinal)) is { } correlated)
            {
                Unbound.Add(
                    (
                        StatementRule.Correlated,
                        $"{label}: its team_id is matched to {correlated}, a correlated n.team_id = s.team_id, which the check refuses on purpose (#443 K10.4): bind this table to @team itself"
                    )
                );
            }
            else if (compared.FirstOrDefault(other => other.StartsWith('$')) is { } argument)
            {
                Unbound.Add(
                    (
                        StatementRule.OtherArgument,
                        $"{label}: its team_id is compared with @{placed.GetValueOrDefault(int.Parse(argument[1..]), argument)}, not with @team"
                    )
                );
            }
            else
            {
                var conditions = conjuncts.Count == 0 ? "it has no condition of its own" : $"its own conditions are {string.Join(" AND ", conjuncts)}";
                Unbound.Add(
                    (
                        StatementRule.Read,
                        $"{label}: it reads {Roles.TeamSchema}.{node.GetProperty("Relation Name").GetString()} with no team_id = @team among its own conditions ({conditions}"
                            + (team is null ? "; the statement binds no @team)" : ")")
                    )
                );
            }
        }

        /// <summary>An insert into a team table: what its child hands it for <c>team_id</c> is <c>$team</c>.</summary>
        private void Insert(JsonElement node, string relation, string label)
        {
            var source = node.GetProperty("Plans").EnumerateArray().First(child => child.GetProperty("Parent Relationship").GetString() == "Outer");
            var kind = source.GetProperty("Node Type").GetString();
            var position = Array.IndexOf(tables.Columns[relation], TeamColumn);
            var written = source.TryGetProperty("Output", out var output) && output.GetArrayLength() > position ? output[position].GetString() : null;
            if (team is { } number && written == $"${number}")
            {
                return;
            }

            if (kind == "Values Scan")
            {
                Refusals.Add((StatementRule.MultiRowValues, $"{label}: it inserts a multi-row VALUES, which the check refuses on purpose (#443 K10.4): insert one row of VALUES a statement"));
            }
            else if (kind == "Subquery Scan")
            {
                Refusals.Add(
                    (
                        StatementRule.InsertSubquery,
                        $"{label}: its rows come through a subquery (an insert … select with order by, limit, distinct or union), which the check refuses on purpose (#443 K10.4): write @team in the select list of a plain select"
                    )
                );
            }
            else
            {
                Refusals.Add((StatementRule.Insert, $"{label}: it writes team_id from {written ?? "what the check cannot see"}, not from @team"));
            }
        }

        /// <summary>
        /// What a conjunct compares this node's <c>team_id</c> with by <c>=</c> (an argument <c>$n</c>,
        /// another table's column, any expression); null when it is not such a comparison.
        /// </summary>
        private static string? Compared(string conjunct, string alias)
        {
            if (Unwrapped(conjunct) is not { } inner || Split(inner, " = ") is not [var left, var right])
            {
                return null;
            }

            return IsOwnTeam(left, alias) ? right : IsOwnTeam(right, alias) ? left : null;
        }

        private static bool IsOwnTeam(string side, string alias) =>
            Regex.Match(side, @"^(?:""((?:[^""]|"""")+)""|([\p{L}_][\p{L}\p{N}_$]*))\.team_id$") is { Success: true } column
            && (column.Groups[1].Success ? column.Groups[1].Value.Replace("\"\"", "\"") : column.Groups[2].Value) == alias;
    }

    /// <summary>
    /// The functions written as SQL syntax (<c>CURRENT_USER</c>, <c>CURRENT_DATE</c>, …) anywhere in a
    /// plan. They are no calls of a routine, so no right to execute one is checked for them; EXPLAIN
    /// prints each as its keyword, in capitals and unquoted, which no name of ours can be printed as.
    /// </summary>
    private static IEnumerable<string> Syntax(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                return element.EnumerateObject().SelectMany(property => Syntax(property.Value));
            case JsonValueKind.Array:
                return element.EnumerateArray().SelectMany(Syntax);
            case JsonValueKind.String:
                var text = element.GetString()!;
                var bare = new StringBuilder(text.Length);
                foreach (var (c, _) in Scanned(text))
                {
                    bare.Append(c);
                }

                return Regex
                    .Matches(
                        bare.ToString(),
                        @"\b(CURRENT_USER|SESSION_USER|SYSTEM_USER|CURRENT_ROLE|USER|CURRENT_CATALOG|CURRENT_SCHEMA|CURRENT_DATE|CURRENT_TIME|CURRENT_TIMESTAMP|LOCALTIME|LOCALTIMESTAMP)\b"
                    )
                    .Select(match => match.Value);
            default:
                return [];
        }
    }

    /// <summary>The conjuncts of a condition as EXPLAIN prints it: <c>((a) AND (b))</c> is <c>(a)</c> and <c>(b)</c>.</summary>
    internal static IReadOnlyList<string> Conjuncts(string condition)
    {
        var text = condition.Trim();
        return Unwrapped(text) is { } inner && Split(inner, " AND ") is { Count: > 1 } parts ? parts : [text];
    }

    /// <summary>The inside of a text that one pair of parentheses encloses whole; null when none does.</summary>
    private static string? Unwrapped(string text)
    {
        if (text.Length < 2 || text[0] != '(' || text[^1] != ')')
        {
            return null;
        }

        var depth = 0;
        foreach (var (c, at) in Scanned(text))
        {
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (depth == 0 && at < text.Length - 1)
            {
                return null;
            }
        }

        return text[1..^1];
    }

    /// <summary>A text split at every <paramref name="separator"/> outside parentheses, literals and quoted names.</summary>
    private static List<string> Split(string text, string separator)
    {
        var parts = new List<string>();
        var (depth, from) = (0, 0);
        foreach (var (c, at) in Scanned(text))
        {
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (depth == 0 && at >= from && string.CompareOrdinal(text, at, separator, 0, separator.Length) == 0)
            {
                parts.Add(text[from..at]);
                from = at + separator.Length;
            }
        }

        parts.Add(text[from..]);
        return parts;
    }

    /// <summary>The characters of a printed expression outside its literals and quoted names, with where each is.</summary>
    private static IEnumerable<(char C, int At)> Scanned(string text)
    {
        char? quote = null;
        for (var at = 0; at < text.Length; at++)
        {
            var c = text[at];
            if (quote is { } open)
            {
                if (c == open)
                {
                    if (at + 1 < text.Length && text[at + 1] == open)
                    {
                        at++;
                    }
                    else
                    {
                        quote = null;
                    }
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                continue;
            }

            yield return (c, at);
        }
    }

    private static async Task<T?> ScalarAsync<T>(NpgsqlConnection connection, string query, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(query, connection);
        return await command.ExecuteScalarAsync(cancel) is T value ? value : default;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string statement, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync(cancel);
    }

    private static async Task<Dictionary<string, string[]>> PairsAsync(NpgsqlConnection connection, string query, CancellationToken cancel)
    {
        var pairs = new Dictionary<string, string[]>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand(query, connection);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            pairs[reader.GetString(0)] = reader.GetFieldValue<string[]>(1);
        }

        return pairs;
    }

    /// <summary>The findings as a test's failure shows them.</summary>
    public static string Describe(IEnumerable<Finding> findings)
    {
        var lines = findings.Select(finding => finding.ToString()).ToList();
        var text = new StringBuilder($"The statement check (#443 K10.4) refuses {lines.Count} thing(s):");
        foreach (var line in lines)
        {
            text.Append('\n').Append(line);
        }

        return text.ToString();
    }
}
