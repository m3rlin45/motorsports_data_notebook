using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using InfernoCloud.Cli;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using InfernoCloud.TestTool;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace InfernoCloud.Tests;

// The test tool against the real services, with this class in the place of Cloud Run, of Cloud Storage and, unless
// INFERNO_TEST_CHROME names a Chrome, of the browser.
[Collection(DatabaseCollection.Name)]
public sealed class TestToolTests(TestCluster cluster) : HttpMessageHandler, IUploadStorage, IImportQueue, IAsyncLifetime
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("test-tool-");
    private SignInSite signIn = null!;
    private WebSite web = null!;
    private Deployment here = Deployment.Staging;
    private readonly HashSet<(string Name, string Value)> secrets = [];
    private bool refuseUploader;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await World.DeployAsync(cluster, Cancel);

    public ValueTask DisposeAsync()
    {
        folder.Delete(recursive: true);
        return ValueTask.CompletedTask;
    }

    private async Task<(int Exit, string Said)> RunAsync(params string[] args)
    {
        await using var signInSite = signIn = new SignInSite(cluster, here, uploadsEnabled: true);
        await using var webSite = web = new WebSite(cluster, WebSite.Calling(signIn, here), services => services.AddSingleton(here).AddSingleton<IUploadStorage>(this).AddSingleton<IImportQueue>(this));
        await using var said = new StringWriter();
        var exit = await TestToolProgram.RunAsync(args, this, () => Task.FromResult("a-token"), MakeAsync, folder.FullName, BrowseAsync, said);
        Assert.All(folder.GetFiles("*", SearchOption.AllDirectories), file => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, file.UnixFileMode));
        return (exit, said.ToString());
    }

    private async Task BrowseAsync(Services services, TestUser user, string name, byte[] content)
    {
        if (Environment.GetEnvironmentVariable("INFERNO_TEST_CHROME") is { Length: > 0 } chrome)
        {
            await Browser.UploadAsync(services.Site, user, name, content, chrome, page => page.Context.RouteAsync("**/*", ServeAsync));
            return;
        }

        var session = await services.SignInAsync(user);
        var file = new { name, size = content.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(content)), modifiedMs = 0 };
        var begun = await services.PostAsync(services.Site.Web, "/api/upload/init", file, session);
        await services.PostAsync(services.Site.Web, "/api/upload/commit", new { id = begun.GetProperty("id") }, session);
    }

    // To Chrome: the pages from their folders, as Hosting serves them, and the rest as the tool is answered.
    private async Task ServeAsync(IRoute route)
    {
        var url = new Uri(route.Request.Url);
        if (route.Request.Method == "GET")
        {
            var page = url.AbsolutePath == "/" ? "/index.html" : Path.HasExtension(url.AbsolutePath) ? url.AbsolutePath : $"{url.AbsolutePath}.html";
            await route.FulfillAsync(new() { Path = $"{AppContext.BaseDirectory}/cloud/{(url.GetLeftPart(UriPartial.Authority) == here.SignInOrigin ? "signin_web" : "web")}{page}" });
            return;
        }

        await Browser.ForwardAsync(route, this, here.WebOrigin);
    }

    // Keeps every credential that passes, for what must neither print nor log one.
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var asked = request.Method == HttpMethod.Post ? await request.Content!.ReadAsStringAsync(cancel) : "";
        var answer = await AnswerAsync(request, cancel);
        foreach (Match held in Regex.Matches(asked + await answer.Content.ReadAsStringAsync(cancel), """"(token|code|verifier|view|url)":"([^"]+)""""))
        {
            secrets.Add((held.Groups[1].Value, Regex.Unescape(held.Groups[2].Value)));
        }

        return answer;
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var url = request.RequestUri!;
        return refuseUploader && url.AbsolutePath == "/api/upload/init" && request.Headers.Authorization is not null ? new(HttpStatusCode.Forbidden)
            : url.Host is "storage.googleapis.com" or "127.0.0.1" || url.IsLoopback && url.AbsolutePath == "/local-storage"
                ? Kept(request.Content?.Headers.ContentRange)
            : url.GetLeftPart(UriPartial.Authority) == here.SignInOrigin ? await new HttpMessageInvoker(signIn.Handler()).SendAsync(request, cancel)
            : url.GetLeftPart(UriPartial.Authority) == here.WebOrigin ? await new HttpMessageInvoker(web.Handler()).SendAsync(request, cancel)
            : new(HttpStatusCode.OK) { Content = JsonContent.Create(await RunJobAsync(request)) };
    }

    // Storage's answer to a chunk: done, or how far it has got.
    private static HttpResponseMessage Kept(ContentRangeHeaderValue? sent)
    {
        if (sent is null or { HasRange: true } && sent?.To + 1 == sent?.Length)
        {
            return new(HttpStatusCode.OK);
        }

        var more = new HttpResponseMessage(HttpStatusCode.PermanentRedirect);
        if (sent!.HasRange)
        {
            more.Headers.TryAddWithoutValidation("Range", $"bytes=0-{sent.To}");
        }

        return more;
    }

    private async Task<object> RunJobAsync(HttpRequestMessage request)
    {
        Assert.Equal("Bearer a-token", request.Headers.Authorization?.ToString());
        if (request.Method == HttpMethod.Get)
        {
            return new { done = true };
        }

        var body = JsonElement.Parse(await request.Content!.ReadAsStringAsync(Cancel));
        var args = body.GetProperty("overrides").GetProperty("containerOverrides")[0].GetProperty("args").Deserialize<string[]>()!;
        Assert.Equal(["signin/InfernoCloud.SignIn.dll", "make-team"], args[..2]);
        await MakeAsync(args[2..]);
        return new { name = "an-operation" };
    }

    private async Task MakeAsync(string[] args)
    {
        var open = () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command);
        Assert.Equal(0, await MakeTeamCommand.RunAsync(args, here, open, null, TextWriter.Null, TimeProvider.System, () => [], Cancel));
    }

    Task<string> IUploadStorage.StartAsync(Guid teamId, Guid id, long size, CancellationToken cancel) =>
        Task.FromResult($"https://storage.googleapis.com/upload/storage/v1/b/inferno-racing-staging-raw/o?uploadType=resumable&upload_id={id}");

    Task IUploadStorage.CommitAsync(Guid teamId, Guid id, long size, string sha256, CancellationToken cancel) => Task.CompletedTask;

    // An import that has ended by the time the upload is answered.
    async Task IImportQueue.AddAsync(Guid team, Guid? file, CancellationToken cancel)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("update team.raw_file set import_at = now(), import_state = case when size > 4096 then 'loaded' else 'rejected' end where team_id = @team and id = @file",
            cancel, ("team", team), ("file", file!));
    }

    public Task<bool> CancelEmptyAsync(Guid teamId, Guid id, string url, CancellationToken cancel) => throw new NotSupportedException();
    public Task<DateTime?> IncomingRetentionAsync(Guid teamId, Guid id, CancellationToken cancel) => throw new NotSupportedException();
    Task IUploadStorage.CancelAsync(string url, CancellationToken cancel) => Task.CompletedTask;

    private async Task CheckCleanAsync(string said)
    {
        // Every secret of a run is 32 bytes or more, so at least 43 characters in a row: longer than an id.
        Assert.DoesNotMatch("@|://|[A-Za-z0-9_+/=-]{37,}", said);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(0, await look.ScalarAsync<long>(
            "select (select count(*) from team.raw_file where state in ('stored', 'uploading')) + (select count(*) from account.sign_in where device_name like '%uploader' and revoked_at is null)", Cancel));
    }

    [Theory]
    [InlineData("staging")]
#if DEBUG
    [InlineData("local", "--local")]
#endif
    public async Task ANewTeamsOwnerSignsInAgainFromTheFile(string environment, params string[] option)
    {
        here = Deployment.From(_ => environment)!;
        var (exit, said) = await RunAsync([.. option, "new-team", "Alpha"]);
        Assert.True(exit == 0, said);
        var made = Regex.Match(said, "^passed new-team: team (\\S+), owner (\\S+)\\s*$");
        foreach (var _ in new[] { 1, 2 })
        {
            Assert.Equal((0, $"passed sign-in: team {made.Groups[1]} as owner{Environment.NewLine}"), await RunAsync([.. option, "sign-in", made.Groups[2].Value]));
        }
    }

    [Fact]
    public async Task ANewTeamsMemberEnrolsAfterTheOwnerAsAnEngineerAndATestUser()
    {
        var (exit, said) = await RunAsync("new-team", "Alpha", "--member");
        Assert.True(exit == 0, said);
        var made = Regex.Match(said, "^passed new-team: team (\\S+), owner (\\S+), member (\\S+)\\s*$");
        foreach (var (user, role) in new[] { (2, "owner"), (3, "engineer") })
        {
            Assert.Equal((0, $"passed sign-in: team {made.Groups[1]} as {role}{Environment.NewLine}"), await RunAsync("sign-in", made.Groups[user].Value));
        }

        await using var look = cluster.AsSuperuser();
        Assert.Equal("engineer t, owner t", await look.ScalarAsync<string>(
            "select string_agg(format('%s %s', m.role, a.is_test), ', ' order by m.role) from team.membership m join account.user_account a on a.id = m.user_id", Cancel));
    }

    [Theory]
    [InlineData("staging")]
#if DEBUG
    [InlineData("local", "--local")]
#endif
    public async Task TheAcceptanceRunPassesTwiceInARow(string environment, params string[] option)
    {
        here = Deployment.From(_ => environment)!;
        foreach (var _ in new[] { 1, 2 })
        {
            var (exit, said) = await RunAsync([.. option, "acceptance"]);
            Assert.True(exit == 0, said);
            Assert.Equal($"teams page-upload uploader {(environment == "staging" ? "import " : "")}other-team client client-read-only client-unlinked client-removed revoke clean-up purge purge purge clean-up", string.Join(' ', Regex.Matches(said, "(?m)^passed ([a-z-]+): ").Select(line => line.Groups[1])));
            await CheckCleanAsync(said);
        }
    }

    [Fact]
    public async Task TheRecoveryFixtureLeavesTheOriginalOwnersAndReportsOnlyTheRecoveryPointAndIds()
    {
        var (exit, said) = await RunAsync("recovery-fixture");
        Assert.True(exit == 0, said);
        await CheckCleanAsync(said);
        var fixture = JsonElement.Parse(said);
        await using (var source = cluster.As(TestCluster.Logins.Migrator))
        {
            await Evidence.CheckAsync(source, fixture, revoked: true, Cancel);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Evidence.CheckAsync(source, fixture, revoked: false, Cancel));
        }
        var point = fixture.GetProperty("point").GetDateTime();
        var account = fixture.GetProperty("account").GetGuid();
        var team = fixture.GetProperty("team").GetGuid();
        var control = fixture.GetProperty("controlAccount").GetGuid();
        var controlTeam = fixture.GetProperty("controlTeam").GetGuid();

        await using var look = cluster.AsSuperuser();
        Assert.True(await look.ScalarAsync<bool>(
            "select exists (select from account.sign_in where team_id = @team and id = @uploader and created_at < @point and revoked_at > @point)",
            Cancel, ("team", team), ("uploader", fixture.GetProperty("uploader").GetGuid()), ("point", point)));
        Assert.False(await look.ScalarAsync<bool>(
            "select exists (select from account.credential where id = @id)",
            Cancel, ("id", fixture.GetProperty("credential").GetGuid())));
        foreach (var (owner, owned, credential) in new[] { (account, team, "retainedCredential"), (control, controlTeam, "controlCredential") })
        {
            Assert.True(await look.ScalarAsync<bool>(
                """
                select exists (
                    select from account.credential c
                    join team.membership m using (user_id)
                    join account.user_account a on a.id = c.user_id
                    join operator.team t on t.id = m.team_id
                    where c.id = @id and c.user_id = @owner and m.team_id = @team and m.role = 'owner' and c.created_at < @point
                        and a.is_test and t.is_test
                )
                """,
                Cancel, ("id", fixture.GetProperty(credential).GetGuid()), ("owner", owner), ("team", owned), ("point", point)));
        }
    }

    [Fact]
    public async Task NoCommandPrintsACredentialAndNoServiceLogsOne()
    {
        using var log = new EveryLogLine();
        await using var signInSite = signIn = new SignInSite(cluster, here, log.Add, uploadsEnabled: true);
        await using var webSite = web = new WebSite(cluster, WebSite.Calling(signIn, here), services => services.AddSingleton<IUploadStorage>(this).AddSingleton<IImportQueue>(this));
        var tool = new Services(Site.Staging, this, () => Task.FromResult("a-token"), MakeAsync, folder.FullName);
        var cli = new TestCli(tool, await tool.NewTeamAsync("Alpha"), folder.FullName);
        secrets.Clear();

        var path = Path.Combine(folder.FullName, "one.xrk");
        await File.WriteAllBytesAsync(path, RandomNumberGenerator.GetBytes(5000), Cancel);
        await cli.RunAsync(Exit.Done, "link", "--json");
        var id = (await cli.ReadAsync("upload", path)).GetProperty("id").GetString()!;
        string[][] commands = [["upload", path], ["whoami"], ["files", "list"], ["files", "delete", id], ["files", "restore", id], ["team"], ["audit"], ["uploaders"]];
        foreach (var command in commands)
        {
            await cli.RunAsync(Exit.Done, command);
            await cli.RunAsync(command is [_, "delete" or "restore", ..] ? Exit.Refused : Exit.Done, [.. command, "--json"]);
        }

        await cli.RunAsync(Exit.Refused, "files", "retry", id);
        await cli.RunAsync(Exit.Refused, "link", "--json");
        await cli.RunAsync(Exit.Done, "unlink", "--json");
        await cli.RunAsync(Exit.Done, "link");
        await cli.RunAsync(Exit.Done, "unlink");

        Assert.Equal(commands.Length + 3, CommandLine.Commands.Count); // retry, link and unlink
        Assert.Equal(["code", "token", "url", "verifier", "view"], secrets.Select(each => each.Name).Distinct().Order());
        var written = string.Join('\n', [cli.Said, .. web.Log.Lines.Concat(log.Lines).Select(line => line.Message)]);
        Assert.All(secrets, secret => Assert.DoesNotContain(secret.Value, written, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARefusedUploadFailsTheRunWhichStillCleansUp()
    {
        refuseUploader = true;
        var (exit, said) = await RunAsync("acceptance");
        Assert.True(exit == 1, said);
        Assert.Matches("failed uploader: the uploader ended with Revoked\\s+passed revoke: .*\\s+passed clean-up: .*\\s+passed purge: ", said);
        await CheckCleanAsync(said);
    }

    [Fact]
    public async Task TheProductionBuildOfTheUploaderIsRefused()
    {
        string[] arguments = ["msbuild", $"{AppContext.BaseDirectory}/../../../../TestTool/InfernoCloud.TestTool.csproj", "-t:PrepareForBuild", "-p:UploaderEnvironment=Production"];
        using var build = Process.Start(new ProcessStartInfo("dotnet", arguments) { RedirectStandardOutput = true })!;
        Assert.Contains("uses the staging build of the uploader alone", await build.StandardOutput.ReadToEndAsync(Cancel), StringComparison.Ordinal);
        await build.WaitForExitAsync(Cancel);
        Assert.NotEqual(0, build.ExitCode);
    }
}
