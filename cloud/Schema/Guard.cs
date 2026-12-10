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
/// <para>
/// The same for the grants and policies (<see cref="Policies"/>), which the <c>migrate</c> step
/// writes and records: with the policy script the database last ran, whatever differs was changed
/// by hand, and is put back here and fails the run before any file runs; with another script the
/// differences are the release's and are left to <c>migrate</c>.
/// </para>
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

        // Everything is made as the one role, so that another member of it can manage it later.
        await Schema.Script.Become(connection, admin, cancel);
        // A second guard waits this long for the first, and no longer. The policy script reads
        // policies and triggers as PostgreSQL prints them, which leaves out a schema's name where
        // the search path finds it: with none, every name is printed whole, as in the migrate
        // step, whatever the database or the setup's role was given.
        await Execute(connection, "set local lock_timeout = '10s'; set local search_path = ''", cancel);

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

        int changed;
        try
        {
            changed = await Schema.Script.ApplyAsync(connection, script, admin, say, cancel);
        }
        catch (RefusedException refused)
        {
            throw new GuardException(refused.Message, refused.Refused);
        }

        if (await Schema.Script.LeftAsync(connection, script, cancel) is { } left)
        {
            throw new GuardException($"The roles script does not settle. After it ran, {left}. Nothing is changed.");
        }

        // The grants and policies, which the migrate step writes and records. With the script
        // the database last ran, a difference was made by hand: it is put back here, before any
        // file runs. With another script the differences are the release's, and migrate's to make.
        var policies = Policies.Script();
        var policiesHash = Policies.Hash(policies);
        await Schema.Script.Become(connection, Roles.Migrator, cancel);
        var policiesRecorded =
            await Scalar(connection, $"select to_regclass('{Migrator.PolicyTable}') is not null", cancel) is true
                ? (await Texts(connection, $"select hash from {Migrator.PolicyTable}", cancel)).SingleOrDefault()
                : null;
        await Schema.Script.Become(connection, admin, cancel);

        var putBack = 0;
        if (policiesRecorded == policiesHash)
        {
            try
            {
                putBack = await Schema.Script.ApplyAsync(connection, policies, admin, say, cancel);
            }
            catch (RefusedException refused)
            {
                throw new GuardException(refused.Message, refused.Refused);
            }

            if (await Schema.Script.LeftAsync(connection, policies, cancel) is { } unsettled)
            {
                throw new GuardException($"The policy script does not settle. After it ran, {unsettled}. Nothing is changed.");
            }
        }

        var byHand = recorded == hash && changed > 0;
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
        }

        if (recorded != hash || changed > 0 || putBack > 0)
        {
            await transaction.CommitAsync(cancel);
        }
        else
        {
            await transaction.RollbackAsync(cancel);
        }

        say(
            recorded is null ? $"The roles script is new to this database: {changed} change(s) made."
            : recorded != hash ? $"The roles script has changed since the last run: {changed} change(s) made."
            : byHand
                ? $"The roles were not as the last run left them, and the script has not changed: "
                    + $"{changed} change(s) made by hand are put back. This run stops; start it again."
            : "The roles are as the script says. Nothing changed."
        );
        say(
            policiesRecorded is null ? "The policy script is new to this database: the migrate step applies it."
            : policiesRecorded != policiesHash
                ? "The policy script has changed since the last run: the migrate step applies it."
            : putBack > 0
                ? $"The grants and policies were not as the last run left them, and the policy script has not "
                    + $"changed: {putBack} change(s) made by hand are put back. This run stops; start it again."
            : "The grants and policies are as the policy script says. Nothing changed."
        );
        return !byHand && putBack == 0;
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

    private static Task<List<string>> Texts(
        NpgsqlConnection connection,
        string query,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    ) => Schema.Script.Texts(connection, query, cancel, parameters);

    private static Task Execute(
        NpgsqlConnection connection,
        string statement,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    ) => Schema.Script.Execute(connection, statement, cancel, parameters);

    private static async Task<object?> Scalar(NpgsqlConnection connection, string query, CancellationToken cancel)
    {
        await using var command = new NpgsqlCommand(query, connection);
        return await command.ExecuteScalarAsync(cancel);
    }
}
