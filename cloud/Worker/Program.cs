using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>The import worker (#437), a private service that Cloud Tasks alone calls: one request, one file.</summary>
public sealed class WorkerService
{
    public const string ParserVariable = "INFERNO_PARSER";
    public const string ProjectVariable = "INFERNO_PROJECT";
    public const string TelemetryConnectionVariable = "INFERNO_TELEMETRY_CONNECTION";
    public const string SamplesVariable = "INFERNO_SAMPLES";
    private const string Location = "asia-northeast1";

    // Within the 15 minutes Cloud Run and the queue give a request.
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(14);

    private WorkerService() { }

    public static void Main(string[] args)
    {
        var builder = ServiceApp.CreateBuilder(args, ConnectionBudget.WorkerPool);
        var app = builder.Build();
        app.MapPipelineRoutes("worker");
        if (app.Services.GetService<MainDatabase>() is { } database
            && app.Configuration[UploadStorage.Variable] is { Length: > 0 } bucket
            && app.Configuration[SamplesVariable] is { Length: > 0 } samples
            && app.Configuration[ParserVariable] is { Length: > 0 } parser
            && app.Configuration[ProjectVariable] is { Length: > 0 } project)
        {
            // Of our own making, so that no logging handler records a link.
            var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            var identity = new MetadataIdentity(http);
            var api = new GoogleApi(http, identity);
            Map(app, new Import(new WorkerDatabase(database), new RawLinks(api, identity, bucket, samples, TimeProvider.System),
                new Parser(http, identity, parser), new Warehouse(api, project, Location, samples, app.Configuration[TelemetryConnectionVariable])));
        }

        app.Run();
    }

    public static void Map(WebApplication app, Import import)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.Worker");
        app.MapPost("/import", async (HttpContext http, CancellationToken cancel) =>
        {
            if (await StrictJson.ReadAsync(http.Request, WorkerJson.Strict.ImportTask, cancel) is not { } task)
            {
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(Longest);
            try
            {
                if (task.File is { } file)
                {
                    logger.LogInformation("Import of file {File} of team {Team}: {End}.", file, task.Team, await import.RunAsync(task.Team, file, deadline.Token));
                    return Results.NoContent();
                }

                var (removed, missing) = await import.CheckAsync(task.Team, deadline.Token);
                logger.Log(missing > 0 ? LogLevel.Warning : LogLevel.Information,
                    "Recordings of team {Team}: {Removed} left over and removed, {Missing} missing and to be imported again.", task.Team, removed, missing);
                return Results.NoContent();
            }
            catch (Exception failed) when (failed is AttemptFailed or DatabaseException or HttpRequestException or IOException or OperationCanceledException)
            {
                // Anything but a 2xx, and the queue tries again.
                logger.LogWarning("Import of file {File} of team {Team} failed: {Why}", task.File, task.Team,
                    failed is AttemptFailed ? failed.Message : failed.GetType().Name);
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
    }
}

public sealed record ImportTask(Guid Team, Guid? File);

[JsonSerializable(typeof(ImportTask))]
internal sealed partial class WorkerJson : JsonSerializerContext
{
    public static WorkerJson Strict { get; } = new(StrictJson.Options());
}
