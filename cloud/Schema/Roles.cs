using InfernoCloud.Data;

namespace InfernoCloud.Schema;

/// <summary>
/// The database logins of an environment (#434 B4). Each is a service account that Cloud SQL
/// knows as a database user (OpenTofu makes them); none has a password. The support reader's
/// login is not among them: it is a person's, made by hand and named by no environment
/// (<see cref="Roles.Reader"/>).
/// </summary>
/// <param name="Setup">The login of the <c>guard</c> step, which runs the roles script and nothing else.</param>
/// <param name="Migrator">The login of the <c>migrate</c> step.</param>
/// <param name="Server">The web server's login.</param>
/// <param name="SignIn">The sign-in service's login.</param>
/// <param name="Jobs">The job runner's login (#434 B8).</param>
/// <param name="Master">The master tool's login (#434 B9; slice 8).</param>
public sealed record Logins(string Setup, string Migrator, string Server, string SignIn, string Jobs, string Master)
{
    /// <summary>Every login that is not the setup login.</summary>
    public string[] Others => [Migrator, Server, SignIn, Jobs, Master];

    /// <summary>Every login.</summary>
    public string[] All => [Setup, Migrator, Server, SignIn, Jobs, Master];
}

/// <summary>
/// The roles script (#443 K10.1; #433, ruling 73): the roles, who may take each, the schemas and
/// whose they are, the logins' limits and stored settings, and who may connect. It is the one place a role, a
/// membership or a schema is written, and the <c>guard</c> step holds the database to it at every
/// deploy (<see cref="Guard"/>).
/// </summary>
/// <remarks>
/// <para>
/// A rule changes only what differs, so a run that finds everything in place changes nothing and
/// takes no lock.
/// </para>
/// <para>
/// A login reaches nothing by itself: what it may do belongs to a role that cannot sign in, which
/// the login takes inside a transaction and never inherits. Every grant to those roles is the
/// policy script's (<see cref="Policies"/>).
/// </para>
/// </remarks>
public static class Roles
{
    /// <summary>The role that owns the tables. The migrator's login takes it inside a transaction.</summary>
    public const string Migrator = "migrator";

    /// <summary>
    /// The role that owns the guard's functions, which run with its rights. Nobody signs in as
    /// it; the migrator's login takes it to write them.
    /// </summary>
    public const string GuardOwner = "guard_owner";

    /// <summary>The role of a request the guard has admitted to a team. The web server's login takes it.</summary>
    public const string Team = "team_role";

    /// <summary>The role of the sign-in service: the one writer of accounts and of what a way in rests on.</summary>
    public const string SignIn = "signin_role";

    /// <summary>
    /// The role of the support reader (#434 B9): it reads one team's rows at a time, after an
    /// entry the guard records, and writes nothing. The reader's login takes it.
    /// </summary>
    public const string Support = "support_role";

    /// <summary>
    /// The role of the job runner (#434 B8): it deletes what has expired or been used in the
    /// account tables, past its age, and reads of them only the columns that say so: no hash,
    /// address or owner of a row. It clears the address of an invitation closed over 25 hours ago,
    /// the only invitations it sees, and reads the registry's ids to go through the teams. The
    /// runner's login takes it.
    /// </summary>
    public const string System = "system_role";

    /// <summary>
    /// The role of the master tool (#434 B9; slice 8): the operator's own accounts, keys, ceremonies
    /// and sessions, and the registry of teams to read. The master tool's login takes it, in the
    /// service and in its master-enrol command.
    /// </summary>
    public const string Master = "master_role";

    /// <summary>Every role of ours. None can sign in.</summary>
    public static readonly string[] All = [Migrator, GuardOwner, Team, SignIn, Support, System, Master];

    /// <summary>The roles that own something, which the setup's role must be able to become.</summary>
    public static readonly string[] Owners = [Migrator, GuardOwner];

    /// <summary>The schema of what belongs to the operator of the service; the version table is in it.</summary>
    public const string OperatorSchema = "operator";

    /// <summary>The schema of the users' accounts, which belong to no team.</summary>
    public const string AccountSchema = "account";

    /// <summary>The schema of the team tables: every table in it has a team and row-level security.</summary>
    public const string TeamSchema = "team";

    /// <summary>The schema of the guard's functions.</summary>
    public const string GuardSchema = "guard";

    /// <summary>The schema of the guard step's own record, made by <see cref="Guard"/> as the setup's role.</summary>
    public const string SetupSchema = "setup";

    /// <summary>Each schema of ours with the role it belongs to.</summary>
    public static readonly (string Schema, string Owner)[] Schemas =
    [
        (OperatorSchema, Migrator),
        (AccountSchema, Migrator),
        (TeamSchema, Migrator),
        (GuardSchema, GuardOwner),
    ];

    /// <summary>Which login may take which role. Nothing else holds a role of ours.</summary>
    public static (string Role, string Login)[] Held(Logins logins) =>
        [
            (Migrator, logins.Migrator),
            (GuardOwner, logins.Migrator),
            (Team, logins.Server),
            (SignIn, logins.SignIn),
            (System, logins.Jobs),
            (Master, logins.Master),
        ];

    /// <summary>
    /// Each login's connection limit (<see cref="ConnectionBudget"/>), by login: one for every login
    /// there is (<see cref="Logins.All"/>), which a test holds.
    /// </summary>
    public static (string Login, int Connections)[] Limits(Logins logins) =>
        [
            (logins.Setup, ConnectionBudget.Step),
            (logins.Migrator, ConnectionBudget.Step),
            (logins.Server, ConnectionBudget.ServiceLogin),
            (logins.SignIn, ConnectionBudget.ServiceLogin),
            (logins.Jobs, ConnectionBudget.Job),
            (logins.Master, ConnectionBudget.MasterLogin),
        ];

    /// <summary>
    /// The settings each login has stored on it, as PostgreSQL keeps them (<c>name=value</c>), in
    /// every database: the job runner's timeouts (#650), so that a runner that hangs, or holds a
    /// transaction open, lets go of the rows it locked. Every other login, a person's among them,
    /// has none. They are its sessions' defaults, which a session of it may still change for
    /// itself: they bound an accident, not whoever holds the login.
    /// </summary>
    public static (string Login, string Name, string Value)[] Settings(Logins logins) =>
        [
            (logins.Jobs, "idle_in_transaction_session_timeout", "10s"),
            (logins.Jobs, "statement_timeout", "30s"),
        ];

    /// <summary>
    /// The logins of people: those Cloud SQL's API puts in <see cref="Catalog.PersonLogins"/>
    /// when a Google account is made a database user, which no environment names. Each is held to
    /// what holds every other login. None of ours counts, whatever role a hand put it in. A query
    /// of one column, <c>login</c>, with the parameters <see cref="ReaderParameters"/>.
    /// </summary>
    internal const string PersonLogins = """
        select distinct m.rolname as login
        from pg_auth_members am
        join pg_roles k on k.oid = am.roleid
        join pg_roles m on m.oid = am.member
        where k.rolname = @people and m.rolcanlogin and m.rolname <> all (@ours)
            and not exists (
                select from pg_auth_members s
                join pg_roles i on i.oid = s.roleid
                where s.member = m.oid and i.rolname = @instance
            )
        """;

    /// <summary>
    /// The support reader's login (#434 B9): the one person's login, where Cloud SQL's role for
    /// them has exactly one member and it is that login. Every rule that gives the reader
    /// anything reads it here, so that with two nothing is given to either: the guard commits
    /// before the catalog test refuses them. A query of one column, <c>login</c>.
    /// </summary>
    internal const string Reader = $"""
        select p.login
        from ({PersonLogins}) p
        where (
            select count(distinct am.member)
            from pg_auth_members am
            join pg_roles k on k.oid = am.roleid
            where k.rolname = @people
        ) = 1
        """;

    /// <summary>
    /// The parameters of <see cref="PersonLogins"/> and <see cref="Reader"/>. Nothing in them
    /// names the reader, so that its login coming or going does not change a script's hash.
    /// </summary>
    internal static (string Name, object Value)[] ReaderParameters(Logins logins, string admin) =>
        [
            ("people", Catalog.PersonLogins),
            ("instance", Catalog.InstanceLogins),
            ("ours", (string[])[.. All, .. logins.All, admin]),
        ];

    /// <summary>The rules, in the order they are put right.</summary>
    /// <param name="logins">The environment's logins.</param>
    /// <param name="admin">
    /// The role the setup login works as: Cloud SQL's <c>cloudsqlsuperuser</c>, which can make
    /// roles and is not a superuser. A role belongs to whoever made it, so everything is made as
    /// this one role and not as the login.
    /// </param>
    public static IReadOnlyList<Rule> Script(Logins logins, string admin)
    {
        var held = Held(logins);
        (string, object) heldRoles = ("held", held.Select(pair => pair.Role).ToArray());
        (string, object) holders = ("holders", held.Select(pair => pair.Login).ToArray());
        (string, object) support = ("support", Support);
        var reader = ReaderParameters(logins, admin);
        return
        [
            new(
                "each role exists",
                """
                select format('create role %I nologin noinherit', want.role)
                from unnest(@roles) with ordinality as want (role, position)
                where not exists (select from pg_roles r where r.rolname = want.role)
                order by want.position
                """,
                ("roles", All)
            ),
            new(
                "no role of ours can sign in or has an attribute of its own",
                """
                select format('alter role %I ', r.rolname) || string_agg(wrong.fix, ' ')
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
                where r.rolname = any (@roles) and wrong.found
                group by r.rolname
                order by r.rolname
                """,
                ("roles", All)
            ),
            new(
                // The setup's role made each role and so holds it, with the right to give it and
                // no more; the roles that own something it can also become (the next rule).
                "nobody holds a role of ours but its login and the setup's role, each in its one way",
                $"""
                select format('revoke %I from %I granted by %I', r.rolname, m.rolname, g.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                join pg_roles g on g.oid = am.grantor
                where r.rolname = any (@roles)
                    and not (
                        am.set_option and not am.inherit_option and not am.admin_option
                        and exists (
                            select from unnest(@held, @holders) as want (role, login)
                            where want.role = r.rolname and want.login = m.rolname
                            union all
                            select from ({Reader}) reader
                            where r.rolname = @support and reader.login = m.rolname
                        )
                    )
                    and not (
                        m.rolname = @admin and not am.inherit_option
                        and (not am.set_option or r.rolname = any (@owners))
                    )
                order by r.rolname, m.rolname, g.rolname
                """,
                [("roles", All), heldRoles, holders, ("admin", admin), ("owners", Owners), support, .. reader]
            ),
            new(
                // To give a schema to a role, and to put a thing of its back, the setup's role
                // must be able to become it. That is the cost of a login that makes roles: it is
                // the root of what it makes, and one job uses it.
                "the setup's role can become the roles that own something",
                """
                select format('grant %I to %I with set true, inherit false', want.role, @admin)
                from unnest(@owners) with ordinality as want (role, position)
                where not exists (
                    select from pg_auth_members am
                    join pg_roles r on r.oid = am.roleid
                    join pg_roles m on m.oid = am.member
                    where r.rolname = want.role and m.rolname = @admin and am.set_option
                )
                order by want.position
                """,
                ("admin", admin),
                ("owners", Owners)
            ),
            new(
                // The reader's login too, where there is exactly one.
                "each login can become its role, and inherits nothing from it",
                $"""
                select format('grant %I to %I with set true, inherit false, admin false', want.role, want.login)
                from (
                    select held.role, held.login, held.position
                    from unnest(@held, @holders) with ordinality as held (role, login, position)
                    union all
                    select @support, reader.login, 0 from ({Reader}) reader
                ) want
                where not exists (
                    select from pg_auth_members am
                    join pg_roles r on r.oid = am.roleid
                    join pg_roles m on m.oid = am.member
                    where r.rolname = want.role and m.rolname = want.login and am.set_option
                )
                order by want.position = 0, want.position
                """,
                [heldRoles, holders, support, .. reader]
            ),
            new(
                "each schema exists and is its role's",
                """
                select format('create schema %I authorization %I', want.schema, want.owner)
                from unnest(@schemas, @owners) with ordinality as want (schema, owner, position)
                where not exists (select from pg_namespace n where n.nspname = want.schema)
                union all
                select format('alter schema %I owner to %I', want.schema, want.owner)
                from unnest(@schemas, @owners) with ordinality as want (schema, owner, position)
                join pg_namespace n on n.nspname = want.schema
                join pg_roles o on o.oid = n.nspowner
                where o.rolname <> want.owner
                order by 1
                """,
                ("schemas", Schemas.Select(schema => schema.Schema).ToArray()),
                ("owners", Schemas.Select(schema => schema.Owner).ToArray())
            ),
            new(
                // PostgreSQL gives every role the use of the schema "public". Nothing of ours is
                // in it and no login is to find anything there.
                "nobody uses the schema public without being named",
                """
                select 'revoke all on schema public from public'
                from pg_namespace n
                where n.nspname = 'public'
                    and exists (
                        select from aclexplode(coalesce(n.nspacl, acldefault('n', n.nspowner))) a where a.grantee = 0
                    )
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
                // A person's login (the support reader's) connects through Cloud SQL's role for
                // people, which it is in with what that role holds inherited, by Cloud SQL's own
                // grant (a login's "noinherit" is only the default for later grants). So it holds
                // no right of its own, and Cloud SQL can drop it. With no such role, nothing.
                "each login may connect to the database",
                """
                select format('grant connect on database %I to %I', d.datname, r.rolname)
                from pg_database d, pg_roles r
                where d.datname = current_database()
                    and (r.rolname = any (@logins) or r.rolname = @people)
                    and not exists (
                        select from aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a
                        where a.grantee = r.oid and a.privilege_type = 'CONNECT'
                    )
                order by r.rolname
                """,
                [("logins", logins.All), ("people", Catalog.PersonLogins)]
            ),
            new(
                // What a person's login may do comes to it through Cloud SQL's role for people and
                // the support role. A right given to it by name would also keep Cloud SQL from
                // dropping it: PostgreSQL drops no role that holds one.
                "no person's login holds a right on the database by name",
                $"""
                select format('revoke all on database %I from %I', d.datname, person.login)
                from pg_database d
                cross join ({PersonLogins}) person
                join pg_roles r on r.rolname = person.login
                where d.datname = current_database()
                    and exists (
                        select from aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a where a.grantee = r.oid
                    )
                order by person.login
                """,
                reader
            ),
            new(
                // The setup login's too. PostgreSQL itself lets no role but a superuser change a
                // member of the role it works as; Cloud SQL lets its admin role's members change
                // any login (asked of staging's instance on 2026-12-10).
                "each login has its connection limit",
                $"""
                select format('alter role %I connection limit %s', r.rolname, want.connections)
                from (
                    select named.login, named.connections from unnest(@logins, @limits) as named (login, connections)
                    union all
                    select person.login, @person_limit from ({PersonLogins}) person
                ) want
                join pg_roles r on r.rolname = want.login
                where r.rolconnlimit <> want.connections
                order by r.rolname
                """,
                [
                    ("logins", Limits(logins).Select(limit => limit.Login).ToArray()),
                    ("limits", Limits(logins).Select(limit => limit.Connections).ToArray()),
                    ("person_limit", ConnectionBudget.SupportReader),
                    .. reader,
                ]
            ),
            new(
                // What a login may do belongs to its role, taken inside a transaction: nothing
                // comes to it by being a member. Every grant of ours says so itself; this makes
                // it the default for any other. The setup login is left as Cloud SQL made it: it
                // is a member of the setup's role by Cloud SQL's own grant.
                "no login but the setup's inherits from a role it is given",
                $"""
                select format('alter role %I noinherit', r.rolname)
                from pg_roles r
                where (r.rolname = any (@logins) or r.rolname in (select person.login from ({PersonLogins}) person))
                    and r.rolinherit
                order by r.rolname
                """,
                [("logins", logins.Others), .. reader]
            ),
            new(
                // Settings (Settings) are stored for every database, and none for one database
                // alone. Where a login's stored ones differ from its list in any way, all are reset
                // and the listed ones set again: a setting's name is never written into a
                // statement from what was found.
                "each login has exactly its listed settings",
                $"""
                with login as (
                    select r.oid, r.rolname from pg_roles r
                    where r.rolname = any (@logins) or r.rolname in (select person.login from ({PersonLogins}) person)
                ),
                want as (
                    select listed.login, listed.name, listed.value
                    from unnest(@setting_logins, @setting_names, @setting_values) as listed (login, name, value)
                ),
                differs as (
                    select l.rolname,
                        exists (select from pg_db_role_setting s where s.setrole = l.oid and s.setdatabase = 0) as stored
                    from login l
                    where array(
                        select stored.setting
                        from pg_db_role_setting s, unnest(s.setconfig) as stored (setting)
                        where s.setrole = l.oid and s.setdatabase = 0
                        order by stored.setting
                    ) is distinct from array(
                        select w.name || '=' || w.value from want w where w.login = l.rolname order by w.name || '=' || w.value
                    )
                )
                select fix from (
                    select l.rolname, 0 as step, d.datname as name, format('alter role %I in database %I reset all', l.rolname, d.datname) as fix
                    from pg_db_role_setting s
                    join login l on l.oid = s.setrole
                    join pg_database d on d.oid = s.setdatabase
                    union all
                    select x.rolname, 1, '', format('alter role %I reset all', x.rolname)
                    from differs x
                    where x.stored
                    union all
                    select x.rolname, 2, w.name, format('alter role %I set %I = %L', x.rolname, w.name, w.value)
                    from differs x
                    join want w on w.login = x.rolname
                ) fixes
                order by rolname, step, name
                """,
                [
                    ("logins", logins.All),
                    ("setting_logins", Settings(logins).Select(setting => setting.Login).ToArray()),
                    ("setting_names", Settings(logins).Select(setting => setting.Name).ToArray()),
                    ("setting_values", Settings(logins).Select(setting => setting.Value).ToArray()),
                    .. reader,
                ]
            ),
            new(
                "no login but the setup's can make a role or a database, or pass row-level security",
                $"""
                select format('alter role %I ', r.rolname) || string_agg(wrong.fix, ' ')
                from pg_roles r,
                    lateral (values
                        (r.rolcreaterole, 'nocreaterole'),
                        (r.rolcreatedb, 'nocreatedb'),
                        (r.rolsuper, 'nosuperuser'),
                        (r.rolreplication, 'noreplication'),
                        (r.rolbypassrls, 'nobypassrls')
                    ) as wrong (found, fix)
                where (r.rolname = any (@logins) or r.rolname in (select person.login from ({PersonLogins}) person))
                    and wrong.found
                group by r.rolname
                order by r.rolname
                """,
                [("logins", logins.Others), .. reader]
            ),
            new(
                "no login but the setup's holds the setup's role",
                $"""
                select format('revoke %I from %I granted by %I', r.rolname, m.rolname, g.rolname)
                from pg_auth_members am
                join pg_roles r on r.oid = am.roleid
                join pg_roles m on m.oid = am.member
                join pg_roles g on g.oid = am.grantor
                where r.rolname = @admin
                    and (m.rolname = any (@logins) or m.rolname in (select person.login from ({PersonLogins}) person))
                order by m.rolname, g.rolname
                """,
                [("admin", admin), ("logins", logins.Others), .. reader]
            ),
        ];
    }

    /// <summary>What tells one version of the script from another (<see cref="Schema.Script.Hash"/>).</summary>
    public static string Hash(IReadOnlyList<Rule> script) => Schema.Script.Hash(script);
}
