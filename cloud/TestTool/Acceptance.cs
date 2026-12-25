using System.Net;
using System.Security.Cryptography;
using Inferno.Uploader;

namespace InfernoCloud.TestTool;

/// <summary>What a release must still do. A step that fails ends the run, but for its clean-up.</summary>
public sealed class Acceptance(Services services, Func<Services, TestUser, string, byte[], Task> browse, TextWriter output)
{
    private readonly List<TestUser> owners = [];
    private readonly List<Guid> files = [];
    private string? uploader;

    public async Task<bool> RunAsync()
    {
        var passed =
            await StepAsync("teams", MakeTeamsAsync)
            && await StepAsync("page-upload", UploadFromThePageAsync)
            && await StepAsync("uploader", UploadFromAnUploaderAsync)
            && (services.Site != Site.Staging || await StepAsync("import", AwaitImportsAsync))
            && await StepAsync("other-team", TryFromTheOtherTeamAsync);
        return await CleanUpAsync() && passed;
    }

    private Task<bool> StepAsync(string name, Func<Task<string>> step) => TestToolProgram.StepAsync(output, name, step);

    private async Task<string> MakeTeamsAsync()
    {
        owners.Add(await services.NewTeamAsync("Acceptance first"));
        owners.Add(await services.NewTeamAsync("Acceptance second"));
        return $"{owners[0].Team} and {owners[1].Team}";
    }

    private async Task<string> UploadFromThePageAsync()
    {
        var name = $"page-{Guid.NewGuid()}.xrk";
        await browse(services, owners[0], name, RandomNumberGenerator.GetBytes(4096));
        return await FoundAsync(await services.SignInAsync(owners[0]), name);
    }

    private async Task<string> UploadFromAnUploaderAsync()
    {
        var session = await services.SignInAsync(owners[0]);
        var secret = DeviceApproval.CreateSecret();
        uploader = DeviceApproval.Bearer(secret);
        await services.PostAsync(services.Site.SignIn, "/api/members/device/approve", new { pass = session.Pass, code = DeviceApproval.PairingCode(secret), name = "Acceptance" });
        if (await ContactAsync() is not { } grant || grant.TeamId != owners[0].Team)
        {
            throw new Failure("the uploader is not admitted to the team that approved it");
        }

        var (name, content) = ($"uploader-{Guid.NewGuid()}.xrz", await File.ReadAllBytesAsync(RealLog()));
        var (modified, hash) = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Convert.ToHexStringLower(SHA256.HashData(content)));
        var sent = await new DeviceSender(uploader, grant, services.Handler).SendAsync(new MemoryStream(content), name, modified, hash, CancellationToken.None);
        return sent == SendResult.Stored ? await FoundAsync(session, name) : throw new Failure($"uploader {grant.Id} ended with {sent}");
    }

    // The real log is imported and the page's random bytes are refused, by services that may have to start.
    private async Task<string> AwaitImportsAsync()
    {
        for (var asked = 0; ; asked++)
        {
            var listed = await services.PostAsync(services.Site.Web, "/api/files/list", new { before = (Guid?)null }, await services.SignInAsync(owners[0]));
            var states = listed.GetProperty("files").EnumerateArray().ToDictionary(
                file => file.GetProperty("id").GetGuid(), file => file.TryGetProperty("import", out var state) ? state.GetString() : "waiting");
            if ((states[files[0]], states[files[1]]) is ("rejected", "loaded"))
            {
                return $"file {files[1]} is imported and file {files[0]} is refused";
            }

            if (asked == 30)
            {
                throw new Failure($"file {files[0]} is {states[files[0]]}, not rejected, or file {files[1]} is {states[files[1]]}, not loaded");
            }

            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }

    // The one real log in the repository.
    private static string RealLog()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (Path.Combine(folder.FullName, "workspace_template", "data") is var data && Directory.Exists(data))
            {
                return Directory.GetFiles(data, "*.xrz").Single();
            }
        }

        throw new Failure("there is no log to upload in workspace_template/data");
    }

    private async Task<string> TryFromTheOtherTeamAsync()
    {
        var (first, second) = (await services.SignInAsync(owners[0]), await services.SignInAsync(owners[1]));
        if ((await FilesAsync(second)).Count > 0)
        {
            throw new Failure("the second team lists a file");
        }

        foreach (var id in files)
        {
            await services.PostAsync(services.Site.Web, "/api/upload/commit", new { id }, second, HttpStatusCode.Conflict);
            await ChangeAsync(second, "delete", id, HttpStatusCode.NotFound);
            await ChangeAsync(second, "purge", id, HttpStatusCode.NotFound);
            await ChangeAsync(first, "delete", id);
            await ChangeAsync(second, "restore", id, HttpStatusCode.NotFound);
            await ChangeAsync(first, "restore", id);
        }

        return $"team {owners[1].Team} reaches none of {files.Count} files";
    }

    private async Task<bool> CleanUpAsync()
    {
        var clean = uploader is null || await StepAsync("revoke", RevokeAsync);
        foreach (var owner in owners)
        {
            Session? session = null;
            Dictionary<string, Guid> left = [];
            clean &= await StepAsync("clean-up", async () =>
            {
                session = await services.SignInAsync(owner);
                left = await FilesAsync(session);
                return $"team {owner.Team} stays with its owner (#980, #731), and has {left.Count} files to purge";
            });
            foreach (var id in left.Values)
            {
                clean &= await StepAsync("purge", () => ChangeAsync(session!, "purge", id));
            }
        }

        return clean;
    }

    private async Task<string> RevokeAsync()
    {
        var id = (await ContactAsync())?.Id;
        if (id is not null)
        {
            await services.PostAsync(services.Site.SignIn, "/api/members/device/revoke", new { pass = (await services.SignInAsync(owners[0])).Pass, id });
        }

        return await ContactAsync() is null ? $"uploader {id}" : throw new Failure($"uploader {id} is still admitted");
    }

    // Not disposed of, since that would take the run's handler with it.
    private Task<DeviceGrant?> ContactAsync() => new DeviceApproval(services.Handler).ContactAsync(uploader!, CancellationToken.None);

    private async Task<string> ChangeAsync(Session session, string change, Guid id, HttpStatusCode expected = HttpStatusCode.OK)
    {
        await services.PostAsync(services.Site.Web, $"/api/files/{change}", new { id }, session, expected);
        return $"file {id}";
    }

    private async Task<string> FoundAsync(Session session, string name)
    {
        files.Add((await FilesAsync(session)).TryGetValue(name, out var id) ? id : throw new Failure("the team does not list the file as stored"));
        return $"file {id}";
    }

    private async Task<Dictionary<string, Guid>> FilesAsync(Session session)
    {
        var stored = await services.PostAsync(services.Site.Web, "/api/files/list", new { before = (Guid?)null }, session);
        var deleted = await services.PostAsync(services.Site.Web, "/api/files/list", new { before = (Guid?)null, deleted = true }, session);
        return stored.GetProperty("files").EnumerateArray().Concat(deleted.GetProperty("files").EnumerateArray())
            .Where(file => file.GetProperty("status").GetString() != "uploading")
            .ToDictionary(file => file.GetProperty("name").GetString()!, file => file.GetProperty("id").GetGuid());
    }
}
