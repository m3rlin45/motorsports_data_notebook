using System.Net;
using System.Security.Cryptography;
using Inferno.Uploader;
using InfernoCloud.Client;

namespace InfernoCloud.TestTool;

/// <summary>
/// The acceptance run (#979): what a release must still do on staging, as its users do it, with two
/// teams made for the run. Each step is said as passed, failed or skipped, with ids alone. A step that
/// failed stops only the steps that need what it makes, and the last one always cleans up, through the
/// product's own routes.
/// </summary>
/// <param name="browse">The browser's visit (<see cref="Browser.VisitAsync"/>).</param>
public sealed class AcceptanceRun(
    HttpMessageHandler handler,
    OperatorApi operators,
    TestUsers users,
    UserFile file,
    Func<Hidden, string?, CancellationToken, Task<BrowserVisit>> browse,
    TextWriter output,
    TimeProvider clock
)
{
    /// <summary>How long a new grant can take to be in force, as Google says of IAM.</summary>
    public static readonly TimeSpan LongestGrant = TimeSpan.FromMinutes(7);

    private static readonly TimeSpan AskEvery = TimeSpan.FromSeconds(20);

    // Both together end within the time of the job that starts the run (cloud-deploy-staging.yml).
    private static readonly TimeSpan LongestRun = TimeSpan.FromMinutes(25);
    private static readonly TimeSpan LongestCleanUp = TimeSpan.FromMinutes(5);

    private readonly FixtureBuilder builder = new(operators, users, file, clock);
    private readonly List<Guid> files = [];
    private Fixture? fixture;
    private bool uploads;
    private string? uploader;
    private BrowserVisit? visit;
    private string browsersFile = "";
    private bool failed;

    private FixtureTeam First => (fixture ?? throw new Skipped("there is no fixture.")).First;

    private FixtureTeam Second => (fixture ?? throw new Skipped("there is no fixture.")).Second;

    /// <summary>Whether no step failed.</summary>
    public async Task<bool> RunAsync(CancellationToken cancel)
    {
        using var limit = new CancellationTokenSource(LongestRun, clock);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token);
        await StepAsync("operator", AdmitAsync, stop.Token);
        await StepAsync("fixture", MakeFixtureAsync, stop.Token);
        await StepAsync("web-upload", UploadOnTheWebAsync, stop.Token);
        await StepAsync("uploader", UploadFromAnUploaderAsync, stop.Token);
        await StepAsync("other-team", LookFromTheOtherTeamAsync, stop.Token);
        await StepAsync("roles", RefuseEachRoleAsync, stop.Token);
        await StepAsync("browser", VisitAsync, stop.Token);
        await StepAsync("browser-upload", FindTheBrowsersFileAsync, stop.Token);

        using var last = new CancellationTokenSource(LongestCleanUp, clock);
        await StepAsync("clean-up", CleanUpAsync, last.Token);
        return !failed;
    }

    private async Task StepAsync(string name, Func<CancellationToken, Task<string>> step, CancellationToken cancel)
    {
        var (how, said) = ("failed", "");
        try
        {
            cancel.ThrowIfCancellationRequested();
            (how, said) = ("passed", await step(cancel));
        }
        catch (Skipped skipped)
        {
            (how, said) = ("skipped", skipped.Message);
        }
        catch (Exception ended) when (ended is ToolFailure or ServiceFailure)
        {
            said = ended.Message;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            said = "the run was stopped, or its time was up.";
        }
        catch (Exception ended)
        {
            // Its message could hold a value of a request, so only its kind and place are said.
            said = $"it ended with {ended.GetType().Name}.{Environment.NewLine}{ended.StackTrace}";
        }

        failed |= how == "failed";
        output.WriteLine($"{how} {name}: {said}");
    }

    private async Task<string> AdmitAsync(CancellationToken cancel)
    {
        var told = false;
        for (var from = clock.GetTimestamp(); ; await Task.Delay(AskEvery, clock, cancel))
        {
            try
            {
                await operators.SignInAsync(cancel);
                return "the operator API admits the service account.";
            }
            catch (NotAdmitted refused) when (clock.GetElapsedTime(from) >= LongestGrant)
            {
                throw new ToolFailure($"{refused.Message} Given up after {LongestGrant.TotalMinutes:0} minutes, the time a new grant can take to be in force.");
            }
            catch (NotAdmitted refused) when (!told)
            {
                // Asked again: a grant made by this very deploy may not be in force yet.
                told = true;
                output.WriteLine($"waiting operator: {refused.Message} Asked again for {LongestGrant.TotalMinutes:0} minutes.");
            }
            catch (NotAdmitted) { }
        }
    }

    private async Task<string> MakeFixtureAsync(CancellationToken cancel)
    {
        if (failed)
        {
            throw new Skipped("the operator API is needed for it.");
        }

        var made = await builder.OpenAsync(anew: true, cancel);
        uploads = await AsAsync(made.First, "driver", async (_, session) => (await session.ReadAsync(cancel)).UploadsEnabled, cancel);
        fixture = made;
        return $"teams {made.First.Id} and {made.Second.Id}; {(uploads ? "a driver may upload" : "uploads are off for a driver")}.";
    }

    private Task<string> UploadOnTheWebAsync(CancellationToken cancel)
    {
        NeedUploads();
        return AsAsync(
            First,
            "driver",
            async (_, session) =>
            {
                var (name, content, hash) = NewFile("web");
                var begun = await session.BeginUploadAsync(new FileToUpload(name, content.Length, hash, clock.GetUtcNow().ToUnixTimeMilliseconds()), cancel);
                if (begun is not { Status: "uploading", Url: { } address })
                {
                    throw new ToolFailure($"A new file's upload {begun.Id} did not begin.");
                }

                await StorageUpload.SendAsync(handler, address, content, cancel);
                await session.CommitUploadAsync(begun.Id, cancel);
                return $"file {await FindAsync(session, name, cancel)} is stored and listed.";
            },
            cancel
        );
    }

    private Task<string> UploadFromAnUploaderAsync(CancellationToken cancel)
    {
        NeedUploads();
        return AsAsync(
            First,
            "engineer",
            async (pass, session) =>
            {
                var secret = DeviceApproval.CreateSecret();
                uploader = DeviceApproval.Bearer(secret);
                await users.SignIn.ApproveUploaderAsync(pass.Pass, DeviceApproval.PairingCode(secret), "Test uploader", cancel);
                var grant = await ContactAsync(uploader, cancel);
                if (grant?.TeamId != First.Id)
                {
                    throw new ToolFailure("The uploader is not admitted to the team it was approved for.");
                }

                var (name, content, hash) = NewFile("uploader");
                using var sender = new DeviceSender(uploader, grant, new Shared(handler));
                using var bytes = new MemoryStream(content);
                var sent = await sender.SendAsync(bytes, name, clock.GetUtcNow().ToUnixTimeMilliseconds(), hash, cancel);
                return sent == SendResult.Stored
                    ? $"file {await FindAsync(session, name, cancel)} of uploader {grant.Id} is stored and listed."
                    : throw new ToolFailure($"The transport of uploader {grant.Id} ended with {sent}, not {SendResult.Stored}.");
            },
            cancel
        );
    }

    // By the first team's viewer, who owns the second: neither the account nor the role lets them reach across.
    private async Task<string> LookFromTheOtherTeamAsync(CancellationToken cancel)
    {
        NeedUploads();
        if (files.Count == 0)
        {
            throw new Skipped("no file was uploaded.");
        }

        await AsAsync(
            Second,
            "owner",
            async (_, session) =>
            {
                if ((await ListAsync(session, cancel)).FirstOrDefault(each => files.Contains(each.Id)) is { } seen)
                {
                    throw new ToolFailure($"The second team's list holds file {seen.Id} of the first.");
                }

                foreach (var id in files)
                {
                    await RefusedAsync($"the second team's commit of file {id}", HttpStatusCode.Conflict, () => session.CommitUploadAsync(id, cancel));
                    await RefusedAsync($"the second team's deletion of file {id}", HttpStatusCode.NotFound, () => session.DeleteFileAsync(id, cancel));
                    await RefusedAsync($"the second team's restoring of file {id}", HttpStatusCode.NotFound, () => session.RestoreFileAsync(id, cancel));
                    await RefusedAsync($"the second team's purge of file {id}", HttpStatusCode.NotFound, () => session.PurgeFileAsync(id, cancel));
                }

                return true;
            },
            cancel
        );
        return $"the second team neither sees nor reaches the first one's {files.Count}.";
    }

    // Each asks for what a role above it does elsewhere in the run in the same form: an invitation, a removal.
    private async Task<string> RefuseEachRoleAsync(CancellationToken cancel)
    {
        foreach (var (role, invited) in new[] { ("viewer", "viewer"), ("driver", "viewer"), ("engineer", "admin") })
        {
            var pass = await PassAsync(First, role, cancel);
            await RefusedAsync(
                $"a {role}'s invitation of a {invited}",
                HttpStatusCode.BadRequest,
                () => users.InviteAsync(pass, invited, "Test refused", Staging.Address("refused", Staging.NewId()), cancel)
            );
        }

        var admin = await PassAsync(First, "admin", cancel);
        var before = await users.SignIn.ReadMembersAsync(admin.Pass, cancel);
        var owner = before.Members.Single(each => each.Role == "owner").Membership;
        await RefusedAsync("an admin's removal of the owner", HttpStatusCode.BadRequest, () => users.SignIn.RemoveMemberAsync(admin.Pass, owner, cancel));

        var after = await users.SignIn.ReadMembersAsync(admin.Pass, cancel);
        return after.Members.Count == First.Members.Count && after.Invitations.Count == 0
            ? "a viewer, a driver, an engineer and an admin were each refused, and nothing changed."
            : throw new ToolFailure("A refused invitation or removal changed the team.");
    }

    private async Task<string> VisitAsync(CancellationToken cancel)
    {
        var id = Staging.NewId();
        var address = Staging.Address("browser", id);
        await users.InviteAsync(await PassAsync(First, "owner", cancel), "driver", "Test browser", address, cancel);
        var (team, token) = await operators.InvitationAsync(address, cancel);
        browsersFile = $"browser-{id}.xrk";
        visit = await browse(new Hidden($"{Staging.WebOrigin}/invited#{team:D}.{token.Text}"), uploads ? browsersFile : null, cancel);
        return visit.SignedIn ? "a member enrolled by the link and is signed in to the web app." : throw new ToolFailure($"The browser stopped at {visit.Stage}.");
    }

    private Task<string> FindTheBrowsersFileAsync(CancellationToken cancel)
    {
        NeedUploads();
        return visit is not { SignedIn: true } ? throw new Skipped("the browser did not sign in.")
            : !visit.Uploaded ? throw new ToolFailure($"The browser stopped at {visit.Stage}.")
            : AsAsync(First, "driver", async (_, session) => $"file {await FindAsync(session, browsersFile, cancel)} is stored and listed.", cancel);
    }

    /// <summary>
    /// Every file, uploader, invitation and member of the run's teams but their owners. What it cannot
    /// remove does not keep it from the rest, and fails it at the end.
    /// </summary>
    private async Task<string> CleanUpAsync(CancellationToken cancel)
    {
        if (builder.Made.Count == 0)
        {
            throw new Skipped("no team was made.");
        }

        List<string> left = [];
        var (purged, revoked, removed) = (0, 0, 0);

        async Task<int> DoneAsync(Func<Task> act)
        {
            try
            {
                await act();
                return 1;
            }
            catch (Exception ended) when (ended is ToolFailure or ServiceFailure)
            {
                left.Add(ended.Message);
                return 0;
            }
        }

        foreach (var (team, owner) in builder.Made)
        {
            if (uploader is not null && team == builder.Made[0].Team)
            {
                await DoneAsync(async () =>
                {
                    if (await ContactAsync(uploader, cancel) is { } grant)
                    {
                        await users.SignIn.RevokeUploaderAsync((await users.PassAsync(owner, team, cancel)).Pass, grant.Id, cancel);
                        revoked++;
                    }
                });
            }

            await DoneAsync(async () =>
            {
                var (_, session) = await users.SignInAsync(owner, team, cancel);
                if ((await session.ReadAsync(cancel)).FilesEnabled)
                {
                    foreach (var each in await ListAsync(session, cancel))
                    {
                        purged += await DoneAsync(() => session.PurgeFileAsync(each.Id, cancel));
                    }
                }

                await session.EndAsync(cancel);
            });

            await DoneAsync(async () =>
            {
                var pass = (await users.PassAsync(owner, team, cancel)).Pass;
                var read = await users.SignIn.ReadMembersAsync(pass, cancel);
                foreach (var each in read.Invitations)
                {
                    await DoneAsync(() => users.SignIn.RevokeInvitationAsync(pass, each.Invitation, cancel));
                }

                foreach (var each in read.Members.Where(each => each.Role != "owner"))
                {
                    removed += await DoneAsync(() => users.SignIn.RemoveMemberAsync(pass, each.Membership, cancel));
                }
            });
        }

        var teams = string.Join(" and ", builder.Made.Select(each => each.Team));
        return left.Count == 0
            ? $"purged {purged} files, revoked {revoked} uploaders, removed {removed} members; {teams} stay, with their owners."
            : throw new ToolFailure($"Something of {teams} is left: {string.Join(" ", left.Distinct())}");
    }

    private void NeedUploads()
    {
        _ = First;
        if (!uploads)
        {
            throw new Skipped("staging's uploads are off, as a driver's session says.");
        }
    }

    private Task<TeamPass> PassAsync(FixtureTeam team, string role, CancellationToken cancel) =>
        users.PassAsync(team.Members.Single(each => each.Role == role).Address, team.Id, cancel);

    /// <summary>Signs in as the team's member of a role, and signs out after. A failure between leaves the session to end with the membership.</summary>
    private async Task<T> AsAsync<T>(FixtureTeam team, string role, Func<TeamPass, WebAppSession, Task<T>> act, CancellationToken cancel)
    {
        var (pass, session) = await users.SignInAsync(team.Members.Single(each => each.Role == role).Address, team.Id, cancel);
        var done = await act(pass, session);
        await session.EndAsync(cancel);
        return done;
    }

    private static (string Name, byte[] Content, string Hash) NewFile(string who)
    {
        var content = RandomNumberGenerator.GetBytes(4096);
        return ($"{who}-{Staging.NewId()}.xrk", content, Convert.ToHexStringLower(SHA256.HashData(content)));
    }

    /// <summary>The team's files that are stored or deleted. An upload that did not end is no file yet, and staging drops it in time.</summary>
    private static async Task<List<ListedFile>> ListAsync(WebAppSession session, CancellationToken cancel) =>
        [
            .. (await session.ListFilesAsync(deleted: false, cancel)).Files.Where(each => each.Status == "stored"),
            .. (await session.ListFilesAsync(deleted: true, cancel)).Files,
        ];

    private async Task<Guid> FindAsync(WebAppSession session, string name, CancellationToken cancel)
    {
        var found =
            (await session.ListFilesAsync(deleted: false, cancel)).Files.SingleOrDefault(each => each.Name == name && each.Status == "stored")
            ?? throw new ToolFailure("The team's list does not hold the file as stored.");
        files.Add(found.Id);
        return found.Id;
    }

    private async Task<DeviceGrant?> ContactAsync(string bearer, CancellationToken cancel)
    {
        using var approval = new DeviceApproval(new Shared(handler));
        try
        {
            return await approval.ContactAsync(bearer, cancel);
        }
        catch (HttpRequestException)
        {
            throw new ToolFailure("The web app did not answer the uploader.");
        }
    }

    private static async Task RefusedAsync(string what, HttpStatusCode with, Func<Task> ask)
    {
        try
        {
            await ask();
        }
        catch (ServiceFailure refused) when (refused.Status == with)
        {
            return;
        }

        throw new ToolFailure($"Nothing refused {what}.");
    }

    // The transport disposes of its handler, and this one is the run's.
    private sealed class Shared(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private sealed class Skipped(string why) : Exception(why);
}
