using System.Net;
using System.Text.Json;
using InfernoCloud.Master;
using InfernoCloud.Service;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

public sealed class MasterServiceTests(WebApplicationFactory<MasterService> factory) : IClassFixture<WebApplicationFactory<MasterService>>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string PageFile(string name) => Path.Combine(AppContext.BaseDirectory, "cloud", "Master", "pages", name);

    [Fact]
    public async Task HealthAnswersThatItIsUpAndThatItIsTheMasterTool()
    {
        using var response = await factory.CreateClient().GetAsync("/health", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"ok","service":"master"}""", await response.Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task VersionAnswersTheCommitItWasBuiltFrom()
    {
        using var response = await factory.CreateClient().GetAsync("/version", Cancel);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancel));
        Assert.Equal(BuildInfo.Commit, body.RootElement.GetProperty("commit").GetString());
        Assert.Single(body.RootElement.EnumerateObject());
    }

    [Fact]
    public void TheRoutesAreThePipelinesAndThePages()
    {
        var routes = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["/", "/health", "/master.css", "/master.js", "/version"], routes);
    }

    [Theory]
    [InlineData("/", "index.html", "text/html")]
    [InlineData("/master.js", "master.js", "text/javascript")]
    [InlineData("/master.css", "master.css", "text/css")]
    public async Task EachPageIsItsFileUnderTheSignInHostsHeaders(string path, string name, string type)
    {
        using var response = await factory.CreateClient().GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(await File.ReadAllBytesAsync(PageFile(name), Cancel), await response.Content.ReadAsByteArrayAsync(Cancel));
        Assert.Equal(MasterPages.ContentPolicy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task ThePolicyIsTheSignInHostsOwn()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "cloud", "firebase.json");
        using var hosting = JsonDocument.Parse(await File.ReadAllBytesAsync(path, Cancel));
        var signIn = hosting.RootElement.GetProperty("hosting").EnumerateArray().Single(site => site.GetProperty("target").GetString() == "signin");
        var policy = signIn
            .GetProperty("headers")
            .EnumerateArray()
            .SelectMany(rule => rule.GetProperty("headers").EnumerateArray())
            .Single(header => header.GetProperty("key").GetString() == "Content-Security-Policy")
            .GetProperty("value")
            .GetString();

        Assert.Equal(MasterPages.ContentPolicy, policy);
    }

    [Fact]
    public async Task ThePageHasEveryElementItsScriptNamesAndNoScriptOrStyleOfItsOwn()
    {
        var page = await File.ReadAllTextAsync(PageFile("index.html"), Cancel);
        var script = await File.ReadAllTextAsync(PageFile("master.js"), Cancel);

        var named = System.Text.RegularExpressions.Regex.Matches(script, "getElementById\\(\"([a-z-]+)\"\\)").Select(match => match.Groups[1].Value).Distinct().ToList();
        Assert.Contains("said", named);
        Assert.All(named, id => Assert.Contains($"id=\"{id}\"", page, StringComparison.Ordinal));
        Assert.Contains("<script src=\"/master.js\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/master.css\" />", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("style=", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnknownPathIsNotFoundAndNotKept()
    {
        using var response = await factory.CreateClient().GetAsync("/no-such-path", Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/master.js")]
    [InlineData("/health")]
    public async Task OnlyGetIsAnswered(string path)
    {
        using var response = await factory.CreateClient().PostAsync(path, content: null, Cancel);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task InStagingItAnswersThroughIapExactlyAsToldNothing()
    {
        await using var staging = new WebApplicationFactory<MasterService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(Deployment.Staging);
                services.AddSingleton(IapSigner.Shared.Keys);
            })
        );
        using var told = factory.CreateClient();
        using var throughIap = staging.CreateDefaultClient(new ThroughIap(IapSigner.Shared));

        foreach (var path in new[] { "/", "/master.js", "/master.css", "/health", "/version", "/no-such-path" })
        {
            Assert.Equal(await Answer(told, path), await Answer(throughIap, path));
        }
    }

    public static TheoryData<Deployment> Environments => [Deployment.Staging, Deployment.Production];

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task ThePageOnAnotherRunAppAddressForwardsToTheConsolesOwnWithoutALoop(Deployment deployment)
    {
        const string other = "https://master-abc123-an.a.run.app";
        await using var hosted = new WebApplicationFactory<MasterService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton(deployment);
                services.AddSingleton(IapSigner.Shared.Keys);
            })
        );
        using var client = hosted.CreateDefaultClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{other}/", Cancel)).StatusCode);
        client.DefaultRequestHeaders.Add(IapAssertion.Header, IapSigner.Shared.Assertion(audience: deployment.MasterIapAudience));

        foreach (var query in new[] { "", "?next=https://example.com" })
        {
            using var forwarded = await client.GetAsync($"{other}/{query}", Cancel);
            Assert.Equal(HttpStatusCode.Redirect, forwarded.StatusCode);
            Assert.Equal($"{deployment.MasterOrigin}/?forwarded", forwarded.Headers.Location?.OriginalString);
            Assert.True(forwarded.Headers.CacheControl?.NoStore);
        }

        // The last is what the service would be asked if every request reached it with the other address's Host.
        foreach (var address in new[] { $"{deployment.MasterOrigin}/", $"{deployment.MasterOrigin}/?forwarded", $"{other}/?forwarded" })
        {
            using var page = await client.GetAsync(address, Cancel);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal(await File.ReadAllBytesAsync(PageFile("index.html"), Cancel), await page.Content.ReadAsByteArrayAsync(Cancel));
        }

        // The deploy asks these on the new revision's own run.app address.
        foreach (var path in new[] { "/health", "/version" })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(other + path, Cancel)).StatusCode);
        }
    }

    [Fact]
    public void ItHasNoKeyRing()
    {
        var provider = factory.Services.GetRequiredService<IDataProtectionProvider>();

        Assert.IsType<NoKeyRing>(provider);
    }

    private static async Task<string> Answer(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Cancel);
        var headers = response
            .Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .Order(StringComparer.Ordinal);
        return $"{(int)response.StatusCode}\n{string.Join("\n", headers)}\n{await response.Content.ReadAsStringAsync(Cancel)}";
    }
}
