using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace InfernoCloud.Service;

public static class SignedGet
{
    private const string Host = "storage.googleapis.com";

    public static async Task<string> CreateAsync(GoogleApi api, string email, string bucket, string name,
        DateTimeOffset now, int seconds, CancellationToken cancel)
    {
        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = $"{stamp[..8]}/auto/storage/goog4_request";
        var path = $"/{bucket}/{string.Join("/", name.Split('/').Select(Uri.EscapeDataString))}";
        var query = $"X-Goog-Algorithm=GOOG4-RSA-SHA256&X-Goog-Credential={Uri.EscapeDataString($"{email}/{scope}")}"
            + $"&X-Goog-Date={stamp}&X-Goog-Expires={seconds}&X-Goog-SignedHeaders=host";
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
