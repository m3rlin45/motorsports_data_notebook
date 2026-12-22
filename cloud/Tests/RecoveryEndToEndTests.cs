using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class RecoveryEndToEndTests(TestCluster cluster)
{
    private const string Restored = "recovery_end_to_end";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed record Member(Guid Team, Guid Account, SoftAuthenticator Key);

    [Fact]
    public async Task SourceLossRecoversTheRealWritersObjectsAndKeepsRevokedAccessClosed()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var storage = await LocalRecoveryStorage.StartAsync(Cancel);
        using var recovery = new LocalRecoveryCommands(cluster, storage.Reader(), LocalRecoveryStorage.Bucket);

        // Establish the pre-cutover fixture through the sign-in service, with each owner
        // also a driver of the other's team. Obtain real sessions before taking the backup.
        var alphaInvite = await MakeTeamAsync("alpha");
        var bravoInvite = await MakeTeamAsync("bravo");
        Member alpha, bravo;
        Guid bravoInAlpha, alphaInBravo;
        WebSession alphaHome, bravoHome, bravoDriver, alphaDriver;
        await using (var site = new SignInSite(cluster, database: cluster.Service(TestCluster.Logins.SignIn, pool: 1)))
        await using (var web = new WebSite(cluster, WebSite.Calling(site), database: cluster.Service(TestCluster.Logins.Server, pool: 1)))
        {
            alpha = await EnrolAsync(site, alphaInvite);
            bravo = await EnrolAsync(site, bravoInvite);
            bravoInAlpha = await World.JoinAsync(cluster, alpha.Team, bravo.Account, "Bravo driver", "driver", Cancel);
            alphaInBravo = await World.JoinAsync(cluster, bravo.Team, alpha.Account, "Alpha driver", "driver", Cancel);
            alphaHome = await SignInAsync(site, web, alpha, alpha.Team);
            bravoHome = await SignInAsync(site, web, bravo, bravo.Team);
            bravoDriver = await SignInAsync(site, web, bravo, alpha.Team);
            alphaDriver = await SignInAsync(site, web, alpha, bravo.Team);
            await AssertAccessAsync(web, alphaHome, alpha.Team, "owner");
            await AssertAccessAsync(web, bravoHome, bravo.Team, "owner");
            await AssertAccessAsync(web, bravoDriver, alpha.Team, "driver");
            await AssertAccessAsync(web, alphaDriver, bravo.Team, "driver");
        }

        // Backfill through the production writer and seal the original source while all
        // other database clients are closed. Capture a backup after this verified cutover.
        await using (var database = ProtectedDatabase(storage))
            Assert.True(await database.DrainSecurityLedgerAsync(Cancel, backfill: true));
        var baselineSource = storage.Uploaded(LocalRecoveryStorage.SourceBucket);
        var baselineVault = storage.Uploaded(LocalRecoveryStorage.Bucket);
        Assert.NotEmpty(baselineSource);
        Assert.Equal(2 * baselineSource.Count, baselineVault.Count);
        foreach (var (sourceName, contents) in baselineSource)
        {
            var operation = sourceName.Split('/')[1];
            var intent = Assert.Single(baselineVault, entry => entry.Key.StartsWith($"security/{operation}/intent-", StringComparison.Ordinal));
            var confirmation = Assert.Single(baselineVault, entry => entry.Key.StartsWith($"security/{operation}/committed-", StringComparison.Ordinal));
            Assert.Equal(contents, intent.Value);
            Assert.Equal(contents, confirmation.Value);
        }

        await recovery.CutoverAsync(Cancel);
        await SnapshotAsync();
        var backupAt = DateTimeOffset.UtcNow;

        try
        {
            await using (var site = new SignInSite(cluster, database: ProtectedDatabase(storage)))
            await using (var web = new WebSite(cluster, WebSite.Calling(site), database: cluster.Service(TestCluster.Logins.Server, pool: 1)))
            {
                var alphaPass = await TeamPassAsync(site, alpha, alpha.Team);
                storage.RejectIntents = true;
                var refused = await RemoveAsync(site, alphaPass, bravoInAlpha);
                Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"protection-not-applied"}"""), (refused.Status, refused.Body));
                await AssertAccessAsync(web, bravoDriver, alpha.Team, "driver");
                Assert.Empty(NewUploads(storage, LocalRecoveryStorage.SourceBucket, baselineSource));
                Assert.Empty(NewUploads(storage, LocalRecoveryStorage.Bucket, baselineVault));

                storage.RejectIntents = false;
                var confirmed = await RemoveAsync(site, alphaPass, bravoInAlpha);
                Assert.Equal((HttpStatusCode.OK, """{"removed":true}"""), (confirmed.Status, confirmed.Body));
                Assert.Equal(HttpStatusCode.Unauthorized, (await web.ReadAsync(bravoDriver)).Status);
                AssertUploadedRemoval(storage, baselineSource, baselineVault, bravoInAlpha, bravo.Account, alpha.Team, confirmed: true);

                var confirmedSource = storage.Uploaded(LocalRecoveryStorage.SourceBucket);
                var confirmedVault = storage.Uploaded(LocalRecoveryStorage.Bucket);
                storage.RejectConfirmations = true;
                var incomplete = await RemoveAsync(site, await TeamPassAsync(site, bravo, bravo.Team), alphaInBravo);
                Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"protection-incomplete"}"""), (incomplete.Status, incomplete.Body));
                // This transaction committed locally, but the independent bucket has only its intent.
                Assert.Equal(HttpStatusCode.Unauthorized, (await web.ReadAsync(alphaDriver)).Status);
                AssertUploadedRemoval(storage, confirmedSource, confirmedVault, alphaInBravo, alpha.Account, bravo.Team, confirmed: false);
                await AssertAccessAsync(web, alphaHome, alpha.Team, "owner");
                await AssertAccessAsync(web, bravoHome, bravo.Team, "owner");
                await AssertFreshAccessAsync(site, web, alpha, bravo.Team);
                await AssertFreshAccessAsync(site, web, bravo, alpha.Team);
            }

            // The primary vanishes before its pending confirmation can be reconciled.
            // The manifest and replay input come entirely from independently uploaded bytes.
            await cluster.DropDatabaseAsync(TestCluster.Database, Cancel);
            storage.RejectConfirmations = false;
            await recovery.InventoryAsync(backupAt, Cancel);
            Assert.Contains("Replay committed 1 operations (1 events); quarantined 1 unresolved attempts;", await recovery.ReplayLossAsync(Restored, Cancel));
            Assert.Contains("Replay committed 0 operations (0 events); quarantined 1 unresolved attempts;", await recovery.ReplayLossAsync(Restored, Cancel));

            await using var restoredDatabase = MainDatabase.Over(cluster.As(TestCluster.Logins.SignIn, database: Restored));
            restoredDatabase.ConfigureSecurityLedger(storage.Writer());
            Assert.True(await restoredDatabase.DrainSecurityLedgerAsync(Cancel));
            await using var restored = new SignInSite(cluster, database: restoredDatabase);
            await using var restoredWeb = new WebSite(
                cluster,
                WebSite.Calling(restored),
                database: MainDatabase.Over(cluster.As(TestCluster.Logins.Server, database: Restored))
            );

            // Even surviving owners must authenticate afresh. The cross-team grants
            // remain closed, whether their removal was confirmed or left uncertain.
            foreach (var session in new[] { alphaHome, bravoHome, alphaDriver, bravoDriver })
                Assert.Equal(HttpStatusCode.Unauthorized, (await restoredWeb.ReadAsync(session)).Status);

            await AssertFreshAccessAsync(restored, restoredWeb, alpha, bravo.Team);
            await AssertFreshAccessAsync(restored, restoredWeb, bravo, alpha.Team);
        }
        finally
        {
            await cluster.DropDatabaseAsync(Restored, Cancel);
        }
    }

    private static KeyValuePair<string, byte[]>[] NewUploads(
        LocalRecoveryStorage storage,
        string bucket,
        IReadOnlyDictionary<string, byte[]> previous
    ) => storage.Uploaded(bucket).Where(entry => !previous.ContainsKey(entry.Key)).ToArray();

    private static void AssertUploadedRemoval(
        LocalRecoveryStorage storage,
        IReadOnlyDictionary<string, byte[]> previousSource,
        IReadOnlyDictionary<string, byte[]> previousVault,
        Guid membership,
        Guid account,
        Guid team,
        bool confirmed
    )
    {
        var source = Assert.Single(NewUploads(storage, LocalRecoveryStorage.SourceBucket, previousSource));
        var vault = NewUploads(storage, LocalRecoveryStorage.Bucket, previousVault);
        Assert.Equal(confirmed ? 2 : 1, vault.Length);

        using var document = JsonDocument.Parse(source.Value);
        var operation = document.RootElement;
        Assert.Equal(2, operation.GetProperty("version").GetInt32());
        var id = operation.GetProperty("operationId").GetGuid();
        var removal = Assert.Single(operation.GetProperty("events").EnumerateArray());
        Assert.Equal(1, removal.GetProperty("version").GetInt32());
        Assert.Equal("membership-deleted", removal.GetProperty("kind").GetString());
        Assert.Equal(membership, removal.GetProperty("targetId").GetGuid());
        Assert.Equal(account, removal.GetProperty("accountId").GetGuid());
        Assert.Equal(team, removal.GetProperty("teamId").GetGuid());
        Assert.Equal("driver", removal.GetProperty("priorRole").GetString());

        Assert.StartsWith($"source/{id:D}/committed-", source.Key);
        var intent = Assert.Single(vault, entry => entry.Key.StartsWith($"security/{id:D}/intent-", StringComparison.Ordinal));
        Assert.Equal(source.Value, intent.Value);
        if (confirmed)
        {
            var confirmation = Assert.Single(vault, entry => entry.Key.StartsWith($"security/{id:D}/committed-", StringComparison.Ordinal));
            Assert.Equal(source.Value, confirmation.Value);
        }
    }

    private MainDatabase ProtectedDatabase(LocalRecoveryStorage storage)
    {
        var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        database.ConfigureSecurityLedger(storage.Writer());
        return database;
    }

    private async Task<InvitationLink> MakeTeamAsync(string name)
    {
        var token = InvitationLink.NewToken();
        await using var database = cluster.Service(TestCluster.Logins.SignIn, pool: 1);
        var made = Assert.IsType<TeamMaking.Made>(
            await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(name, $"Owner of {name}", World.OwnerAddress(name), InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                World.Unmailed,
                Cancel
            )
        );
        return new InvitationLink(made.Team, token);
    }

    private static async Task<Member> EnrolAsync(SignInSite site, InvitationLink link)
    {
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        var key = new SoftAuthenticator();
        var accepted = await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        return new Member(link.Team, SoftAuthenticator.UserHandleOf(opened.Options), key);
    }

    private static async Task<Answer> AuthenticateAsync(SignInSite site, Member member)
    {
        var begun = await site.BeginAsync();
        Assert.Equal(HttpStatusCode.OK, begun.Status);
        var finished = await site.FinishAsync(begun.Ceremony, member.Key.Assert(begun.Options, SignInSite.Origin));
        Assert.Equal(HttpStatusCode.OK, finished.Status);
        Assert.Equal(member.Account, finished.Json.GetProperty("account").GetGuid());
        return finished;
    }

    private static async Task<string> TeamPassAsync(SignInSite site, Member member, Guid team)
    {
        var finished = await AuthenticateAsync(site, member);
        var picked = await site.TeamAsync(finished.Json.GetProperty("pass").GetString()!, team);
        Assert.Equal(HttpStatusCode.OK, picked.Status);
        return picked.Json.GetProperty("pass").GetString()!;
    }

    private static async Task<WebSession> SignInAsync(SignInSite site, WebSite web, Member member, Guid team)
    {
        var teamPass = await TeamPassAsync(site, member, team);
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var coded = await site.CodeAsync(teamPass, challenge);
        Assert.Equal(HttpStatusCode.OK, coded.Status);
        var created = await web.CreateAsync(coded.Json.GetProperty("code").GetString()!, verifier);
        Assert.Equal(HttpStatusCode.OK, created.Status);
        var cookie = Assert.Single(created.SetCookies);
        var token = cookie["__session=".Length..cookie.IndexOf(';', StringComparison.Ordinal)];
        return new WebSession(token, created.Json.GetProperty("mark").GetString()!);
    }

    private static Task<Answer> RemoveAsync(SignInSite site, string pass, Guid membership) =>
        site.PostAsync(SignInApi.RemoveMemberPath, JsonSerializer.Serialize(new { pass, membership }));

    private static async Task AssertAccessAsync(WebSite web, WebSession session, Guid team, string role)
    {
        var read = await web.ReadAsync(session);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Equal(team, read.Json.GetProperty("team").GetProperty("id").GetGuid());
        Assert.Equal(role, read.Json.GetProperty("role").GetString());
    }

    private static async Task AssertFreshAccessAsync(SignInSite site, WebSite web, Member member, Guid removedTeam)
    {
        var finished = await AuthenticateAsync(site, member);
        var only = Assert.Single(finished.Json.GetProperty("teams").EnumerateArray());
        Assert.Equal(member.Team, only.GetProperty("id").GetGuid());
        Assert.Equal("owner", only.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await site.TeamAsync(finished.Json.GetProperty("pass").GetString()!, removedTeam)).Status);
        await AssertAccessAsync(web, await SignInAsync(site, web, member, member.Team), member.Team, "owner");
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
}
