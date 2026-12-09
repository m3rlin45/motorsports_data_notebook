using System.Net;
using System.Text.Json;
using InfernoCloud.Server;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

/// <summary>The web server's whole surface (#449 A1): the pipeline's two routes and nothing else.</summary>
public sealed class WebServerRoutesTests(WebApplicationFactory<WebServer> factory)
    : PipelineRoutesTests<WebServer>(factory)
{
    protected override string Service => "server";
}

/// <summary>The sign-in service's whole surface so far: the same two routes and nothing else.</summary>
public sealed class SignInServiceRoutesTests(WebApplicationFactory<SignInService> factory)
    : PipelineRoutesTests<SignInService>(factory)
{
    protected override string Service => "signin";
}

/// <summary>
/// What a run asks of every service of the image before it gives it traffic (#449 A2; #434 B10),
/// held here for a service that has those two routes and nothing else.
/// </summary>
/// <typeparam name="TService">The class that holds the service's entry point.</typeparam>
public abstract class PipelineRoutesTests<TService> : IClassFixture<WebApplicationFactory<TService>>
    where TService : class
{
    private readonly WebApplicationFactory<TService> factory;

    protected PipelineRoutesTests(WebApplicationFactory<TService> factory) => this.factory = factory;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The service's name in the deploy steps (<c>command_of</c> in lib.sh).</summary>
    protected abstract string Service { get; }

    [Fact]
    public async Task HealthAnswersThatItIsUpAndWhichServiceItIs()
    {
        using var response = await factory.CreateClient().GetAsync("/health", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        // The deploy's check compares the whole answer, as it is written here.
        Assert.Equal(
            $$"""{"status":"ok","service":"{{Service}}"}""",
            await response.Content.ReadAsStringAsync(Cancel)
        );
    }

    [Fact]
    public async Task VersionAnswersTheCommitItWasBuiltFrom()
    {
        using var response = await factory.CreateClient().GetAsync("/version", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancel));
        Assert.Equal(BuildInfo.Commit, body.RootElement.GetProperty("commit").GetString());
        // The deploy's check reads this property by name and expects nothing beside it.
        Assert.Single(body.RootElement.EnumerateObject());
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/version")]
    [InlineData("/no-such-path")]
    public async Task AnswersAreNotCached(string path)
    {
        using var response = await factory.CreateClient().GetAsync(path, Cancel);

        // An error too: Hosting's edge has kept a 404 for hours (#449).
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/healthz")]
    [InlineData("/health/x")]
    [InlineData("/version/1")]
    [InlineData("/api")]
    public async Task EveryOtherPathIsNotFound(string path)
    {
        using var response = await factory.CreateClient().GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/version")]
    public async Task OnlyGetIsAnswered(string path)
    {
        using var response = await factory.CreateClient().PostAsync(path, content: null, Cancel);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public void TheRoutesAreTheTwoAndNoneEndsInZ()
    {
        var routes = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .Order()
            .ToArray();

        Assert.Equal(["/health", "/version"], routes);
        // Cloud Run reserves some paths that end in "z" and recommends avoiding all of them.
        Assert.DoesNotContain(routes, route => route!.EndsWith('z'));
    }
}

/// <summary>What the image is built from, which every service of it answers.</summary>
public sealed class BuildInfoTests
{
    [Fact]
    public void TheCommitIsCompiledIn()
    {
        // The test build is given no commit; an image build is given one (`-p:InfernoCommit=`).
        Assert.Equal("dev", BuildInfo.Commit);
    }
}
