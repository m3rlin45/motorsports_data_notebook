using System.Security.Cryptography;
using System.Text;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Http;

namespace InfernoCloud.Server;

public static class Session
{
    public const string CookieName = "__session";

    public const string MarkHeader = "X-Inferno-Session";

    public const int MaxAge = 90 * 24 * 60 * 60;

    /// <summary>
    /// The <c>Set-Cookie</c> value that keeps <paramref name="token"/>: for every path of the web
    /// app's own host and no other (never a <c>Domain</c>), out of the page's reach, over HTTPS
    /// only, and not sent with another site's cross-site request.
    /// </summary>
    public static string Cookie(string token) => $"{CookieName}={token}; Path=/; Max-Age={MaxAge}; HttpOnly; Secure; SameSite=Lax";

    public const string Cleared = CookieName + "=; Path=/; Max-Age=0; HttpOnly; Secure; SameSite=Lax";

    /// <summary>
    /// The mark of a token: base64url without padding of
    /// SHA-256(<c>"inferno-session-mark-v1\n"</c> || the token's 32 bytes), 43 characters. It is not
    /// the hash the database keeps (the SHA-256 of the 32 bytes alone).
    /// </summary>
    public static string MarkOf(ReadOnlySpan<byte> token) => SessionSecrets.MarkOf(token);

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

    public abstract record Held
    {
        private Held() { }

        public sealed record Token(string Text, byte[] Bytes) : Held;

        public sealed record None(string Why, bool Several = false) : Held;
    }
}
