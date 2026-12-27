using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Server;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InfernoCloud.Tests;

internal sealed class WebSite : IAsyncDisposable
{
    public const string Origin = "https://staging.inferno.racing";

    private readonly WebApplicationFactory<WebServer> factory;
    private readonly MainDatabase database;

    public WebSite(TestCluster cluster, ISignInService signIn, Action<IServiceCollection>? more = null, MainDatabase? database = null)
    {
        this.database = database ?? cluster.Service(TestCluster.Logins.Server);
        factory = new WebApplicationFactory<WebServer>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(Deployment.Staging);
                services.AddSingleton(this.database);
                services.AddSingleton(signIn);
                Log.Add(services);
                more?.Invoke(services);
            })
        );
        Client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    public static ISignInService Calling(SignInSite site, Deployment? here = null) => new SignInClient(site.Handler(), here ?? Deployment.Staging, SignInClient.Timeout);

    public HttpClient Client { get; }

    public HttpMessageHandler Handler() => factory.Server.CreateHandler();

    public EveryLogLine Log { get; } = new();

    public IEnumerable<RouteEndpoint> Routes =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    public async Task<WebAnswer> PostAsync(
        string path,
        string body = "{}",
        string? origin = Origin,
        string? header = ApiRoutes.WriteHeaderValue,
        string? cookie = null,
        string? mark = null,
        string contentType = "application/json",
        Action<HttpRequestMessage>? dress = null
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (header is not null)
        {
            request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, header);
        }

        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        if (mark is not null)
        {
            request.Headers.TryAddWithoutValidation(Session.MarkHeader, mark);
        }

        dress?.Invoke(request);

        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Empty(AccessControl(response));
        return new WebAnswer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            Raw(response, "Cache-Control"),
            response.Headers.NonValidated.TryGetValues("Set-Cookie", out var cookies) ? [.. cookies] : []
        );
    }

    public static string[] AccessControl(HttpResponseMessage response) =>
        [
            .. response
                .Headers.NonValidated.Concat(response.Content.Headers.NonValidated)
                .Select(header => header.Key)
                .Where(name => name.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)),
        ];

    private static string? Raw(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) ? string.Join(" | ", values) : null;

    public Task<WebAnswer> CreateAsync(string code, string verifier, string? cookie = null) =>
        PostAsync(WebApi.CreatePath, new JsonObject { ["code"] = code, ["verifier"] = verifier }.ToJsonString(), cookie: cookie);

    public Task<WebAnswer> ReadAsync(WebSession session) => PostAsync(WebApi.ReadPath, cookie: session.Cookie, mark: session.Mark);

    public Task<WebAnswer> EndAsync(WebSession session) => PostAsync(WebApi.EndPath, cookie: session.Cookie, mark: session.Mark);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        await database.DisposeAsync();
    }
}

internal sealed record WebAnswer(HttpStatusCode Status, string Body, string? CacheControl, string[] SetCookies)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement.Clone();
}

internal sealed record WebSession(string Token, string Mark)
{
    public string Cookie => $"__session={Token}";

    public byte[] Hash => SHA256.HashData(Base64Url.DecodeFromChars(Token));
}

internal sealed class PlantedSignIn(SignInCall<string>? redeem = null, SignInCall<Nothing>? end = null, ISignInService? otherwise = null) : ISignInService
{
    private int calls;

    public int Calls => Volatile.Read(ref calls);

    public static PlantedSignIn Down() =>
        new(new SignInCall<string>.Unavailable("planted: the sign-in service is down"), new SignInCall<Nothing>.Unavailable("planted: the sign-in service is down"));

    public Task<SignInCall<string>> RedeemAsync(string code, string verifier, CancellationToken cancel)
    {
        Interlocked.Increment(ref calls);
        return redeem is not null ? Task.FromResult(redeem) : otherwise!.RedeemAsync(code, verifier, cancel);
    }

    public Task<SignInCall<Nothing>> EndAsync(string token, CancellationToken cancel)
    {
        Interlocked.Increment(ref calls);
        return end is not null ? Task.FromResult(end) : otherwise!.EndAsync(token, cancel);
    }
}

// The web app's session (#434 B2; #433, ruling 83; stage 4 of slice 4), end to end through the web server's routes
// and the real sign-in service behind them: the code redeemed, the cookie and the mark, the request the guard
// enters, the sign-out; each rule of the contract with the fault it refuses.
[Collection(DatabaseCollection.Name)]
public sealed partial class WebApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Forbidden = """{"error":"forbidden"}""";

    private const string Refused = """{"error":"refused"}""";

    private const string SignedOut = """{"error":"signed-out"}""";

    private const string Unavailable = """{"error":"unavailable"}""";

    private const string Cleared = "__session=; Path=/; Max-Age=0; HttpOnly; Secure; SameSite=Lax";

    private const string Private = "private, no-store";

    private sealed record Enrolled(Guid Team, Guid Person, SoftAuthenticator Key);

    private async Task<Enrolled> EnrolAsync(SignInSite site, string team = "Alpha Racing", string address = "ada@example.com")
    {
        var token = InvitationLink.NewToken();
        TeamMaking.Made made;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            made = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam(team, "Ada Owner", address, InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var key = new SoftAuthenticator();
        await AcceptAsync(site, new InvitationLink(made.Team, token), key);
        return new Enrolled(made.Team, made.Person, key);
    }

    private async Task<Enrolled> EnrolDriverAsync(SignInSite site, Enrolled owner)
    {
        var (person, token) = (Guid.CreateVersion7(), InvitationLink.NewToken());
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("insert into team.person (team_id, id, name) values (@team, @person, 'Bea Driver')", Cancel, ("team", owner.Team), ("person", person));
        await hand.RunAsync(
            """
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @id, 'bea@example.com', 'driver', @person, (select o.person_id from team.invitation o where o.team_id = @team and o.role = 'owner'), @hash, now() + interval '7 days')
            """,
            Cancel,
            ("team", owner.Team),
            ("id", Guid.CreateVersion7()),
            ("person", person),
            ("hash", InvitationLink.HashOf(token))
        );
        var key = new SoftAuthenticator();
        await AcceptAsync(site, new InvitationLink(owner.Team, token), key);
        return new Enrolled(owner.Team, person, key);
    }

    private static async Task AcceptAsync(SignInSite site, InvitationLink link, SoftAuthenticator key)
    {
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult)).Status);
    }

    private static async Task<(string Code, string Verifier)> CodeAsync(SignInSite site, Enrolled who)
    {
        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, who.Key.Assert(begun.Options, SignInSite.Origin));
        Assert.Equal(HttpStatusCode.OK, finished.Status);
        var picked = await site.TeamAsync(finished.Json.GetProperty("pass").GetString()!, who.Team);
        Assert.Equal(HttpStatusCode.OK, picked.Status);
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var made = await site.CodeAsync(picked.Json.GetProperty("pass").GetString()!, challenge);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        return (made.Json.GetProperty("code").GetString()!, verifier);
    }

    private static async Task<WebSession> SignInAsync(WebSite web, SignInSite site, Enrolled who)
    {
        var (code, verifier) = await CodeAsync(site, who);
        var created = await web.CreateAsync(code, verifier);
        Assert.Equal(HttpStatusCode.OK, created.Status);
        var cookie = Assert.Single(created.SetCookies);
        var token = cookie["__session=".Length..cookie.IndexOf(';', StringComparison.Ordinal)];
        return new WebSession(token, created.Json.GetProperty("mark").GetString()!);
    }

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task Hand(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    private Task<bool> Revoked(WebSession session) =>
        Look<bool>("select revoked_at is not null from account.sign_in where credential_hash = @hash", ("hash", session.Hash));

    private Task<Guid> EnteredAsync(byte[] hash) =>
        World.AsServerAsync(cluster, hash, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel);

    [Fact]
    public async Task TheRoutesExistOnlyWithBothTheEnvironmentAndTheDatabase()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.Service(TestCluster.Logins.Server);

        async Task<(string?[] Routes, HttpStatusCode Create)> Told(Deployment? deployment, MainDatabase? given)
        {
            await using var factory = new WebApplicationFactory<WebServer>().WithWebHostBuilder(host =>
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
            var routes = factory
                .Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>()
                .Select(endpoint => endpoint.RoutePattern.RawText)
                .Order(StringComparer.Ordinal)
                .ToArray();
            using var request = new HttpRequestMessage(HttpMethod.Post, WebApi.CreatePath) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("Origin", WebSite.Origin);
            request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, ApiRoutes.WriteHeaderValue);
            using var response = await factory.CreateClient().SendAsync(request, Cancel);
            return (routes, response.StatusCode);
        }

        foreach (var (deployment, given) in new (Deployment?, MainDatabase?)[] { (null, null), (Deployment.Staging, null), (null, database) })
        {
            var (routes, status) = await Told(deployment, given);
            Assert.Equal(["/health", "/version"], routes);
            Assert.Equal(HttpStatusCode.NotFound, status);
        }

        var (all, create) = await Told(Deployment.Staging, database);
        Assert.Equal(["/api/race/push-key", "/api/race/read", "/api/race/write", WebApi.CreatePath, WebApi.EndPath, WebApi.ReadPath, WebApi.SignInHostPath, "/api/telemetry", "/health", "/version"], all);
        Assert.Equal(HttpStatusCode.BadRequest, create);
    }

    private static readonly string[] Paths = ["/api/race/push-key", "/api/race/read", "/api/race/write", WebApi.SignInHostPath, WebApi.CreatePath, WebApi.ReadPath, WebApi.EndPath, "/api/telemetry"];

    [Fact]
    public async Task TelemetryValidatesSqlAndSampleRequestShapes()
    {
        await using var web = new WebSite(cluster, PlantedSignIn.Down(), database: cluster.Service(TestCluster.Logins.Server, signedIn: false));
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var session = new WebSession(token, Session.MarkOf(Base64Url.DecodeFromChars(token)));
        foreach (var body in new[]
        {
            """{"sql":"SELECT * FROM laps","sessions":null,"channels":null}""",
            """{"relation":"laps","sessions":null,"sql":"SELECT * FROM samples"}""",
            """{"relation":"laps","sessions":null,"channels":[]}""",
            """{"relation":"samples","sessions":["one"],"path":"gs://elsewhere/","channels":["speed_ms"]}""",
            """{"relation":"samples","sessions":["one"]}""",
            """{"relation":"samples","sessions":["one"],"channels":[]}""",
            """{"relation":"sql","sessions":null,"sql":"SELECT * FROM laps"}""",
            """{"relation":"sql","sessions":["one"],"sql":"SELECT * FROM laps","secureContext":{}}""",
            """{"relation":"sql","sessions":["one"],"sql":"SELECT * FROM laps","queryParameters":[]}""",
            """{"relation":"files","sessions":null}""",
            """{"relation":"sample_file","sessions":["one"]}"""
        })
        {
            var reply = await web.PostAsync("/api/telemetry", body, cookie: session.Cookie, mark: session.Mark);
            Assert.Equal((HttpStatusCode.BadRequest, Refused, Private), (reply.Status, reply.Body, reply.CacheControl));
        }
        // This test server has no analytics service. Valid requests reach that check.
        foreach (var body in new[]
        {
            """{"relation":"schedule","sessions":["one"]}""",
            """{"relation":"sql","sessions":["one"],"sql":"SELECT * FROM laps"}""",
            """{"relation":"samples","sessions":["one"],"channels":["speed_ms"]}"""
        })
        {
            var reply = await web.PostAsync("/api/telemetry", body, cookie: session.Cookie, mark: session.Mark);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, reply.Status);
        }
    }

    public static readonly TheoryData<string, string?> NotTheWebApp = new()
    {
        { "no Origin", null },
        { "the sign-in host's origin", "https://auth.staging.inferno.racing" },
        { "the service's own run.app address", "https://server-abc123-an.a.run.app" },
        { "production's web app", "https://inferno.racing" },
        { "the site over plain http", "http://staging.inferno.racing" },
        { "the site with a path", "https://staging.inferno.racing/" },
        { "the site with its port", "https://staging.inferno.racing:443" },
        { "the site in capitals", "https://STAGING.inferno.racing" },
        { "an opaque origin", "null" },
        { "a site of another", "https://evil.example" },
    };

    [Theory]
    [MemberData(nameof(NotTheWebApp))]
    public async Task ARequestFromAnywhereButTheWebAppIsForbidden(string what, string? origin)
    {
        await World.DeployAsync(cluster, Cancel);
        var signIn = PlantedSignIn.Down();
        await using var web = new WebSite(cluster, signIn);

        foreach (var path in Paths)
        {
            var answer = await web.PostAsync(path, origin: origin, cookie: "__session=x", mark: "y");
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden, Private, 0), (answer.Status, answer.Body, answer.CacheControl, answer.SetCookies.Length));
        }

        Assert.Equal(0, signIn.Calls);
        _ = what;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("1, 1")]
    public async Task ARequestWithoutItsHeaderIsForbidden(string? header)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var web = new WebSite(cluster, PlantedSignIn.Down());

        foreach (var path in Paths)
        {
            var answer = await web.PostAsync(path, header: header);
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden, Private), (answer.Status, answer.Body, answer.CacheControl));
        }
    }

    public static readonly TheoryData<string, Action<HttpRequestMessage>> SaidTwice = new()
    {
        { "two Origin headers", request => request.Headers.TryAddWithoutValidation("Origin", WebSite.Origin) },
        { "the header twice", request => request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, ApiRoutes.WriteHeaderValue) },
    };

    [Theory]
    [MemberData(nameof(SaidTwice))]
    public async Task ARequestThatSaysItTwiceIsForbidden(string what, Action<HttpRequestMessage> dress)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var web = new WebSite(cluster, PlantedSignIn.Down());

        foreach (var path in Paths)
        {
            var answer = await web.PostAsync(path, dress: dress);
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (answer.Status, answer.Body));
        }

        _ = what;
    }

    [Fact]
    public async Task TheCheckHoldsWhateverThePathsLetterCase()
    {
        await World.DeployAsync(cluster, Cancel);
        var signIn = PlantedSignIn.Down();
        await using var web = new WebSite(cluster, signIn);

        var answer = await web.PostAsync("/API/session/create", origin: null, header: null);

        Assert.Equal((HttpStatusCode.Forbidden, Forbidden, Private), (answer.Status, answer.Body, answer.CacheControl));
        Assert.Equal(0, signIn.Calls);
    }

    [Fact]
    public async Task TheCheckComesBeforeTheBody()
    {
        await World.DeployAsync(cluster, Cancel);
        var reads = new BodyReads();
        await using var web = new WebSite(cluster, PlantedSignIn.Down(), more: services => services.AddSingleton<IStartupFilter>(reads));
        var body = new JsonObject { ["code"] = new string('A', 43), ["verifier"] = new string('B', 43) }.ToJsonString();

        foreach (var path in new[] { WebApi.CreatePath, "/API/Session/Create", WebApi.ReadPath, WebApi.EndPath, WebApi.SignInHostPath })
        {
            var answers = (
                (await web.PostAsync(path, body, origin: "https://evil.example")).Status,
                (await web.PostAsync(path, body, origin: null)).Status,
                (await web.PostAsync(path, body, header: null)).Status
            );
            Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), answers);
        }

        var malformed = await web.PostAsync(WebApi.CreatePath, "{not json", origin: "https://evil.example", contentType: "text/plain");
        Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (malformed.Status, malformed.Body));
        Assert.Equal((0, 0L), (reads.Calls, reads.Bytes));

        Assert.Equal(HttpStatusCode.BadRequest, (await web.PostAsync(WebApi.ReadPath, body)).Status);
        Assert.Equal(Encoding.UTF8.GetByteCount(body), reads.Bytes);
    }

    [Fact]
    public async Task EveryRouteButThePipelinesTwoIsCheckedByThePagesMark()
    {
        await World.DeployAsync(cluster, Cancel);
        var signIn = PlantedSignIn.Down();
        await using var web = new WebSite(cluster, signIn);

        var routes = web.Routes.ToList();
        static bool Page(RouteEndpoint route) => route.Metadata.GetMetadata<ApiRoutes.PageChecked>() is not null;
        static bool Server(RouteEndpoint route) => route.Metadata.GetMetadata<ApiRoutes.ServerChecked>() is not null;
        Assert.Equal(["/health", "/version"], routes.Where(route => !Page(route)).Select(route => route.RoutePattern.RawText).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(routes, Server);
        Assert.Equal(Paths.Order(StringComparer.Ordinal), routes.Where(Page).Select(route => route.RoutePattern.RawText!).Order(StringComparer.Ordinal));

        foreach (var route in routes.Where(Page))
        {
            var methods = Assert.IsType<HttpMethodMetadata>(route.Metadata.GetMetadata<IHttpMethodMetadata>(), exactMatch: false).HttpMethods;
            Assert.Equal(["POST"], methods);
            var answer = await web.PostAsync(route.RoutePattern.RawText!, origin: null, header: null);
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (answer.Status, answer.Body));
        }

        Assert.Equal(0, signIn.Calls);
    }

    [Theory]
    [InlineData("OPTIONS", WebApi.CreatePath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("GET", WebApi.ReadPath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("POST", "/api/nothing", HttpStatusCode.NotFound)]
    public async Task NoAnswerAllowsAnotherOriginAnything(string method, string path, HttpStatusCode status)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var web = new WebSite(cluster, PlantedSignIn.Down());
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "content-type,x-inferno,x-inferno-session");

        using var response = await web.Client.SendAsync(request, Cancel);

        Assert.Equal(status, response.StatusCode);
        Assert.Empty(WebSite.AccessControl(response));
        Assert.False(response.Headers.NonValidated.Contains("Set-Cookie"));
    }

    public static readonly TheoryData<string, string, string> NotTheRoutesJson = new()
    {
        { WebApi.SignInHostPath, "a property", """{"team":"x"}""" },
        { WebApi.ReadPath, "a team named", """{"team":"0190c0de-0000-7000-8000-000000000000"}""" },
        { WebApi.EndPath, "null", "null" },
        { WebApi.CreatePath, "a property more", """{"code":"{code}","verifier":"{verifier}","team":"x"}""" },
        { WebApi.CreatePath, "a property twice", """{"code":"{code}","verifier":"{verifier}","verifier":"{verifier}"}""" },
        { WebApi.CreatePath, "a code too short", """{"code":"{short}","verifier":"{verifier}"}""" },
        { WebApi.CreatePath, "a verifier with a space", """{"code":"{code}","verifier":"{verifier} "}""" },
    };

    [Theory]
    [MemberData(nameof(NotTheRoutesJson))]
    public async Task AnythingButTheRoutesJsonIsRefused(string path, string what, string body)
    {
        await World.DeployAsync(cluster, Cancel);
        var signIn = PlantedSignIn.Down();
        await using var web = new WebSite(cluster, signIn);
        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var filled = body.Replace("{code}", code).Replace("{verifier}", new string('v', 43)).Replace("{short}", code[..42]);

        var answer = await web.PostAsync(path, filled, cookie: "__session=x", mark: "y");

        Assert.Equal((HttpStatusCode.BadRequest, Refused, Private, 0), (answer.Status, answer.Body, answer.CacheControl, answer.SetCookies.Length));
        Assert.Equal(0, signIn.Calls);
        _ = what;
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    public async Task ABodyThatIsNotJsonIsRefused(string contentType)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var web = new WebSite(cluster, PlantedSignIn.Down());

        var answer = await web.PostAsync(WebApi.SignInHostPath, contentType: contentType);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), (answer.Status, answer.Body));
    }

    [Fact]
    public async Task ABodyOverTheCapIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var web = new WebSite(cluster, PlantedSignIn.Down());

        Assert.Equal(HttpStatusCode.OK, (await web.PostAsync(WebApi.SignInHostPath, "{}" + new string(' ', StrictJson.MaxBodyBytes - 2))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.PostAsync(WebApi.SignInHostPath, "{}" + new string(' ', StrictJson.MaxBodyBytes - 1))).Status);
    }

    [Fact]
    public async Task TheSignInHostIsTheEnvironmentsAndNoCookieIsReadOrSet()
    {
        await World.DeployAsync(cluster, Cancel);
        var signIn = PlantedSignIn.Down();
        await using var web = new WebSite(cluster, signIn);

        var plain = await web.PostAsync(WebApi.SignInHostPath);
        var withCookies = await web.PostAsync(WebApi.SignInHostPath, cookie: "__session=x; __session=y", mark: "z");

        Assert.Equal((HttpStatusCode.OK, """{"signInHost":"https://auth.staging.inferno.racing"}""", Private, 0), (plain.Status, plain.Body, plain.CacheControl, plain.SetCookies.Length));
        Assert.Equal(plain with { }, withCookies with { SetCookies = plain.SetCookies });
        Assert.Empty(withCookies.SetCookies);
        Assert.Equal(0, signIn.Calls);
    }

    [Fact]
    public async Task AGoodCodeAndVerifierMakeASessionThatReadsAsTheGuardResolvedIt()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var who = await EnrolAsync(site);
        var (code, verifier) = await CodeAsync(site, who);

        var created = await web.CreateAsync(code, verifier);

        Assert.Equal((HttpStatusCode.OK, Private), (created.Status, created.CacheControl));
        var cookie = Assert.Single(created.SetCookies);
        Assert.Matches("^__session=[A-Za-z0-9_-]{43}; Path=/; Max-Age=7776000; HttpOnly; Secure; SameSite=Lax$", cookie);
        var token = cookie[10..53];
        var mark = Assert.Single(created.Json.EnumerateObject(), property => property.Name == "mark").Value.GetString()!;
        Assert.Single(created.Json.EnumerateObject());
        Assert.Equal(Session.MarkOf(Base64Url.DecodeFromChars(token)), mark);
        var session = new WebSession(token, mark);

        Assert.Equal(who.Team, await Look<Guid>("select team_id from account.sign_in where credential_hash = @hash", ("hash", session.Hash)));
        Assert.Equal(who.Team, await EnteredAsync(session.Hash));

        var read = await web.ReadAsync(session);

        Assert.Equal((HttpStatusCode.OK, Private, 0), (read.Status, read.CacheControl, read.SetCookies.Length));
        Assert.Equal(
            $$"""{"team":{"id":"{{who.Team:D}}","name":"Alpha Racing"},"person":{"id":"{{who.Person:D}}","name":"Ada Owner"},"role":"owner"}""",
            read.Body
        );
    }

    [Fact]
    public async Task TheMarkIsNotTheStoredHash()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var session = await SignInAsync(web, site, await EnrolAsync(site));

        var bytes = Base64Url.DecodeFromChars(session.Token);
        Assert.Equal(Base64Url.EncodeToString(SHA256.HashData([.. "inferno-session-mark-v1\n"u8, .. bytes])), session.Mark);
        Assert.NotEqual(Base64Url.EncodeToString(session.Hash), session.Mark);
        Assert.Equal(43, session.Mark.Length);
        Assert.Equal(0L, await Look<long>("select count(*) from account.sign_in where credential_hash = @mark", ("mark", Base64Url.DecodeFromChars(session.Mark))));
        Assert.Equal(1L, await Look<long>("select count(*) from account.sign_in where credential_hash = @hash", ("hash", session.Hash)));
    }

    [Fact]
    public async Task AUsedCodeIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var (code, verifier) = await CodeAsync(site, await EnrolAsync(site));
        Assert.Equal(HttpStatusCode.OK, (await web.CreateAsync(code, verifier)).Status);

        var again = await web.CreateAsync(code, verifier);

        Assert.Equal((HttpStatusCode.BadRequest, Refused, Private, 0), (again.Status, again.Body, again.CacheControl, again.SetCookies.Length));
        Assert.Equal(1L, await Look<long>("select count(*) from account.sign_in"));
    }

    [Fact]
    public async Task AWrongVerifierIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var (code, verifier) = await CodeAsync(site, await EnrolAsync(site));

        var wrong = await web.CreateAsync(code, Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)));
        var then = await web.CreateAsync(code, verifier);

        Assert.Equal((HttpStatusCode.BadRequest, Refused, 0), (wrong.Status, wrong.Body, wrong.SetCookies.Length));
        Assert.Equal((HttpStatusCode.BadRequest, 0), (then.Status, then.SetCookies.Length));
        Assert.Equal(0L, await Look<long>("select count(*) from account.sign_in"));
    }

    [Fact]
    public async Task ASignInServiceThatCannotAnswerIsUnavailable()
    {
        await World.DeployAsync(cluster, Cancel);
        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var verifier = new string('v', 43);

        await using (var web = new WebSite(cluster, PlantedSignIn.Down()))
        {
            var down = await web.CreateAsync(code, verifier);
            Assert.Equal((HttpStatusCode.ServiceUnavailable, Unavailable, Private, 0), (down.Status, down.Body, down.CacheControl, down.SetCookies.Length));
            Assert.Contains(web.Log.Lines, line => line.Message == "The sign-in service failed a request of the web app's API at create: planted: the sign-in service is down.");
        }

        var nowhere = MainDatabase.Open(new DatabaseSettings("127.0.0.1", TestCluster.Database, TestCluster.Logins.SignIn, 1));
        await using var site = new SignInSite(cluster, database: nowhere);
        await using (var web = new WebSite(cluster, WebSite.Calling(site)))
        {
            var failing = await web.CreateAsync(code, verifier);
            Assert.Equal((HttpStatusCode.ServiceUnavailable, Unavailable, 0), (failing.Status, failing.Body, failing.SetCookies.Length));
            Assert.Contains(web.Log.Lines, line => line.Message.EndsWith("at create: the sign-in service answered /server/token with 503.", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ASignInServiceThatTimesOutIsUnavailableAndSetsNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        using var client = new SignInClient(new NeverAnswers(), Deployment.Staging, TimeSpan.FromMilliseconds(200));
        await using var web = new WebSite(cluster, client);
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var session = new WebSession(token, Session.MarkOf(Base64Url.DecodeFromChars(token)));

        var created = await web.CreateAsync(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)), new string('v', 43));
        var ended = await web.EndAsync(session);

        foreach (var answer in new[] { created, ended })
        {
            Assert.Equal((HttpStatusCode.ServiceUnavailable, Unavailable, Private, 0), (answer.Status, answer.Body, answer.CacheControl, answer.SetCookies.Length));
        }

        Assert.Contains(web.Log.Lines, line => line.Message.EndsWith("at create: the sign-in service did not answer /server/token within 0.2 s.", StringComparison.Ordinal));
        Assert.Contains(web.Log.Lines, line => line.Message.EndsWith("at end: the sign-in service did not answer /server/revoke within 0.2 s.", StringComparison.Ordinal));
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    // `create` never reads a cookie: somebody else's `__session` already in the request, two of them, or one that
    // is not a token, change nothing, and the answer's cookie is the new token's.
    [Theory]
    [InlineData("__session=SOMEBODY-ELSES")]
    [InlineData("__session=a; __session=b")]
    [InlineData("theme=dark; __session=")]
    public async Task CreateReadsNoCookie(string cookies)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var who = await EnrolAsync(site);
        var other = await SignInAsync(web, site, who);
        var (code, verifier) = await CodeAsync(site, who);

        var created = await web.CreateAsync(code, verifier, cookie: cookies.Replace("SOMEBODY-ELSES", other.Token));

        Assert.Equal(HttpStatusCode.OK, created.Status);
        var cookie = Assert.Single(created.SetCookies);
        Assert.DoesNotContain(other.Token, cookie);
        Assert.False(await Revoked(other));
    }

    public static readonly TheoryData<string> NotASession = new()
    {
        "no cookie",
        "two cookies",
        "two cookies on two lines",
        "a cookie too short",
        "a cookie padded",
        "a cookie in base64",
        "a cookie quoted",
        "a cookie of another case",
        "no mark",
        "an empty mark",
        "two marks",
        "a wrong mark",
        "another session's mark",
        "another session's cookie",
        "another session's cookie beside it",
        "the stored hash for a mark",
    };

    [Theory]
    [MemberData(nameof(NotASession))]
    public async Task ACookieOrAMarkThatIsNotTheSessionsIsSignedOut(string what)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var who = await EnrolAsync(site);
        var session = await SignInAsync(web, site, who);
        var other = await SignInAsync(web, site, who);

        var (cookie, mark, dress) = what switch
        {
            "no cookie" => (null, session.Mark, null),
            "two cookies" => ($"{session.Cookie}; {session.Cookie}", session.Mark, null),
            "two cookies on two lines" => (session.Cookie, session.Mark, (Action<HttpRequestMessage>?)(request => request.Headers.TryAddWithoutValidation("Cookie", session.Cookie))),
            "a cookie too short" => ($"__session={session.Token[..42]}", session.Mark, null),
            "a cookie padded" => ($"{session.Cookie}=", session.Mark, null),
            "a cookie in base64" => ($"__session={Convert.ToBase64String(Base64Url.DecodeFromChars(session.Token))}", session.Mark, null),
            "a cookie quoted" => ($"__session=\"{session.Token}\"", session.Mark, null),
            "a cookie of another case" => ($"__SESSION={session.Token}", session.Mark, null),
            "no mark" => (session.Cookie, null, null),
            "an empty mark" => (session.Cookie, "", null),
            "two marks" => (session.Cookie, session.Mark, request => request.Headers.TryAddWithoutValidation(Session.MarkHeader, session.Mark)),
            "a wrong mark" => (session.Cookie, session.Mark[..42] + (session.Mark[42] == 'A' ? 'B' : 'A'), null),
            "another session's mark" => (session.Cookie, other.Mark, null),
            "another session's cookie" => (other.Cookie, session.Mark, null),
            "another session's cookie beside it" => ($"{other.Cookie}; {session.Cookie}", session.Mark, null),
            "the stored hash for a mark" => (session.Cookie, Base64Url.EncodeToString(session.Hash), null),
            _ => throw new ArgumentOutOfRangeException(nameof(what)),
        };

        var answer = await web.PostAsync(WebApi.ReadPath, cookie: cookie, mark: mark, dress: dress);

        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut, Private), (answer.Status, answer.Body, answer.CacheControl));
        string[] cleared = what is "two cookies" or "two cookies on two lines" or "another session's cookie beside it" ? [Cleared] : [];
        Assert.Equal(cleared, answer.SetCookies);
        Assert.False(await Revoked(session));
        Assert.False(await Revoked(other));
        Assert.Equal(HttpStatusCode.OK, (await web.ReadAsync(session)).Status);
    }

    [Fact]
    public async Task AnOldMarkWithANewSessionsCookieLeavesTheNewSessionAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var alpha = await SignInAsync(web, site, await EnrolAsync(site));
        Assert.Equal(HttpStatusCode.OK, (await web.EndAsync(alpha)).Status);
        var bravo = await SignInAsync(web, site, await EnrolAsync(site, "Bravo Racing", "bea@example.com"));
        var counted = new PlantedSignIn(otherwise: WebSite.Calling(site));
        await using var watched = new WebSite(cluster, counted);

        var read = await watched.PostAsync(WebApi.ReadPath, cookie: bravo.Cookie, mark: alpha.Mark);
        var end = await watched.PostAsync(WebApi.EndPath, cookie: bravo.Cookie, mark: alpha.Mark);

        foreach (var answer in new[] { read, end })
        {
            Assert.Equal((HttpStatusCode.Unauthorized, SignedOut, Private), (answer.Status, answer.Body, answer.CacheControl));
            Assert.Empty(answer.SetCookies);
        }

        Assert.Equal(0, counted.Calls);
        Assert.False(await Revoked(bravo));
        var after = await web.ReadAsync(bravo);
        Assert.Equal(HttpStatusCode.OK, after.Status);
        Assert.Equal("Bravo Racing", after.Json.GetProperty("team").GetProperty("name").GetString());
    }

    [Fact]
    public async Task ARevokedTokenIsSignedOut()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var session = await SignInAsync(web, site, await EnrolAsync(site));
        Assert.Equal(HttpStatusCode.OK, (await web.ReadAsync(session)).Status);

        Assert.Equal(HttpStatusCode.OK, (await site.RevokeAsync(session.Token)).Status);
        var answer = await web.ReadAsync(session);

        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut, Private), (answer.Status, answer.Body, answer.CacheControl));
        Assert.Equal([Cleared], answer.SetCookies);
    }

    [Fact]
    public async Task AMembershipEndedBetweenTwoRequestsIsSignedOut()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var owner = await EnrolAsync(site);
        var driver = await EnrolDriverAsync(site, owner);
        var session = await SignInAsync(web, site, driver);

        var before = await web.ReadAsync(session);
        await Hand(
            "update team.membership set ends_at = now() - interval '1 second' where team_id = @team and person_id = @person",
            ("team", driver.Team),
            ("person", driver.Person)
        );
        var after = await web.ReadAsync(session);

        Assert.Equal(HttpStatusCode.OK, before.Status);
        Assert.Equal("driver", before.Json.GetProperty("role").GetString());
        Assert.Equal("Bea Driver", before.Json.GetProperty("person").GetProperty("name").GetString());
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), (after.Status, after.Body));
        Assert.Equal([Cleared], after.SetCookies);
        Assert.False(await Revoked(session));
    }

    [Fact]
    public async Task ADatabaseThatCannotBeReachedIsUnavailableAndKeepsTheCookie()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        WebSession session;
        await using (var web = new WebSite(cluster, WebSite.Calling(site)))
        {
            session = await SignInAsync(web, site, await EnrolAsync(site));
        }

        var nowhere = MainDatabase.Open(new DatabaseSettings("127.0.0.1", TestCluster.Database, TestCluster.Logins.Server, 1));
        await using var down = new WebSite(cluster, WebSite.Calling(site), database: nowhere);

        var answer = await down.ReadAsync(session);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Unavailable, Private, 0), (answer.Status, answer.Body, answer.CacheControl, answer.SetCookies.Length));
    }

    [Fact]
    public async Task AnotherRefusalOfTheGuardsIsNotASignOut()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var session = await SignInAsync(web, site, await EnrolAsync(site));
        await Hand(
            """
            create or replace function guard.enter(hash bytea, out person_id uuid, out role text, out scoped boolean, out fresh boolean)
            language plpgsql security definer as $$
            begin
                raise exception 'guard: the transaction is not READ COMMITTED' using errcode = '28000';
            end
            $$
            """
        );

        var answer = await web.ReadAsync(session);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Unavailable, 0), (answer.Status, answer.Body, answer.SetCookies.Length));
        Assert.Contains(web.Log.Lines, line => line.Message.Contains("the database refused (28000 guard: the transaction is not READ COMMITTED)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndThenReadIsSignedOutAndTheGuardRefusesTheHash()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var session = await SignInAsync(web, site, await EnrolAsync(site));

        var ended = await web.EndAsync(session);
        var read = await web.ReadAsync(session);

        Assert.Equal((HttpStatusCode.OK, "{}", Private), (ended.Status, ended.Body, ended.CacheControl));
        Assert.Equal([Cleared], ended.SetCookies);
        Assert.True(await Revoked(session));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), (read.Status, read.Body));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => EnteredAsync(session.Hash));
        Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));

        var again = await web.EndAsync(session);
        Assert.Equal((HttpStatusCode.OK, "{}"), (again.Status, again.Body));
        Assert.Equal([Cleared], again.SetCookies);
    }

    [Fact]
    public async Task EndWithTheSignInServiceDownKeepsTheCookie()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var session = await SignInAsync(web, site, await EnrolAsync(site));
        await using var down = new WebSite(cluster, PlantedSignIn.Down());

        var answer = await down.EndAsync(session);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, Unavailable, Private, 0), (answer.Status, answer.Body, answer.CacheControl, answer.SetCookies.Length));
        Assert.False(await Revoked(session));
        Assert.Equal(HttpStatusCode.OK, (await web.ReadAsync(session)).Status);
    }

    [Fact]
    public async Task EndWithAWrongMarkIsSignedOutAndEndsNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var who = await EnrolAsync(site);
        var session = await SignInAsync(web, site, who);
        var other = await SignInAsync(web, site, who);
        var counted = new PlantedSignIn(otherwise: WebSite.Calling(site));
        await using var watched = new WebSite(cluster, counted);

        var wrongMark = await watched.PostAsync(WebApi.EndPath, cookie: session.Cookie, mark: other.Mark);
        var noCookie = await watched.PostAsync(WebApi.EndPath, mark: session.Mark);

        foreach (var answer in new[] { wrongMark, noCookie })
        {
            Assert.Equal((HttpStatusCode.Unauthorized, SignedOut, Private), (answer.Status, answer.Body, answer.CacheControl));
            Assert.Empty(answer.SetCookies);
        }

        Assert.Equal(0, counted.Calls);
        Assert.False(await Revoked(session));
        Assert.False(await Revoked(other));
    }

    [Fact]
    public async Task EveryTransactionIsReadCommittedAndReadWriteAndCommits()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        WebSession session;
        await using (var web = new WebSite(cluster, WebSite.Calling(site)))
        {
            session = await SignInAsync(web, site, await EnrolAsync(site));
        }

        await Hand(
            "update account.sign_in_use set last_seen_at = now() - interval '2 days' where sign_in_id = (select id from account.sign_in where credential_hash = @hash)",
            ("hash", session.Hash)
        );
        await Hand($"alter database {TestCluster.Database} set default_transaction_isolation = 'repeatable read'");
        await Hand($"alter database {TestCluster.Database} set default_transaction_read_only = on");

        // The plant holds: a statement with the database's defaults is in such a transaction.
        Assert.Equal(
            "repeatable read on",
            await Look<string>("select current_setting('transaction_isolation') || ' ' || current_setting('transaction_read_only')")
        );

        await using var later = new WebSite(cluster, WebSite.Calling(site));
        var read = await later.ReadAsync(session);

        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.True(
            await Look<bool>(
                "select last_seen_at > now() - interval '1 minute' from account.sign_in_use where sign_in_id = (select id from account.sign_in where credential_hash = @hash)",
                ("hash", session.Hash)
            )
        );

        // The sign-in service's transactions are the same: under both plants a team is made, its
        // owner enrolled and signed in, every step a write of the sign-in service's.
        await using var signInLater = new SignInSite(cluster);
        await using var webLater = new WebSite(cluster, WebSite.Calling(signInLater));
        var other = await EnrolAsync(signInLater, "Bravo Racing", "bea@example.com");
        var signedIn = await SignInAsync(webLater, signInLater, other);
        var readOther = await webLater.ReadAsync(signedIn);
        Assert.Equal(HttpStatusCode.OK, readOther.Status);
        Assert.Equal("Bravo Racing", readOther.Json.GetProperty("team").GetProperty("name").GetString());
    }

    // No token, code, verifier, mark or cookie value reaches any line either service logs, of any category and
    // level, across the whole way and its refusals: a session made, read, a wrong mark, a used code, a sign-out, a
    // read after it.
    [Fact]
    public async Task NoSecretReachesALog()
    {
        await World.DeployAsync(cluster, Cancel);
        var signInLog = new EveryLogLine();
        await using var site = new SignInSite(cluster, more: signInLog.Add);
        await using var web = new WebSite(cluster, WebSite.Calling(site));
        var who = await EnrolAsync(site);
        var (code, verifier) = await CodeAsync(site, who);

        var created = await web.CreateAsync(code, verifier, cookie: "__session=PLANTED-COOKIE-VALUE");
        var cookie = Assert.Single(created.SetCookies);
        var session = new WebSession(cookie[10..53], created.Json.GetProperty("mark").GetString()!);
        var other = await SignInAsync(web, site, who);
        Assert.Equal(HttpStatusCode.OK, (await web.ReadAsync(session)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.PostAsync(WebApi.ReadPath, cookie: session.Cookie, mark: other.Mark)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await web.CreateAsync(code, verifier)).Status);
        Assert.Equal(HttpStatusCode.OK, (await web.EndAsync(session)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.ReadAsync(session)).Status);

        var lines = web.Log.Lines.Concat(signInLog.Lines).ToList();
        Assert.Contains(lines, line => line.Category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Category.StartsWith("InfernoCloud.Server", StringComparison.Ordinal));
        string[] secrets =
        [
            session.Token,
            session.Mark,
            Base64Url.EncodeToString(session.Hash),
            Convert.ToHexString(session.Hash),
            other.Token,
            other.Mark,
            code,
            verifier,
            "PLANTED-COOKIE-VALUE",
        ];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(lines, line => line.Message.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }
}

[Collection(DatabaseCollection.Name)]
public sealed class TeamDatabaseTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Statement<None, TransactionState> State = Statement<None, TransactionState>.Of(
        """
        select current_setting('transaction_isolation') as isolation, current_setting('transaction_read_only') as read_only,
               @team::uuid as given, guard.team_id() as resolved
        """
    );

    private sealed record TransactionState(string Isolation, string ReadOnly, Guid Given, Guid Resolved);

    private sealed record Naming(Guid Team);

    private static readonly Statement<Naming, TransactionState> Named = Statement<Naming, TransactionState>.Of(
        "select 'read committed' as isolation, 'off' as read_only, @team::uuid as given, @team::uuid as resolved"
    );

    [Fact]
    public async Task ARequestIsGivenTheGuardsTeamAtReadCommittedReadWrite()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"alter database {TestCluster.Database} set default_transaction_isolation = 'serializable'", Cancel);
            await hand.RunAsync($"alter database {TestCluster.Database} set default_transaction_read_only = on", Cancel);
        }

        await using var database = cluster.Service(TestCluster.Logins.Server);
        var entry = await new TeamDatabase(database).InRequestAsync(team.Hash, request => request.ReadOneAsync(State, None.Value), Cancel);

        var state = Assert.IsType<Entry<TransactionState>.Admitted>(entry).Answer;
        Assert.Equal(new TransactionState("read committed", "off", team.Team, team.Team), state);
    }

    [Fact]
    public async Task AHashThatAdmitsToNothingIsSignedOut()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.Server);
        var ran = false;

        var entry = await new TeamDatabase(database).InRequestAsync(
            World.MadeUp(),
            request =>
            {
                ran = true;
                return request.ReadOneAsync(State, None.Value);
            },
            Cancel
        );

        Assert.IsType<Entry<TransactionState>.SignedOut>(entry);
        Assert.False(ran);
    }

    [Fact]
    public async Task ArgumentsThatNameATeamAreRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.Server);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TeamDatabase(database).InRequestAsync(team.Hash, request => request.ReadOneAsync(Named, new Naming(Guid.NewGuid())), Cancel)
        );

        Assert.Equal("Naming has a property named team; a team statement is given its team by the guard, never by its arguments.", refused.Message);
    }

    [Fact]
    public void TheWebServersStatementsBindTheirTeamAndNameNone()
    {
        var statements = typeof(TeamSql)
            .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Select(field => (field.Name, Text: field.GetValue(null)!.ToString()!, Arguments: field.FieldType.GetGenericArguments()[0]))
            .ToList();
        Assert.Equal(
            [
                nameof(TeamSql.PersonName),
                nameof(TeamSql.LockUploads),
                nameof(TeamSql.ExpireRawUpload),
                nameof(TeamSql.RetireRawUpload),
                nameof(TeamSql.RawUploadByHash),
                nameof(TeamSql.RawQuota),
                nameof(TeamSql.ReserveRawUpload),
                nameof(TeamSql.ReadRawUpload),
                nameof(TeamSql.ListRawFiles),
                nameof(TeamSql.WasPurged),
                nameof(TeamSql.ForgetPurge),
                nameof(TeamSql.LifecycleFile),
                nameof(TeamSql.FailedImport),
                nameof(TeamSql.DeleteRawFile),
                nameof(TeamSql.RestoreRawFile),
                nameof(TeamSql.RememberPurge),
                nameof(TeamSql.PurgeRawFile),
                nameof(TeamSql.AttachRawSession),
                nameof(TeamSql.StoreRawUpload),
            ],
            statements.Select(statement => statement.Name)
        );
        Assert.All(
            statements,
            statement =>
            {
                if (statement.Name is nameof(TeamSql.ReserveRawUpload) or nameof(TeamSql.RememberPurge))
                {
                    var table = statement.Name == nameof(TeamSql.ReserveRawUpload) ? "raw_file" : "raw_purge";
                    Assert.StartsWith($"insert into team.{table} (team_id,", statement.Text, StringComparison.Ordinal);
                    Assert.Contains("values (@team,", statement.Text, StringComparison.Ordinal);
                }
                else
                {
                    Assert.Contains("team_id = @team", statement.Text, StringComparison.Ordinal);
                }

                Assert.DoesNotContain("guard.", statement.Text, StringComparison.Ordinal);
                Assert.DoesNotContain(statement.Arguments.GetProperties(), property => property.Name.Equals("team", StringComparison.OrdinalIgnoreCase));
            }
        );
    }

    [Fact]
    public async Task TheTeamsNameIsTheRegistrysAsTheGuardAnswersIt()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.Server);
        var teams = new TeamDatabase(database);

        var before = await teams.InRequestAsync(team.Hash, request => Task.FromResult((request.Team, request.TeamName)), Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update operator.team set name = 'Alpha Racing (renamed)' where id = @team", Cancel, ("team", team.Team));
        }

        var after = await teams.InRequestAsync(team.Hash, request => Task.FromResult(request.TeamName), Cancel);

        Assert.Equal((team.Team, "alpha"), Assert.IsType<Entry<(Guid, string)>.Admitted>(before).Answer);
        Assert.Equal("Alpha Racing (renamed)", Assert.IsType<Entry<string>.Admitted>(after).Answer);
    }
}

#if DEBUG
/// <summary>
/// A run at a desk of the web server (<c>just cloud-run</c>): the main site's pages served by the
/// server itself, with what Hosting gives them by the contract's entry of <c>firebase.json</c>
/// (stage 4): clean addresses, a content policy of <c>worker-src 'none'</c> and the most a service
/// worker's scope may cover on every file and on every answer of the server with 200, and the
/// five headers on <c>/</c>, <c>/signed-in</c>, <c>/invited</c> and every script and stylesheet,
/// whose own rules come after it. The pages here are stand-ins in a folder of the test's own.
/// </summary>
public sealed class WebPagesTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Policy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; worker-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static readonly string UploadPolicy = Policy.Replace("connect-src 'self'", "connect-src 'self' https://storage.googleapis.com", StringComparison.Ordinal);

    private const string NoWorker = "/no-service-worker/";

    private static readonly string[] Files =
    [
        "index.html",
        "logo.svg",
        "app.js",
        "upload.js",
        "app.css",
        "signed-in.html",
        "signed-in.js",
        "invited.html",
        "invited.js",
    ];

    private readonly string cloud = Directory.CreateTempSubdirectory("web-pages").FullName;

    private string Pages => Path.Combine(cloud, "web");

    public WebPagesTests()
    {
        Directory.CreateDirectory(Pages);
        foreach (var file in Files)
        {
            File.WriteAllText(Path.Combine(Pages, file), $"stand-in {file}");
        }

        JsonArray Headers(string policy = Policy) =>
            [
                new JsonObject { ["key"] = "Content-Security-Policy", ["value"] = policy },
                new JsonObject { ["key"] = "Referrer-Policy", ["value"] = "no-referrer" },
                new JsonObject { ["key"] = "X-Content-Type-Options", ["value"] = "nosniff" },
                new JsonObject { ["key"] = "Cache-Control", ["value"] = "no-store" },
                new JsonObject { ["key"] = "Service-Worker-Allowed", ["value"] = NoWorker },
            ];
        var server = new JsonObject
        {
            ["target"] = "server",
            ["public"] = "web",
            ["cleanUrls"] = true,
            ["headers"] = new JsonArray(
                new JsonObject
                {
                    ["source"] = "**",
                    ["headers"] = new JsonArray(
                        new JsonObject { ["key"] = "Content-Security-Policy", ["value"] = "worker-src 'none'" },
                        new JsonObject { ["key"] = "Service-Worker-Allowed", ["value"] = NoWorker }
                    ),
                },
                new JsonObject { ["source"] = "/", ["headers"] = Headers(UploadPolicy) },
                new JsonObject { ["source"] = "/signed-in", ["headers"] = Headers() },
                new JsonObject { ["source"] = "/invited", ["headers"] = Headers() },
                new JsonObject { ["source"] = "**/*.@(js|css)", ["headers"] = Headers() }
            ),
        };
        File.WriteAllText(Path.Combine(cloud, "firebase.json"), new JsonObject { ["hosting"] = new JsonArray(server) }.ToJsonString());
    }

    public void Dispose() => Directory.Delete(cloud, recursive: true);

    /// <summary>The web server at a desk, its database one it never reaches (no page or check here asks it).</summary>
    private WebApplicationFactory<WebServer> Desk(Deployment deployment) =>
        new WebApplicationFactory<WebServer>().WithWebHostBuilder(host =>
        {
            host.UseSetting(LocalPages.Variable, Pages);
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(deployment);
                services.AddSingleton(MainDatabase.Open(new DatabaseSettings("127.0.0.1", TestCluster.Database, TestCluster.Logins.Server, 1)));
            });
        });

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) ? string.Join(" | ", values)
        : response.Content.Headers.NonValidated.TryGetValues(name, out var content) ? string.Join(" | ", content)
        : null;

    /// <summary>The app page, a script and a stylesheet receive the five Hosting headers.</summary>
    [Theory]
    [InlineData("/", "index.html", "text/html")]
    [InlineData("/app.js", "app.js", "text/javascript")]
    [InlineData("/upload.js", "upload.js", "text/javascript")]
    [InlineData("/signed-in", "signed-in.html", "text/html")]
    [InlineData("/invited", "invited.html", "text/html")]
    [InlineData("/app.css", "app.css", "text/css")]
    public async Task ThePagesOfTheWebAppHaveHostingsHeaders(string path, string file, string type)
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"stand-in {file}", await response.Content.ReadAsStringAsync(Cancel));
        Assert.Equal(
            (path == "/" ? UploadPolicy : Policy, "no-referrer", "nosniff", "no-store", NoWorker),
            (
                Header(response, "Content-Security-Policy"),
                Header(response, "Referrer-Policy"),
                Header(response, "X-Content-Type-Options"),
                Header(response, "Cache-Control"),
                Header(response, "Service-Worker-Allowed")
            )
        );
    }

    /// <summary>The site's logo is given the rule for every path alone: no service worker.</summary>
    [Fact]
    public async Task TheLogoIsGivenOnlyTheWorkerRule()
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/logo.svg", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("stand-in logo.svg", await response.Content.ReadAsStringAsync(Cancel));
        Assert.Equal(
            ("worker-src 'none'", NoWorker, null, null, null),
            (
                Header(response, "Content-Security-Policy"),
                Header(response, "Service-Worker-Allowed"),
                Header(response, "Referrer-Policy"),
                Header(response, "X-Content-Type-Options"),
                Header(response, "Cache-Control")
            )
        );
    }

    /// <summary>A page's address with ".html" is sent to its clean one, as Hosting's <c>cleanUrls</c> does.</summary>
    [Theory]
    [InlineData("/index.html", "/")]
    public async Task APagesAddressWithHtmlIsSentToItsCleanOne(string path, string clean)
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal(clean, response.Headers.Location?.OriginalString);
    }

    /// <summary>
    /// The API is the server's at a desk too, from the desk's own web origin, which is told the
    /// desk's sign-in host. Its answer with 200 is given the rule for every path, as Hosting gives
    /// it, beside its own <c>Cache-Control</c>; a page's headers are not put on it.
    /// </summary>
    [Fact]
    public async Task TheApiAnswersBesideThePages()
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, WebApi.SignInHostPath) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Origin", "http://localhost:8080");
        request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, ApiRoutes.WriteHeaderValue);

        using var response = await client.SendAsync(request, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"signInHost":"http://localhost:8081"}""", await response.Content.ReadAsStringAsync(Cancel));
        Assert.Equal(
            ("private, no-store", "worker-src 'none'", NoWorker, null),
            (Header(response, "Cache-Control"), Header(response, "Content-Security-Policy"), Header(response, "Service-Worker-Allowed"), Header(response, "Referrer-Policy"))
        );
    }

    /// <summary>
    /// Anything else is not a page, and outside the folder is never one. An error is given no
    /// header of the rules, as Hosting gives an error none.
    /// </summary>
    [Fact]
    public async Task AnythingElseIsNotAPage()
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient();

        using var nothing = await client.GetAsync("/nothing", Cancel);
        Assert.Equal(
            (HttpStatusCode.NotFound, null, null),
            (nothing.StatusCode, Header(nothing, "Content-Security-Policy"), Header(nothing, "Service-Worker-Allowed"))
        );
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/../firebase.json", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/%2e%2e/firebase.json", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/version", Cancel)).StatusCode);
    }

    /// <summary>Anywhere but a desk, the server serves no page, even when told where they are.</summary>
    [Fact]
    public async Task InStagingNoPageIsServed()
    {
        await using var factory = Desk(Deployment.Staging);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/", Cancel)).StatusCode);
    }
}
#endif
