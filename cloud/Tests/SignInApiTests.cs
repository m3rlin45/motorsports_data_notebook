using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

/// <summary>
/// The rules of every route of the sign-in host's API (#434 B2; slice 4): where it exists, who may
/// write, what it reads, and what every answer carries.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SignInApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Forbidden = """{"error":"forbidden"}""";

    private async Task<InvitationLink> TeamAsync()
    {
        var token = InvitationLink.NewToken();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var made = Assert.IsType<TeamMaking.Made>(
            await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam("Alpha Racing", "Ada Owner", "ada@example.com", InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                World.Unmailed,
                Cancel
            )
        );
        return new InvitationLink(made.Team, token);
    }

    private async Task<long> Ceremonies()
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<long>("select count(*) from account.webauthn_ceremony", Cancel);
    }

    private static string?[] Routes<TService>(WebApplicationFactory<TService> factory)
        where TService : class =>
        [
            .. factory
                .Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>()
                .Select(endpoint => endpoint.RoutePattern.RawText)
                .Order(StringComparer.Ordinal),
        ];

    /// <summary>
    /// The API exists only where the service was told both its environment and its database:
    /// told neither, one, or the other, its routes are exactly the pipeline's two.
    /// </summary>
    [Fact]
    public async Task TheRoutesExistOnlyWithBothTheEnvironmentAndTheDatabase()
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);

        string?[] Told(Deployment? deployment, MainDatabase? given)
        {
            using var factory = new WebApplicationFactory<SignInService>().WithWebHostBuilder(host =>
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

                    services.AddSingleton<IMailSender>(new RecordingMail());
                })
            );
            return Routes(factory);
        }

        Assert.Equal(["/health", "/version"], Told(null, null));
        Assert.Equal(["/health", "/version"], Told(Deployment.Staging, null));
        Assert.Equal(["/health", "/version"], Told(null, database));
        Assert.Equal(
            [
                SignInApi.AskAddressPath,
                SignInApi.ConfirmAddressPath,
                SignInApi.DeleteAccountPath,
                SignInApi.BeginPasskeyPath,
                SignInApi.FinishPasskeyPath,
                SignInApi.RemovePasskeyPath,
                SignInApi.RenamePasskeyPath,
                SignInApi.PurgeTeamNowPath,
                SignInApi.ReadAccountPath,
                SignInApi.RestoreTeamPath,
                SignInApi.TeamsDeletingPath,
                SignInApi.AcceptPath,
                SignInApi.OpenPath,
                SignInApi.ReadAuditLogPath,
                SignInApi.DeleteTeamPath,
                SignInApi.HandOverPath,
                SignInApi.RevokeInvitationPath,
                SignInApi.InviteMemberPath,
                SignInApi.ReadMembersPath,
                SignInApi.RemoveMemberPath,
                SignInApi.ChangeRolePath,
                SignInApi.GrantSupportPath,
                SignInApi.AskRecoveryPath,
                SignInApi.FinishRecoveryPath,
                SignInApi.OpenRecoveryPath,
                SignInApi.BeginPath,
                SignInApi.CodePath,
                SignInApi.FinishPath,
                SignInApi.TeamPath,
                SignInApi.WebAppPath,
                "/health",
                ApiRoutes.RevokePath,
                ApiRoutes.TokenPath,
                "/version",
            ],
            Told(Deployment.Staging, database)
        );
    }

    /// <summary>Every route of the sign-in host's pages, which the write check holds.</summary>
    private static readonly string[] PagesRoutes =
    [
        SignInApi.OpenPath,
        SignInApi.AcceptPath,
        SignInApi.WebAppPath,
        SignInApi.BeginPath,
        SignInApi.FinishPath,
        SignInApi.TeamPath,
        SignInApi.CodePath,
        SignInApi.AskRecoveryPath,
        SignInApi.OpenRecoveryPath,
        SignInApi.FinishRecoveryPath,
        SignInApi.ReadAccountPath,
        SignInApi.AskAddressPath,
        SignInApi.ConfirmAddressPath,
        SignInApi.ReadMembersPath,
        SignInApi.RevokeInvitationPath,
        SignInApi.RemoveMemberPath,
        SignInApi.ChangeRolePath,
        SignInApi.InviteMemberPath,
        SignInApi.DeleteAccountPath,
        SignInApi.HandOverPath,
        SignInApi.GrantSupportPath,
        SignInApi.BeginPasskeyPath,
        SignInApi.FinishPasskeyPath,
        SignInApi.RenamePasskeyPath,
        SignInApi.RemovePasskeyPath,
        SignInApi.TeamsDeletingPath,
        SignInApi.RestoreTeamPath,
        SignInApi.PurgeTeamNowPath,
        SignInApi.ReadAuditLogPath,
        SignInApi.DeleteTeamPath,
    ];

    public static readonly TheoryData<string, string?> NotTheSignInHost = new()
    {
        { "no Origin", null },
        { "the service's own run.app address", "https://signin-abc123-an.a.run.app" },
        { "the web app's origin", "https://staging.inferno.racing" },
        { "production's sign-in host", "https://auth.inferno.racing" },
        { "the host over plain http", "http://auth.staging.inferno.racing" },
        { "the host with a path", "https://auth.staging.inferno.racing/" },
        { "the host with its port", "https://auth.staging.inferno.racing:443" },
        { "the host in capitals", "https://AUTH.staging.inferno.racing" },
        { "an opaque origin", "null" },
        { "a site of another", "https://evil.example" },
    };

    /// <summary>
    /// A write from anywhere but the sign-in host's own pages is forbidden, on every route of the
    /// pages, before its body is read: the body here is a good one for the invitation's routes,
    /// and nothing is made, a ceremony of the sign-in page's included.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotTheSignInHost))]
    public async Task AWriteFromAnywhereButTheSignInHostIsForbidden(string what, string? origin)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);

        foreach (var path in PagesRoutes)
        {
            var answer = await site.PostAsync(path, path == SignInApi.BeginPath || path == SignInApi.WebAppPath ? "{}" : SignInSite.OpenBody(link), origin: origin);
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden, true, false), (answer.Status, answer.Body, answer.NoStore, answer.SetsCookie));
        }

        Assert.Equal(0L, await Ceremonies());
        Assert.Equal(HttpStatusCode.OK, (await site.OpenAsync(link)).Status);
        _ = what;
    }

    public static readonly TheoryData<string, Action<HttpRequestMessage>> Undressed = new()
    {
        { "two Origin headers", request => request.Headers.TryAddWithoutValidation("Origin", SignInSite.Origin) },
        { "the header twice", request => request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, ApiRoutes.WriteHeaderValue) },
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("1, 1")]
    public async Task AWriteWithoutItsHeaderIsForbidden(string? header)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);

        var answer = await site.PostAsync(SignInApi.OpenPath, SignInSite.OpenBody(link), header: header);

        Assert.Equal((HttpStatusCode.Forbidden, Forbidden, true), (answer.Status, answer.Body, answer.NoStore));
        Assert.Equal(0L, await Ceremonies());
    }

    [Theory]
    [MemberData(nameof(Undressed))]
    public async Task AWriteThatSaysItTwiceIsForbidden(string what, Action<HttpRequestMessage> dress)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);

        var answer = await site.PostAsync(SignInApi.OpenPath, SignInSite.OpenBody(link), dress: dress);

        Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (answer.Status, answer.Body));
        Assert.Equal(0L, await Ceremonies());
        _ = what;
    }

    /// <summary>
    /// The header holds only because a page of another origin cannot send it without the browser
    /// asking first, and the service answers no such question: no answer carries an
    /// <c>Access-Control-*</c> header (every answer read through <see cref="SignInSite.PostAsync"/>
    /// is held to it too). A preflight reaches no route (the routes take a POST only) and is the
    /// framework's 405, whatever the letter case of its path; a path under the API's prefix that
    /// names no route is its 404; the pipeline's two routes answer as they do for anyone.
    /// </summary>
    [Theory]
    [InlineData("OPTIONS", SignInApi.OpenPath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("OPTIONS", SignInApi.AcceptPath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("OPTIONS", "/API/Invitation/Open", HttpStatusCode.MethodNotAllowed)]
    [InlineData("OPTIONS", SignInApi.BeginPath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("OPTIONS", SignInApi.FinishPath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("OPTIONS", ApiRoutes.TokenPath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("OPTIONS", ApiRoutes.RevokePath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("OPTIONS", "/server/nothing", HttpStatusCode.NotFound)]
    [InlineData("OPTIONS", "/api/nothing", HttpStatusCode.NotFound)]
    [InlineData("GET", SignInApi.OpenPath, HttpStatusCode.MethodNotAllowed)]
    [InlineData("POST", "/api/nothing", HttpStatusCode.NotFound)]
    [InlineData("POST", "/API/Nothing", HttpStatusCode.NotFound)]
    [InlineData("GET", "/health", HttpStatusCode.OK)]
    [InlineData("GET", "/version", HttpStatusCode.OK)]
    public async Task NoAnswerAllowsAnotherOriginAWrite(string method, string path, HttpStatusCode status)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.TryAddWithoutValidation("Origin", "https://staging.inferno.racing");
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "content-type,x-inferno");

        using var response = await site.Client.SendAsync(request, Cancel);

        Assert.Equal(status, response.StatusCode);
        Assert.DoesNotContain(
            response.Headers.Concat(response.Content.Headers),
            header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal(0L, await Ceremonies());
    }

    /// <summary>
    /// Told its environment and its database but given no mail key, the service does not start,
    /// and says why: the deploy gives a revision both or neither, and with no sender no recovery's
    /// link could be mailed.
    /// </summary>
    [Fact]
    public async Task ToldItsDatabaseButNoMailKeyTheServiceDoesNotStart()
    {
        Assert.Null(Environment.GetEnvironmentVariable(MailKeySecret.Variable));
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        using var factory = new WebApplicationFactory<SignInService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(Deployment.Staging);
                services.AddSingleton(database);
            })
        );

        var failed = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Equal(
            "The sign-in service was told its environment and its database but no mail key (MAIL_KEY_SECRET), so it could not mail a recovery's link: it does not start.",
            failed.Message
        );
    }

    /// <summary>
    /// The check is the route's: every route of the service but the pipeline's two carries
    /// exactly one of the two marks the checks read, takes a POST only, and is refused by its own
    /// check before its body is read: a page's route a request with no Origin and no header (as
    /// the web app's server sends), a server's route a request from the sign-in host's own page.
    /// A route mapped outside the two groups, or through both, fails here.
    /// </summary>
    [Fact]
    public async Task EveryRouteButThePipelinesTwoIsCheckedByExactlyOneMark()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);

        var routes = site.Routes.ToList();
        static bool Page(RouteEndpoint route) => route.Metadata.GetMetadata<ApiRoutes.PageChecked>() is not null;
        static bool Server(RouteEndpoint route) => route.Metadata.GetMetadata<ApiRoutes.ServerChecked>() is not null;
        Assert.Equal(
            ["/health", "/version"],
            routes.Where(route => !Page(route) && !Server(route)).Select(route => route.RoutePattern.RawText).Order(StringComparer.Ordinal)
        );
        Assert.DoesNotContain(routes, route => Page(route) && Server(route));
        Assert.Equal(PagesRoutes.Order(StringComparer.Ordinal), routes.Where(Page).Select(route => route.RoutePattern.RawText!).Order(StringComparer.Ordinal));
        Assert.Equal(
            [ApiRoutes.RevokePath, ApiRoutes.TokenPath],
            routes.Where(Server).Select(route => route.RoutePattern.RawText!).Order(StringComparer.Ordinal)
        );

        foreach (var route in routes.Where(route => Page(route) || Server(route)))
        {
            var methods = Assert.IsType<HttpMethodMetadata>(route.Metadata.GetMetadata<IHttpMethodMetadata>(), exactMatch: false).HttpMethods;
            Assert.Equal(["POST"], methods);
            var answer = Page(route)
                ? await site.PostAsync(route.RoutePattern.RawText!, "{}", origin: null, header: null)
                : await site.PostAsync(route.RoutePattern.RawText!, "{}");
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (answer.Status, answer.Body));
        }

        Assert.Equal(0L, await Ceremonies());
    }

    /// <summary>
    /// Routing matches a path whatever its letter case, so the check must hold on every spelling
    /// that reaches a route: with no Origin and no header, never the route's handler.
    /// </summary>
    [Theory]
    [InlineData("/API/invitation/open")]
    [InlineData("/Api/Invitation/Open")]
    [InlineData("/api/INVITATION/open")]
    [InlineData("/API/invitation/accept")]
    [InlineData("/API/Sign-In/Begin")]
    [InlineData("/api/WEB-APP")]
    public async Task AWriteIsCheckedWhateverThePathsLetterCase(string path)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);

        var answer = await site.PostAsync(path, SignInSite.OpenBody(link), origin: null, header: null);

        Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (answer.Status, answer.Body));
        Assert.Equal(0L, await Ceremonies());
    }

    /// <summary>The server's check holds on every spelling of its routes' paths too: a page's request is refused.</summary>
    [Theory]
    [InlineData("/SERVER/token")]
    [InlineData("/Server/Revoke")]
    public async Task TheServersCheckHoldsWhateverThePathsLetterCase(string path)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);

        var answer = await site.PostAsync(path, """{"code":"x","verifier":"y"}""");

        Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (answer.Status, answer.Body));
    }

    /// <summary>
    /// The write's check comes before anything reads the body: a good body sent from anywhere but
    /// the sign-in host's own page is not read at all, on either route and whatever the letter case
    /// of the path, and a forbidden request that is also malformed is forbidden, not refused. The
    /// same body sent as the page sends it is read.
    /// </summary>
    [Fact]
    public async Task TheWritesCheckComesBeforeTheBody()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        var reads = new BodyReads();
        await using var site = new SignInSite(cluster, more: services => services.AddSingleton<IStartupFilter>(reads));
        var body = SignInSite.OpenBody(link);

        foreach (var path in new[] { SignInApi.OpenPath, SignInApi.AcceptPath, "/API/Invitation/Open" })
        {
            var answers = (
                (await site.PostAsync(path, body, origin: "https://evil.example")).Status,
                (await site.PostAsync(path, body, origin: null)).Status,
                (await site.PostAsync(path, body, header: null)).Status
            );
            Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), answers);
        }

        var malformed = await site.PostAsync(SignInApi.OpenPath, "{not json", origin: "https://evil.example", contentType: "text/plain");
        Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (malformed.Status, malformed.Body));
        Assert.Equal((0, 0L), (reads.Calls, reads.Bytes));

        Assert.Equal(HttpStatusCode.OK, (await site.OpenAsync(link)).Status);
        Assert.Equal(Encoding.UTF8.GetByteCount(body), reads.Bytes);
    }

    public static readonly TheoryData<string, string> NotARequest = new()
    {
        { "nothing", "" },
        { "malformed", "{\"team\":" },
        { "an array", "[]" },
        { "null", "null" },
        { "a property more", "{\"team\":\"{team}\",\"token\":\"{token}\",\"more\":1}" },
        { "a property missing", "{\"team\":\"{team}\"}" },
        { "a property null", "{\"team\":\"{team}\",\"token\":null}" },
        { "a property twice", "{\"team\":\"{team}\",\"token\":\"{token}\",\"token\":\"{token}\"}" },
        { "a property of another case", "{\"Team\":\"{team}\",\"token\":\"{token}\"}" },
        { "a number for a text", "{\"team\":5,\"token\":\"{token}\"}" },
        { "a team that is no id", "{\"team\":\"alpha\",\"token\":\"{token}\"}" },
        { "a team in another form", "{\"team\":\"{teamN}\",\"token\":\"{token}\"}" },
        { "a token too short", "{\"team\":\"{team}\",\"token\":\"{short}\"}" },
        { "a token padded", "{\"team\":\"{team}\",\"token\":\"{token}=\"}" },
        { "a token in base64", "{\"team\":\"{team}\",\"token\":\"{base64}\"}" },
    };

    /// <summary>Anything but exactly the route's JSON is the one plain refusal, and makes nothing.</summary>
    [Theory]
    [MemberData(nameof(NotARequest))]
    public async Task AnythingButTheRoutesJsonIsRefused(string what, string body)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var token = System.Buffers.Text.Base64Url.EncodeToString(link.Token);
        var filled = body.Replace("{team}", link.Team.ToString("D"))
            .Replace("{teamN}", link.Team.ToString("N"))
            .Replace("{token}", token)
            .Replace("{short}", token[..42])
            .Replace("{base64}", Convert.ToBase64String(link.Token));

        var answer = await site.PostAsync(SignInApi.OpenPath, filled);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (answer.Status, answer.Body, answer.NoStore));
        Assert.Equal(0L, await Ceremonies());
        _ = what;
    }

    public static readonly TheoryData<string, Func<JsonObject, JsonObject>> NotAnAnswer = new()
    {
        { "a credential that is text", body => Set(body, "credential", JsonValue.Create("{}")) },
        { "a credential that is null", body => Set(body, "credential", null) },
        { "a credential that is a list", body => Set(body, "credential", new JsonArray()) },
        { "a ceremony that is no id", body => Set(body, "ceremony", JsonValue.Create("ceremony")) },
        { "a ceremony missing", body => Remove(body, "ceremony") },
        { "a property more", body => Set(body, "more", JsonValue.Create(1)) },
    };

    [Theory]
    [MemberData(nameof(NotAnAnswer))]
    public async Task AnAnswerThatIsNotTheRoutesJsonIsRefusedAndLeavesTheCeremony(string what, Func<JsonObject, JsonObject> spoil)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var opened = await site.OpenAsync(link);
        var good = JsonNode.Parse(SignInSite.AcceptBody(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult))!.AsObject();

        var answer = await site.PostAsync(SignInApi.AcceptPath, spoil(good).ToJsonString());

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        await using var look = cluster.AsSuperuser();
        Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from account.user_account", Cancel));
        // Refused before the database was asked: the ceremony is not used.
        Assert.False(await look.ScalarAsync<bool>("select used_at is not null from account.webauthn_ceremony", Cancel), what);
    }

    private static JsonObject Set(JsonObject body, string name, JsonNode? value)
    {
        body[name] = value;
        return body;
    }

    private static JsonObject Remove(JsonObject body, string name)
    {
        body.Remove(name);
        return body;
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("multipart/form-data; boundary=x")]
    [InlineData("application/jsonx")]
    public async Task ABodyThatIsNotJsonIsRefused(string contentType)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);

        var answer = await site.PostAsync(SignInApi.OpenPath, SignInSite.OpenBody(link), contentType: contentType);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(0L, await Ceremonies());
    }

    [Fact]
    public async Task JsonWithItsCharacterSetIsTaken()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);

        var answer = await site.PostAsync(SignInApi.OpenPath, SignInSite.OpenBody(link), contentType: "application/json; charset=utf-8");

        Assert.Equal(HttpStatusCode.OK, answer.Status);
    }

    /// <summary>
    /// The body is read up to its cap and no further, whether its length is given or not: a good
    /// body padded to the cap is taken, one byte more is refused.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ABodyOverTheCapIsRefused(bool sized)
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        var body = SignInSite.OpenBody(link);
        var atTheCap = body + new string(' ', StrictJson.MaxBodyBytes - body.Length);

        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.OpenPath, atTheCap, sized: sized)).Status);
        var over = await site.PostAsync(SignInApi.OpenPath, atTheCap + " ", sized: sized);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (over.Status, over.Body));
        Assert.Equal(1L, await Ceremonies());
    }

    /// <summary>
    /// The sign-in host uses no cookie (#433, ruling 67): a browser's cookies, the web app's
    /// <c>__session</c> among them, change no answer, and no answer sets one.
    /// </summary>
    [Fact]
    public async Task CookiesChangeNothingAndNoneIsSet()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        await using var site = new SignInSite(cluster);
        const string Cookies = "__session=SENTINEL-SESSION; theme=dark; __Host-x=1";

        var opened = await site.OpenAsync(link, cookie: Cookies);
        var accepted = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult, cookie: Cookies);
        var refused = await site.OpenAsync(link, cookie: Cookies);
        var forbidden = await site.PostAsync(SignInApi.OpenPath, SignInSite.OpenBody(link), origin: null, cookie: Cookies);

        Assert.Equal(
            [(HttpStatusCode.OK, false, true), (HttpStatusCode.OK, false, true), (HttpStatusCode.BadRequest, false, true), (HttpStatusCode.Forbidden, false, true)],
            new[] { opened, accepted, refused, forbidden }.Select(answer => (answer.Status, answer.SetsCookie, answer.NoStore))
        );
        Assert.Equal(["pass", "team"], accepted.Json.EnumerateObject().Select(property => property.Name));
        Assert.Equal((Answer.RefusedBody, Forbidden), (refused.Body, forbidden.Body));
    }

    /// <summary>A database that cannot be reached is said as such, and not as a refusal.</summary>
    [Fact]
    public async Task ADatabaseThatCannotBeReachedIsUnavailable()
    {
        await World.DeployAsync(cluster, Cancel);
        var link = await TeamAsync();
        var nowhere = MainDatabase.Open(new DatabaseSettings("127.0.0.1", TestCluster.Database, TestCluster.Logins.SignIn, 1));
        await using var site = new SignInSite(cluster, database: nowhere);

        var answer = await site.OpenAsync(link);

        Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"unavailable"}""", true), (answer.Status, answer.Body, answer.NoStore));
    }
}

/// <summary>
/// The sign-in host's pages (#434 B2; slice 4): what Hosting serves, and what a run at a desk
/// serves in its place.
/// </summary>
public sealed class SignInPagesTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The pages and Hosting's configuration, as the test project copies them beside it.</summary>
    private static readonly string Cloud = Path.Combine(AppContext.BaseDirectory, "cloud");

    private static readonly string Pages = Path.Combine(Cloud, "signin_web");

    /// <summary>
    /// The pages' content policy, on both sites. It names <c>worker-src 'none'</c> itself: a worker's
    /// source falls back to <c>script-src</c>, not to <c>default-src</c>, so without it a page of the
    /// site could register a service worker of the site's own.
    /// </summary>
    private const string Policy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; worker-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static JsonElement Site(string target) =>
        JsonDocument
            .Parse(File.ReadAllText(Path.Combine(Cloud, "firebase.json")))
            .RootElement.GetProperty("hosting")
            .EnumerateArray()
            .Single(entry => entry.GetProperty("target").GetString() == target)
            .Clone();

    /// <summary>
    /// The link make-team mails is the address of the web app's page that sends it on, and that page
    /// sends it to the sign-in host's invitation page, where a link mailed before still opens too.
    /// </summary>
    [Fact]
    public void TheLinksPathIsTheWebAppsPageWhichSendsItToTheInvitationsPage()
    {
        Assert.True(File.Exists(Path.Combine(Cloud, "web", InvitationLink.Path.TrimStart('/') + ".html")));
        Assert.True(Site("server").GetProperty("cleanUrls").GetBoolean());
        Assert.Contains("\"/invitation#\"", File.ReadAllText(Path.Combine(Cloud, "web", InvitationLink.Path.TrimStart('/') + ".js")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(Pages, "invitation.html")));
        Assert.True(Site("signin").GetProperty("cleanUrls").GetBoolean());
    }

    /// <summary>
    /// Where the web app's page sends an invitation is its own table's (#433, ruling 101): each
    /// environment's web app and sign-in host as the compiled table names them, the desk's
    /// included, in that order and no other row. The page asks no server anything.
    /// </summary>
    [Fact]
    public void TheInvitedPagesTableIsTheCompiledTable()
    {
        var script = File.ReadAllText(Path.Combine(Cloud, "web", InvitationLink.Path.TrimStart('/') + ".js"));
        var table = Regex.Match(script, @"\nconst signInHosts = new Map\(\[\n((?:  \[""[^""\n]*"", ""[^""\n]*""\],\n)*)\]\);\n");
        Assert.True(table.Success);
        Assert.Equal(
            [(Deployment.Staging.WebOrigin, Deployment.Staging.SignInOrigin), (Deployment.Production.WebOrigin, Deployment.Production.SignInOrigin), (Deployment.Local.WebOrigin, Deployment.Local.SignInOrigin)],
            Regex.Matches(table.Groups[1].Value, @"\[""([^""]*)"", ""([^""]*)""\]").Select(row => (row.Groups[1].Value, row.Groups[2].Value))
        );
        Assert.DoesNotMatch(@"\b(?:post|fetch)\(|/api/", script);
    }

    /// <summary>
    /// The most a service worker's scope may cover, which every rule of both sites gives: a path of
    /// the site's own that no page of ours is under. A browser refuses a worker whose script comes
    /// with it and whose scope, given or left to the script's folder, is not under it. A path, never
    /// another origin's address: Chromium and WebKit refuse a value of another origin, but Firefox
    /// takes the path of the value whatever its origin, so an address would allow every scope there.
    /// (firebase.json can hold no comment, so this is said here, beside the test that holds it.)
    /// </summary>
    private const string NoWorker = "/no-service-worker/";

    /// <summary>
    /// The five headers Hosting gives a page of either site: its policy, that no browser keeps it,
    /// and that no service worker's scope covers it.
    /// </summary>
    private static readonly (string?, string?)[] PageHeaders =
    [
        ("Content-Security-Policy", Policy),
        ("Referrer-Policy", "no-referrer"),
        ("X-Content-Type-Options", "nosniff"),
        ("Cache-Control", "no-store"),
        ("Service-Worker-Allowed", NoWorker),
    ];

    private static List<(string?, string?)> HeadersOf(JsonElement rule) =>
        [.. rule.GetProperty("headers").EnumerateArray().Select(header => (header.GetProperty("key").GetString(), header.GetProperty("value").GetString()))];

    /// <summary>
    /// The sign-in site's headers, for every path: its policy, that a browser keeps no page, script
    /// or stylesheet (Hosting's default lets it keep a file for an hour, so a page could run a script
    /// older than itself), and the most a service worker's scope may cover.
    /// </summary>
    [Fact]
    public void HostingGivesTheSignInSiteItsHeadersOnEveryPath()
    {
        var rule = Assert.Single(Site("signin").GetProperty("headers").EnumerateArray());
        Assert.Equal("**", rule.GetProperty("source").GetString());
        Assert.Equal(PageHeaders, HeadersOf(rule));

        // Hosting matches a rule's source against the request's path before any rewrite, so this
        // rule can land on the service's answers too (the API's, /health, /version), which are
        // no-store: no other value is safe here, whichever of the two headers a browser is given.
        Assert.Equal("no-store", Assert.Single(HeadersOf(rule), header => header.Item1 == "Cache-Control").Item2);
    }

    /// <summary>
    /// The main site's (stage 4's contract): clean addresses; first, a rule for every path that
    /// gives a content policy of <c>worker-src 'none'</c> and the most a service worker's scope may
    /// cover, and nothing else; then the five headers on the web app's three pages (the app, the
    /// page a sign-in returns to, and the page an invitation's link opens) and on every script and
    /// stylesheet, by four rules and no other: each page's policy keeps <c>frame-ancestors
    /// 'none'</c>, and none is kept by a browser. Every page of the site but the public one has a
    /// rule.
    /// </summary>
    /// <remarks>
    /// Every path of the site that is not one of its files goes to the web server, so the first rule
    /// lands on the server's answers too. Hosting gives a rule's headers to a file and to a service's
    /// answer with 200 and gives an error none (staging, infra/README.md "No service worker"), so a
    /// web server that was taken over could answer an error with a page that registers a worker,
    /// and no policy of ours reaches that page. The worker's script must come with a 2xx, and
    /// <c>Service-Worker-Allowed</c> on it bounds the scope: that is what refuses it. Where two of
    /// our rules match, Hosting was seen to give the later one's header, so the pages' own rules come
    /// after the first and keep their whole policy.
    /// </remarks>
    [Fact]
    public void HostingGivesTheMainSitesPagesTheirHeadersAndNothingElse()
    {
        var site = Site("server");
        Assert.True(site.TryGetProperty("cleanUrls", out var clean) && clean.GetBoolean());
        var rules = site.TryGetProperty("headers", out var given) ? given.EnumerateArray().ToList() : [];
        Assert.NotEmpty(rules);
        Assert.Equal("**", rules[0].GetProperty("source").GetString());
        Assert.Equal([("Content-Security-Policy", "worker-src 'none'"), ("Service-Worker-Allowed", NoWorker)], HeadersOf(rules[0]));
        Assert.Equal(
            ["**/*.@(js|css)", "/app", "/invited", "/signed-in"],
            rules.Skip(1).Select(rule => rule.GetProperty("source").GetString()).Order(StringComparer.Ordinal)
        );
        Assert.All(rules.Skip(1), rule => Assert.Equal(PageHeaders, HeadersOf(rule)));
        Assert.Contains("; worker-src 'none';", Policy, StringComparison.Ordinal);
        Assert.Equal(
            ["/app", "/invited", "/signed-in"],
            Directory
                .GetFiles(Path.Combine(Cloud, "web"), "*.html")
                .Select(page => $"/{Path.GetFileNameWithoutExtension(page)}")
                .Where(page => page != "/index")
                .Order(StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// The most a worker's scope may cover is a path of the site's own, on every rule of both sites,
    /// and no file of either site is under it. A path and not an address: Firefox takes the path of
    /// the value whatever its origin, so another origin's address would allow every scope there.
    /// </summary>
    [Fact]
    public void EveryRuleOfBothSitesBoundsAWorkersScopeToAPathNoPageIsUnder()
    {
        Assert.Matches("^/[a-z-]+/$", NoWorker);
        foreach (var target in new[] { "server", "signin" })
        {
            var site = Site(target);
            Assert.All(
                site.GetProperty("headers").EnumerateArray(),
                rule => Assert.Equal(NoWorker, Assert.Single(HeadersOf(rule), header => header.Item1 == "Service-Worker-Allowed").Item2)
            );
            var folder = Path.Combine(Cloud, site.GetProperty("public").GetString()!);
            Assert.False(Directory.Exists(Path.Combine(folder, NoWorker.Trim('/'))));
            Assert.DoesNotContain(
                Directory.GetFiles(folder, "*", SearchOption.AllDirectories),
                found => ("/" + Path.GetRelativePath(folder, found).Replace('\\', '/')).StartsWith(NoWorker, StringComparison.Ordinal)
            );
        }
    }

    /// <summary>
    /// Under the policy a page loads nothing from another host and runs nothing written into it:
    /// every script and stylesheet is a file of the site, and no page holds a script, a style or a
    /// handler of its own. Each page has a title of its own, which the deploy's hosting step looks
    /// for in what each address serves.
    /// </summary>
    [Fact]
    public void NoPageLoadsFromElsewhereOrHoldsItsOwnScriptOrStyle()
    {
        var pages = Directory.GetFiles(Pages, "*.html");
        Assert.Equal(
            ["account.html", "address.html", "index.html", "invitation.html", "members.html", "recover.html", "recovery.html"],
            pages.Select(Path.GetFileName).Order(StringComparer.Ordinal)
        );
        var titles = pages.Select(page => Regex.Match(File.ReadAllText(page), "<title>[^<]*</title>").Value).ToList();
        Assert.DoesNotContain("", titles);
        Assert.Equal(titles.Count, titles.Distinct(StringComparer.Ordinal).Count());
        foreach (var page in pages)
        {
            var html = File.ReadAllText(page);
            Assert.DoesNotMatch("<style", html);
            Assert.DoesNotMatch(@"\sstyle=", html);
            Assert.DoesNotMatch(@"\son[a-z]+=", html);
            Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
            foreach (Match reference in Regex.Matches(html, "(?:src|href)=\"([^\"]*)\""))
            {
                var address = reference.Groups[1].Value;
                Assert.True(address.StartsWith('/') && !address.StartsWith("//", StringComparison.Ordinal), $"{page}: {address}");
                // Hosting's clean addresses: a page is linked to without ".html".
                var file = address == "/" ? "index.html" : Path.HasExtension(address) ? address[1..] : $"{address[1..]}.html";
                Assert.True(File.Exists(Path.Combine(Pages, file)), $"{page}: {address} is not a file of the site");
            }
        }
    }

    /// <summary>
    /// The page that asks for a recovery says what the service holds a link to (<see cref="SignIn.Recovery"/>):
    /// how long it works and how many an account is mailed in a day. The text is written there by
    /// hand, so a change to either number fails here until the page says it too.
    /// </summary>
    [Fact]
    public void TheRecoveryPageSaysTheServicesNumbers()
    {
        var page = Regex.Replace(File.ReadAllText(Path.Combine(Pages, "recover.html")), @"\s+", " ");
        Assert.Contains($"It works once, within {SignIn.Recovery.Lifetime.TotalMinutes} minutes.", page, StringComparison.Ordinal);
        Assert.Contains($"(at most {SignIn.Recovery.PerAddress} links a day)", page, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromDays(1), SignIn.Recovery.Window);
    }

    /// <summary>
    /// The account's page says what the service holds a change's link to
    /// (<see cref="SignIn.AddressChange"/>): how long it works and how many an account may ask for
    /// in a day. The text is written there by hand, so a change to either number fails here until
    /// the page says it too.
    /// </summary>
    [Fact]
    public void TheAccountPageSaysTheServicesNumbers()
    {
        var page = Regex.Replace(File.ReadAllText(Path.Combine(Pages, "account.html")), @"\s+", " ");
        Assert.Contains($"It works once, within {SignIn.AddressChange.Lifetime.TotalMinutes} minutes.", page, StringComparison.Ordinal);
        Assert.Contains($"(at most {SignIn.AddressChange.PerAccount} links a day)", page, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromDays(1), SignIn.AddressChange.Window);
    }

    /// <summary>
    /// A team's words go into a page as text, never as markup, and no script keeps anything in the
    /// browser's storage or sends a credential.
    /// </summary>
    [Fact]
    public void TheScriptsPutTextInAsTextAndKeepNothing()
    {
        var scripts = Directory.GetFiles(Pages, "*.js");
        Assert.Equal(
            ["account.js", "address.js", "common.js", "invitation.js", "members.js", "recover.js", "recovery.js", "sign-in.js"],
            scripts.Select(Path.GetFileName).Order(StringComparer.Ordinal)
        );
        foreach (var file in scripts)
        {
            var script = File.ReadAllText(file);
            Assert.DoesNotMatch(@"innerHTML|outerHTML|insertAdjacentHTML|document\.write|eval\(|new Function|setTimeout\(\s*[""'`]", script);
            Assert.DoesNotMatch(@"localStorage|sessionStorage|indexedDB|document\.cookie|caches\.", script);
        }

        // One function writes to the service, without the browser's credentials.
        Assert.Single(Regex.Matches(string.Concat(scripts.Select(File.ReadAllText)), @"\bfetch\("));
        Assert.Contains("credentials: \"omit\"", File.ReadAllText(Path.Combine(Pages, "common.js")));
    }

#if DEBUG
    // A run at a desk serves the pages itself: a Debug build only, like everything local.
    private static WebApplicationFactory<SignInService> Desk(Deployment deployment) =>
        new WebApplicationFactory<SignInService>().WithWebHostBuilder(host =>
        {
            host.UseSetting(LocalPages.Variable, Pages);
            host.ConfigureTestServices(services => services.AddSingleton(deployment));
        });

    /// <summary>
    /// A run at a desk serves the pages itself, at their addresses without ".html", with the
    /// headers Hosting gives them (read from firebase.json).
    /// </summary>
    [Theory]
    [InlineData("/", "index.html", "text/html")]
    [InlineData("/invitation", "invitation.html", "text/html")]
    [InlineData("/invitation.js", "invitation.js", "text/javascript")]
    [InlineData("/recover", "recover.html", "text/html")]
    [InlineData("/recover.js", "recover.js", "text/javascript")]
    [InlineData("/recovery", "recovery.html", "text/html")]
    [InlineData("/recovery.js", "recovery.js", "text/javascript")]
    [InlineData("/account", "account.html", "text/html")]
    [InlineData("/account.js", "account.js", "text/javascript")]
    [InlineData("/address", "address.html", "text/html")]
    [InlineData("/address.js", "address.js", "text/javascript")]
    [InlineData("/members", "members.html", "text/html")]
    [InlineData("/members.js", "members.js", "text/javascript")]
    [InlineData("/common.js", "common.js", "text/javascript")]
    [InlineData("/sign-in.js", "sign-in.js", "text/javascript")]
    [InlineData("/style.css", "style.css", "text/css")]
    public async Task InALocalRunThePagesAreServedWithHostingsHeaders(string path, string file, string type)
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(Pages, file), Cancel), await response.Content.ReadAsStringAsync(Cancel));
        Assert.Equal(
            (Policy, "no-referrer", "nosniff", "no-store", NoWorker),
            (
                string.Join(",", response.Headers.GetValues("Content-Security-Policy")),
                string.Join(",", response.Headers.GetValues("Referrer-Policy")),
                string.Join(",", response.Headers.GetValues("X-Content-Type-Options")),
                string.Join(",", response.Headers.GetValues("Cache-Control")),
                string.Join(",", response.Headers.GetValues("Service-Worker-Allowed"))
            )
        );
    }

    /// <summary>
    /// A run at a desk reads only the forms of Hosting's sources it can match as Hosting does:
    /// headers for any other stop the service at start, rather than be left out.
    /// </summary>
    [Fact]
    public void InALocalRunHeadersForAnotherPathStopTheServiceAtStart()
    {
        var cloud = Directory.CreateTempSubdirectory("local-pages").FullName;
        try
        {
            var pages = Directory.CreateDirectory(Path.Combine(cloud, "signin_web")).FullName;
            File.Copy(Path.Combine(Pages, "index.html"), Path.Combine(pages, "index.html"));
            var site = JsonNode.Parse(Site("signin").GetRawText())!.AsObject();
            site["headers"]!.AsArray().Add(
                new JsonObject
                {
                    ["source"] = "/invitation/**",
                    ["headers"] = new JsonArray(new JsonObject { ["key"] = "X-Frame-Options", ["value"] = "DENY" }),
                }
            );
            File.WriteAllText(Path.Combine(cloud, "firebase.json"), new JsonObject { ["hosting"] = new JsonArray(site) }.ToJsonString());

            using var factory = new WebApplicationFactory<SignInService>().WithWebHostBuilder(host =>
            {
                host.UseSetting(LocalPages.Variable, pages);
                host.ConfigureTestServices(services => services.AddSingleton(Deployment.Local));
            });

            var stopped = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.EndsWith(
                "the signin_web site has headers for \"/invitation/**\", a source a local run does not read (it reads \"**\", a path, and \"**/*.@(…)\").",
                stopped.Message
            );
        }
        finally
        {
            Directory.Delete(cloud, recursive: true);
        }
    }

    [Fact]
    public async Task InALocalRunAnythingElseIsNotAPage()
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/nothing", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/../firebase.json", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/%2e%2e/firebase.json", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Cancel)).StatusCode);
    }

    /// <summary>
    /// At a desk the service's answers are given the rules' headers as Hosting gives them: an answer
    /// with 200 has them, beside what the service gave itself; an error has none.
    /// </summary>
    [Fact]
    public async Task InALocalRunTheServicesAnswersAreGivenTheRulesHeadersOnlyWith200()
    {
        await using var factory = Desk(Deployment.Local);
        using var client = factory.CreateClient();

        using var health = await client.GetAsync("/health", Cancel);
        using var nothing = await client.GetAsync("/nothing", Cancel);

        Assert.Equal(
            (HttpStatusCode.OK, Policy, NoWorker),
            (health.StatusCode, string.Join(",", health.Headers.GetValues("Content-Security-Policy")), string.Join(",", health.Headers.GetValues("Service-Worker-Allowed")))
        );
        Assert.Equal(
            (HttpStatusCode.NotFound, false, false),
            (nothing.StatusCode, nothing.Headers.Contains("Content-Security-Policy"), nothing.Headers.Contains("Service-Worker-Allowed"))
        );
    }

    /// <summary>Anywhere but a desk, the service serves no page, even when told where they are.</summary>
    [Fact]
    public async Task InStagingNoPageIsServed()
    {
        await using var factory = Desk(Deployment.Staging);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/invitation", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/", Cancel)).StatusCode);
    }
#endif
}

#if DEBUG
/// <summary>
/// A run at a desk (<c>just cloud-run-signin</c>): its database is the tests' throwaway server,
/// deployed by this test, which the recipe runs alone before it starts the service.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class LocalRunTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>
    /// The database deployed as a run leaves it, and reached as the recipe names it: by host and
    /// port, as the sign-in service's login, with no password.
    /// </summary>
    [Fact]
    public async Task TheDesksDatabaseIsDeployedAndReachedAsTheSignInServicesLogin()
    {
        await World.DeployAsync(cluster, Cancel);
        var (host, port) = cluster.Server;
        var variables = new Dictionary<string, string>
        {
            [DatabaseSettings.HostVariable] = host,
            [DatabaseSettings.PortVariable] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [DatabaseSettings.NameVariable] = TestCluster.Database,
            [DatabaseSettings.UserVariable] = TestCluster.Logins.SignIn,
        };

        await using var database = MainDatabase.Open(DatabaseSettings.FromLocal(variables.GetValueOrDefault)!);

        Assert.Null(await database.SignInAsync(Cancel));
    }
}
#endif
