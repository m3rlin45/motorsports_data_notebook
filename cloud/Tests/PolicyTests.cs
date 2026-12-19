using System.Security.Cryptography;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The policy script on a real PostgreSQL 18 (#443 K10.2): what the first deploy of the first
/// tables says and makes, what it puts back when a hand changed a grant, a policy, a function or
/// a trigger between deploys (the guard, under the recorded script), and what a release that
/// changes a function does (the migration, under a new one).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PolicyTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private const string RolesUnchanged = "The roles are as the script says. Nothing changed.";
    private const string PoliciesUnchanged = "The grants and policies are as the policy script says. Nothing changed.";
    private const string PoliciesChanged = "The policy script has changed since the last run: the migrate step applies it.";
    private const string PutBack = "The grants and policies were not as the last run left them, and the policy script has not changed: ";

    private static readonly IReadOnlyList<Rule> Script = Policies.Script();

    /// <summary>A run of the guard: whether it passed, and what it said after what it found.</summary>
    private async Task<(bool Passed, List<string> Lines)> RunGuard(string database = TestCluster.Database)
    {
        var said = new List<string>();
        await using var setup = cluster.As(Logins.Setup, errorDetail: true, database: database);
        var passed = await Guard.RunAsync(setup, Logins, TestCluster.Admin, said.Add, Cancel);
        return (passed, [.. said.Where(line => !line.StartsWith("found: ", StringComparison.Ordinal))]);
    }

    private async Task<List<string>> Migrate(IReadOnlyList<MigrationFile> files, string database = TestCluster.Database)
    {
        var said = new List<string>();
        await using var migrator = cluster.As(Logins.Migrator, TimeSpan.Zero, errorDetail: true, database: database);
        await Migrator.RunAsync(migrator, files, Logins, TestCluster.Admin, said.Add, Cancel);
        return said;
    }

    /// <summary>
    /// What a deploy that finds everything in place says, from the guard and from the migration:
    /// of the shipped files, or of the files given.
    /// </summary>
    private async Task NothingToChange(IReadOnlyList<MigrationFile>? files = null)
    {
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], guard.Lines);
        files ??= MigrationFile.Shipped();
        Assert.Equal(
            [
                "The grants and policies are as the policy script says.",
                "The catalog test passed.",
                $"The database is at version {files.Count}, as the files are.",
            ],
            await Migrate(files)
        );
    }

    /// <summary>The rule of the script a line was said by: its position in the script.</summary>
    private static int RuleOf(string line)
    {
        var found = Script
            .Select((rule, position) => (rule.What, position))
            .Where(rule => line.StartsWith(rule.What + ": ", StringComparison.Ordinal))
            .MaxBy(rule => rule.What.Length);
        Assert.True(found.What is not null, $"No rule of the policy script says: {line}");
        return found.position;
    }

    private static int RuleNamed(string what) => Script.Select(rule => rule.What).ToList().IndexOf(what);

    /// <summary>
    /// What the first deploy of the shipped files says: the first pass before the files, each in
    /// the script's order, with nothing taken away; the files; the second pass, which gives the
    /// new tables everything; and a count that is the lines said.
    /// </summary>
    private static void AssertTheFirstDeployOfTheTables(List<string> lines, string[] firstPass, string[] teamTables)
    {
        var shipped = MigrationFile.Shipped();
        var applying = shipped.Select(file => $"Applying {file.Version:0000}_{file.Name}.").ToArray();
        var first = lines.IndexOf(applying[0]);
        var made = lines.FindIndex(line => line.StartsWith("The policy script made ", StringComparison.Ordinal));
        Assert.True(first >= 0 && made > first, string.Join("\n", lines));

        Assert.Equal(firstPass, lines[..first]);
        Assert.Equal(applying, lines[first..(first + applying.Length)]);
        var second = lines[(first + applying.Length)..made];
        Assert.Equal(
            [
                $"The policy script made {firstPass.Length + second.Count} change(s).",
                "The catalog test passed.",
                $"The database is at version {shipped.Count}.",
            ],
            lines[made..]
        );

        // Nothing is taken away from a database that had nothing to take.
        Assert.DoesNotContain(lines, line => line.Contains(": drop ", StringComparison.Ordinal) || line.Contains(": revoke ", StringComparison.Ordinal));

        // The second pass in the script's order, and nothing of the first: row-level security
        // before the policies, the policies before the rights, the triggers last.
        var order = second.Select(RuleOf).ToArray();
        Assert.Equal(order.Order(), order);
        Assert.True(
            order.Min() > RuleNamed("each role runs the functions of guard_owner's that name it"),
            "The second pass made a function or gave a right to run one."
        );
        foreach (
            var what in new[]
            {
                "row-level security is on on every team table",
                "row-level security is forced, the tables' owner included on every team table",
                "every team table has the policy team_p, as written",
                "every team table has the policy migrator_p, as written",
                "every team table has the policy support_p, as written",
            }
        )
        {
            Assert.Equal(teamTables.Length, second.Count(line => line.StartsWith(what + ": ", StringComparison.Ordinal)));
        }

        Assert.Contains(
            "row-level security is on on every team table: alter table team.membership enable row level security",
            second
        );
        Assert.Contains(
            "every team table has the policy team_p, as written: create policy team_p on team.person for all to team_role "
                + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
            second
        );
        Assert.Contains(
            "team_role may update every column but a row's team on every table of team the web server writes: "
                + "grant update (id, name, removed_at, created_at, support_person_id) on team.person to team_role",
            second
        );
        Assert.Contains("team.membership has the policy signin_p, as written: create policy signin_p on team.membership for all to signin_role using (true) with check (true)", second);
        Assert.Contains(
            "every team table has the policy support_p, as written: create policy support_p on team.person for select to support_role "
                + "using (team_id = (select guard.support_team_id()))",
            second
        );
        Assert.Contains("support_role may select on every table of team with no column withheld: grant select on team.person to support_role", second);
        Assert.Contains(
            "no statistics are gathered on a column of a team table: alter table team.membership alter column team_id set statistics 0",
            second
        );
        Assert.Equal(
            Trigger.All.Select(trigger => $"{trigger.Schema}.{trigger.Table} has the trigger {trigger.Name}, as written: {trigger.Create}"),
            second.Where(line => line.Contains(" has the trigger ", StringComparison.Ordinal))
        );
    }

    /// <summary>Who may run the support reader's two functions (#434 B9).</summary>
    private static readonly string[] SupportMayRun =
    [
        "each role runs the functions of guard_owner's that name it: grant execute on function "
            + "guard.support_enter(team uuid, reason text) to support_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_team_id() to support_role",
    ];

    private const string SupportUsesTeam =
        "each role that works in a schema of migrator's may use it: grant usage on schema team to support_role";

    /// <summary>The rights of 0011 and 0012 (<see cref="OperatorAccountsTaken"/>): the role, the right, the table of `operator`.</summary>
    private static readonly (string, string, string)[] OperatorGrants =
    [
        ("master_role", "select", "operator_account"),
        ("master_role", "insert", "operator_account"),
        ("master_role", "update (removed_at)", "operator_account"),
        ("master_role", "select", "operator_credential"),
        ("master_role", "insert", "operator_credential"),
        ("master_role", "update (sign_count)", "operator_credential"),
        ("master_role", "update (last_used_at)", "operator_credential"),
        ("master_role", "delete", "operator_credential"),
        ("master_role", "select", "operator_enrolment"),
        ("master_role", "insert", "operator_enrolment"),
        ("master_role", "update (used_at)", "operator_enrolment"),
        ("master_role", "select", "operator_session"),
        ("master_role", "insert", "operator_session"),
        ("master_role", "update (ended_at)", "operator_session"),
        ("master_role", "select", "operator_ceremony"),
        ("master_role", "insert", "operator_ceremony"),
        ("master_role", "update (used_at)", "operator_ceremony"),
        .. Policies.ActionAsked.Select(column => ("master_role", $"insert ({column})", "operator_action")),
        ("master_role", "select", "operator_action"),
        ("master_role", "update (approved_at)", "operator_action"),
        ("master_role", "update (approved_with)", "operator_action"),
        ("master_role", "select", "operator_action_address"),
        ("master_role", "insert", "operator_action_address"),
        ("master_role", "select", "support_person"),
        ("signin_role", "select", "operator_action"),
        ("signin_role", "update (execution)", "operator_action"),
        ("signin_role", "update (started_at)", "operator_action"),
        ("signin_role", "update (ended_at)", "operator_action"),
        ("signin_role", "update (outcome)", "operator_action"),
        ("signin_role", "select", "operator_action_address"),
        ("signin_role", "delete", "operator_action_address"),
        ("signin_role", "select (id)", "operator_account"),
        ("signin_role", "select (removed_at)", "operator_account"),
        ("signin_role", "select (id)", "operator_credential"),
        ("signin_role", "select (operator_id)", "operator_credential"),
        .. Policies.ForgetsBy.Select(column => ("guard_owner", $"select ({column})", "operator_action")),
        ("guard_owner", "delete", "operator_action"),
        ("guard_owner", "select (action_id)", "operator_action_address"),
        ("guard_owner", "delete", "operator_action_address"),
        ("guard_owner", "select (expires_at)", "operator_ceremony"),
        ("guard_owner", "delete", "operator_ceremony"),
        ("guard_owner", "select (expires_at)", "operator_session"),
        ("guard_owner", "delete", "operator_session"),
        ("guard_owner", "select (expires_at)", "operator_enrolment"),
        ("guard_owner", "delete", "operator_enrolment"),
    ];

    /// <summary>
    /// What 0011 and 0012 add to a deploy (slice 8, pieces B2 and C): the files, the master tool's
    /// rights on its five tables, then the rights on the operator's actions, the master tool's and
    /// the operator-action command's, in the policy script's order. The stack below it (0008 to
    /// 0010) adds its own lines between 0007's and these.
    /// </summary>
    private static readonly string[] OperatorAccountsTaken =
    [
        "Applying 0011_operator_accounts.",
        "Applying 0012_operator_actions.",
        .. OperatorGrants.Select(grant =>
            grant.Item2.IndexOf(" (", StringComparison.Ordinal) is var open and > 0
                ? $"{grant.Item1} may {grant.Item2[..open]} the column {grant.Item2[(open + 2)..^1]} on operator.{grant.Item3}: grant {grant.Item2} on operator.{grant.Item3} to {grant.Item1}"
                : $"{grant.Item1} may {grant.Item2} on operator.{grant.Item3}: grant {grant.Item2} on operator.{grant.Item3} to {grant.Item1}"
        ),
    ];

    /// <summary>Every row, less 0011's and 0012's tables, which a deploy that applies them makes empty.</summary>
    private static string OperatorAccountsAside(string rows) =>
        string.Join(
            '\n',
            rows.Split('\n')
                .Where(line =>
                    line is not ("operator.operator_account: " or "operator.operator_ceremony: " or "operator.operator_credential: "
                        or "operator.operator_enrolment: " or "operator.operator_session: " or "operator.operator_action: "
                        or "operator.operator_action_address: ")
                )
        );

    private const string MasterUsesOperator =
        "each role that works in a schema of migrator's may use it: grant usage on schema operator to master_role";
    private const string SupportUsesGuard =
        "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to support_role";

    /// <summary>The job runner's way to the deletion of the operator's records past their ages (#674): the guard's schema, and the function.</summary>
    private const string SystemUsesGuard =
        "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to system_role";
    private const string SystemMayRun =
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.operator_forget() to system_role";

    /// <summary>The job runner's right to run the deletion of the support reader's entries past their 180 days (#678).</summary>
    private const string SystemMayRunSupport =
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_forget() to system_role";

    /// <summary>The guard's right to delete the support reader's entries, which only that function uses.</summary>
    private const string GuardDeletesEntries =
        "guard_owner may delete on operator.support_entry: grant delete on operator.support_entry to guard_owner";

    /// <summary>The job runner's deletion of sign-ins ended over 30 days ago (#615): the two times it tests, and the delete, which the trigger on the table bounds.</summary>
    private static readonly string[] SystemDeletesSignIns =
    [
        "system_role may select the column revoked_at on account.sign_in: grant select (revoked_at) on account.sign_in to system_role",
        "system_role may select the column expires_at on account.sign_in: grant select (expires_at) on account.sign_in to system_role",
        "system_role may delete on account.sign_in: grant delete on account.sign_in to system_role",
    ];

    /// <summary>The functions as the first pass makes them, and the rights to run them.</summary>
    private static readonly string[] FunctionsMade =
    [
        "a function migrator makes can be run by nobody until it says who: "
            + "alter default privileges revoke execute on functions from public",
        "a function guard_owner makes can be run by nobody until it says who: "
            + "alter default privileges revoke execute on functions from public",
        .. Function.All.Select(function => $"the function {function.Schema}.{function.Name} is as written: {function.Create}"),
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_id() to team_role",
        "each role runs the functions of guard_owner's that name it: grant execute on function "
            + "guard.enter(hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean) to team_role",
        TeamNameMayRun,
        .. SupportMayRun,
        SystemMayRun,
        SystemMayRunSupport,
    ];

    /// <summary>Who may ask the name of the team entered: the web server's role.</summary>
    private const string TeamNameMayRun =
        "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_name() to team_role";

    private async Task<string[]> TeamTables()
    {
        await using var look = cluster.AsSuperuser();
        return await World.TeamTablesAsync(look, Cancel);
    }

    [Fact]
    public async Task ANewInstanceTakesTheShippedFilesInOneDeployAndTheNextChangesNothing()
    {
        await cluster.ResetAsync(Cancel);
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal("The policy script is new to this database: the migrate step applies it.", guard.Lines[^1]);

        var lines = await Migrate(MigrationFile.Shipped());

        AssertTheFirstDeployOfTheTables(
            lines,
            [
                "each role that works in a schema of migrator's may use it: grant usage on schema team to team_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to guard_owner",
                SupportUsesTeam,
                "each role that works in a schema of migrator's may use it: grant usage on schema team to system_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to system_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to system_role",
                MasterUsesOperator,
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to team_role",
                SupportUsesGuard,
                SystemUsesGuard,
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to migrator",
                .. FunctionsMade,
            ],
            await TeamTables()
        );
        await NothingToChange();
    }

    /// <summary>
    /// The database dropped and made again on an instance that keeps its roles and logins (#433,
    /// ruling 80: staging's may be reset while it holds no real account). Every record of a run
    /// is a table in the database (the roles script's in <c>setup</c>, the policy script's and
    /// the files' in <c>operator</c>), so the guard finds both scripts new, makes again only what
    /// lives in a database (the schemas, who may connect) and leaves the roles, their memberships
    /// and the logins' limits as the instance kept them; the migration is a new instance's, line
    /// for line; and the next deploy changes nothing.
    /// </summary>
    [Fact]
    public async Task ADatabaseDroppedAndMadeAgainUnderKeptRolesIsRebuiltInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        await cluster.AddReaderAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var first = await Migrate(MigrationFile.Shipped());
        await World.MakeTeamAsync(cluster, "alpha", Cancel);

        await cluster.RemakeDatabaseAsync(Cancel);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        const string connect = "each login may connect to the database: grant connect on database";
        Assert.Equal(
            [
                "each schema exists and is its role's: create schema account authorization migrator",
                "each schema exists and is its role's: create schema guard authorization guard_owner",
                "each schema exists and is its role's: create schema operator authorization migrator",
                "each schema exists and is its role's: create schema team authorization migrator",
                "nobody uses the schema public without being named: revoke all on schema public from public",
                "nobody connects to the database, or makes a temporary table in it, without being named: "
                    + $"revoke all on database {TestCluster.Database} from public",
                $"{connect} {TestCluster.Database} to {Catalog.PersonLogins}",
                $"{connect} {TestCluster.Database} to \"{Logins.Jobs}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Master}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Migrator}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Server}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.Setup}\"",
                $"{connect} {TestCluster.Database} to \"{Logins.SignIn}\"",
                "The roles script is new to this database: 13 change(s) made.",
                "The policy script is new to this database: the migrate step applies it.",
            ],
            guard.Lines
        );
        Assert.Equal(first, await Migrate(MigrationFile.Shipped()));
        await NothingToChange();

        var team = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        Assert.Equal(
            1L,
            await World.AsServerAsync(
                cluster,
                team.Hash,
                connection => connection.ScalarAsync<long>("select count(*) from team.person", Cancel),
                Cancel
            )
        );
    }

    /// <summary>
    /// A rehearsal of a release from empty in a second database of the same instance, as
    /// staging's run makes one (#645): the guard and the migration on a database made empty for
    /// them, beside the real one, which is then dropped. Roles, their memberships and the logins'
    /// limits belong to the instance, so the rehearsal makes only what lives in a database (the
    /// schemas, who may connect) and migrates as a new instance does, line for line; and the real
    /// database's next deploy finds nothing to change, while the rehearsal's is there and after
    /// it is gone. Every login may connect to the rehearsal, the job runner's too, as the guard
    /// grants on a new instance: those rights are the rehearsal database's own and go with it.
    /// The real database's rights are the same while the rehearsal is there, and what the instance
    /// holds of who may do what is the same after the drop as before the rehearsal.
    /// </summary>
    [Fact]
    public async Task ARehearsalFromEmptyInASecondDatabaseLeavesTheRealOneAsItWas()
    {
        const string rehearsal = "inferno_rehearsal";
        await cluster.ResetAsync(Cancel);
        await cluster.AddReaderAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var first = await Migrate(MigrationFile.Shipped());
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        var before = await Rights();
        var real = await RightsOf(TestCluster.Database);

        await cluster.MakeDatabaseAsync(rehearsal, Cancel);
        try
        {
            var guard = await RunGuard(rehearsal);
            Assert.True(guard.Passed);
            const string connect = "each login may connect to the database: grant connect on database";
            Assert.Equal(
                [
                    "each schema exists and is its role's: create schema account authorization migrator",
                    "each schema exists and is its role's: create schema guard authorization guard_owner",
                    "each schema exists and is its role's: create schema operator authorization migrator",
                    "each schema exists and is its role's: create schema team authorization migrator",
                    "nobody uses the schema public without being named: revoke all on schema public from public",
                    "nobody connects to the database, or makes a temporary table in it, without being named: "
                        + $"revoke all on database {rehearsal} from public",
                    $"{connect} {rehearsal} to {Catalog.PersonLogins}",
                    $"{connect} {rehearsal} to \"{Logins.Jobs}\"",
                    $"{connect} {rehearsal} to \"{Logins.Master}\"",
                    $"{connect} {rehearsal} to \"{Logins.Migrator}\"",
                    $"{connect} {rehearsal} to \"{Logins.Server}\"",
                    $"{connect} {rehearsal} to \"{Logins.Setup}\"",
                    $"{connect} {rehearsal} to \"{Logins.SignIn}\"",
                    "The roles script is new to this database: 13 change(s) made.",
                    "The policy script is new to this database: the migrate step applies it.",
                ],
                guard.Lines
            );
            Assert.Equal(
                [.. first.Select(line => line.Replace(TestCluster.Database, rehearsal, StringComparison.Ordinal))],
                await Migrate(MigrationFile.Shipped(), rehearsal)
            );

            await NothingToChange();
            Assert.Equal(real, await RightsOf(TestCluster.Database));
        }
        finally
        {
            await cluster.DropDatabaseAsync(rehearsal, Cancel);
        }

        await NothingToChange();
        Assert.Equal(before, await Rights());

        // Who may do what on the instance: each database's own rights; every right, ownership
        // and default right any database records against a role (pg_shdepend, which drop
        // database clears of that database's); the memberships, and the logins' limits.
        async Task<string[]> Rights() =>
            await look.ScalarAsync<string[]>(
                """
                select array(
                    select format('database %s: %s', datname, coalesce(datacl::text, 'its defaults')) from pg_database
                    union all
                    select format('%s in database %s: %s %s %s, of %s %s',
                        deptype, dbid, classid::regclass, objid, objsubid, refclassid::regclass, refobjid)
                    from pg_shdepend
                    union all
                    select format('%s in %s', member::regrole, roleid::regrole) from pg_auth_members
                    union all
                    select format('%s connects %s at once', rolname, rolconnlimit) from pg_roles
                    order by 1)
                """,
                Cancel
            );

        async Task<string> RightsOf(string database) =>
            await look.ScalarAsync<string>(
                $"select coalesce(datacl::text, 'its defaults') from pg_database where datname = '{database}'",
                Cancel
            );
    }

    /// <summary>
    /// An instance that the release before the first table left at version 0, with that
    /// release's scripts recorded (813262838: who may use each schema, and nothing else; no
    /// support role), takes every table in one deploy. That release's state is made by a run of
    /// this one with nothing to apply, less what the earlier scripts never made.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtVersionZeroUnderTheEarlierScriptTakesTheFirstTablesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate([]);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop function {string.Join(", ", Function.All.Select(function => $"{function.Schema}.{function.Name}"))};
            alter default privileges for role {Roles.Migrator} grant execute on functions to public;
            alter default privileges for role {Roles.GuardOwner} grant execute on functions to public;
            revoke usage on schema {Roles.GuardSchema} from {Roles.Migrator}, {Roles.System};
            revoke usage on schema {Roles.TeamSchema}, {Roles.GuardSchema} from {Roles.Support};
            drop role {Roles.Support};
            update {Migrator.PolicyTable} set hash = 'the policy script of 813262838';
            update setup.script set hash = 'the roles script of 813262838';
            """,
            Cancel
        );
        Assert.Equal(
            "functions 0, default rights 0, schema rights 12, support role 0",
            await look.ScalarAsync<string>(
                $"""
                select format('functions %s, default rights %s, schema rights %s, support role %s',
                    (select count(*) from pg_proc where pronamespace in ('guard'::regnamespace, 'team'::regnamespace)),
                    (select count(*) from pg_default_acl),
                    (select count(*) from pg_namespace n cross join lateral aclexplode(n.nspacl) a
                        where n.nspname in ('team', 'account', 'operator', 'guard') and a.grantee <> n.nspowner),
                    (select count(*) from pg_roles where rolname = '{Roles.Support}'))
                """,
                Cancel
            )
        );

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal(
            [
                $"each role exists: create role {Roles.Support} nologin noinherit",
                "The roles script has changed since the last run: 1 change(s) made.",
                PoliciesChanged,
            ],
            guard.Lines
        );

        var lines = await Migrate(MigrationFile.Shipped());

        AssertTheFirstDeployOfTheTables(
            lines,
            [
                SupportUsesTeam,
                SupportUsesGuard,
                SystemUsesGuard,
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to migrator",
                .. FunctionsMade,
            ],
            await TeamTables()
        );
        Assert.Equal(Policies.Hash(Script), await look.ScalarAsync<string>($"select hash from {Migrator.PolicyTable}", Cancel));
        await NothingToChange();
    }

    /// <summary>When the support reader's login is made, against the deploy that brings stage 3.</summary>
    public enum ReaderMade
    {
        /// <summary>Not at all: production's and staging's state until the owner's step by hand.</summary>
        Never,

        /// <summary>Before the deploy that brings the new scripts: dressing it is the release's.</summary>
        WithTheRelease,

        /// <summary>After it, under the scripts the database recorded: dressing it is a hand's.</summary>
        AfterTheRelease,
    }

    /// <summary>
    /// What the guard says as it dresses the reader's login, as Cloud SQL's API leaves one. The
    /// login connects through Cloud SQL's role for people, which the release gives that right.
    /// </summary>
    private static readonly string[] ReaderDressed =
    [
        $"each login can become its role, and inherits nothing from it: grant {Roles.Support} to \"{TestCluster.Reader}\" "
            + "with set true, inherit false, admin false",
        $"each login has its connection limit: alter role \"{TestCluster.Reader}\" connection limit {ConnectionBudget.SupportReader}",
    ];

    private static readonly string PeopleConnect =
        $"each login may connect to the database: grant connect on database {TestCluster.Database} to {Catalog.PersonLogins}";

    private static readonly string ReaderNoInherit =
        $"no login but the setup's inherits from a role it is given: alter role \"{TestCluster.Reader}\" noinherit";

    /// <summary>
    /// Staging's path to the support reader (#434 B9, step 3), with that release's two files: the
    /// instance as master b76189a59411 left it (version 1, that release's two scripts recorded, no
    /// support role, the services' limits 8) takes the support role, 0002 and every new rule in
    /// one deploy, and the next deploy changes nothing. That state is made by a deploy of this
    /// release with the first file only, less what b76189a59411 never made. The reader's login is
    /// made by hand at one of three moments: never, before the deploy (its dressing is the
    /// release's, and the run goes on), or after it (the guard dresses it, says a hand did it, and
    /// stops the run once).
    /// </summary>
    [Theory]
    [InlineData(ReaderMade.Never)]
    [InlineData(ReaderMade.WithTheRelease)]
    [InlineData(ReaderMade.AfterTheRelease)]
    public async Task AnInstanceAtTheFirstTablesTakesTheSupportReaderInOneDeploy(ReaderMade made)
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var first = MigrationFile.Shipped().Take(1).ToArray();
        var two = MigrationFile.Shipped().Take(2).ToArray();
        Assert.Equal("0002_support_entry", $"{two[^1].Version:0000}_{two[^1].Name}");
        await Migrate(first);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop function guard.support_enter(uuid, text), guard.support_team_id(), guard.support_forget() cascade;
            revoke usage on schema {Roles.GuardSchema} from {Roles.System};
            drop policy guard_insert on team.audit_outbox;
            revoke insert on team.audit_outbox from {Roles.GuardOwner};
            revoke select on all tables in schema {Roles.TeamSchema} from {Roles.Support};
            revoke usage on schema {Roles.TeamSchema}, {Roles.GuardSchema} from {Roles.Support};
            drop role {Roles.Support};
            revoke connect on database {TestCluster.Database} from {Catalog.PersonLogins};
            alter role "{Logins.Server}" connection limit 8;
            alter role "{Logins.SignIn}" connection limit 8;
            update {Migrator.PolicyTable} set hash = 'the policy script of b76189a59411';
            update setup.script set hash = 'the roles script of b76189a59411';
            """,
            Cancel
        );
        Assert.Equal(
            "version 1, support role 0, support functions 0, support policies 0, guard_owner on the outbox 0, "
                + "people connect f, limits jobrunner 1, master 2, migrator 1, server 8, setup 1, signin 8",
            await look.ScalarAsync<string>(
                $"""
                select format('version %s, support role %s, support functions %s, support policies %s, guard_owner on the outbox %s, '
                        || 'people connect %s, limits %s',
                    (select max(version) from {Migrator.VersionTable}),
                    (select count(*) from pg_roles where rolname = '{Roles.Support}'),
                    (select count(*) from pg_proc where proname like 'support%'),
                    (select count(*) from pg_policy where polname in ('support_p', 'guard_insert')),
                    (select count(*) from pg_class c cross join lateral aclexplode(c.relacl) a
                        where c.oid = 'team.audit_outbox'::regclass and a.grantee = '{Roles.GuardOwner}'::regrole),
                    has_database_privilege('{Catalog.PersonLogins}', current_database(), 'connect'),
                    (select string_agg(split_part(rolname, '@', 1) || ' ' || rolconnlimit, ', ' order by rolname)
                        from pg_roles where rolname like '%@example.iam'))
                """,
                Cancel
            )
        );
        if (made == ReaderMade.WithTheRelease)
        {
            await cluster.AddReaderAsync(Cancel);
        }

        var guard = await RunGuard();

        Assert.True(guard.Passed);
        // The services keep b76189a59411's limits (ConnectionBudget).
        string[] roles = made == ReaderMade.WithTheRelease
            ? [$"each role exists: create role {Roles.Support} nologin noinherit", ReaderDressed[0], PeopleConnect, ReaderDressed[1], ReaderNoInherit]
            : [$"each role exists: create role {Roles.Support} nologin noinherit", PeopleConnect];
        Assert.Equal(
            [.. roles, $"The roles script has changed since the last run: {roles.Length} change(s) made.", PoliciesChanged],
            guard.Lines
        );

        var lines = await Migrate(two);

        string[] tables = ["audit_outbox", "membership", "person", "team"];
        string[] firstPass =
        [
            SupportUsesTeam,
            SupportUsesGuard,
            SystemUsesGuard,
            .. Function.All.Where(function => function.Name.StartsWith("support_", StringComparison.Ordinal))
                .Select(function => $"the function {function.Schema}.{function.Name} is as written: {function.Create}"),
            .. SupportMayRun,
            SystemMayRunSupport,
            .. tables.Select(table =>
                $"every team table has the policy support_p, as written: create policy support_p on team.{table} for select to support_role "
                + "using (team_id = (select guard.support_team_id()))"
            ),
            "team.audit_outbox has the policy guard_insert, as written: create policy guard_insert on team.audit_outbox "
                + "for insert to guard_owner with check (true)",
            "guard_owner may insert every column but at on team.audit_outbox: grant insert (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail) on team.audit_outbox to guard_owner",
            .. tables.Select(table => $"support_role may select on every table of team with no column withheld: grant select on team.{table} to support_role"),
        ];
        Assert.Equal(
            [
                .. firstPass,
                "Applying 0002_support_entry.",
                "guard_owner may select on operator.support_entry: grant select on operator.support_entry to guard_owner",
                "guard_owner may insert on operator.support_entry: grant insert on operator.support_entry to guard_owner",
                GuardDeletesEntries,
                $"The policy script made {firstPass.Length + 3} change(s).",
                "The catalog test passed.",
                "The database is at version 2.",
            ],
            lines
        );

        if (made == ReaderMade.AfterTheRelease)
        {
            await cluster.AddReaderAsync(Cancel);
            var byHand = await RunGuard();
            Assert.False(byHand.Passed);
            Assert.Equal(
                [
                    .. ReaderDressed,
                    ReaderNoInherit,
                    "The roles were not as the last run left them, and the script has not changed: "
                        + "3 change(s) made by hand are put back. This run stops; start it again.",
                    PoliciesUnchanged,
                ],
                byHand.Lines
            );
        }

        await NothingToChange(two);
        Assert.Equal(
            made == ReaderMade.Never ? "" : $"{Roles.Support} set, connect, limit {ConnectionBudget.SupportReader}, noinherit, no right of its own",
            await look.ScalarAsync<string>(
                $"""
                select coalesce((
                    select format('%s set, connect, limit %s, %s, %s', r.rolname, m.rolconnlimit,
                        case when m.rolinherit then 'inherit' else 'noinherit' end,
                        case when exists (
                            select from pg_database d cross join lateral aclexplode(d.datacl) a
                            where d.datname = current_database() and a.grantee = m.oid
                        ) then 'a right of its own' else 'no right of its own' end)
                    from pg_auth_members am
                    join pg_roles r on r.oid = am.roleid
                    join pg_roles m on m.oid = am.member
                    where m.rolname = '{TestCluster.Reader}' and am.set_option and not am.inherit_option
                        and has_database_privilege(m.oid, current_database(), 'connect')
                ), '')
                """,
                Cancel
            )
        );
    }

    /// <summary>
    /// Every right on a table of ours, and on each of its columns, as one line each: to see that a
    /// release changes none on the tables it found.
    /// </summary>
    /// <summary>
    /// Rights as <see cref="RightsOn"/> reads them, less the column a person's support person (0008)
    /// adds, which the policy script gives the web server to write as the rest of a person: to hold
    /// the rights after a deploy that takes 0008 to those before it.
    /// </summary>
    private static string BeforeTheSupportPerson(string rights) =>
        string.Join("\n", rights.Split('\n').Where(line => !line.StartsWith("team.person (support_person_id): ", StringComparison.Ordinal)));

    /// <summary>
    /// Rights as <see cref="RightsOn"/> reads them, less the master tool's read of the support list
    /// (0012, <see cref="MasterReadsSupportList"/>), which must be there, as that one right alone:
    /// to hold the rights after a deploy that takes 0012 to those before it, every other role's on
    /// the table included.
    /// </summary>
    private static string BeforeTheMasterReadsTheSupportList(string rights)
    {
        const string Table = "operator.support_person: ";
        var line = Assert.Single(rights.Split('\n'), each => each.StartsWith(Table, StringComparison.Ordinal));
        string[] items = line[(Table.Length + 1)..^1].Split(',');
        var read = Assert.Single(items, item => item.StartsWith($"{Roles.Master}=", StringComparison.Ordinal));
        Assert.StartsWith($"{Roles.Master}=r/", read, StringComparison.Ordinal);
        return rights.Replace(line, Table + "{" + string.Join(",", items.Where(item => item != read)) + "}", StringComparison.Ordinal);
    }

    /// <summary>The columns of existing tables that 0008, 0009 and 0010 add, by table: none of a row's from before them.</summary>
    private static readonly Dictionary<string, string[]> AddedByLaterFiles = new()
    {
        ["team.person"] = ["support_person_id"],
        ["account.credential"] = ["label"],
        ["account.webauthn_ceremony"] = ["user_id"],
        ["operator.team"] = ["deleted_at", "purge_after", "deleted_by"],
    };

    private async Task<string> RightsOn(NpgsqlDataSource look, string[] tables) =>
        await look.ScalarAsync<string>(
            """
            select string_agg(line, E'\n' order by line) from (
                select format('%s: %s', c.oid::regclass, (select array_agg(x::text order by x::text) from unnest(c.relacl) x)) as line
                from pg_class c
                where c.oid::regclass::text = any (@tables)
                union all
                select format('%s (%s): %s', c.oid::regclass, a.attname, (select array_agg(x::text order by x::text) from unnest(a.attacl) x))
                from pg_class c join pg_attribute a on a.attrelid = c.oid
                where c.oid::regclass::text = any (@tables) and a.attacl is not null
            ) rights
            """,
            Cancel,
            ("tables", tables)
        );

    /// <summary>
    /// Staging's path to slice 4's tables (#434 B2): the instance as master 5214b593719c left it
    /// (version 2, its two scripts recorded; the roles script is this release's too) takes 0003 in
    /// one deploy. The policy script's first pass says nothing (none of its new lines is on a
    /// table that is there yet, and the web server's reading of the tables that are is the same
    /// right under a new line), its second gives the new tables theirs, the rights on the tables
    /// it found are as they were, and the next deploy changes nothing. That state is made by a
    /// deploy of this release with the first two files, under the recorded hash of master's.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtTheSupportReaderTakesTheEnrolmentTablesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var two = MigrationFile.Shipped().Take(2).ToArray();
        await Migrate(two);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync($"update {Migrator.PolicyTable} set hash = 'the policy script of 5214b593719c'", Cancel);
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        Assert.Equal(
            [
                "account.sign_in",
                "account.sign_in_use",
                "account.user_account",
                "operator.policy_script",
                "operator.schema_version",
                "operator.support_entry",
                "operator.team",
                "team.audit_outbox",
                "team.membership",
                "team.person",
                "team.team",
            ],
            found
        );
        var before = await RightsOn(look, found);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var three = MigrationFile.Shipped().Take(3).ToArray();
        var lines = await Migrate(three);

        Assert.Equal(
            [
                "Applying 0003_enrolment_and_sign_in.",
                .. ThirdFileGiven,
                $"The policy script made {ThirdFileGiven.Length} change(s).",
                "The catalog test passed.",
                "The database is at version 3.",
            ],
            lines
        );
        Assert.Equal(before, await RightsOn(look, found));
        await NothingToChange(three);
    }

    /// <summary>What the policy script's second pass gives the tables of 0003, in the script's order.</summary>
    private static readonly string[] ThirdFileGiven =
    [
        "row-level security is on on every team table: alter table team.invitation enable row level security",
        "row-level security is forced, the tables' owner included on every team table: alter table team.invitation force row level security",
        "every team table has the policy team_p, as written: create policy team_p on team.invitation for all to team_role "
            + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
        "every team table has the policy migrator_p, as written: create policy migrator_p on team.invitation for all to migrator "
            + "using (true) with check (true)",
        "team.invitation has the policy signin_p, as written: create policy signin_p on team.invitation for all to signin_role "
            + "using (true) with check (true)",
        "every team table has the policy support_p, as written: create policy support_p on team.invitation for select to support_role "
            + "using (team_id = (select guard.support_team_id()))",
        "team_role may select every column but token_hash on team.invitation: "
            + "grant select (team_id, id, email, role, person_id, created_at, expires_at, accepted_at) on team.invitation to team_role",
        "signin_role may select on account.credential: grant select on account.credential to signin_role",
        "signin_role may insert on account.credential: grant insert on account.credential to signin_role",
        "signin_role may update the column sign_count on account.credential: grant update (sign_count) on account.credential to signin_role",
        "signin_role may update the column last_used_at on account.credential: grant update (last_used_at) on account.credential to signin_role",
        "signin_role may delete on account.credential: grant delete on account.credential to signin_role",
        "signin_role may select on account.webauthn_ceremony: grant select on account.webauthn_ceremony to signin_role",
        "signin_role may insert on account.webauthn_ceremony: grant insert on account.webauthn_ceremony to signin_role",
        "signin_role may update the column used_at on account.webauthn_ceremony: grant update (used_at) on account.webauthn_ceremony to signin_role",
        "signin_role may select on account.page_pass: grant select on account.page_pass to signin_role",
        "signin_role may insert on account.page_pass: grant insert on account.page_pass to signin_role",
        "signin_role may delete on account.page_pass: grant delete on account.page_pass to signin_role",
        "signin_role may select on account.auth_code: grant select on account.auth_code to signin_role",
        "signin_role may insert on account.auth_code: grant insert on account.auth_code to signin_role",
        "signin_role may update the column used_at on account.auth_code: grant update (used_at) on account.auth_code to signin_role",
        "signin_role may insert on account.user_security_event: grant insert on account.user_security_event to signin_role",
        "signin_role may select on account.user_security_event: grant select on account.user_security_event to signin_role",
        "signin_role may select on team.invitation: grant select on team.invitation to signin_role",
        "signin_role may insert on team.invitation: grant insert on team.invitation to signin_role",
        "signin_role may update the column accepted_at on team.invitation: grant update (accepted_at) on team.invitation to signin_role",
        "signin_role may update the column email on team.invitation: grant update (email) on team.invitation to signin_role",
        "support_role may select every column but token_hash on team.invitation: "
            + "grant select (team_id, id, email, role, person_id, created_at, expires_at, accepted_at) on team.invitation to support_role",
        "system_role may select the column id on account.webauthn_ceremony: grant select (id) on account.webauthn_ceremony to system_role",
        "system_role may select the column expires_at on account.webauthn_ceremony: grant select (expires_at) on account.webauthn_ceremony to system_role",
        "system_role may select the column used_at on account.webauthn_ceremony: grant select (used_at) on account.webauthn_ceremony to system_role",
        "system_role may delete on account.webauthn_ceremony: grant delete on account.webauthn_ceremony to system_role",
        "system_role may select the column id on account.page_pass: grant select (id) on account.page_pass to system_role",
        "system_role may select the column expires_at on account.page_pass: grant select (expires_at) on account.page_pass to system_role",
        "system_role may delete on account.page_pass: grant delete on account.page_pass to system_role",
        "system_role may select the column id on account.auth_code: grant select (id) on account.auth_code to system_role",
        "system_role may select the column expires_at on account.auth_code: grant select (expires_at) on account.auth_code to system_role",
        "system_role may select the column used_at on account.auth_code: grant select (used_at) on account.auth_code to system_role",
        "system_role may delete on account.auth_code: grant delete on account.auth_code to system_role",
        "system_role may select the column team_id on team.invitation: grant select (team_id) on team.invitation to system_role",
        "system_role may select the column created_at on team.invitation: grant select (created_at) on team.invitation to system_role",
        "system_role may select the column expires_at on team.invitation: grant select (expires_at) on team.invitation to system_role",
        "system_role may select the column accepted_at on team.invitation: grant select (accepted_at) on team.invitation to system_role",
        "system_role may update the column email on team.invitation: grant update (email) on team.invitation to system_role",
        .. new[] { "webauthn_ceremony", "page_pass", "auth_code" }.Select(table =>
            $"system_role may select the column team_id on account.{table}: grant select (team_id) on account.{table} to system_role"
        ),
        .. new[] { "id", "user_id", "kind", "detail" }.Select(column =>
            $"system_role may insert the column {column} on account.user_security_event: grant insert ({column}) on account.user_security_event to system_role"
        ),
        .. new[] { "team_id", "id", "email", "role", "person_id", "token_hash", "created_at", "expires_at", "accepted_at" }.Select(column =>
            $"no statistics are gathered on a column of a team table: alter table team.invitation alter column {column} set statistics 0"
        ),
        .. Trigger.All.Where(trigger => trigger.Table is "webauthn_ceremony" or "page_pass" or "auth_code").Select(trigger =>
            $"account.{trigger.Table} has the trigger {trigger.Name}, as written: {trigger.Create}"
        ),
        $"account.user_security_event has the trigger security_event_insert, as written: {Trigger.All.Single(trigger => trigger.Name == "security_event_insert").Create}",
    ];

    /// <summary>
    /// Staging's path to recovery by email (#434, slice 5): the instance as master fa7961fcc8e6
    /// left it (version 3, its policy script recorded, which gave the sign-in service no delete on
    /// passkeys or passes) takes 0004 in one deploy. The policy script's first pass gives the two
    /// deletes on tables that are there, its second gives the recovery table its rights, the other
    /// rights on the tables it found are as they were, and the next deploy changes nothing. That
    /// state is made by a deploy of this release with the first three files, less the two deletes,
    /// under the recorded hash of master's.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtTheEnrolmentTablesTakesRecoveryInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var three = MigrationFile.Shipped().Take(3).ToArray();
        await Migrate(three);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            revoke delete on account.credential, account.page_pass from {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of fa7961fcc8e6';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        Assert.DoesNotContain("account.recovery", found);
        string[] untouched = [.. found.Where(table => table is not "account.credential" and not "account.page_pass")];
        var before = await RightsOn(look, untouched);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var four = MigrationFile.Shipped().Take(4).ToArray();
        var lines = await Migrate(four);

        Assert.Equal(
            [
                "signin_role may delete on account.credential: grant delete on account.credential to signin_role",
                "signin_role may delete on account.page_pass: grant delete on account.page_pass to signin_role",
                "Applying 0004_recovery.",
                "signin_role may select on account.recovery: grant select on account.recovery to signin_role",
                "signin_role may insert on account.recovery: grant insert on account.recovery to signin_role",
                "signin_role may update the column used_at on account.recovery: grant update (used_at) on account.recovery to signin_role",
                "signin_role may update the column ended_at on account.recovery: grant update (ended_at) on account.recovery to signin_role",
                "system_role may select the column id on account.recovery: grant select (id) on account.recovery to system_role",
                "system_role may select the column created_at on account.recovery: grant select (created_at) on account.recovery to system_role",
                "system_role may select the column expires_at on account.recovery: grant select (expires_at) on account.recovery to system_role",
                "system_role may select the column used_at on account.recovery: grant select (used_at) on account.recovery to system_role",
                "system_role may select the column ended_at on account.recovery: grant select (ended_at) on account.recovery to system_role",
                "system_role may delete on account.recovery: grant delete on account.recovery to system_role",
                $"account.recovery has the trigger recovery_delete, as written: {Trigger.All.Single(trigger => trigger.Name == "recovery_delete").Create}",
                "The policy script made 13 change(s).",
                "The catalog test passed.",
                "The database is at version 4.",
            ],
            lines
        );
        Assert.Equal(before, await RightsOn(look, untouched));
        await NothingToChange(four);
    }

    /// <summary>
    /// Staging's path to a change of address (#434, slice 5): the instance as master d72f04866978
    /// left it (version 4, its policy script recorded, which gave the sign-in service no read of
    /// an account's security events) takes 0005 in one deploy. The policy script's first pass
    /// gives the read on the table that is there, its second gives the table of changes its
    /// rights, the other rights on the tables it found are as they were, and the next deploy
    /// changes nothing. That state is made by a deploy of this release with the first four files,
    /// less the read, under the recorded hash of master's.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtRecoveryTakesTheChangeOfAddressInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var four = MigrationFile.Shipped().Take(4).ToArray();
        await Migrate(four);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            revoke select on account.user_security_event from {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of d72f04866978';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        Assert.Contains("account.recovery", found);
        Assert.DoesNotContain("account.address_change", found);
        string[] untouched = [.. found.Where(table => table is not "account.user_security_event")];
        var before = await RightsOn(look, untouched);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var five = MigrationFile.Shipped().Take(5).ToArray();
        var lines = await Migrate(five);

        Assert.Equal(
            [
                "signin_role may select on account.user_security_event: grant select on account.user_security_event to signin_role",
                "Applying 0005_address_change.",
                "signin_role may select on account.address_change: grant select on account.address_change to signin_role",
                "signin_role may insert on account.address_change: grant insert on account.address_change to signin_role",
                "signin_role may update the column used_at on account.address_change: grant update (used_at) on account.address_change to signin_role",
                "signin_role may update the column ended_at on account.address_change: grant update (ended_at) on account.address_change to signin_role",
                "system_role may select the column id on account.address_change: grant select (id) on account.address_change to system_role",
                "system_role may select the column created_at on account.address_change: grant select (created_at) on account.address_change to system_role",
                "system_role may select the column expires_at on account.address_change: grant select (expires_at) on account.address_change to system_role",
                "system_role may select the column used_at on account.address_change: grant select (used_at) on account.address_change to system_role",
                "system_role may select the column ended_at on account.address_change: grant select (ended_at) on account.address_change to system_role",
                "system_role may delete on account.address_change: grant delete on account.address_change to system_role",
                $"account.address_change has the trigger address_change_delete, as written: {Trigger.All.Single(trigger => trigger.Name == "address_change_delete").Create}",
                "The policy script made 12 change(s).",
                "The catalog test passed.",
                "The database is at version 5.",
            ],
            lines
        );
        Assert.Equal(before, await RightsOn(look, untouched));
        await NothingToChange(five);
    }

    /// <summary>
    /// Staging's path to slice 6's tables (#434 B1, B4, B7, B8): the instance as master
    /// 154c2d23bb7d left it (version 5, its policy script recorded, which gave the sign-in service
    /// the update of an account's every column) takes 0006, 0007, the support list (0008), the passkeys' names (0009) and the team's mark (0010) in one deploy, holding what staging
    /// holds: an account in a team, a team with no member, and a pending invitation. The policy
    /// script's first pass writes the membership audit trigger's new body, takes the update of the
    /// whole account back and gives the two columns that master's statements write; its second gives the new columns their rights; the other
    /// rights on the tables it found are as they were; no row is changed, and every new column of
    /// every row is empty; the sign-in service's statements are each planned under its role and
    /// its flows run; and the next deploy changes nothing. That state is made by
    /// <see cref="AtTheChangeOfAddressAsync"/>.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtTheChangeOfAddressTakesTheMembersTablesInOneDeploy()
    {
        var (alpha, _, _, _) = await AtTheChangeOfAddressAsync();
        await using var look = cluster.AsSuperuser();
        var audit = Function.All.Single(function => function.Name == "membership_audit");
        Assert.Equal(
            $"version 5; accounts 1, members 1 of 3 teams, pending 1; rights on the whole account {Roles.SignIn}=arwd/{Roles.Migrator}, on none of its columns",
            await look.ScalarAsync<string>(
                $"""
                select format('version %s; accounts %s, members %s of %s teams, pending %s; rights on the whole account %s, on %s of its columns',
                    (select max(version) from {Migrator.VersionTable}),
                    (select count(*) from account.user_account),
                    (select count(*) from team.membership),
                    (select count(*) from team.team),
                    (select count(*) from team.invitation where accepted_at is null and email is not null),
                    (select string_agg(a::text, ',') from pg_class c cross join lateral unnest(c.relacl) a
                        where c.oid = 'account.user_account'::regclass and a::text like '{Roles.SignIn}=%'),
                    (select coalesce(nullif(count(*), 0)::text, 'none') from pg_attribute a
                        where a.attrelid = 'account.user_account'::regclass
                            and exists (select from aclexplode(a.attacl) x where x.grantee = '{Roles.SignIn}'::regrole)))
                """,
                Cancel
            )
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        string[] changed = ["account.user_account", "team.invitation", "account.credential", "operator.team"];
        string[] untouched = [.. found.Where(table => !changed.Contains(table))];
        var rightsBefore = await RightsOn(look, untouched);
        string[] records = [Migrator.VersionTable, Migrator.PolicyTable];
        string[] held = [.. found.Where(table => !records.Contains(table))];
        var rowsBefore = await RowsOf(look, held);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                .. GuardStatusRuleWritten,
                $"the function team.membership_audit is as written: {audit.Create}",
                .. MarkFunctionsWritten,
                "signin_role may not update the whole of account.user_account: revoke update on account.user_account from signin_role",
                "signin_role may update the column email on account.user_account: grant update (email) on account.user_account to signin_role",
                "signin_role may update the column email_verified_at on account.user_account: "
                    + "grant update (email_verified_at) on account.user_account to signin_role",
                StatusGiven,
                .. MarksHeld,
                "Applying 0006_members.",
                "Applying 0007_admin_unscoped.",
                "Applying 0008_support_person.",
                "Applying 0009_passkey_labels.",
                "Applying 0010_team_deletion.",
                .. OperatorAccountsTaken[..2],
                "team.invitation has the policy system_read, as written: create policy system_read on team.invitation for select to system_role "
                    + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours')",
                "team.invitation has the policy system_clear, as written: create policy system_clear on team.invitation for update to system_role "
                    + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours' and email is not null) "
                    + "with check (email is null)",
                "team_role may select every column but token_hash on team.invitation: "
                    + "grant select (invited_by, revoked_at, scoped, guardian_consent_at) on team.invitation to team_role",
                "team_role may update every column but a row's team on every table of team the web server writes: "
                    + "grant update (support_person_id) on team.person to team_role",
                LabelGiven,
                .. MarkColumnsGiven,
                "signin_role may select on operator.support_person: grant select on operator.support_person to signin_role",
                "signin_role may insert on operator.support_person: grant insert on operator.support_person to signin_role",
                "signin_role may update the column removed_at on operator.support_person: "
                    + "grant update (removed_at) on operator.support_person to signin_role",
                .. new[] { "guardian_consent_at", "guardian_consent_by" }.Select(column =>
                    $"signin_role may update the column {column} on team.membership: grant update ({column}) on team.membership to signin_role"
                ),
                "signin_role may update the column revoked_at on team.invitation: grant update (revoked_at) on team.invitation to signin_role",
                "support_role may select every column but token_hash on team.invitation: "
                    + "grant select (invited_by, revoked_at, scoped, guardian_consent_at) on team.invitation to support_role",
                "system_role may select the column revoked_at on team.invitation: grant select (revoked_at) on team.invitation to system_role",
                .. OperatorAccountsTaken[2..],
                .. MarkColumnsRead,
                SupportPersonRead,
                .. new[] { ("invitation", "invited_by"), ("invitation", "revoked_at"), ("invitation", "scoped"), ("invitation", "guardian_consent_at"),
                    ("membership", "guardian_consent_at"), ("membership", "guardian_consent_by"), ("person", "support_person_id") }.Select(column =>
                    $"no statistics are gathered on a column of a team table: alter table team.{column.Item1} alter column {column.Item2} set statistics 0"
                ),
                "The policy script made 98 change(s).",
                "The catalog test passed.",
                "The database is at version 12.",
            ],
            lines
        );
        // A membership's consent columns, which 0006 adds, are given to the sign-in service to
        // write by a right on each; every other right is as it was.
        Assert.Equal(
            rightsBefore,
            string.Join(
                "\n",
                BeforeTheSupportPerson(await RightsOn(look, untouched))
                    .Split('\n')
                    .Where(line => !line.StartsWith("team.membership (guardian_consent_", StringComparison.Ordinal))
            )
        );
        Assert.Equal(rowsBefore, await RowsOf(look, held));
        Assert.Equal(
            "accounts 1 of 1, invitations 3 of 3, memberships 1 of 1",
            await look.ScalarAsync<string>(
                """
                select format('accounts %s of %s, invitations %s of %s, memberships %s of %s',
                    (select count(*) filter (where birth_date is null and country is null) from account.user_account),
                    (select count(*) from account.user_account),
                    (select count(*) filter (where invited_by is null and revoked_at is null and not scoped and guardian_consent_at is null)
                        from team.invitation),
                    (select count(*) from team.invitation),
                    (select count(*) filter (where guardian_consent_at is null and guardian_consent_by is null) from team.membership),
                    (select count(*) from team.membership))
                """,
                Cancel
            )
        );

        // The sign-in service as it is, on the new schema: every statement planned under its role,
        // and its flows (a team made and joined, and signed in; a change of address and a
        // recovery, which hold the account's row) run.
        Assert.Empty(await MembersTablesTests.RefusedToTheSignInServiceAsync(cluster, Cancel));
        await World.MakeTeamAsync(cluster, "delta", Cancel);
        await World.ChangeAddressAsync(cluster, alpha, "owner@alpha.example.com", Cancel);
        await World.RecoverAsync(cluster, "owner@alpha.example.com", RandomNumberGenerator.GetBytes(16), Cancel);
        await NothingToChange();
    }

    /// <summary>
    /// The files up to the members tables (0006), deployed as the release before this one runs
    /// them, with the rows that release writes and the ones its tables allow: an owner, a member
    /// made an admin by a change of role, an admin's invitation pending, and a driver's
    /// membership and invitation scoped (none of which that release makes, but 0006 allows them).
    /// And the rights that release's script gives and this one's does not: the sign-in service's
    /// update of an account's birth date and of its country.
    /// </summary>
    private async Task<(TeamOf Alpha, Guid Admin)> AtTheMembersTablesAsync()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        var six = MigrationFile.Shipped().Where(file => file.Version <= 6).ToList();
        Assert.Equal("The database is at version 6.", (await Migrate(six))[^1]);

        // This release's statements read a passkey's name (0009), and its trigger on the registry
        // (made by its policy script with the six files) reads a team's mark (0010): the columns
        // are there while the rows are written, and taken away before the deploy, which finds them
        // as 0006 left them.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("alter table account.credential add column label text", Cancel);
            await hand.RunAsync("alter table operator.team add column deleted_at timestamptz, add column purge_after timestamptz, add column deleted_by uuid", Cancel);
        }

        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (admin, _) = await World.AddMemberAsync(cluster, alpha, "Made-up Admin", "driver", Cancel);
        var (scoped, _) = await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            """
            alter table account.credential drop column label;
            alter table operator.team drop column deleted_at, drop column purge_after, drop column deleted_by;
            grant update (birth_date, country) on account.user_account to signin_role;
            update team.membership set role = 'admin' where id = @admin;
            update team.membership set scoped = true where id = @scoped;
            insert into team.person (team_id, id, name) values (@team, uuidv7(), 'Made-up Invited Admin'), (@team, uuidv7(), 'Made-up Invited Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at, scoped)
            select @team, uuidv7(), lower(replace(p.name, ' ', '.')) || '@alpha.example', case when p.name like '%Admin' then 'admin' else 'driver' end,
                p.id, @by, sha256(p.id::text::bytea), now() + interval '7 days', p.name like '%Driver'
            from team.person p where p.team_id = @team and p.name like 'Made-up Invited %';
            """,
            Cancel,
            ("admin", admin),
            ("scoped", scoped),
            ("team", alpha.Team),
            ("by", alpha.Person)
        );
        return (alpha, admin);
    }

    /// <summary>
    /// Every row of the team's, the accounts' and the operator's tables, as JSON, but for the
    /// migration's own records, the columns of tables before them that 0008, 0009 and 0010 add, and the
    /// tables given (which a later file makes, so that the rows before a deploy can be held to the
    /// rows after it).
    /// </summary>
    private async Task<string> EveryRowAsync(NpgsqlDataSource look, params string[] made)
    {
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rows = new List<string>();
        foreach (var table in tables.Except([Migrator.VersionTable, Migrator.PolicyTable, .. made]))
        {
            rows.Add(
                await look.ScalarAsync<string>(
                    $"select format('{table}: %s', coalesce(string_agg(row::text, E'\n' order by row::text), '')) from (select to_jsonb(t) - @added as row from {table} t) rows",
                    Cancel,
                    ("added", AddedByLaterFiles.GetValueOrDefault(table, []))
                )
            );
        }

        return string.Join("\n", rows);
    }

    /// <summary>
    /// An admin is never scoped (0007; #433, ruling 103): an instance at the members tables,
    /// holding rows of the release before, takes it (and the support list after it, which it
    /// leaves empty) in one deploy that changes no row and no right on a team table (of the account's, see the test after this one), after which a scoped admin is refused on either table and the next deploy changes
    /// nothing. The release before writes no scoped admin: its change of role unscopes the member
    /// it makes an admin, and it makes no scoped invitation.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtTheMembersTablesTakesTheAdminsCheckInOneDeploy()
    {
        var (alpha, admin) = await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "admins 2, scoped 2",
            await look.ScalarAsync<string>(
                """
                select format('admins %s, scoped %s',
                    (select count(*) from team.membership where role = 'admin') + (select count(*) from team.invitation where role = 'admin'),
                    (select count(*) from team.membership where scoped) + (select count(*) from team.invitation where scoped))
                """,
                Cancel
            )
        );
        string[] tables = [.. (await World.TeamTablesAsync(look, Cancel)).Select(table => $"team.{table}")];
        var rights = await RightsOn(look, tables);
        var rows = await EveryRowAsync(look);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal([.. BirthDateAndCountryTakenBack, .. TheSupportListTaken], lines);
        Assert.Equal(rows, OperatorAccountsAside(await EveryRowAsync(look, "operator.support_person")));
        Assert.Equal(
            "0 on the list, 0 people of one",
            await look.ScalarAsync<string>(
                "select format('%s on the list, %s people of one', (select count(*) from operator.support_person), (select count(*) from team.person where support_person_id is not null))",
                Cancel
            )
        );
        Assert.Equal(rights, BeforeTheSupportPerson(await RightsOn(look, tables)));
        foreach (
            var (statement, constraint) in new[]
            {
                ("update team.membership set scoped = true where id = @admin", "membership_admin_unscoped"),
                ("update team.invitation set scoped = true where role = 'admin'", "invitation_admin_unscoped"),
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => look.RunAsync(statement, Cancel, ("admin", admin)));
            Assert.Equal((PostgresErrorCodes.CheckViolation, constraint), (refused.SqlState, refused.ConstraintName));
        }

        await NothingToChange();
    }

    /// <summary>
    /// What a deploy from the members tables says once it has taken back the release before's
    /// update of a birth date and of a country: 0007, then the support list (#434 B9) and its rights,
    /// and a person's support person (0008), the web server's to write as the rest of a person,
    /// a passkey's name (0009), the sign-in service's to write; then the master tool's operator
    /// accounts (0011) and its rights on them.
    /// </summary>
    private static readonly string[] TheSupportListTaken =
    [
        "Applying 0007_admin_unscoped.",
        "Applying 0008_support_person.",
        "Applying 0009_passkey_labels.",
        "Applying 0010_team_deletion.",
        .. OperatorAccountsTaken[..2],
        "team_role may update every column but a row's team on every table of team the web server writes: "
            + "grant update (support_person_id) on team.person to team_role",
        LabelGiven,
        .. MarkColumnsGiven,
        "signin_role may select on operator.support_person: grant select on operator.support_person to signin_role",
        "signin_role may insert on operator.support_person: grant insert on operator.support_person to signin_role",
        "signin_role may update the column removed_at on operator.support_person: grant update (removed_at) on operator.support_person to signin_role",
        .. OperatorAccountsTaken[2..],
        .. MarkColumnsRead,
        SupportPersonRead,
        "no statistics are gathered on a column of a team table: alter table team.person alter column support_person_id set statistics 0",
        "The policy script made 73 change(s).",
        "The catalog test passed.",
        "The database is at version 12.",
    ];

    /// <summary>
    /// Staging's path to the job runner (#434 B8): the instance as the release before it left it
    /// (version 8, its two scripts recorded, no job runner's role, its login as Cloud SQL's API
    /// makes it, rows in the tables) takes the runner's role and its rights in one deploy, with no
    /// file to apply: the guard makes the role and dresses the login, the policy script gives the
    /// role the account schema and its rights on the tables there, no row and no other right is
    /// changed, the catalog test passes, and the next deploy changes nothing. That state is made
    /// by a deploy of this release less what the release before never made. (The tests of the
    /// earlier instances above find the role as this release makes it.)
    /// </summary>
    [Fact]
    public async Task AnInstanceWithTheSupportListTakesTheJobRunnerInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop owned by {Roles.System};
            drop role {Roles.System};
            revoke connect on database {TestCluster.Database} from "{Logins.Jobs}";
            alter role "{Logins.Jobs}" connection limit -1 inherit;
            alter role "{Logins.Jobs}" reset all;
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            update setup.script set hash = 'the roles script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);

        var guard = await RunGuard();

        Assert.True(guard.Passed);
        string[] roles =
        [
            $"each role exists: create role {Roles.System} nologin noinherit",
            $"each login can become its role, and inherits nothing from it: grant {Roles.System} to \"{Logins.Jobs}\" "
                + "with set true, inherit false, admin false",
            $"each login may connect to the database: grant connect on database {TestCluster.Database} to \"{Logins.Jobs}\"",
            $"each login has its connection limit: alter role \"{Logins.Jobs}\" connection limit {ConnectionBudget.Job}",
            $"no login but the setup's inherits from a role it is given: alter role \"{Logins.Jobs}\" noinherit",
            .. Roles.Settings(Logins).Select(setting => $"each login has exactly its listed settings: alter role \"{Logins.Jobs}\" set {setting.Name} = '{setting.Value}'"),
        ];
        Assert.Equal([.. roles, $"The roles script has changed since the last run: {roles.Length} change(s) made.", PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            "each role that works in a schema of migrator's may use it: grant usage on schema team to system_role",
            "each role that works in a schema of migrator's may use it: grant usage on schema account to system_role",
            "each role that works in a schema of migrator's may use it: grant usage on schema operator to system_role",
            SystemUsesGuard,
            SystemMayRun,
            SystemMayRunSupport,
            "team.invitation has the policy system_read, as written: create policy system_read on team.invitation for select to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours')",
            "team.invitation has the policy system_clear, as written: create policy system_clear on team.invitation for update to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours' and email is not null) "
            + "with check (email is null)",
            "team.audit_outbox has the policy system_read, as written: create policy system_read on team.audit_outbox for select to system_role "
            + "using (now() - at > interval '180 days')",
            "team.audit_outbox has the policy system_delete, as written: create policy system_delete on team.audit_outbox for delete to system_role "
            + "using (now() - at > interval '180 days')",
            $"team.team has the policy system_read, as written: create policy system_read on team.team for select to system_role using ({Policies.PurgingTeam})",
            $"team.team has the policy system_delete, as written: create policy system_delete on team.team for delete to system_role using ({Policies.PurgingTeam})",
            $"team.membership has the policy system_read, as written: create policy system_read on team.membership for select to system_role using ({Policies.PurgingTeam})",
            $"team.person has the policy system_read, as written: create policy system_read on team.person for select to system_role using ({Policies.PurgingTeam})",
            $"team.audit_outbox has the policy system_insert, as written: create policy system_insert on team.audit_outbox for insert to system_role with check ({Policies.ClaimEntry})",
            .. new (string Table, string[] Columns)[]
            {
                ("webauthn_ceremony", ["id", "expires_at", "used_at"]),
                ("page_pass", ["id", "expires_at"]),
                ("auth_code", ["id", "expires_at", "used_at"]),
                ("recovery", ["id", "created_at", "expires_at", "used_at", "ended_at"]),
                ("address_change", ["id", "created_at", "expires_at", "used_at", "ended_at"]),
                ("sign_in_use", ["sign_in_id"]),
            }.SelectMany(read =>
                read.Columns.Select(column =>
                        $"system_role may select the column {column} on account.{read.Table}: grant select ({column}) on account.{read.Table} to system_role"
                    )
                    .Append($"system_role may delete on account.{read.Table}: grant delete on account.{read.Table} to system_role")
            ),
            "system_role may select the column id on account.sign_in: grant select (id) on account.sign_in to system_role",
            .. SystemDeletesSignIns,
            .. new[] { "team_id", "created_at", "expires_at", "accepted_at", "revoked_at" }.Select(column =>
                $"system_role may select the column {column} on team.invitation: grant select ({column}) on team.invitation to system_role"
            ),
            "system_role may update the column email on team.invitation: grant update (email) on team.invitation to system_role",
            "system_role may select the column id on operator.team: grant select (id) on operator.team to system_role",
            "system_role may select the column team_id on team.audit_outbox: grant select (team_id) on team.audit_outbox to system_role",
            "system_role may select the column id on team.audit_outbox: grant select (id) on team.audit_outbox to system_role",
            "system_role may select the column at on team.audit_outbox: grant select (at) on team.audit_outbox to system_role",
            "system_role may delete on team.audit_outbox: grant delete on team.audit_outbox to system_role",
            .. new[] { "status", "deleted_at", "purge_after", "deleted_by" }.Select(column =>
                $"system_role may select the column {column} on operator.team: grant select ({column}) on operator.team to system_role"
            ),
            "system_role may update the column status on operator.team: grant update (status) on operator.team to system_role",
            "system_role may delete on operator.team: grant delete on operator.team to system_role",
            "system_role may select the column team_id on team.team: grant select (team_id) on team.team to system_role",
            "system_role may delete on team.team: grant delete on team.team to system_role",
            .. new (string Table, string Right, string[] Columns)[]
            {
                ("audit_outbox", "insert", ["team_id", "actor_id", "actor_kind", "action", "target_id", "target_kind", "detail"]),
                ("membership", "select", ["team_id", "id", "person_id", "user_id", "by_operator", "ends_at"]),
                ("person", "select", ["team_id", "id", "support_person_id"]),
            }.SelectMany(given =>
                given.Columns.Select(column =>
                    $"system_role may {given.Right} the column {column} on team.{given.Table}: grant {given.Right} ({column}) on team.{given.Table} to system_role"
                )
            ),
            "system_role may select the column team_id on account.sign_in: grant select (team_id) on account.sign_in to system_role",
            .. new[] { "webauthn_ceremony", "page_pass", "auth_code" }.Select(table =>
                $"system_role may select the column team_id on account.{table}: grant select (team_id) on account.{table} to system_role"
            ),
            "system_role may select the column id on account.user_account: grant select (id) on account.user_account to system_role",
            .. new[] { "id", "user_id", "kind", "detail" }.Select(column =>
                $"system_role may insert the column {column} on account.user_security_event: grant insert ({column}) on account.user_security_event to system_role"
            ),
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", "The database is at version 12, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    /// <summary>
    /// The bounds of the job runner's deletes: an instance as the sweep left it, which takes those
    /// of ceremonies, passes and codes (#702), and one with those, which takes those of recoveries,
    /// changes of address and sign-ins' last uses (#709). With an account signed in and a row of
    /// its own in each table, it takes the triggers' functions and the triggers in one deploy that
    /// changes no row and no right of any role, and the next deploy changes nothing. That state is
    /// made by a deploy of this release, less what the bounds add.
    /// </summary>
    [Theory]
    [InlineData("webauthn_ceremony page_pass auth_code")]
    [InlineData("recovery address_change sign_in_use")]
    public async Task AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy(string taken)
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            """
            insert into account.webauthn_ceremony (kind, state, expires_at) values ('authentication', 'a made-up state', now() + interval '5 minutes');
            insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @pass, now() + interval '5 minutes');
            insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@user, @team, 'web', @code, @code, now() + interval '5 minutes');
            insert into account.recovery (user_id, token_hash, expires_at) values (@user, @recovery, now() + interval '30 minutes');
            insert into account.address_change (user_id, new_email, token_hash, expires_at) values (@user, 'new@alpha.example', @change, now() + interval '30 minutes');
            """,
            Cancel,
            ("user", alpha.User),
            ("team", alpha.Team),
            ("pass", World.MadeUp()),
            ("code", World.MadeUp()),
            ("recovery", World.MadeUp()),
            ("change", World.MadeUp())
        );
        var bounded = taken.Split(' ');
        foreach (var table in bounded)
        {
            await look.RunAsync($"drop trigger {table}_delete on account.{table}; drop function account.{table}_delete();", Cancel);
        }

        await look.RunAsync($"update {Migrator.PolicyTable} set hash = 'the policy script of the release before'", Cancel);
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, "nobody");
        var rows = await EveryRowAsync(look);
        foreach (var table in bounded)
        {
            Assert.Contains($"account.{table}: {{", rows, StringComparison.Ordinal);
        }

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            .. bounded.Select(table =>
                $"the function account.{table}_delete is as written: {Function.All.Single(function => function.Name == $"{table}_delete").Create}"
            ),
            .. bounded.Select(table =>
                $"account.{table} has the trigger {table}_delete, as written: {Trigger.All.Single(trigger => trigger.Name == $"{table}_delete").Create}"
            ),
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", $"The database is at version {MigrationFile.Shipped().Count}, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, "nobody"));
        await NothingToChange();
    }

    /// <summary>
    /// A policy that waits for a column a later file adds (<see cref="TablePolicy.Later"/>) waits
    /// only until the database is at that file: there, a column it names that is not there (here
    /// dropped by hand, with the policies that named it, as a misnamed one would be) is the
    /// migration's finding, and the deploy changes nothing, where the policy script alone would
    /// leave the table without the policies.
    /// </summary>
    [Fact]
    public async Task APolicyHeldBackPastItsFileIsAFinding()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            "drop policy system_read on team.invitation; drop policy system_clear on team.invitation; alter table team.invitation drop column revoked_at cascade",
            Cancel
        );

        var failed = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.Equal(
            "The policy script holds back 2 policy(ies) for a column that is not there, though the database is at the file that adds it: "
                + "system_read on team.invitation lacks revoked_at, which file 0006 adds; "
                + "system_clear on team.invitation lacks revoked_at, which file 0006 adds. Nothing is changed.",
            failed.Message
        );
    }

    /// <summary>
    /// The job runner's clearing of closed invitations' addresses: an instance as the sweep left it
    /// (the job runner's role and grants, the policy script of 9ca46aff97f4 recorded), holding
    /// teams, takes the clearing's rights and policies in one deploy that changes no row and no
    /// right of any other role, and the next deploy changes nothing. That state is made by a deploy
    /// of this release, less what the clearing adds.
    /// </summary>
    [Fact]
    public async Task AnInstanceWithTheSweepTakesTheClearingInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop policy system_read on team.invitation;
            drop policy system_clear on team.invitation;
            revoke select (team_id, created_at, expires_at, accepted_at, revoked_at), update (email) on team.invitation from {Roles.System};
            revoke select (id) on operator.team from {Roles.System};
            revoke usage on schema {Roles.TeamSchema}, {Roles.OperatorSchema} from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of 9ca46aff97f4';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            "each role that works in a schema of migrator's may use it: grant usage on schema team to system_role",
            "each role that works in a schema of migrator's may use it: grant usage on schema operator to system_role",
            "team.invitation has the policy system_read, as written: create policy system_read on team.invitation for select to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours')",
            "team.invitation has the policy system_clear, as written: create policy system_clear on team.invitation for update to system_role "
            + "using (accepted_at is null and (revoked_at is not null or expires_at < now()) and now() - created_at > interval '25 hours' and email is not null) "
            + "with check (email is null)",
            .. new[] { "team_id", "created_at", "expires_at", "accepted_at", "revoked_at" }.Select(column =>
                $"system_role may select the column {column} on team.invitation: grant select ({column}) on team.invitation to system_role"
            ),
            "system_role may update the column email on team.invitation: grant update (email) on team.invitation to system_role",
            "system_role may select the column id on operator.team: grant select (id) on operator.team to system_role",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", "The database is at version 12, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    /// <summary>
    /// The job runner's deletion of the operator's records past their ages (#674): an instance as
    /// the operator's actions left it (the policy script of the release before recorded, no such
    /// function, the runner given nothing in the guard's schema, the guard's owner nothing on the
    /// operator's records), holding an operator, a session and an action, takes the function, the
    /// runner's right to run it and the guard's rights to read the times and delete in one deploy
    /// that changes no row and no right of any role on a table but the guard's owner's, and the
    /// next deploy changes nothing. That state is made by a deploy of this release, less what the
    /// deletion adds.
    /// </summary>
    [Fact]
    public async Task AnInstanceWithTheOperatorsActionsTakesTheDeletionOfOldRecordsInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        await using var look = cluster.AsSuperuser();
        await using (var hand = await look.OpenConnectionAsync(Cancel))
        {
            var who = await OperatorAgeTests.OperatorAsync(hand);
            await OperatorAgeTests.PlantAsync(hand, who, "session", "181 days");
            await OperatorAgeTests.PlantAsync(hand, who, "approved", "2 days");
        }

        await look.RunAsync(
            $"""
            drop function guard.operator_forget();
            revoke usage on schema {Roles.GuardSchema} from {Roles.System};
            revoke delete on {string.Join(", ", OperatorAgeTests.Tables.Select(table => $"operator.{table}"))} from {Roles.GuardOwner};
            revoke select ({string.Join(", ", Policies.ForgetsBy)}) on operator.operator_action from {Roles.GuardOwner};
            revoke select (action_id) on operator.operator_action_address from {Roles.GuardOwner};
            revoke select (expires_at) on operator.operator_ceremony, operator.operator_session, operator.operator_enrolment from {Roles.GuardOwner};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.GuardOwner);
        const string GuardOnRecords =
            $"""
            select count(*) from (
                select from pg_class c cross join lateral aclexplode(c.relacl) a
                where c.relnamespace = 'operator'::regnamespace and a.grantee = '{Roles.GuardOwner}'::regrole and c.relname like 'operator_%'
                union all
                select from pg_class c join pg_attribute t on t.attrelid = c.oid cross join lateral aclexplode(t.attacl) a
                where c.relnamespace = 'operator'::regnamespace and a.grantee = '{Roles.GuardOwner}'::regrole and c.relname like 'operator_%') r
            """;
        Assert.Equal(0L, await look.ScalarAsync<long>(GuardOnRecords, Cancel));
        var rows = await EveryRowAsync(look);
        Assert.Contains("operator.operator_action_address: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            SystemUsesGuard,
            $"the function guard.operator_forget is as written: {Function.All.Single(function => function.Name == "operator_forget").Create}",
            SystemMayRun,
            .. OperatorAccountsTaken.Where(line => line.StartsWith("guard_owner may", StringComparison.Ordinal)),
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", "The database is at version 12, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.GuardOwner));
        Assert.Equal(14L, await look.ScalarAsync<long>(GuardOnRecords, Cancel));
        await NothingToChange();
    }

    /// <summary>
    /// The job runner's deletion of audit entries past their 180 days: an instance as the clearing
    /// left it (the policy script of the release before recorded), holding teams and their audit
    /// entries, takes the deletion's rights and policies in one deploy that changes no row and no
    /// right of any other role, and the next deploy changes nothing. That state is made by a deploy
    /// of this release, less what the deletion adds.
    /// </summary>
    [Fact]
    public async Task AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop policy system_read on team.audit_outbox;
            drop policy system_delete on team.audit_outbox;
            revoke select (team_id, id, at), delete on team.audit_outbox from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);
        Assert.Contains("team.audit_outbox: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            "team.audit_outbox has the policy system_read, as written: create policy system_read on team.audit_outbox for select to system_role "
            + "using (now() - at > interval '180 days')",
            "team.audit_outbox has the policy system_delete, as written: create policy system_delete on team.audit_outbox for delete to system_role "
            + "using (now() - at > interval '180 days')",
            "system_role may select the column team_id on team.audit_outbox: grant select (team_id) on team.audit_outbox to system_role",
            "system_role may select the column id on team.audit_outbox: grant select (id) on team.audit_outbox to system_role",
            "system_role may select the column at on team.audit_outbox: grant select (at) on team.audit_outbox to system_role",
            "system_role may delete on team.audit_outbox: grant delete on team.audit_outbox to system_role",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", "The database is at version 12, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    /// <summary>
    /// The job runner's deletion of the support reader's entries past their 180 days (#678): an
    /// instance as the deletion of old audit entries left it (the policy script of the release
    /// before recorded, no such function, the runner given nothing in the guard's schema), holding
    /// a team and an entry, takes the function, the runner's right to run it and the guard's right
    /// to delete in one deploy that changes no row and no right of any role on a table but that
    /// one of the guard's owner, and the next deploy changes nothing. That state is made by a
    /// deploy of this release, less what the deletion adds.
    /// </summary>
    [Fact]
    public async Task AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            insert into operator.support_entry (team_id, reason, login, entered_at, ends_at)
            values ('{alpha.Team}', 'Looking into a report from the team', 'reader@example.com', now(), now() + interval '1 hour');
            drop function guard.support_forget();
            revoke usage on schema {Roles.GuardSchema} from {Roles.System};
            revoke delete on operator.support_entry from {Roles.GuardOwner};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.GuardOwner);
        const string GuardOnEntries =
            $"""
            select string_agg(a.privilege_type, ', ' order by a.privilege_type)
            from pg_class c cross join lateral aclexplode(c.relacl) a
            where c.oid = 'operator.support_entry'::regclass and a.grantee = '{Roles.GuardOwner}'::regrole
            """;
        Assert.Equal("INSERT, SELECT", await look.ScalarAsync<string>(GuardOnEntries, Cancel));
        var rows = await EveryRowAsync(look);
        Assert.Contains("operator.support_entry: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] given =
        [
            SystemUsesGuard,
            $"the function guard.support_forget is as written: {Function.All.Single(function => function.Name == "support_forget").Create}",
            SystemMayRunSupport,
            GuardDeletesEntries,
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", "The database is at version 12, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.GuardOwner));
        Assert.Equal("DELETE, INSERT, SELECT", await look.ScalarAsync<string>(GuardOnEntries, Cancel));
        await NothingToChange();
    }

    /// <summary>
    /// An audit entry's time made the database's own (#643): an instance as the deletion of the
    /// support reader's entries left it, where the web server's, the sign-in service's and the
    /// guard's roles hold the insert of the whole outbox and the job runner reads no entry's id,
    /// takes back each whole-table insert, gives each every column but the time, and gives the
    /// runner the id, in one deploy that changes no row; every right on a table is then as this
    /// release gives it, and the next deploy changes nothing. That state is made by a deploy of
    /// this release, less what this change adds.
    /// </summary>
    [Fact]
    public async Task AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, "nobody");
        await look.RunAsync(
            $"""
            revoke insert on team.audit_outbox from {Roles.Team}, {Roles.SignIn}, {Roles.GuardOwner};
            grant insert on team.audit_outbox to {Roles.Team}, {Roles.SignIn}, {Roles.GuardOwner};
            revoke select (id) on team.audit_outbox from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        Assert.NotEqual(rights, await RightsOfOthersOn(look, found, "nobody"));
        var rows = await EveryRowAsync(look);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] writers = [Roles.Team, Roles.SignIn, Roles.GuardOwner];
        string[] given =
        [
            .. writers.Select(role =>
                $"{role} may not insert the whole of team.audit_outbox: revoke insert on team.audit_outbox from {role}"
            ),
            .. writers.Select(role =>
                $"{role} may insert every column but at on team.audit_outbox: grant insert (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail) on team.audit_outbox to {role}"
            ),
            "system_role may select the column id on team.audit_outbox: grant select (id) on team.audit_outbox to system_role",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", "The database is at version 12, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, "nobody"));
        await NothingToChange();
    }

    /// <summary>
    /// The deletion of sign-ins ended over 30 days ago (#615): an instance as the audit entry's
    /// time left it, with an account signed in, takes the trigger's function, the trigger, and the
    /// job runner's right to read a sign-in's two times and to delete one, in one deploy that
    /// changes no row and no right of any role on a table but the runner's, and the next deploy
    /// changes nothing. That state is made by a deploy of this release, less what the deletion adds.
    /// </summary>
    [Fact]
    public async Task AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await Migrate(MigrationFile.Shipped());
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            drop trigger sign_in_delete on account.sign_in;
            drop function account.sign_in_delete();
            revoke select (revoked_at, expires_at), delete on account.sign_in from {Roles.System};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        var rights = await RightsOfOthersOn(look, found, Roles.System);
        var rows = await EveryRowAsync(look);
        Assert.Contains("account.sign_in: {", rows, StringComparison.Ordinal);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        var trigger = Trigger.All.Single(trigger => trigger.Name == "sign_in_delete");
        string[] given =
        [
            $"the function account.sign_in_delete is as written: {Function.All.Single(function => function.Name == "sign_in_delete").Create}",
            .. SystemDeletesSignIns,
            $"account.sign_in has the trigger sign_in_delete, as written: {trigger.Create}",
        ];
        Assert.Equal(
            [.. given, $"The policy script made {given.Length} change(s).", "The catalog test passed.", "The database is at version 12, as the files are."],
            lines
        );
        Assert.Equal(rows, await EveryRowAsync(look));
        Assert.Equal(rights, await RightsOfOthersOn(look, found, Roles.System));
        await NothingToChange();
    }

    /// <summary>
    /// Every right on a table of ours and on each of its columns that a role other than the one
    /// named holds, as one line each: to see that a release changes none but that role's.
    /// </summary>
    private async Task<string> RightsOfOthersOn(NpgsqlDataSource look, string[] tables, string role) =>
        await look.ScalarAsync<string>(
            """
            select string_agg(line, E'\n' order by line) from (
                select format('%s: %s %s by %s', c.oid::regclass, a.grantee::regrole, a.privilege_type, a.grantor::regrole) as line
                from pg_class c cross join lateral aclexplode(c.relacl) a
                where c.oid::regclass::text = any (@tables)
                    and (to_regrole(@role) is null or a.grantee <> to_regrole(@role))
                union all
                select format('%s (%s): %s %s by %s', c.oid::regclass, t.attname, a.grantee::regrole, a.privilege_type, a.grantor::regrole)
                from pg_class c join pg_attribute t on t.attrelid = c.oid cross join lateral aclexplode(t.attacl) a
                where c.oid::regclass::text = any (@tables)
                    and (to_regrole(@role) is null or a.grantee <> to_regrole(@role))
            ) rights
            """,
            Cancel,
            ("tables", tables),
            ("role", role)
        );

    /// <summary>
    /// A passkey's name and a ceremony's account (0009) over the rows of the release before, which
    /// staging's real accounts hold and nothing fills in: an instance at the support list (0008),
    /// with an account whose passkey has signed in, a sign-in ceremony opened and not answered,
    /// and a recovery opened and not finished, takes 0009 in one deploy, with the team's mark
    /// (0010) after it, which changes no row it found (each new column empty on every row) and
    /// gives the sign-in service the update of a passkey's name and, with 0010, of a team's status
    /// and mark. After it the ceremonies are answered as before, a second
    /// passkey is added and named, and the next deploy changes nothing.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtTheSupportListTakesThePasskeyNamesInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (recovery, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(recovery);
        var recovering = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony;
        SignInOpening signingIn;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            signingIn = await new SignInDatabase(database).OpenSignInAsync(
                DateTimeOffset.UtcNow.AddMinutes(5),
                _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                Cancel
            );
        }

        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            alter table account.credential drop column label;
            alter table account.webauthn_ceremony drop column user_id;
            {TeamMarksTakenAway}
            {OperatorAccountsTakenAway}
            revoke select on operator.support_person from {Roles.Master};
            delete from {Migrator.VersionTable} where version >= 9;
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        string[] held = [.. found.Where(table => table != Migrator.VersionTable && table != Migrator.PolicyTable)];
        var rows = await RowsOf(look, held);
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                .. GuardStatusRuleWritten,
                .. MarkFunctionsWritten,
                StatusGiven,
                MasterReadsSupportList,
                .. MarksHeld,
                "Applying 0009_passkey_labels.",
                "Applying 0010_team_deletion.",
                .. OperatorAccountsTaken[..2],
                LabelGiven,
                .. MarkColumnsGiven,
                .. OperatorAccountsTaken[2..].Where(line => line != MasterReadsSupportList),
                .. MarkColumnsRead,
                "The policy script made 74 change(s).",
                "The catalog test passed.",
                "The database is at version 12.",
            ],
            lines
        );
        Assert.Equal(rows, await RowsOf(look, held));
        Assert.Equal(
            "passkeys 1, named 0; ceremonies 4, of an account 0",
            await look.ScalarAsync<string>(
                """
                select format('passkeys %s, named %s; ceremonies %s, of an account %s',
                    (select count(*) from account.credential), (select count(label) from account.credential),
                    (select count(*) from account.webauthn_ceremony), (select count(user_id) from account.webauthn_ceremony))
                """,
                Cancel
            )
        );

        // The release's flows on what the release before left: the ceremony opened before the
        // deploy signs in, a second passkey is added with a name, and the recovery opened before
        // the deploy is finished, which leaves its own passkey alone.
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            Assert.IsType<SignInStep<SignedIn>.Done>(
                await new SignInDatabase(database).FinishSignInAsync(
                    signingIn.Ceremony,
                    (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(alpha.User, alpha.Credential, 2)),
                    new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                    Cancel
                )
            );
        }

        var added = Assert.IsType<SignInStep<PasskeyAdded>.Done>(
            await World.AddPasskeyAsync(cluster, alpha.User, alpha.Credential, RandomNumberGenerator.GetBytes(16), Cancel, "Spare key")
        );
        Assert.Equal((2, "Spare key"), (added.Made.Place, added.Made.Passkeys[1].Name));
        var recovered = RandomNumberGenerator.GetBytes(16);
        Assert.IsType<SignInStep<Recovered>.Done>(await World.FinishRecoveryAsync(cluster, link, recovering, recovered, Cancel));
        Assert.Equal(
            Convert.ToHexStringLower(recovered),
            await look.ScalarAsync<string>("select string_agg(encode(credential_id, 'hex'), ', ') from account.credential where user_id = @user", Cancel, ("user", alpha.User))
        );
        await NothingToChange();
    }

    /// <summary>
    /// What a deploy says as it gives the master tool the read of the support list (0012), on a
    /// table an instance past 0008 holds before the files run: the policy script's first pass
    /// gives it, with the rights on the tables it finds.
    /// </summary>
    private const string MasterReadsSupportList =
        "master_role may select on operator.support_person: grant select on operator.support_person to master_role";

    /// <summary>What a deploy says as it gives the sign-in service the update of a passkey's name (0009).</summary>
    private const string LabelGiven =
        "signin_role may update the column label on account.credential: grant update (label) on account.credential to signin_role";

    /// <summary>
    /// What 0011 and 0012 add, taken away by hand: the master tool's operator accounts and the
    /// operator's actions, which an instance of the release before does not hold.
    /// </summary>
    private const string OperatorAccountsTakenAway =
        "drop table operator.operator_action_address, operator.operator_action; "
        + "drop table operator.operator_ceremony, operator.operator_session, operator.operator_enrolment, operator.operator_credential, operator.operator_account;";

    /// <summary>
    /// What 0010 and this release's policy script add, taken away by hand: the columns of a team's
    /// mark, the trigger that holds its moves with its function, and the sign-in service's update
    /// of a team's status. An instance of the release before holds none of them.
    /// </summary>
    private static string TeamMarksTakenAway => $"""
        {ReleaseBeforesGuard()}
        drop function {Roles.OperatorSchema}.team_status_moves() cascade;
        drop function {Roles.OperatorSchema}.team_mark_audit() cascade;
        drop function {Roles.OperatorSchema}.team_registry_delete() cascade;
        alter table operator.team drop column deleted_at, drop column purge_after, drop column deleted_by;
        revoke update (status) on operator.team from {Roles.SignIn};
        """;

    /// <summary>
    /// The guard's resolve and entry as the release before wrote them: an active team alone
    /// admitted, and no request made read-only.
    /// </summary>
    private static string ReleaseBeforesGuard()
    {
        var resolve = Function.All.Single(function => function.Schema == Roles.GuardSchema && function.Name == "resolve").Create;
        var enter = Function.All.Single(function => function.Schema == Roles.GuardSchema && function.Name == "enter").Create;
        var resolveBefore = Regex.Replace(resolve, @"and \(o\.status = 'active'\s+or \(o\.status = 'deleted'[^;]*\);", "and o.status = 'active';");
        var enterBefore = Regex.Replace(enter, @"\s*-- A team admitted while it is not active.*?end if;", "", RegexOptions.Singleline);
        Assert.NotEqual(resolve, resolveBefore);
        Assert.NotEqual(enter, enterBefore);
        return $"{resolveBefore};\n{enterBefore};";
    }

    /// <summary>
    /// What a deploy says as it writes the guard's status rule (ruling 109) over the release
    /// before's: the resolve that names the statuses it admits, and the entry that makes a request
    /// to a team that is not active read-only.
    /// </summary>
    private static string[] GuardStatusRuleWritten =>
        [
            .. new[] { "resolve", "enter" }.Select(name =>
                $"the function guard.{name} is as written: {Function.All.Single(function => function.Schema == Roles.GuardSchema && function.Name == name).Create}"
            ),
        ];

    /// <summary>What a deploy says as it gives the sign-in service the update of a team's status, a column the registry had before 0010.</summary>
    private const string StatusGiven = "signin_role may update the column status on operator.team: grant update (status) on operator.team to signin_role";

    /// <summary>
    /// What a deploy says as it makes the registry's three triggers, on the registry it finds: the
    /// one that holds the moves of a team's mark, the one that writes their audit rows, and the one
    /// that keeps a registry row the job runner deletes to the end of its purge.
    /// </summary>
    private static string[] MarksHeld =>
        [
            .. new[] { "team_status_moves", "team_mark_audit", "team_registry_delete" }.Select(name =>
                $"operator.team has the trigger {name}, as written: {Trigger.All.Single(trigger => trigger.Name == name).Create}"
            ),
        ];

    /// <summary>
    /// What a deploy says as it writes the three functions of the registry's triggers: the moves of
    /// a mark, their audit rows, and the end of a purge.
    /// </summary>
    private static string[] MarkFunctionsWritten =>
        [
            .. new[] { "team_status_moves", "team_mark_audit", "team_registry_delete" }.Select(name =>
                $"the function operator.{name} is as written: {Function.All.Single(function => function.Name == name).Create}"
            ),
        ];

    /// <summary>What a deploy says as it gives the sign-in service the update of the columns 0010 adds.</summary>
    private static string[] MarkColumnsGiven =>
        [
            .. new[] { "deleted_at", "purge_after", "deleted_by" }.Select(column =>
                $"signin_role may update the column {column} on operator.team: grant update ({column}) on operator.team to signin_role"
            ),
        ];

    /// <summary>The job runner's read of a team person's place on the support list, given once the column is there (0008).</summary>
    private const string SupportPersonRead =
        "system_role may select the column support_person_id on team.person: grant select (support_person_id) on team.person to system_role";

    /// <summary>What a deploy says as it gives the job runner the read of the columns 0010 adds, which its purge reads.</summary>
    private static string[] MarkColumnsRead =>
        [
            .. new[] { "deleted_at", "purge_after", "deleted_by" }.Select(column =>
                $"system_role may select the column {column} on operator.team: grant select ({column}) on operator.team to system_role"
            ),
        ];

    /// <summary>
    /// A team's mark (0010; #433, rulings 107 to 109) over the rows of the release before, which
    /// staging holds: an instance one file before it, with a team, its owner and a driver, an
    /// invitation pending and a team suspended by hand, takes 0010 in one deploy. The policy
    /// script's first pass makes the trigger's function, gives the sign-in service the update of a
    /// team's status and makes the trigger on the registry it finds; its second gives the update
    /// of the new columns; no row is changed and every new column of every row is empty; the rights
    /// on every other table are as they were. After it a team is made, marked and restored, and
    /// the next deploy changes nothing.
    /// </summary>
    [Fact]
    public async Task AnInstanceOfTheReleaseBeforeTakesTheTeamMarksInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            $"""
            update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @bravo;
            insert into team.person (team_id, id, name) values (@team, @person, 'Made-up Invited Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, uuidv7(), 'invited@alpha.example', 'driver', @person, @by, sha256(@person::text::bytea), now() + interval '7 days');
            {TeamMarksTakenAway}
            {OperatorAccountsTakenAway}
            revoke select on operator.support_person from {Roles.Master};
            delete from {Migrator.VersionTable} where version >= 10;
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel,
            ("bravo", bravo.Team),
            ("team", alpha.Team),
            ("person", Guid.CreateVersion7()),
            ("by", alpha.Person)
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        // The support list takes the master tool's read (0012, MasterReadsSupportList) in the same
        // deploy, and no other right changes on it: BeforeTheMasterReadsTheSupportList.
        string[] untouched = [.. found.Where(table => table != "operator.team")];
        var rights = await RightsOn(look, untouched);
        string[] held = [.. found.Where(table => table != Migrator.VersionTable && table != Migrator.PolicyTable)];
        var rows = await RowsOf(look, held);
        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                .. GuardStatusRuleWritten,
                .. MarkFunctionsWritten,
                StatusGiven,
                MasterReadsSupportList,
                .. MarksHeld,
                "Applying 0010_team_deletion.",
                .. OperatorAccountsTaken[..2],
                .. MarkColumnsGiven,
                .. OperatorAccountsTaken[2..].Where(line => line != MasterReadsSupportList),
                .. MarkColumnsRead,
                "The policy script made 73 change(s).",
                "The catalog test passed.",
                "The database is at version 12.",
            ],
            lines
        );
        Assert.Equal(rows, await RowsOf(look, held));
        Assert.Equal(rights, BeforeTheMasterReadsTheSupportList(await RightsOn(look, untouched)));
        Assert.Equal(
            "teams 2, marked 0, suspended 1, invitations pending 1",
            await look.ScalarAsync<string>(
                """
                select format('teams %s, marked %s, suspended %s, invitations pending %s',
                    (select count(*) from operator.team),
                    (select count(*) from operator.team where deleted_at is not null or purge_after is not null or deleted_by is not null),
                    (select count(*) from operator.team where status = 'suspended'),
                    (select count(*) from team.invitation where accepted_at is null and email is not null))
                """,
                Cancel
            )
        );

        // The release's flows on what the release before left: a team made, marked by the sign-in
        // service's role, and restored by its owner with a pass the passkey just made.
        await World.MakeTeamAsync(cluster, "charlie", Cancel);
        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        var pass = World.MadeUp();
        await look.RunAsync(
            "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes')",
            Cancel,
            ("user", alpha.User),
            ("pass", pass)
        );
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            Assert.IsType<SignInStep<MarkMoved>.Done>(await new SignInDatabase(database).RestoreTeamAsync(pass, alpha.Team, Cancel));
        }

        Assert.Equal("active", await look.ScalarAsync<string>("select status from operator.team where id = @id", Cancel, ("id", alpha.Team)));
        await NothingToChange();
    }

    /// <summary>What a deploy says as it takes back the release before's update of a birth date and of a country.</summary>
    private static readonly string[] BirthDateAndCountryTakenBack =
    [
        .. new[] { "birth_date", "country" }.Select(column =>
            $"signin_role may not update the column {column} on account.user_account: revoke update ({column}) on account.user_account from signin_role"
        ),
    ];

    /// <summary>The columns of an account the sign-in service may change.</summary>
    private static Task<string> ChangedBySignIn(NpgsqlDataSource look) =>
        look.ScalarAsync<string>(
            $"""
            select string_agg(a.attname, ', ' order by a.attname) from pg_attribute a
            where a.attrelid = 'account.user_account'::regclass and a.attnum > 0 and not a.attisdropped
                and has_column_privilege('{Roles.SignIn}', a.attrelid, a.attnum, 'update')
            """,
            Cancel
        );

    /// <summary>
    /// The release before let the sign-in service change an account's birth date and its country;
    /// this one does not (no step changes either once declared). An instance at the members
    /// tables, holding both rights as that release left them, has them taken back by the deploy,
    /// by column, which says so; the catalog test passes, the address and the time it was verified
    /// are still the service's to change, and the next deploy changes nothing.
    /// </summary>
    [Fact]
    public async Task TheReleaseBeforesUpdateOfABirthDateAndACountryIsTakenBack()
    {
        await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        Assert.Equal("birth_date, country, email, email_verified_at", await ChangedBySignIn(look));

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal([.. BirthDateAndCountryTakenBack, .. TheSupportListTaken], lines);
        Assert.Equal("email, email_verified_at", await ChangedBySignIn(look));
        await NothingToChange();
    }

    /// <summary>
    /// A right on another column of an account, given by hand, is on no list and withdrawn by
    /// none: the catalog test finds it and the deploy stops whole, the instance at version 6 with
    /// every right as it was, the release before's two among them.
    /// </summary>
    [Fact]
    public async Task AnotherColumnsUpdateGivenByHandStillStopsTheDeploy()
    {
        await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync($"grant update (id) on account.user_account to {Roles.SignIn}", Cancel);
        var rights = await RightsOn(look, ["account.user_account"]);

        var failed = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.Equal(
            "The catalog test refuses the database as this release leaves it, on 1 finding(s): "
                + $"a right on a table that is not on the list: UPDATE (id) on account.user_account to {Roles.SignIn}. Nothing is changed.",
            failed.Message
        );
        Assert.Equal(6, await look.ScalarAsync<int>($"select max(version) from {Migrator.VersionTable}", Cancel));
        Assert.Equal(rights, await RightsOn(look, ["account.user_account"]));
        Assert.Equal("birth_date, country, email, email_verified_at, id", await ChangedBySignIn(look));
    }

    /// <summary>
    /// 0007 beside a change of role of the release before, which serves until the deploy ends,
    /// with real concurrency in both orders. 0007 takes the invitation and then the membership. A
    /// change of role takes the team's lock (the owner's membership) first and the invitations the
    /// member made after it (#433, ruling 104): begun first, it holds the table the deploy waits for
    /// and comes to wait for the one the deploy holds, and the database ends one of the two whole
    /// (40P01); the other ends, and where the deploy was ended the next takes 0007. Begun once the
    /// deploy waits (on a membership a transaction of the test's reads), it waits behind the deploy
    /// and ends after it, on the new table.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangeOfRoleOfTheReleaseBeforeMeetsTheAdminsCheck(bool changeFirst)
    {
        var (alpha, admin) = await AtTheMembersTablesAsync();
        var (viewer, viewerUser) = await World.AddMemberAsync(cluster, alpha, "Made-up Viewer", "viewer", Cancel);
        await using var look = cluster.AsSuperuser();
        await using var holder = await look.OpenConnectionAsync(Cancel);
        var holding = changeFirst ? null : await holder.BeginTransactionAsync(Cancel);
        if (holding is not null)
        {
            await holder.RunAsync("select from team.membership limit 1", Cancel);
        }

        await using var signIn = cluster.As(Logins.SignIn, errorDetail: true);
        await using var connection = await signIn.OpenConnectionAsync(Cancel);
        var changing = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
        Task<List<string>> migrating;
        Task first;
        if (changeFirst)
        {
            await connection.RunAsync(SignInSql.HoldTeam.Text, Cancel, ("team", alpha.Team));
            migrating = Migrate(MigrationFile.Shipped());
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            first = Task.CompletedTask;
        }
        else
        {
            migrating = Migrate(MigrationFile.Shipped());
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            first = connection.RunAsync(SignInSql.HoldTeam.Text, Cancel, ("team", alpha.Team));
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            await holding!.RollbackAsync(Cancel);
            Assert.Equal("The database is at version 12.", (await migrating)[^1]);
        }

        string ended;
        try
        {
            await first;
            await connection.RunAsync(
                SignInSql.ChangeRole.ToString()!,
                Cancel,
                ("team", alpha.Team),
                ("Id", viewer),
                ("User", viewerUser),
                ("Role", "engineer"),
                ("ActorRole", "owner")
            );
            await connection.RunAsync(
                SignInSql.RevokeInvitationsMadeBy.Text,
                Cancel,
                ("team", alpha.Team),
                ("Person", alpha.Person),
                ("Kept", new[] { "admin", "engineer", "driver", "viewer" })
            );
            await changing.CommitAsync(Cancel);
            ended = "committed";
        }
        catch (PostgresException failed)
        {
            ended = failed.SqlState;
        }

        string migrated;
        try
        {
            migrated = (await migrating)[^1];
        }
        catch (MigrationException failed) when (failed.InnerException is PostgresException { SqlState: var state })
        {
            migrated = state;
        }

        if (changeFirst)
        {
            Assert.Contains((ended, migrated), new[] { ("committed", PostgresErrorCodes.DeadlockDetected), (PostgresErrorCodes.DeadlockDetected, "The database is at version 12.") });
        }
        else
        {
            Assert.Equal(("committed", "The database is at version 12."), (ended, migrated));
        }

        Assert.Equal(
            ended == "committed" ? "engineer" : "viewer",
            await look.ScalarAsync<string>("select role from team.membership where id = @id", Cancel, ("id", viewer))
        );
        if (migrated != "The database is at version 12.")
        {
            Assert.Equal(6, await look.ScalarAsync<int>($"select max(version) from {Migrator.VersionTable}", Cancel));
            Assert.Equal("The database is at version 12.", (await Migrate(MigrationFile.Shipped()))[^1]);
        }

        await NothingToChange();
    }

    /// <summary>
    /// A scoped admin, which the release before does not write but 0006's tables allow (by hand),
    /// stops the deploy: 0007 fails whole and the instance stays at version 6, so the rows are
    /// looked at and put right by hand before it is taken.
    /// </summary>
    [Theory]
    [InlineData("update team.membership set scoped = true where id = @admin")]
    [InlineData("update team.invitation set scoped = true where role = 'admin'")]
    public async Task AScopedAdminStopsTheDeployWhole(string statement)
    {
        var (_, admin) = await AtTheMembersTablesAsync();
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(statement, Cancel, ("admin", admin));
        var rows = await EveryRowAsync(look);

        var failed = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.Contains("0007_admin_unscoped failed (23514", failed.Message, StringComparison.Ordinal);
        Assert.Equal(6, await look.ScalarAsync<int>($"select max(version) from {Migrator.VersionTable}", Cancel));
        Assert.Equal(rows, await EveryRowAsync(look));
    }

    /// <summary>
    /// The instance as master 154c2d23bb7d left it, holding what staging holds: an account in a
    /// team (alpha), a team whose one member has gone, with its person (bravo), and a team made
    /// and its owner's invitation pending (charlie, with its link's hash). Made by a deploy of this
    /// release, whose flows write none of 0006's columns, less what master never made: 0006's
    /// columns, their checks and its indexes, its record, the narrowing, the support list and a
    /// person's support person of a later file, and the audit trigger's body as master writes it; under the recorded hash of
    /// master's script.
    /// </summary>
    private async Task<(TeamOf Alpha, TeamOf Bravo, TeamMaking.Made Charlie, byte[] CharlieLink)> AtTheChangeOfAddressAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var link = World.MadeUp();
        TeamMaking.Made charlie;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            charlie = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam("charlie", "Owner of charlie", World.OwnerAddress("charlie"), link, DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        await using var look = cluster.AsSuperuser();
        var audit = Function.All.Single(function => function.Name == "membership_audit");
        await look.RunAsync(
            $"""
            delete from team.membership where team_id = '{bravo.Team}';
            delete from account.user_account where id = '{bravo.User}';
            """,
            Cancel
        );
        await look.RunAsync(
            $"""
            alter table account.user_account drop column birth_date, drop column country;
            drop policy system_read on team.invitation;
            drop policy system_clear on team.invitation;
            alter table team.invitation drop column invited_by, drop column revoked_at, drop column scoped, drop column guardian_consent_at;
            alter table team.membership drop column guardian_consent_at, drop column guardian_consent_by, drop constraint membership_admin_unscoped;
            alter table account.credential drop column label;
            alter table account.webauthn_ceremony drop column user_id;
            drop index team.invitation_team_id_created_at_idx, team.invitation_email_created_at_idx;
            drop table operator.support_person;
            alter table team.person drop column support_person_id;
            {TeamMarksTakenAway}
            {OperatorAccountsTakenAway}
            delete from {Migrator.VersionTable} where version >= 6;
            {(audit with { Body = MastersMembershipAudit }).Create};
            revoke update on account.user_account from {Roles.SignIn};
            grant update on account.user_account to {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of 154c2d23bb7d';
            """,
            Cancel
        );
        return (alpha, bravo, charlie, link);
    }

    // The release before 0006's statements that it changes, as that release sends them.
    private const string MastersInvitationToAccept = """
        select i.id, i.email, i.role, p.name as person_name, o.name as team_name
        from team.invitation i
        join team.person p on p.team_id = @team and p.id = i.person_id and p.removed_at is null
        join operator.team o on o.id = @team and o.status = 'active'
        where i.team_id = @team and i.token_hash = @TokenHash and i.accepted_at is null and i.expires_at > now()
            and i.email is not null
            and not exists (select from account.user_account u where u.email = i.email)
        """;

    private const string MastersCloseInvitation = """
        update team.invitation set accepted_at = now(), email = null
        where team_id = @team and id = @Invitation and accepted_at is null and expires_at > now()
            and email is not null and person_id is not null
        returning old.email, role, person_id
        """;

    private const string MastersMakeAccount =
        "insert into account.user_account (id, email, email_verified_at) values (@Id, @Email, now()) on conflict (email) do nothing returning id";

    private const string MastersMakeMembership =
        "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @Id, @Person, @User, @Role)";

    private const string MastersPendingInvitationOfAddress = """
        select exists (
            select from team.invitation
            where email = @Email and accepted_at is null and expires_at > now()
        ) as is_taken
        """;

    /// <summary>One statement of the release before, with its arguments.</summary>
    private sealed record Sent(string Text, params (string Name, object Value)[] Arguments);

    /// <summary>
    /// A transaction of the release before 0006, in the order it sends its statements: an
    /// acceptance of charlie's invitation; make-team for a new team; a pick of alpha's team by
    /// alpha's pass; an address change asked by alpha. The statements this release changes are
    /// sent as master's text; the rest are the same in both.
    /// </summary>
    private static Sent[] TransactionOf(string transaction, TeamOf alpha, TeamMaking.Made charlie, byte[] link)
    {
        var (account, delta) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        return transaction switch
        {
            "acceptance" =>
            [
                new(MastersInvitationToAccept, ("team", charlie.Team), ("TokenHash", link)),
                new(MastersCloseInvitation, ("team", charlie.Team), ("Invitation", charlie.Invitation)),
                new(MastersMakeAccount, ("Id", account), ("Email", World.OwnerAddress("charlie"))),
                new(
                    MastersMakeMembership,
                    ("team", charlie.Team),
                    ("Id", Guid.CreateVersion7()),
                    ("Person", charlie.Person),
                    ("User", account),
                    ("Role", "owner")
                ),
            ],
            "make-team" =>
            [
                new(MastersPendingInvitationOfAddress, ("Email", World.OwnerAddress("delta"))),
                new(SignInSql.AccountOfAddress.Text, ("Email", World.OwnerAddress("delta"))),
                new(SignInSql.MakeRegistryRow.Text, ("team", delta), ("Name", "delta")),
                new(SignInSql.MakeAnchor.Text, ("team", delta)),
            ],
            "pick-team" =>
            [
                new(SignInSql.ShareAccount.Text, ("Id", alpha.User)),
                new(SignInSql.LiveMembership.Text, ("team", alpha.Team), ("User", alpha.User)),
            ],
            "address change" =>
            [
                new(SignInSql.HoldAccount.Text, ("Id", alpha.User)),
                new(MastersPendingInvitationOfAddress, ("Email", "new@alpha.example")),
                new(SignInSql.AccountOfAddress.Text, ("Email", "new@alpha.example")),
            ],
            _ => throw new ArgumentException(transaction, nameof(transaction)),
        };
    }

    /// <summary>
    /// 0006 beside a transaction of the release before it, which serves until the deploy ends: the
    /// transaction sends its first statement, the deploy comes to wait on a lock it took, and the
    /// transaction goes on. 0006 alters the account, the invitation and then the membership. A pick
    /// of a team holds the account and reads the membership after it, an address change holds the
    /// account and reads the invitation after it, and an acceptance that starts before the deploy
    /// reads the invitation and the account in its first statement: each ends, and the deploy after
    /// it. make-team reads the invitation and then the account: it meets the deploy holding the
    /// table the deploy waits for and waiting for one the deploy holds, so the database ends one of
    /// the two whole (40P01), nothing of it is left, the other ends, and the next deploy takes 0006
    /// and 0007.
    /// An acceptance that starts between the deploy's first two alters can meet it in a deadlock
    /// the same way; it is not held here.
    /// </summary>
    [Theory]
    [InlineData("acceptance", false)]
    [InlineData("make-team", true)]
    [InlineData("pick-team", false)]
    [InlineData("address change", false)]
    public async Task ATransactionOfTheReleaseBeforeMeetsTheUpgrade(string transaction, bool deadlock)
    {
        var (alpha, _, charlie, link) = await AtTheChangeOfAddressAsync();
        var statements = TransactionOf(transaction, alpha, charlie, link);
        await using var signIn = cluster.As(Logins.SignIn, errorDetail: true);
        await using var connection = await signIn.OpenConnectionAsync(Cancel);
        var before = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
        await connection.RunAsync(statements[0].Text, Cancel, statements[0].Arguments);

        var migrating = Migrate(MigrationFile.Shipped());
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        string ended;
        try
        {
            foreach (var statement in statements.Skip(1))
            {
                await connection.RunAsync(statement.Text, Cancel, statement.Arguments);
            }

            await before.CommitAsync(Cancel);
            ended = "committed";
        }
        catch (PostgresException failed)
        {
            ended = failed.SqlState;
        }

        string migrated;
        try
        {
            migrated = (await migrating)[^1];
        }
        catch (MigrationException failed) when (failed.InnerException is PostgresException { SqlState: var state })
        {
            migrated = state;
        }

        if (deadlock)
        {
            Assert.Contains((ended, migrated), new[] { ("committed", PostgresErrorCodes.DeadlockDetected), (PostgresErrorCodes.DeadlockDetected, "The database is at version 12.") });
        }
        else
        {
            Assert.Equal(("committed", "The database is at version 12."), (ended, migrated));
        }

        await using var look = cluster.AsSuperuser();
        if (transaction == "make-team")
        {
            Assert.Equal(
                ended == "committed" ? 1L : 0L,
                await look.ScalarAsync<long>("select count(*) from operator.team where name = 'delta'", Cancel)
            );
        }

        if (migrated != "The database is at version 12.")
        {
            Assert.Equal(
                "version 5, no birth date",
                await look.ScalarAsync<string>(
                    $"""
                    select format('version %s, %s', (select max(version) from {Migrator.VersionTable}),
                        case when exists (select from pg_attribute where attrelid = 'account.user_account'::regclass and attname = 'birth_date')
                            then 'a birth date' else 'no birth date' end)
                    """,
                    Cancel
                )
            );
            Assert.Equal("The database is at version 12.", (await Migrate(MigrationFile.Shipped()))[^1]);
        }

        await NothingToChange();
    }

    /// <summary>
    /// An acceptance of the release before 0006 that comes once the deploy has altered the account
    /// and the invitation and waits for the membership, which a transaction of the test's holds:
    /// the acceptance comes to wait for the invitation. Let go,
    /// the deploy ends, and the acceptance, its statements sent as master sends them, ends on the
    /// new tables: the account, the membership, the invitation accepted.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceOfTheReleaseBeforeThatComesDuringTheUpgradeWaitsAndEnds()
    {
        var (alpha, _, charlie, link) = await AtTheChangeOfAddressAsync();
        var statements = TransactionOf("acceptance", alpha, charlie, link);
        await using var look = cluster.AsSuperuser();
        await using var holder = await look.OpenConnectionAsync(Cancel);
        var holding = await holder.BeginTransactionAsync(Cancel);
        await holder.RunAsync("select from team.membership limit 1", Cancel);

        var migrating = Migrate(MigrationFile.Shipped());
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        await using var signIn = cluster.As(Logins.SignIn, errorDetail: true);
        await using var connection = await signIn.OpenConnectionAsync(Cancel);
        var accepting = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync($"set local role {Roles.SignIn}", Cancel);
        // Whatever fails below, the acceptance's statement waiting on the deploy is cancelled
        // before the connections are closed, so that the test ends rather than waits on it.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var first = connection.RunAsync(statements[0].Text, stop.Token, statements[0].Arguments);
        try
        {
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            await holding.RollbackAsync(Cancel);

            Assert.Equal("The database is at version 12.", (await migrating.WaitAsync(TimeSpan.FromMinutes(2), Cancel))[^1]);
            await first.WaitAsync(TimeSpan.FromMinutes(2), Cancel);
            foreach (var statement in statements.Skip(1))
            {
                await connection.RunAsync(statement.Text, stop.Token, statement.Arguments);
            }

            await accepting.CommitAsync(Cancel);
        }
        finally
        {
            if (!first.IsCompleted)
            {
                await stop.CancelAsync();
            }
        }

        Assert.Equal(
            "accepted, 2 accounts, 2 memberships",
            await look.ScalarAsync<string>(
                """
                select format('%s, %s accounts, %s memberships',
                    (select case when accepted_at is not null then 'accepted' end from team.invitation where id = @id),
                    (select count(*) from account.user_account),
                    (select count(*) from team.membership))
                """,
                Cancel,
                ("id", charlie.Invitation)
            )
        );
        await NothingToChange();
    }

    /// <summary>The membership audit trigger's body as master 154c2d23bb7d writes it.</summary>
    private const string MastersMembershipAudit = """

        declare
            m record;
            what text;
        begin
            if tg_op = 'DELETE' then
                -- A purge deletes the team's anchor row and everything under it: there is
                -- no team left to tell.
                if not exists (select from team.team t where t.team_id = old.team_id) then
                    return null;
                end if;
                m := old;
                what := 'membership removed';
            elsif tg_op = 'INSERT' then
                m := new;
                what := 'membership made';
            else
                m := new;
                what := 'membership changed';
            end if;
            insert into team.audit_outbox (team_id, actor_id, actor_kind, action, target_id, target_kind, detail)
            values (
                m.team_id,
                nullif(current_setting('audit.actor_id', true), '')::uuid,
                coalesce(nullif(current_setting('audit.actor_kind', true), ''), 'database role ' || current_user),
                what,
                m.id,
                'membership',
                concat_ws(
                    ', ',
                    'user ' || m.user_id,
                    'role ' || m.role,
                    case when m.scoped then 'scoped' end,
                    'until ' || m.ends_at,
                    'support: ' || m.support_reason,
                    case when m.by_operator then 'by the operator' end
                )
            );
            return null;
        end

        """;

    /// <summary>The columns 0006, 0008, 0009 and 0010 add, by table: null, or false, on every row they find.</summary>
    private static readonly Dictionary<string, string[]> ColumnsAdded = new()
    {
        ["account.user_account"] = ["birth_date", "country"],
        ["team.invitation"] = ["invited_by", "revoked_at", "scoped", "guardian_consent_at"],
        ["team.membership"] = ["guardian_consent_at", "guardian_consent_by"],
        // 0008's and 0009's, which the same path takes.
        ["team.person"] = ["support_person_id"],
        ["account.credential"] = ["label"],
        ["account.webauthn_ceremony"] = ["user_id"],
        // 0010's, which the same path takes.
        ["operator.team"] = ["deleted_at", "purge_after", "deleted_by"],
    };

    /// <summary>
    /// Every row of the tables given, but for the columns 0006, 0008, 0009 and 0010 add to that table, as one
    /// line each: to see that a release changes no row it found.
    /// </summary>
    private async Task<string> RowsOf(NpgsqlDataSource look, string[] tables)
    {
        var lines = new List<string>();
        foreach (var table in tables)
        {
            lines.Add(
                await look.ScalarAsync<string>(
                    $"""
                    select format('{table}: %s', coalesce(string_agg(row::text, E'\n' order by row::text), ''))
                    from (select to_jsonb(t) - @added as row from {table} t) rows
                    """,
                    Cancel,
                    ("added", ColumnsAdded.GetValueOrDefault(table, []))
                )
            );
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Staging's path to the guard's two further conditions and the team's name (#434 B2): the
    /// instance as master 43e24b48b8bc left it (version 3; its scripts recorded, which are
    /// 9b705c220be2's; resolve without the last use or the person; no team_name; the guard given
    /// nothing on people) takes them in one deploy with no file: the guard leaves them to the
    /// migration, whose first pass replaces resolve in place, makes team_name and says who runs
    /// it, and gives the guard the people, and the next deploy changes nothing. That state is made
    /// by a deploy of this release, less what master never made.
    /// </summary>
    [Fact]
    public async Task AnInstanceAtTheSignInTablesTakesTheGuardsSecondStageInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        var resolve = Function.All.Single(function => function.Name == "resolve");
        var teamName = Function.All.Single(function => function.Name == "team_name");
        await look.RunAsync(
            $"""
            set role {Roles.GuardOwner};
            create or replace function guard.resolve({resolve.Arguments}) returns record language plpgsql stable security definer
                set search_path = pg_catalog, pg_temp as $$
            begin
                if hash is null or octet_length(hash) <> 32 then
                    return;
                end if;
                select s.team_id, m.person_id, m.role, m.scoped,
                       coalesce(s.asserted_at > clock_timestamp() - interval '5 minutes', false), s.id
                  into team_id, person_id, role, scoped, fresh, sign_in_id
                  from account.sign_in s
                  join team.membership m on m.team_id = s.team_id and m.user_id = s.user_id
                  join operator.team o on o.id = s.team_id
                 where s.credential_hash = hash
                   and s.revoked_at is null
                   and s.expires_at > clock_timestamp()
                   and (m.ends_at is null or m.ends_at > clock_timestamp())
                   and o.status = 'active';
            end
            $$;
            drop function guard.team_name();
            reset role;
            drop policy guard_p on team.person;
            revoke select on team.person from {Roles.GuardOwner};
            update {Migrator.PolicyTable} set hash = 'the policy script of 9b705c220be2';
            """,
            Cancel
        );

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                $"the function guard.resolve is as written: {resolve.Create}",
                $"the function guard.team_name is as written: {teamName.Create}",
                TeamNameMayRun,
                "team.person has the policy guard_p, as written: create policy guard_p on team.person for select to guard_owner using (true)",
                "guard_owner may select on team.person: grant select on team.person to guard_owner",
                "The policy script made 5 change(s).",
                "The catalog test passed.",
                $"The database is at version {MigrationFile.Shipped().Count}, as the files are.",
            ],
            lines
        );
        Assert.Equal(Policies.Hash(Script), await look.ScalarAsync<string>($"select hash from {Migrator.PolicyTable}", Cancel));
        await NothingToChange();
    }

    /// <summary>
    /// Staging's and production's path to the narrowed rights on memberships and sign-ins (the
    /// review before production, P3-1): an instance as the release before left it (its policy
    /// script recorded, which gave the sign-in service the update of a membership's and a
    /// sign-in's every column, and none of a column's; rows in the tables) takes them in one
    /// deploy, with no file to apply: the policy script takes each whole right back and gives the
    /// columns the statements write, the same rights a new instance is given; no row and no other
    /// right is changed; every statement of the sign-in service is planned under its role, and its
    /// flows that write a membership and end a sign-in run; and the next deploy changes nothing.
    /// </summary>
    [Fact]
    public async Task AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, alpha, "Made-up Driver", "driver", Cancel);
        await using var look = cluster.AsSuperuser();
        string[] changed = ["account.sign_in", "team.membership"];
        var given = await RightsOn(look, changed);
        await look.RunAsync(
            $"""
            revoke update (role, scoped, guardian_consent_at, guardian_consent_by) on team.membership from {Roles.SignIn};
            revoke update (revoked_at) on account.sign_in from {Roles.SignIn};
            grant update on team.membership to {Roles.SignIn};
            grant update on account.sign_in to {Roles.SignIn};
            update {Migrator.PolicyTable} set hash = 'the policy script of the release before';
            """,
            Cancel
        );
        Assert.Equal(
            $"{Roles.SignIn}=arwd/{Roles.Migrator}; {Roles.SignIn}=arwd/{Roles.Migrator}; columns none",
            await look.ScalarAsync<string>(
                $"""
                select format('%s; %s; columns %s',
                    (select string_agg(a::text, ',') from pg_class c cross join lateral unnest(c.relacl) a
                        where c.oid = 'account.sign_in'::regclass and a::text like '{Roles.SignIn}=%'),
                    (select string_agg(a::text, ',') from pg_class c cross join lateral unnest(c.relacl) a
                        where c.oid = 'team.membership'::regclass and a::text like '{Roles.SignIn}=%'),
                    (select coalesce(nullif(count(*), 0)::text, 'none') from pg_attribute a cross join lateral unnest(a.attacl) x
                        where a.attrelid in ('account.sign_in'::regclass, 'team.membership'::regclass) and x::text like '{Roles.SignIn}=%'))
                """,
                Cancel
            )
        );
        var found = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
            """,
            Cancel
        );
        string[] untouched = [.. found.Where(table => !changed.Contains(table))];
        var rightsBefore = await RightsOn(look, untouched);
        string[] held = [.. found.Where(table => table != Migrator.VersionTable && table != Migrator.PolicyTable)];
        var rowsBefore = await RowsOf(look, held);

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);

        var lines = await Migrate(MigrationFile.Shipped());

        string[] made =
        [
            "signin_role may not update the whole of team.membership: revoke update on team.membership from signin_role",
            "signin_role may not update the whole of account.sign_in: revoke update on account.sign_in from signin_role",
            "signin_role may update the column revoked_at on account.sign_in: grant update (revoked_at) on account.sign_in to signin_role",
            .. new[] { "role", "scoped", "guardian_consent_at", "guardian_consent_by" }.Select(column =>
                $"signin_role may update the column {column} on team.membership: grant update ({column}) on team.membership to signin_role"
            ),
        ];
        Assert.Equal(
            [
                .. made,
                $"The policy script made {made.Length} change(s).",
                "The catalog test passed.",
                $"The database is at version {MigrationFile.Shipped().Count}, as the files are.",
            ],
            lines
        );
        Assert.Equal(given, await RightsOn(look, changed));
        Assert.Equal(rightsBefore, await RightsOn(look, untouched));
        Assert.Equal(rowsBefore, await RowsOf(look, held));

        // The sign-in service as it is: every statement planned under its role, and the flows that
        // write a membership (a team made and joined, a role changed) and end a sign-in (a
        // recovery, which ends every sign-in of the account) run.
        Assert.Empty(await MembersTablesTests.RefusedToTheSignInServiceAsync(cluster, Cancel));
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.AddMemberAsync(cluster, bravo, "Made-up Engineer", "engineer", Cancel);
        await World.RecoverAsync(cluster, World.OwnerAddress("bravo"), RandomNumberGenerator.GetBytes(16), Cancel);
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>("select count(*) from account.sign_in where user_id = @user and revoked_at is null", Cancel, ("user", bravo.User))
        );
        await NothingToChange();
    }

    /// <summary>
    /// What a hand might change between deploys, each put back by the guard under the recorded
    /// script, with the line that puts it back. Done as the server's superuser.
    /// </summary>
    public static readonly TheoryData<string, string[]> ChangedByHand = new()
    {
        {
            "alter table team.person disable row level security",
            ["row-level security is on on every team table: alter table team.person enable row level security"]
        },
        {
            "alter table team.person no force row level security",
            ["row-level security is forced, the tables' owner included on every team table: alter table team.person force row level security"]
        },
        {
            "drop policy guard_p on team.membership",
            ["team.membership has the policy guard_p, as written: create policy guard_p on team.membership for select to guard_owner using (true)"]
        },
        {
            // Every sign-in would be refused: the guard would find no member's person.
            "drop policy guard_p on team.person",
            ["team.person has the policy guard_p, as written: create policy guard_p on team.person for select to guard_owner using (true)"]
        },
        {
            "revoke select on team.person from guard_owner",
            ["guard_owner may select on team.person: grant select on team.person to guard_owner"]
        },
        {
            "alter policy team_p on team.person using (true)",
            [
                "every team table has the policy team_p, as written: drop policy team_p on team.person",
                "every team table has the policy team_p, as written: create policy team_p on team.person for all to team_role "
                    + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
            ]
        },
        {
            "alter policy team_p on team.audit_outbox to public",
            [
                "every team table has the policy team_p, as written: drop policy team_p on team.audit_outbox",
                "every team table has the policy team_p, as written: create policy team_p on team.audit_outbox for all to team_role "
                    + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))",
            ]
        },
        {
            // The web server's role would read every team's people.
            "alter policy signin_read on team.person to signin_role, team_role",
            [
                "team.person has the policy signin_read, as written: drop policy signin_read on team.person",
                "team.person has the policy signin_read, as written: create policy signin_read on team.person for select to signin_role using (true)",
            ]
        },
        {
            "revoke select on team.person from team_role",
            ["team_role may select on every table of team with no column withheld: grant select on team.person to team_role"]
        },
        {
            "revoke select (email) on team.invitation from team_role",
            ["team_role may select every column but token_hash on team.invitation: grant select (email) on team.invitation to team_role"]
        },
        {
            // Every team's invitations could no longer be accepted.
            "drop policy signin_p on team.invitation",
            ["team.invitation has the policy signin_p, as written: create policy signin_p on team.invitation for all to signin_role using (true) with check (true)"]
        },
        {
            "revoke update (used_at) on account.auth_code from signin_role",
            ["signin_role may update the column used_at on account.auth_code: grant update (used_at) on account.auth_code to signin_role"]
        },
        {
            "revoke update (name) on team.person from team_role",
            [
                "team_role may update every column but a row's team on every table of team the web server writes: "
                    + "grant update (name) on team.person to team_role",
            ]
        },
        {
            "revoke insert on account.sign_in from signin_role",
            ["signin_role may insert on account.sign_in: grant insert on account.sign_in to signin_role"]
        },
        {
            // A stamp that never changes keeps a request's entry alive into the next transaction.
            "create or replace function guard.stamp() returns text language plpgsql stable security invoker "
                + "set search_path = pg_catalog, pg_temp as $$ begin return '00000000000000000000|'; end $$",
            [$"the function guard.stamp is as written: {Function.All.Single(function => function.Name == "stamp").Create}"]
        },
        {
            "alter function guard.resolve(bytea) security invoker",
            [$"the function guard.resolve is as written: {Function.All.Single(function => function.Name == "resolve").Create}"]
        },
        {
            "alter function guard.team_id() reset search_path",
            [$"the function guard.team_id is as written: {Function.All.Single(function => function.Name == "team_id").Create}"]
        },
        {
            "alter function team.membership_audit() security definer",
            [
                "the function team.membership_audit is as written: "
                    + Function.All.Single(function => function.Name == "membership_audit").Create,
            ]
        },
        {
            "grant execute on function guard.resolve(bytea) to public",
            [
                "nobody runs a function of guard_owner's without being named: revoke all on function guard.resolve(hash bytea, "
                    + "OUT team_id uuid, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean, OUT sign_in_id uuid) from public",
            ]
        },
        {
            "revoke execute on function guard.enter(bytea) from team_role",
            [
                "each role runs the functions of guard_owner's that name it: grant execute on function "
                    + "guard.enter(hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean) to team_role",
            ]
        },
        {
            // The web server could not say which team it entered.
            "revoke execute on function guard.team_name() from team_role",
            [TeamNameMayRun]
        },
        {
            "alter table team.person alter column name set statistics 100",
            ["no statistics are gathered on a column of a team table: alter table team.person alter column name set statistics 0"]
        },
        {
            "drop trigger membership_audit on team.membership",
            [$"team.membership has the trigger membership_audit, as written: {Trigger.All.Single(trigger => trigger.Name == "membership_audit").Create}"]
        },
        {
            "alter table team.membership disable trigger membership_one_owner",
            [
                "team.membership has the trigger membership_one_owner, as written: drop trigger membership_one_owner on team.membership",
                "team.membership has the trigger membership_one_owner, as written: "
                    + Trigger.All.Single(trigger => trigger.Name == "membership_one_owner").Create,
            ]
        },
        {
            "alter default privileges for role guard_owner grant execute on functions to public",
            [
                "a function guard_owner makes can be run by nobody until it says who: "
                    + "alter default privileges revoke execute on functions from public",
            ]
        },
        {
            // Every policy that calls it goes with it, and all come back.
            "drop function guard.team_id() cascade",
            [
                $"the function guard.team_id is as written: {Function.All.Single(function => function.Name == "team_id").Create}",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.team_id() to team_role",
                .. new[] { "audit_outbox", "invitation", "membership", "person", "team" }.Select(table =>
                    $"every team table has the policy team_p, as written: create policy team_p on team.{table} for all to team_role "
                    + "using (team_id = (select guard.team_id())) with check (team_id = (select guard.team_id()))"
                ),
            ]
        },
        {
            "create function guard.extra() returns integer language sql as 'select 1'; alter function guard.extra() owner to guard_owner",
            ["guard_owner has no function but the listed ones: drop function guard.extra()"]
        },
        {
            // An index made by hand is given no statistics either.
            "create index person_name_lower on team.person (team_id, lower(name))",
            [
                "no statistics are gathered on an expression of a team table's index: "
                    + "alter index team.person_name_lower alter column 2 set statistics 0",
            ]
        },
        {
            "revoke usage on schema guard from team_role",
            ["each role that works in a schema of guard_owner's may use it: grant usage on schema guard to team_role"]
        },
        // The support reader's way in (#434 B9).
        {
            "drop policy support_p on team.person",
            [
                "every team table has the policy support_p, as written: create policy support_p on team.person for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))",
            ]
        },
        {
            // The reader would read every team's memberships.
            "alter policy support_p on team.membership using (true)",
            [
                "every team table has the policy support_p, as written: drop policy support_p on team.membership",
                "every team table has the policy support_p, as written: create policy support_p on team.membership for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))",
            ]
        },
        {
            // The web server's role would read the team the reader entered.
            "alter policy support_p on team.person to support_role, team_role",
            [
                "every team table has the policy support_p, as written: drop policy support_p on team.person",
                "every team table has the policy support_p, as written: create policy support_p on team.person for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))",
            ]
        },
        {
            "revoke select on team.audit_outbox from support_role",
            ["support_role may select on every table of team with no column withheld: grant select on team.audit_outbox to support_role"]
        },
        {
            "revoke select (email) on team.invitation from support_role",
            ["support_role may select every column but token_hash on team.invitation: grant select (email) on team.invitation to support_role"]
        },
        {
            "revoke usage on schema team from support_role",
            ["each role that works in a schema of migrator's may use it: grant usage on schema team to support_role"]
        },
        {
            // An entry that never ends, and one read in the transaction that made it.
            "create or replace function guard.support_team_id() returns uuid language sql stable security definer "
                + "set search_path = pg_catalog, pg_temp as $$ select team_id from operator.support_entry "
                + "where login = session_user::text order by entered_at desc limit 1 $$",
            [$"the function guard.support_team_id is as written: {Function.All.Single(function => function.Name == "support_team_id").Create}"]
        },
        {
            // Entered with no row in the team's outbox.
            "create or replace function guard.support_enter(team uuid, reason text) returns void language plpgsql volatile "
                + "security definer set search_path = pg_catalog, pg_temp as $$ begin "
                + "insert into operator.support_entry (team_id, reason, login, entered_at, ends_at) "
                + "values (team, reason, session_user, clock_timestamp(), clock_timestamp() + interval '1 hour'); end $$",
            [$"the function guard.support_enter is as written: {Function.All.Single(function => function.Name == "support_enter").Create}"]
        },
        {
            "alter function guard.support_enter(uuid, text) security invoker",
            [$"the function guard.support_enter is as written: {Function.All.Single(function => function.Name == "support_enter").Create}"]
        },
        {
            "revoke execute on function guard.support_enter(uuid, text) from support_role",
            [
                "each role runs the functions of guard_owner's that name it: grant execute on function "
                    + "guard.support_enter(team uuid, reason text) to support_role",
            ]
        },
        {
            // Every policy that calls it goes with it, and all come back.
            "drop function guard.support_team_id() cascade",
            [
                $"the function guard.support_team_id is as written: {Function.All.Single(function => function.Name == "support_team_id").Create}",
                "each role runs the functions of guard_owner's that name it: grant execute on function guard.support_team_id() to support_role",
                .. new[] { "audit_outbox", "invitation", "membership", "person", "team" }.Select(table =>
                    $"every team table has the policy support_p, as written: create policy support_p on team.{table} for select to support_role "
                    + "using (team_id = (select guard.support_team_id()))"
                ),
            ]
        },
        {
            "drop policy guard_insert on team.audit_outbox",
            [
                "team.audit_outbox has the policy guard_insert, as written: create policy guard_insert on team.audit_outbox "
                    + "for insert to guard_owner with check (true)",
            ]
        },
        {
            "revoke insert on team.audit_outbox from guard_owner",
            ["guard_owner may insert every column but at on team.audit_outbox: grant insert (team_id, id, actor_id, actor_kind, action, target_id, target_kind, detail) on team.audit_outbox to guard_owner"]
        },
        {
            "revoke select, insert on operator.support_entry from guard_owner",
            [
                "guard_owner may select on operator.support_entry: grant select on operator.support_entry to guard_owner",
                "guard_owner may insert on operator.support_entry: grant insert on operator.support_entry to guard_owner",
            ]
        },
        {
            // The sign-in service would change every column of an account: the right withdrawn is
            // taken back, which takes its two columns with it, and they are given again.
            "grant update on account.user_account to signin_role",
            [
                "signin_role may not update the whole of account.user_account: revoke update on account.user_account from signin_role",
                .. new[] { "email", "email_verified_at" }.Select(column =>
                    $"signin_role may update the column {column} on account.user_account: grant update ({column}) on account.user_account to signin_role"
                ),
            ]
        },
        {
            // The sign-in service would change every column of a membership, or of a sign-in: the
            // right withdrawn is taken back, and the columns its statements write given again.
            "grant update on team.membership to signin_role",
            [
                "signin_role may not update the whole of team.membership: revoke update on team.membership from signin_role",
                .. new[] { "role", "scoped", "guardian_consent_at", "guardian_consent_by" }.Select(column =>
                    $"signin_role may update the column {column} on team.membership: grant update ({column}) on team.membership to signin_role"
                ),
            ]
        },
        {
            "grant update on account.sign_in to signin_role",
            [
                "signin_role may not update the whole of account.sign_in: revoke update on account.sign_in from signin_role",
                "signin_role may update the column revoked_at on account.sign_in: grant update (revoked_at) on account.sign_in to signin_role",
            ]
        },
        {
            "revoke update (revoked_at) on team.invitation from signin_role",
            ["signin_role may update the column revoked_at on team.invitation: grant update (revoked_at) on team.invitation to signin_role"]
        },
    };

    [Theory]
    [MemberData(nameof(ChangedByHand))]
    public async Task AChangeByHandIsPutBackByTheGuardAndFailsTheRun(string planted, string[] putBack)
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(planted, Cancel);
        }

        var (passed, lines) = await RunGuard();

        Assert.False(passed);
        Assert.Equal(RolesUnchanged, lines[^2]);
        Assert.Equal(
            $"{PutBack}{lines.Count - 2} change(s) made by hand are put back. This run stops; start it again.",
            lines[^1]
        );
        Assert.Equal(putBack, lines[..^2]);

        // The run started again passes, and the next deploy finds nothing to change.
        await NothingToChange();

        // And a request entered for one team sees its own rows in every team table, and none of
        // the other team's, which are there.
        const string Counted =
            "select format('%s own, %s other', count(*) filter (where team_id = @a), count(*) filter (where team_id <> @a)) from team.{0}";
        await using var look = cluster.AsSuperuser();
        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            // A team has one row in each table, and two audit rows: the team made, the owner's
            // membership.
            var rows = table == "audit_outbox" ? 2 : 1;
            Assert.Equal(
                $"team.{table}: {rows} own, {rows} other",
                $"team.{table}: {await look.ScalarAsync<string>(string.Format(Counted, table), Cancel, ("a", a.Team))}"
            );
            var seen = await World.AsServerAsync(
                cluster,
                a.Hash,
                connection => connection.ScalarAsync<string>(string.Format(Counted, table), Cancel, ("a", a.Team)),
                Cancel
            );
            Assert.Equal($"team.{table}: {rows} own, 0 other", $"team.{table}: {seen}");
        }

        // The support reader, entered for the same team, sees its rows and none of the other's
        // (the entry has added one to the team's outbox).
        await using var readers = cluster.As(TestCluster.Reader, errorDetail: true);
        await using var reader = await readers.OpenConnectionAsync(Cancel);
        await World.EnterAsReaderAsync(reader, a.Team, Cancel);
        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            var own = table == "audit_outbox" ? 3 : 1;
            var seen = await World.AsReaderAsync(
                reader,
                connection => connection.ScalarAsync<string>(string.Format(Counted, table), Cancel, ("a", a.Team)),
                Cancel
            );
            Assert.Equal($"team.{table}: {own} own, 0 other", $"team.{table}: {seen}");
        }
    }

    /// <summary>
    /// A release that changes a function: the script's hash is new, so the guard leaves the
    /// differences to the migration, which drops a function of ours the list no longer names
    /// (what a change of arguments leaves behind) and replaces one whose body differs.
    /// </summary>
    [Fact]
    public async Task AReleaseDropsAFunctionTheListNoLongerNamesAndReplacesOneWhoseBodyDiffers()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        // As the earlier release left them: touch with the arguments it had then, and a stamp
        // as it was written then.
        await look.RunAsync(
            $"""
            set role {Roles.GuardOwner};
            create function guard.touch(which uuid, at timestamptz) returns void language plpgsql volatile security definer
                set search_path = pg_catalog, pg_temp as $$ begin end $$;
            create or replace function guard.stamp() returns text language plpgsql stable security invoker
                set search_path = pg_catalog, pg_temp as $$ begin return to_char(now(), 'YYYYMMDDHH24MISSUS') || '|'; end $$;
            reset role;
            update {Migrator.PolicyTable} set hash = 'an earlier script';
            """,
            Cancel
        );

        var guard = await RunGuard();
        Assert.True(guard.Passed);
        Assert.Equal([RolesUnchanged, PoliciesChanged], guard.Lines);
        Assert.Equal(2L, await look.ScalarAsync<long>("select count(*) from pg_proc where proname = 'touch'", Cancel));

        var lines = await Migrate(MigrationFile.Shipped());

        Assert.Equal(
            [
                "guard_owner has no function but the listed ones: drop function guard.touch(which uuid, at timestamp with time zone)",
                $"the function guard.stamp is as written: {Function.All.Single(function => function.Name == "stamp").Create}",
                "The policy script made 2 change(s).",
                "The catalog test passed.",
                $"The database is at version {MigrationFile.Shipped().Count}, as the files are.",
            ],
            lines
        );
        Assert.Equal(
            "touch(which uuid)",
            await look.ScalarAsync<string>(
                "select string_agg(proname || '(' || pg_get_function_arguments(oid) || ')', ', ') from pg_proc where proname = 'touch'",
                Cancel
            )
        );
        Assert.Equal(Policies.Hash(Script), await look.ScalarAsync<string>($"select hash from {Migrator.PolicyTable}", Cancel));
        await NothingToChange();
    }

    /// <summary>
    /// A function the policies call cannot be dropped to change its result: a release that would
    /// do so fails with the database's own refusal and changes nothing, rather than leaving the
    /// team tables without their policy.
    /// </summary>
    [Fact]
    public async Task AReleaseThatWouldDropAFunctionThePoliciesCallFailsAndChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        // As an earlier release would have left it, had team_id answered text.
        await look.RunAsync(
            $"""
            drop function guard.team_id() cascade;
            set role {Roles.GuardOwner};
            create function guard.team_id() returns text language sql stable security definer
                set search_path = pg_catalog, pg_temp as $$ select null::text $$;
            reset role;
            create policy team_p on team.person for all to team_role
                using (team_id::text = (select guard.team_id())) with check (team_id::text = (select guard.team_id()));
            update {Migrator.PolicyTable} set hash = 'an earlier script';
            """,
            Cancel
        );
        Assert.True((await RunGuard()).Passed);

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(MigrationFile.Shipped()));

        Assert.StartsWith(
            "Refused (2BP01 cannot drop function guard.team_id() because other objects depend on it",
            failure.Message
        );
        Assert.Contains("policy team_p on table team.person depends on function guard.team_id()", failure.Message);
        Assert.EndsWith(
            "while putting right \"the function guard.team_id is as written\": drop function guard.team_id(). Nothing is changed.",
            failure.Message
        );
        // The function, the record of the script, and the one policy on it, as they were.
        Assert.Equal(
            "text; an earlier script; team_p on team.person",
            await look.ScalarAsync<string>(
                $"""
                select concat_ws('; ',
                    (select pg_get_function_result(p.oid) from pg_proc p where p.proname = 'team_id'),
                    (select hash from {Migrator.PolicyTable}),
                    (select string_agg('team_p on ' || polrelid::regclass::text, ', ' order by 1) from pg_policy where polname = 'team_p'))
                """,
                Cancel
            )
        );
    }

    /// <summary>
    /// The guard reads policies and triggers as PostgreSQL prints them, and PostgreSQL leaves a
    /// schema's name out where the search path finds it. A search path set on the database, the
    /// setup's role's to set, finds our schemas for a role that may use them: the setup's role
    /// may once it holds <c>pg_read_all_data</c>, which gives the use of every schema and is on
    /// no list of ours. The guard sets its own search path, none, as the migrate step does.
    /// </summary>
    [Fact]
    public async Task TheGuardReadsThePoliciesTheSameWhateverTheSearchPath()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                $"""
                alter database {TestCluster.Database} set search_path = team, guard, public;
                grant pg_read_all_data to {TestCluster.Admin};
                """,
                Cancel
            );
        }

        var (passed, lines) = await RunGuard();

        Assert.True(passed);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], lines);
    }

    /// <summary>
    /// A script that does not settle fails the guard and keeps nothing of the run: a team table
    /// made by hand whose team_id is a domain over uuid is given its policy, which PostgreSQL
    /// prints with a cast and so never reads as written.
    /// </summary>
    [Fact]
    public async Task AGuardWhoseScriptDoesNotSettleChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            $"""
            create domain team.key as uuid;
            create table team.keyed (team_id team.key not null references team.team (team_id) on delete cascade,
                id uuid not null, primary key (team_id, id));
            alter table team.keyed owner to {Roles.Migrator};
            """,
            Cancel
        );

        var failure = await Assert.ThrowsAsync<GuardException>(() => RunGuard());

        Assert.StartsWith(
            "The policy script does not settle. After it ran, \"every team table has the policy team_p, as written\" "
                + "still asks for: drop policy team_p on team.keyed; create policy team_p on team.keyed ",
            failure.Message
        );
        Assert.EndsWith("Nothing is changed.", failure.Message);
        Assert.Equal(
            "row-level security f, policies 0, statistics the default",
            await hand.ScalarAsync<string>(
                """
                select format('row-level security %s, policies %s, statistics %s', c.relrowsecurity,
                    (select count(*) from pg_policy p where p.polrelid = c.oid),
                    (select coalesce(string_agg(distinct a.attstattarget::text, ','), 'the default')
                        from pg_attribute a where a.attrelid = c.oid and a.attnum > 0))
                from pg_class c where c.oid = 'team.keyed'::regclass
                """,
                Cancel
            )
        );
    }

    /// <summary>
    /// An index on an expression keeps statistics of its own (#433, ruling 55): a file that makes
    /// one is given none by the second pass, and none are gathered. A target set on it by hand
    /// is put back by the guard.
    /// </summary>
    [Fact]
    public async Task AnIndexOnAnExpressionGathersNoStatistics()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var shipped = MigrationFile.Shipped();
        // The team's column is the table's, with no target of its own; the name's lower case is
        // the index's.
        MigrationFile[] files =
        [
            .. shipped,
            new MigrationFile(shipped.Count + 1, "index", "create index person_name_lower on team.person (team_id, lower(name));"),
        ];
        const string Said =
            "no statistics are gathered on an expression of a team table's index: "
            + "alter index team.person_name_lower alter column 2 set statistics 0";

        var lines = await Migrate(files);

        Assert.Equal(
            [
                $"Applying {files[^1].Version:0000}_index.",
                Said,
                "The policy script made 1 change(s).",
                "The catalog test passed.",
                $"The database is at version {files.Length}.",
            ],
            lines
        );
        await using var look = cluster.AsSuperuser();
        await look.RunAsync("analyze team.person", Cancel);
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>(
                "select count(*) from pg_statistic where starelid in ('team.person'::regclass, 'team.person_name_lower'::regclass)",
                Cancel
            )
        );

        // By hand, between deploys; with a target the same rows give statistics, so the count of
        // none above is not for want of rows.
        await look.RunAsync("alter index team.person_name_lower alter column 2 set statistics 100", Cancel);
        await look.RunAsync("analyze team.person", Cancel);
        Assert.NotEqual(
            0L,
            await look.ScalarAsync<long>("select count(*) from pg_statistic where starelid = 'team.person_name_lower'::regclass", Cancel)
        );

        var (passed, put) = await RunGuard();

        Assert.False(passed);
        Assert.Equal(Said, put[0]);
        Assert.StartsWith($"{PutBack}1 change(s)", put[^1]);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], (await RunGuard()).Lines);
        Assert.Equal(
            [
                "The grants and policies are as the policy script says.",
                "The catalog test passed.",
                $"The database is at version {files.Length}, as the files are.",
            ],
            await Migrate(files)
        );
    }

    /// <summary>
    /// A listed function made again by another role is not the policy script's to put back: its
    /// owner's statement is refused, and the run fails with the database's refusal, changing
    /// nothing. (The catalog test names the function by its owner.)
    /// </summary>
    [Fact]
    public async Task AListedFunctionMadeAgainByAnotherRoleFailsTheGuardWithTheRefusal()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                drop function guard.touch(uuid);
                create function guard.touch(which uuid) returns void language plpgsql volatile security definer
                    set search_path = pg_catalog, pg_temp as $$ begin end $$;
                """,
                Cancel
            );
        }

        var failure = await Assert.ThrowsAsync<GuardException>(() => RunGuard());

        Assert.StartsWith(
            "Refused (42501 must be owner of function touch) while putting right \"the function guard.touch is as written\": create or replace function guard.touch(",
            failure.Message
        );
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            await cluster.SuperuserAsync(Cancel),
            await look.ScalarAsync<string>("select proowner::regrole::text from pg_proc where proname = 'touch'", Cancel)
        );
    }
}
