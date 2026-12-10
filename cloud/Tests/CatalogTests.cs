using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

/// <summary>
/// The catalog test on a real PostgreSQL 18 (#443 K10.2): a release is not committed onto a
/// database that holds anything on no list. Each fault is planted by hand, as a superuser, after
/// the guard has passed; the migration that follows must refuse it by name and change nothing.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class CatalogTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private static readonly MigrationFile First = new(1, "first", "create table team.first (id integer primary key);");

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

    [Fact]
    public async Task ANewInstanceIsGivenItsGrantsAndPassesAndTheScriptIsRecorded()
    {
        await SetUp();

        var lines = await Migrate();

        Assert.Equal(
            [
                "each role that works in a schema of migrator's may use it: grant usage on schema team to team_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema team to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema account to guard_owner",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to signin_role",
                "each role that works in a schema of migrator's may use it: grant usage on schema operator to guard_owner",
                "each role that works in a schema of guard_owner's may use it: grant usage on schema guard to team_role",
                "The policy script made 8 change(s).",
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

    [Theory]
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
        "(\"no login has a stored setting\" asks for: alter role \"server@example.iam\" reset all)"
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
    [InlineData("create table operator.other (id integer)", "a table that is neither in team nor on the table list: operator.other")]
    [InlineData("create table public.loose (id integer)", "a table that is neither in team nor on the table list: public.loose")]
    [InlineData("create view team.peek as select 1 as one", "a view, a materialised view or a foreign table: team.peek")]
    [InlineData(
        "create materialized view account.kept as select 1 as one",
        "a view, a materialised view or a foreign table: account.kept"
    )]
    [InlineData(
        "create function guard.open() returns integer language sql security definer as 'select 1'",
        "a function that is not on the list: guard.open(), which runs with its owner's rights"
    )]
    [InlineData(
        "create function public.add(a integer, b integer) returns integer language sql as 'select a + b'",
        "a function that is not on the list: public.add(a integer, b integer)"
    )]
    public async Task AThingOnNoListKeepsTheReleaseFromBeingCommitted(string planted, string finding)
    {
        await SetUp();
        await Migrate();
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync(planted, Cancel);

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(First));

        Assert.StartsWith("The catalog test refuses the database as this release leaves it, on ", failure.Message);
        Assert.Contains(finding, failure.Message);
        Assert.EndsWith("Nothing is changed.", failure.Message);
        // The release's file is not applied, and what was planted is as it was: nothing is put
        // right silently.
        Assert.Equal(0L, await superuser.ScalarAsync<long>($"select count(*) from {Migrator.VersionTable}", Cancel));
        Assert.False(await superuser.ScalarAsync<bool>("select to_regclass('team.first') is not null", Cancel));
    }

    [Fact]
    public async Task AFileOfTheReleaseThatMakesSuchAThingIsRefusedWithIt()
    {
        await SetUp();
        var view = new MigrationFile(2, "a_view", "create view team.peek as select id from team.first;");

        var failure = await Assert.ThrowsAsync<MigrationException>(() => Migrate(First, view));

        Assert.Contains("a view, a materialised view or a foreign table: team.peek", failure.Message);
        await using var look = cluster.AsSuperuser();
        Assert.False(await look.ScalarAsync<bool>("select to_regclass('team.first') is not null", Cancel));
    }
}
