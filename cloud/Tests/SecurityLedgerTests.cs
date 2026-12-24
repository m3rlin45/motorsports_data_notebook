using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SecurityLedgerTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed class Copies : ISecurityLedgerWriter
    {
        public bool HasIndependentBucket { get; init; } = true;
        public bool IntentResult { get; set; } = true;
        public bool ConfirmationResult { get; set; } = true;
        public bool SourceResult { get; set; } = true;
        public Func<Task>? BeforeIntent { get; set; }
        public Func<Task>? BeforeConfirmation { get; set; }
        public List<SecurityLedgerOperation> Intents { get; } = [];
        public List<SecurityLedgerOperation> Confirmations { get; } = [];

        public async Task<bool> WriteIntentAsync(SecurityLedgerOperation operation, CancellationToken cancel)
        {
            // Even on a lost acknowledgement, the intent may exist independently.
            Intents.Add(operation);
            if (BeforeIntent is not null)
            {
                await BeforeIntent();
            }
            return IntentResult;
        }

        public async Task<LedgerCopies> WriteCommittedAsync(SecurityLedgerOperation operation, CancellationToken cancel)
        {
            Confirmations.Add(operation);
            if (BeforeConfirmation is not null)
            {
                await BeforeConfirmation();
            }
            return new LedgerCopies(SourceResult, HasIndependentBucket && ConfirmationResult);
        }

        public void Dispose() { }
    }

    private async Task<byte[]> TeamPassAsync(SignInDatabase signin, TeamOf team)
    {
        var pass = await World.AccountPassAsync(cluster, team.User, team.Credential, Cancel);
        var raw = World.MadeUp();
        Assert.IsType<SignInStep<PassOfTeam>.Done>(await signin.PickTeamAsync(pass, team.Team, SHA256.HashData(raw), Cancel));
        return raw;
    }

    private static string RemoveBody(byte[] pass, Guid member) =>
        JsonSerializer.Serialize(new { pass = Base64Url.EncodeToString(pass), membership = member });

    private async Task<bool> MemberExistsAsync(Guid member)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<bool>("select exists (select from team.membership where id = @id)", Cancel, ("id", member));
    }

    private async Task ClearBaselineAsync(MainDatabase database, Copies copies)
    {
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        copies.Intents.Clear();
        copies.Confirmations.Clear();
    }

    [Fact]
    public async Task RevocationRollsBackWithoutIntentAndAConfirmedCommitIsReconciledAfterLostAcknowledgement()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var member = await World.AddMemberAsync(cluster, alpha, "Removed", "driver", Cancel);
        var inBravo = await World.JoinAsync(cluster, bravo.Team, member.User, "Still in Bravo", "viewer", Cancel);

        var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies();
        database.ConfigureSecurityLedger(copies);
        await using var site = new SignInSite(cluster, database: database);
        await ClearBaselineAsync(database, copies);
        var pass = await TeamPassAsync(new SignInDatabase(database), alpha);
        copies.BeforeIntent = async () => Assert.True(await MemberExistsAsync(member.Membership));
        copies.BeforeConfirmation = async () => Assert.False(await MemberExistsAsync(member.Membership));

        copies.IntentResult = false;
        var refused = await site.PostAsync(SignInApi.RemoveMemberPath, RemoveBody(pass, member.Membership));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"protection-not-applied"}"""), (refused.Status, refused.Body));
        Assert.True(await MemberExistsAsync(member.Membership));
        var refusedIntent = Assert.Single(copies.Intents);
        Assert.Empty(copies.Confirmations);

        // Cancellation before a commit is sent is also an unapplied change.
        copies.BeforeIntent = () => throw new OperationCanceledException();
        var cancelled = await site.PostAsync(SignInApi.RemoveMemberPath, RemoveBody(pass, member.Membership));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"protection-not-applied"}"""), (cancelled.Status, cancelled.Body));
        Assert.True(await MemberExistsAsync(member.Membership));
        Assert.Empty(copies.Confirmations);
        var cancelledIntent = copies.Intents[1];

        copies.BeforeIntent = async () => Assert.True(await MemberExistsAsync(member.Membership));
        copies.IntentResult = true;
        copies.ConfirmationResult = false;
        var incomplete = await site.PostAsync(SignInApi.RemoveMemberPath, RemoveBody(pass, member.Membership));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"protection-incomplete"}"""), (incomplete.Status, incomplete.Body));
        Assert.False(await MemberExistsAsync(member.Membership));
        Assert.True(await MemberExistsAsync(inBravo));
        var committed = Assert.Single(copies.Confirmations);
        Assert.NotEqual(refusedIntent.OperationId, committed.OperationId);
        Assert.NotEqual(cancelledIntent.OperationId, committed.OperationId);
        Assert.Equal(copies.Intents[2], committed);
        var removal = Assert.Single(committed.Events);
        Assert.Equal(("membership-deleted", member.Membership, member.User, alpha.Team, "driver"), (removal.Kind, removal.TargetId, removal.AccountId, removal.TeamId, removal.PriorRole));

        copies.BeforeIntent = null;
        copies.ConfirmationResult = true;
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Equal(committed.OperationId, copies.Confirmations[1].OperationId);
        Assert.Equal(committed.Events.Select(e => e.Id), copies.Confirmations[1].Events.Select(e => e.Id));
        Assert.DoesNotContain(copies.Confirmations, entry =>
            entry.OperationId == refusedIntent.OperationId || entry.OperationId == cancelledIntent.OperationId);
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Equal(2, copies.Confirmations.Count);
    }

    [Fact]
    public async Task OrdinaryWritesAndCriticalWritesWithoutChangesRemainAvailableDuringOsakaOutage()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies();
        database.ConfigureSecurityLedger(copies);
        await ClearBaselineAsync(database, copies);
        copies.IntentResult = false;
        await using var look = cluster.AsSuperuser();
        var credential = await look.ScalarAsync<Guid>("select id from account.credential where user_id = @user", Cancel, ("user", team.User));

        await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                Assert.NotNull(await transaction.ReadOptionalAsync(SignInSql.RenamePasskey, new PasskeyName(team.User, credential, "Ordinary")));
                Assert.False(transaction.HasCriticalWrites);
                return true;
            },
            Cancel
        );

        await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                Assert.Null(await transaction.ReadOptionalAsync(SignInSql.RemovePasskey, new PasskeyOf(team.User, Guid.NewGuid())));
                Assert.True(transaction.HasCriticalWrites);
                Assert.NotNull(await transaction.ReadOptionalAsync(SignInSql.RenamePasskey, new PasskeyName(team.User, credential, "Mixed")));
                return true;
            },
            Cancel
        );

        Assert.Empty(copies.Intents);
        Assert.Empty(copies.Confirmations);
        Assert.Equal("Mixed", await look.ScalarAsync<string>("select label from account.credential where id = @id", Cancel, ("id", credential)));
    }

    [Fact]
    public async Task MisclassifiedOrBypassedCriticalWritesCannotCommit()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies();
        database.ConfigureSecurityLedger(copies);
        await ClearBaselineAsync(database, copies);
        var address = new NewAddress(team.User, "changed@example.test");
        var misclassified = Statement<NewAddress, None>.Write(
            Security.Ordinary,
            "update account.user_account set email = @Email, email_verified_at = now() where id = @Id"
        );

        // The database still records a protected change if the statement is misclassified.
        var refused = await Assert.ThrowsAsync<SecurityProtectionException>(() =>
            database.InTransactionAsync(SignInDatabase.Role, transaction => transaction.RunAsync(misclassified, address), Cancel));
        Assert.Equal(SecurityProtectionOutcome.NotApplied, refused.Outcome);

        var maintenance = await Assert.ThrowsAsync<SecurityProtectionException>(() =>
            database.InTransactionAsync(SignInDatabase.Role, transaction => transaction.RunAsync(SignInSql.ChangeAddress, address), Cancel, ledgerWork: true));
        Assert.Equal(SecurityProtectionOutcome.NotApplied, maintenance.Outcome);

        // Even a misclassified write in a ledger-maintenance transaction is inspected.
        var misclassifiedMaintenance = await Assert.ThrowsAsync<SecurityProtectionException>(() =>
            database.InTransactionAsync(SignInDatabase.Role, transaction => transaction.RunAsync(misclassified, address), Cancel, ledgerWork: true));
        Assert.Equal(SecurityProtectionOutcome.NotApplied, misclassifiedMaintenance.Outcome);

        await Assert.ThrowsAsync<DatabaseException>(() =>
            database.InTransactionAsync(
                SignInDatabase.Role,
                transaction => transaction.RunAsync(SignInSql.ChangeAddress, address),
                Cancel,
                readOnly: true
            ));

        await using var master = cluster.Service(TestCluster.Logins.Master, pool: 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            master.InTransactionAsync(MasterDatabase.Role, transaction => transaction.RunAsync(SignInSql.ChangeAddress, address), Cancel));

        Assert.Empty(copies.Intents);
        Assert.Empty(copies.Confirmations);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(World.OwnerAddress("alpha"), await look.ScalarAsync<string>("select email from account.user_account where id = @id", Cancel, ("id", team.User)));
        Assert.False(await look.ScalarAsync<bool>("select exists (select from operator.security_ledger where copied_at is null)", Cancel));
    }

    [Fact]
    public async Task TerminatedConnectionAfterIntentHasUnknownOutcomeAndNoConfirmation()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var member = await World.AddMemberAsync(cluster, team, "Driver", "driver", Cancel);
        var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies();
        database.ConfigureSecurityLedger(copies);
        await using var site = new SignInSite(cluster, database: database);
        await ClearBaselineAsync(database, copies);
        var pass = await TeamPassAsync(new SignInDatabase(database), team);
        copies.BeforeIntent = async () =>
        {
            await using var look = cluster.AsSuperuser();
            Assert.True(await look.ScalarAsync<bool>(
                "select pg_terminate_backend(pid) from pg_stat_activity where datname = current_database() and usename = @login and state = 'idle in transaction'",
                Cancel, ("login", TestCluster.Logins.SignIn)
            ));
        };

        var unknown = await site.PostAsync(SignInApi.RemoveMemberPath, RemoveBody(pass, member.Membership));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"protection-unknown"}"""), (unknown.Status, unknown.Body));
        Assert.Single(copies.Intents);
        Assert.Empty(copies.Confirmations);
        Assert.True(await MemberExistsAsync(member.Membership));
        copies.BeforeIntent = null;
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Empty(copies.Confirmations);
    }

    [Fact]
    public async Task CommitRefusedByDeferredConstraintLeavesOnlyTheIntent()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AddMemberAsync(cluster, team, "Driver", "driver", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies();
        database.ConfigureSecurityLedger(copies);
        await ClearBaselineAsync(database, copies);

        var refused = await Assert.ThrowsAsync<SecurityProtectionException>(() => database.InTransactionAsync(
            SignInDatabase.Role,
            transaction => transaction.RunAsync(SignInSql.DemoteOwner, new OwnerChange(team.Team, team.Membership, team.User)),
            Cancel,
            Actor.Person(team.Person)
        ));
        Assert.Equal(SecurityProtectionOutcome.NotApplied, refused.Outcome);
        Assert.Single(copies.Intents);
        Assert.Empty(copies.Confirmations);
        await using var look = cluster.AsSuperuser();
        Assert.Equal("owner", await look.ScalarAsync<string>("select role from team.membership where id = @id", Cancel, ("id", team.Membership)));
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Empty(copies.Confirmations);
    }

    [Fact]
    public async Task ReconciliationAndExplicitBackfillAlwaysUseEntireCommittedOperations()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var heir = await World.AddMemberAsync(cluster, team, "Heir", "driver", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies();
        database.ConfigureSecurityLedger(copies);
        await ClearBaselineAsync(database, copies);
        var signin = new SignInDatabase(database);
        var pass = await TeamPassAsync(signin, team);

        copies.ConfirmationResult = false;
        var incomplete = await Assert.ThrowsAsync<SecurityProtectionException>(() =>
            signin.HandOverAsync(SHA256.HashData(pass), heir.Membership, World.Today, Cancel));
        Assert.Equal(SecurityProtectionOutcome.Committed, incomplete.Outcome);
        var committed = Assert.Single(copies.Confirmations);
        Assert.Equal(2, committed.Events.Count);
        var intent = Assert.Single(copies.Intents);
        Assert.Equal(committed, intent);

        // A legacy writer could have marked individual events. Reconciliation still
        // needs both halves of the hand-over, together under the original operation ID.
        await using var look = cluster.AsSuperuser();
        Assert.Equal(2, await look.ScalarAsync<long>(
            "select count(*) from account.user_security_event where kind = 'team handed over' and user_id in (@owner, @heir)",
            Cancel, ("owner", team.User), ("heir", heir.User)
        ));
        await look.RunAsync("update operator.security_ledger set protected_at = now() where id = @id", Cancel, ("id", committed.Events[0].Id));
        copies.ConfirmationResult = true;
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Equal(committed.OperationId, copies.Confirmations[1].OperationId);
        Assert.Equal(committed.Events.Select(e => e.Id), copies.Confirmations[1].Events.Select(e => e.Id));
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Equal(2, copies.Confirmations.Count);

        // Even already marked rows receive a complete pair during a fenced backfill.
        copies.Confirmations.Clear();
        copies.Intents.Clear();
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel, backfill: true));
        var expected = await look.ScalarAsync<long>("select count(distinct transaction_id) from operator.security_ledger", Cancel);
        Assert.Equal(expected, copies.Confirmations.Count);
        Assert.Equal(copies.Intents, copies.Confirmations);
        Assert.Contains(copies.Confirmations, each => each.OperationId == committed.OperationId && each.Events.Count == 2);
    }

    [Fact]
    public async Task TokyoFailureDoesNotPreventIndependentConfirmationOfLaterOperations()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies { SourceResult = false };
        database.ConfigureSecurityLedger(copies);
        Assert.False(await database.DrainSecurityLedgerAsync(Cancel));
        await using var look = cluster.AsSuperuser();
        Assert.False(await look.ScalarAsync<bool>("select exists (select from operator.security_ledger where protected_at is null)", Cancel));
        Assert.True(await look.ScalarAsync<bool>("select exists (select from operator.security_ledger where copied_at is null)", Cancel));
        copies.SourceResult = true;
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.False(await look.ScalarAsync<bool>("select exists (select from operator.security_ledger where copied_at is null)", Cancel));
    }

    [Fact]
    public async Task SourceOnlyTransactionsRemainAvailableAndDoNotClaimIndependentProtection()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var member = await World.AddMemberAsync(cluster, team, "Driver", "driver", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies { HasIndependentBucket = false, IntentResult = false };
        database.ConfigureSecurityLedger(copies);
        await ClearBaselineAsync(database, copies);
        var signin = new SignInDatabase(database);
        var pass = await TeamPassAsync(signin, team);
        Assert.IsType<SignInStep<MemberRemoved>.Done>(await signin.RemoveMemberAsync(SHA256.HashData(pass), member.Membership, Cancel));
        Assert.False(await MemberExistsAsync(member.Membership));
        Assert.Empty(copies.Intents);
        var committed = Assert.Single(copies.Confirmations);
        await using var look = cluster.AsSuperuser();
        Assert.True(await look.ScalarAsync<bool>(
            "select bool_and(copied_at is not null and protected_at is null) from operator.security_ledger where transaction_id = @id",
            Cancel, ("id", committed.OperationId)
        ));
    }

    private sealed class Storage(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = status;
        public List<(Uri Uri, byte[] Data)> Uploads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"test"}""") };
            }
            Uploads.Add((request.RequestUri!, await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
            return new HttpResponseMessage(Status);
        }
    }

    [Fact]
    public async Task WriterUsesCreateOnlyMatchingOperationObjectsAndKeepsTokyoInAnotherNamespace()
    {
        var primary = new Storage(HttpStatusCode.OK);
        var independent = new Storage(HttpStatusCode.PreconditionFailed);
        using var writer = new StorageSecurityLedger(
            new StorageOperatorLog("primary-ledger", primary),
            new StorageOperatorLog("independent-ledger", independent)
        );
        var change = new SecurityLedgerEvent(Guid.NewGuid(), DateTime.UtcNow, "credential-deleted", Guid.NewGuid(), null, Guid.NewGuid(), null, null, null, null, null);
        var operation = new SecurityLedgerOperation(Guid.NewGuid(), [change]);
        Assert.False(await writer.WriteIntentAsync(operation, Cancel));
        Assert.Empty(primary.Uploads);
        independent.Status = HttpStatusCode.OK;
        Assert.True(await writer.WriteIntentAsync(operation, Cancel));
        independent.Status = HttpStatusCode.PreconditionFailed;
        Assert.Equal(new LedgerCopies(true, false), await writer.WriteCommittedAsync(operation, Cancel));
        independent.Status = HttpStatusCode.OK;
        Assert.Equal(new LedgerCopies(true, true), await writer.WriteCommittedAsync(operation, Cancel));

        Assert.All(independent.Uploads, upload => Assert.Contains("ifGenerationMatch=0", upload.Uri.Query));
        Assert.All(independent.Uploads, upload => Assert.Equal(primary.Uploads[0].Data, upload.Data));
        Assert.NotEqual(independent.Uploads[0].Uri.Query, independent.Uploads[1].Uri.Query);
        Assert.NotEqual(independent.Uploads[2].Uri.Query, independent.Uploads[3].Uri.Query);
        Assert.Contains($"name=security/{operation.OperationId:D}/intent-", Uri.UnescapeDataString(independent.Uploads[0].Uri.Query));
        Assert.Contains($"name=security/{operation.OperationId:D}/committed-", Uri.UnescapeDataString(independent.Uploads[2].Uri.Query));
        Assert.All(primary.Uploads, upload => Assert.Contains($"name=source/{operation.OperationId:D}/committed-", Uri.UnescapeDataString(upload.Uri.Query)));
        using var json = JsonDocument.Parse(primary.Uploads[0].Data);
        Assert.Equal(operation.OperationId, json.RootElement.GetProperty("operationId").GetGuid());
        Assert.Equal(2, json.RootElement.GetProperty("version").GetInt32());
        var row = json.RootElement.GetProperty("events")[0];
        Assert.Equal(change.Id, row.GetProperty("id").GetGuid());
        Assert.Equal(1, row.GetProperty("version").GetInt32());
        Assert.Equal("credential-deleted", row.GetProperty("kind").GetString());
        Assert.False(row.TryGetProperty("protectedAt", out _));
    }

    [Fact]
    public async Task SourceOnlyWriterMirrorsCommittedOperationsWithoutAnIndependentClaim()
    {
        var primary = new Storage(HttpStatusCode.OK);
        using var writer = new StorageSecurityLedger(new StorageOperatorLog("primary-ledger", primary), null);
        var change = new SecurityLedgerEvent(Guid.NewGuid(), DateTime.UtcNow, "credential-deleted", Guid.NewGuid(), null, Guid.NewGuid(), null, null, null, null, null);
        var operation = new SecurityLedgerOperation(Guid.NewGuid(), [change]);
        Assert.False(writer.HasIndependentBucket);
        Assert.Equal(new LedgerCopies(true, false), await writer.WriteCommittedAsync(operation, Cancel));
        Assert.Contains($"name=source/{operation.OperationId:D}/committed-", Uri.UnescapeDataString(Assert.Single(primary.Uploads).Uri.Query));
    }
}
