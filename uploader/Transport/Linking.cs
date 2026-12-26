using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Inferno.Client;

/// <summary>One link by pasted code: the address where a person approves it, then the text that page gives them.</summary>
public sealed class Linking(ServiceClient client, string name)
{
    private readonly string verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public string Address =>
        $"{client.Hosts.SignIn}/link#challenge={Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))}&name={Uri.EscapeDataString(name)}";

    /// <summary>The link, for the caller to keep, or null where the text is not what the page shows.</summary>
    public async Task<Linked?> RedeemAsync(string? pasted, CancellationToken cancel = default)
    {
        if (pasted?.Trim().Split('.') is not [var code, var view] || !IsSecret(code) || !IsSecret(view))
        {
            return null;
        }

        var token = ServiceClient.Read<TokenAnswer>(await client.PostAsync(client.Hosts.SignIn, "/server/token", new { code, verifier, cli = true }, token: null, cancel)).Token;
        return new Linked(IsSecret(token) ? token! : throw new JsonException(), view, client.Hosts.Web);
    }

    private static bool IsSecret(string? text) => text is { Length: 43 } && Base64Url.IsValid(text, out var bytes) && bytes == 32;

    private sealed record TokenAnswer(string? Token);
}
