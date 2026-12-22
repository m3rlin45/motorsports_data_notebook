namespace Inferno.Uploader;

public enum SendResult { Stored, Retry, Revoked, Rejected, QuotaExceeded, Skipped }

public interface IFileSender
{
    Task<SendResult> SendAsync(Stream content, string name, long modifiedMs, string sha256, CancellationToken cancel);
}

public sealed record QueueStatus(int Pending, int Stored, int Failed, bool Revoked, int QuotaBlocked = 0, int Skipped = 0);
