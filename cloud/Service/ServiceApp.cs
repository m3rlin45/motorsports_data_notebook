using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Service;

/// <summary>
/// What every service of the image is to the pipeline (#449 A2; #434 B10). One image holds
/// several services, each a program of its own started by its own command. A run deploys each
/// with no traffic and moves the traffic only once the new revision answers the run's commit at
/// <c>/version</c> and its own name at <c>/health</c>, so every service starts through here.
/// </summary>
public static class ServiceApp
{
    /// <summary>A builder that listens where Cloud Run says and can write the two answers.</summary>
    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ServiceJson.Default)
        );

        // Cloud Run names the port to listen on; without it (a local run, the tests) the defaults stand.
        if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
        {
            builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
        }

        return builder;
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
    /// <remarks>No path ends in "z": Cloud Run keeps some of those for itself.</remarks>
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

        app.MapGet("/health", () => new Health("ok", service));
        app.MapGet("/version", () => new VersionInfo(BuildInfo.Commit));
        return app;
    }
}

/// <summary>The answer of <c>GET /health</c>: that the service is up, and which one it is.</summary>
internal sealed record Health(string Status, string Service);

/// <summary>The answer of <c>GET /version</c>: the commit the image was built from.</summary>
internal sealed record VersionInfo(string Commit);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(VersionInfo))]
internal sealed partial class ServiceJson : JsonSerializerContext;
