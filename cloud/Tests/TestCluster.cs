using System.Diagnostics;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

// The tests that need a real PostgreSQL run one after another: roles belong to the whole server, not to a
// database, so two tests cannot each have their own.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DatabaseCollection : ICollectionFixture<TestCluster>
{
    public const string Name = "database";
}

public sealed class TestCluster
{
    public const string Variable = "INFERNO_TEST_POSTGRES";

    public const string Admin = "cloud_admin";

    public const string Database = "inferno_test";

    // The support reader's login, named as Cloud SQL names a person's: the address of a Google account. A made-up
    // one: the real one is never written down.
    public const string Reader = "owner@example.com";

    public static readonly Logins Logins = new(
        Setup: "setup@example.iam",
        Migrator: "migrator@example.iam",
        Server: "server@example.iam",
        SignIn: "signin@example.iam",
        Jobs: "jobrunner@example.iam",
        Master: "master@example.iam",
        Worker: "worker@example.iam"
    );

    private readonly NpgsqlConnectionStringBuilder superuser;

    private const string DeployedTemplate = "inferno_test_deployed";

    private sealed record DeployedDatabase(bool Reader, byte[] InstanceState, string[] Access);

    private DeployedDatabase? deployed;

    public TestCluster()
    {
        var text =
            Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } given
                ? given
                : throw new InvalidOperationException(
                    $"{Variable} is not set: these tests need a PostgreSQL 18 they may do anything to, "
                        + "connected to as its bootstrap superuser, of any name. `just cloud-test` starts one and sets it."
                );
        superuser = new NpgsqlConnectionStringBuilder(text) { Pooling = false };
    }

    // Reset and template management read only built-in types from the server's maintenance database.
    private NpgsqlDataSource CreateAdminDataSource() =>
        new NpgsqlDataSourceBuilder(superuser.ConnectionString)
            .ConfigureTypeLoading(options => options.EnableTypeLoading(false))
            .Build();

    // The server as a new Cloud SQL instance is before the first run: the admin role, the logins, an empty
    // database that the admin role owns, and nothing of ours.
    public async Task ResetAsync(CancellationToken cancel)
    {
        deployed = null;
        await using var server = CreateAdminDataSource();
        await using var connection = await server.OpenConnectionAsync(cancel);

        var connectedAs = await connection.ScalarAsync<string>("select current_user::text", cancel);
        var bootstrap = await connection.ScalarAsync<string>("select rolname::text from pg_roles where oid = 10", cancel);
        if (connectedAs != bootstrap)
        {
            throw new InvalidOperationException(
                $"{Variable} connects as {connectedAs}, not as the server's bootstrap superuser {bootstrap}: "
                    + "the tests drop every other role."
            );
        }

        await connection.RunAsync($"drop database if exists {Database} with (force)", cancel);
        await connection.RunAsync($"drop database if exists {DeployedTemplate} with (force)", cancel);

        var statements = new List<string>();
        await using (
            var roles = new NpgsqlCommand(
                """
                select format('drop role %I', r.rolname) from pg_roles r
                where r.oid <> 10 and r.rolname !~ '^pg_'
                order by r.rolcanlogin desc, r.rolname
                """,
                connection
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
        statements.Add($"alter role \"{Logins.Setup}\" connection limit {ConnectionBudget.Step}");
        // Rebuild the roles in one round trip. Dropping and creating the database each
        // have to run outside this transaction.
        await RunBatchAsync(connection, statements, cancel);
        await connection.RunAsync($"create database {Database} owner {Admin}", cancel);
    }

    internal async Task<bool> RestoreDeployAsync(bool reader, CancellationToken cancel)
    {
        if (deployed is not { } saved || saved.Reader != reader)
        {
            return false;
        }

        await using var server = CreateAdminDataSource();
        await using var connection = await server.OpenConnectionAsync(cancel);
        await connection.RunAsync($"drop database if exists {Database} with (force)", cancel);
        var instance = await InstanceStateAsync(connection, cancel);
        if (!instance.AsSpan().SequenceEqual(saved.InstanceState))
        {
            return false;
        }

        await connection.RunAsync($"create database {Database} owner {Admin} template {DeployedTemplate}", cancel);
        if (saved.Access.Length > 0)
        {
            await using var transaction = await connection.BeginTransactionAsync(cancel);
            await RunBatchAsync(connection, saved.Access, cancel);
            await transaction.CommitAsync(cancel);
        }

        return true;
    }

    internal async Task SaveDeployAsync(bool reader, CancellationToken cancel)
    {
        await using var server = CreateAdminDataSource();
        // PostgreSQL does not clone database ACLs or settings. Capture the grants in their
        // original order. If a deploy adds database settings or ACL grantors other than the
        // owner, use fresh deployments until the fixture can reproduce them.
        await using var connection = await server.OpenConnectionAsync(cancel);
        var access = await connection.ScalarAsync<string[]?>(
            $"""
            select case when d.datacl is null then array[]::text[] else array[
                'set local role {Admin}',
                'revoke all on database {Database} from public, {Admin}'
            ] || array(
                select format('grant %s on database {Database} to %s%s', a.privilege_type,
                    case when a.grantee = 0 then 'public' else quote_ident(r.rolname) end,
                    case when a.is_grantable then ' with grant option' else '' end)
                from aclexplode(d.datacl) with ordinality a
                left join pg_roles r on r.oid = a.grantee
                order by a.ordinality
            ) end
            from pg_database d
            where d.datname = '{Database}' and pg_get_userbyid(d.datdba) = '{Admin}'
                and d.datallowconn and not d.datistemplate and d.datconnlimit = -1
                and not exists (select from pg_db_role_setting s where s.setdatabase = d.oid)
                and not exists (select from aclexplode(d.datacl) a where a.grantor <> d.datdba)
            """,
            cancel
        );
        if (access is null)
        {
            return;
        }

        // Keep the template inaccessible and owned by the superuser. Roles referenced by
        // its objects have to keep their OIDs as long as it exists.
        await connection.RunAsync($"create database {DeployedTemplate} template {Database} allow_connections false", cancel);
        deployed = new(reader, await InstanceStateAsync(connection, cancel), access);
    }

    private static Task<byte[]> InstanceStateAsync(NpgsqlConnection connection, CancellationToken cancel) =>
        connection.ScalarAsync<byte[]>(
            $"""
            select sha256(convert_to(jsonb_build_array(
                (select jsonb_agg(r order by r.oid) from pg_authid r),
                (select jsonb_agg(m order by m.oid) from pg_auth_members m),
                (select jsonb_agg(s order by s.setdatabase, s.setrole) from pg_db_role_setting s),
                (select jsonb_agg(to_jsonb(d) - 'datfrozenxid' - 'datminmxid' order by d.oid)
                    from pg_database d where d.datname <> '{Database}')
            )::text, 'UTF8'))
            """,
            cancel
        );

    public async Task RemakeDatabaseAsync(CancellationToken cancel)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        await using var connection = await server.OpenConnectionAsync(cancel);
        await connection.RunAsync($"drop database {Database} with (force)", cancel);
        await connection.RunAsync($"create database {Database} owner {Admin}", cancel);
    }

    public async Task MakeDatabaseAsync(string name, CancellationToken cancel)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        await using var command = server.CreateCommand($"create database {name} owner {Admin}");
        await command.ExecuteNonQueryAsync(cancel);
    }

    public async Task DropDatabaseAsync(string name, CancellationToken cancel)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        await using var command = server.CreateCommand($"drop database {name} with (force)");
        await command.ExecuteNonQueryAsync(cancel);
    }

    public async Task AddReaderAsync(CancellationToken cancel, string login = Reader)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        await using var connection = await server.OpenConnectionAsync(cancel);
        await RunBatchAsync(
            connection,
            [
                $"create role \"{login}\" login",
                $"grant {Catalog.PersonLogins} to \"{login}\"",
                $"grant \"{login}\" to {Admin} with admin true, inherit false, set false",
            ],
            cancel
        );
    }

    private static async Task RunBatchAsync(NpgsqlConnection connection, IEnumerable<string> statements, CancellationToken cancel)
    {
        await using var batch = new NpgsqlBatch(connection);
        foreach (var statement in statements)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(statement));
        }

        await batch.ExecuteNonQueryAsync(cancel);
    }

    private static readonly TimeSpan Admission = TimeSpan.FromSeconds(30);

    public NpgsqlDataSource As(
        string login,
        TimeSpan? commandTimeout = null,
        bool errorDetail = false,
        bool signedIn = true,
        string database = Database
    )
    {
        var pool = login == Logins.Setup || login == Logins.Migrator
            ? DeployPool(login, database, commandTimeout, errorDetail)
            : InfernoCloud.Data.Database.Open(
                new DatabaseSettings(superuser.Host!, database, login, superuser.Port),
                poolSize: 1,
                commandTimeout: commandTimeout,
                errorDetail: errorDetail
            );
        return signedIn ? Admitted(pool, login, 1, Admission) : pool;
    }

    private NpgsqlDataSource DeployPool(string login, string database, TimeSpan? commandTimeout, bool errorDetail)
    {
        var text = new NpgsqlConnectionStringBuilder
        {
            Host = superuser.Host,
            Port = superuser.Port,
            Database = database,
            Username = login,
            MaxPoolSize = 1,
            SslMode = SslMode.Disable,
            NoResetOnClose = false,
            IncludeErrorDetail = errorDetail,
            MaxAutoPrepare = 256,
            AutoPrepareMinUsages = 2,
        };
        if (commandTimeout is { } timeout)
        {
            text.CommandTimeout = (int)timeout.TotalSeconds;
        }

        return NpgsqlDataSource.Create(text.ConnectionString);
    }

    public (string Host, int Port) Server => (superuser.Host!, superuser.Port);

    public MainDatabase Service(string login, int pool = ConnectionBudget.ServicePool, bool signedIn = true)
    {
        var source = InfernoCloud.Data.Database.Open(new DatabaseSettings(superuser.Host!, Database, login, superuser.Port), pool);
        return MainDatabase.Over(signedIn ? Admitted(source, login, pool, Admission) : source);
    }

    /// <summary>
    /// The pool, once the server has let its login in for <paramref name="connections"/> sessions:
    /// that many connections opened at once and given back to it, so the caller's uses are handed
    /// those sessions and sign in no second time (#544).
    /// </summary>
    /// <remarks>
    /// The server counts a session against its login's connection limit for as long as the
    /// session's process lives, and that process ends some time after its client has closed it:
    /// it drops its temporary tables and sends its statistics first. So a login, closed by one
    /// pool and signed in at once by the next, can be refused while it is at its limit. The
    /// activity view cannot say when the last session has stopped counting: its row is cleared
    /// before then. So each sign-in is asked again for as long as the answer is that the login's
    /// connections are all taken, and the wait ends on the server's answer. Any other refusal or
    /// failure of a sign-in ends it with an error of the harness's own: a refused sign-in still
    /// counts against the login until its process ends, so handing the pool on would put the
    /// test's own sign-in right behind it. The sessions stay in the pool for as long as the driver
    /// keeps an idle connection (five minutes), which no test outlasts.
    /// </remarks>
    /// <param name="connections">How many connections to open: all of the pool's.</param>
    /// <param name="within">
    /// How long the login's connections may stay taken: past it, another session of the login is
    /// still open in the test. A test of this wait makes it short.
    /// </param>
    internal static NpgsqlDataSource Admitted(NpgsqlDataSource pool, string login, int connections, TimeSpan within)
    {
        var clock = Stopwatch.StartNew();
        var open = new List<NpgsqlConnection>();
        try
        {
            while (open.Count < connections)
            {
                try
                {
                    open.Add(pool.OpenConnection());
                }
                catch (PostgresException full) when (full.SqlState == PostgresErrorCodes.TooManyConnections)
                {
                    if (clock.Elapsed >= within)
                    {
                        var opened = open.Count;
                        GiveBack(open);
                        pool.Dispose();
                        throw new InvalidOperationException(
                            $"The login {login} still had all its connections taken after {within.TotalSeconds:0.###} s, "
                                + $"with {opened} of the pool's {connections} open ({full.MessageText}): another session "
                                + "of it is still open in this test, or the pool is larger than the login's limit. A test "
                                + "that means a second session to be refused asks for it with signedIn: false.",
                            full
                        );
                    }

                    // A pause only: each asking is a sign-in of its own, and the server's answer ends the wait.
                    Thread.Sleep(2);
                }
                catch (NpgsqlException failed)
                {
                    GiveBack(open);
                    pool.Dispose();
                    var answer = failed is PostgresException refused ? $"{refused.SqlState} {refused.MessageText}" : failed.Message;
                    throw new InvalidOperationException(
                        $"The login {login} was refused its sign-in, or the sign-in failed ({answer}). A test that "
                            + "means the sign-in to be refused asks for it with signedIn: false: the refusal then comes "
                            + "at the pool's first use, which is the pool's only sign-in.",
                        failed
                    );
                }
            }

            return pool;
        }
        finally
        {
            GiveBack(open);
        }

        static void GiveBack(List<NpgsqlConnection> open)
        {
            foreach (var connection in open)
            {
                connection.Dispose();
            }

            open.Clear();
        }
    }

    public async Task<string> SuperuserAsync(CancellationToken cancel)
    {
        await using var server = NpgsqlDataSource.Create(superuser.ConnectionString);
        return await server.ScalarAsync<string>("select rolname::text from pg_roles where oid = 10", cancel);
    }

    public NpgsqlDataSource AsSuperuser() =>
        NpgsqlDataSource.Create(
            new NpgsqlConnectionStringBuilder(superuser.ConnectionString) { Database = Database }.ConnectionString
        );
}

internal static class TestFiles
{
    public static string TeamTable(string name) =>
        $"create table team.{name} (team_id uuid not null references team.team (team_id) on delete cascade, "
        + "id uuid not null, primary key (team_id, id));";

    public static readonly MigrationFile First = new(
        1,
        "first",
        $"create table team.team (team_id uuid not null primary key);\n{TeamTable("first")}"
    );

    public static readonly MigrationFile Second = new(
        2,
        "second",
        $"{TeamTable("second")}\nalter table team.first add column name text;"
    );
}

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
