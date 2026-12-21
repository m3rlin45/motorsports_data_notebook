using System.Net;
using System.Text;
using System.Text.Json;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

internal sealed class PlantedResend : HttpMessageHandler
{
    public const string SecretName = "projects/inferno-racing-staging/secrets/resend-api-key";

    public static MailKeySecret Secret { get; } = MailKeySecret.From(name => name == MailKeySecret.Variable ? SecretName : null)!;

    public const string FirstKey = "re_Planted1_kEy0aBcDeFgHiJkLmNoPqRsTuV";

    public const string SecondKey = "re_Planted2_kEy9zYxWvUtSrQpOnMlKjIhGfE";

    public const string Words = "free text the far end wrote";

    public static string SecretAddress => $"{ResendMail.SecretManager}{SecretName}/versions/latest:access";

    public sealed record Request(HttpMethod Method, string Address, string? Authorization, string? Flavor, string? UserAgent, string? ContentType, string Body);

    public List<Request> Requests { get; } = [];

    public string Stored { get; set; } = FirstKey;

    public HashSet<string> Live { get; } = [FirstKey, SecondKey];

    public bool SendOnly { get; set; } = true;

    public HashSet<string> Verified { get; } = [Domain(Deployment.Staging.SenderAddress), Domain(Deployment.Production.SenderAddress)];

    public string? KeyDomain { get; set; } = Domain(Deployment.Staging.SenderAddress);

    public Func<Request, HttpResponseMessage?> Plant { get; set; } = _ => null;

    public Func<Request, bool> Hang { get; set; } = _ => false;

    // The time a sender's calls to the far side are limited by (`ResendMail`'s clock): it moves only when a test
    // moves it, so a call that is answered never loses to its limit, however slowly the machine runs it, and one
    // that hangs is past its limit when the test says so.
    public ManualClock Clock { get; } = new(DateTimeOffset.UnixEpoch);

    public Func<Request, Exception?> Throw { get; set; } = _ => null;

    private int metadataTokens;
    private int sent;

    private readonly SemaphoreSlim held = new(0);

    public Task HeldAsync(CancellationToken cancel) => held.WaitAsync(cancel);

    public async Task OutwaitAsync(Task call, TimeSpan limit, CancellationToken cancel)
    {
        while (!call.IsCompleted)
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var holding = HeldAsync(ended.Token);
            if (await Task.WhenAny(holding, call) == holding)
            {
                await holding;
                Clock.Advance(limit);
            }
            else
            {
                await ended.CancelAsync();
            }
        }
    }

    public int To(string address) => Requests.Count(request => request.Address == address);

    public static string Domain(string address) => address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..];

    public static string Data(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var seen = new Request(
            request.Method,
            request.RequestUri!.AbsoluteUri,
            request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("Metadata-Flavor", out var flavor) ? string.Join(",", flavor) : null,
            request.Headers.TryGetValues("User-Agent", out var agent) ? string.Join(" ", agent) : null,
            request.Content?.Headers.ContentType?.ToString(),
            request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)
        );
        Requests.Add(seen);
        if (Hang(seen))
        {
            var hanging = Task.Delay(Timeout.Infinite, cancellationToken);
            held.Release();
            await hanging;
        }

        if (Throw(seen) is { } thrown)
        {
            throw thrown;
        }

        return Plant(seen) ?? Documented(seen);
    }

    private HttpResponseMessage Documented(Request seen)
    {
        if (seen.Address == ResendMail.MetadataToken && seen.Method == HttpMethod.Get)
        {
            return Answer(HttpStatusCode.OK, $$"""{"access_token":"metadata-token-{{++metadataTokens}}","expires_in":3599,"token_type":"Bearer"}""");
        }

        if (seen.Address == SecretAddress && seen.Method == HttpMethod.Get)
        {
            return seen.Authorization?.StartsWith("Bearer metadata-token-", StringComparison.Ordinal) == true
                ? Answer(
                    HttpStatusCode.OK,
                    $$$"""{"name":"projects/123456789012/secrets/resend-api-key/versions/2","payload":{"data":"{{{Data(Stored)}}}","dataCrc32c":"2834092541"}}"""
                )
                : Answer(HttpStatusCode.Unauthorized, $$$"""{"error":{"code":401,"message":"{{{Words}}}","status":"UNAUTHENTICATED"}}""");
        }

        var key = seen.Authorization is { } authorization && authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? authorization["Bearer ".Length..] : null;
        if (seen.Address == ResendMail.Emails && seen.Method == HttpMethod.Post)
        {
            if (key is null || !Live.Contains(key))
            {
                return Answer(HttpStatusCode.Unauthorized, $$"""{"statusCode":401,"message":"API key is invalid: {{Words}}","name":"validation_error"}""");
            }

            var from = JsonDocument.Parse(seen.Body).RootElement.GetProperty("from").GetString()!;
            var domain = Domain(from.TrimEnd('>'));
            return !Verified.Contains(domain) ? Answer(HttpStatusCode.Forbidden, $$"""{"statusCode":403,"message":"The {{domain}} domain is not verified: {{Words}}","name":"validation_error"}""")
                : KeyDomain is not null && KeyDomain != domain ? Answer(HttpStatusCode.Forbidden, KeyNotForDomain(domain))
                : Answer(HttpStatusCode.OK, $$"""{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e7{{++sent:00}}"}""");
        }

        if (seen.Address == ResendMail.Domains && seen.Method == HttpMethod.Get)
        {
            return key is null || !Live.Contains(key)
                ? Answer(HttpStatusCode.BadRequest, $$"""{"statusCode":400,"message":"API key is invalid: {{Words}}","name":"validation_error"}""")
                : SendOnly
                    ? Answer(HttpStatusCode.Unauthorized, RestrictedToSending)
                    : Answer(HttpStatusCode.OK, """{"object":"list","has_more":false,"data":[{"id":"d91cd9bd-1176-453e-8fc1-35364d380206","name":"example.com"}]}""");
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    public const string RestrictedToSending = """{"name":"restricted_api_key","message":"This API key is restricted to only send emails","statusCode":401}""";

    public static string KeyNotForDomain(string domain) => $$"""{"message":"This API key is not authorized to send emails from {{domain}}"}""";

    public static HttpResponseMessage Answer(HttpStatusCode status, string body, string? mediaType = "application/json")
    {
        var answer = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
        answer.Content.Headers.ContentType = mediaType is null ? null : new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType) { CharSet = "UTF-8" };
        return answer;
    }
}
