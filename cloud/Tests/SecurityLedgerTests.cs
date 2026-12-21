using System.Net;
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
        public bool HasIndependentBucket => true;
        public bool Fails { get; set; }
        public List<SecurityLedgerEvent> Events { get; } = [];
        public Task<LedgerCopies> WriteAsync(SecurityLedgerEvent change, CancellationToken cancel)
        {
            // The first independent create may have succeeded even if the caller gets no
            // confirmation. The next drain sees the same event ID, so replay can deduplicate.
            Events.Add(change);
            return Task.FromResult(new LedgerCopies(true, !Fails));
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task RevocationCommitsThroughAnOutageAndFurtherGrantsWaitForTheDrain()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var member = await World.AddMemberAsync(cluster, alpha, "Removed", "driver", Cancel);
        var survivor = await World.AddMemberAsync(cluster, alpha, "Survivor", "viewer", Cancel);
        var inBravo = await World.JoinAsync(cluster, bravo.Team, member.User, "Still in Bravo", "viewer", Cancel);

        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var copies = new Copies();
        database.ConfigureSecurityLedger(copies);
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        var pass = await World.AccountPassAsync(cluster, alpha.User, alpha.Credential, Cancel);
        var teamPass = World.MadeUp();
        var signin = new SignInDatabase(database);
        Assert.IsType<SignInStep<PassOfTeam>.Done>(await signin.PickTeamAsync(pass, alpha.Team, teamPass, Cancel));

        copies.Fails = true;
        var failed = await Assert.ThrowsAsync<SecurityProtectionException>(() => signin.RemoveMemberAsync(teamPass, member.Membership, Cancel));
        Assert.True(failed.LocallyApplied);
        await using var look = cluster.AsSuperuser();
        Assert.False(await look.ScalarAsync<bool>("select exists (select from team.membership where id = @id)", Cancel, ("id", member.Membership)));
        Assert.True(await look.ScalarAsync<bool>("select exists (select from team.membership where id = @id)", Cancel, ("id", inBravo)));
        var removal = Assert.Single(copies.Events, e => e.Kind == "membership-deleted" && e.TargetId == member.Membership);
        Assert.Equal(alpha.Team, removal.TeamId);
        Assert.Equal(member.User, removal.AccountId);
        Assert.Null(removal.Role);
        Assert.Equal("driver", removal.PriorRole);

        var pending = await Assert.ThrowsAsync<SecurityProtectionException>(() => signin.ChangeRoleAsync(teamPass, survivor.Membership, "admin", Cancel));
        Assert.False(pending.LocallyApplied);
        Assert.Equal("viewer", await look.ScalarAsync<string>("select role from team.membership where id = @id", Cancel, ("id", survivor.Membership)));
        Assert.Equal(0, await look.ScalarAsync<int>("select count(*)::int from operator.security_ledger where kind = 'membership-changed' and target_id = @id", Cancel, ("id", survivor.Membership)));

        copies.Fails = false;
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Equal(2, copies.Events.Count(e => e.Id == removal.Id));
        Assert.True(await database.DrainSecurityLedgerAsync(Cancel));
        Assert.Equal(2, copies.Events.Count(e => e.Id == removal.Id));
        Assert.IsType<SignInStep<RoleChanged>.Done>(await signin.ChangeRoleAsync(teamPass, survivor.Membership, "admin", Cancel));
        Assert.False(await look.ScalarAsync<bool>("select exists (select from operator.security_ledger where protected_at is null)", Cancel));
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
    public async Task WriterUsesCreateOnlyIdenticalObjectsAndRetriesUnderFreshNames()
    {
        var primary = new Storage(HttpStatusCode.OK);
        var independent = new Storage(HttpStatusCode.PreconditionFailed);
        using var writer = new StorageSecurityLedger(
            new StorageOperatorLog("primary-ledger", primary),
            new StorageOperatorLog("independent-ledger", independent)
        );
        var change = new SecurityLedgerEvent(Guid.NewGuid(), DateTime.UtcNow, "credential-deleted", Guid.NewGuid(), null, Guid.NewGuid(), null, null, null, null, null);
        Assert.Equal(new LedgerCopies(true, false), await writer.WriteAsync(change, Cancel));
        independent.Status = HttpStatusCode.OK;
        Assert.Equal(new LedgerCopies(true, true), await writer.WriteAsync(change, Cancel));
        Assert.Equal(primary.Uploads[0].Uri.Query, independent.Uploads[0].Uri.Query);
        Assert.Equal(primary.Uploads[0].Data, independent.Uploads[0].Data);
        Assert.NotEqual(independent.Uploads[0].Uri.Query, independent.Uploads[1].Uri.Query);
        Assert.All(independent.Uploads, upload => Assert.Contains("ifGenerationMatch=0", upload.Uri.Query));
        using var json = JsonDocument.Parse(primary.Uploads[0].Data);
        Assert.Equal(change.Id, json.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
        Assert.Equal("credential-deleted", json.RootElement.GetProperty("kind").GetString());
        Assert.False(json.RootElement.TryGetProperty("protectedAt", out _));
    }
}
