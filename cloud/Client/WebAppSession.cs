using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace InfernoCloud.Client;

/// <summary>
/// A session of the web app, as a tab of a browser holds one: the cookie in the client that made it,
/// and the mark that every request of the session sends beside it. Each session has a client of its own.
/// </summary>
public sealed class WebAppSession
{
    public const string MarkHeader = "X-Inferno-Session";

    private readonly ServiceClient service;
    private readonly Hidden mark;

    private WebAppSession(ServiceClient service, Hidden mark)
    {
        this.service = service;
        this.mark = mark;
    }

    /// <summary>The verifier the web app keeps, and the challenge a code is made with (<see cref="SignInCalls.MakeCodeAsync"/>).</summary>
    public static (Hidden Verifier, string Challenge) NewVerifier()
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (new Hidden(verifier), Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static async Task<WebAppSession> CreateAsync(ServiceClient service, Hidden code, Hidden verifier, CancellationToken cancel) =>
        new(
            service,
            (
                await service.PostAsync(
                    "/api/session/create",
                    new CodeToRedeem(code, verifier),
                    ClientJson.Default.CodeToRedeem,
                    ClientJson.Default.MarkGiven,
                    cancel
                )
            ).Mark
        );

    public Task<SessionRead> ReadAsync(CancellationToken cancel) =>
        service.PostAsync("/api/session/read", new Empty(), ClientJson.Default.Empty, ClientJson.Default.SessionRead, cancel, (MarkHeader, mark));

    public Task EndAsync(CancellationToken cancel) =>
        service.PostAsync("/api/session/end", new Empty(), ClientJson.Default.Empty, ClientJson.Default.Empty, cancel, (MarkHeader, mark));
}

public sealed record SessionRead(TeamOfSession Team, string Role);

public sealed record TeamOfSession(Guid Id, string Name);

internal sealed record CodeToRedeem(Hidden Code, Hidden Verifier);

internal sealed record MarkGiven(Hidden Mark);
