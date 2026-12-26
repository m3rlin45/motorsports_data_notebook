using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>A link that reads one stored file for ten minutes (a V4 signed URL), which is all the parser is given.</summary>
public sealed class RawLinks(GoogleApi api, IGoogleIdentity identity, string bucket, TimeProvider clock)
{
    public async Task<string> ToAsync(Guid team, string sha256, CancellationToken cancel) =>
        await SignedGet.CreateAsync(api, await identity.EmailAsync(cancel), bucket, UploadStorage.RawName(team, sha256),
            clock.GetUtcNow(), 600, cancel);
}
