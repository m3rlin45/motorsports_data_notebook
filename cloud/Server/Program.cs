using System.Text.Json.Serialization;
using InfernoCloud.Server;

// The cloud server (#449). Two routes and nothing else: no sign-in, no data, no storage.
// No path ends in "z": Cloud Run keeps some of those for itself.
var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, ServerJson.Default)
);

// Cloud Run names the port to listen on; without it (a local run, the tests) the defaults stand.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

var app = builder.Build();

// Neither answer may be kept by a cache in front of the service: a deploy is checked by reading them.
app.Use(
    async (context, next) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        await next(context);
    }
);

app.MapGet("/health", () => new Health("ok"));
app.MapGet("/version", () => new VersionInfo(BuildInfo.Commit));

app.Run();

namespace InfernoCloud.Server
{
    /// <summary>The answer of <c>GET /health</c>.</summary>
    internal sealed record Health(string Status);

    /// <summary>The answer of <c>GET /version</c>: the commit the image was built from.</summary>
    internal sealed record VersionInfo(string Commit);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Health))]
    [JsonSerializable(typeof(VersionInfo))]
    internal sealed partial class ServerJson : JsonSerializerContext;
}

/// <summary>The entry point, named so that the tests can host the server in-process.</summary>
public partial class Program;
