using System.Net;
using System.Text;
using System.Text.Json;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The far side of mail, planted (#434, slice 5): the metadata server, Secret Manager's access to
/// the key's latest version, and Resend's <c>/emails</c> and <c>/domains</c>, each answering at
/// its own address as the pages document or as staging measured, or as a test plants. It keeps
/// every request it is sent, its body read before the request is disposed. Resend takes a live key
/// (<see cref="Live"/>) and refuses any other as its errors page gives (401
/// <c>validation_error</c> on a send); a send-only key is refused the list of domains (401
/// <c>restricted_api_key</c>, in the body measured on staging on 2026-12-12); a message from a
/// domain not verified in the account is refused as the errors page gives (403
/// <c>validation_error</c>), and one from a verified domain the keys are not tied to as staging
/// measured (403 and <see cref="ResendMail.KeyNotAuthorizedFor"/>, with no name).
/// </summary>
internal sealed class PlantedResend : HttpMessageHandler
{
    /// <summary>The secret the program is told.</summary>
    public const string SecretName = "projects/inferno-racing-staging/secrets/resend-api-key";

    /// <summary><see cref="SecretName"/> as the program is told it.</summary>
    public static MailKeySecret Secret { get; } = MailKeySecret.From(name => name == MailKeySecret.Variable ? SecretName : null)!;

    /// <summary>The key Secret Manager holds at first.</summary>
    public const string FirstKey = "re_Planted1_kEy0aBcDeFgHiJkLmNoPqRsTuV";

    /// <summary>The key that replaces it.</summary>
    public const string SecondKey = "re_Planted2_kEy9zYxWvUtSrQpOnMlKjIhGfE";

    /// <summary>Words Resend and Google write in their refusals, which must reach no message or log.</summary>
    public const string Words = "free text the far end wrote";

    /// <summary>Secret Manager's address of the key's latest version.</summary>
    public static string SecretAddress => $"{ResendMail.SecretManager}{SecretName}/versions/latest:access";

    /// <summary>A request as the far side saw it.</summary>
    public sealed record Request(HttpMethod Method, string Address, string? Authorization, string? Flavor, string? UserAgent, string? ContentType, string Body);

    public List<Request> Requests { get; } = [];

    /// <summary>The key Secret Manager holds as the latest version, as text: its UTF-8 bytes are the version's data.</summary>
    public string Stored { get; set; } = FirstKey;

    /// <summary>The keys Resend takes.</summary>
    public HashSet<string> Live { get; } = [FirstKey, SecondKey];

    /// <summary>Whether the keys may only send.</summary>
    public bool SendOnly { get; set; } = true;

    /// <summary>The domains verified in the account: staging's and production's sending domains, as in the real one.</summary>
    public HashSet<string> Verified { get; } = [Domain(Deployment.Staging.SenderAddress), Domain(Deployment.Production.SenderAddress)];

    /// <summary>The domain the keys are tied to, or null for keys that may send from any verified domain: staging's sending domain.</summary>
    public string? KeyDomain { get; set; } = Domain(Deployment.Staging.SenderAddress);

    /// <summary>An answer in place of the documented one, for the requests it returns one for.</summary>
    public Func<Request, HttpResponseMessage?> Plant { get; set; } = _ => null;

    /// <summary>The requests that are never answered.</summary>
    public Func<Request, bool> Hang { get; set; } = _ => false;

    /// <summary>
    /// The time a sender's calls to the far side are limited by (<see cref="ResendMail"/>'s clock): it
    /// moves only when a test moves it, so a call that is answered never loses to its limit, however
    /// slowly the machine runs it, and one that hangs is past its limit when the test says so.
    /// </summary>
    public ManualClock Clock { get; } = new(DateTimeOffset.UnixEpoch);

    /// <summary>What is thrown in place of an answer, for the requests it returns one for.</summary>
    public Func<Request, Exception?> Throw { get; set; } = _ => null;

    private int metadataTokens;
    private int sent;

    /// <summary>One count for each request that has come to hang, taken by <see cref="HeldAsync"/>.</summary>
    private readonly SemaphoreSlim held = new(0);

    /// <summary>Waits for the next request that hangs to have come to hang, its call's limit set and not yet passed.</summary>
    public Task HeldAsync(CancellationToken cancel) => held.WaitAsync(cancel);

    /// <summary>
    /// Until <paramref name="call"/> ends, moves <see cref="Clock"/> past <paramref name="limit"/>
    /// each time a request has come to hang: the hung call fails at its limit, and every call
    /// answered before it was answered in no time at all.
    /// </summary>
    /// <param name="call">What sends the requests: a sender's call, or a command that makes several.</param>
    /// <param name="limit">The limit the sender gives each call.</param>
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
                // A wait given up takes no count, so a later hang is not missed.
                await ended.CancelAsync();
            }
        }
    }

    /// <summary>The requests to an address.</summary>
    public int To(string address) => Requests.Count(request => request.Address == address);

    /// <summary>The domain of an address.</summary>
    public static string Domain(string address) => address[(address.IndexOf('@', StringComparison.Ordinal) + 1)..];

    /// <summary>The data of a version that holds <paramref name="value"/>.</summary>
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

    /// <summary>Resend's refusal of the list of domains to a send-only key, as measured on staging on 2026-12-12 (401).</summary>
    public const string RestrictedToSending = """{"name":"restricted_api_key","message":"This API key is restricted to only send emails","statusCode":401}""";

    /// <summary>Resend's refusal of a message from <paramref name="domain"/> to a key tied to another domain, as measured on staging on 2026-12-12 (403).</summary>
    public static string KeyNotForDomain(string domain) => $$"""{"message":"This API key is not authorized to send emails from {{domain}}"}""";

    public static HttpResponseMessage Answer(HttpStatusCode status, string body, string? mediaType = "application/json")
    {
        var answer = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
        answer.Content.Headers.ContentType = mediaType is null ? null : new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType) { CharSet = "UTF-8" };
        return answer;
    }
}
