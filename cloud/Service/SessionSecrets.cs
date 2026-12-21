using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace InfernoCloud.Service;

/// <summary>The web session's mark and the separately derived browser proof for a read-only view.</summary>
public static class SessionSecrets
{
    /// <summary>The web page's mark, kept on the web origin and checked against its cookie.</summary>
    public static string MarkOf(ReadOnlySpan<byte> token)
    {
        ReadOnlySpan<byte> prefix = "inferno-session-mark-v1\n"u8;
        var input = new byte[prefix.Length + token.Length];
        prefix.CopyTo(input);
        token.CopyTo(input.AsSpan(prefix.Length));
        return Base64Url.EncodeToString(SHA256.HashData(input));
    }

    /// <summary>
    /// A view also needs a browser proof derived from this mark. Store only the proof's SHA-256.
    /// The mark stays at the web origin and is never sent to the account or team page.
    /// </summary>
    public static byte[] ViewBindingHashOf(string token)
    {
        var mark = MarkOf(Secret.ThirtyTwoBytes(token) ?? throw new ArgumentException("Expected a session token.", nameof(token)));
        var proof = SHA256.HashData(Encoding.ASCII.GetBytes("inferno-view-browser-v1\n" + mark));
        return SHA256.HashData(proof);
    }
}
