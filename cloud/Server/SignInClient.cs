using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

/// <summary>
/// The sign-in service, as the web server calls it (#434 B2): a code redeemed for a sign-in's
/// token, and a sign-in ended. PKCE is the proof; the web server holds no credential for the
/// sign-in service. The routes take it as an injected service, so that a test can host both
/// services in one process, or put one that fails in its place.
/// </summary>
public interface ISignInService
{
    /// <summary>The one-time code and its PKCE verifier, redeemed for the sign-in's token.</summary>
    /// <returns>The token (32 bytes in base64url); refused (the code or the verifier); or unavailable.</returns>
    Task<SignInCall<string>> RedeemAsync(string code, string verifier, CancellationToken cancel);

    /// <summary>The sign-in a token names, ended; the same answer whether or not it named a live one.</summary>
    /// <returns>Done, or unavailable.</returns>
    Task<SignInCall<Nothing>> EndAsync(string token, CancellationToken cancel);
}

/// <summary>What came of a call to the sign-in service.</summary>
/// <typeparam name="T">What it answers when it is done.</typeparam>
public abstract record SignInCall<T>
{
    private SignInCall() { }

    /// <summary>It answered as asked.</summary>
    public sealed record Done(T Answer) : SignInCall<T>;

    /// <summary>It refused what it was handed, with its plain refusal (400).</summary>
    public sealed record Refused : SignInCall<T>
    {
        private Refused() { }

        /// <summary>The one value.</summary>
        public static Refused Instance { get; } = new();
    }

    /// <summary>
    /// It could not be reached, did not answer in time, or answered anything but the route's
    /// answer or its refusal.
    /// </summary>
    /// <param name="Why">For the web server's log: never a token, a code or a verifier.</param>
    public sealed record Unavailable(string Why) : SignInCall<T>;
}

/// <summary>
/// The sign-in service over HTTP: <c>POST</c> to its server routes (<see cref="ApiRoutes.TokenPath"/>,
/// <see cref="ApiRoutes.RevokePath"/>) at the sign-in origin of the compiled table (in staging,
/// through Hosting). No <c>Origin</c> header and no cookie are sent, no redirect is followed, a
/// call has <see cref="Timeout"/> from start to the end of its answer, and the answer is read
/// strictly: at most <see cref="StrictJson.MaxBodyBytes"/>, JSON, exactly the properties expected.
/// Nothing is logged here.
/// </summary>
public sealed class SignInClient : ISignInService, IDisposable
{
    /// <summary>The longest a call may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient client;
    private readonly TimeSpan timeout;

    /// <summary>The sign-in service of <paramref name="deployment"/>, over the network.</summary>
    public SignInClient(Deployment deployment)
        : this(Handler(), deployment, Timeout) { }

    /// <summary>The sign-in service of <paramref name="deployment"/>, through <paramref name="handler"/>.</summary>
    /// <param name="handler">What sends a request: the network's (<see cref="Handler"/>), or a test's.</param>
    /// <param name="deployment">The environment, whose sign-in origin the calls go to.</param>
    /// <param name="timeout">The longest a call may take.</param>
    public SignInClient(HttpMessageHandler handler, Deployment deployment, TimeSpan timeout)
    {
        client = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri(deployment.SignInOrigin),
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        this.timeout = timeout;
    }

    /// <summary>The network's handler: no redirect followed, no cookie kept or sent.</summary>
    public static SocketsHttpHandler Handler() =>
        new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

    /// <inheritdoc/>
    public async Task<SignInCall<string>> RedeemAsync(string code, string verifier, CancellationToken cancel) =>
        await CallAsync(ApiRoutes.TokenPath, new TokenRequest(code, verifier), ApiJson.Strict.TokenRequest, ApiJson.Strict.TokenAnswer, cancel) switch
        {
            SignInCall<TokenAnswer>.Done { Answer.Token: var token } when Secret.ThirtyTwoBytes(token) is not null => new SignInCall<string>.Done(token),
            SignInCall<TokenAnswer>.Done => new SignInCall<string>.Unavailable($"the sign-in service's token at {ApiRoutes.TokenPath} is not 32 bytes in base64url"),
            SignInCall<TokenAnswer>.Refused => SignInCall<string>.Refused.Instance,
            SignInCall<TokenAnswer>.Unavailable unavailable => new SignInCall<string>.Unavailable(unavailable.Why),
            var other => throw new InvalidOperationException($"A call to the sign-in service ended as {other.GetType().Name}."),
        };

    /// <inheritdoc/>
    public async Task<SignInCall<Nothing>> EndAsync(string token, CancellationToken cancel) =>
        await CallAsync(ApiRoutes.RevokePath, new RevokeRequest(token), ApiJson.Strict.RevokeRequest, ApiJson.Strict.Nothing, cancel) switch
        {
            // The token was the web server's own and 32 bytes: a refusal of it is not an answer.
            SignInCall<Nothing>.Refused => new SignInCall<Nothing>.Unavailable($"the sign-in service refused the token at {ApiRoutes.RevokePath}"),
            var answer => answer,
        };

    private async Task<SignInCall<TAnswer>> CallAsync<TRequest, TAnswer>(
        string path,
        TRequest body,
        JsonTypeInfo<TRequest> requestType,
        JsonTypeInfo<TAnswer> answerType,
        CancellationToken cancel
    )
        where TAnswer : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, requestType));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var status = (int)response.StatusCode;
            if (response.Content.Headers.ContentType?.MediaType != "application/json")
            {
                return new SignInCall<TAnswer>.Unavailable($"the sign-in service answered {path} with {status} and no JSON");
            }

            await using var answer = await response.Content.ReadAsStreamAsync(limit.Token);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => await StrictJson.ReadAsync(answer, answerType, limit.Token) is { } done
                    ? new SignInCall<TAnswer>.Done(done)
                    : new SignInCall<TAnswer>.Unavailable($"the sign-in service's answer at {path} is not the route's JSON"),
                HttpStatusCode.BadRequest => await StrictJson.ReadAsync(answer, ApiJson.Strict.Refusal, limit.Token) == Refusal.Refused
                    ? SignInCall<TAnswer>.Refused.Instance
                    : new SignInCall<TAnswer>.Unavailable($"the sign-in service answered {path} with 400 and not its refusal"),
                _ => new SignInCall<TAnswer>.Unavailable($"the sign-in service answered {path} with {status}"),
            };
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            // The call's own limit, not the request's: a request given up still cancels.
            return new SignInCall<TAnswer>.Unavailable($"the sign-in service did not answer {path} within {timeout.TotalSeconds:0.###} s");
        }
        catch (HttpRequestException failed)
        {
            return new SignInCall<TAnswer>.Unavailable($"the sign-in service could not be reached at {path} ({failed.HttpRequestError}: {failed.Message})");
        }
        catch (IOException failed)
        {
            // The connection broke while the answer was read.
            return new SignInCall<TAnswer>.Unavailable($"the sign-in service's answer at {path} broke off ({failed.Message})");
        }
    }

    /// <inheritdoc/>
    public void Dispose() => client.Dispose();
}
