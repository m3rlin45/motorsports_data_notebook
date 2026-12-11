using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The tests that need a real PostgreSQL run one after another: roles belong to the whole server,
/// not to a database, so two tests cannot each have their own.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DatabaseCollection : ICollectionFixture<TestCluster>
{
    public const string Name = "database";
}

/// <summary>
/// A PostgreSQL 18 server the tests may do anything to, found by <see cref="Variable"/>
/// (<c>just cloud-test</c> starts one; CI has a container), dressed as Cloud SQL dresses an
/// instance: an admin role that can make roles and is not a superuser, and logins that something
/// else made (on Cloud SQL, its API through OpenTofu).
/// </summary>
public sealed class TestCluster
{
    /// <summary>The variable that holds a superuser's connection string to the test server.</summary>
    public const string Variable = "INFERNO_TEST_POSTGRES";

    /// <summary>The stand-in for Cloud SQL's <c>cloudsqlsuperuser</c>: it can make roles, and is no superuser.</summary>
    public const string Admin = "cloud_admin";

    public const string Database = "inferno_test";

    /// <summary>
    /// The support reader's login, named as Cloud SQL names a person's: the address of a Google
    /// account. A made-up one: the real one is never written down.
    /// </summary>
    public const string Reader = "owner@example.com";

    /// <summary>The logins, named as Cloud SQL names a service account's.</summary>
    public static readonly Logins Logins = new(
        Setup: "setup@example.iam",
        Migrator: "migrator@example.iam",
        Server: "server@example.iam",
        SignIn: "signin@example.iam"
    );

    private readonly NpgsqlConnectionStringBuilder superuser;

    public TestCluster()
    {
        var text =
            Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } given
                ? given
                : throw new InvalidOperationException(
                    $"{Variable} is not set: these tests need a PostgreSQL 18 they may do anything to. "
                        + "`just cloud-test` starts one and sets it."
                );
        superuser = new NpgsqlConnectionStringBuilder(text) { Pooling = false };
    }

    /// <summary>
    /// The server as a new Cloud SQL instance is before the first run: the admin role, the
    /// logins, an empty database that the admin role owns, and nothing of ours.
    /// </summary>
    public async Task ResetAsync(CancellationToken cancel)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        await using (var drop = server.CreateCommand($"drop database if exists {Database} with (force)"))
        {
            await drop.ExecuteNonQueryAsync(cancel);
        }

        // Every role but the server's own goes, a test's planted ones included: roles belong to
        // the whole server and outlive the database.
        var statements = new List<string>();
        await using (
            var roles = server.CreateCommand(
                """
                select format('drop role %I', r.rolname) from pg_roles r
                where r.oid <> 10 and r.rolname !~ '^pg_'
                order by r.rolcanlogin desc, r.rolname
                """
            )
        )
        await using (var reader = await roles.ExecuteReaderAsync(cancel))
        {
            while (await reader.ReadAsync(cancel))
            {
                statements.Add(reader.GetString(0));
            }
        }

        statements.Add($"create role {Admin} nologin createrole createdb");
        statements.Add($"create role {Catalog.InstanceLogins} nologin");
        // Cloud SQL's role for a person's login, with nobody in it until the reader's is made by
        // hand (AddReaderAsync).
        statements.Add($"create role {Catalog.PersonLogins} nologin");
        statements.AddRange(Logins.All.Select(login => $"create role \"{login}\" login"));
        // As Cloud SQL's API does for a service account's login: a member of its role for them,
        // which the admin role cannot take it out of.
        statements.AddRange(Logins.All.Select(login => $"grant {Catalog.InstanceLogins} to \"{login}\""));
        // The admin role can manage the logins something else made. It cannot be given that over
        // the setup login, which is its own member: PostgreSQL refuses the loop.
        statements.AddRange(
            Logins.Others.Select(login => $"grant \"{login}\" to {Admin} with admin true, inherit false, set false")
        );
        statements.Add($"grant {Admin} to \"{Logins.Setup}\" with inherit false, set true");
        // One way this is not Cloud SQL: there the guard gives the setup login its own connection
        // limit, since Cloud SQL lets its admin role's members change any login (asked of
        // staging's instance on 2026-12-10). PostgreSQL itself leaves that to a superuser, so
        // here the limit is as a run there would have left it.
        statements.Add($"alter role \"{Logins.Setup}\" connection limit {ConnectionBudget.Step}");
        foreach (var statement in statements)
        {
            await using var command = server.CreateCommand(statement);
            await command.ExecuteNonQueryAsync(cancel);
        }

        await using var create = server.CreateCommand($"create database {Database} owner {Admin}");
        await create.ExecuteNonQueryAsync(cancel);
    }

    /// <summary>
    /// The database dropped and made again (#433, ruling 80), as Cloud SQL makes a new one: owned
    /// by the admin role, with PostgreSQL's own defaults and nothing of ours. The instance keeps
    /// its roles and logins, their memberships and limits: they belong to the whole server.
    /// </summary>
    public async Task RemakeDatabaseAsync(CancellationToken cancel)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        foreach (
            var statement in new[] { $"drop database {Database} with (force)", $"create database {Database} owner {Admin}" }
        )
        {
            await using var command = server.CreateCommand(statement);
            await command.ExecuteNonQueryAsync(cancel);
        }
    }

    /// <summary>
    /// A person's login, as Cloud SQL's API leaves one it makes for a Google account: it can sign
    /// in, it is in Cloud SQL's role for people with what that holds inherited, it has no
    /// connection limit, and the admin role can manage it. The guard dresses it at its next run.
    /// </summary>
    public async Task AddReaderAsync(CancellationToken cancel, string login = Reader)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        foreach (
            var statement in new[]
            {
                $"create role \"{login}\" login",
                $"grant {Catalog.PersonLogins} to \"{login}\"",
                $"grant \"{login}\" to {Admin} with admin true, inherit false, set false",
            }
        )
        {
            await using var command = server.CreateCommand(statement);
            await command.ExecuteNonQueryAsync(cancel);
        }
    }

    /// <summary>A pool of one connection to the test database, signed in as <paramref name="login"/>.</summary>
    public NpgsqlDataSource As(string login, TimeSpan? commandTimeout = null, bool errorDetail = false) =>
        InfernoCloud.Data.Database.Open(
            new DatabaseSettings(superuser.Host!, Database, login, superuser.Port),
            poolSize: 1,
            commandTimeout: commandTimeout,
            errorDetail: errorDetail
        );

    /// <summary>The test database as a service holds it, signed in as <paramref name="login"/>.</summary>
    /// <param name="pool">A service's pool, or a command's.</param>
    /// <summary>The test server's host and port.</summary>
    public (string Host, int Port) Server => (superuser.Host!, superuser.Port);

    public MainDatabase Service(string login, int pool = ConnectionBudget.ServicePool) =>
        MainDatabase.Open(new DatabaseSettings(superuser.Host!, Database, login, superuser.Port), pool: pool);

    /// <summary>The test database as the server's superuser: to look, and to change things by hand.</summary>
    public NpgsqlDataSource AsSuperuser() =>
        NpgsqlDataSource.Create(
            new NpgsqlConnectionStringBuilder(superuser.ConnectionString) { Database = Database }.ConnectionString
        );
}

/// <summary>
/// Migration files of the tests' own: the smallest team tables the catalog test passes, so that
/// a test of the runner is about the runner.
/// </summary>
internal static class TestFiles
{
    /// <summary>A team table as #443 K1 rule 5 has it: its team, the key, the anchor with cascade.</summary>
    public static string TeamTable(string name) =>
        $"create table team.{name} (team_id uuid not null references team.team (team_id) on delete cascade, "
        + "id uuid not null, primary key (team_id, id));";

    /// <summary>The team's anchor table, and one team table.</summary>
    public static readonly MigrationFile First = new(
        1,
        "first",
        $"create table team.team (team_id uuid not null primary key);\n{TeamTable("first")}"
    );

    /// <summary>A second team table, and a column on the first.</summary>
    public static readonly MigrationFile Second = new(
        2,
        "second",
        $"{TeamTable("second")}\nalter table team.first add column name text;"
    );
}

/// <summary>Short forms for the tests' own statements.</summary>
internal static class Sql
{
    public static async Task<T> ScalarAsync<T>(
        this NpgsqlDataSource database,
        string query,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = database.CreateCommand(query);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(cancel))!;
    }

    public static async Task RunAsync(
        this NpgsqlDataSource database,
        string statement,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = database.CreateCommand(statement);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancel);
    }
}
