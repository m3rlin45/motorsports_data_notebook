using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace InfernoCloud.Service;

// A secret the sign-in service hands out once (#434 B2): a pass, a one-time code, a sign-in's token. It is 256
// random bits, given out in base64url without padding; the database keeps its SHA-256 only and finds the row by
// it. The web server holds a sign-in's token in its cookie and hands the database the same hash.
public sealed record Secret(string Text, byte[] Hash)
{
    public const int Bytes = 32;

    public static Secret New()
    {
        var bytes = RandomNumberGenerator.GetBytes(Bytes);
        return new Secret(Base64Url.EncodeToString(bytes), SHA256.HashData(bytes));
    }

    public static byte[]? HashOf(string text) => ThirtyTwoBytes(text) is { } bytes ? SHA256.HashData(bytes) : null;

    public static byte[]? ThirtyTwoBytes(string text) =>
        text.Length == Base64Url.GetEncodedLength(Bytes) && Base64Url.IsValid(text) && Base64Url.DecodeFromChars(text) is { Length: Bytes } bytes
            ? bytes
            : null;
}

public static class Pkce
{
    public static byte[]? Challenge(string text) => Secret.ThirtyTwoBytes(text);

    public static byte[]? ChallengeOf(string verifier) =>
        verifier.Length is >= 43 and <= 128 && verifier.All(Unreserved) ? SHA256.HashData(Encoding.ASCII.GetBytes(verifier)) : null;

    private static bool Unreserved(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~';
}
