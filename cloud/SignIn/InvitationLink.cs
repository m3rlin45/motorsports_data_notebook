using System.Buffers.Text;
using System.Security.Cryptography;

namespace InfernoCloud.SignIn;

/// <summary>
/// An invitation's link (#434 B2, B9; #443 K3.3): <c>&lt;sign-in origin&gt;/invitation#&lt;team&gt;.&lt;token&gt;</c>,
/// the team's id and the token in base64url. The two are after <c>#</c>, which a browser does not
/// send, so that neither reaches a server's log; the page hands them to the sign-in service. The
/// database keeps the token's hash only (<see cref="Hash"/>), found within its team.
/// </summary>
/// <param name="Team">The team the invitation is to.</param>
/// <param name="Token">The token: <see cref="TokenBytes"/> random bytes.</param>
public sealed record InvitationLink(Guid Team, byte[] Token)
{
    /// <summary>A token's length: 256 random bits.</summary>
    public const int TokenBytes = 32;

    /// <summary>The path of the sign-in host's page that takes an invitation.</summary>
    public const string Path = "/invitation";

    /// <summary>A new token, from the system's cryptographic random source.</summary>
    public static byte[] NewToken() => RandomNumberGenerator.GetBytes(TokenBytes);

    /// <summary>What the database keeps of the token: its SHA-256.</summary>
    public byte[] Hash => HashOf(Token);

    /// <summary>What the database keeps of a token: its SHA-256.</summary>
    public static byte[] HashOf(ReadOnlySpan<byte> token) => SHA256.HashData(token);

    /// <summary>The link on the sign-in host at <paramref name="signInOrigin"/>.</summary>
    public string At(string signInOrigin) => $"{signInOrigin}{Path}#{Fragment}";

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
        if (dot < 0 || !Guid.TryParseExact(fragment[..dot], "D", out var team))
        {
            return null;
        }

        var text = fragment[(dot + 1)..];
        if (text.Length != Base64Url.GetEncodedLength(TokenBytes) || !Base64Url.IsValid(text))
        {
            return null;
        }

        var token = Base64Url.DecodeFromChars(text);
        return token.Length == TokenBytes ? new InvitationLink(team, token) : null;
    }
}
