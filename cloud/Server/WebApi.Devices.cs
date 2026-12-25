using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public static partial class WebApi
{
    private static byte[]? DeviceHash(HttpRequest request) =>
        request.Headers.Authorization is [{ } bearer] && bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? Secret.HashOf(bearer[7..])
            : null;

    // No device ever receives the browser's team-wide hash lookup. Its own reservation is
    // resumable and the database only publishes a duplicate after the bytes were verified.
    private static async Task<IResult> DeviceStartAsync(
        DeviceDatabase devices, IUploadStorage storage, byte[] hash, Guid device, UploadFile file, CancellationToken cancel
    )
    {
        var upload = await devices.ReserveAsync(hash, device, file.Sha256, file.Size, file.Name, file.ModifiedMs, TeamStorageBytes, cancel);
        if (upload is not { Status: "uploading", SessionUrl: null })
        {
            return DeviceAnswer(upload);
        }

        var url = await storage.StartAsync(upload.TeamId, upload.Id, upload.Size, cancel);
        var chosen = await devices.AttachAsync(hash, device, upload.Id, url, cancel);
        if (chosen?.SessionUrl != url)
        {
            await storage.CancelAsync(url, cancel);
        }

        return DeviceAnswer(chosen);
    }

    private static async Task<IResult> DeviceCommitAsync(
        DeviceDatabase devices, IUploadStorage storage, Func<Guid, Guid, Task> queue, byte[] hash, Guid device, Guid id, CancellationToken cancel
    )
    {
        var upload = await devices.ReadAsync(hash, device, id, cancel);
        if (upload is not { Status: "uploading", SessionUrl: not null })
        {
            return DeviceAnswer(upload);
        }

        try
        {
            await storage.CommitAsync(upload.TeamId, id, upload.Size, upload.Sha256, cancel);
        }
        catch (Exception failed) when (failed is UploadMismatch or UploadNotReady)
        {
            var empty = failed is UploadNotReady && await storage.CancelEmptyAsync(upload.TeamId, id, upload.SessionUrl, cancel);
            var closed = await devices.CloseAsync(hash, device, id, cancel, empty);
            return closed is { Status: "conflict" } && failed is UploadMismatch
                ? Error(422)
                : DeviceAnswer(closed);
        }

        // Membership or device approval can end during the storage call.
        var stored = await devices.StoreAsync(hash, device, id, cancel);
        if (stored is { Status: "stored" })
        {
            await queue(upload.TeamId, id);
        }

        return DeviceAnswer(stored);
    }

    private static IResult DeviceAnswer(DeviceTransfer? transfer) => transfer switch
    {
        null => Error(401),
        { Status: "quota" } => Error(413),
        { Status: "suppressed" } => Error(410),
        { Status: "stored" } => Results.Json(new UploadAnswer(transfer.Id, "stored", null), WebJson.Strict.UploadAnswer),
        { Status: "uploading", SessionUrl: { } url } => Results.Json(new UploadAnswer(transfer.Id, "uploading", url), WebJson.Strict.UploadAnswer),
        _ => Error(409),
    };
}
