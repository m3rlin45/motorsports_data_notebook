using Npgsql;

namespace InfernoCloud.Schema;

/// <summary>
/// One clause of the catalog test: a query that answers what it refuses, one line each. A clause
/// that finds nothing answers no row.
/// </summary>
/// <param name="What">The clause in words, which begins each of its findings.</param>
/// <param name="Query">A query of one text column: the findings.</param>
/// <param name="Parameters">The query's named parameters.</param>
public sealed record Check(string What, string Query, params (string Name, object Value)[] Parameters);

/// <summary>
/// The catalog test (#443 K10.2): what the database must be once a release has run, read from the
/// database's own catalog. It ends every deploy inside the migration's transaction
/// (<see cref="Migrator"/>), so a release that leaves anything it refuses is not committed.
/// </summary>
/// <remarks>
/// <para>
/// It holds the database to exact lists: a thing that is on no list is a finding, whoever made
/// it and however harmless. Nothing is put right here. What the scripts can put back they put
/// back, saying so (<see cref="Roles"/>, <see cref="Policies"/>); what nobody listed fails the
/// deploy, so that a person reads it.
/// </para>
/// <para>
/// So far, with no team table: the roles as the roles script says, no role or membership beside
/// them, the schemas and who may use them, the table list, and no view or function. The clauses on a team table (its team, its
/// key, row-level security, its policies and grants) come with the first one.
/// </para>
/// </remarks>
public static class Catalog
{
    /// <summary>
    /// The table list: every table is in <c>team</c>, where the clauses on team tables hold it,
    /// or is named here.
    /// </summary>
    public static readonly string[] NamedTables =
    [
        Migrator.VersionTable,
        Migrator.PolicyTable,
        $"{Roles.SetupSchema}.script",
    ];

    /// <summary>
    /// Cloud SQL's role for a login that is a service account. Its API puts every such login in
    /// it and refuses to have one taken out (asked of staging's instance on 2026-12-10: "grant or
    /// revoke of role cloudsqliamserviceaccount is not allowed"). It is a member of nothing, and
    /// the lists here give it nothing of ours.
    /// </summary>
    public const string InstanceLogins = "cloudsqliamserviceaccount";

    /// <summary>The clauses.</summary>
    /// <param name="logins">The environment's logins.</param>
    /// <param name="admin">The role the setup login works as, whose the guard step's own schema is.</param>
    public static IReadOnlyList<Check> Checks(Logins logins, string admin)
    {
        (string Schema, string Owner)[] schemas = [.. Roles.Schemas, (Roles.SetupSchema, admin)];
        (string Role, string Login)[] held = [.. Roles.Held(logins), (admin, logins.Setup)];
        return
        [
            new(
                // The instance's own are Cloud SQL's (their names begin "cloudsql", and
                // "postgres", which it makes with no password) and PostgreSQL's (pg_). A login
                // made by hand, or through Cloud SQL's API, is none of them.
                "a role that is not ours, a login of ours or the instance's own",
                """
                select quote_ident(r.rolname) || case when r.rolcanlogin then ', which can sign in' else '' end
                from pg_roles r
                where r.rolname !~ '^(pg_|cloudsql)' and r.rolname <> 'postgres' and r.oid <> 10
                    and r.rolname <> all (@known)
                order by 1
                """,
                ("known", (string[])[.. Roles.All, .. logins.All, admin])
            ),
            new(
                // Role 10 is the one the instance was made as (Cloud SQL's cloudsqladmin), which
                // nobody signs in as from outside it.
                "a role that is a superuser or passes row-level security",
                """
                select quote_ident(r.rolname)
                from pg_roles r
                where (r.rolsuper or r.rolbypassrls) and r.oid <> 10
                order by 1
                """
            ),
            new(
                "a login that holds a role it is not listed with",
                """
                select format('%I holds %I', m.rolname, r.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                where m.rolname = any (@logins)
                    and r.rolname <> @instance
                    and not exists (
                        select from unnest(@held, @holders) as want (role, login)
                        where want.role = r.rolname and want.login = m.rolname
                    )
                order by 1
                """,
                ("logins", logins.All),
                ("instance", InstanceLogins),
                ("held", held.Select(pair => pair.Role).ToArray()),
                ("holders", held.Select(pair => pair.Login).ToArray())
            ),
            new(
                "a role of ours that is a member of another role",
                """
                select format('%I holds %I', m.rolname, r.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                where m.rolname = any (@roles)
                order by 1
                """,
                ("roles", Roles.All)
            ),
            new(
                "a schema that is not one of ours, or not its role's",
                """
                select format('%I of %I', n.nspname, o.rolname)
                from pg_namespace n
                join pg_roles o on o.oid = n.nspowner
                where n.nspname !~ '^pg_' and n.nspname not in ('information_schema', 'public')
                    and not exists (
                        select from unnest(@schemas, @owners) as want (schema, owner)
                        where want.schema = n.nspname and want.owner = o.rolname
                    )
                order by 1
                """,
                ("schemas", schemas.Select(schema => schema.Schema).ToArray()),
                ("owners", schemas.Select(schema => schema.Owner).ToArray())
            ),
            new(
                "a grant on a schema that is not on the list",
                """
                select format('%s on %I to %s%s', a.privilege_type, n.nspname, coalesce(quote_ident(g.rolname), 'everyone'),
                    case when a.is_grantable then ', with the right to give it' else '' end)
                from pg_namespace n
                cross join lateral aclexplode(coalesce(n.nspacl, acldefault('n', n.nspowner))) a
                left join pg_roles g on g.oid = a.grantee
                where (n.nspname = any (@ours) or n.nspname = 'public')
                    and a.grantee <> n.nspowner
                    -- Cloud SQL gives the database's owner the schema "public" by name.
                    and not (n.nspname = 'public' and g.rolname = @admin)
                    and not (
                        a.privilege_type = 'USAGE' and not a.is_grantable
                        and exists (
                            select from unnest(@schemas, @roles) as want (schema, role)
                            where want.schema = n.nspname and want.role = g.rolname
                        )
                    )
                order by 1
                """,
                ("admin", admin),
                ("ours", schemas.Select(schema => schema.Schema).ToArray()),
                ("schemas", Policies.SchemaUse.Select(use => use.Schema).ToArray()),
                ("roles", Policies.SchemaUse.Select(use => use.Role).ToArray())
            ),
            new(
                $"a table that is neither in {Roles.TeamSchema} nor on the table list",
                """
                select n.nspname || '.' || c.relname
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                where c.relkind in ('r', 'p')
                    and n.nspname !~ '^pg_' and n.nspname <> 'information_schema'
                    and n.nspname <> @team
                    and n.nspname || '.' || c.relname <> all (@named)
                order by 1
                """,
                ("team", Roles.TeamSchema),
                ("named", NamedTables)
            ),
            new(
                // A view reads its tables with its owner's rights, past row-level security.
                "a view, a materialised view or a foreign table",
                """
                select n.nspname || '.' || c.relname
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                where c.relkind in ('v', 'm', 'f')
                    and n.nspname !~ '^pg_' and n.nspname <> 'information_schema'
                order by 1
                """
            ),
            new(
                "a function that is not on the list",
                """
                select format('%s.%s(%s)%s', n.nspname, p.proname, pg_get_function_identity_arguments(p.oid),
                    case when p.prosecdef then ', which runs with its owner''s rights' else '' end)
                from pg_proc p
                join pg_namespace n on n.oid = p.pronamespace
                where n.nspname !~ '^pg_' and n.nspname <> 'information_schema'
                order by 1
                """
            ),
        ];
    }

    /// <summary>Everything the test refuses in the database as the transaction sees it.</summary>
    /// <param name="logins">The environment's logins.</param>
    /// <param name="admin">The role the setup login works as.</param>
    /// <returns>The findings, each beginning with its clause; empty when the test passes.</returns>
    public static async Task<List<string>> FindingsAsync(
        NpgsqlConnection connection,
        Logins logins,
        string admin,
        CancellationToken cancel
    )
    {
        var findings = new List<string>();

        // The roles, the memberships, the logins' limits and stored settings, who may connect:
        // each is a rule of the roles script, and a rule that holds asks for nothing.
        foreach (var rule in Roles.Script(logins, admin))
        {
            foreach (var statement in await Script.Texts(connection, rule.Query, cancel, rule.Parameters))
            {
                findings.Add($"the roles are not as the roles script says (\"{rule.What}\" asks for: {statement})");
            }
        }

        foreach (var check in Checks(logins, admin))
        {
            foreach (var found in await Script.Texts(connection, check.Query, cancel, check.Parameters))
            {
                findings.Add($"{check.What}: {found}");
            }
        }

        return findings;
    }
}
