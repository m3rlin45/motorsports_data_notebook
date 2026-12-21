using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public interface ISignInService
{
    Task<SignInCall<string>> RedeemAsync(string code, string verifier, CancellationToken cancel);

    Task<SignInCall<Nothing>> EndAsync(string token, CancellationToken cancel);
}

public abstract record SignInCall<T>
{
    private SignInCall() { }

    public sealed record Done(T Answer) : SignInCall<T>;

    public sealed record Refused : SignInCall<T>
    {
        private Refused() { }

        public static Refused Instance { get; } = new();
    }

    public sealed record Unavailable(string Why) : SignInCall<T>;
}

public sealed class SignInClient : ISignInService, IDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient client;
    private readonly TimeSpan timeout;

    public SignInClient(Deployment deployment)
        : this(Handler(), deployment, Timeout) { }

    public SignInClient(HttpMessageHandler handler, Deployment deployment, TimeSpan timeout)
    {
        client = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri(deployment.SignInOrigin),
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        this.timeout = timeout;
    }

    public static SocketsHttpHandler Handler() =>
        new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

    public async Task<SignInCall<string>> RedeemAsync(string code, string verifier, CancellationToken cancel) =>
        await CallAsync(ApiRoutes.TokenPath, new TokenRequest(code, verifier), ApiJson.Strict.TokenRequest, ApiJson.Strict.TokenAnswer, cancel) switch
        {
            SignInCall<TokenAnswer>.Done { Answer.Token: var token } when Secret.ThirtyTwoBytes(token) is not null => new SignInCall<string>.Done(token),
            SignInCall<TokenAnswer>.Done => new SignInCall<string>.Unavailable($"the sign-in service's token at {ApiRoutes.TokenPath} is not 32 bytes in base64url"),
            SignInCall<TokenAnswer>.Refused => SignInCall<string>.Refused.Instance,
            SignInCall<TokenAnswer>.Unavailable unavailable => new SignInCall<string>.Unavailable(unavailable.Why),
            var other => throw new InvalidOperationException($"A call to the sign-in service ended as {other.GetType().Name}."),
        };

    public async Task<SignInCall<Nothing>> EndAsync(string token, CancellationToken cancel) =>
        await CallAsync(ApiRoutes.RevokePath, new RevokeRequest(token), ApiJson.Strict.RevokeRequest, ApiJson.Strict.Nothing, cancel) switch
        {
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
            return new SignInCall<TAnswer>.Unavailable($"the sign-in service did not answer {path} within {timeout.TotalSeconds:0.###} s");
        }
        catch (HttpRequestException failed)
        {
            return new SignInCall<TAnswer>.Unavailable($"the sign-in service could not be reached at {path} ({failed.HttpRequestError}: {failed.Message})");
        }
        catch (IOException failed)
        {
            return new SignInCall<TAnswer>.Unavailable($"the sign-in service's answer at {path} broke off ({failed.Message})");
        }
    }

    public void Dispose() => client.Dispose();
}
