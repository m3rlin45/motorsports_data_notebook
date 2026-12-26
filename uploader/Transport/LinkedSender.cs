using System.Text.Json;
using Inferno.Uploader;

namespace Inferno.Client;

/// <summary>The upload queue's sender over a link, whose team must be known: it is part of the storage address's check.</summary>
public sealed class LinkedSender(ServiceClient client, Linked linked) : IFileSender
{
    private readonly Linked linked = linked.Team is null ? throw new ArgumentException("The link's team is not known.", nameof(linked)) : linked;

    public async Task<SendResult> SendAsync(Stream content, string name, long modifiedMs, string sha256, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            // Deleted, purged or refused: the team decided about these bytes, and sending them again changes nothing.
            var upload = await client.UploadAsync(["/api/upload/init", "/api/upload/commit"], linked, content, name, modifiedMs, sha256, cancel);
            return upload.Status == "stored" ? SendResult.Stored : SendResult.Skipped;
        }
        catch (CallFailed failed)
        {
            return failed.Status switch
            {
                401 or 403 => SendResult.Revoked,
                413 => SendResult.QuotaExceeded,
                400 => SendResult.Rejected,
                _ => SendResult.Retry,
            };
        }
        catch (Exception failed) when (failed is IOException or JsonException)
        {
            return SendResult.Retry;
        }
    }
}
