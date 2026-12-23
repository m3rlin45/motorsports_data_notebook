using System.Net.Http.Headers;
using System.Text.Json;
using InfernoCloud.Client;
using InfernoCloud.Master;
using InfernoCloud.Service;
using InfernoCloud.TestTool;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

// Staging as the test tool reaches it: the real sign-in service, web app and operator API, each at its own address,
// over a database, as a service account that IAP lets by, with the storage stood in for (StorageStandIn). Every secret
// a request or an answer carries is noted on its way, and none is in what the tool prints.
internal sealed class StagingSite : HttpMessageHandler, IAsyncDisposable
{
    private static readonly string[] SecretNames = ["pass", "token", "link", "code", "verifier", "confirmation", "view", "mark", "url"];

    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("test-tool-");
    private readonly SignInSite signIn;
    private readonly WebSite web;
    private readonly MasterSite master;
    private readonly StorageStandIn storage = new();
    private readonly Dictionary<string, HttpMessageInvoker> hosts;
    private readonly HashSet<string> secrets = new(StringComparer.Ordinal);

    public StagingSite(TestCluster cluster, bool uploads = false)
    {
        Job = new InProcessActionJob(cluster);
        master = new MasterSite(cluster, Job);
        signIn = new SignInSite(cluster, uploadsEnabled: uploads);
        web = new WebSite(
            cluster,
            WebSite.Calling(signIn),
            services =>
            {
                if (uploads)
                {
                    services.AddSingleton<IUploadStorage>(new UploadStorage(new HttpClient(storage), StorageStandIn.Bucket, Staging.WebOrigin));
                }
            }
        );
        hosts = new()
        {
            [Staging.SignInOrigin] = new(signIn.Handler()),
            [Staging.WebOrigin] = new(web.Handler()),
            [Staging.MasterOrigin] = new(new Iap(master.Handler())),
            [StorageStandIn.Origin] = new(storage),
        };
        Browse = VisitAsync;
    }

    public string Users => Path.Combine(folder.FullName, "users.json");

    public InProcessActionJob Job { get; }

    /// <summary>Whether the job starts again once the tool itself asks for a start.</summary>
    public bool StartsWhenAsked { get; set; }

    // What answers in a service's place, or null for the service's own answer.
    public Func<HttpRequestMessage, HttpResponseMessage?> Fault { get; set; } = _ => null;

    public Func<Hidden, string?, CancellationToken, Task<BrowserVisit>> Browse { get; set; }

    // IAP as far as the tool meets it: the bearer token gives the assertion of the account that signed it. The token
    // here is that assertion.
    private sealed class Iap(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            request.Headers.Add(IapAssertion.Header, request.Headers.Authorization!.Parameter);
            return base.SendAsync(request, cancel);
        }
    }

    public Task<Hidden> SignAsync(CancellationToken cancel) =>
        Task.FromResult(new Hidden(IapSigner.Shared.Assertion(email: IapSigner.Pipeline, subject: IapSigner.PipelineSubject)));

    public async Task<(int Exit, string Said)> RunAsync(params string[] args)
    {
        var cancel = TestContext.Current.CancellationToken;
        using var said = new StringWriter();
        var exit = await TestToolProgram.RunAsync(
            ["--file", Users, .. args],
            this,
            SignAsync,
            Browse,
            said,
            said,
            TimeProvider.System,
            cancel
        );
        using var kept = File.Exists(Users) ? JsonDocument.Parse(await File.ReadAllBytesAsync(Users, cancel)) : null;
        foreach (var account in kept?.RootElement.GetProperty("accounts").EnumerateArray() ?? default)
        {
            secrets.Add(account.GetProperty("passkey").GetProperty("privateKey").GetString()!);
        }

        Assert.True(secrets.Count > 1);
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, said.ToString(), StringComparison.Ordinal));
        return (exit, said.ToString());
    }

    // The browser's visit by the routes its pages call, with a software passkey: BrowserTests has a real one.
    private async Task<BrowserVisit> VisitAsync(Hidden link, string? file, CancellationToken cancel)
    {
        var (service, app) = (Client(Staging.SignInOrigin), Client(Staging.WebOrigin));
        var calls = new SignInCalls(service);
        var (team, token) = (Guid.Parse(link.Text.Split('#', '.')[^2]), new Hidden(link.Text.Split('.')[^1]));
        var opened = await calls.OpenInvitationAsync(team, token, cancel);
        var accepted = await calls.AcceptInvitationAsync(team, token, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, Staging.SignInOrigin), TestUsers.Adult, cancel);
        var (verifier, challenge) = WebAppSession.NewVerifier();
        var code = await calls.MakeCodeAsync(await calls.PickTeamAsync(accepted.Pass, team, cancel), challenge, cancel);
        var session = await WebAppSession.CreateAsync(app, code, verifier, cancel);
        if (file is not null)
        {
            byte[] content = [.. link.Text.Select(each => (byte)each)];
            var begun = await session.BeginUploadAsync(new FileToUpload(file, content.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)), 0), cancel);
            await StorageUpload.SendAsync(this, begun.Url!, content, cancel);
            await session.CommitUploadAsync(begun.Id, cancel);
        }

        return new BrowserVisit(true, file is not null, "uploading the file");

        ServiceClient Client(string origin) => new("The service", origin, this, TimeProvider.System);
    }

    public Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancel) => SendAsync(request, cancel);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        await NoteAsync(request.Content, request.Headers, "Cookie", cancel);
        if (request.Headers.Authorization?.Parameter is { } bearer)
        {
            secrets.Add(bearer);
        }

        if (StartsWhenAsked && request.RequestUri!.AbsolutePath == ApiRoutes.PagesPrefix + MasterApi.ActionRunRoute)
        {
            Job.Fails = false;
        }

        var response = Fault(request) ?? await hosts[request.RequestUri!.GetLeftPart(UriPartial.Authority)].SendAsync(request, cancel);
        await NoteAsync(response.Content, response.Headers, "Set-Cookie", cancel);
        return response;
    }

    private async Task NoteAsync(HttpContent? content, HttpHeaders headers, string cookies, CancellationToken cancel)
    {
        if (content?.Headers.ContentType?.MediaType == "application/json")
        {
            await content.LoadIntoBufferAsync(cancel);
            using var body = JsonDocument.Parse(await content.ReadAsByteArrayAsync(cancel));
            foreach (var property in body.RootElement.EnumerateObject().Where(each => SecretNames.Contains(each.Name)))
            {
                secrets.Add(property.Value.GetString()?.Split('#')[^1] ?? "");
            }
        }

        foreach (var cookie in headers.TryGetValues(cookies, out var values) ? values : [])
        {
            secrets.Add(cookie.Split(';')[0].Split('=', 2)[1]);
        }

        secrets.Remove("");
    }

    public async ValueTask DisposeAsync()
    {
        await web.DisposeAsync();
        await master.DisposeAsync();
        await signIn.DisposeAsync();
        storage.Dispose();
        folder.Delete(recursive: true);
    }
}
