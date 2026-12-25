using InfernoCloud.Data;
using InfernoCloud.Recovery;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class RecoveryReplayTests(TestCluster cluster)
{
    private const string Restored = "recovery_trial";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RestoringBeforeRevocationsRequiresFreshAccess()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel, isTest: true);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel, isTest: true);
        var membership = await World.JoinAsync(cluster, alpha.Team, bravo.User, "Second team's owner", "driver", Cancel);
        var second = World.MadeUp();
        Assert.IsType<SignInStep<PasskeyAdded>.Done>(await World.AddPasskeyAsync(cluster, alpha.User, alpha.Credential, second, Cancel));
        var originalKey = await SourceValue<Guid>("select id from account.credential where credential_id = @key", ("key", alpha.Credential));

        // Both uploader grants exist at the recovery point. Only one is explicitly
        // revoked in the primary. A restore closes both, requiring fresh approval.
        var revoked = World.MadeUp();
        var surviving = World.MadeUp();
        await World.AsSignInAsync(cluster, connection => connection.RunAsync("""
            insert into team.device (team_id, id, membership_id, token_hash, name)
            values (@team, uuidv7(), @membership, @revoked, 'Revoked'), (@team, uuidv7(), @membership, @surviving, 'Old');
            """, Cancel, ("team", alpha.Team), ("membership", alpha.Membership), ("revoked", revoked), ("surviving", surviving)), Cancel);

        await SnapshotAsync();
        try
        {
            await World.AsSignInAsync(cluster, connection => connection.RunAsync("""
                delete from team.membership where id = @membership;
                delete from account.credential where id = @key;
                update team.device set revoked_at = now() where token_hash = @revoked;
                """, Cancel, ("membership", membership), ("key", originalKey), ("revoked", revoked)), Cancel);

            await using (var source = cluster.AsSuperuser())
                await source.RunAsync("""
                    insert into operator.schema_version(version, name, hash) select max(version) + 1, 'later', 'later migration' from operator.schema_version;
                    update operator.security_ledger set at = now() - interval '43 days'
                        where kind = 'credential-deleted' and target_id = @key;
                    """, Cancel, ("key", originalKey));
            var before = await SourceValue<long>("select count(*) from operator.security_ledger");
            Assert.True(before >= 2);
            await using (var other = cluster.As(TestCluster.Logins.SignIn, database: Restored))
            await using (var connected = await other.OpenConnectionAsync(Cancel))
                await RefusedAsync();
            Assert.Equal(1, await TargetValue<long>("select count(*) from team.membership where id = @membership", ("membership", membership)));
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
            await using (var source = cluster.AsSuperuser())
            {
                // A misdirected pair must be refused before it can invalidate access.
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(source, source, Cancel));
                await using (var sameDatabase = cluster.AsSuperuser())
                    await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(source, sameDatabase, Cancel));
                var first = await Replay.RestoreAsync(source, target, Cancel);
                Assert.Equal(1, first.ReplayedOperations);
                Assert.Equal(2, first.ReplayedEvents);
                // Release pooled connections before the next check for stray clients.
            }
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
            await using (var source = cluster.AsSuperuser())
                Assert.Equal(new Replay.Result(0, 0), await Replay.RestoreAsync(source, target, Cancel));

            Assert.Equal(before, await SourceValue<long>("select count(*) from operator.security_ledger"));
            Assert.Equal(1, await SourceValue<long>("select count(*) from team.device where token_hash = @hash and revoked_at is null", ("hash", surviving)));
            Assert.Equal(before, await TargetValue<long>("select count(*) from operator.security_ledger"));
            Assert.Equal(0, await TargetValue<long>("select count(*) from team.membership where id = @membership", ("membership", membership)));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.credential where id = @key", ("key", originalKey)));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.sign_in"));
            Assert.Equal(0, await TargetValue<long>("select count(*) from team.device where revoked_at is null"));

            await using (var restoredServer = MainDatabase.Over(cluster.As(TestCluster.Logins.Server, database: Restored)))
            {
                var devices = new DeviceDatabase(restoredServer);
                Assert.Null(await devices.ContactAsync(revoked, Cancel));
                Assert.Null(await devices.ContactAsync(surviving, Cancel));
            }
            await AssertFreshAccess(alpha, second);
            await AssertFreshAccess(bravo, bravo.Credential);
        }
        finally
        {
            await cluster.DropDatabaseAsync(Restored, Cancel);
        }
    }

    [Fact]
    public async Task UnknownEventsAndMismatchedRestoresAreRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await SnapshotAsync();
        try
        {
            await using (var source = cluster.AsSuperuser())
                await source.RunAsync("""
                    insert into operator.security_ledger(transaction_id, kind, account_id)
                    values (uuidv7(), 'unknown', @account);
                    """, Cancel, ("account", alpha.User));
            await RefusedAsync();
            Assert.Equal(1, await TargetValue<long>("select count(*) from account.sign_in"));

            await using (var source = cluster.AsSuperuser())
                await source.RunAsync("delete from operator.security_ledger where kind = 'unknown'", Cancel);
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
            await using (var connection = await target.OpenConnectionAsync(Cancel))
            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                await connection.RunAsync("set local role migrator", Cancel);
                await connection.RunAsync("update operator.schema_version set applied_at = applied_at - interval '1 second' where version = 19", Cancel);
                await transaction.CommitAsync(Cancel);
            }
            await RefusedAsync();
            Assert.Equal(1, await TargetValue<long>("select count(*) from account.sign_in"));
        }
        finally
        {
            await cluster.DropDatabaseAsync(Restored, Cancel);
        }
    }

    [Fact]
    public void EveryCriticalEventHasARecoveryAction() =>
        Assert.Equal(SecurityPolicy.CriticalEventKinds.Order(), Replay.SupportedEventKinds.Order());

    private async Task RefusedAsync()
    {
        await using var source = cluster.AsSuperuser();
        await using var target = cluster.As(TestCluster.Logins.Migrator, database: Restored);
        await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(source, target, Cancel));
    }

    private async Task SnapshotAsync()
    {
        var (host, port) = cluster.Server;
        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Database = "postgres",
            Username = await cluster.SuperuserAsync(Cancel),
            Pooling = false,
        };
        await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
        await using var connection = await source.OpenConnectionAsync(Cancel);
        await connection.RunAsync($"create database {Restored} template {TestCluster.Database} owner {TestCluster.Admin}", Cancel);
    }

    private async Task<T> SourceValue<T>(string query, params (string, object)[] parameters)
    {
        await using var source = cluster.AsSuperuser();
        return await source.ScalarAsync<T>(query, Cancel, parameters);
    }

    private async Task<T> TargetValue<T>(string query, params (string, object)[] parameters)
    {
        await using var target = cluster.As(TestCluster.Logins.Migrator, database: Restored);
        await using var connection = await target.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync("set local role migrator", Cancel);
        return await connection.ScalarAsync<T>(query, Cancel, parameters);
    }

    private async Task AssertFreshAccess(TeamOf team, byte[] credential)
    {
        byte[] pass = World.MadeUp(), picked = World.MadeUp(), code = World.MadeUp(), challenge = World.MadeUp(), hash = World.MadeUp();
        await using (var db = MainDatabase.Over(cluster.As(TestCluster.Logins.SignIn, database: Restored)))
        {
            var signIn = new SignInDatabase(db);
            var opened = await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel);
            var signed = Assert.IsType<SignInStep<SignedIn>.Done>(await signIn.FinishSignInAsync(opened.Ceremony,
                (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(team.User, credential, 999)),
                new PassToMake(pass, DateTimeOffset.UtcNow.AddMinutes(5)), Cancel));
            Assert.Equal(team.Team, Assert.Single(signed.Made.Teams).Id);
            Assert.IsType<SignInStep<PassOfTeam>.Done>(await signIn.PickTeamAsync(pass, team.Team, picked, Cancel));
            Assert.IsType<SignInStep<PassOfTeam>.Done>(await signIn.MakeCodeAsync(picked,
                new CodeToMake(code, challenge, DateTimeOffset.UtcNow.AddMinutes(1)), Cancel));
            Assert.IsType<SignInStep<SignInMade>.Done>(await signIn.RedeemCodeAsync(code, challenge,
                new SessionToMake(hash, DateTimeOffset.UtcNow.AddDays(1)), Cancel));
        }
        await using var source = cluster.As(TestCluster.Logins.Server, database: Restored);
        await using var connection = await source.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await World.EnterAsync(connection, hash, Cancel);
        Assert.Equal(team.Team, await connection.ScalarAsync<Guid>("select guard.team_id()", Cancel));
        Assert.Equal(0, await connection.ScalarAsync<long>("select count(*) from team.person where team_id <> @team", Cancel, ("team", team.Team)));
    }
}
