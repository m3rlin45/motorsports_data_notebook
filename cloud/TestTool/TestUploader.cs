using System.Security.Cryptography;
using Inferno.Client;
using Inferno.Uploader;

namespace InfernoCloud.TestTool;

/// <summary>The Windows uploader below its window, linked by a test user to their team as inferno is.</summary>
public sealed class TestUploader
{
    private readonly Services services;
    private readonly string name;
    private readonly ServiceClient client;
    private readonly Linked linked;

    private TestUploader(Services services, string name, ServiceClient client, Linked linked) =>
        (this.services, this.name, this.client, this.linked) = (services, name, client, linked);

    public string? TeamName => linked.TeamName;

    public static async Task<TestUploader> LinkAsync(Services services, TestUser user, string name)
    {
        var client = new ServiceClient(services.Hosts, services.Handler);
        var linking = new Linking(client, name, Linking.Uploader);
        var linked = await linking.RedeemAsync(await services.ApproveAsync(user, linking.Address));
        return linked is not null && linked.Team == user.Team
            ? new TestUploader(services, name, client, linked)
            : throw new Failure("the uploader is not linked to the team that approved it");
    }

    /// <summary>How the upload ended, and how many of the file's bytes were read for storage.</summary>
    public async Task<(SendResult Ended, long Read)> SendAsync(string file, byte[] content)
    {
        using var stream = new MemoryStream(content);
        var ended = await new LinkedSender(client, linked).SendAsync(
            stream, file, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Convert.ToHexStringLower(SHA256.HashData(content)), CancellationToken.None);
        return (ended, stream.Position);
    }

    /// <summary>Asks for the team's files, as inferno may.</summary>
    public async Task<int> ListFilesAsync()
    {
        try
        {
            await client.PostAsync(services.Site.Web, "/api/files/list", new { before = (Guid?)null }, linked.Token);
            return 200;
        }
        catch (CallFailed refused)
        {
            return refused.Status;
        }
    }

    /// <summary>Ends it as the Team page does, by its id, and finds it refused.</summary>
    public async Task<Guid> EndAsync(Session session)
    {
        var id = await services.LinkedIdAsync(session, name);
        await services.PostAsync(services.Site.SignIn, "/api/cli/end", new { pass = session.Pass, id });
        return (await SendAsync("ended.xrk", [1])).Ended == SendResult.Revoked ? id : throw new Failure($"uploader {id} is still admitted");
    }
}
