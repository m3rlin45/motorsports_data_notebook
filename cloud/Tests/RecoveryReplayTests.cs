using System.Text.Json;
using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Recovery;
using InfernoCloud.SignIn;
using Npgsql;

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
                where transaction_id = (select transaction_id from operator.security_ledger order by at limit 1)
                """, Cancel);
        var originalKey = await SourceValue<Guid>("select id from account.credential where credential_id = @key", ("key", alpha.Credential));
        await SnapshotAsync();
        var backupAt = DateTimeOffset.UtcNow;
        try
        {
            // The original was still authoritative. Its committed events can be reconciled
            // and independently confirmed while it remains fenced.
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
            var operations = (await ReadSourceOperationsAsync()).Where(operation => operation.Events.Any(entry => entry.At > DateTime.UtcNow.AddDays(-365))).ToArray();
            Assert.Contains(operations.SelectMany(op => op.Events), entry => entry.Kind == "membership-deleted" && entry.TargetId == membership);
            Assert.Contains(operations.SelectMany(op => op.Events), entry => entry.Kind == "credential-deleted" && entry.TargetId == originalKey);
            Assert.Contains(operations.SelectMany(op => op.Events), entry => entry.Kind == "address-changed" && entry.AccountId == changed.User);
            using var complete = new Export(Backup, backupAt, operations.Select(operation => (operation, true)));
            using var incomplete = new Export(Backup, backupAt, operations.Where(operation => operation.Events.All(entry => entry.TargetId != membership)).Select(operation => (operation, true)));
            await using (var source = cluster.As(TestCluster.Logins.Migrator))
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.SealAsync(source, Backup, incomplete.Manifest, incomplete.Evidence, false, Cancel));
            Assert.Equal(1, await TargetValue<long>("select count(*) from team.membership where id = @membership", ("membership", membership)));

            var seal = await SealAsync(Backup, complete, false);
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
            {
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, Backup, null, incomplete.Manifest, incomplete.Evidence, false, Cancel));
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, "another-backup", seal, complete.Manifest, complete.Evidence, false, Cancel));
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, Backup, seal, incomplete.Manifest, incomplete.Evidence, false, Cancel));
                Assert.True((await Replay.RestoreAsync(target, Backup, seal, complete.Manifest, complete.Evidence, false, Cancel)).ReplayedEvents > 0);
                Assert.Equal(0, (await Replay.RestoreAsync(target, Backup, seal, complete.Manifest, complete.Evidence, false, Cancel)).ReplayedEvents);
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
        var backupAt = DateTimeOffset.UtcNow;
        try
        {
            await World.AsSignInAsync(cluster, connection => connection.RunAsync("""
                update team.membership set role = 'admin' where id = @former;
                update team.membership set role = 'owner' where id = @successor;
                delete from team.membership where user_id = @user;
                delete from account.user_account where id = @user;
                """, Cancel, ("former", bravo.Membership), ("successor", successor.Membership), ("user", bravo.User)), Cancel);
            var operations = await ReadSourceOperationsAsync();
            Assert.Contains(operations.SelectMany(op => op.Events), entry => entry.Kind == "account-deleted" && entry.AccountId == bravo.User);
            using var complete = new Export(Backup, backupAt, operations.Select(operation => (operation, true)));
            var seal = await SealAsync(Backup, complete, false);
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
                await Replay.RestoreAsync(target, Backup, seal, complete.Manifest, complete.Evidence, false, Cancel);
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

    [Fact]
    public async Task ASourceLossReplaysConfirmedOperationsAndQuarantinesEitherSideOfCommit()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var beforeCommit = await World.AddMemberAsync(cluster, alpha, "Interrupted before commit", "driver", Cancel);
        var afterCommit = await World.AddMemberAsync(cluster, alpha, "Interrupted after commit", "driver", Cancel);
        var confirmed = await World.AddMemberAsync(cluster, alpha, "Confirmed removal", "driver", Cancel);
        var present = await World.JoinAsync(cluster, alpha.Team, bravo.User, "Membership removed before backup", "driver", Cancel);
        var roleChanged = await World.AddMemberAsync(cluster, alpha, "Role changed before backup", "admin", Cancel);
        await World.AsSignInAsync(cluster, connection => connection.RunAsync("""
            update account.user_account set email_verified_at = now() where id in (@before, @after);
            insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible)
                values (@before, 1, @beforeKey, @beforeKey, 0, false), (@after, 1, @afterKey, @afterKey, 0, false);
            insert into account.user_security_event (user_id, kind) values (@before, 'test history'), (@after, 'test history');
            """, Cancel, ("before", beforeCommit.User), ("after", afterCommit.User),
            ("beforeKey", World.MadeUp()), ("afterKey", World.MadeUp())), Cancel);
        var baseline = await ReadSourceOperationsAsync();
        const string cutover = "rehearsal-cutover";
        using var cutoverExport = new Export(cutover, DateTimeOffset.UtcNow, baseline.Select(operation => (operation, true)));
        var cutoverSeal = await SealAsync(cutover, cutoverExport, true);

        // A commit for which confirmation was interrupted, already included in the backup.
        var inSnapshot = await AttemptAsync("""
            delete from team.membership where id = @member;
            update team.membership set role = 'driver' where id = @changed;
            """, true, ("member", present), ("changed", roleChanged.Membership));
        Assert.Equal(2, inSnapshot.Events.Count);
        await SnapshotAsync();
        var backupAt = DateTimeOffset.UtcNow;
        try
        {
            // Capture actual intent payloads inside the PostgreSQL transactions, then lose the
            // primary either before commit (rollback) or after commit without a confirmation.
            const string deleteAccount = "delete from team.membership where user_id = @user; delete from account.user_account where id = @user;";
            var rolledBack = await AttemptAsync(deleteAccount, false, ("user", beforeCommit.User));
            var ambiguous = await AttemptAsync(deleteAccount, true, ("user", afterCommit.User));
            var paired = await AttemptAsync("delete from team.membership where id = @member", true, ("member", confirmed.Membership));
            using var complete = new Export(Backup, backupAt, baseline.Select(operation => (operation, true))
                .Concat([(inSnapshot, false), (rolledBack, false), (ambiguous, false), (paired, true)]));

            // Until the original is lost, it can reconcile the same intents against the actually
            // committed operations, including the commit missing its confirmation.
            var finalSeal = await SealAsync(Backup, complete, false);
            Assert.Contains(finalSeal.Operations, operation => operation.OperationId == ambiguous.OperationId);
            Assert.Contains(finalSeal.Aborted, operation => operation.OperationId == rolledBack.OperationId);
            await cluster.DropDatabaseAsync(TestCluster.Database, Cancel);

            // A partial operation in a restored database cannot prove commitment. The original
            // transaction's rows must match the complete intended change, not a subset.
            var moved = inSnapshot.Events[0].Id;
            await TargetMutationAsync("update operator.security_ledger set transaction_id = uuidv7() where id = @id", ("id", moved));
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, Backup, cutoverSeal, complete.Manifest, complete.Evidence, true, Cancel));
            await TargetMutationAsync("update operator.security_ledger set transaction_id = @op where id = @id", ("op", inSnapshot.OperationId), ("id", moved));
            await using (var target = cluster.As(TestCluster.Logins.Migrator, database: Restored))
            {
                var old = complete.Manifest with { PointAt = cutoverSeal.SealedAt.AddSeconds(-1) };
                await Assert.ThrowsAsync<RecoveryRefused>(() => Replay.RestoreAsync(target, Backup, cutoverSeal, old, complete.Evidence, true, Cancel));
                var result = await Replay.RestoreAsync(target, Backup, cutoverSeal, complete.Manifest, complete.Evidence, true, Cancel);
                Assert.Equal(new Replay.Result(1, paired.Events.Count, 2, 1), result);
                Assert.Equal(new Replay.Result(0, 0, 2, 1), await Replay.RestoreAsync(target, Backup, cutoverSeal, complete.Manifest, complete.Evidence, true, Cancel));
            }
            // Both uncertain deletions remain account and history records. Both ways back in
            // are closed. Their unconfirmed operation IDs never become committed ledger rows.
            foreach (var user in new[] { beforeCommit.User, afterCommit.User })
            {
                Assert.Equal(1, await TargetValue<long>("select count(*) from account.user_account where id = @user and email_verified_at is null", ("user", user)));
                Assert.Equal(1, await TargetValue<long>("select count(*) from account.user_security_event where user_id = @user and kind = 'test history'", ("user", user)));
                Assert.Equal(0, await TargetValue<long>("select count(*) from account.credential where user_id = @user", ("user", user)));
            }
            Assert.Equal(0, await TargetValue<long>("select count(*) from operator.security_ledger where transaction_id = any(@ids)",
                ("ids", new[] { rolledBack.OperationId, ambiguous.OperationId })));
            Assert.Equal(paired.Events.Count, await TargetValue<long>("select count(*) from operator.security_ledger where transaction_id = @id", ("id", paired.OperationId)));
            Assert.Equal(inSnapshot.Events.Count, await TargetValue<long>("select count(*) from operator.security_ledger where transaction_id = @id", ("id", inSnapshot.OperationId)));
            Assert.Equal(0, await TargetValue<long>("select count(*) from team.membership where id = @id", ("id", confirmed.Membership)));
            Assert.Equal(1, await TargetValue<long>("select count(*) from team.membership where id = @id and role = 'driver'", ("id", roleChanged.Membership)));
            await AssertFreshAccess(alpha, alpha.Credential);
            await AssertFreshAccess(bravo, bravo.Credential);
        }
        finally
        {
            await cluster.DropDatabaseAsync(Restored, Cancel);
        }
    }

    private async Task<SecurityLedgerOperation> AttemptAsync(string sql, bool commit, params (string, object)[] parameters)
    {
        await using var source = cluster.As(TestCluster.Logins.SignIn);
        await using var connection = await source.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        var id = Guid.NewGuid();
        await connection.RunAsync("set local role signin_role; select set_config('recovery.transaction_id', @id, true)", Cancel, ("id", id.ToString()));
        await connection.RunAsync(sql, Cancel, parameters);
        var intent = Assert.Single(await ReadOperationsAsync(connection), operation => operation.OperationId == id);
        if (commit)
            await transaction.CommitAsync(Cancel);
        else
            await transaction.RollbackAsync(Cancel);
        return intent;
    }

    private async Task TargetMutationAsync(string sql, params (string, object)[] parameters)
    {
        await using var target = cluster.As(TestCluster.Logins.Migrator, database: Restored);
        await using var connection = await target.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync("set local role migrator", Cancel);
        await connection.RunAsync(sql, Cancel, parameters);
        await transaction.CommitAsync(Cancel);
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

    private async Task<CoverageSeal> SealAsync(string point, Export export, bool cutover)
    {
        await using var source = cluster.As(TestCluster.Logins.Migrator);
        return await Replay.SealAsync(source, point, export.Manifest, export.Evidence, cutover, Cancel);
    }

    private async Task<SecurityLedgerOperation[]> ReadSourceOperationsAsync()
    {
        await using var source = cluster.AsSuperuser();
        await using var connection = await source.OpenConnectionAsync(Cancel);
        return await ReadOperationsAsync(connection);
    }

    private static async Task<SecurityLedgerOperation[]> ReadOperationsAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand("""
            select transaction_id, id, at, kind, account_id, team_id, target_id, role, prior_role, state, copied_at, protected_at from operator.security_ledger
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        var events = new List<(Guid Operation, SecurityLedgerEvent Event)>();
        while (await reader.ReadAsync(Cancel))
        {
            Guid? Id(int i) => reader.IsDBNull(i) ? null : reader.GetGuid(i);
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            DateTime? Time(int i) => reader.IsDBNull(i) ? null : reader.GetDateTime(i);
            events.Add((reader.GetGuid(0), new SecurityLedgerEvent(reader.GetGuid(1), reader.GetDateTime(2), reader.GetString(3),
                Id(4), Id(5), Id(6), Text(7), Text(8), Text(9), Time(10), Time(11))));
        }
        return [.. events.GroupBy(entry => entry.Operation).Select(group => new SecurityLedgerOperation(group.Key, [.. group.Select(entry => entry.Event)]))];
    }

    private sealed class Export : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("security-ledger-rehearsal");
        public VaultExport Manifest { get; }
        public IReadOnlyDictionary<Guid, OperationEvidence> Evidence => LedgerEvidence.ReadObjects(directory.FullName, Manifest);
        public string DirectoryPath => directory.FullName;

        public Export(string point, DateTimeOffset pointAt, IEnumerable<(SecurityLedgerOperation Operation, bool Confirmed)> operations)
        {
            var objects = new List<VaultObject>();
            foreach (var (operation, confirmed) in operations)
            {
                var folder = directory.CreateSubdirectory(operation.OperationId.ToString("D"));
                var bytes = JsonSerializer.SerializeToUtf8Bytes(operation, SecurityLedgerJson.Default.SecurityLedgerOperation);
                // Lost upload acknowledgement can be retried with identical bytes and a new name.
                foreach (var kind in confirmed ? new[] { "intent", "intent", "committed" } : new[] { "intent", "intent" })
                {
                    var name = $"{kind}-{Guid.NewGuid():D}.json";
                    File.WriteAllBytes(Path.Combine(folder.FullName, name), bytes);
                    objects.Add(new VaultObject($"security/{folder.Name}/{name}", "1", Convert.ToHexStringLower(SHA256.HashData(bytes))));
                }
            }
            Manifest = new VaultExport(1, "independent-vault-example", point, pointAt, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [.. objects]);
        }

        public void Dispose() => directory.Delete(recursive: true);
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
