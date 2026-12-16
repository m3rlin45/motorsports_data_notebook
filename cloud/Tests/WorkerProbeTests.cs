using System.Net;
using InfernoCloud.Data;
using InfernoCloud.Server;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

/// <summary>
/// TEMPORARY (worker probe): the web server's probe of what Hosting does with a service's own
/// <c>Service-Worker-Allowed</c> and with each 2xx (<see cref="WorkerProbe"/>). In staging with its
/// database alone, its one route; nowhere else.
/// </summary>
public sealed class WorkerProbeTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>
    /// The web server told the environment and, unless not, a database it never reaches: the probe
    /// is mapped beside the web API, and reads nothing of it.
    /// </summary>
    private static WebApplicationFactory<WebServer> Told(Deployment? deployment, bool database = true) =>
        new WebApplicationFactory<WebServer>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                if (deployment is not null)
                {
                    services.AddSingleton(deployment);
                }

                if (database)
                {
                    services.AddSingleton(MainDatabase.Open(new DatabaseSettings("127.0.0.1", TestCluster.Database, TestCluster.Logins.Server, 1)));
                }
            })
        );

    /// <summary>Its routes but the pipeline's two and the web API's, which carry the pages' mark.</summary>
    private static string[] RoutesOf(WebApplicationFactory<WebServer> factory) =>
        [
            .. factory
                .Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>()
                .Where(endpoint => endpoint.Metadata.GetMetadata<ApiRoutes.PageChecked>() is null)
                .Select(endpoint => endpoint.RoutePattern.RawText!)
                .Where(route => route != "/health" && route != "/version"),
        ];

    /// <summary>
    /// In staging, each status of the list as its path names it: the fixed text as plain text, the
    /// service's own <c>Service-Worker-Allowed</c>, no cookie, kept by no cache; a 206 with the
    /// range it is.
    /// </summary>
    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(203)]
    [InlineData(206)]
    public async Task InStagingItAnswersTheStatusItsPathNames(int status)
    {
        await using var factory = Told(Deployment.Staging);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        using var response = await client.GetAsync($"/worker-probe/{status}", Cancel);

        Assert.Equal(
            (status, "text/plain", WorkerProbe.Text, WorkerProbe.ServiceSays, true, false),
            (
                (int)response.StatusCode,
                response.Content.Headers.ContentType?.MediaType,
                await response.Content.ReadAsStringAsync(Cancel),
                string.Join(" | ", response.Headers.GetValues("Service-Worker-Allowed")),
                response.Headers.CacheControl?.NoStore ?? false,
                response.Headers.Contains("Set-Cookie")
            )
        );
        Assert.Equal(status == 206 ? $"bytes 0-{WorkerProbe.Text.Length - 1}/{WorkerProbe.Text.Length}" : null, response.Content.Headers.ContentRange?.ToString());
    }

    /// <summary>In staging, any other status, or one written otherwise, is not found; and it answers a GET alone.</summary>
    [Theory]
    [InlineData("/worker-probe/204")]
    [InlineData("/worker-probe/202")]
    [InlineData("/worker-probe/404")]
    [InlineData("/worker-probe/0200")]
    [InlineData("/worker-probe/+200")]
    [InlineData("/worker-probe/x")]
    [InlineData("/worker-probe")]
    [InlineData("/worker-probe/200/x")]
    public async Task InStagingNothingElseIsAnswered(string path)
    {
        await using var factory = Told(Deployment.Staging);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(response.Headers.Contains("Service-Worker-Allowed"));
        using var posted = await client.PostAsync("/worker-probe/200", content: null, Cancel);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, posted.StatusCode);
    }

    /// <summary>
    /// Staging with its database has the one route beside the web API's and no second; staging told
    /// no database, production, a service told no environment and a desk have none, and its path is
    /// a 404 there.
    /// </summary>
    [Fact]
    public async Task OnlyStagingWithItsDatabaseHasItsOneRoute()
    {
        await using (var staging = Told(Deployment.Staging))
        {
            // Its pattern written out, so that a changed route fails here.
            Assert.Equal(["/worker-probe/{status}"], RoutesOf(staging));
        }

        (Deployment?, bool)[] others =
        [
            (Deployment.Staging, false),
            (Deployment.Production, true),
            (null, true),
#if DEBUG
            (Deployment.Local, true),
#endif
        ];
        foreach (var (deployment, database) in others)
        {
            await using var factory = Told(deployment, database);
            Assert.Empty(RoutesOf(factory));
            using var response = await factory.CreateClient().GetAsync("/worker-probe/200", Cancel);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }
}
