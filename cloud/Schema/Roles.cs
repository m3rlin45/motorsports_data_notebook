using System.Security.Cryptography;
using System.Text;
using InfernoCloud.Data;

namespace InfernoCloud.Schema;

/// <summary>
/// The database logins of an environment (#434 B4). Each is a service account that Cloud SQL
/// knows as a database user (OpenTofu makes them); none has a password.
/// </summary>
/// <param name="Setup">The login of the <c>guard</c> step, which runs the roles script and nothing else.</param>
/// <param name="Migrator">The login of the <c>migrate</c> step.</param>
/// <param name="Server">The web server's login.</param>
/// <param name="SignIn">The sign-in service's login.</param>
public sealed record Logins(string Setup, string Migrator, string Server, string SignIn)
{
    /// <summary>Every login that is not the setup login.</summary>
    public string[] Others => [Migrator, Server, SignIn];

    /// <summary>Every login.</summary>
    public string[] All => [Setup, Migrator, Server, SignIn];
}

/// <summary>
/// One rule of the roles script: something that must hold in the database, written as a query
/// that answers the statements that would make it hold. A rule that holds answers no row.
/// </summary>
/// <param name="What">The rule in words, for the run's log.</param>
/// <param name="Query">A query of one text column: the statements to run, in order.</param>
/// <param name="Parameters">The query's named parameters.</param>
public sealed record Rule(string What, string Query, params (string Name, object Value)[] Parameters);

/// <summary>
/// The roles script (#443 K10.1; #433, ruling 73): the roles, who may take each, the logins'
/// limits and who may connect. It is the one place a role or a membership is written, and the
/// <c>guard</c> step holds the database to it at every deploy (<see cref="Guard"/>).
/// </summary>
/// <remarks>
/// <para>
/// A rule changes only what differs, so a run that finds everything in place changes nothing and
/// takes no lock.
/// </para>
/// <para>
/// So far: the migrator's role and its schema. The roles of the web server and of the sign-in
/// service come with the tables they are for; until then those two logins can connect and reach
/// nothing.
/// </para>
/// </remarks>
public static class Roles
{
    /// <summary>The role that owns the tables. The migrator's login takes it inside a transaction.</summary>
    public const string Migrator = "migrator";

    /// <summary>The schema of what belongs to the operator of the service; the version table is in it.</summary>
    public const string OperatorSchema = "operator";

    /// <summary>The rules, in the order they are put right.</summary>
    /// <param name="logins">The environment's logins.</param>
    /// <param name="admin">
    /// The role the setup login works as: Cloud SQL's <c>cloudsqlsuperuser</c>, which can make
    /// roles and is not a superuser. A role belongs to whoever made it, so everything is made as
    /// this one role and not as the login.
    /// </param>
    public static IReadOnlyList<Rule> Script(Logins logins, string admin) =>
        [
            new(
                $"the role {Migrator} exists",
                $"""
                select 'create role {Migrator} nologin noinherit'
                where not exists (select from pg_roles where rolname = '{Migrator}')
                """
            ),
            new(
                $"the role {Migrator} cannot sign in and has no attribute of its own",
                $"""
                select 'alter role {Migrator} ' || string_agg(wrong.fix, ' ')
                from pg_roles r,
                    lateral (values
                        (r.rolcanlogin, 'nologin'),
                        (r.rolinherit, 'noinherit'),
                        (r.rolcreaterole, 'nocreaterole'),
                        (r.rolcreatedb, 'nocreatedb'),
                        (r.rolsuper, 'nosuperuser'),
                        (r.rolreplication, 'noreplication'),
                        (r.rolbypassrls, 'nobypassrls'),
                        (r.rolconnlimit <> -1, 'connection limit -1')
                    ) as wrong (found, fix)
                where r.rolname = '{Migrator}' and wrong.found
                having count(*) > 0
                """
            ),
            new(
                $"nobody holds {Migrator} but its login and the setup's role, each in its one way",
                $"""
                select format('revoke {Migrator} from %I granted by %I', m.rolname, g.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                join pg_roles g on g.oid = am.grantor
                where r.rolname = '{Migrator}'
                    and not (m.rolname = @login and am.set_option and not am.inherit_option and not am.admin_option)
                    and not (m.rolname = @admin and not am.inherit_option)
                order by m.rolname, g.rolname
                """,
                ("login", logins.Migrator),
                ("admin", admin)
            ),
            new(
                // To give a schema to the role, and to put a table of its back, the setup's role
                // must be able to become it. That is the cost of a login that makes roles: it is
                // the root of what it makes, and one job uses it.
                $"the setup's role can become {Migrator}",
                $"""
                select format('grant {Migrator} to %I with set true, inherit false', @admin)
                where not exists (
                    select from pg_auth_members am
                    join pg_roles r on r.oid = am.roleid
                    join pg_roles m on m.oid = am.member
                    where r.rolname = '{Migrator}' and m.rolname = @admin and am.set_option
                )
                """,
                ("admin", admin)
            ),
            new(
                $"the migrator's login can become {Migrator}, and inherits nothing from it",
                $"""
                select format('grant {Migrator} to %I with set true, inherit false, admin false', @login)
                where not exists (
                    select from pg_auth_members am
                    join pg_roles r on r.oid = am.roleid
                    join pg_roles m on m.oid = am.member
                    where r.rolname = '{Migrator}' and m.rolname = @login and am.set_option
                )
                """,
                ("login", logins.Migrator)
            ),
            new(
                $"the schema {OperatorSchema} exists and is {Migrator}'s",
                $"""
                select 'create schema {OperatorSchema} authorization {Migrator}'
                where not exists (select from pg_namespace where nspname = '{OperatorSchema}')
                union all
                select 'alter schema {OperatorSchema} owner to {Migrator}'
                from pg_namespace n
                join pg_roles o on o.oid = n.nspowner
                where n.nspname = '{OperatorSchema}' and o.rolname <> '{Migrator}'
                """
            ),
            new(
                "nobody connects to the database, or makes a temporary table in it, without being named",
                """
                select format('revoke all on database %I from public', d.datname)
                from pg_database d
                where d.datname = current_database()
                    and exists (
                        select from aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a where a.grantee = 0
                    )
                """
            ),
            new(
                "each login may connect to the database",
                """
                select format('grant connect on database %I to %I', d.datname, r.rolname)
                from pg_database d, pg_roles r
                where d.datname = current_database()
                    and r.rolname = any (@logins)
                    and not exists (
                        select from aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a
                        where a.grantee = r.oid and a.privilege_type = 'CONNECT'
                    )
                order by r.rolname
                """,
                ("logins", logins.All)
            ),
            new(
                // The setup login's too. PostgreSQL itself lets no role but a superuser change a
                // member of the role it works as; Cloud SQL lets its admin role's members change
                // any login (asked of staging's instance on 2026-12-10).
                "each login has its connection limit",
                """
                select format('alter role %I connection limit %s', r.rolname, want.connections)
                from unnest(@logins, @limits) as want (login, connections)
                join pg_roles r on r.rolname = want.login
                where r.rolconnlimit <> want.connections
                order by r.rolname
                """,
                ("logins", logins.All),
                (
                    "limits",
                    new[]
                    {
                        ConnectionBudget.Step,
                        ConnectionBudget.Step,
                        ConnectionBudget.ServiceLogin,
                        ConnectionBudget.ServiceLogin,
                    }
                )
            ),
            new(
                "no login has a stored setting",
                """
                select case
                    when s.setdatabase = 0 then format('alter role %I reset all', r.rolname)
                    else format('alter role %I in database %I reset all', r.rolname, d.datname)
                end
                from pg_db_role_setting s
                join pg_roles r on r.oid = s.setrole
                left join pg_database d on d.oid = s.setdatabase
                where r.rolname = any (@logins)
                order by r.rolname, s.setdatabase
                """,
                ("logins", logins.All)
            ),
            new(
                "no login but the setup's can make a role or a database, or pass row-level security",
                """
                select format('alter role %I ', r.rolname) || string_agg(wrong.fix, ' ')
                from pg_roles r,
                    lateral (values
                        (r.rolcreaterole, 'nocreaterole'),
                        (r.rolcreatedb, 'nocreatedb'),
                        (r.rolsuper, 'nosuperuser'),
                        (r.rolreplication, 'noreplication'),
                        (r.rolbypassrls, 'nobypassrls')
                    ) as wrong (found, fix)
                where r.rolname = any (@logins) and wrong.found
                group by r.rolname
                order by r.rolname
                """,
                ("logins", logins.Others)
            ),
            new(
                "no login but the setup's holds the setup's role",
                """
                select format('revoke %I from %I granted by %I', r.rolname, m.rolname, g.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                join pg_roles g on g.oid = am.grantor
                where r.rolname = @admin and m.rolname = any (@logins)
                order by m.rolname, g.rolname
                """,
                ("admin", admin),
                ("logins", logins.Others)
            ),
        ];

    /// <summary>
    /// What tells one version of the script from another, for an environment: the database
    /// records it, and that is how <see cref="Guard"/> tells a release that changed the script
    /// from a change made by hand.
    /// </summary>
    public static string Hash(IReadOnlyList<Rule> script)
    {
        var text = new StringBuilder();
        foreach (var rule in script)
        {
            text.Append(rule.What).Append('\n').Append(rule.Query).Append('\n');
            foreach (var (name, value) in rule.Parameters)
            {
                var written = value is Array many ? string.Join(",", many.Cast<object>()) : value.ToString();
                text.Append(name).Append('=').Append(written).Append('\n');
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
