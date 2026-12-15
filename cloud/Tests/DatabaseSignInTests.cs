using System.Net;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.Server;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>What Cloud Run tells a program about its database (#434 B10).</summary>
public sealed class DatabaseSettingsTests
{
    private static Func<string, string?> Variables(params (string Name, string Value)[] set) =>
        name => set.FirstOrDefault(variable => variable.Name == name).Value;

    /// <summary>Production runs the image with none of the variables until its switch is on.</summary>
    [Fact]
    public void WithNoInstanceNamedThereIsNoDatabase() =>
        Assert.Null(DatabaseSettings.From(Variables(("DATABASE_NAME", "inferno"), ("DATABASE_USER", "server@example.iam"))));

    [Fact]
    public void TheInstanceIsReachedByCloudRunsSocket()
    {
        var settings = DatabaseSettings.From(
            Variables(
                ("DATABASE_INSTANCE", "example:asia-northeast1:main"),
                ("DATABASE_NAME", "inferno"),
                ("DATABASE_USER", "server@example.iam")
            )
        );

        Assert.Equal(new DatabaseSettings("/cloudsql/example:asia-northeast1:main", "inferno", "server@example.iam"), settings);
    }

    [Theory]
    [InlineData("DATABASE_NAME")]
    [InlineData("DATABASE_USER")]
    public void HalfAConfigurationIsAMistakeAndNotNoDatabase(string missing)
    {
        var all = new[]
        {
            ("DATABASE_INSTANCE", "example:asia-northeast1:main"),
            ("DATABASE_NAME", "inferno"),
            ("DATABASE_USER", "server@example.iam"),
        };

        var failure = Assert.Throws<InvalidOperationException>(() =>
            DatabaseSettings.From(Variables([.. all.Where(variable => variable.Item1 != missing)]))
        );

        Assert.Contains(missing, failure.Message);
    }

#if DEBUG
    private static readonly (string, string)[] Desk =
    [
        ("DATABASE_HOST", "127.0.0.1"),
        ("DATABASE_PORT", "54518"),
        ("DATABASE_NAME", "inferno_test"),
        ("DATABASE_USER", "signin@example.iam"),
    ];

    /// <summary>
    /// A run at a desk (a Debug build's only) names its database by host and port; a deployed
    /// revision's reading never looks at them, and the desk's never at the instance.
    /// </summary>
    [Fact]
    public void ADesksDatabaseIsNamedByHostAndPortAndReadOnlyByADesksRun()
    {
        Assert.Equal(new DatabaseSettings("127.0.0.1", "inferno_test", "signin@example.iam", 54518), DatabaseSettings.FromLocal(Variables(Desk)));
        Assert.Null(DatabaseSettings.From(Variables(Desk)));
        Assert.Null(
            DatabaseSettings.FromLocal(
                Variables(("DATABASE_INSTANCE", "example:asia-northeast1:main"), ("DATABASE_NAME", "inferno"), ("DATABASE_USER", "signin@example.iam"))
            )
        );
        Assert.Equal(5432, DatabaseSettings.FromLocal(Variables([.. Desk.Where(variable => variable.Item1 != "DATABASE_PORT")]))!.Port);
    }

    [Theory]
    [InlineData("DATABASE_NAME", null)]
    [InlineData("DATABASE_USER", null)]
    [InlineData("DATABASE_PORT", "fifty")]
    [InlineData("DATABASE_PORT", "0")]
    [InlineData("DATABASE_PORT", "65536")]
    public void HalfADesksConfigurationIsAMistake(string variable, string? value)
    {
        (string, string)[] set = [.. Desk.Where(given => given.Item1 != variable), .. value is null ? [] : new[] { (variable, value) }];

        var failure = Assert.Throws<InvalidOperationException>(() => DatabaseSettings.FromLocal(Variables(set)));

        Assert.Contains(variable, failure.Message);
    }
#endif
}

/// <summary>
/// The service account's token as the database password (#433, ruling 76), against a stand-in for
/// the metadata server.
/// </summary>
public sealed class MetadataTokenTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task ItAsksForASignInTokenAndKeepsItUntilShortlyBeforeItEnds()
    {
        var asked = new List<string>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var metadata = builder.Build();
        metadata.MapGet(
            "/computeMetadata/v1/instance/service-accounts/default/token",
            (HttpContext context) =>
            {
                asked.Add($"{context.Request.Headers["Metadata-Flavor"]} {context.Request.Query["scopes"]}");
                return Results.Text(
                    $$"""{"access_token":"token-{{asked.Count}}","expires_in":3599,"token_type":"Bearer"}""",
                    "application/json"
                );
            }
        );
        await metadata.StartAsync(Cancel);
        var address = metadata.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var clock = new Clock();
        using var token = new MetadataToken(new Uri(address), clock);

        Assert.Equal("token-1", await token.GetAsync(Cancel));
        clock.Now += TimeSpan.FromMinutes(54);
        Assert.Equal("token-1", await token.GetAsync(Cancel));
        // Inside its last five minutes it is not handed out again.
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal("token-2", await token.GetAsync(Cancel));

        // The one scope that signs in to a database: what is sent as a password opens nothing else.
        Assert.Equal(
            ["Google https://www.googleapis.com/auth/sqlservice.login", "Google https://www.googleapis.com/auth/sqlservice.login"],
            asked
        );
    }
}

/// <summary>
/// Where a service has a database, <c>/health</c> signs in to it and says so, and fails if it
/// cannot (#434, slice 2): a run gives no traffic to a revision that cannot reach its database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class HealthWithADatabaseTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<(HttpStatusCode Status, string Body)> Health<TService>(MainDatabase database)
        where TService : class
    {
        await using var factory = new WebApplicationFactory<TService>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services => services.AddSingleton(database))
        );
        using var response = await factory.CreateClient().GetAsync("/health", Cancel);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task EachServiceSignsInAsItsOwnLoginAndSaysSo()
    {
        await cluster.ResetAsync(Cancel);
        await using (var setup = cluster.As(TestCluster.Logins.Setup))
        {
            await Guard.RunAsync(setup, TestCluster.Logins, TestCluster.Admin, _ => { }, Cancel);
        }

        await using var server = cluster.Service(TestCluster.Logins.Server);
        await using var signIn = cluster.Service(TestCluster.Logins.SignIn);

        Assert.Equal(
            (HttpStatusCode.OK, """{"status":"ok","service":"server","database":"ok"}"""),
            await Health<WebServer>(server)
        );
        Assert.Equal(
            (HttpStatusCode.OK, """{"status":"ok","service":"signin","database":"ok"}"""),
            await Health<SignInService>(signIn)
        );
    }

    [Fact]
    public async Task AServiceThatCannotSignInDoesNotAnswerThatItIsUp()
    {
        await cluster.ResetAsync(Cancel);
        await using (var setup = cluster.As(TestCluster.Logins.Setup))
        {
            await Guard.RunAsync(setup, TestCluster.Logins, TestCluster.Admin, _ => { }, Cancel);
        }

        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync($"revoke connect on database {TestCluster.Database} from \"{TestCluster.Logins.Server}\"", Cancel);
        await using var server = cluster.Service(TestCluster.Logins.Server, signedIn: false);

        var (status, body) = await Health<WebServer>(server);

        // The answer says that it failed and nothing of why: the reason is in the service's log.
        Assert.Equal(
            (HttpStatusCode.ServiceUnavailable, """{"status":"failed","service":"server","database":"failed"}"""),
            (status, body)
        );
    }
}
