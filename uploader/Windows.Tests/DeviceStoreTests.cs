using System.Net;
using System.Text;

namespace Inferno.Uploader.Tests;

public sealed class DeviceStoreTests
{
    [Fact]
    public void EnvironmentHasItsOwnLocalIdentityAndTeamPage()
    {
#if UPLOADER_PRODUCTION
        Assert.Equal("Uploader-Production", UploaderEnvironment.DataFolder);
        Assert.Equal("InfernoUploader-Production", UploaderEnvironment.StartupEntry);
        Assert.Equal("Inferno Uploader", UploaderEnvironment.Title);
        Assert.Equal("https://auth.inferno.racing/team", UploaderEnvironment.TeamPage);
#else
        Assert.Equal("Uploader", UploaderEnvironment.DataFolder);
        Assert.Equal("InfernoUploader", UploaderEnvironment.StartupEntry);
        Assert.Equal("Inferno Uploader (Staging)", UploaderEnvironment.Title);
        Assert.Equal("https://auth.staging.inferno.racing/team", UploaderEnvironment.TeamPage);
#endif
    }

    [Fact]
    public async Task ProtectedGrantSurvivesRestartAndCannotBeRebound()
    {
        var directory = Directory.CreateTempSubdirectory("inferno-device-test-");
        try
        {
            var store = new DeviceStore(directory.FullName);
            var grant = new DeviceGrant(Guid.NewGuid(), Guid.NewGuid(), "Offline team");
            var secret = Enumerable.Range(0, 32).Select(n => (byte)n).ToArray();
            Assert.Null(store.Load());
            store.Save(grant, secret);
            var encrypted = File.ReadAllBytes(Assert.Single(directory.GetFiles()).FullName);
            Assert.Equal(-1, encrypted.AsSpan().IndexOf(secret));
            Assert.Equal(-1, encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(DeviceApproval.Bearer(secret))));
            Assert.Equal(-1, encrypted.AsSpan().IndexOf(Encoding.UTF8.GetBytes(DeviceApproval.PairingCode(secret))));

            var otherGrant = grant with { Id = Guid.NewGuid() };
            Assert.Throws<IOException>(() => store.Save(otherGrant, new byte[32]));
            using var restored = Assert.IsType<DeviceLink>(new DeviceStore(directory.FullName).Load());
            Assert.Equal(grant, restored.Grant);
            using var approval = new DeviceApproval(new OfflineApproval(DeviceApproval.Bearer(secret), grant));
            Assert.Equal(grant, await restored.ContactAsync(approval, TestContext.Current.CancellationToken));

            Assert.NotEqual(store.QueuePath(grant), store.QueuePath(otherGrant));
            Assert.NotEqual(store.QueuePath(grant), store.QueuePath(grant with { TeamId = Guid.NewGuid() }));
            store.Forget();
            Assert.Null(store.Load());
            store.Save(otherGrant, new byte[32]);
            using var replacement = Assert.IsType<DeviceLink>(store.Load());
            Assert.Equal(otherGrant, replacement.Grant);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void OnlyLatestPreviousQueueForSameTeamIsOffered()
    {
        var directory = Directory.CreateTempSubdirectory("inferno-device-test-");
        try
        {
            var store = new DeviceStore(directory.FullName);
            var grant = new DeviceGrant(Guid.NewGuid(), Guid.NewGuid(), "Offline team");
            CreateQueue(grant with { Id = Guid.NewGuid() }, DateTime.UtcNow.AddDays(-1));
            string latest = CreateQueue(grant with { Id = Guid.NewGuid() }, DateTime.UtcNow.AddHours(-1));
            CreateQueue(grant with { TeamId = Guid.NewGuid() }, DateTime.UtcNow);
            Assert.Equal(latest, store.FindPreviousQueue(grant));
            CreateQueue(grant, DateTime.UtcNow);
            Assert.Equal(latest, store.FindPreviousQueue(grant));
            Assert.Null(store.FindPreviousQueue(grant with { TeamId = Guid.NewGuid() }));

            string CreateQueue(DeviceGrant previous, DateTime updated)
            {
                string path = store.QueuePath(previous);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "{}");
                File.SetLastWriteTimeUtc(path, updated);
                return path;
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class OfflineApproval(string token, DeviceGrant grant) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer " + token, request.Headers.Authorization?.ToString());
            string body = System.Text.Json.JsonSerializer.Serialize(new { id = grant.Id, teamId = grant.TeamId, teamName = grant.TeamName });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
