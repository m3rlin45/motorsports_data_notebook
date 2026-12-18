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

/// <summary>
/// The master tool's whole surface today (#434 B9; slice 8, piece B1): the pipeline's two routes
/// and its own page, which it serves itself under the sign-in host's headers, and nothing else.
/// </summary>
public sealed class MasterServiceTests(WebApplicationFactory<MasterService> factory) : IClassFixture<WebApplicationFactory<MasterService>>
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The pages as they are in the repository, laid out beside the tests as in cloud/.</summary>
    private static string PageFile(string name) => Path.Combine(AppContext.BaseDirectory, "cloud", "Master", "pages", name);

    [Fact]
    public async Task HealthAnswersThatItIsUpAndThatItIsTheMasterTool()
    {
        using var response = await factory.CreateClient().GetAsync("/health", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // The deploy's check compares the whole answer; the master tool has no database yet.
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
    public void TheRoutesAreThePipelinesAndThePagesAndNoneEndsInZ()
    {
        var routes = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["/", "/health", "/master.css", "/master.js", "/version"], routes);
        Assert.DoesNotContain(routes, route => route!.EndsWith('z'));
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

    /// <summary>The policy is the sign-in host's, word for word, as Hosting gives it there.</summary>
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

    /// <summary>The check on the page says what it does not do, and its script and style are the service's own.</summary>
    [Fact]
    public async Task ThePageSaysItSendsNothingAndAsksTheKeyToKeepNothing()
    {
        var page = await File.ReadAllTextAsync(PageFile("index.html"), Cancel);

        Assert.Contains("The check sends nothing, and asks the key not to keep what it makes.", page, StringComparison.Ordinal);
        Assert.Contains("one left over is registered nowhere and opens nothing.", page, StringComparison.Ordinal);
        Assert.Contains("<script src=\"/master.js\"></script>", page, StringComparison.Ordinal);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/master.css\" />", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", page, StringComparison.Ordinal);
        Assert.DoesNotContain("style=", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/index.html")]
    [InlineData("/index")]
    [InlineData("/pages/index.html")]
    [InlineData("/pages/master.js")]
    [InlineData("/master")]
    [InlineData("/health/x")]
    [InlineData("/api")]
    [InlineData("/enrol")]
    public async Task EveryOtherPathIsNotFoundAndNotKept(string path)
    {
        using var response = await factory.CreateClient().GetAsync(path, Cancel);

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

    /// <summary>Told its environment, as the deploy tells it, the service answers exactly as told nothing.</summary>
    [Fact]
    public async Task InStagingItAnswersExactlyAsToldNothing()
    {
        await using var staging = new WebApplicationFactory<MasterService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services => services.AddSingleton(Deployment.Staging))
        );

        foreach (var path in new[] { "/", "/master.js", "/master.css", "/health", "/version", "/no-such-path" })
        {
            Assert.Equal(await Answer(factory, path), await Answer(staging, path));
        }
    }

    [Fact]
    public void ItHasNoKeyRing()
    {
        var provider = factory.Services.GetRequiredService<IDataProtectionProvider>();

        Assert.IsType<NoKeyRing>(provider);
    }

    /// <summary>The status, every header but the date, and the body.</summary>
    private static async Task<string> Answer(WebApplicationFactory<MasterService> hosted, string path)
    {
        using var response = await hosted.CreateClient().GetAsync(path, Cancel);
        var headers = response
            .Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .Order(StringComparer.Ordinal);
        return $"{(int)response.StatusCode}\n{string.Join("\n", headers)}\n{await response.Content.ReadAsStringAsync(Cancel)}";
    }
}
