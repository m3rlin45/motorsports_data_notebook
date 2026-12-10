using Npgsql;

namespace InfernoCloud.Schema;

/// <summary>
/// The guard could not put the roles right: a statement of the roles script was refused, a login
/// is missing, or the script does not settle. Nothing was changed. The message names the rule and
/// the statement, for the run's log.
/// </summary>
public sealed class GuardException(string message, Exception? inner = null) : Exception(message, inner);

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
    /// <param name="say">
    /// Takes each line of the run's log as it happens, so that a run that fails has said how far
    /// it came.
    /// </param>
    /// <returns>
    /// False when the run must stop: something was changed by hand and is put back.
    /// </returns>
    /// <exception cref="GuardException">
    /// A login is not a database user; a statement was refused; or the script does not settle:
    /// run a second time in the same transaction it still found something to change, which is the
    /// script and the instance disagreeing about what is there. Nothing is changed in any of them.
    /// </exception>
    public static async Task<bool> RunAsync(
        NpgsqlDataSource database,
        Logins logins,
        string admin,
        Action<string> say,
        CancellationToken cancel
    )
    {
        var script = Roles.Script(logins, admin);
        var hash = Roles.Hash(script);

        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);

        // What the run found, before it changes anything: what a failure is read against.
        foreach (var (what, query) in Found)
        {
            var found = await Texts(connection, query, cancel, ("logins", logins.All), ("admin", admin));
            say($"found: {what}: {(found.Count == 0 ? "none" : string.Join("; ", found))}");
        }

        // TEMPORARY, for the lists slice 3's catalog test is written from (#434): two things
        // asked of the instance and undone, as the setup's role.
        foreach (
            var (what, statement) in new[]
            {
                ("a login can be told to inherit nothing", $"alter role \"{logins.Server}\" noinherit"),
                (
                    "a login can be taken out of Cloud SQL's role for service accounts",
                    $"revoke cloudsqliamserviceaccount from \"{logins.Server}\""
                ),
            }
        )
        {
            await Execute(connection, "savepoint asked", cancel);
            try
            {
                await Execute(connection, "select set_config('role', @admin, true)", cancel, ("admin", admin));
                await Execute(connection, statement, cancel);
                say($"found: asked: {what}: yes (undone)");
            }
            catch (PostgresException refused)
            {
                say($"found: asked: {what}: no ({refused.SqlState} {refused.MessageText})");
            }

            await Execute(connection, "rollback to savepoint asked", cancel);
        }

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
            throw new GuardException(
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
                say($"{rule.What}: {statement}");
                try
                {
                    await Execute(connection, statement, cancel);
                }
                catch (PostgresException refused)
                {
                    throw new GuardException(
                        $"Refused ({refused.SqlState} {refused.MessageText}"
                            + (refused.Detail is { Length: > 0 } detail ? $" {detail}" : "")
                            + $") while putting right \"{rule.What}\": {statement}. Nothing is changed.",
                        refused
                    );
                }

                changed++;
            }
        }

        foreach (var rule in script)
        {
            if (await Statements(connection, rule, cancel) is { Count: > 0 } left)
            {
                throw new GuardException(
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
            say(
                recorded is null
                    ? $"The roles script is new to this database: {changed} change(s) made."
                    : $"The roles script has changed since the last run: {changed} change(s) made."
            );
            return true;
        }

        if (changed > 0)
        {
            await transaction.CommitAsync(cancel);
            say(
                $"The roles were not as the last run left them, and the script has not changed: "
                    + $"{changed} change(s) made by hand are put back. This run stops; start it again."
            );
            return false;
        }

        await transaction.RollbackAsync(cancel);
        say("The roles are as the script says. Nothing changed.");
        return true;
    }

    /// <summary>
    /// What a run says of the database before it touches it: the logins and the setup's role as
    /// they are, who holds what, whose the database is, and how full the instance is.
    /// </summary>
    private static readonly (string What, string Query)[] Found =
    [
        (
            "signed in as",
            """
            select format('%s (session %s), can make roles: %s', current_user, session_user, r.rolcreaterole::text)
            from pg_roles r where r.rolname = current_user
            """
        ),
        (
            "roles",
            """
            select format('%s%s%s%s%s%s%s%s limit %s', r.rolname,
                case when r.rolcanlogin then ' login' else '' end,
                case when r.rolinherit then ' inherit' else '' end,
                case when r.rolcreaterole then ' createrole' else '' end,
                case when r.rolcreatedb then ' createdb' else '' end,
                case when r.rolsuper then ' superuser' else '' end,
                case when r.rolreplication then ' replication' else '' end,
                case when r.rolbypassrls then ' bypassrls' else '' end,
                r.rolconnlimit)
            from pg_roles r
            where r.rolname = any (@logins) or r.rolname in (@admin, 'migrator')
            order by r.rolname
            """
        ),
        (
            "memberships",
            """
            select format('%s in %s by %s (admin %s, inherit %s, set %s)',
                m.rolname, r.rolname, g.rolname, am.admin_option::text, am.inherit_option::text, am.set_option::text)
            from pg_auth_members am
            join pg_roles r on r.oid = am.roleid
            join pg_roles m on m.oid = am.member
            join pg_roles g on g.oid = am.grantor
            where m.rolname = any (@logins) or m.rolname in (@admin, 'migrator')
                or r.rolname = any (@logins) or r.rolname in (@admin, 'migrator')
            order by r.rolname, m.rolname, g.rolname
            """
        ),
        (
            "stored settings",
            """
            select format('%s in %s: %s', r.rolname, coalesce(d.datname, 'every database'), s.setconfig)
            from pg_db_role_setting s
            join pg_roles r on r.oid = s.setrole
            left join pg_database d on d.oid = s.setdatabase
            where r.rolname = any (@logins) or r.rolname = @admin
            order by r.rolname
            """
        ),
        (
            "the database",
            """
            select format('%s, owner %s, access %s', d.datname, o.rolname, coalesce(d.datacl::text, 'the defaults'))
            from pg_database d join pg_roles o on o.oid = d.datdba
            where d.datname = current_database()
            """
        ),
        (
            "tables",
            """
            select format('%s.%s of %s', n.nspname, c.relname, o.rolname)
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            join pg_roles o on o.oid = c.relowner
            where c.relkind in ('r', 'p') and n.nspname not like 'pg\_%' and n.nspname <> 'information_schema'
            order by 1
            """
        ),
        (
            "the instance",
            """
            select format('PostgreSQL %s; connections: %s at most, %s kept for superusers, %s kept for reserved roles; a new role''s maker gets: %s',
                current_setting('server_version'), current_setting('max_connections'),
                current_setting('superuser_reserved_connections'), current_setting('reserved_connections'),
                coalesce(nullif(current_setting('createrole_self_grant'), ''), 'nothing beyond admin'))
            """
        ),
        // TEMPORARY, with the two questions above: the whole of what the instance holds, which
        // the test database has none of.
        (
            "every role",
            """
            select format('%s%s%s%s%s%s%s%s', r.rolname,
                case when r.rolcanlogin then ' login' else '' end,
                case when r.rolinherit then '' else ' noinherit' end,
                case when r.rolcreaterole then ' createrole' else '' end,
                case when r.rolcreatedb then ' createdb' else '' end,
                case when r.rolsuper then ' superuser' else '' end,
                case when r.rolreplication then ' replication' else '' end,
                case when r.rolbypassrls then ' bypassrls' else '' end)
            from pg_roles r order by r.rolname
            """
        ),
        (
            "every membership",
            """
            select format('%s in %s%s%s%s', m.rolname, r.rolname,
                case when am.admin_option then ' admin' else '' end,
                case when am.inherit_option then '' else ' noinherit' end,
                case when am.set_option then '' else ' noset' end)
            from pg_auth_members am
            join pg_roles r on r.oid = am.roleid
            join pg_roles m on m.oid = am.member
            order by r.rolname, m.rolname
            """
        ),
        (
            "schemas",
            """
            select format('%s of %s, access %s', n.nspname, o.rolname, coalesce(n.nspacl::text, 'the defaults'))
            from pg_namespace n join pg_roles o on o.oid = n.nspowner
            where n.nspname not like 'pg\_temp%' and n.nspname not like 'pg\_toast%'
            order by n.nspname
            """
        ),
        (
            "default access",
            """
            select format('for %s in %s on %s: %s', o.rolname, coalesce(n.nspname, 'every schema'), d.defaclobjtype, d.defaclacl::text)
            from pg_default_acl d
            join pg_roles o on o.oid = d.defaclrole
            left join pg_namespace n on n.oid = d.defaclnamespace
            order by 1
            """
        ),
        (
            "languages",
            """
            select format('%s, access %s', l.lanname, coalesce(l.lanacl::text, 'the defaults'))
            from pg_language l order by l.lanname
            """
        ),
        (
            "extensions",
            "select format('%s %s in %s', e.extname, e.extversion, n.nspname) from pg_extension e join pg_namespace n on n.oid = e.extnamespace order by 1"
        ),
        (
            "functions of the instance's own",
            """
            select format('%s: %s%s', n.nspname, count(*), case when bool_or(p.prosecdef) then ', some with their owner''s rights' else '' end)
            from pg_proc p join pg_namespace n on n.oid = p.pronamespace
            where n.nspname not in ('pg_catalog', 'information_schema')
            group by n.nspname order by n.nspname
            """
        ),
        (
            "what a role holds on the system's functions and tables beyond the defaults",
            """
            select format('%s %s: %s', c.relkind, c.relname, c.relacl::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'pg_catalog' and c.relacl is not null
                and (c.relacl::text like '%cloudsql%' or c.relacl::text not like '%=r/%')
            order by c.relname
            limit 40
            """
        ),
        (
            "connections now",
            """
            select format('%s: %s', coalesce(usename, backend_type), count(*))
            from pg_stat_activity
            group by coalesce(usename, backend_type)
            order by 1
            """
        ),
    ];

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
