using System.Buffers.Text;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Master;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Tests;

/// <summary>
/// The master tool hosted with staging's addresses and the test database, as its revision runs
/// behind IAP: its routes, the passkey library and the data layer, end to end, each request with
/// the assertion IAP signs (the tests' IAP key, <see cref="IapSigner"/>).
/// </summary>
internal sealed class MasterSite : IAsyncDisposable
{
    public static readonly string Origin = Deployment.Staging.MasterOrigin;

    private readonly WebApplicationFactory<MasterService> factory;
    private readonly MainDatabase database;

    public MasterSite(TestCluster cluster, IOperatorActionJob? job = null)
    {
        database = cluster.Service(TestCluster.Logins.Master, pool: ConnectionBudget.MasterPool);
        factory = new WebApplicationFactory<MasterService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(Deployment.Staging);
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

    public HttpClient Client { get; }

    public CapturedLog Log { get; } = new();

    public string?[] Routes =>
        [
            .. factory
                .Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>()
                .Select(endpoint => endpoint.RoutePattern.RawText)
                .Order(StringComparer.Ordinal),
        ];

    /// <summary>A POST as the master tool's own page sends one, unless told otherwise.</summary>
    public async Task<MasterAnswer> PostAsync(string route, string body = "{}", string? session = null, string? origin = null, string? header = ApiRoutes.WriteHeaderValue)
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

        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return new MasterAnswer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            response.Headers.TryGetValues("Set-Cookie", out var cookies) ? [.. cookies] : []
        );
    }

    public static string AnswerBody(Guid ceremony, string credential) =>
        new JsonObject { ["ceremony"] = ceremony.ToString("D"), ["credential"] = JsonNode.Parse(credential) }.ToJsonString();

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        await database.DisposeAsync();
    }
}

/// <summary>An answer of the master tool's, as the tests read it.</summary>
internal sealed record MasterAnswer(HttpStatusCode Status, string Body, string[] Cookies)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement.Clone();

    public Guid Ceremony => Json.GetProperty("ceremony").GetGuid();

    public JsonElement Options => Json.GetProperty("options");

    /// <summary>The session's token the answer sets; null where it sets none.</summary>
    public string? Session =>
        Cookies.Select(cookie => cookie.Split(';')[0]).Where(pair => pair.StartsWith(MasterApi.SessionCookie + "=", StringComparison.Ordinal))
            .Select(pair => pair[(MasterApi.SessionCookie.Length + 1)..])
            .SingleOrDefault();
}

/// <summary>
/// The master tool's accounts and sign-in (#434 B9; slice 8, piece B2), end to end through its
/// routes with software authenticators: the master-enrol command, an enrolment, a second key under
/// a touch of the first, sign-in, sign-out, the session's ten minutes, and what each refuses.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MasterApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Refused = """{"error":"refused"}""";
    private const string SignedOut = """{"error":"signed-out"}""";
    private const string Forbidden = """{"error":"forbidden"}""";

    /// <summary>A hardware key: a credential that stays on it, the user verified.</summary>
    private const byte HardwareKey = SoftAuthenticator.Present | SoftAuthenticator.Verified | SoftAuthenticator.Attested;

    /// <summary>The master-enrol command, run as the job runs it; its exit code and what it printed.</summary>
    private async Task<(int Exit, string Said)> CommandAsync(params string[] arguments)
    {
        using var output = new StringWriter();
        var exit = await MasterEnrolCommand.RunAsync(arguments, () => cluster.Service(TestCluster.Logins.Master, pool: 1), output, Cancel);
        return (exit, output.ToString());
    }

    /// <summary>An enrolment made by the command, as the script makes it: the token's text, whose hash alone the command is given.</summary>
    private async Task<string> EnrolmentAsync(string name = "Ada Operator", bool replace = false)
    {
        var token = Secret.New();
        var (exit, said) = await CommandAsync([name, Convert.ToHexStringLower(token.Hash), .. replace ? new[] { MasterEnrolCommand.Replace } : []]);
        Assert.True(exit == 0, said);
        Assert.DoesNotContain(token.Text, said, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexStringLower(token.Hash), said, StringComparison.Ordinal);
        return token.Text;
    }

    private static string TokenBody(string token) => new JsonObject { ["token"] = token }.ToJsonString();

    /// <summary>An enrolment's key, from the link to the session: its session's token.</summary>
    private static async Task<string> EnrolKeyAsync(MasterSite site, string token, SoftAuthenticator key)
    {
        var opened = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(token));
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        var finished = await site.PostAsync(MasterApi.EnrolFinishRoute, MasterSite.AnswerBody(opened.Ceremony, key.Register(opened.Options, MasterSite.Origin, flags: HardwareKey, transports: ["usb"])));
        Assert.Equal((HttpStatusCode.OK, """{"signedIn":true}"""), (finished.Status, finished.Body));
        return finished.Session!;
    }

    /// <summary>A further key, approved by a touch of <paramref name="approver"/>: the answer to its registration.</summary>
    private static async Task<MasterAnswer> AddKeyAsync(MasterSite site, string session, SoftAuthenticator approver, uint count, SoftAuthenticator added, byte flags = HardwareKey)
    {
        var opened = await site.PostAsync(MasterApi.KeyBeginRoute, session: session);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        var approved = await site.PostAsync(MasterApi.KeyApproveRoute, MasterSite.AnswerBody(opened.Ceremony, approver.Assert(opened.Options, MasterSite.Origin, count)), session);
        if (approved.Status != HttpStatusCode.OK)
        {
            return approved;
        }

        return await site.PostAsync(MasterApi.KeyFinishRoute, MasterSite.AnswerBody(approved.Ceremony, added.Register(approved.Options, MasterSite.Origin, flags: flags, transports: ["usb"])), session);
    }

    private static async Task<MasterAnswer> SignInAsync(MasterSite site, SoftAuthenticator key, uint count)
    {
        var opened = await site.PostAsync(MasterApi.SignInBeginRoute);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        return await site.PostAsync(MasterApi.SignInFinishRoute, MasterSite.AnswerBody(opened.Ceremony, key.Assert(opened.Options, MasterSite.Origin, count)));
    }

    private async Task<long> CountAsync(string query)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<long>(query, Cancel);
    }

    [Fact]
    public async Task TheApiExistsOnlyWithBothTheEnvironmentAndTheDatabase()
    {
        await using var database = cluster.Service(TestCluster.Logins.Master, pool: 1);

        string?[] Told(Deployment? deployment, MainDatabase? given)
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
        Assert.Equal(pages, Told(null, null));
        Assert.Equal(pages, Told(Deployment.Staging, null));
        Assert.Equal(pages, Told(null, database));
        Assert.Equal(
            [.. pages.Concat(MasterApi.Routes.Select(route => ApiRoutes.PagesPrefix + route)).Order(StringComparer.Ordinal)],
            Told(Deployment.Staging, database)
        );
    }

    /// <summary>The master tool serves its pages and pipeline routes with the API enabled.</summary>
    [Fact]
    public async Task HealthSaysTheDatabaseAnswersAndThePagesAreServed()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);

        using var health = await site.Client.GetAsync("/health", Cancel);
        Assert.Equal("""{"status":"ok","service":"master","database":"ok"}""", await health.Content.ReadAsStringAsync(Cancel));

        foreach (var path in new[] { "/", "/master.js", "/master.css", "/version" })
        {
            using var response = await site.Client.GetAsync(path, Cancel);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} returned {(int)response.StatusCode}, expected 200.");
        }
    }

    /// <summary>
    /// The whole way in: the command's enrolment, the key's registration for the master tool's own
    /// host, a session of ten minutes in a cookie no script and no other host or site has, and a home
    /// page that asks for the second key before anything else.
    /// </summary>
    [Fact]
    public async Task AnEnrolmentGivesTheFirstKeyAndASessionAndAsksForTheSecondKey()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var token = await EnrolmentAsync();
        var key = new SoftAuthenticator();

        var opened = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(token));

        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Equal(Deployment.Staging.MasterRelyingPartyId, opened.Options.GetProperty("rp").GetProperty("id").GetString());
        Assert.Equal("Ada Operator", opened.Options.GetProperty("user").GetProperty("name").GetString());
        var selection = opened.Options.GetProperty("authenticatorSelection");
        Assert.Equal("required", selection.GetProperty("residentKey").GetString());
        Assert.Equal("required", selection.GetProperty("userVerification").GetString());
        Assert.Equal("none", opened.Options.GetProperty("attestation").GetString());
        Assert.Empty(opened.Cookies);

        var finished = await site.PostAsync(
            MasterApi.EnrolFinishRoute,
            MasterSite.AnswerBody(opened.Ceremony, key.Register(opened.Options, MasterSite.Origin, flags: HardwareKey, transports: ["usb"]))
        );

        Assert.Equal((HttpStatusCode.OK, """{"signedIn":true}"""), (finished.Status, finished.Body));
        var cookie = Assert.Single(finished.Cookies);
        Assert.Matches("^__Host-operator=[A-Za-z0-9_-]{43}; max-age=600; path=/; secure; samesite=strict; httponly$", cookie);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "1 key, place 1, usb, not backup eligible; 1 session of 10 minutes; enrolment used",
            await look.ScalarAsync<string>(
                """
                select format('%s key, place %s, %s, %s; %s session of %s minutes; enrolment %s',
                    (select count(*) from operator.operator_credential),
                    (select place from operator.operator_credential),
                    (select array_to_string(transports, ',') from operator.operator_credential),
                    (select case when is_backup_eligible then 'backup eligible' else 'not backup eligible' end from operator.operator_credential),
                    (select count(*) from operator.operator_session where ended_at is null),
                    (select extract(epoch from expires_at - created_at)::int / 60 from operator.operator_session),
                    (select case when used_at is null then 'open' else 'used' end from operator.operator_enrolment))
                """,
                Cancel
            )
        );

        var home = await site.PostAsync(MasterApi.HomeRoute, session: finished.Session);
        Assert.Equal(HttpStatusCode.OK, home.Status);
        Assert.Equal("Ada Operator", home.Json.GetProperty("name").GetString());
        Assert.Equal(1, home.Json.GetProperty("keys").GetArrayLength());
        Assert.True(home.Json.GetProperty("secondKeyNeeded").GetBoolean());
        Assert.Equal(JsonValueKind.Null, home.Json.GetProperty("teams").ValueKind);
    }

    [Fact]
    public async Task ALinkOpensOnceAndALaterEnrolmentClosesAnEarlierLink()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var first = await EnrolmentAsync();
        var second = await EnrolmentAsync();

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(first))));
        await EnrolKeyAsync(site, second, new SoftAuthenticator());
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(second))));
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(Secret.New().Text))));
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody("not a token"))));
    }

    /// <summary>Two ceremonies opened on one link, both answered: the first enrols, the second finds the enrolment used.</summary>
    [Fact]
    public async Task TwoAnswersToOneLinkEnrolOneKey()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var token = await EnrolmentAsync();
        var one = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(token));
        var two = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(token));

        var answers = await Task.WhenAll(
            site.PostAsync(MasterApi.EnrolFinishRoute, MasterSite.AnswerBody(one.Ceremony, new SoftAuthenticator().Register(one.Options, MasterSite.Origin, flags: HardwareKey))),
            site.PostAsync(MasterApi.EnrolFinishRoute, MasterSite.AnswerBody(two.Ceremony, new SoftAuthenticator().Register(two.Options, MasterSite.Origin, flags: HardwareKey)))
        );

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(answer => answer.Status).Order());
        Assert.Equal(1L, await CountAsync("select count(*) from operator.operator_credential"));
        Assert.Equal(1L, await CountAsync("select count(*) from operator.operator_session"));
    }

    /// <summary>
    /// A ceremony opened on a link enrols nothing once the link is closed by a later enrolment of
    /// the command's, or once the link's fifteen minutes are over (aged sixteen), though the ceremony is still open.
    /// </summary>
    [Fact]
    public async Task AnAnswerOnALinkClosedOrExpiredSinceEnrolsNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);

        var closed = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(await EnrolmentAsync()));
        Assert.Equal(HttpStatusCode.OK, closed.Status);
        await EnrolmentAsync();
        Assert.Equal(
            (HttpStatusCode.BadRequest, Refused),
            Said(await site.PostAsync(MasterApi.EnrolFinishRoute, MasterSite.AnswerBody(closed.Ceremony, new SoftAuthenticator().Register(closed.Options, MasterSite.Origin, flags: HardwareKey))))
        );

        var expired = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(await EnrolmentAsync()));
        Assert.Equal(HttpStatusCode.OK, expired.Status);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(
                "update operator.operator_enrolment set created_at = created_at - interval '16 minutes', expires_at = expires_at - interval '16 minutes' where used_at is null",
                Cancel
            );
        }

        Assert.Equal(
            (HttpStatusCode.BadRequest, Refused),
            Said(await site.PostAsync(MasterApi.EnrolFinishRoute, MasterSite.AnswerBody(expired.Ceremony, new SoftAuthenticator().Register(expired.Options, MasterSite.Origin, flags: HardwareKey))))
        );

        Assert.Equal(2, site.Log.Lines.Count(line => line.Contains("refused at enrol/finish: the enrolment is used or expired.", StringComparison.Ordinal)));
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_credential"));
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_session"));
    }

    public static readonly TheoryData<string, byte> NotAHardwareKey = new()
    {
        { "a synced passkey (backup eligible)", HardwareKey | SoftAuthenticator.BackupEligible },
        { "a synced passkey, backed up", HardwareKey | SoftAuthenticator.BackupEligible | SoftAuthenticator.BackedUp },
        { "the user not verified", SoftAuthenticator.Present | SoftAuthenticator.Attested },
    };

    /// <summary>A key that is not a hardware key's, with the user verified, is refused, and the link still opens for one that is.</summary>
    [Theory]
    [MemberData(nameof(NotAHardwareKey))]
    public async Task OnlyAHardwareKeyWithTheUserVerifiedIsEnrolled(string what, byte flags)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var token = await EnrolmentAsync();
        var opened = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(token));

        var finished = await site.PostAsync(MasterApi.EnrolFinishRoute, MasterSite.AnswerBody(opened.Ceremony, new SoftAuthenticator().Register(opened.Options, MasterSite.Origin, flags: flags)));

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(finished));
        Assert.Empty(finished.Cookies);
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_credential"));
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_session"));
        await EnrolKeyAsync(site, token, new SoftAuthenticator());
        _ = what;
    }

    /// <summary>A key made for another host or origin, the staging sign-in host's included, is refused.</summary>
    [Theory]
    [InlineData("https://auth.staging.inferno.racing", null)]
    [InlineData("https://master-113795248249.asia-northeast1.run.app", null)]
    [InlineData(null, "auth.staging.inferno.racing")]
    [InlineData(null, "run.app")]
    public async Task AnAnswerForAnotherOriginOrHostIsRefused(string? origin, string? relyingParty)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var token = await EnrolmentAsync();
        var opened = await site.PostAsync(MasterApi.EnrolBeginRoute, TokenBody(token));

        var finished = await site.PostAsync(
            MasterApi.EnrolFinishRoute,
            MasterSite.AnswerBody(opened.Ceremony, new SoftAuthenticator().Register(opened.Options, origin ?? MasterSite.Origin, relyingParty, flags: HardwareKey))
        );

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(finished));
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_credential"));
    }

    /// <summary>
    /// The second key, under a touch of the first: the approval asks for the operator's own keys,
    /// the registration leaves them out, and with two the home page shows the registry.
    /// </summary>
    [Fact]
    public async Task TheSecondKeyIsAddedUnderATouchOfTheFirstAndThenTheRegistryIsShown()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var site = new MasterSite(cluster);
        var first = new SoftAuthenticator();
        var session = await EnrolKeyAsync(site, await EnrolmentAsync(), first);

        var opened = await site.PostAsync(MasterApi.KeyBeginRoute, session: session);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        var allowed = Assert.Single(opened.Options.GetProperty("allowCredentials").EnumerateArray());
        Assert.Equal(Convert.ToBase64String(first.CredentialId).TrimEnd('=').Replace('+', '-').Replace('/', '_'), allowed.GetProperty("id").GetString());
        var approved = await site.PostAsync(MasterApi.KeyApproveRoute, MasterSite.AnswerBody(opened.Ceremony, first.Assert(opened.Options, MasterSite.Origin, 1)), session);
        Assert.Equal(HttpStatusCode.OK, approved.Status);
        Assert.Single(approved.Options.GetProperty("excludeCredentials").EnumerateArray());
        var second = new SoftAuthenticator();
        var added = await site.PostAsync(MasterApi.KeyFinishRoute, MasterSite.AnswerBody(approved.Ceremony, second.Register(approved.Options, MasterSite.Origin, flags: HardwareKey)), session);

        Assert.Equal((HttpStatusCode.OK, """{"place":2}"""), Said(added));
        var home = await site.PostAsync(MasterApi.HomeRoute, session: session);
        Assert.False(home.Json.GetProperty("secondKeyNeeded").GetBoolean());
        Assert.Equal([1, 2], home.Json.GetProperty("keys").EnumerateArray().Select(key => key.GetProperty("place").GetInt32()));
        Assert.Equal(["alpha"], home.Json.GetProperty("teams").EnumerateArray().Select(team => team.GetProperty("name").GetString()));

        // Either key signs in, and a counter that does not rise is refused.
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(site, second, 1)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(site, first, 2)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await SignInAsync(site, first, 2)));
    }

    /// <summary>Two sign-ins at once with one key's same counter: they take turns on the account, and the second finds the counter not risen.</summary>
    [Fact]
    public async Task TwoSignInsAtOnceWithOneCounterSignInOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var key = new SoftAuthenticator();
        await EnrolKeyAsync(site, await EnrolmentAsync(), key);
        var one = await site.PostAsync(MasterApi.SignInBeginRoute);
        var two = await site.PostAsync(MasterApi.SignInBeginRoute);

        var answers = await Task.WhenAll(
            site.PostAsync(MasterApi.SignInFinishRoute, MasterSite.AnswerBody(one.Ceremony, key.Assert(one.Options, MasterSite.Origin, 1))),
            site.PostAsync(MasterApi.SignInFinishRoute, MasterSite.AnswerBody(two.Ceremony, key.Assert(two.Options, MasterSite.Origin, 1)))
        );

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(answer => answer.Status).Order());
        Assert.Equal(2L, await CountAsync("select count(*) from operator.operator_session"));
        Assert.Equal(1L, await CountAsync("select sign_count from operator.operator_credential"));
    }

    /// <summary>A key of another operator's cannot approve a key, nor can a key that is not enrolled, nor a session of another's ceremony.</summary>
    [Fact]
    public async Task OnlyTheOperatorsOwnKeyApprovesAKeyInTheirOwnSession()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var ada = new SoftAuthenticator();
        var adaSession = await EnrolKeyAsync(site, await EnrolmentAsync("Ada Operator"), ada);
        var bea = new SoftAuthenticator();
        var beaSession = await EnrolKeyAsync(site, await EnrolmentAsync("Bea Operator"), bea);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await AddKeyAsync(site, adaSession, bea, 1, new SoftAuthenticator())));
        // A key made for this host but never enrolled: its registration was never sent.
        var stranger = new SoftAuthenticator();
        using (var unsent = JsonDocument.Parse(
            new JsonObject
            {
                ["challenge"] = "AAAA",
                ["rp"] = new JsonObject { ["id"] = Deployment.Staging.MasterRelyingPartyId },
                ["user"] = new JsonObject { ["id"] = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("D"))) },
            }.ToJsonString()
        ))
        {
            stranger.Register(unsent.RootElement, MasterSite.Origin, flags: HardwareKey);
        }

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await AddKeyAsync(site, adaSession, stranger, 1, new SoftAuthenticator())));

        // Ada's approval, answered in Bea's session.
        var opened = await site.PostAsync(MasterApi.KeyBeginRoute, session: adaSession);
        var crossed = await site.PostAsync(MasterApi.KeyApproveRoute, MasterSite.AnswerBody(opened.Ceremony, ada.Assert(opened.Options, MasterSite.Origin, 1)), beaSession);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(crossed));
        Assert.Equal(2L, await CountAsync("select count(*) from operator.operator_credential"));
    }

    [Fact]
    public async Task AFifthKeyIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var first = new SoftAuthenticator();
        var session = await EnrolKeyAsync(site, await EnrolmentAsync(), first);
        for (uint count = 1; count <= 3; count++)
        {
            Assert.Equal(HttpStatusCode.OK, (await AddKeyAsync(site, session, first, count, new SoftAuthenticator())).Status);
        }

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await AddKeyAsync(site, session, first, 4, new SoftAuthenticator())));
        Assert.Equal(4L, await CountAsync("select count(*) from operator.operator_credential"));
    }

    [Fact]
    public async Task ASyncedPasskeyIsNotAddedAsAFurtherKey()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var first = new SoftAuthenticator();
        var session = await EnrolKeyAsync(site, await EnrolmentAsync(), first);

        var added = await AddKeyAsync(site, session, first, 1, new SoftAuthenticator(), HardwareKey | SoftAuthenticator.BackupEligible);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(added));
        Assert.Equal(1L, await CountAsync("select count(*) from operator.operator_credential"));
    }

    /// <summary>A session ends ten minutes after it began, however it was used, and at sign-out.</summary>
    [Fact]
    public async Task ASessionEndsAfterTenMinutesAndAtSignOut()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var key = new SoftAuthenticator();
        var session = await EnrolKeyAsync(site, await EnrolmentAsync(), key);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.HomeRoute, session: session)).Status);

        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync("update operator.operator_session set created_at = created_at - interval '10 minutes', expires_at = expires_at - interval '10 minutes'", Cancel);
        }

        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute, session: session)));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.KeyBeginRoute, session: session)));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute)));

        var again = (await SignInAsync(site, key, 1)).Session!;
        var signedOut = await site.PostAsync(MasterApi.SignOutRoute, session: again);
        Assert.Equal((HttpStatusCode.OK, """{"signedOut":true}"""), Said(signedOut));
        Assert.Matches("^__Host-operator=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/; secure; samesite=strict; httponly$", Assert.Single(signedOut.Cookies));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute, session: again)));

        // Each session in the log with the Google identity IAP let through for it, by its subject, never the address.
        Assert.Equal(
            ["enrol/finish", "sign-in/finish"],
            site
                .Log.Lines.Where(line => line.StartsWith("Information: An operator signed in at ", StringComparison.Ordinal))
                .Where(line => line.EndsWith(", IAP's accounts.google.com:1234567890.", StringComparison.Ordinal))
                .Select(line => line.Split(' ')[6].TrimEnd(':'))
        );
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains(IapSigner.Operator, StringComparison.Ordinal));
    }

    /// <summary>
    /// Both keys lost: the command enrols the operator again only with replace, which removes the
    /// keys and ends the sessions in the same transaction; the new link enrols a new first key.
    /// </summary>
    [Fact]
    public async Task AnOperatorWithKeysIsEnrolledAgainOnlyToReplaceThem()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var lost = new SoftAuthenticator();
        var session = await EnrolKeyAsync(site, await EnrolmentAsync(), lost);

        var (exit, said) = await CommandAsync("Ada Operator", Convert.ToHexStringLower(World.MadeUp()));
        Assert.Equal(1, exit);
        Assert.StartsWith("master-enrol: refused: the operator Ada Operator has 1 key(s)", said, StringComparison.Ordinal);
        Assert.Equal(1L, await CountAsync("select count(*) from operator.operator_enrolment"));

        var token = await EnrolmentAsync(replace: true);
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_credential"));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), Said(await site.PostAsync(MasterApi.HomeRoute, session: session)));
        var opened = await site.PostAsync(MasterApi.SignInBeginRoute);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.SignInFinishRoute, MasterSite.AnswerBody(opened.Ceremony, lost.Assert(opened.Options, MasterSite.Origin, 5)))));
        await EnrolKeyAsync(site, token, new SoftAuthenticator());
        Assert.Equal(1L, await CountAsync("select count(*) from operator.operator_account"));
    }

    public static readonly TheoryData<string?, string?> NotTheMasterToolsPage = new()
    {
        { null, ApiRoutes.WriteHeaderValue },
        { "https://master-113795248249.asia-northeast1.run.app", ApiRoutes.WriteHeaderValue },
        { "https://auth.staging.inferno.racing", ApiRoutes.WriteHeaderValue },
        { "https://master-883572809751.asia-northeast1.run.app:443", ApiRoutes.WriteHeaderValue },
        { "https://master-883572809751-an.a.run.app", ApiRoutes.WriteHeaderValue },
        { "https://master-883572809751.asia-northeast1.run.app", null },
        { "https://master-883572809751.asia-northeast1.run.app", "0" },
    };

    /// <summary>Every route refuses a write that is not the master tool's own page's, before it reads the body or the session.</summary>
    [Theory]
    [MemberData(nameof(NotTheMasterToolsPage))]
    public async Task AWriteFromAnywhereButTheMasterToolsPageIsForbidden(string? origin, string? header)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var token = await EnrolmentAsync();

        foreach (var route in MasterApi.Routes)
        {
            var answer = await site.PostAsync(route, route == MasterApi.EnrolBeginRoute ? TokenBody(token) : "{}", origin: origin ?? "", header: header);
            Assert.Equal((HttpStatusCode.Forbidden, Forbidden), Said(answer));
            Assert.Empty(answer.Cookies);
        }

        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_ceremony"));
    }

    /// <summary>
    /// The command's replacement and a key being added, for one operator at once: the step holds the
    /// operator's account before the session it rests on, as the command holds it before the keys
    /// and sessions it changes, so the two take turns and neither is ended by the database (no
    /// 40P01). Both wait on the account, which the test holds, and go on once it lets go.
    /// </summary>
    [Fact]
    public async Task AReplacementAndAKeyAddedAtOnceTakeTurns()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster);
        var first = new SoftAuthenticator();
        var session = await EnrolKeyAsync(site, await EnrolmentAsync(), first);
        var opened = await site.PostAsync(MasterApi.KeyBeginRoute, session: session);
        var approved = await site.PostAsync(MasterApi.KeyApproveRoute, MasterSite.AnswerBody(opened.Ceremony, first.Assert(opened.Options, MasterSite.Origin, 1)), session);
        var credential = new SoftAuthenticator().Register(approved.Options, MasterSite.Origin, flags: HardwareKey);

        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        await using var holding = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync("select id from operator.operator_account for update", Cancel);
        var adding = site.PostAsync(MasterApi.KeyFinishRoute, MasterSite.AnswerBody(approved.Ceremony, credential), session);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        var replacing = CommandAsync("Ada Operator", Convert.ToHexStringLower(World.MadeUp()), MasterEnrolCommand.Replace);
        await RecoveryLockTests.WaitingAsync(cluster, 2);
        await holding.RollbackAsync(Cancel);

        var added = await adding;
        var (exit, said) = await replacing;

        Assert.Equal(0, exit);
        Assert.DoesNotContain("40P01", said, StringComparison.Ordinal);
        Assert.Contains(added.Status, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized });
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains("40P01", StringComparison.Ordinal));
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_credential"));
        Assert.Equal(0L, await CountAsync("select count(*) from operator.operator_session where ended_at is null"));
    }

    private static (HttpStatusCode, string) Said(MasterAnswer answer) => (answer.Status, answer.Body);

    /// <summary>
    /// Of an operator's account the master tool's role may write one column, removed_at: the
    /// update right a row lock asks for (a step holds the account first), which could shut an
    /// operator out and never let one in. Every other column, and a delete, is refused.
    /// </summary>
    [Fact]
    public async Task OfAnAccountTheToolMayWriteItsRemovalAlone()
    {
        string[] statements =
        [
            "update operator.operator_account set name = 'Someone else'",
            "update operator.operator_account set id = uuidv7()",
            "update operator.operator_account set created_at = now() - interval '1 day'",
            "delete from operator.operator_account",
        ];

        await World.DeployAsync(cluster, Cancel);
        await EnrolmentAsync();
        await using var master = cluster.As(TestCluster.Logins.Master, errorDetail: true);
        await using var connection = await master.OpenConnectionAsync(Cancel);

        await using (var held = await connection.BeginTransactionAsync(Cancel))
        {
            await connection.RunAsync($"set local role {Roles.Master}", Cancel);
            await connection.RunAsync("select id from operator.operator_account for update", Cancel);
            await connection.RunAsync("update operator.operator_account set removed_at = removed_at", Cancel);
            await held.RollbackAsync(Cancel);
        }

        await Assert.AllAsync(statements, async statement =>
        {
            await using var refused = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync($"set local role {Roles.Master}", Cancel);
            var failed = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => connection.RunAsync(statement, Cancel));
            Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, failed.SqlState);
        });
    }
}

/// <summary>The master-enrol command refuses bad arguments before opening the database.</summary>
public sealed class MasterEnrolValidationTests
{
    [Theory]
    [InlineData(new string[0], 2)]
    [InlineData(new[] { "Ada Operator" }, 2)]
    [InlineData(new[] { "Ada Operator", "00", "replace", "x" }, 2)]
    [InlineData(new[] { "Ada Operator", "not hex" }, 1)]
    [InlineData(new[] { "Ada Operator", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }, 1)]
    [InlineData(new[] { "ada@example.com", "0000000000000000000000000000000000000000000000000000000000000000" }, 1)]
    [InlineData(new[] { " Ada", "0000000000000000000000000000000000000000000000000000000000000000" }, 1)]
    [InlineData(new[] { "", "0000000000000000000000000000000000000000000000000000000000000000" }, 1)]
    [InlineData(new[] { "Ada Operator", "0000000000000000000000000000000000000000000000000000000000000000", "Replace" }, 2)]
    public async Task TheCommandRefusesInvalidArgumentsBeforeTheDatabase(string[] arguments, int code)
    {
        using var output = new StringWriter();
        var exit = await MasterEnrolCommand.RunAsync(
            arguments,
            () => throw new InvalidOperationException("master-enrol opened its database before rejecting the input."),
            output,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(code, exit);
        Assert.DoesNotContain("example.com", output.ToString(), StringComparison.Ordinal);
    }
}
