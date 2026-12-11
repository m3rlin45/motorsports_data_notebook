using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using InfernoCloud.Server;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

/// <summary>
/// The web server's client of the sign-in service (#434 B2; stage 4 of slice 4), against planted
/// answers: what it sends, and that anything but the route's answer or its plain refusal is
/// unavailable, never a token and never a refusal.
/// </summary>
public sealed class SignInClientTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly string Code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static readonly string Verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static readonly string Token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>A request as the planted service saw it, its body read before the request was disposed.</summary>
    private sealed record Sent(HttpMethod Method, Uri? Address, string[] Headers, string? ContentType, string Body);

    /// <summary>A sign-in service that answers as planted, and keeps what it was sent.</summary>
    private sealed class Planted(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(
                new Sent(
                    request.Method,
                    request.RequestUri,
                    [.. request.Headers.Select(header => header.Key)],
                    request.Content?.Headers.ContentType?.ToString(),
                    request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)
                )
            );
            return await answer(cancellationToken);
        }
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body, string? mediaType = "application/json")
    {
        var answer = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
        answer.Content.Headers.ContentType = mediaType is null ? null : new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        return answer;
    }

    private static (SignInClient Client, Planted Service) Client(Func<CancellationToken, Task<HttpResponseMessage>> answer, TimeSpan? timeout = null)
    {
        var service = new Planted(answer);
        return (new SignInClient(service, Deployment.Staging, timeout ?? SignInClient.Timeout), service);
    }

    private static (SignInClient Client, Planted Service) Client(Func<HttpResponseMessage> answer) => Client(_ => Task.FromResult(answer()));

    /// <summary>The handler a revision calls the sign-in service through follows no redirect and keeps and sends no cookie.</summary>
    [Fact]
    public void TheNetworksHandlerFollowsNoRedirectAndHoldsNoCookie()
    {
        using var handler = SignInClient.Handler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Equal(TimeSpan.FromSeconds(10), SignInClient.Timeout);
    }

    /// <summary>
    /// A redemption is a POST to the sign-in origin's token route with exactly the code and the
    /// verifier as JSON, no <c>Origin</c> and no cookie; the token it answers is handed back.
    /// </summary>
    [Fact]
    public async Task ARedemptionSendsTheCodeAndTheVerifierAndHandsBackTheToken()
    {
        var (client, service) = Client(() => Answer(HttpStatusCode.OK, $$"""{"token":"{{Token}}"}"""));
        using var _ = client;

        var answer = await client.RedeemAsync(Code, Verifier, Cancel);

        Assert.Equal(new SignInCall<string>.Done(Token), answer);
        var sent = Assert.Single(service.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal(new Uri("https://auth.staging.inferno.racing/server/token"), sent.Address);
        Assert.DoesNotContain("Origin", sent.Headers, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cookie", sent.Headers, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(ApiRoutes.WriteHeader, sent.Headers, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("application/json", sent.ContentType);
        Assert.Equal($$"""{"code":"{{Code}}","verifier":"{{Verifier}}"}""", sent.Body);
    }

    /// <summary>Ending a sign-in is a POST of exactly the token to the revoke route; the service's empty answer is done.</summary>
    [Fact]
    public async Task EndingSendsTheToken()
    {
        var (client, service) = Client(() => Answer(HttpStatusCode.OK, "{}"));
        using var _ = client;

        var answer = await client.EndAsync(Token, Cancel);

        Assert.IsType<SignInCall<Nothing>.Done>(answer);
        var sent = Assert.Single(service.Requests);
        Assert.Equal((HttpMethod.Post, "https://auth.staging.inferno.racing/server/revoke"), (sent.Method, sent.Address!.ToString()));
        Assert.DoesNotContain("Origin", sent.Headers, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cookie", sent.Headers, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("application/json", sent.ContentType);
        Assert.Equal($$"""{"token":"{{Token}}"}""", sent.Body);
    }

    /// <summary>The service's plain refusal of a code is a refusal; of the web server's own token it is not an answer.</summary>
    [Fact]
    public async Task ThePlainRefusalRefusesACodeAndIsUnavailableForAToken()
    {
        var (client, _) = Client(() => Answer(HttpStatusCode.BadRequest, """{"error":"refused"}"""));
        using var __ = client;

        Assert.Same(SignInCall<string>.Refused.Instance, await client.RedeemAsync(Code, Verifier, Cancel));
        Assert.Equal(
            new SignInCall<Nothing>.Unavailable("the sign-in service refused the token at /server/revoke"),
            await client.EndAsync(Token, Cancel)
        );
    }

    public static readonly TheoryData<string, int, string, string?> NotAnAnswer = new()
    {
        { "a redirect", 302, """{"token":"{token}"}""", "application/json" },
        { "a redirect with no body", 307, "", null },
        { "a server error", 500, """{"error":"unavailable"}""", "application/json" },
        { "unavailable", 503, """{"error":"unavailable"}""", "application/json" },
        { "forbidden", 403, """{"error":"forbidden"}""", "application/json" },
        { "not found", 404, "", null },
        { "a 400 that is not the refusal", 400, """{"error":"forbidden"}""", "application/json" },
        { "a 400 with more", 400, """{"error":"refused","why":"x"}""", "application/json" },
        { "a 400 as text", 400, """{"error":"refused"}""", "text/plain" },
        { "a 201", 201, """{"token":"{token}"}""", "application/json" },
        { "a token as text", 200, """{"token":"{token}"}""", "text/plain" },
        { "a token with no media type", 200, """{"token":"{token}"}""", null },
        { "a token and more", 200, """{"token":"{token}","team":"x"}""", "application/json" },
        { "a token twice", 200, """{"token":"{token}","token":"{token}"}""", "application/json" },
        { "a token of another case", 200, """{"Token":"{token}"}""", "application/json" },
        { "a null token", 200, """{"token":null}""", "application/json" },
        { "no token", 200, "{}", "application/json" },
        { "a token too short", 200, """{"token":"{short}"}""", "application/json" },
        { "a token padded", 200, """{"token":"{token}="}""", "application/json" },
        { "a token in base64", 200, """{"token":"{base64}"}""", "application/json" },
        { "a token too long", 200, """{"token":"{long}"}""", "application/json" },
        { "not JSON", 200, "{token", "application/json" },
        { "an answer over the cap", 200, """{"token":"{token}"}{pad}""", "application/json" },
    };

    /// <summary>
    /// Anything but the route's answer or the plain refusal is unavailable: never a token, never a
    /// refusal; and what is said of it in the log names no code, verifier or token.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotAnAnswer))]
    public async Task AnythingButTheRoutesAnswerIsUnavailable(string what, int status, string body, string? mediaType)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var filled = body.Replace("{token}", token)
            .Replace("{short}", token[..42])
            .Replace("{base64}", Convert.ToBase64String(Base64Url.DecodeFromChars(token)).Replace('/', '+'))
            .Replace("{long}", Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(33)))
            .Replace("{pad}", new string(' ', StrictJson.MaxBodyBytes));
        var (client, _) = Client(() => Answer((HttpStatusCode)status, filled, mediaType));
        using var __ = client;

        var answer = await client.RedeemAsync(Code, Verifier, Cancel);

        var unavailable = Assert.IsType<SignInCall<string>.Unavailable>(answer);
        Assert.DoesNotContain(token, unavailable.Why);
        Assert.DoesNotContain(Code, unavailable.Why);
        Assert.DoesNotContain(Verifier, unavailable.Why);
        if (filled != "{}")
        {
            // The revoke route's own answer is the empty object, which is what "no token" is.
            Assert.IsType<SignInCall<Nothing>.Unavailable>(await client.EndAsync(Token, Cancel));
        }

        _ = what;
    }

    /// <summary>A service that does not answer within the call's limit is unavailable, well before the request is given up.</summary>
    [Fact]
    public async Task AServiceThatDoesNotAnswerInTimeIsUnavailable()
    {
        var (client, _) = Client(async cancel =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancel);
            throw new InvalidOperationException("unreachable");
        }, TimeSpan.FromMilliseconds(200));
        using var __ = client;

        var answer = await client.RedeemAsync(Code, Verifier, Cancel);

        Assert.Equal(new SignInCall<string>.Unavailable("the sign-in service did not answer /server/token within 0.2 s"), answer);
    }

    /// <summary>A service whose answer stops partway (headers in time, the body not) is unavailable too: the limit covers the whole call.</summary>
    [Fact]
    public async Task AnAnswerWhoseBodyDoesNotArriveInTimeIsUnavailable()
    {
        var (client, _) = Client(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new Stalled() }), TimeSpan.FromMilliseconds(200));
        using var __ = client;

        Assert.Equal(
            new SignInCall<string>.Unavailable("the sign-in service did not answer /server/token within 0.2 s"),
            await client.RedeemAsync(Code, Verifier, Cancel)
        );
    }

    /// <summary>A service that cannot be reached, or whose connection breaks while it answers, is unavailable.</summary>
    [Fact]
    public async Task AServiceThatCannotBeReachedOrBreaksOffIsUnavailable()
    {
        var (refused, _) = Client(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (auth.staging.inferno.racing:443)"));
        using (refused)
        {
            Assert.Equal(
                new SignInCall<string>.Unavailable(
                    "the sign-in service could not be reached at /server/token (ConnectionError: Connection refused (auth.staging.inferno.racing:443))"
                ),
                await refused.RedeemAsync(Code, Verifier, Cancel)
            );
        }

        var (broken, _) = Client(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new Broken() });
        using (broken)
        {
            var answer = Assert.IsType<SignInCall<string>.Unavailable>(await broken.RedeemAsync(Code, Verifier, Cancel));
            Assert.StartsWith("the sign-in service's answer at /server/token broke off", answer.Why);
        }
    }

    /// <summary>A request given up is given up: the call cancels, rather than answer unavailable.</summary>
    [Fact]
    public async Task ARequestGivenUpCancelsTheCall()
    {
        using var given = new CancellationTokenSource();
        var (client, _) = Client(async cancel =>
        {
            await given.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancel);
            throw new InvalidOperationException("unreachable");
        });
        using var __ = client;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RedeemAsync(Code, Verifier, given.Token));
    }

    /// <summary>A body that sends its JSON's media type and then nothing.</summary>
    private sealed class Stalled : HttpContent
    {
        public Stalled() => Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => Task.FromResult<Stream>(new Waiting());

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.Delay(Timeout.InfiniteTimeSpan);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A body that sends its JSON's media type and then breaks.</summary>
    private sealed class Broken : HttpContent
    {
        public Broken() => Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => Task.FromResult<Stream>(new Failing());

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new IOException("planted: the connection broke");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A stream whose read waits until it is cancelled.</summary>
    private sealed class Waiting : Unreadable
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    /// <summary>A stream whose read fails as a broken connection does.</summary>
    private sealed class Failing : Unreadable
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("planted: the connection broke"));
    }

    private abstract class Unreadable : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
