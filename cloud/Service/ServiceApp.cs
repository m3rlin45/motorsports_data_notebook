using System.Text.Json.Serialization;
using InfernoCloud.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Service;

/// <summary>
/// What every service of the image is to the pipeline (#449 A2; #434 B10). One image holds
/// several services, each a program of its own started by its own command. A run deploys each
/// with no traffic and moves the traffic only once the new revision answers the run's commit at
/// <c>/version</c> and its own name at <c>/health</c>, so every service starts through here.
/// </summary>
public static class ServiceApp
{
    /// <summary>
    /// A builder that listens where Cloud Run says, can write the two answers, and holds the
    /// service's way to the database where the environment has one. It holds the data layer's
    /// own object and never a connection or a pool: the reference check refuses a service that
    /// refers to the database's driver.
    /// </summary>
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ServiceJson.Default)
        );

        // The environment's addresses, by the name the deploy step told the revision (#434, slice
        // 4); none where it was told none, as in production until its switch is on. A name the
        // table does not hold stops the service here, at start.
        var deployment = Deployment.FromEnvironment();
        if (deployment is not null)
        {
            builder.Services.AddSingleton(deployment);
        }

        // Cloud Run names the port to listen on; without it (a local run, the tests) the defaults
        // stand.
        if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
        {
            builder.WebHost.UseUrls($"http://{ListenAddress(deployment)}:{port}");
        }

        // No key ring, in any service (#434 B2): anything that asks for one fails.
        builder.Services.AddSingleton<IDataProtectionProvider, NoKeyRing>();

        // Production runs this image with no database until its switch is on (#433, ruling 57):
        // without the settings nothing is registered, and the service starts and answers as before.
        if (DatabaseOf(deployment) is { } database)
        {
            builder.Services.AddSingleton(database);
        }

        return builder;
    }

    /// <summary>
    /// The address the service listens on: every one of the container's. In a Debug build told the
    /// local environment, this machine's loopback alone, since that database takes any login
    /// with no password.
    /// </summary>
    private static string ListenAddress(Deployment? deployment)
    {
#if DEBUG
        if (deployment == Deployment.Local)
        {
            return "localhost";
        }
#endif
        _ = deployment;
        return "0.0.0.0";
    }

    /// <summary>
    /// The database Cloud Run's settings name; in a Debug build told the local environment, the one
    /// a run at a desk names by host and port (<c>DatabaseSettings.FromLocal</c>).
    /// </summary>
    private static MainDatabase? DatabaseOf(Deployment? deployment)
    {
#if DEBUG
        if (deployment == Deployment.Local)
        {
            return MainDatabase.FromLocalEnvironment();
        }
#endif
        _ = deployment;
        return MainDatabase.FromEnvironment();
    }

    /// <summary>
    /// Adds <c>GET /health</c> and <c>GET /version</c>, and marks every answer of the service
    /// <c>no-store</c>. Call it before anything else is added to <paramref name="app"/>.
    /// </summary>
    /// <param name="app">The service's application.</param>
    /// <param name="service">
    /// The service's name, which is its Cloud Run service's and its command's in the deploy steps
    /// (<c>command_of</c>). <c>/health</c> answers it: every service of the image answers the same
    /// commit, so the name is what tells a run that a container was started as the service it was
    /// deployed to be, and that a site's rule reaches the service it is in front of.
    /// </param>
    /// <remarks>
    /// <para>No path ends in "z": Cloud Run keeps some of those for itself.</para>
    /// <para>
    /// Where the service has a database, <c>/health</c> signs in to it and says so, and answers
    /// 503 if it cannot: a run then gives no traffic to a revision that cannot reach its database.
    /// </para>
    /// </remarks>
    public static WebApplication MapPipelineRoutes(this WebApplication app, string service)
    {
        // No answer may be kept by a cache in front of the service: a deploy is checked by reading
        // these two, and Hosting's edge has kept an error for hours (#449).
        app.Use(
            async (context, next) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                await next(context);
            }
        );

        app.MapGet(
            "/health",
            async (IServiceProvider services, ILoggerFactory logs, CancellationToken cancel) =>
            {
                if (services.GetService<MainDatabase>() is not { } database)
                {
                    return Results.Json(new Health("ok", service, null), ServiceJson.Default.Health);
                }

                if (await database.SignInAsync(cancel) is { } failure)
                {
                    // The reason goes to the service's log, which stays in the project: the answer
                    // is public and says only that it failed.
                    logs.CreateLogger("InfernoCloud.Health").LogError(failure, "The database refused the health check.");
                    return Results.Json(
                        new Health("failed", service, "failed"),
                        ServiceJson.Default.Health,
                        statusCode: StatusCodes.Status503ServiceUnavailable
                    );
                }

                return Results.Json(new Health("ok", service, "ok"), ServiceJson.Default.Health);
            }
        );
        app.MapGet(
            "/version",
            (HttpContext context) =>
            {
                // TEMPORARY (#434, slice 4): in staging, one line in the log of what Hosting passed
                // on; the answer is the same everywhere.
                HostingProbe.Write(context);
                return new VersionInfo(BuildInfo.Commit);
            }
        );
        return app;
    }
}

/// <summary>
/// The answer of <c>GET /health</c>: that the service is up, which one it is and, where it has a
/// database, that it signed in to it. A service with no database does not mention one.
/// </summary>
internal sealed record Health(
    string Status,
    string Service,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Database
);

/// <summary>The answer of <c>GET /version</c>: the commit the image was built from.</summary>
internal sealed record VersionInfo(string Commit);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(VersionInfo))]
internal sealed partial class ServiceJson : JsonSerializerContext;
