using System.Text;
using System.Text.Json.Nodes;

namespace InfernoCloud.Service;

public interface IImportQueue
{
    /// <param name="file">The file to import or, once it was deleted, to remove. Null to compare all of the team's recordings with what is stored.</param>
    Task AddAsync(Guid team, Guid? file, CancellationToken cancel);
}

/// <summary>
/// The Cloud Tasks queue in front of the import worker (#437). The queue itself says where a task goes and
/// as whom (infra/modules/platform/imports.tf), so whoever adds one can only name a file. A file may be
/// added twice: the worker takes it once.
/// </summary>
public sealed class ImportQueue(GoogleApi api, string queue) : IImportQueue
{
    public const string Variable = "INFERNO_IMPORTS";

    public static IImportQueue? From(string? queue, HttpClient http) =>
        queue is { Length: > 0 } ? new ImportQueue(new GoogleApi(http, new MetadataIdentity(http)), queue) : null;

    public Task AddAsync(Guid team, Guid? file, CancellationToken cancel) =>
        api.JsonAsync(HttpMethod.Post, $"https://cloudtasks.googleapis.com/v2/{queue}/tasks", new JsonObject
        {
            ["task"] = new JsonObject
            {
                ["dispatchDeadline"] = "900s",
                ["httpRequest"] = new JsonObject
                {
                    ["url"] = "https://worker.invalid/import", // the queue's own address replaces it
                    ["headers"] = new JsonObject { ["Content-Type"] = "application/json" },
                    ["body"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(new JsonObject { ["team"] = team, ["file"] = file }.ToJsonString())),
                },
            },
        }, "queueing an import", cancel);
}
