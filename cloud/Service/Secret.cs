using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace InfernoCloud.Service;

/// <summary>
/// A secret the sign-in service hands out once (#434 B2): a pass, a one-time code, a sign-in's
/// token. It is 256 random bits, given out in base64url without padding; the database keeps its
/// SHA-256 only and finds the row by it. The web server holds a sign-in's token in its cookie and
/// hands the database the same hash.
/// </summary>
/// <param name="Text">The secret as it is given out.</param>
/// <param name="Hash">What the database keeps of it.</param>
public sealed record Secret(string Text, byte[] Hash)
{
    /// <summary>A secret's length: 256 random bits.</summary>
    public const int Bytes = 32;

    /// <summary>A new secret, from the system's cryptographic random source.</summary>
    public static Secret New()
    {
        var bytes = RandomNumberGenerator.GetBytes(Bytes);
        return new Secret(Base64Url.EncodeToString(bytes), SHA256.HashData(bytes));
    }

    /// <summary>The SHA-256 of a secret as it was given out, or null when the text is not one.</summary>
    public static byte[]? HashOf(string text) => ThirtyTwoBytes(text) is { } bytes ? SHA256.HashData(bytes) : null;

    /// <summary>Exactly 32 bytes in base64url without padding, or null when the text is anything else.</summary>
    public static byte[]? ThirtyTwoBytes(string text) =>
        text.Length == Base64Url.GetEncodedLength(Bytes) && Base64Url.IsValid(text) && Base64Url.DecodeFromChars(text) is { Length: Bytes } bytes
            ? bytes
            : null;
}

/// <summary>
/// PKCE with S256 (RFC 7636), as the web app's redirect uses it (#434 B2): the web app keeps a
/// verifier, the sign-in host is handed its challenge, and the token endpoint is handed the
/// verifier with the code.
/// </summary>
public static class Pkce
{
    /// <summary>A challenge as the page sends it: the base64url of a SHA-256 (32 bytes, no padding), or null.</summary>
    public static byte[]? Challenge(string text) => Secret.ThirtyTwoBytes(text);

    /// <summary>
    /// What a verifier's challenge must be, the SHA-256 of its ASCII; null when it is not a
    /// verifier: 43 to 128 characters of letters, digits, <c>-</c>, <c>.</c>, <c>_</c> and <c>~</c>.
    /// </summary>
    public static byte[]? ChallengeOf(string verifier) =>
        verifier.Length is >= 43 and <= 128 && verifier.All(Unreserved) ? SHA256.HashData(Encoding.ASCII.GetBytes(verifier)) : null;

    private static bool Unreserved(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~';
}
