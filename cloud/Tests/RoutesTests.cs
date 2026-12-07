using System.Net;
using System.Text.Json;
using InfernoCloud.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

/// <summary>The server's whole surface (#449 A1): two routes and nothing else.</summary>
public sealed class RoutesTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> factory;

    public RoutesTests(WebApplicationFactory<Program> factory) => this.factory = factory;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HealthAnswersThatItIsUp()
    {
        using var response = await factory.CreateClient().GetAsync("/health", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancel));
        Assert.Equal("ok", body.RootElement.GetProperty("status").GetString());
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

    [Fact]
    public void TheCommitIsCompiledIn()
    {
        // The test build is given no commit; an image build is given one (`-p:InfernoCommit=`).
        Assert.Equal("dev", BuildInfo.Commit);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/version")]
    public async Task AnswersAreNotCached(string path)
    {
        using var response = await factory.CreateClient().GetAsync(path, Cancel);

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
