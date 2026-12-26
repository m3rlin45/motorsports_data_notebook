using System.Security.Cryptography;
using Inferno.Client;
using Inferno.Uploader;

namespace InfernoCloud.TestTool;

/// <summary>The Windows uploader below its window, linked by a test user to their team as inferno is.</summary>
public sealed class TestUploader
{
    private readonly Services services;
    private readonly string name;
    private readonly LinkedSender sender;

    private TestUploader(Services services, string name, LinkedSender sender) => (this.services, this.name, this.sender) = (services, name, sender);

    public static async Task<TestUploader> LinkAsync(Services services, TestUser user, string name)
    {
        var client = new ServiceClient(services.Hosts, services.Handler);
        var linking = new Linking(client, name, Linking.Uploader);
        var linked = await linking.RedeemAsync(await services.ApproveAsync(user, linking.Address));
        return linked is not null && linked.Team == user.Team
            ? new TestUploader(services, name, new LinkedSender(client, linked))
            : throw new Failure("the uploader is not linked to the team that approved it");
    }

    public Task<SendResult> SendAsync(string file, byte[] content) =>
        sender.SendAsync(new MemoryStream(content), file, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Convert.ToHexStringLower(SHA256.HashData(content)), CancellationToken.None);

    /// <summary>Ends it as the Team page does, by its id, and finds it refused.</summary>
    public async Task<Guid> EndAsync(Session session)
    {
        var id = await services.LinkedIdAsync(session, name);
        await services.PostAsync(services.Site.SignIn, "/api/cli/end", new { pass = session.Pass, id });
        return await SendAsync("ended.xrk", [1]) == SendResult.Revoked ? id : throw new Failure($"uploader {id} is still admitted");
    }
}
