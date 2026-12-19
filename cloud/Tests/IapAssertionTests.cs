using System.Net;
using System.Security.Cryptography;
using InfernoCloud.Master;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

/// <summary>
/// The check of IAP's assertion (#434 B9; slice 8, piece B2), on its own: what it takes, and each
/// thing it refuses, as Google's page on signed headers lists them.
/// </summary>
public sealed class IapAssertionTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly IapSigner Iap = IapSigner.Shared;
    private static readonly string Audience = Deployment.Staging.MasterIapAudience!;

    private static Task<(IapCaller? Caller, string Why)> Verify(string? token) =>
        IapAssertion.VerifyAsync(token, Audience, DateTimeOffset.UtcNow, Iap.Keys, Cancel);

    [Fact]
    public async Task AnAssertionOfIapsForThisServiceGivesItsCaller()
    {
        var (caller, _) = await Verify(Iap.Assertion());

        Assert.Equal(new IapCaller(IapSigner.Operator, "accounts.google.com:1234567890"), caller);
        Assert.False(caller!.IsServiceAccount);
    }

    [Fact]
    public async Task ThePipelinesIsAServiceAccounts()
    {
        var (caller, _) = await Verify(Iap.Assertion(email: IapSigner.Pipeline));

        Assert.True(caller!.IsServiceAccount);
    }

    /// <summary>Thirty seconds of skew either way, as the page allows.</summary>
    [Fact]
    public async Task ThirtySecondsOfSkewAreAllowed()
    {
        Assert.NotNull((await Verify(Iap.Assertion(issued: DateTimeOffset.UtcNow.AddMinutes(-10).AddSeconds(-20)))).Caller);
        Assert.NotNull((await Verify(Iap.Assertion(issued: DateTimeOffset.UtcNow.AddSeconds(20)))).Caller);
    }

    public static readonly TheoryData<string, string> Refused = new()
    {
        { "missing", "no assertion" },
        { "empty", "no assertion" },
        { "two parts", "not a signed JWT" },
        { "not base64url", "not a signed JWT" },
        { "no signature", "not a signed JWT" },
        { "alg none", "not signed with ES256" },
        { "alg HS256", "not signed with ES256" },
        { "an unknown key", "a key that is not IAP's" },
        { "forged: another key under IAP's id", "a signature that is not the key's" },
        { "a DER signature", "a signature that is not the key's" },
        { "another issuer", "not issued by IAP" },
        { "production's audience", "another audience's" },
        { "a load balancer's audience", "another audience's" },
        { "expired", "expired" },
        { "issued later than now", "issued later than now" },
        { "an hour long", "longer than IAP's assertions last" },
        { "no address", "no identity" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task EachThingThePageListsIsRefused(string what, string why)
    {
        var token = what switch
        {
            "missing" => null,
            "empty" => "",
            "two parts" => string.Join('.', Iap.Assertion().Split('.')[..2]),
            "not base64url" => "a+b.c/d.e=f",
            "no signature" => string.Join('.', Iap.Assertion().Split('.')[..2]) + ".",
            "alg none" => Iap.Assertion(algorithm: "none"),
            "alg HS256" => Iap.Assertion(algorithm: "HS256"),
            "an unknown key" => Iap.Assertion(kid: "another-key"),
            "forged: another key under IAP's id" => Iap.Assertion(signedBy: new IapSigner()),
            "a DER signature" => Iap.Assertion(derSignature: true),
            "another issuer" => Iap.Assertion(issuer: "https://accounts.google.com"),
            "production's audience" => Iap.Assertion(audience: Deployment.Production.MasterIapAudience),
            "a load balancer's audience" => Iap.Assertion(audience: "/projects/883572809751/global/backendServices/1234"),
            "expired" => Iap.Assertion(issued: DateTimeOffset.UtcNow.AddMinutes(-11)),
            "issued later than now" => Iap.Assertion(issued: DateTimeOffset.UtcNow.AddMinutes(2)),
            "an hour long" => Iap.Assertion(lasts: TimeSpan.FromHours(1)),
            "no address" => Iap.Assertion(email: null),
            _ => throw new ArgumentException(what, nameof(what)),
        };

        var (caller, said) = await Verify(token);

        Assert.Null(caller);
        Assert.Equal(why, said);
    }

    /// <summary>A key set in Google's JWK form: its P-256 keys, by id, and nothing of another kind.</summary>
    [Fact]
    public async Task TheKeySetIsReadAsGooglePublishesIt()
    {
        var keys = IapKeySet.Parse(Iap.Jwk().Replace("[", """[{"kty":"RSA","kid":"rsa","n":"AQAB","e":"AQAB"},""", StringComparison.Ordinal));

        Assert.Equal([IapSigner.Kid], keys.Keys);
        var (caller, _) = await IapAssertion.VerifyAsync(Iap.Assertion(), Audience, DateTimeOffset.UtcNow, new FixedIapKeys(keys), Cancel);
        Assert.NotNull(caller);
    }

    /// <summary>A document that is not a JWK set, whatever its JSON, has no key; it does not throw.</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("\"keys\"")]
    [InlineData("null")]
    [InlineData("""{"keys":{}}""")]
    [InlineData("""{"keys":[1,"a",null]}""")]
    public void ADocumentThatIsNotAKeySetHasNoKey(string json) => Assert.Empty(IapKeySet.Parse(json));

    /// <summary>
    /// A fetch that gives no key (an empty set, JSON that is not a set, not JSON) fails as the
    /// request's failure (503) and leaves the set kept in place for the ids it has.
    /// </summary>
    [Theory]
    [InlineData("""{"keys":[]}""")]
    [InlineData("[]")]
    [InlineData("not JSON")]
    public async Task AFetchWithNoKeyDoesNotReplaceTheSetKept(string set)
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var published = new Published(Iap.Jwk());
        var keys = new GoogleIapKeys(new HttpClient(published), clock);
        Assert.NotNull(await keys.KeyAsync(IapSigner.Kid, Cancel));

        clock.Advance(TimeSpan.FromMinutes(1));
        published.Set = set;
        await Assert.ThrowsAsync<HttpRequestException>(async () => await keys.KeyAsync("turned-over", Cancel));
        Assert.Equal(2, published.Asked.Count);
        Assert.NotNull(await keys.KeyAsync(IapSigner.Kid, Cancel));
    }

    /// <summary>
    /// Google's keys are fetched when first asked for, kept an hour, and fetched again for an id the
    /// set has not got no more than once a minute; a failed fetch is the request's failure.
    /// </summary>
    [Fact]
    public async Task GooglesKeysAreFetchedOnceAndAgainForAKeyTheyHaveNot()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var published = new Published(Iap.Jwk());
        var keys = new GoogleIapKeys(new HttpClient(published), clock);

        Assert.NotNull(await keys.KeyAsync(IapSigner.Kid, Cancel));
        Assert.NotNull(await keys.KeyAsync(IapSigner.Kid, Cancel));
        Assert.Equal([GoogleIapKeys.Address], published.Asked);

        Assert.Null(await keys.KeyAsync("turned-over", Cancel));
        Assert.Single(published.Asked);
        clock.Advance(TimeSpan.FromMinutes(1));
        published.Set = Iap.Jwk("turned-over");
        Assert.NotNull(await keys.KeyAsync("turned-over", Cancel));
        Assert.Equal(2, published.Asked.Count);

        clock.Advance(TimeSpan.FromHours(1));
        published.Failing = true;
        await Assert.ThrowsAsync<HttpRequestException>(async () => await keys.KeyAsync("turned-over", Cancel));
        Assert.Equal(3, published.Asked.Count);

        // Failed, Google is not asked again for a minute, and the stale set is not used meanwhile.
        published.Failing = false;
        clock.Advance(TimeSpan.FromSeconds(59));
        await Assert.ThrowsAsync<HttpRequestException>(async () => await keys.KeyAsync("turned-over", Cancel));
        await Assert.ThrowsAsync<HttpRequestException>(async () => await keys.KeyAsync(IapSigner.Kid, Cancel));
        Assert.Equal(3, published.Asked.Count);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(await keys.KeyAsync("turned-over", Cancel));
        Assert.Equal(4, published.Asked.Count);
    }

    /// <summary>Google not answering within the client's timeout is a failure to fetch (503), not an error of the service's (500).</summary>
    [Fact]
    public async Task GoogleNotAnsweringInTimeIsAFailureToFetch()
    {
        var published = new Published(Iap.Jwk()) { Hanging = true };
        var keys = new GoogleIapKeys(new HttpClient(published) { Timeout = TimeSpan.FromMilliseconds(100) }, new ManualClock(DateTimeOffset.UtcNow));

        var failed = await Assert.ThrowsAsync<HttpRequestException>(async () => await keys.KeyAsync(IapSigner.Kid, Cancel));
        Assert.IsType<TaskCanceledException>(failed.InnerException);
    }

    private sealed class Published(string set) : HttpMessageHandler
    {
        public string Set { get; set; } = set;

        public bool Failing { get; set; }

        /// <summary>Never answers: the request waits until it is cancelled.</summary>
        public bool Hanging { get; set; }

        public List<string> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.ToString());
            if (Hanging)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Failing ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Set) };
        }
    }
}

/// <summary>
/// The master tool told staging takes no request without IAP's assertion (#434 B9; slice 8, piece
/// B2): not its page, not its API, not the pipeline's two routes; and a service account's (the
/// pipeline's) reaches those two alone.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class IapAssertionSiteTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, string Body, bool NoStore)> AskAsync(MasterSite site, HttpMethod method, string path, string? assertion = null, bool around = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Post)
        {
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation("Origin", MasterSite.Origin);
            request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, ApiRoutes.WriteHeaderValue);
        }

        if (assertion is not null)
        {
            request.Headers.TryAddWithoutValidation(IapAssertion.Header, assertion);
        }

        request.Options.Set(ThroughIap.Around, around);
        using var response = await site.Client.SendAsync(request, Cancel);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancel), response.Headers.CacheControl?.NoStore == true);
    }

    public static readonly TheoryData<string, string> Everything = new()
    {
        { "GET", "/" },
        { "GET", "/master.js" },
        { "GET", "/health" },
        { "GET", "/version" },
        { "POST", ApiRoutes.PagesPrefix + MasterApi.SignInBeginRoute },
        { "GET", "/nowhere" },
    };

    [Theory]
    [MemberData(nameof(Everything))]
    public async Task ARequestThatCameRoundIapIsAnsweredNothing(string method, string path)
    {
        await using var site = new MasterSite(cluster);

        var (status, body, noStore) = await AskAsync(site, new HttpMethod(method), path, around: true);

        Assert.Equal((HttpStatusCode.Forbidden, "", true), (status, body, noStore));
        Assert.Contains(site.Log.Lines, line => line.Contains("A request without IAP's assertion was refused: no assertion.", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Everything))]
    public async Task AForgedAssertionOrAnotherServicesIsRefused(string method, string path)
    {
        await using var site = new MasterSite(cluster);

        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(site, new HttpMethod(method), path, new IapSigner().Assertion())).Status);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await AskAsync(site, new HttpMethod(method), path, IapSigner.Shared.Assertion(audience: Deployment.Production.MasterIapAudience))).Status
        );
    }

    [Fact]
    public async Task ThePipelinesAssertionReachesHealthAndVersionAlone()
    {
        await using var site = new MasterSite(cluster);
        var pipeline = IapSigner.Shared.Assertion(email: IapSigner.Pipeline);

        Assert.Equal(HttpStatusCode.OK, (await AskAsync(site, HttpMethod.Get, "/health", pipeline)).Status);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(site, HttpMethod.Get, "/version", pipeline)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(site, HttpMethod.Get, "/", pipeline)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(site, HttpMethod.Post, ApiRoutes.PagesPrefix + MasterApi.SignInBeginRoute, pipeline)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await AskAsync(site, HttpMethod.Post, "/health", pipeline)).Status);
        Assert.Contains(site.Log.Lines, line => line.Contains("A service account's request was refused", StringComparison.Ordinal));
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains(IapSigner.Pipeline, StringComparison.Ordinal));
    }

    [Fact]
    public async Task APersonsAssertionReachesThePageAndTheApi()
    {
        await using var site = new MasterSite(cluster);

        Assert.Equal(HttpStatusCode.OK, (await AskAsync(site, HttpMethod.Get, "/")).Status);
        Assert.Equal(HttpStatusCode.OK, (await AskAsync(site, HttpMethod.Post, ApiRoutes.PagesPrefix + MasterApi.SignInBeginRoute)).Status);
    }
}
