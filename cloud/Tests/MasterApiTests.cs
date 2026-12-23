using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Master;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Tests;

internal sealed class MasterSite : IAsyncDisposable
{
    public static readonly string Origin = Deployment.Staging.MasterOrigin;

    private readonly WebApplicationFactory<MasterService> factory;
    private readonly MainDatabase database;

    public MasterSite(TestCluster cluster, IOperatorActionJob? job = null, bool signedIn = true, Deployment? deployment = null)
    {
        Deployment = deployment ?? Deployment.Staging;
        database = cluster.Service(TestCluster.Logins.Master, pool: ConnectionBudget.MasterPool, signedIn: signedIn);
        factory = new WebApplicationFactory<MasterService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(Deployment);
                services.AddSingleton(database);
                services.AddSingleton<ILoggerProvider>(Log);
                services.AddSingleton(IapSigner.Shared.Keys);
                if (job is not null)
                {
                    services.AddSingleton(job);
                }
            })
        );
        // Every request as IAP passes it on, with its assertion for the person (ThroughIap); no cookie jar.
        Client = factory.CreateDefaultClient(new ThroughIap(IapSigner.Shared));
    }

    public Deployment Deployment { get; }

    public HttpClient Client { get; }

    /// <summary>Every route the service maps, by its method.</summary>
    public IReadOnlyList<(HttpMethod Method, string Path)> Mapped =>
        [
            .. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .SelectMany(route =>
                    route.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods.Select(method => (new HttpMethod(method), route.RoutePattern.RawText!))
                ),
        ];

    public CapturedLog Log { get; } = new();

    public HttpMessageHandler Handler() => factory.Server.CreateHandler();

    public async Task<MasterAnswer> PostAsync(
        string route,
        string body = "{}",
        string? session = null,
        string? origin = null,
        string? header = ApiRoutes.WriteHeaderValue,
        string? assertion = null,
        bool around = false
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ApiRoutes.PagesPrefix + route) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        request.Headers.TryAddWithoutValidation("Origin", origin ?? Origin);
        if (header is not null)
        {
            request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, header);
        }

        if (session is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", $"{MasterApi.SessionCookie}={session}");
        }

        if (assertion is not null)
        {
            request.Headers.TryAddWithoutValidation(IapAssertion.Header, assertion);
        }

        request.Options.Set(ThroughIap.Around, around);
        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return new MasterAnswer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            response.Headers.TryGetValues("Set-Cookie", out var cookies) ? [.. cookies] : []
        );
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        await database.DisposeAsync();
    }
}

internal sealed record MasterAnswer(HttpStatusCode Status, string Body, string[] Cookies)
{
    public JsonElement Json
    {
        get
        {
            using var body = JsonDocument.Parse(Body);
            return body.RootElement.Clone();
        }
    }

    public string? Session =>
        Cookies.Select(cookie => cookie.Split(';')[0]).Where(pair => pair.StartsWith(MasterApi.SessionCookie + "=", StringComparison.Ordinal))
            .Select(pair => pair[(MasterApi.SessionCookie.Length + 1)..])
            .SingleOrDefault();
}

[Collection(DatabaseCollection.Name)]
public sealed class MasterApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string SignedOut = """{"error":"signed-out"}""";
    private const string Forbidden = """{"error":"forbidden"}""";
    private const string Refused = """{"error":"refused"}""";

    [Fact]
    public async Task TheApiRequiresAnIapAudienceAndDatabase()
    {
        await using var database = cluster.Service(TestCluster.Logins.Master, pool: 1, signedIn: false);

        string?[] Routes(Deployment? deployment, MainDatabase? given)
        {
            using var factory = new WebApplicationFactory<MasterService>().WithWebHostBuilder(host =>
                host.ConfigureTestServices(services =>
                {
                    if (deployment is not null)
                    {
                        services.AddSingleton(deployment);
                    }

                    if (given is not null)
                    {
                        services.AddSingleton(given);
                    }
                })
            );
            return [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText).Order(StringComparer.Ordinal)];
        }

        string[] pages = ["/", "/health", "/master.css", "/master.js", "/version"];
        Assert.Equal(pages, Routes(null, null));
        Assert.Equal(pages, Routes(Deployment.Staging, null));
        Assert.Equal(pages, Routes(null, database));
#if DEBUG
        Assert.Equal(pages, Routes(Deployment.Local, database));
#endif
        Assert.Equal(
            [.. pages.Concat(MasterApi.Routes.Concat(MasterApi.StagingRoutes).Select(route => ApiRoutes.PagesPrefix + route)).Order(StringComparer.Ordinal)],
            Routes(Deployment.Staging, database)
        );
        Assert.Equal(
            [.. pages.Concat(MasterApi.Routes.Select(route => ApiRoutes.PagesPrefix + route)).Order(StringComparer.Ordinal)],
            Routes(Deployment.Production, database)
        );
    }

    [Fact]
    public async Task SignInSetsAStrictCookieAndUsesTheVerifiedGoogleIdentity()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var site = new MasterSite(cluster);
        var signedIn = await site.PostAsync(MasterApi.SignInRoute);

        Assert.Equal((HttpStatusCode.OK, """{"signedIn":true}"""), Said(signedIn));
        var token = Assert.IsType<string>(signedIn.Session);
        Assert.NotNull(Secret.HashOf(token));
        Assert.Matches(
            "^__Host-operator=[a-zA-Z0-9_-]+; max-age=600; path=/; secure; samesite=strict; httponly$",
            Assert.Single(signedIn.Cookies)
        );

        var home = await site.PostAsync(MasterApi.HomeRoute, session: token);
        Assert.Equal(HttpStatusCode.OK, home.Status);
        Assert.Equal(IapSigner.Operator, home.Json.GetProperty("name").GetString());
        var listedTeam = Assert.Single(home.Json.GetProperty("teams").EnumerateArray());
        Assert.Equal(team.Team, listedTeam.GetProperty("id").GetGuid());
        Assert.False(home.Json.TryGetProperty("keys", out _));

        var renamed = IapSigner.Shared.Assertion(email: "renamed@example.com");
        var sameSubject = await site.PostAsync(MasterApi.HomeRoute, session: token, assertion: renamed);
        Assert.Equal(HttpStatusCode.OK, sameSubject.Status);
        Assert.Equal("renamed@example.com", sameSubject.Json.GetProperty("name").GetString());

        Assert.Contains(site.Log.Lines, line => line.Contains($"signed in as IAP subject {IapSigner.Subject}", StringComparison.Ordinal));
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains(IapSigner.Operator, StringComparison.Ordinal));
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASessionRequiresTheSameSubjectOnEveryRequest()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var token = (await site.PostAsync(MasterApi.SignInRoute)).Session!;
        // The email is the same, but authorization follows the signed immutable subject.
        var someoneElse = IapSigner.Shared.Assertion(subject: "accounts.google.com:9876543210");

        foreach (var route in new[] { MasterApi.HomeRoute, MasterApi.ActionsRoute, MasterApi.ActionRunRoute })
        {
            Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(route, session: token, assertion: someoneElse)));
        }

        Assert.Equal(0, job.Starts);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.SignOutRoute, session: token, assertion: someoneElse)).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.HomeRoute, session: token)).Status);

        var otherToken = (await site.PostAsync(MasterApi.SignInRoute, session: token, assertion: someoneElse)).Session;
        Assert.NotNull(otherToken);
        Assert.NotEqual(token, otherToken);
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute, session: otherToken)));
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.HomeRoute, session: token)).Status);
    }

    [Fact]
    public async Task SigningInAgainRotatesThePreviousCookieAndSignOutEndsTheSession()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var oldToken = (await site.PostAsync(MasterApi.SignInRoute)).Session!;
        var newToken = (await site.PostAsync(MasterApi.SignInRoute, session: oldToken)).Session!;
        Assert.NotEqual(oldToken, newToken);
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute, session: oldToken)));
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.HomeRoute, session: newToken)).Status);

        var signedOut = await site.PostAsync(MasterApi.SignOutRoute, session: newToken);
        Assert.Equal((HttpStatusCode.OK, """{"signedOut":true}"""), Said(signedOut));
        Assert.Matches("^__Host-operator=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/; secure; samesite=strict; httponly$", Assert.Single(signedOut.Cookies));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute, session: newToken)));
    }

    [Fact]
    public async Task AValidIapAssertionDoesNotExtendAnExpiredSession()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var token = (await site.PostAsync(MasterApi.SignInRoute)).Session!;
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync("update operator.operator_session set created_at = created_at - interval '10 minutes', expires_at = expires_at - interval '10 minutes'", Cancel);
        }

        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute, session: token)));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute)));
    }

    [Fact]
    public async Task BreakGlassOpenAndEndRequireSeparateConfirmationsFromTheAskingSession()
    {
        var (team, _, support) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var firstSession = (await site.PostAsync(MasterApi.SignInRoute)).Session!;
        var otherIdentity = IapSigner.Shared.Assertion(subject: "accounts.google.com:9876543210");
        var openBody = new JsonObject
        {
            ["team"] = team.Team,
            ["supportPerson"] = support.Id,
            ["hours"] = 4,
            ["reason"] = BreakGlassTests.Reason,
        };

        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, openBody.ToJsonString(), firstSession);
        Assert.Equal(HttpStatusCode.OK, open.Status);
        var openApproval = ApprovalBody(open);
        Assert.Contains(BreakGlassTests.Reason, open.Json.GetProperty("sentence").GetString(), StringComparison.Ordinal);
        Assert.Equal(
            (HttpStatusCode.Unauthorized, SignedOut),
            Said(await site.PostAsync(MasterApi.ActionApproveRoute, openApproval, firstSession, assertion: otherIdentity))
        );
        Assert.Equal(
            (HttpStatusCode.Forbidden, Forbidden),
            Said(await site.PostAsync(MasterApi.ActionApproveRoute, openApproval, firstSession, origin: "https://example.com"))
        );
        Assert.Equal(0, job.Starts);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.ActionApproveRoute, openApproval, firstSession)).Status);
        var opened = Assert.Single(job.Runs);
        Assert.Equal(0, opened.Exit);

        openBody.Remove("hours");
        openBody.Remove("reason");
        var end = await site.PostAsync(MasterApi.BreakGlassEndRoute, openBody.ToJsonString(), firstSession);
        Assert.Equal(HttpStatusCode.OK, end.Status);
        Assert.Equal(
            (HttpStatusCode.BadRequest, Refused),
            Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApprovalBody(end, open), firstSession))
        );
        var secondSession = (await site.PostAsync(MasterApi.SignInRoute, session: firstSession)).Session!;
        Assert.Equal(
            (HttpStatusCode.Unauthorized, SignedOut),
            Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApprovalBody(end), firstSession))
        );
        Assert.Equal(
            (HttpStatusCode.BadRequest, Refused),
            Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApprovalBody(end), secondSession))
        );
        Assert.Equal(1, job.Starts);

        var freshEnd = await site.PostAsync(MasterApi.BreakGlassEndRoute, openBody.ToJsonString(), secondSession);
        Assert.Equal(HttpStatusCode.OK, freshEnd.Status);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.ActionApproveRoute, ApprovalBody(freshEnd), secondSession)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApprovalBody(freshEnd), secondSession)));
        Assert.Equal(2, job.Starts);
        Assert.Equal(0, job.Runs[1].Exit);
        Assert.Contains(site.Log.Lines, line => line.Contains($"approved action {freshEnd.Json.GetProperty("action").GetGuid()}, for IAP's {IapSigner.Subject}.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", ApiRoutes.WriteHeaderValue)]
    [InlineData("https://auth.staging.inferno.racing", ApiRoutes.WriteHeaderValue)]
    [InlineData("https://master-883572809751.asia-northeast1.run.app:443", ApiRoutes.WriteHeaderValue)]
    [InlineData("https://master-883572809751.asia-northeast1.run.app", null)]
    [InlineData("https://master-883572809751.asia-northeast1.run.app", "0")]
    public async Task EveryRouteRequiresTheExactOriginAndWriteHeader(string origin, string? header)
    {
        await using var site = new MasterSite(cluster, signedIn: false);

        foreach (var route in MasterApi.Routes.Concat(MasterApi.StagingRoutes))
        {
            var answer = await site.PostAsync(route, origin: origin, header: header);
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden), Said(answer));
            Assert.Empty(answer.Cookies);
        }
    }

    [Theory]
    [InlineData("/enrol/begin")]
    [InlineData("/enrol/finish")]
    [InlineData("/sign-in/begin")]
    [InlineData("/sign-in/finish")]
    [InlineData("/keys/add/begin")]
    [InlineData("/keys/add/approve")]
    [InlineData("/keys/add/finish")]
    public async Task ThereAreNoEnrollmentOrKeyRoutes(string route)
    {
        await using var site = new MasterSite(cluster, signedIn: false);
        Assert.Equal(HttpStatusCode.NotFound, (await site.PostAsync(route)).Status);
    }

    private static string ApprovalBody(MasterAnswer action, MasterAnswer? confirmationFrom = null) =>
        new JsonObject
        {
            ["action"] = action.Json.GetProperty("action").GetGuid(),
            ["confirmation"] = (confirmationFrom ?? action).Json.GetProperty("confirmation").GetString(),
        }.ToJsonString();

    private static (HttpStatusCode, string) Said(MasterAnswer answer) => (answer.Status, answer.Body);
}
