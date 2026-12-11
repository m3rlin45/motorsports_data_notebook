using System.Collections.Concurrent;
using System.Net;
using InfernoCloud.Server;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace InfernoCloud.Tests;

/// <summary>
/// The environment a revision is told it runs in, and the addresses compiled in under its name
/// (#434, slice 4). The name is read through a function here: the variable itself is not set in a
/// test, since every service hosted by a test running beside it would read it at start.
/// </summary>
public sealed class DeploymentTests
{
    private static Func<string, string?> Told(string? name) =>
        variable => variable == Deployment.Variable ? name : null;

    /// <summary>Production runs the image told nothing until its switch is on.</summary>
    [Fact]
    public void WithNoNameToldThereIsNone() => Assert.Null(Deployment.From(Told(null)));

    [Fact]
    public void StagingIsStagingsAddresses() =>
        Assert.Equal(
            new Deployment("https://staging.inferno.racing", "https://auth.staging.inferno.racing", "auth.staging.inferno.racing"),
            Deployment.From(Told("staging"))
        );

    [Fact]
    public void ProductionIsProductionsAddresses() =>
        Assert.Equal(
            new Deployment("https://inferno.racing", "https://auth.inferno.racing", "auth.inferno.racing"),
            Deployment.From(Told("production"))
        );

#if DEBUG
    /// <summary>A run at a desk: the two services on two ports of localhost (#434, slice 4); a Debug build's only.</summary>
    [Fact]
    public void LocalIsTheDesksAddresses() =>
        Assert.Equal(new Deployment("http://localhost:8080", "http://localhost:8081", "localhost"), Deployment.From(Told("local")));

    private const string Known = "(staging, production, local)";
#else
    /// <summary>A Release build, as the image is published, does not know the desk's name.</summary>
    [Fact]
    public void ARunAtADeskIsNoEnvironmentOfAReleaseBuild()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Deployment.From(Told("local")));

        Assert.Contains("'local'", failure.Message);
        Assert.Contains(Known, failure.Message);
    }

    private const string Known = "(staging, production)";
#endif

    /// <summary>A name the table does not hold stops the service at start: never a default.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Staging")]
    [InlineData("staging ")]
    [InlineData("prod")]
    [InlineData("development")]
    [InlineData("Local")]
    [InlineData("localhost")]
    public void AnyOtherNameIsRefused(string name)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Deployment.From(Told(name)));

        Assert.Contains(Deployment.Variable, failure.Message);
        Assert.Contains($"'{name}'", failure.Message);
        Assert.Contains(Known, failure.Message);
    }
}

/// <summary>
/// No key ring (#434 B2): every service is given a Data Protection provider that refuses, so that
/// anything asking for one (a cookie handler, an anti-forgery token) fails in a test.
/// </summary>
public sealed class KeyRingTests
{
    [Fact]
    public void NeitherServiceHasAKeyRing()
    {
        AsksForNone<WebServer>();
        AsksForNone<SignInService>();
    }

    private static void AsksForNone<TService>()
        where TService : class
    {
        using var factory = new WebApplicationFactory<TService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services => services.AddSingleton(Deployment.Staging))
        );
        var provider = factory.Services.GetRequiredService<IDataProtectionProvider>();

        Assert.IsType<NoKeyRing>(provider);
        Assert.Contains("no service of ours holds a key ring", Assert.Throws<InvalidOperationException>(() => provider.CreateProtector("anything")).Message);
    }
}

/// <summary>
/// TEMPORARY (#434, slice 4): the probe of what Hosting passes on, removed with
/// <see cref="HostingProbe"/>. In staging <c>GET /version</c> writes one line to the log, and in
/// every state the answers are the same.
/// </summary>
public sealed class HostingProbeTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Every message the service logs, of every category.</summary>
    private sealed class LogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<(string Category, string Message)> lines = new();

        public IReadOnlyList<(string Category, string Message)> Lines => [.. lines];

        public IReadOnlyList<string> Probe =>
            [.. Lines.Where(line => line.Category == HostingProbe.Category).Select(line => line.Message)];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, lines);

        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<(string, string)> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            ) => lines.Enqueue((category, exception is null ? formatter(state, null) : $"{formatter(state, exception)} {exception}"));
        }
    }

    private static WebApplicationFactory<TService> Hosted<TService>(Deployment? deployment, LogCapture capture)
        where TService : class =>
        new WebApplicationFactory<TService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerProvider>(capture);
                if (deployment is not null)
                {
                    services.AddSingleton(deployment);
                }
            })
        );

    /// <summary>
    /// GET /version as a browser behind Hosting might send it: two <c>Cookie</c> lines, two
    /// <c>__session</c> cookies, forwarding headers, and values that must never reach the log.
    /// </summary>
    private static async Task<(HttpStatusCode Status, string Body)> AskVersion<TService>(
        WebApplicationFactory<TService> factory,
        string path = "/version"
    )
        where TService : class
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Cookie", ["theme=SENTINEL-OTHER-COOKIE; __session=SENTINEL-SESSION-ONE", "__session=SENTINEL-TWO"]);
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "auth.example.test");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer SENTINEL-AUTHORIZATION");
        request.Headers.TryAddWithoutValidation("X-Unnamed", "SENTINEL-UNNAMED-HEADER");
        using var response = await client.SendAsync(request, Cancel);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task InStagingVersionWritesOneLineAndAnswersAsEverywhere()
    {
        var capture = new LogCapture();
        await using var factory = Hosted<WebServer>(Deployment.Staging, capture);

        var answer = await AskVersion(factory);

        Assert.Equal((HttpStatusCode.OK, $$"""{"commit":"{{BuildInfo.Commit}}"}"""), answer);
        // The test server passes the two Cookie lines on as two, as Kestrel does.
        Assert.Equal(
            "hosting probe (temporary, #434 slice 4):"
                + " host=\"localhost\" x-forwarded-host=\"auth.example.test\" x-forwarded-proto=\"https\""
                + " headers=[authorization,cookie,host,x-forwarded-host,x-forwarded-proto,x-unnamed]"
                + " cookie-lines=2"
                + " aspnet: cookies=2 __session=1 (length 12, same as raw #3)"
                + " raw: cookies=3 __session=2 [#2 in line 1 length 20, #3 in line 2 length 12]",
            Assert.Single(capture.Probe)
        );
    }

    /// <summary>
    /// The line holds the values of the named headers only, and of a cookie never its value. The
    /// line is found first, so that a capture that caught nothing cannot pass.
    /// </summary>
    [Fact]
    public async Task TheLineHoldsNoCookieValueNorAnyOtherHeadersValue()
    {
        var capture = new LogCapture();
        await using var factory = Hosted<WebServer>(Deployment.Staging, capture);

        await AskVersion(factory);

        Assert.Single(capture.Probe);
        Assert.DoesNotContain(capture.Lines, line => line.Message.Contains("SENTINEL", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InProductionNothingIsWritten()
    {
        var capture = new LogCapture();
        await using var factory = Hosted<WebServer>(Deployment.Production, capture);

        Assert.Equal(HttpStatusCode.OK, (await AskVersion(factory)).Status);

        // The capture caught the service's other lines, so its silence on the probe means something.
        Assert.NotEmpty(capture.Lines);
        Assert.Empty(capture.Probe);
    }

    /// <summary>Production's state today: no environment told.</summary>
    [Fact]
    public async Task WithNoEnvironmentNothingIsWritten()
    {
        var capture = new LogCapture();
        await using var factory = Hosted<WebServer>(null, capture);

        Assert.Equal(HttpStatusCode.OK, (await AskVersion(factory)).Status);

        Assert.NotEmpty(capture.Lines);
        Assert.Empty(capture.Probe);
    }

    [Fact]
    public async Task InStagingNoOtherRouteWritesIt()
    {
        var capture = new LogCapture();
        await using var factory = Hosted<WebServer>(Deployment.Staging, capture);

        Assert.Equal(HttpStatusCode.OK, (await AskVersion(factory, "/health")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await AskVersion(factory, "/version/1")).Status);

        Assert.NotEmpty(capture.Lines);
        Assert.Empty(capture.Probe);
    }

    /// <summary>Told staging, a service has the same two routes and the same answers as told nothing.</summary>
    [Fact]
    public async Task InStagingTheServicesAnswerExactlyAsToldNothing()
    {
        await SameAsToldNothing<WebServer>();
        await SameAsToldNothing<SignInService>();
    }

    private static async Task SameAsToldNothing<TService>()
        where TService : class
    {
        await using var nothing = Hosted<TService>(null, new LogCapture());
        await using var staging = Hosted<TService>(Deployment.Staging, new LogCapture());

        Assert.Equal(Routes(nothing), Routes(staging));
        Assert.Equal(["/health", "/version"], Routes(staging));
        foreach (var path in new[] { "/health", "/version" })
        {
            Assert.Equal(await Answer(nothing, path), await Answer(staging, path));
        }
    }

    private static string?[] Routes<TService>(WebApplicationFactory<TService> factory)
        where TService : class =>
        [
            .. factory
                .Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>()
                .Select(endpoint => endpoint.RoutePattern.RawText)
                .Order(),
        ];

    /// <summary>The status, every header but the date, and the body.</summary>
    private static async Task<string> Answer<TService>(WebApplicationFactory<TService> factory, string path)
        where TService : class
    {
        using var response = await factory.CreateClient().GetAsync(path, Cancel);
        var headers = response
            .Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .Order(StringComparer.Ordinal);
        return $"{(int)response.StatusCode}\n{string.Join("\n", headers)}\n{await response.Content.ReadAsStringAsync(Cancel)}";
    }

    /// <summary>
    /// The line's whole text for a request built by hand, where exactly what arrived is known:
    /// two <c>Cookie</c> lines and two <c>__session</c> cookies of different lengths. ASP.NET
    /// Core keeps the last of two cookies of one name (seen here and on Kestrel with curl), and
    /// the line says which raw one it kept by its length and place.
    /// </summary>
    [Fact]
    public void TheLineSaysWhatArrivedAndNoValueOfACookie()
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("server-abc-an.a.run.app");
        context.Request.Headers["X-Forwarded-Host"] = "auth.example.test";
        context.Request.Headers["Forwarded"] = "for=192.0.2.1;proto=https";
        context.Request.Headers["Origin"] = "https://auth.example.test";
        context.Request.Headers["Referer"] = "https://auth.example.test/a?b={0}&c=\"d\"";
        context.Request.Headers["X-Unnamed"] = "not-in-the-line";
        context.Request.Headers.Cookie = new StringValues(["a=one; __session=abcde", "__session=xy; b=two"]);

        Assert.Equal(
            "host=\"server-abc-an.a.run.app\""
                + " x-forwarded-host=\"auth.example.test\""
                + " forwarded=\"for=192.0.2.1;proto=https\""
                + " origin=\"https://auth.example.test\""
                + " referer=\"https://auth.example.test/a?b={0}&c=\\\"d\\\"\""
                + " headers=[cookie,forwarded,host,origin,referer,x-forwarded-host,x-unnamed]"
                + " cookie-lines=2"
                + " aspnet: cookies=3 __session=1 (length 2, same as raw #3)"
                + " raw: cookies=4 __session=2 [#2 in line 1 length 5, #3 in line 2 length 2]",
            HostingProbe.Describe(context.Request)
        );
    }

    /// <summary>Only the exact name counts, on both sides: the length goes with the count.</summary>
    [Fact]
    public void AnotherCaseIsAnotherName()
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("example.test");
        context.Request.Headers.Cookie = "__SESSION=abc";

        Assert.Equal(
            "host=\"example.test\" headers=[cookie,host] cookie-lines=1 aspnet: cookies=1 __session=0 raw: cookies=1 __session=0",
            HostingProbe.Describe(context.Request)
        );
    }

    [Fact]
    public void WithNoCookieTheLineSaysSo()
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("example.test");

        Assert.Equal(
            "host=\"example.test\" headers=[host] cookie-lines=0 aspnet: cookies=0 __session=0 raw: cookies=0 __session=0",
            HostingProbe.Describe(context.Request)
        );
    }
}
