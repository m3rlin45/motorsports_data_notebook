using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>Two ten-minute V4 links per attempt. The parser can read one original and create one new object.</summary>
public sealed class RawLinks(GoogleApi api, IGoogleIdentity identity, string bucket, string samples, TimeProvider clock)
{
    private const string Host = "storage.googleapis.com";

    public Task<string> ReadAsync(Guid team, string sha256, CancellationToken cancel) =>
        SignAsync("GET", $"/{bucket}/{UploadStorage.RawName(team, sha256)}", cancel);

    public Task<string> WriteAsync(Guid team, Guid ticket, CancellationToken cancel) =>
        SignAsync("PUT", $"/{samples}/{Warehouse.NameOf(team, ticket).Replace("=", "%3D", StringComparison.Ordinal)}", cancel);

    private async Task<string> SignAsync(string method, string path, CancellationToken cancel)
    {
        var email = await identity.EmailAsync(cancel);
        var now = clock.GetUtcNow();
        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = $"{stamp[..8]}/auto/storage/goog4_request";
        var headers = method == "PUT" ? "host;x-goog-if-generation-match" : "host";
        var create = method == "PUT" ? "x-goog-if-generation-match:0\n" : "";
        var query = $"X-Goog-Algorithm=GOOG4-RSA-SHA256&X-Goog-Credential={Uri.EscapeDataString($"{email}/{scope}")}"
            + $"&X-Goog-Date={stamp}&X-Goog-Expires=600&X-Goog-SignedHeaders={Uri.EscapeDataString(headers)}";
        var canonical = $"{method}\n{path}\n{query}\nhost:{Host}\n{create}\n{headers}\nUNSIGNED-PAYLOAD";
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
