using System.Buffers.Text;
using System.Security.Cryptography;

namespace InfernoCloud.SignIn;

/// <summary>
/// An invitation's link (#434 B2, B9; #443 K3.3; #433 ruling 101): <c>&lt;web origin&gt;/invited#&lt;team&gt;.&lt;token&gt;</c>,
/// the team's id and the token in base64url. The two are after <c>#</c>, which a browser does not
/// send, so that neither reaches a server's log. The web app's page starts a sign-in and sends the
/// browser on to the invitation page of the sign-in host its own table names (never a server's
/// answer) with those values and the challenge and state in its fragment. The sign-in host's
/// page hands the team and token to the sign-in service. The database keeps the token's hash
/// only (<see cref="Hash"/>), found within its team.
/// </summary>
/// <param name="Team">The team the invitation is to.</param>
/// <param name="Token">The token: <see cref="TokenBytes"/> random bytes.</param>
public sealed record InvitationLink(Guid Team, byte[] Token)
{
    public const int TokenBytes = 32;

    public const string Path = "/invited";

    public static byte[] NewToken() => RandomNumberGenerator.GetBytes(TokenBytes);

    public byte[] Hash => HashOf(Token);

    public static byte[] HashOf(ReadOnlySpan<byte> token) => SHA256.HashData(token);

    public string At(string webOrigin) => $"{webOrigin}{Path}#{Fragment}";

    public string Fragment => $"{Team:D}.{Base64Url.EncodeToString(Token)}";

    public static InvitationLink? FromFragment(string fragment)
    {
        var dot = fragment.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? null : From(fragment[..dot], fragment[(dot + 1)..]);
    }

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
