using Npgsql;

namespace InfernoCloud.Schema;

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
/// The roles as the roles script says, no role or membership beside them, the schemas and who may
/// use them, the table list and the tables' owners, no view, the functions and who may run them,
/// the rights on tables, the policies, triggers and rules, and the team tables' own rules: their
/// team, their keys, and the anchor row they hang from.
/// </para>
/// </remarks>
public static class Catalog
{
    public static readonly string[] NamedTables =
    [
        $"{Roles.AccountSchema}.user_account",
        $"{Roles.AccountSchema}.sign_in",
        $"{Roles.AccountSchema}.sign_in_use",
        $"{Roles.AccountSchema}.credential",
        $"{Roles.AccountSchema}.webauthn_ceremony",
        $"{Roles.AccountSchema}.page_pass",
        $"{Roles.AccountSchema}.auth_code",
        $"{Roles.AccountSchema}.user_security_event",
        $"{Roles.AccountSchema}.recovery",
        $"{Roles.AccountSchema}.address_change",
        $"{Roles.OperatorSchema}.team",
        $"{Roles.OperatorSchema}.support_entry",
        $"{Roles.OperatorSchema}.support_person",
        $"{Roles.OperatorSchema}.operator_account",
        $"{Roles.OperatorSchema}.operator_credential",
        $"{Roles.OperatorSchema}.operator_enrolment",
        $"{Roles.OperatorSchema}.operator_session",
        $"{Roles.OperatorSchema}.operator_ceremony",
        $"{Roles.OperatorSchema}.operator_action",
        $"{Roles.OperatorSchema}.operator_action_address",
        $"{Roles.OperatorSchema}.raw_scan",
        $"{Roles.OperatorSchema}.security_ledger",
        Migrator.VersionTable,
        Migrator.PolicyTable,
        $"{Roles.SetupSchema}.script",
    ];

    public const string Anchor = "team";

    private const string Ours = "n.nspname !~ '^pg_' and n.nspname <> 'information_schema'";

    private const string TeamTables = """
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = @team and c.relkind in ('r', 'p')
        """;

    public const string InstanceLogins = "cloudsqliamserviceaccount";

    public const string PersonLogins = "cloudsqliamuser";

    private static readonly (Function Function, string Role)[] MayRun =
    [
        .. Function.All.SelectMany(function => function.MayRun.Select(role => (function, role))),
    ];

    public static IReadOnlyList<Check> Checks(Logins logins, string admin)
    {
        (string Schema, string Owner)[] schemas = [.. Roles.Schemas, (Roles.SetupSchema, admin)];
        (string Role, string Login)[] held = [.. Roles.Held(logins), (admin, logins.Setup)];
        return
        [
            new(
                "a role that is not ours, a login of ours or the instance's own",
                """
                select quote_ident(r.rolname) || case when r.rolcanlogin then ', which can sign in' else '' end
                from pg_roles r
                where r.rolname !~ '^(pg_|cloudsql)' and r.rolname <> 'postgres' and r.oid <> 10
                    and r.rolname <> all (@known)
                    and not (
                        r.rolcanlogin
                        and exists (
                            select from pg_auth_members am
                            join pg_roles k on k.oid = am.roleid
                            where am.member = r.oid and k.rolname = @people
                        )
                    )
                order by 1
                """,
                ("known", (string[])[.. Roles.All, .. logins.All, admin]),
                ("people", PersonLogins)
            ),
            new(
                $"a role in {PersonLogins} that is not the support reader's one login",
                $"""
                with members as (
                    select distinct am.member
                    from pg_auth_members am
                    join pg_roles k on k.oid = am.roleid
                    where k.rolname = @people
                )
                select quote_ident(m.rolname)
                    || case
                        when not m.rolcanlogin then ', which cannot sign in'
                        when m.rolname not in (select person.login from ({Roles.PersonLogins}) person)
                            then ', which is a login of ours or a service account''s'
                        else format(', one of %s', (select count(*) from members))
                    end
                from members
                join pg_roles m on m.oid = members.member
                where m.rolname not in (select reader.login from ({Roles.Reader}) reader)
                order by 1
                """,
                Roles.ReaderParameters(logins, admin)
            ),
            new(
                // What a person's login may do is the support role's, taken inside a
                // transaction; anything else it held it would hold by itself, or inherit.
                $"a role a person's login holds beside {PersonLogins} and {Roles.Support}",
                $"""
                select distinct format('%I holds %I', person.login, r.rolname)
                from ({Roles.PersonLogins}) person
                join pg_roles m on m.rolname = person.login
                join pg_auth_members am on am.member = m.oid
                join pg_roles r on r.oid = am.roleid
                where r.rolname not in (@people, @support)
                order by 1
                """,
                [.. Roles.ReaderParameters(logins, admin), ("support", Roles.Support)]
            ),
            new(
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
                // Who may connect, by name: the database's owner (Cloud SQL's admin role), each
                // login of ours, and Cloud SQL's role for people, through which the support
                // reader's login connects with no right of its own. Nothing else, and nothing but
                // connecting.
                "a right on the database that is not on the list",
                """
                select format('%s to %s%s', a.privilege_type, coalesce(quote_ident(g.rolname), 'everyone'),
                    case when a.is_grantable then ', with the right to give it' else '' end)
                from pg_database d
                cross join lateral aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a
                left join pg_roles g on g.oid = a.grantee
                where d.datname = current_database()
                    and a.grantee <> d.datdba
                    -- Everyone (grantee 0) is no role: never on the list.
                    and not (a.privilege_type = 'CONNECT' and not a.is_grantable and coalesce(g.rolname = any (@connect), false))
                order by 1
                """,
                ("connect", (string[])[.. logins.All, PersonLogins])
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
                // A table's owner can switch its row-level security off and give its rows to
                // anyone. Every table is its schema's owner's, which is the role the policy
                // script writes each thing as.
                "a table that is not its schema's owner's",
                $"""
                select format('%s.%s of %s', n.nspname, c.relname, o.rolname)
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                join pg_roles o on o.oid = c.relowner
                where {Ours} and c.relkind in ('r', 'p') and c.relowner <> n.nspowner
                order by 1
                """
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
                // By name, arguments, owner and whose rights it runs with; its body is the
                // policy script's to hold, which puts a changed one back and says so.
                "a function that is not on the list, or not as listed",
                $"""
                select format('%s.%s(%s) of %s%s', n.nspname, p.proname, pg_get_function_arguments(p.oid), o.rolname,
                    case when p.prosecdef then ', which runs with its owner''s rights' else '' end)
                from pg_proc p
                join pg_namespace n on n.oid = p.pronamespace
                join pg_roles o on o.oid = p.proowner
                where {Ours}
                    and not exists (
                        select from unnest(@schemas, @names, @arguments, @owners, @definers)
                            as want (schema, name, arguments, owner, definer)
                        where want.schema = n.nspname and want.name = p.proname
                            and want.arguments = pg_get_function_arguments(p.oid)
                            and want.owner = o.rolname and want.definer = p.prosecdef
                    )
                order by 1
                """,
                ("schemas", Function.All.Select(function => function.Schema).ToArray()),
                ("names", Function.All.Select(function => function.Name).ToArray()),
                ("arguments", Function.All.Select(function => function.Arguments).ToArray()),
                ("owners", Function.All.Select(function => function.Owner).ToArray()),
                ("definers", Function.All.Select(function => function.Definer).ToArray())
            ),
            new(
                "a right to run a function that is not on the list",
                $"""
                select format('%s.%s(%s) to %s%s', n.nspname, p.proname, pg_get_function_arguments(p.oid),
                    coalesce(quote_ident(g.rolname), 'everyone'),
                    case when a.is_grantable then ', with the right to give it' else '' end)
                from pg_proc p
                join pg_namespace n on n.oid = p.pronamespace
                cross join lateral aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                left join pg_roles g on g.oid = a.grantee
                where {Ours}
                    and a.grantee <> p.proowner
                    and not (
                        not a.is_grantable
                        and exists (
                            select from unnest(@schemas, @names, @arguments, @roles) as want (schema, name, arguments, role)
                            where want.schema = n.nspname and want.name = p.proname
                                and want.arguments = pg_get_function_arguments(p.oid) and want.role = g.rolname
                        )
                    )
                order by 1
                """,
                ("schemas", MayRun.Select(may => may.Function.Schema).ToArray()),
                ("names", MayRun.Select(may => may.Function.Name).ToArray()),
                ("arguments", MayRun.Select(may => may.Function.Arguments).ToArray()),
                ("roles", MayRun.Select(may => may.Role).ToArray())
            ),
            new(
                // The one default of ours: a function its owner makes can be run by nobody
                // until it says who (the policy script). Any other gives a later thing away
                // before a list has seen it.
                "a default right that is not ours",
                """
                select format('for what %s makes%s, on %s: %s', o.rolname, coalesce(' in ' || n.nspname, ''),
                    d.defaclobjtype, d.defaclacl::text)
                from pg_default_acl d
                join pg_roles o on o.oid = d.defaclrole
                left join pg_namespace n on n.oid = d.defaclnamespace
                where not (
                    o.rolname = any (@owners) and d.defaclnamespace = 0 and d.defaclobjtype = 'f'
                    and not exists (select from aclexplode(d.defaclacl) a where a.grantee <> d.defaclrole)
                )
                order by 1
                """,
                ("owners", Roles.Owners)
            ),
            new(
                $"a role held by {PersonLogins}, which the support reader's login is in",
                """
                select quote_ident(r.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                where m.rolname = @people
                order by 1
                """,
                ("people", PersonLogins)
            ),
            new(
                $"a role held by {InstanceLogins}, which every login is in",
                """
                select quote_ident(r.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                where m.rolname = @instance
                order by 1
                """,
                ("instance", InstanceLogins)
            ),
            new(
                "a right on a table that is not on the list",
                $"""
                with held as (
                    select n.nspname, c.relname, null::name as attname, a.grantee, a.privilege_type, a.is_grantable
                    from pg_class c
                    join pg_namespace n on n.oid = c.relnamespace
                    cross join lateral aclexplode(c.relacl) a
                    where {Ours} and c.relkind in ('r', 'p') and a.grantee <> c.relowner
                    union all
                    select n.nspname, c.relname, t.attname, a.grantee, a.privilege_type, a.is_grantable
                    from pg_class c
                    join pg_namespace n on n.oid = c.relnamespace
                    join pg_attribute t on t.attrelid = c.oid and t.attnum > 0 and not t.attisdropped
                    cross join lateral aclexplode(t.attacl) a
                    where {Ours} and c.relkind in ('r', 'p')
                )
                select format('%s%s on %s.%s to %s%s', held.privilege_type, coalesce(' (' || held.attname || ')', ''),
                    held.nspname, held.relname, coalesce(quote_ident(g.rolname), 'everyone'),
                    case when held.is_grantable then ', with the right to give it' else '' end)
                from held
                left join pg_roles g on g.oid = held.grantee
                where held.is_grantable
                    or not exists (
                        select from unnest(@schemas, @tables, @roles, @privileges, @columns, @with_tables)
                            as want (schema, tbl, role, privilege, cols, with_table)
                        where want.schema = held.nspname and want.role = g.rolname
                            and (want.with_table = '' or exists (select from pg_class required join pg_namespace ns on ns.oid = required.relnamespace where ns.nspname || '.' || required.relname = want.with_table))
                            and upper(want.privilege) = held.privilege_type
                            and {Policies.GrantIsOn}
                            and ((held.attname is null and want.cols is null) or {Policies.ColumnIsIn})
                    )
                order by 1
                """,
                ("team", Roles.TeamSchema),
                ("unwritten", Policies.Unwritten),
                ("withheld", Policies.Withheld),
                ("schemas", Policies.TableGrants.Select(grant => grant.Schema).ToArray()),
                ("tables", Policies.TableGrants.Select(grant => grant.Table).ToArray()),
                ("roles", Policies.TableGrants.Select(grant => grant.Role).ToArray()),
                ("privileges", Policies.TableGrants.Select(grant => grant.Privilege).ToArray()),
                ("columns", Policies.TableGrants.Select(grant => grant.Columns).ToArray()),
                ("with_tables", Policies.TableGrants.Select(grant => grant.WithTable ?? "").ToArray())
            ),
            new(
                "a token's hash in a team table that the web server's or the support reader's role may read",
                """
                select format('%s.%s (%s) to %s', n.nspname, c.relname, a.attname, r.rolname)
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
                join pg_roles r on r.rolname = any (@roles)
                where n.nspname = @team and c.relkind in ('r', 'p') and a.attname ~ '_hash$'
                    and has_column_privilege(r.oid, c.oid, a.attnum, 'SELECT')
                order by 1
                """,
                ("team", Roles.TeamSchema),
                ("roles", (string[])[Roles.Team, Roles.Support])
            ),
            new(
                "a policy that is not on the list",
                """
                select format('%I on %s.%s', p.polname, n.nspname, c.relname)
                from pg_policy p
                join pg_class c on c.oid = p.polrelid
                join pg_namespace n on n.oid = c.relnamespace
                where not exists (
                    select from unnest(@tables, @names, @with_tables) as want (tbl, name, with_table)
                    where (want.with_table = '' or exists (select from pg_class required join pg_namespace ns on ns.oid = required.relnamespace where ns.nspname || '.' || required.relname = want.with_table)) and n.nspname = @team and want.name = p.polname and (want.tbl = '*' or want.tbl = c.relname)
                )
                order by 1
                """,
                ("team", Roles.TeamSchema),
                ("tables", Policies.TablePolicies.Select(policy => policy.Table).ToArray()),
                ("names", Policies.TablePolicies.Select(policy => policy.Name).ToArray()),
                ("with_tables", Policies.TablePolicies.Select(policy => policy.WithTable ?? "").ToArray())
            ),
            new(
                "a trigger that is not on the list",
                $"""
                select format('%I on %s.%s', t.tgname, n.nspname, c.relname)
                from pg_trigger t
                join pg_class c on c.oid = t.tgrelid
                join pg_namespace n on n.oid = c.relnamespace
                where {Ours} and not t.tgisinternal
                    and not exists (
                        select from unnest(@schemas, @tables, @names) as want (schema, tbl, name)
                        where want.schema = n.nspname and want.tbl = c.relname and want.name = t.tgname
                    )
                order by 1
                """,
                ("schemas", Trigger.All.Select(trigger => trigger.Schema).ToArray()),
                ("tables", Trigger.All.Select(trigger => trigger.Table).ToArray()),
                ("names", Trigger.All.Select(trigger => trigger.Name).ToArray())
            ),
            new(
                "a trigger that is switched off",
                $"""
                select format('%I on %s.%s', t.tgname, n.nspname, c.relname) || coalesce(', for ' || quote_ident(k.conname), '')
                from pg_trigger t
                join pg_class c on c.oid = t.tgrelid
                join pg_namespace n on n.oid = c.relnamespace
                left join pg_constraint k on k.oid = t.tgconstraint
                where {Ours} and t.tgenabled <> 'O'
                order by 1
                """
            ),
            new(
                // A rule rewrites a statement on its table into another, with the owner's rights.
                "a rewrite rule on a table",
                $"""
                select format('%I on %s.%s', w.rulename, n.nspname, c.relname)
                from pg_rewrite w
                join pg_class c on c.oid = w.ev_class
                join pg_namespace n on n.oid = c.relnamespace
                where {Ours} and c.relkind in ('r', 'p')
                order by 1
                """
            ),
            new(
                "a team table without team_id as a uuid that is never null",
                $"""
                select n.nspname || '.' || c.relname
                {TeamTables}
                    and not exists (
                        select from pg_attribute a
                        where a.attrelid = c.oid and a.attname = 'team_id' and a.attnotnull
                            and a.atttypid = 'uuid'::regtype and not a.attisdropped
                    )
                order by 1
                """,
                ("team", Roles.TeamSchema)
            ),
            new(
                "a team table whose primary key is not (team_id, id)",
                $"""
                select n.nspname || '.' || c.relname
                {TeamTables}
                    and not exists (
                        select from pg_constraint k
                        where k.conrelid = c.oid and k.contype = 'p'
                            and (
                                select array_agg(a.attname::text order by u.position)
                                from unnest(k.conkey) with ordinality as u (attnum, position)
                                join pg_attribute a on a.attrelid = c.oid and a.attnum = u.attnum
                            ) = case when c.relname = @anchor then array['team_id'] else array['team_id', 'id'] end
                    )
                order by 1
                """,
                ("team", Roles.TeamSchema),
                ("anchor", Anchor)
            ),
            new(
                "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out",
                $"""
                select format('%I on %s.%s', k.name, n.nspname, c.relname)
                from pg_class c
                join pg_namespace n on n.oid = c.relnamespace
                join pg_attribute a on a.attrelid = c.oid and a.attname = 'team_id'
                cross join lateral (
                    select x.relname::text as name, (i.indkey::int2[])[0:i.indnkeyatts - 1] as columns
                    from pg_index i
                    join pg_class x on x.oid = i.indexrelid
                    where i.indrelid = c.oid and (i.indisunique or i.indisexclusion)
                    union all
                    select f.conname::text, array(
                        select pair.attnum
                        from unnest(f.conkey, f.confkey) as pair (attnum, referenced)
                        join pg_attribute r on r.attrelid = f.confrelid and r.attnum = pair.referenced
                        where r.attname = 'team_id'
                    )
                    from pg_constraint f
                    where f.conrelid = c.oid and f.contype = 'f'
                ) k
                where n.nspname = @team and c.relkind in ('r', 'p') and a.attnum <> all (k.columns)
                order by 1
                """,
                ("team", Roles.TeamSchema)
            ),
            new(
                "a team table whose team_id does not point at the team's anchor row, with cascade",
                $"""
                select n.nspname || '.' || c.relname
                {TeamTables}
                    and c.relname <> @anchor
                    and not exists (
                        select from pg_constraint f
                        join pg_attribute a on a.attrelid = c.oid and a.attname = 'team_id'
                        where f.conrelid = c.oid and f.contype = 'f'
                            and f.conkey = array[a.attnum]
                            and f.confrelid = (
                                select t.oid from pg_class t where t.relnamespace = n.oid and t.relname = @anchor
                            )
                            and f.confdeltype = 'c'
                            and f.conenforced
                    )
                order by 1
                """,
                ("team", Roles.TeamSchema),
                ("anchor", Anchor)
            ),
            new(
                "a foreign key that crosses from one schema to another",
                $"""
                select format('%I on %s.%s to %s', f.conname, n.nspname, c.relname, f.confrelid::regclass)
                from pg_constraint f
                join pg_class c on c.oid = f.conrelid
                join pg_namespace n on n.oid = c.relnamespace
                join pg_class to_ on to_.oid = f.confrelid
                where f.contype = 'f' and {Ours} and to_.relnamespace <> c.relnamespace
                order by 1
                """
            ),
        ];
    }

    public static async Task<List<string>> FindingsAsync(
        NpgsqlConnection connection,
        Logins logins,
        string admin,
        CancellationToken cancel
    )
    {
        var findings = new List<string>();

        foreach (var rule in Roles.Script(logins, admin))
        {
            foreach (var statement in await Script.Texts(connection, rule.Query, cancel, rule.Parameters))
            {
                findings.Add($"the roles are not as the roles script says (\"{rule.What}\" asks for: {statement})");
            }
        }

        // Row-level security on and forced, each policy as written, each listed right given,
        // each function's body: each is a rule of the policy script, which has just run.
        foreach (var rule in Policies.Script())
        {
            foreach (var statement in await Script.Texts(connection, rule.Query, cancel, rule.Parameters))
            {
                findings.Add($"the grants and policies are not as the policy script says (\"{rule.What}\" asks for: {statement})");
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
