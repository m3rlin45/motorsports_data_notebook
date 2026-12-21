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

public static class ServiceApp
{
    public static WebApplicationBuilder CreateBuilder(string[] args, int pool = ConnectionBudget.ServicePool)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, ServiceJson.Default)
        );

        var deployment = Deployment.FromEnvironment();
        if (deployment is not null)
        {
            builder.Services.AddSingleton(deployment);
        }

        if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
        {
            builder.WebHost.UseUrls($"http://{ListenAddress(deployment)}:{port}");
        }

        builder.Services.AddSingleton<IDataProtectionProvider, NoKeyRing>();

        // Production runs this image with no database until its switch is on (#433, ruling 57):
        // without the settings nothing is registered, and the service starts and answers as before.
        if (DatabaseOf(deployment, pool) is { } database)
        {
            builder.Services.AddSingleton(database);
        }

        return builder;
    }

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

    private static MainDatabase? DatabaseOf(Deployment? deployment, int pool)
    {
#if DEBUG
        if (deployment == Deployment.Local)
        {
            return MainDatabase.FromLocalEnvironment(pool);
        }
#endif
        _ = deployment;
        return MainDatabase.FromEnvironment(pool);
    }

    public static WebApplication MapPipelineRoutes(this WebApplication app, string service)
    {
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
        app.MapGet("/version", () => new VersionInfo(BuildInfo.Commit));
        return app;
    }
}

internal sealed record Health(
    string Status,
    string Service,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Database
);

internal sealed record VersionInfo(string Commit);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(VersionInfo))]
internal sealed partial class ServiceJson : JsonSerializerContext;
