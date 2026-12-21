using System.Net;
using System.Text.Json;
using InfernoCloud.Server;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

public sealed class WebServerRoutesTests(WebApplicationFactory<WebServer> factory)
    : PipelineRoutesTests<WebServer>(factory)
{
    protected override string Service => "server";
}

public sealed class SignInServiceRoutesTests(WebApplicationFactory<SignInService> factory)
    : PipelineRoutesTests<SignInService>(factory)
{
    protected override string Service => "signin";
}

public abstract class PipelineRoutesTests<TService> : IClassFixture<WebApplicationFactory<TService>>
    where TService : class
{
    private readonly WebApplicationFactory<TService> factory;

    protected PipelineRoutesTests(WebApplicationFactory<TService> factory) => this.factory = factory;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    protected abstract string Service { get; }

    [Fact]
    public async Task HealthAnswersThatItIsUpAndWhichServiceItIs()
    {
        using var response = await factory.CreateClient().GetAsync("/health", Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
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
        Assert.Single(body.RootElement.EnumerateObject());
    }

    [Theory]
    [InlineData("/health", HttpStatusCode.OK)]
    [InlineData("/version", HttpStatusCode.OK)]
    [InlineData("/no-such-path", HttpStatusCode.NotFound)]
    public async Task AnswersAreNotCached(string path, HttpStatusCode status)
    {
        using var response = await factory.CreateClient().GetAsync(path, Cancel);

        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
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
    }
}
