using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Jobs;

public static class DeviceCleanup
{
    public static async Task<bool> RunAsync(SystemDatabase database, IUploadStorage storage, CancellationToken cancel)
    {
        var complete = true;
        foreach (var item in await database.DeviceCancellationsAsync(cancel))
        {
            try
            {
                // The job obtains only inactive sessions. Never hold its single database
                // connection across provider calls. A repeat DELETE is safe after a lost reply.
                DateTime? retainUntil = null;
                if (item.SessionUrl is { } url)
                {
                    await storage.CancelAsync(url, cancel);
                    retainUntil = await storage.IncomingRetentionAsync(item.TeamId, item.Id, cancel);
                }
                await database.FinishDeviceCancellationAsync(item, cancel, retainUntil);
            }
            catch (Exception failed) when (failed is UploadStorageFailed ||
                failed is OperationCanceledException && !cancel.IsCancellationRequested)
            {
                // Leave this row for a later attempt. Provider URLs must never reach job logs.
                complete = false;
            }
        }

        return complete;
    }
}
