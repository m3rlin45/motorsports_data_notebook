using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Http;

namespace InfernoCloud.Server;

/// <summary>
/// The web app's session (#434 B2; #433, ruling 83): the sign-in's token in the <c>__session</c>
/// cookie and nothing else in it, and a mark made from the token that the page keeps and sends
/// with every request. A cookie that does not answer to the request's mark is refused: a host
/// beside ours under <c>inferno.racing</c> can write <c>__session</c>, and its cookie is then not
/// followed. Nothing in the cookie is signed or encrypted, so no key ring is needed.
/// </summary>
public static class Session
{
    /// <summary>The cookie's name: the one cookie Hosting passes on to a service.</summary>
    public const string CookieName = "__session";

    /// <summary>The header the page sends the mark in.</summary>
    public const string MarkHeader = "X-Inferno-Session";

    /// <summary>How long the browser keeps the cookie, in seconds: 90 days, a sign-in's longest life.</summary>
    public const int MaxAge = 90 * 24 * 60 * 60;

    /// <summary>What the mark is made from, before the token's bytes.</summary>
    private static readonly byte[] MarkPrefix = "inferno-session-mark-v1\n"u8.ToArray();

    /// <summary>
    /// The <c>Set-Cookie</c> value that keeps <paramref name="token"/>: for every path of the web
    /// app's own host and no other (never a <c>Domain</c>), out of the page's reach, over HTTPS
    /// only, and not sent with another site's cross-site request.
    /// </summary>
    public static string Cookie(string token) => $"{CookieName}={token}; Path=/; Max-Age={MaxAge}; HttpOnly; Secure; SameSite=Lax";

    /// <summary>The <c>Set-Cookie</c> value that clears the cookie.</summary>
    public const string Cleared = CookieName + "=; Path=/; Max-Age=0; HttpOnly; Secure; SameSite=Lax";

    /// <summary>
    /// The mark of a token: base64url without padding of
    /// SHA-256(<c>"inferno-session-mark-v1\n"</c> || the token's 32 bytes), 43 characters. It is not
    /// the hash the database keeps (the SHA-256 of the 32 bytes alone).
    /// </summary>
    public static string MarkOf(ReadOnlySpan<byte> token)
    {
        var input = new byte[MarkPrefix.Length + token.Length];
        MarkPrefix.CopyTo(input, 0);
        token.CopyTo(input.AsSpan(MarkPrefix.Length));
        return Base64Url.EncodeToString(SHA256.HashData(input));
    }

    /// <summary>
    /// The request's session: its one <c>__session</c> cookie, a token, answering to the request's
    /// one mark; or why there is none, for the log (never a value).
    /// </summary>
    /// <remarks>
    /// The cookies are read from the raw <c>Cookie</c> lines, by their exact name: the framework's
    /// collection keeps one of two cookies of a name and matches names whatever their case, so it
    /// cannot say there were two.
    /// </remarks>
    public static Held Read(HttpRequest request)
    {
        var cookies = request
            .Headers.Cookie.SelectMany(line => (line ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0].Trim() == CookieName)
            .Select(pair => pair[1].Trim())
            .ToList();
        if (cookies.Count == 0)
        {
            return new Held.None("no session cookie");
        }

        if (cookies.Count > 1)
        {
            return new Held.None("more than one session cookie", Several: true);
        }

        if (Secret.ThirtyTwoBytes(cookies[0]) is not { } token)
        {
            return new Held.None("the session cookie is not a token");
        }

        var marks = request.Headers[MarkHeader];
        if (marks.Count == 0)
        {
            return new Held.None("no mark");
        }

        if (marks is not [{ } mark])
        {
            return new Held.None("more than one mark");
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(mark), Encoding.ASCII.GetBytes(MarkOf(token)))
            ? new Held.Token(cookies[0], token)
            : new Held.None("the mark is not the cookie's");
    }

    /// <summary>What a request holds of a session.</summary>
    public abstract record Held
    {
        private Held() { }

        /// <summary>A token, its cookie answering to the request's mark.</summary>
        /// <param name="Text">The token as the cookie holds it.</param>
        /// <param name="Bytes">Its 32 bytes.</param>
        public sealed record Token(string Text, byte[] Bytes) : Held;

        /// <summary>No session, and why, for the log.</summary>
        /// <param name="Why">Why, for the log (never a value).</param>
        /// <param name="Several">
        /// More than one <c>__session</c> arrived: one at least was written by another host under the
        /// domain, since this server writes one, for <c>Path=/</c> alone.
        /// </param>
        public sealed record None(string Why, bool Several = false) : Held;
    }
}
