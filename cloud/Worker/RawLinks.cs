using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>A link that reads one stored file for ten minutes (a V4 signed URL), which is all the parser is given.</summary>
public sealed class RawLinks(GoogleApi api, IGoogleIdentity identity, string bucket, TimeProvider clock)
{
    private const string Host = "storage.googleapis.com";

    public async Task<string> ToAsync(Guid team, string sha256, CancellationToken cancel)
    {
        var email = await identity.EmailAsync(cancel);
        var now = clock.GetUtcNow();
        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = $"{stamp[..8]}/auto/storage/goog4_request";
        var path = $"/{bucket}/{UploadStorage.RawName(team, sha256)}";
        var query = $"X-Goog-Algorithm=GOOG4-RSA-SHA256&X-Goog-Credential={Uri.EscapeDataString($"{email}/{scope}")}"
            + $"&X-Goog-Date={stamp}&X-Goog-Expires=600&X-Goog-SignedHeaders=host";
        var canonical = $"GET\n{path}\n{query}\nhost:{Host}\n\nhost\nUNSIGNED-PAYLOAD";
        var toSign = $"GOOG4-RSA-SHA256\n{stamp}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var signed = await api.JsonAsync(
            HttpMethod.Post,
            $"https://iamcredentials.googleapis.com/v1/projects/-/serviceAccounts/{Uri.EscapeDataString(email)}:signBlob",
            new JsonObject { ["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(toSign)) },
            "signing a link",
            cancel
        );
        var signature = (string?)signed["signedBlob"] ?? throw new AttemptFailed("Google answered no signature.");
        return $"https://{Host}{path}?{query}&X-Goog-Signature={Convert.ToHexStringLower(Convert.FromBase64String(signature))}";
    }
}
