using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Recovery;
using InfernoCloud.SignIn;
using Npgsql;
using SecurityEvent = InfernoCloud.Recovery.SecurityEvent;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class RecoveryReplayTests(TestCluster cluster)
{
    private const string Restored = "recovery_trial";
    private const string Backup = "rehearsal-before-removals";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RestoringBeforeRevocationsKeepsSurvivingAccessAndInvalidatesEverythingElse()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var membership = await World.JoinAsync(cluster, alpha.Team, bravo.User, "Second team's owner", "driver", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Former admin", "admin", Cancel);
        var changed = await World.AddMemberAsync(cluster, alpha, "Changed mailbox", "driver", Cancel);
        var support = await World.AddMemberAsync(cluster, alpha, "Emergency reader", "viewer", Cancel);
        var recovering = await World.AddMemberAsync(cluster, alpha, "Recovered account", "driver", Cancel);
        var priorRecoveryKey = World.MadeUp();
        var second = World.MadeUp();
        Assert.IsType<SignInStep<PasskeyAdded>.Done>(await World.AddPasskeyAsync(cluster, alpha.User, alpha.Credential, second, Cancel));
        await World.AsSignInAsync(cluster, connection => connection.RunAsync("""
            update account.user_account set email_verified_at = now() where id in (@changed, @recovering);
            insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible)
                values (@changed, 1, @key, @key, 0, false), (@recovering, 1, @old_key, @old_key, 0, false);
            """, Cancel, ("changed", changed.User), ("key", World.MadeUp()), ("recovering", recovering.User), ("old_key", priorRecoveryKey)), Cancel);
        var oldAddress = $"member@{changed.User:N}.example";
        Assert.IsType<RecoveryAsking.Made>((await World.AskRecoveryAsync(cluster, oldAddress, Cancel)).Asking);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("""
                update team.membership set support_reason = 'Emergency investigation', by_operator = true,
                    ends_at = now() + interval '1 hour' where id = @grant;
                insert into operator.operator_account (name, iap_subject) values ('Rehearsal operator', 'rehearsal-subject');
                insert into operator.operator_action (operator_id, session_id, kind, name, state, confirmation_hash, iap_approved_at)
                    select id, uuidv7(), 'make team', 'Pending action', '', @hash, now() from operator.operator_account;
                insert into operator.operator_action (operator_id, session_id, kind, name, state, confirmation_hash, iap_approved_at,
                    execution, started_at, ended_at, outcome)
                    select id, uuidv7(), 'make team', 'Recorded action', '', @hash, now(), 'recorded-execution', now(), now(), 'Recorded outcome'
                    from operator.operator_account;
                """, Cancel, ("grant", support.Membership), ("hash", World.MadeUp()));
        }
        // An object outside retention may have aged out, but its event remains in the snapshot.
        await using (var hand = cluster.AsSuperuser())
            await hand.RunAsync("""
                update operator.security_ledger set at = now() - interval '366 days'
                where id = (select id from operator.security_ledger order by at limit 1)
                """, Cancel);
        var originalKey = await SourceValue<Guid>("select id from account.credential where credential_id = @key", ("key", alpha.Credential));
        await SnapshotAsync();
        try
        {
            // Mutate the original under the real sign-in role and its capture triggers. No vault
            // is reachable during this part of the rehearsal; the local revocations still commit.
            await World.AsSignInAsync(cluster, connection => connection.RunAsync("""
                delete from team.membership where id = @membership;
                update team.membership set role = 'driver' where id = @admin;
                delete from account.credential where id = @key;
                update account.user_account set email = 'new-mailbox@example.com', email_verified_at = now() where id = @changed;
                delete from team.membership where id = @grant;
                """, Cancel, ("membership", membership), ("admin", admin.Membership), ("key", originalKey),
                ("changed", changed.User), ("grant", support.Membership)), Cancel);
            // A reinvitation uses a fresh membership ID. It cannot resurrect the previous grant.
            var reinvited = await World.JoinAsync(cluster, alpha.Team, bravo.User, "Reinvited driver", "viewer", Cancel);
            await World.RecoverAsync(cluster, $"member@{recovering.User:N}.example", World.MadeUp(), Cancel);
            var entries = (await ExportSourceAsync()).Where(item => item.Value.At > DateTimeOffset.UtcNow.AddDays(-365)).ToDictionary();
            Assert.Contains(entries.Values, entry => entry.Kind == "membership-deleted" && entry.TargetId == membership);
            Assert.Contains(entries.Values, entry => entry.Kind == "credential-deleted" && entry.TargetId == originalKey);
            Assert.Contains(entries.Values, entry => entry.Kind == "address-changed" && entry.AccountId == changed.User);
            var incomplete = entries.Where(item => item.Value.TargetId != membership).ToDictionary();
            await using (var source = cluster.As(TestCluster.Logins.Migrator))
            {
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.SealAsync(source, Backup, incomplete, Cancel));
            }
            Assert.Equal(1, await TargetValue<long>("select count(*) from team.membership where id = @membership", ("membership", membership)));

            var seal = await SealAsync(entries);
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
            {
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, Backup, null, incomplete, Cancel));
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, "another-backup", seal, entries, Cancel));
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, Backup, seal, incomplete, Cancel));
                Assert.True(await Replay.RestoreAsync(target, Backup, seal, entries, Cancel) > 0);
                Assert.Equal(0, await Replay.RestoreAsync(target, Backup, seal, entries, Cancel));
            }
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.sign_in"));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.page_pass"));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.recovery"));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.webauthn_ceremony"));
            Assert.Equal(0, await TargetValue<long>("select count(*) from team.membership where id = any(@ids)",
                ("ids", new[] { membership, reinvited, admin.Membership, support.Membership })));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.credential where id = @key", ("key", originalKey)));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.credential where user_id = @user", ("user", recovering.User)));
            await using (var restoredServer = cluster.As(TestCluster.Logins.Server, database: Restored))
            await using (var connection = await restoredServer.OpenConnectionAsync(Cancel))
            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => World.EnterAsync(connection, alpha.Hash, Cancel));
                Assert.Equal("28000", refused.SqlState);
            }
            Assert.Equal(1, await TargetValue<long>("select count(*) from account.user_account where email = @address and email_verified_at is null", ("address", oldAddress)));
            Assert.Equal("Recorded outcome", await TargetValue<string>("select outcome from operator.operator_action where name = 'Recorded action'"));
            Assert.Equal("recovery-cancelled", await TargetValue<string>("select execution from operator.operator_action where name = 'Pending action'"));
            Assert.Equal(0, await TargetValue<long>("select count(*) from operator.operator_action where started_at is null and iap_approved_at is not null"));

            // Fresh sign-in through the deployed data layer, then the real database's team guard.
            await AssertFreshAccess(alpha, second);
            await AssertFreshAccess(bravo, bravo.Credential);
            await using var db = MainDatabase.Over(cluster.As(TestCluster.Logins.SignIn, database: Restored));
            var signIn = new SignInDatabase(db);
            var now = DateTimeOffset.UtcNow;
            var asked = await signIn.AskRecoveryAsync(new RecoveryToMake(oldAddress, World.MadeUp(), now.AddMinutes(30),
                now.AddHours(-24), 3, now.AddHours(-24), 100, 100), Cancel);
            Assert.IsType<RecoveryAsking.NoAccount>(asked);
            var oldKeyCeremony = await signIn.OpenSignInAsync(now.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel);
            Assert.IsType<SignInStep<SignedIn>.Refused>(await signIn.FinishSignInAsync(oldKeyCeremony.Ceremony,
                (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(alpha.User, alpha.Credential, 999)),
                new PassToMake(World.MadeUp(), now.AddMinutes(5)), Cancel));
        }
        finally
        {
            await cluster.DropDatabaseAsync(Restored, Cancel);
        }
    }

    [Fact]
    public async Task TransferThenDeletionClosesTheUncertainTeamAndKeepsTheOtherTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var successor = await World.AddMemberAsync(cluster, bravo, "Successor", "admin", Cancel);
        await SnapshotAsync();
        try
        {
            await World.AsSignInAsync(cluster, connection => connection.RunAsync("""
                update team.membership set role = 'admin' where id = @former;
                update team.membership set role = 'owner' where id = @successor;
                delete from team.membership where user_id = @user;
                delete from account.user_account where id = @user;
                """, Cancel, ("former", bravo.Membership), ("successor", successor.Membership), ("user", bravo.User)), Cancel);
            var entries = await ExportSourceAsync();
            Assert.Contains(entries.Values, entry => entry.Kind == "account-deleted" && entry.AccountId == bravo.User);
            var seal = await SealAsync(entries);
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
                await Replay.RestoreAsync(target, Backup, seal, entries, Cancel);
            Assert.Equal("suspended", await TargetValue<string>("select status from operator.team where id = @team", ("team", bravo.Team)));
            Assert.Equal(0, await TargetValue<long>("select count(*) from team.membership where team_id = @team", ("team", bravo.Team)));
            Assert.Equal(2, await TargetValue<long>("select count(*) from team.person where team_id = @team", ("team", bravo.Team)));
            Assert.Equal(0, await TargetValue<long>("select count(*) from account.user_account where id = @user", ("user", bravo.User)));
            await AssertFreshAccess(alpha, alpha.Credential);
        }
        finally
        {
            await cluster.DropDatabaseAsync(Restored, Cancel);
        }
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
        await connection.RunAsync($"drop database if exists {Restored} with (force)", Cancel);
        await connection.RunAsync($"create database {Restored} template {TestCluster.Database} owner {TestCluster.Admin}", Cancel);
    }

    private async Task<CoverageSeal> SealAsync(IReadOnlyDictionary<Guid, SecurityEvent> entries)
    {
        await using var source = cluster.As(TestCluster.Logins.Migrator);
        return await Replay.SealAsync(source, Backup, entries, Cancel);
    }

    private async Task<IReadOnlyDictionary<Guid, SecurityEvent>> ExportSourceAsync()
    {
        var directory = Directory.CreateTempSubdirectory("security-ledger-rehearsal");
        try
        {
            await using var source = cluster.AsSuperuser();
            await using var connection = await source.OpenConnectionAsync(Cancel);
            await using var command = new NpgsqlCommand("""
                select id, at, kind, account_id, team_id, target_id, role, prior_role, state, copied_at, protected_at from operator.security_ledger
                """, connection);
            await using var reader = await command.ExecuteReaderAsync(Cancel);
            while (await reader.ReadAsync(Cancel))
            {
                Guid? Id(int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
                string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                DateTime? Time(int i) => reader.IsDBNull(i) ? null : reader.GetDateTime(i);
                var entry = new SecurityLedgerEvent(reader.GetGuid(0), reader.GetDateTime(1), reader.GetString(2),
                    Id(3), Id(4), Id(5), Text(6), Text(7), Text(8), Time(9), Time(10));
                var eventDir = directory.CreateSubdirectory(entry.Id.ToString("D"));
                var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, SecurityLedgerJson.Default.SecurityLedgerEvent);
                // Copies can be retried under a fresh create-only name.
                foreach (var attempt in new[] { Guid.NewGuid(), Guid.NewGuid() })
                    File.WriteAllBytes(Path.Combine(eventDir.FullName, $"{attempt:D}.json"), bytes);
            }
            return LedgerEvidence.ReadObjects(directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
