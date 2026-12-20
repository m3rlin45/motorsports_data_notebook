using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

/// <summary>
/// The catalog test on a real PostgreSQL 18 (#443 K10.2): a release is not committed onto a
/// database that holds anything on no list. Each fault is planted by hand, as a superuser, after
/// a good deploy; the migration that follows must refuse it by name and change nothing. What a
/// file of the release would make is refused the same way, with the file.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class CatalogTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private async Task SetUp()
    {
        await cluster.ResetAsync(Cancel);
        await using var setup = cluster.As(Logins.Setup);
        Assert.True(await Guard.RunAsync(setup, Logins, TestCluster.Admin, _ => { }, Cancel));
    }

    private async Task<List<string>> Migrate(params MigrationFile[] files)
    {
        var said = new List<string>();
        await using var migrator = cluster.As(Logins.Migrator, TimeSpan.Zero, errorDetail: true);
        await Migrator.RunAsync(migrator, files, Logins, TestCluster.Admin, said.Add, Cancel);
        return said;
    }

    /// <summary>The shipped files, and one more of the tests' own after them.</summary>
    private static MigrationFile[] ShippedAnd(string name, string text)
    {
        var shipped = MigrationFile.Shipped();
        return [.. shipped, new MigrationFile(shipped.Count + 1, name, text)];
    }

    /// <summary>
    /// A release that fails: nothing of it is applied, and the tables its file would have made
    /// are not there.
    /// </summary>
    private async Task<MigrationException> NotCommitted(MigrationFile[] release, params string[] notMade)
    {
        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(release));

        Assert.EndsWith("Nothing is changed.", failure.Message);
        await using var superuser = cluster.AsSuperuser();
        await using var look = await superuser.OpenConnectionAsync(Cancel);
        Assert.Equal(
            (long)MigrationFile.Shipped().Count,
            await look.ScalarAsync<long>($"select count(*) from {Migrator.VersionTable}", Cancel)
        );
        foreach (var table in notMade)
        {
            Assert.False(await look.ScalarAsync<bool>($"select to_regclass('{table}') is not null", Cancel), table);
        }

        return failure;
    }

    /// <summary>A release refused by the catalog test on the finding given, and not committed.</summary>
    private async Task Refused(MigrationFile[] release, string finding, params string[] notMade)
    {
        var failure = await NotCommitted(release, notMade);

        Assert.StartsWith("The catalog test refuses the database as this release leaves it, on ", failure.Message);
        Assert.Contains(finding, failure.Message);
    }

    [Fact]
    public async Task ANewInstanceIsGivenItsGrantsAndPassesAndTheScriptIsRecorded()
    {
        await SetUp();

        var lines = await Migrate();

        // Before the first table: who may use each schema, the functions (whose bodies are not
        // looked into until they run), and who may run them. Nobody else may run one, from the
        // moment it is made, so no right is taken away.
        Assert.Equal(
            [
                "each role that works in a schema of migrator's may use it: grant usage on schema team to team_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to support_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to system_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to system_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to system_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to master_role",
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to team_role",
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to support_role",
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to system_role",
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to migrator",
                "a function migrator makes can be run by nobody until it says who: "
                    + "alter default privileges revoke execute on functions from public",
                "a function guard_owner makes can be run by nobody until it says who: "
                    + "alter default privileges revoke execute on functions from public",
                .. Function.All.Select(function => $"the function {function.Schema}.{function.Name} is as written: {function.Create}"),
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_id() to team_role",
                "each role runs the functions of guard_owner's that name it: grant execute on function "
                    + "guard.enter(hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean) to team_role",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_name() to team_role",
                "each role runs the functions of guard_owner's that name it: grant execute on function "
                    + "guard.support_enter(team uuid, reason text) to support_role",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_team_id() to support_role",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.operator_forget() to system_role",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_forget() to system_role",
                "The policy script made 47 change(s).",
                "The catalog test passed.",
                "The database is at version 0, as the files are.",
            ],
            lines
        );
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            Policies.Hash(Policies.Script()),
            await look.ScalarAsync<string>($"select hash from {Migrator.PolicyTable}", Cancel)
        );

        // And the next deploy finds nothing to write.
        Assert.Equal(
            [
                "The grants and policies are as the policy script says.",
                "The catalog test passed.",
                "The database is at version 0, as the files are.",
            ],
            await Migrate()
        );
    }

    [Fact]
    public async Task TheWebServersRoleIsGivenNothingOnAccountsOrTheOperatorsRecords()
    {
        await SetUp();
        await Migrate();

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "account:false,guard:true,operator:false,public:false,setup:false,team:true",
            await look.ScalarAsync<string>(
                $"""
                select string_agg(nspname || ':' || has_schema_privilege('{Roles.Team}', nspname, 'usage'), ',' order by nspname)
                from pg_namespace where nspname !~ '^pg_' and nspname <> 'information_schema'
                """,
                Cancel
            )
        );
    }

    /// <summary>
    /// A team table that a file makes is given everything by the policy script's second pass,
    /// with no line written for it: what the web server's rights and every policy rest on.
    /// </summary>
    [Fact]
    public async Task ANewTeamTableIsGivenEverythingWithNoLineWrittenForIt()
    {
        await SetUp();

        await Migrate(TestFiles.First);

        await using var look = cluster.AsSuperuser();
        const string Migrators = "migrator_p PERMISSIVE ALL {migrator} using true check true";
        const string Teams =
            "team_p PERMISSIVE ALL {team_role} using (team_id = ( SELECT guard.team_id() AS team_id)) "
            + "check (team_id = ( SELECT guard.team_id() AS team_id))";
        // The support reader's: it reads the team it has entered, and writes nothing.
        const string Support =
            "support_p PERMISSIVE SELECT {support_role} using (team_id = ( SELECT guard.support_team_id() AS support_team_id)) check";
        foreach (
            var (table, policies) in new[]
            {
                // The anchor also has the sign-in service's, which make-team writes.
                (
                    "team",
                    string.Join(
                        '\n',
                        Migrators,
                        "signin_insert PERMISSIVE INSERT {signin_role} using check true",
                        "signin_read PERMISSIVE SELECT {signin_role} using true check",
                        Support,
                        Teams
                    )
                ),
                ("first", $"{Migrators}\n{Support}\n{Teams}"),
            }
        )
        {
            Assert.Equal(
                "t,t",
                await look.ScalarAsync<string>(
                    $"select concat_ws(',', relrowsecurity, relforcerowsecurity) from pg_class where oid = 'team.{table}'::regclass",
                    Cancel
                )
            );
            Assert.Equal(
                policies,
                await look.ScalarAsync<string>(
                    $"""
                    select string_agg(concat_ws(' ', policyname, permissive, cmd, roles::text, 'using', qual, 'check', with_check), E'\n' order by policyname)
                    from pg_policies where schemaname = 'team' and tablename = '{table}'
                    """,
                    Cancel
                )
            );
            // Every column, team_id the first: the planner keeps no team's values.
            Assert.Equal(
                "0",
                await look.ScalarAsync<string>(
                    $"""
                    select string_agg(distinct coalesce(attstattarget::text, 'the default'), ',')
                    from pg_attribute where attrelid = 'team.{table}'::regclass and attnum > 0 and not attisdropped
                    """,
                    Cancel
                )
            );
        }

        // The web server reads the anchor and writes nothing of it; it writes a team's ordinary
        // rows, and never a row's team. The support reader reads every team table and writes
        // none.
        const string Rights = """
            select string_agg(relname || ':' || (
                select string_agg(a.privilege_type, ',' order by a.privilege_type)
                from aclexplode(c.relacl) a where a.grantee = @role::regrole
            ), ';' order by relname desc)
            from pg_class c where c.relnamespace = 'team'::regnamespace and c.relkind = 'r'
            """;
        Assert.Equal("team:SELECT;first:DELETE,INSERT,SELECT", await look.ScalarAsync<string>(Rights, Cancel, ("role", Roles.Team)));
        Assert.Equal("team:SELECT;first:SELECT", await look.ScalarAsync<string>(Rights, Cancel, ("role", Roles.Support)));
        Assert.Equal(
            "id:UPDATE",
            await look.ScalarAsync<string>(
                $"""
                select string_agg(t.attname || ':' || a.privilege_type, ',' order by t.attnum)
                from pg_attribute t cross join lateral aclexplode(t.attacl) a
                where t.attrelid in ('team.first'::regclass, 'team.team'::regclass) and a.grantee in ('{Roles.Team}'::regrole, '{Roles.Support}'::regrole)
                """,
                Cancel
            )
        );
    }

    /// <summary>
    /// What a hand might leave between deploys, each with the finding that names it. Planted as
    /// the server's superuser, so a function planted is the superuser's: one of an owner of ours
    /// in its own schemas is the policy script's to drop (<see cref="PolicyTests"/>).
    /// </summary>
    [Theory]
    // The roles and the logins.
    [InlineData("create role sneaky login", "a role that is not ours, a login of ours or the instance's own: sneaky, which can sign in")]
    [InlineData("create role quiet nologin", "a role that is not ours, a login of ours or the instance's own: quiet")]
    [InlineData(
        "create role cloudsqlreplica nologin bypassrls",
        "a role that is a superuser or passes row-level security: cloudsqlreplica"
    )]
    [InlineData(
        "alter role \"server@example.iam\" bypassrls",
        "the roles are not as the roles script says (\"no login but the setup's can make a role or a database, or pass "
            + "row-level security\" asks for: alter role \"server@example.iam\" nobypassrls)"
    )]
    [InlineData(
        "alter role \"signin@example.iam\" connection limit -1",
        "(\"each login has its connection limit\" asks for: alter role \"signin@example.iam\" connection limit 8)"
    )]
    [InlineData(
        "alter role \"server@example.iam\" set search_path = public",
        "(\"each login has exactly its listed settings\" asks for: alter role \"server@example.iam\" reset all)"
    )]
    [InlineData(
        "grant pg_read_all_data to \"server@example.iam\"",
        "a login that holds a role it is not listed with: \"server@example.iam\" holds pg_read_all_data"
    )]
    [InlineData(
        "grant signin_role to \"server@example.iam\" with set true, inherit false",
        "asks for: revoke signin_role from \"server@example.iam\" granted by"
    )]
    [InlineData("grant pg_monitor to team_role", "a role of ours that is a member of another role: team_role holds pg_monitor")]
    [InlineData(
        "grant pg_read_all_data to cloudsqliamserviceaccount",
        "a role held by cloudsqliamserviceaccount, which every login is in: pg_read_all_data"
    )]
    // The support reader's login (#434 B9): the one login in Cloud SQL's role for people.
    [InlineData(
        "create role \"owner@example.com\" login; grant cloudsqliamuser to \"owner@example.com\"; "
            + "create role \"second@example.com\" login; grant cloudsqliamuser to \"second@example.com\"",
        "a role in cloudsqliamuser that is not the support reader's one login: \"owner@example.com\", one of 2"
    )]
    [InlineData(
        "create role \"owner@example.com\" login; grant cloudsqliamuser to \"owner@example.com\"; "
            + "create role \"second@example.com\" login; grant cloudsqliamuser to \"second@example.com\"",
        "a role in cloudsqliamuser that is not the support reader's one login: \"second@example.com\", one of 2"
    )]
    [InlineData(
        "create role quiet nologin; grant cloudsqliamuser to quiet",
        "a role in cloudsqliamuser that is not the support reader's one login: quiet, which cannot sign in"
    )]
    [InlineData(
        "grant cloudsqliamuser to \"server@example.iam\"",
        "a role in cloudsqliamuser that is not the support reader's one login: \"server@example.iam\", which is a login of ours or a service account's"
    )]
    [InlineData(
        "grant cloudsqliamuser to \"server@example.iam\"",
        "a login that holds a role it is not listed with: \"server@example.iam\" holds cloudsqliamuser"
    )]
    [InlineData(
        "create role \"robot@example.com\" login; grant cloudsqliamuser, cloudsqliamserviceaccount to \"robot@example.com\"",
        "a role in cloudsqliamuser that is not the support reader's one login: \"robot@example.com\", which is a login of ours or a service account's"
    )]
    [InlineData(
        "grant pg_read_all_data to cloudsqliamuser",
        "a role held by cloudsqliamuser, which the support reader's login is in: pg_read_all_data"
    )]
    [InlineData(
        "create role \"owner@example.com\" login; grant cloudsqliamuser, pg_read_all_data to \"owner@example.com\"",
        "a role a person's login holds beside cloudsqliamuser and support_role: \"owner@example.com\" holds pg_read_all_data"
    )]
    [InlineData(
        "create role \"owner@example.com\" login; grant cloudsqliamuser, team_role to \"owner@example.com\"",
        "a role a person's login holds beside cloudsqliamuser and support_role: \"owner@example.com\" holds team_role"
    )]
    // The rights on the database: connecting, for the logins of ours and Cloud SQL's role for
    // people, and nothing else.
    [InlineData(
        $"grant connect on database {TestCluster.Database} to team_role",
        "a right on the database that is not on the list: CONNECT to team_role"
    )]
    [InlineData(
        $"grant temporary on database {TestCluster.Database} to \"server@example.iam\"",
        "a right on the database that is not on the list: TEMPORARY to \"server@example.iam\""
    )]
    [InlineData(
        $"grant connect on database {TestCluster.Database} to \"server@example.iam\" with grant option",
        "a right on the database that is not on the list: CONNECT to \"server@example.iam\", with the right to give it"
    )]
    [InlineData(
        $"grant create on database {TestCluster.Database} to cloudsqliamuser",
        "a right on the database that is not on the list: CREATE to cloudsqliamuser"
    )]
    [InlineData(
        $"grant connect on database {TestCluster.Database} to public",
        "a right on the database that is not on the list: CONNECT to everyone"
    )]
    [InlineData(
        "create role \"owner@example.com\" login; grant cloudsqliamuser to \"owner@example.com\"; "
            + $"grant connect on database {TestCluster.Database} to \"owner@example.com\"",
        "a right on the database that is not on the list: CONNECT to \"owner@example.com\""
    )]
    [InlineData(
        "create role \"owner@example.com\" login; grant cloudsqliamuser to \"owner@example.com\"; "
            + $"grant connect on database {TestCluster.Database} to \"owner@example.com\"",
        "(\"no person's login holds a right on the database by name\" asks for: "
            + $"revoke all on database {TestCluster.Database} from \"owner@example.com\")"
    )]
    // The schemas.
    [InlineData("create schema extra", "a schema that is not one of ours, or not its role's: extra of ")]
    [InlineData("alter schema account owner to guard_owner", "(\"each schema exists and is its role's\" asks for: alter schema account owner to migrator)")]
    [InlineData(
        "grant usage on schema account to team_role",
        "a grant on a schema that is not on the list: USAGE on account to team_role"
    )]
    [InlineData(
        "grant create on schema team to signin_role",
        "a grant on a schema that is not on the list: CREATE on team to signin_role"
    )]
    [InlineData(
        "grant usage on schema team to team_role with grant option",
        "a grant on a schema that is not on the list: USAGE on team to team_role, with the right to give it"
    )]
    [InlineData(
        "grant usage on schema guard to public",
        "a grant on a schema that is not on the list: USAGE on guard to everyone"
    )]
    [InlineData(
        "grant usage on schema public to public",
        "(\"nobody uses the schema public without being named\" asks for: revoke all on schema public from public)"
    )]
    // The tables and the views.
    [InlineData("create table operator.other (id integer)", "a table that is neither in team nor on the table list: operator.other")]
    [InlineData("create table public.loose (id integer)", "a table that is neither in team nor on the table list: public.loose")]
    [InlineData("create table guard.kept (id integer)", "a table that is neither in team nor on the table list: guard.kept")]
    [InlineData("create view team.peek as select 1 as one", "a view, a materialised view or a foreign table: team.peek")]
    [InlineData(
        "create materialized view account.kept as select 1 as one",
        "a view, a materialised view or a foreign table: account.kept"
    )]
    [InlineData("alter table team.person owner to signin_role", "a table that is not its schema's owner's: team.person of signin_role")]
    [InlineData("alter table account.sign_in owner to guard_owner", "a table that is not its schema's owner's: account.sign_in of guard_owner")]
    public Task AnUnlistedRoleSchemaOrRelationKeepsTheReleaseFromBeingCommitted(string planted, string finding) =>
        AThingOnNoListKeepsTheReleaseFromBeingCommitted(planted, finding);

    [Theory]
    // The functions.
    [InlineData(
        "create function guard.open() returns integer language sql security definer as 'select 1'",
        "a function that is not on the list, or not as listed: guard.open() of {superuser}, which runs with its owner's rights"
    )]
    [InlineData(
        "create function public.add(a integer, b integer) returns integer language sql as 'select a + b'",
        "a function that is not on the list, or not as listed: public.add(a integer, b integer) of {superuser}"
    )]
    [InlineData(
        "create function team.helper() returns integer language sql as 'select 1'",
        "a function that is not on the list, or not as listed: team.helper() of {superuser}"
    )]
    [InlineData(
        "create function guard.resolve(hash text) returns uuid language sql as 'select null::uuid'",
        "a function that is not on the list, or not as listed: guard.resolve(hash text) of {superuser}"
    )]
    [InlineData(
        "alter function guard.stamp() owner to current_user",
        "a function that is not on the list, or not as listed: guard.stamp() of {superuser}"
    )]
    [InlineData(
        "alter function guard.resolve(bytea) owner to migrator",
        "a function that is not on the list, or not as listed: guard.resolve(hash bytea, OUT team_id uuid, OUT person_id uuid, "
            + "OUT role text, OUT scoped boolean, OUT fresh boolean, OUT sign_in_id uuid) of migrator, which runs with its owner's rights"
    )]
    [InlineData(
        "grant execute on function guard.resolve(bytea) to team_role",
        "a right to run a function that is not on the list: guard.resolve(hash bytea, OUT team_id uuid, OUT person_id uuid, "
            + "OUT role text, OUT scoped boolean, OUT fresh boolean, OUT sign_in_id uuid) to team_role"
    )]
    [InlineData(
        "grant execute on function guard.touch(uuid) to signin_role",
        "a right to run a function that is not on the list: guard.touch(which uuid) to signin_role"
    )]
    [InlineData(
        "grant execute on function team.membership_audit() to team_role",
        "a right to run a function that is not on the list: team.membership_audit() to team_role"
    )]
    [InlineData(
        "grant execute on function guard.enter(bytea) to team_role with grant option",
        "a right to run a function that is not on the list: guard.enter(hash bytea, OUT person_id uuid, OUT role text, "
            + "OUT scoped boolean, OUT fresh boolean) to team_role, with the right to give it"
    )]
    [InlineData(
        // A right to everyone that the owner did not give is not the owner's to take back.
        "grant execute on function guard.resolve(bytea) to team_role with grant option; "
            + "set role team_role; grant execute on function guard.resolve(bytea) to public; reset role",
        "a right to run a function that is not on the list: guard.resolve(hash bytea, OUT team_id uuid, OUT person_id uuid, "
            + "OUT role text, OUT scoped boolean, OUT fresh boolean, OUT sign_in_id uuid) to everyone"
    )]
    [InlineData(
        "alter default privileges for role migrator in schema team grant select on tables to team_role",
        "a default right that is not ours: for what migrator makes in team, on r: {team_role=r/migrator}"
    )]
    [InlineData(
        "alter default privileges for role guard_owner grant execute on functions to team_role",
        "a default right that is not ours: for what guard_owner makes, on f: {guard_owner=X/guard_owner,team_role=X/guard_owner}"
    )]
    [InlineData(
        "alter default privileges for role signin_role grant select on tables to team_role",
        "a default right that is not ours: for what signin_role makes, on r: {team_role=r/signin_role,signin_role=arwdDxtm/signin_role}"
    )]
    // The rights on tables.
    [InlineData("grant select on account.sign_in to team_role", "a right on a table that is not on the list: SELECT on account.sign_in to team_role")]
    [InlineData("grant select on team.person to public", "a right on a table that is not on the list: SELECT on team.person to everyone")]
    [InlineData("grant truncate on team.person to team_role", "a right on a table that is not on the list: TRUNCATE on team.person to team_role")]
    [InlineData("grant update on team.person to team_role", "a right on a table that is not on the list: UPDATE on team.person to team_role")]
    [InlineData(
        "grant update (team_id) on team.person to team_role",
        "a right on a table that is not on the list: UPDATE (team_id) on team.person to team_role"
    )]
    [InlineData("grant insert on team.membership to team_role", "a right on a table that is not on the list: INSERT on team.membership to team_role")]
    [InlineData(
        "grant update (role) on team.membership to team_role",
        "a right on a table that is not on the list: UPDATE (role) on team.membership to team_role"
    )]
    [InlineData(
        "grant select on operator.schema_version to signin_role",
        "a right on a table that is not on the list: SELECT on operator.schema_version to signin_role"
    )]
    [InlineData(
        "grant select on team.person to team_role with grant option",
        "a right on a table that is not on the list: SELECT on team.person to team_role, with the right to give it"
    )]
    // An invitation's token hash is the sign-in service's alone to read (#434 B4), and slice 4's
    // tables are written only as its flows write them.
    [InlineData(
        "grant select (token_hash) on team.invitation to team_role",
        "a right on a table that is not on the list: SELECT (token_hash) on team.invitation to team_role"
    )]
    [InlineData(
        "grant select (token_hash) on team.invitation to team_role",
        "a token's hash in a team table that the web server's or the support reader's role may read: team.invitation (token_hash) to team_role"
    )]
    [InlineData("grant select on team.invitation to team_role", "a right on a table that is not on the list: SELECT on team.invitation to team_role")]
    [InlineData(
        "grant select on team.invitation to team_role",
        "a token's hash in a team table that the web server's or the support reader's role may read: team.invitation (token_hash) to team_role"
    )]
    [InlineData(
        "grant select (token_hash) on team.invitation to support_role",
        "a right on a table that is not on the list: SELECT (token_hash) on team.invitation to support_role"
    )]
    [InlineData(
        "grant select (token_hash) on team.invitation to support_role",
        "a token's hash in a team table that the web server's or the support reader's role may read: team.invitation (token_hash) to support_role"
    )]
    [InlineData(
        "grant select on team.invitation to support_role",
        "a right on a table that is not on the list: SELECT on team.invitation to support_role"
    )]
    [InlineData(
        "grant select on team.invitation to support_role",
        "a token's hash in a team table that the web server's or the support reader's role may read: team.invitation (token_hash) to support_role"
    )]
    [InlineData(
        // Everyone's right is both roles' too.
        "grant select (token_hash) on team.invitation to public",
        "a token's hash in a team table that the web server's or the support reader's role may read: team.invitation (token_hash) to support_role; "
            + "a token's hash in a team table that the web server's or the support reader's role may read: team.invitation (token_hash) to team_role"
    )]
    [InlineData("grant insert on team.invitation to team_role", "a right on a table that is not on the list: INSERT on team.invitation to team_role")]
    [InlineData(
        "grant update (accepted_at) on team.invitation to team_role",
        "a right on a table that is not on the list: UPDATE (accepted_at) on team.invitation to team_role"
    )]
    [InlineData("grant select on account.credential to team_role", "a right on a table that is not on the list: SELECT on account.credential to team_role")]
    [InlineData("grant delete on account.auth_code to signin_role", "a right on a table that is not on the list: DELETE on account.auth_code to signin_role")]
    [InlineData("grant delete on account.recovery to signin_role", "a right on a table that is not on the list: DELETE on account.recovery to signin_role")]
    [InlineData(
        "grant update (token_hash) on account.recovery to signin_role",
        "a right on a table that is not on the list: UPDATE (token_hash) on account.recovery to signin_role"
    )]
    [InlineData(
        "grant update (public_key) on account.credential to signin_role",
        "a right on a table that is not on the list: UPDATE (public_key) on account.credential to signin_role"
    )]
    [InlineData(
        "grant update (token_hash) on team.invitation to signin_role",
        "a right on a table that is not on the list: UPDATE (token_hash) on team.invitation to signin_role"
    )]
    [InlineData("grant delete on team.invitation to signin_role", "a right on a table that is not on the list: DELETE on team.invitation to signin_role")]
    public Task AnUnlistedFunctionOrGrantKeepsTheReleaseFromBeingCommitted(string planted, string finding) =>
        AThingOnNoListKeepsTheReleaseFromBeingCommitted(planted, finding);

    [Theory]
    // Slice 6's columns (0006): an invitation's revocation is the sign-in service's to write, and
    // no other new column of it; an account's birth date and country are read by it alone; and it
    // changes two columns of an account (the address and when it was verified), not every one.
    [InlineData(
        "grant update (scoped) on team.invitation to signin_role",
        "a right on a table that is not on the list: UPDATE (scoped) on team.invitation to signin_role"
    )]
    [InlineData(
        "grant update (invited_by) on team.invitation to signin_role",
        "a right on a table that is not on the list: UPDATE (invited_by) on team.invitation to signin_role"
    )]
    [InlineData(
        "grant update (revoked_at) on team.invitation to team_role",
        "a right on a table that is not on the list: UPDATE (revoked_at) on team.invitation to team_role"
    )]
    [InlineData(
        "grant update (guardian_consent_at) on team.membership to team_role",
        "a right on a table that is not on the list: UPDATE (guardian_consent_at) on team.membership to team_role"
    )]
    [InlineData(
        "grant select (birth_date) on account.user_account to support_role",
        "a right on a table that is not on the list: SELECT (birth_date) on account.user_account to support_role"
    )]
    [InlineData(
        "grant select (country) on account.user_account to guard_owner",
        "a right on a table that is not on the list: SELECT (country) on account.user_account to guard_owner"
    )]
    [InlineData(
        "grant update (name) on account.user_account to signin_role",
        "a right on a table that is not on the list: UPDATE (name) on account.user_account to signin_role"
    )]
    // Of a membership the sign-in service changes the role, the scope and a guardian's consent,
    // and of a sign-in when it was ended (the review before production, P3-1): whose a
    // membership or a sign-in is, and a support membership's mark, are not its to change.
    [InlineData(
        "grant update (user_id) on team.membership to signin_role",
        "a right on a table that is not on the list: UPDATE (user_id) on team.membership to signin_role"
    )]
    [InlineData(
        "grant update (by_operator) on team.membership to signin_role",
        "a right on a table that is not on the list: UPDATE (by_operator) on team.membership to signin_role"
    )]
    [InlineData(
        "grant update (user_id) on account.sign_in to signin_role",
        "a right on a table that is not on the list: UPDATE (user_id) on account.sign_in to signin_role"
    )]
    [InlineData(
        "grant update (kind) on account.user_security_event to signin_role",
        "a right on a table that is not on the list: UPDATE (kind) on account.user_security_event to signin_role"
    )]
    [InlineData(
        "grant delete on account.address_change to signin_role",
        "a right on a table that is not on the list: DELETE on account.address_change to signin_role"
    )]
    [InlineData(
        "grant update (new_email) on account.address_change to signin_role",
        "a right on a table that is not on the list: UPDATE (new_email) on account.address_change to signin_role"
    )]
    [InlineData(
        "grant update (state) on account.webauthn_ceremony to signin_role",
        "a right on a table that is not on the list: UPDATE (state) on account.webauthn_ceremony to signin_role"
    )]
    [InlineData(
        // A pass is never changed: the team picked is a second pass.
        "grant update (team_id) on account.page_pass to signin_role",
        "a right on a table that is not on the list: UPDATE (team_id) on account.page_pass to signin_role"
    )]
    [InlineData(
        "create policy server_write on team.invitation for update to team_role using (true)",
        "a policy that is not on the list: server_write on team.invitation"
    )]
    [InlineData(
        "create unique index invitation_token on team.invitation (token_hash)",
        "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: invitation_token on team.invitation"
    )]
    [InlineData(
        "alter table team.invitation alter constraint invitation_team_id_fkey not enforced",
        "a team table whose team_id does not point at the team's anchor row, with cascade: team.invitation"
    )]
    // The support reader writes nothing, and reads nothing outside the team tables.
    [InlineData("grant insert on team.person to support_role", "a right on a table that is not on the list: INSERT on team.person to support_role")]
    [InlineData(
        "grant update (name) on team.person to support_role",
        "a right on a table that is not on the list: UPDATE (name) on team.person to support_role"
    )]
    [InlineData("grant delete on team.audit_outbox to support_role", "a right on a table that is not on the list: DELETE on team.audit_outbox to support_role")]
    [InlineData(
        "grant select on operator.support_entry to support_role",
        "a right on a table that is not on the list: SELECT on operator.support_entry to support_role"
    )]
    [InlineData(
        "grant update on operator.support_entry to guard_owner",
        "a right on a table that is not on the list: UPDATE on operator.support_entry to guard_owner"
    )]
    [InlineData("grant usage on schema operator to support_role", "a grant on a schema that is not on the list: USAGE on operator to support_role")]
    [InlineData(
        "alter function guard.support_enter(uuid, text) owner to migrator",
        "a function that is not on the list, or not as listed: guard.support_enter(team uuid, reason text) of migrator, "
            + "which runs with its owner's rights"
    )]
    [InlineData(
        "grant execute on function guard.support_team_id() to team_role",
        "a right to run a function that is not on the list: guard.support_team_id() to team_role"
    )]
    // The web server's alone: the reader names its team in its entry.
    [InlineData(
        "grant execute on function guard.team_name() to support_role",
        "a right to run a function that is not on the list: guard.team_name() to support_role"
    )]
    [InlineData(
        "create policy support_write on team.person for update to support_role using (true)",
        "a policy that is not on the list: support_write on team.person"
    )]
    // The policies, the triggers and the rules.
    [InlineData(
        "create policy peek on team.person for select to team_role using (true)",
        "a policy that is not on the list: peek on team.person"
    )]
    [InlineData(
        "create policy signin_p on team.person for all to signin_role using (true) with check (true)",
        "a policy that is not on the list: signin_p on team.person"
    )]
    [InlineData(
        "create policy team_p on account.sign_in for select to signin_role using (true)",
        "a policy that is not on the list: team_p on account.sign_in"
    )]
    [InlineData(
        "create trigger extra after insert on team.person for each row execute function team.membership_audit()",
        "a trigger that is not on the list: extra on team.person"
    )]
    [InlineData("create rule quiet as on delete to team.person do instead nothing", "a rewrite rule on a table: quiet on team.person")]
    // The team tables' own rules, broken on a table that kept them.
    [InlineData(
        "alter table team.person alter constraint person_team_id_fkey not enforced",
        "a team table whose team_id does not point at the team's anchor row, with cascade: team.person"
    )]
    [InlineData(
        "create unique index person_name on team.person (name)",
        "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: person_name on team.person"
    )]
    [InlineData(
        // team_id carried in the index, and no part of what must be unique.
        "create unique index person_name_with on team.person (name) include (team_id)",
        "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: person_name_with on team.person"
    )]
    [InlineData(
        "alter table team.person add constraint person_id_excl exclude using btree (id with =)",
        "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: person_id_excl on team.person"
    )]
    public Task AnUnlistedPolicyConstraintOrGrantKeepsTheReleaseFromBeingCommitted(string planted, string finding) =>
        AThingOnNoListKeepsTheReleaseFromBeingCommitted(planted, finding);

    private async Task AThingOnNoListKeepsTheReleaseFromBeingCommitted(string planted, string finding)
    {
        await World.DeployAsync(cluster, Cancel);
        // What the superuser plants is its own, under whatever name the server gave it.
        const string superuserName = "{superuser}";
        if (finding.Contains(superuserName, StringComparison.Ordinal))
        {
            finding = finding.Replace(superuserName, await cluster.SuperuserAsync(Cancel), StringComparison.Ordinal);
        }

        await using (var superuser = cluster.AsSuperuser())
        {
            await superuser.RunAsync(planted, Cancel);
        }

        // The release's file is not applied, and what was planted is as it was: nothing is put
        // right silently.
        await Refused(ShippedAnd("extra", TestFiles.TeamTable("extra")), finding, "team.extra");
    }

    /// <summary>
    /// The team tables' rules (#443 K1, rule 5), and what is on no list, broken by a file of the
    /// release: <c>{0}</c> is a team table as the rules have it, to build a broken one beside.
    /// </summary>
    public static readonly TheoryData<string, string> BrokenByAFile = new()
    {
        {
            "create table team.extra (team_id uuid references team.team (team_id) on delete cascade, id uuid not null primary key);",
            "a team table without team_id as a uuid that is never null: team.extra"
        },
        {
            "create table team.extra (team_id uuid not null references team.team (team_id) on delete cascade, id uuid not null, primary key (id, team_id));",
            "a team table whose primary key is not (team_id, id): team.extra"
        },
        {
            "create table team.extra (team_id uuid not null references team.team (team_id) on delete cascade, id uuid not null);",
            "a team table whose primary key is not (team_id, id): team.extra"
        },
        {
            "{0}\nalter table team.extra add column code text, add constraint extra_code_key unique (code);",
            "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: extra_code_key on team.extra"
        },
        {
            "{0}\nalter table team.extra add column code text, add constraint extra_code_key unique (code) include (team_id);",
            "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: extra_code_key on team.extra"
        },
        {
            "{0}\nalter table team.extra add column code text;\ncreate unique index extra_code on team.extra (lower(code));",
            "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: extra_code on team.extra"
        },
        {
            "{0}\nalter table team.extra add constraint extra_id_excl exclude using btree (id with =);",
            "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: extra_id_excl on team.extra"
        },
        {
            "{0}\nalter table team.extra add constraint extra_id_key unique (id);\n"
                + "create table team.more (team_id uuid not null references team.team (team_id) on delete cascade, id uuid not null, "
                + "extra_id uuid references team.extra (id), primary key (team_id, id));",
            "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: more_extra_id_fkey on team.more"
        },
        {
            // team_id is in the key, and points at the other table's id: the row it finds is
            // another team's.
            "{0}\ncreate table team.more (team_id uuid not null references team.team (team_id) on delete cascade, id uuid not null, "
                + "extra_id uuid, primary key (team_id, id), foreign key (team_id, extra_id) references team.extra (id, team_id));",
            "a unique key, an exclusion constraint or a foreign key of a team table that leaves team_id out: more_team_id_extra_id_fkey on team.more"
        },
        {
            "create table team.extra (team_id uuid not null, id uuid not null, primary key (team_id, id));",
            "a team table whose team_id does not point at the team's anchor row, with cascade: team.extra"
        },
        {
            "create table team.extra (team_id uuid not null references team.team (team_id), id uuid not null, primary key (team_id, id));",
            "a team table whose team_id does not point at the team's anchor row, with cascade: team.extra"
        },
        {
            "create table team.extra (team_id uuid not null references team.team (team_id) on delete cascade not enforced, "
                + "id uuid not null, primary key (team_id, id));",
            "a team table whose team_id does not point at the team's anchor row, with cascade: team.extra"
        },
        {
            "alter table team.person alter constraint person_team_id_fkey not enforced;",
            "a team table whose team_id does not point at the team's anchor row, with cascade: team.person"
        },
        {
            "{0}\nalter table team.extra add column user_id uuid references account.user_account (id);",
            "a foreign key that crosses from one schema to another: extra_user_id_fkey on team.extra to account.user_account"
        },
        {
            "create table account.extra (id uuid primary key, person_team uuid, person_id uuid, "
                + "foreign key (person_team, person_id) references team.person (team_id, id));",
            "a foreign key that crosses from one schema to another: extra_person_team_person_id_fkey on account.extra to team.person"
        },
        { "{0}\ncreate view team.peek as select id from team.extra;", "a view, a materialised view or a foreign table: team.peek" },
        { "create table operator.extra (id uuid primary key);", "a table that is neither in team nor on the table list: operator.extra" },
        {
            // A new team table with a way in's hash, not withheld: the web server and the support
            // reader would be given it with the rest of the table.
            "{0}\nalter table team.extra add column credential_hash bytea;",
            "a token's hash in a team table that the web server's or the support reader's role may read: team.extra (credential_hash) to support_role; "
                + "a token's hash in a team table that the web server's or the support reader's role may read: team.extra (credential_hash) to team_role"
        },
        {
            "{0}\ncreate policy peek on team.extra for select to team_role using (true);",
            "a policy that is not on the list: peek on team.extra"
        },
        { "{0}\ngrant truncate on team.extra to team_role;", "a right on a table that is not on the list: TRUNCATE on team.extra to team_role" },
        {
            "{0}\ncreate trigger extra after insert on team.extra for each row execute function team.membership_audit();",
            "a trigger that is not on the list: extra on team.extra"
        },
    };

    [Theory]
    [MemberData(nameof(BrokenByAFile))]
    public async Task AFileOfTheReleaseThatMakesSuchAThingIsRefusedWithIt(string text, string finding)
    {
        await World.DeployAsync(cluster, Cancel);

        await Refused(
            ShippedAnd("broken", text.Replace("{0}", TestFiles.TeamTable("extra"), StringComparison.Ordinal)),
            finding,
            "team.extra",
            "team.more",
            "team.peek",
            "account.extra",
            "operator.extra"
        );
        await using var look = cluster.AsSuperuser();
        Assert.True(
            await look.ScalarAsync<bool>(
                "select conenforced from pg_constraint where conname = 'person_team_id_fkey'",
                Cancel
            )
        );
    }

    /// <summary>
    /// A team table whose team_id is not a uuid is refused before the catalog test sees it: the
    /// policy script's second pass cannot write the table's policy, or writes one that does not
    /// read as written and asks for it again. The catalog test's clause on team_id's type is
    /// what stands behind that.
    /// </summary>
    [Theory]
    [InlineData(
        "create table team.extra (id uuid not null primary key);",
        "Refused (42703 column \"team_id\" does not exist) while putting right "
            + "\"every team table has the policy team_p, as written\": create policy team_p on team.extra "
    )]
    [InlineData(
        "create table team.extra (team_id text not null, id uuid not null, primary key (team_id, id));",
        "Refused (42883 operator does not exist: text = uuid) while putting right "
            + "\"every team table has the policy team_p, as written\": create policy team_p on team.extra "
    )]
    [InlineData(
        // A team_id that can still be compared with the guard's uuid, and is printed with a cast.
        "create domain team.key as uuid;\n"
            + "create table team.extra (team_id team.key not null references team.team (team_id) on delete cascade, "
            + "id uuid not null, primary key (team_id, id));",
        "The policy script does not settle. After it ran twice, \"every team table has the policy team_p, as written\" "
            + "still asks for: drop policy team_p on team.extra; create policy team_p on team.extra "
    )]
    public async Task ATeamTableWhoseTeamIsNotAUuidIsRefusedByThePolicyScript(string text, string start)
    {
        await World.DeployAsync(cluster, Cancel);

        var failure = await NotCommitted(ShippedAnd("broken", text), "team.extra");

        Assert.StartsWith(start, failure.Message);
        await using var look = cluster.AsSuperuser();
        Assert.True(await look.ScalarAsync<bool>("select to_regtype('team.key') is null", Cancel));
    }

    /// <summary>
    /// Triggers switched off by hand: PostgreSQL's own, which carry a foreign key and the anchor
    /// row's cascade, are refused by name (the trigger's, which PostgreSQL makes up, and the
    /// key's); the listed ones are not named, since the policy script has made them again.
    /// </summary>
    [Theory]
    [InlineData(
        "alter table team.team disable trigger all",
        new[] { "on team.team, for audit_outbox_team_id_fkey", "on team.team, for membership_team_id_fkey", "on team.team, for person_team_id_fkey" }
    )]
    [InlineData(
        "alter table team.membership disable trigger all",
        new[] { "on team.membership, for membership_person_fkey", "on team.membership, for membership_team_id_fkey" }
    )]
    public async Task ATriggerSwitchedOffKeepsTheReleaseFromBeingCommitted(string planted, string[] found)
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var superuser = cluster.AsSuperuser())
        {
            await superuser.RunAsync(planted, Cancel);
        }

        var failure = await NotCommitted(ShippedAnd("extra", TestFiles.TeamTable("extra")), "team.extra");

        Assert.StartsWith("The catalog test refuses the database as this release leaves it, on ", failure.Message);
        Assert.Contains("a trigger that is switched off: \"RI_ConstraintTrigger_", failure.Message);
        foreach (var key in found)
        {
            Assert.Contains(key, failure.Message);
        }

        Assert.DoesNotContain("membership_audit on", failure.Message);
        Assert.DoesNotContain("membership_one_owner on", failure.Message);
    }

    /// <summary>
    /// The listed triggers switched off are the policy script's: the release's first pass makes
    /// them again, says so, and the catalog test has nothing to say of them.
    /// </summary>
    [Fact]
    public async Task AListedTriggerSwitchedOffIsMadeAgainAndTheReleaseIsCommitted()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync("alter table team.membership disable trigger user", Cancel);
        await superuser.RunAsync("alter table team.person disable trigger user", Cancel);

        var lines = await Migrate(ShippedAnd("extra", TestFiles.TeamTable("extra")));

        foreach (var trigger in Trigger.All.Where(trigger => trigger.Schema == Roles.TeamSchema))
        {
            Assert.Contains($"team.{trigger.Table} has the trigger {trigger.Name}, as written: drop trigger {trigger.Name} on team.{trigger.Table}", lines);
            Assert.Contains($"team.{trigger.Table} has the trigger {trigger.Name}, as written: {trigger.Create}", lines);
        }

        Assert.Contains("The catalog test passed.", lines);
        Assert.Equal(
            "O,O,O",
            await superuser.ScalarAsync<string>(
                "select string_agg(tgenabled::text, ',') from pg_trigger where tgrelid in ('team.membership'::regclass, 'team.person'::regclass) and not tgisinternal",
                Cancel
            )
        );
    }
}
