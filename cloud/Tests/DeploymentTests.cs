using InfernoCloud.Server;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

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

    /// <summary>
    /// Each environment that mails sends from <c>noreply</c> at its own web app's host, and the two
    /// domains differ: each environment's mail key is tied to its own domain, which is what keeps
    /// staging from sending as production (prove-mail's step (c)). Staging's domain is a subdomain
    /// of production's, which is what step (c)'s line says a refusal proves.
    /// </summary>
    [Fact]
    public void EachEnvironmentSendsFromItsWebAppsHost()
    {
        foreach (var here in new[] { Deployment.Staging, Deployment.Production })
        {
            Assert.True(MailAddresses.IsPlain(here.SenderAddress));
            Assert.Equal($"noreply@{new Uri(here.WebOrigin).Host}", here.SenderAddress);
        }

        Assert.Equal("staging.inferno.racing", Domain(Deployment.Staging.SenderAddress));
        Assert.Equal("inferno.racing", Domain(Deployment.Production.SenderAddress));
        Assert.EndsWith($".{Domain(Deployment.Production.SenderAddress)}", Domain(Deployment.Staging.SenderAddress), StringComparison.Ordinal);
#if DEBUG
        // A desk's sender is on a domain reserved for examples (RFC 2606), which no mail is sent from.
        Assert.EndsWith(".example", Domain(Deployment.Local.SenderAddress), StringComparison.Ordinal);
#endif

        static string Domain(string address) => address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..];
    }

    /// <summary>
    /// The master tool's origin is its Cloud Run service's own address, in the form Cloud Run gives
    /// every service, and its relying-party ID is that host (#434 B9; slice 8): each environment's
    /// is its own project's, and neither is under a domain of ours.
    /// </summary>
    [Fact]
    public void TheMasterToolIsItsServicesOwnAddress()
    {
        foreach (var here in new[] { Deployment.Staging, Deployment.Production })
        {
            var origin = new Uri(here.MasterOrigin);
            Assert.Equal("https", origin.Scheme);
            Assert.Equal(here.MasterOrigin, origin.GetLeftPart(UriPartial.Authority));
            Assert.Equal(origin.Host, here.MasterRelyingPartyId);
            Assert.Matches("^master-[0-9]+\\.asia-northeast1\\.run\\.app$", here.MasterRelyingPartyId);
            Assert.DoesNotContain("inferno.racing", here.MasterRelyingPartyId, StringComparison.Ordinal);
            // IAP's audience names the same project and the same service, in the same region.
            var number = here.MasterRelyingPartyId["master-".Length..here.MasterRelyingPartyId.IndexOf('.', StringComparison.Ordinal)];
            Assert.Equal($"/projects/{number}/locations/asia-northeast1/services/master", here.MasterIapAudience);
        }

        Assert.NotEqual(Deployment.Staging.MasterRelyingPartyId, Deployment.Production.MasterRelyingPartyId);
    }

    /// <summary>Production runs the image told nothing until its switch is on.</summary>
    [Fact]
    public void WithNoNameToldThereIsNone() => Assert.Null(Deployment.From(Told(null)));

    [Fact]
    public void StagingIsStagingsAddresses() =>
        Assert.Equal(
            new Deployment(
                "https://staging.inferno.racing",
                "https://auth.staging.inferno.racing",
                "auth.staging.inferno.racing",
                Deployment.Staging.SenderAddress,
                "Inferno Racing (staging)",
                "https://master-883572809751.asia-northeast1.run.app",
                "master-883572809751.asia-northeast1.run.app",
                "/projects/883572809751/locations/asia-northeast1/services/master"
            ),
            Deployment.From(Told("staging"))
        );

    [Fact]
    public void ProductionIsProductionsAddresses() =>
        Assert.Equal(
            new Deployment(
                "https://inferno.racing",
                "https://auth.inferno.racing",
                "auth.inferno.racing",
                Deployment.Production.SenderAddress,
                "Inferno Racing",
                "https://master-113795248249.asia-northeast1.run.app",
                "master-113795248249.asia-northeast1.run.app",
                "/projects/113795248249/locations/asia-northeast1/services/master"
            ),
            Deployment.From(Told("production"))
        );

#if DEBUG
    /// <summary>A run at a desk: the two services on two ports of localhost (#434, slice 4); a Debug build's only.</summary>
    [Fact]
    public void LocalIsTheDesksAddresses() =>
        Assert.Equal(
            new Deployment(
                "http://localhost:8080",
                "http://localhost:8081",
                "localhost",
                Deployment.Local.SenderAddress,
                "Inferno Racing (desk)",
                "http://localhost:8082",
                "localhost",
                null
            ),
            Deployment.From(Told("local"))
        );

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
/// Told its environment and not its database, as no environment is, a service is the pipeline's:
/// the same two routes, and the same answers, as told nothing.
/// </summary>
public sealed class ToldNoDatabaseTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static WebApplicationFactory<TService> Hosted<TService>(Deployment? deployment)
        where TService : class =>
        new WebApplicationFactory<TService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                if (deployment is not null)
                {
                    services.AddSingleton(deployment);
                }
            })
        );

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
        await using var nothing = Hosted<TService>(null);
        await using var staging = Hosted<TService>(Deployment.Staging);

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
}
