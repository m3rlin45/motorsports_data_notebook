using System.Buffers.Text;
using System.Security.Cryptography;

namespace InfernoCloud.SignIn;

/// <summary>
/// An invitation's link (#434 B2, B9; #443 K3.3; #433 ruling 101): <c>&lt;web origin&gt;/invited#&lt;team&gt;.&lt;token&gt;</c>,
/// the team's id and the token in base64url. The two are after <c>#</c>, which a browser does not
/// send, so that neither reaches a server's log. The web app's page starts a sign-in and sends the
/// browser on to the invitation page of the sign-in host its own table names (never a server's
/// answer) with the two in its fragment, keeping nothing and sending nothing to the web app's
/// server; that page hands them to the sign-in service. A link
/// on the sign-in host itself (<c>/invitation#&lt;team&gt;.&lt;token&gt;</c>, as mailed before) still enrols. The
/// database keeps the token's hash only (<see cref="Hash"/>), found within its team.
/// </summary>
/// <param name="Team">The team the invitation is to.</param>
/// <param name="Token">The token: <see cref="TokenBytes"/> random bytes.</param>
public sealed record InvitationLink(Guid Team, byte[] Token)
{
    /// <summary>A token's length: 256 random bits.</summary>
    public const int TokenBytes = 32;

    /// <summary>The path of the web app's page that a link opens.</summary>
    public const string Path = "/invited";

    /// <summary>A new token, from the system's cryptographic random source.</summary>
    public static byte[] NewToken() => RandomNumberGenerator.GetBytes(TokenBytes);

    /// <summary>What the database keeps of the token: its SHA-256.</summary>
    public byte[] Hash => HashOf(Token);

    /// <summary>What the database keeps of a token: its SHA-256.</summary>
    public static byte[] HashOf(ReadOnlySpan<byte> token) => SHA256.HashData(token);

    /// <summary>The link on the web app at <paramref name="webOrigin"/>.</summary>
    public string At(string webOrigin) => $"{webOrigin}{Path}#{Fragment}";

    /// <summary>What follows <c>#</c>.</summary>
    public string Fragment => $"{Team:D}.{Base64Url.EncodeToString(Token)}";

    /// <summary>
    /// The team and the token a link's fragment carries, or null when it carries none: a team's id
    /// in its usual form, a dot, and exactly <see cref="TokenBytes"/> bytes in base64url without
    /// padding.
    /// </summary>
    public static InvitationLink? FromFragment(string fragment)
    {
        var dot = fragment.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? null : From(fragment[..dot], fragment[(dot + 1)..]);
    }

    /// <summary>
    /// The team and the token as the invitation's page sends them, apart (what the fragment holds
    /// on either side of its dot), or null when they are not a link's.
    /// </summary>
    public static InvitationLink? From(string team, string token)
    {
        if (!Guid.TryParseExact(team, "D", out var id))
        {
            return null;
        }

        if (token.Length != Base64Url.GetEncodedLength(TokenBytes) || !Base64Url.IsValid(token))
        {
            return null;
        }

        var bytes = Base64Url.DecodeFromChars(token);
        return bytes.Length == TokenBytes ? new InvitationLink(id, bytes) : null;
    }
}
