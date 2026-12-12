using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// Mail through Resend (#434, slice 5; the owner's choice: Resend's free plan with a send-only key
/// restricted to the environment's own sending domain). The one class that knows Resend:
/// <list type="number">
/// <item>at the first send, the key is read from Secret Manager (<see cref="MailKeySecret"/>,
/// <c>…/versions/latest:access</c>), with the program's own token from the metadata server that
/// Cloud Run gives every container (scope <see cref="CloudPlatformScope"/>, which that call
/// requires), and held to the form of Resend's keys (<see cref="IsKey"/>);</item>
/// <item>Resend's <c>POST /emails</c> takes the message's fields, with the key as a bearer token:
/// <c>from</c> (<c>"name" &lt;address&gt;</c>), <c>to</c> (the one address), <c>subject</c>,
/// <c>text</c> and <c>headers</c> (<see cref="OutgoingMail.Headers"/>); no <c>html</c>, no
/// <c>reply_to</c>, no attachment, tag or schedule.</item>
/// </list>
/// The key is kept in memory and nowhere else. It is read once more when Resend answers 401 or 403
/// to a send, since the key may have been replaced (<c>infra/bootstrap/mail_key.sh</c> disables the
/// versions before the one it adds): the send is made again once if what is read differs from the
/// key refused, and otherwise fails with the refusal. A 401 or 403 means Resend sent nothing, so a
/// message is never sent twice.
/// </summary>
/// <remarks>
/// Every call follows no redirect, keeps no cookie, carries a <c>User-Agent</c> (Resend refuses a
/// request without one, with 403) and has <see cref="Timeout"/>. A 2xx answer is read to
/// <see cref="StrictJson.MaxBodyBytes"/> at most and must hold the fields used, each of its type and
/// once, each of the form it has (a token, a key, an id); fields added are passed over. Anything but
/// a 2xx is a <see cref="MailFailed"/> with the status and the error's code (Resend's <c>name</c>,
/// a Google API's <c>error.status</c>), and the code only where it has the form such a code has;
/// never an error's <c>message</c>. A quota's 429 is a failure like any other: nothing is retried
/// or queued. Nothing is logged here.
/// <para>
/// <see cref="AskForDomainsAsync"/> and <see cref="SendOnceAsync"/> are for the proof
/// (<see cref="ProveMailCommand"/>, TEMPORARY): they never read the key again, so that what the key
/// in Secret Manager does is what they show.
/// </para>
/// </remarks>
public sealed class ResendMail : IMailSender, IDisposable
{
    /// <summary>The longest a call may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Resend's send, <c>POST https://api.resend.com/emails</c>.</summary>
    internal const string Emails = "https://api.resend.com/emails";

    /// <summary>Resend's list of the account's domains, which a send-only key is refused (the proof's step (b)).</summary>
    internal const string Domains = "https://api.resend.com/domains";

    /// <summary>What every request says it is from: Resend refuses one that says nothing.</summary>
    internal const string UserAgent = "sign-in-service/1.0";

    /// <summary>The scope Secret Manager's access call requires.</summary>
    internal const string CloudPlatformScope = "https://www.googleapis.com/auth/cloud-platform";

    /// <summary>The metadata server's token for the account Cloud Run runs the program as.</summary>
    internal const string MetadataToken = $"http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes={CloudPlatformScope}";

    /// <summary>Secret Manager's API; a version is <c>{SecretManager}{secret}/versions/latest:access</c>.</summary>
    internal const string SecretManager = "https://secretmanager.googleapis.com/v1/";

    /// <summary>The longest key taken: Resend's are well under it.</summary>
    internal const int KeyLength = 256;

    /// <summary>The longest token taken: Google's are well under it.</summary>
    private const int TokenLength = 4096;

    /// <summary>The longest id of a sent message taken: Resend's are UUIDs.</summary>
    private const int IdLength = 128;

    private const string Resend = "Resend";
    private const string Metadata = "the metadata server";
    private const string Secrets = "Secret Manager";

    private static readonly object Unread = new();

    private readonly HttpClient client;
    private readonly MailKeySecret secret;
    private readonly TimeSpan timeout;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? key;

    /// <summary>The sender whose key is <paramref name="secret"/>'s latest version, over the network.</summary>
    public ResendMail(MailKeySecret secret)
        : this(Handler(), secret, Timeout) { }

    /// <summary>The sender whose key is <paramref name="secret"/>'s latest version, through <paramref name="handler"/>.</summary>
    /// <param name="handler">What sends a request: the network's (<see cref="Handler"/>), or a test's.</param>
    /// <param name="secret">Where the key is kept.</param>
    /// <param name="timeout">The longest a call may take.</param>
    public ResendMail(HttpMessageHandler handler, MailKeySecret secret, TimeSpan timeout)
    {
        client = new HttpClient(handler, disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        this.secret = secret;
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

    /// <summary>
    /// A key of the form Resend's have: <c>re_</c> and then ASCII letters, digits and underscores,
    /// at most <see cref="KeyLength"/> characters in all. Anything else is refused before it is
    /// used, so that no value but a key's can reach a request's header.
    /// </summary>
    internal static bool IsKey(string value) =>
        value.Length is > 3 and <= KeyLength && value.StartsWith("re_", StringComparison.Ordinal) && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <inheritdoc/>
    public async Task SendAsync(OutgoingMail mail, CancellationToken cancel)
    {
        var used = await KeyAsync(null, cancel);
        try
        {
            await SendWithAsync(used, mail, cancel);
        }
        catch (MailFailed failed) when (failed is { Step: MailStep.Send, Status: 401 or 403 })
        {
            // The key may have been replaced since it was read: read once more, and send again only
            // with a key that is not the one refused. A 401 or 403 sent nothing.
            var read = await KeyAsync(used, cancel);
            if (string.Equals(read, used, StringComparison.Ordinal))
            {
                throw;
            }

            await SendWithAsync(read, mail, cancel);
        }
    }

    /// <summary>
    /// The proof's (TEMPORARY) one send, with the key as first read and never read again.
    /// </summary>
    /// <returns>Resend's id of the message.</returns>
    internal async Task<string> SendOnceAsync(OutgoingMail mail, CancellationToken cancel) => await SendWithAsync(await KeyAsync(null, cancel), mail, cancel);

    /// <summary>The proof's (TEMPORARY) reading of the key, which every later step uses.</summary>
    internal async Task ReadKeyAsync(CancellationToken cancel) => _ = await KeyAsync(null, cancel);

    /// <summary>
    /// The proof's (TEMPORARY) step (b): Resend's list of the account's domains, asked with the key,
    /// which a send-only key is refused (401 <c>restricted_api_key</c>). Nothing of a 2xx answer is
    /// read.
    /// </summary>
    internal async Task<Asked> AskForDomainsAsync(CancellationToken cancel)
    {
        var used = await KeyAsync(null, cancel);
        using var request = new HttpRequestMessage(HttpMethod.Get, Domains);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", used);
        var reply = await AskAsync(request, static (_, _) => Task.FromResult<object?>(Unread), ResendErrorAsync, cancel);
        return new Asked(reply.Status, reply.Code, reply.Failure is { } failure ? $"{Resend} {failure}" : null);
    }

    /// <summary>What Resend answered a call whose answer is not read: its status and error name, or why it did not answer.</summary>
    internal sealed record Asked(int? Status, string? Code, string? Failure);

    /// <summary>The key: the one read before, unless it is <paramref name="refused"/>, in which case it is read again.</summary>
    private async Task<string> KeyAsync(string? refused, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        try
        {
            if (key is null || (refused is not null && string.Equals(key, refused, StringComparison.Ordinal)))
            {
                key = await ReadAsync(cancel);
            }

            return key;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The key's latest version from Secret Manager, with the program's own token from the metadata server.</summary>
    private async Task<string> ReadAsync(CancellationToken cancel)
    {
        string token;
        using (var asking = new HttpRequestMessage(HttpMethod.Get, MetadataToken))
        {
            asking.Headers.Add("Metadata-Flavor", "Google");
            token = Expect(MailStep.Key, Metadata, await AskAsync(asking, ReadTokenAsync, GoogleErrorAsync, cancel));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{SecretManager}{secret.Name}/versions/latest:access");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return Expect(MailStep.Key, Secrets, await AskAsync(request, ReadSecretAsync, GoogleErrorAsync, cancel));
    }

    /// <summary>Sends <paramref name="mail"/> with <paramref name="with"/>.</summary>
    /// <returns>Resend's id of the message.</returns>
    private async Task<string> SendWithAsync(string with, OutgoingMail mail, CancellationToken cancel)
    {
        var email = new ResendEmail
        {
            From = $"\"{mail.SenderName}\" <{mail.SenderAddress}>",
            To = mail.Recipient,
            Subject = mail.Subject,
            Text = mail.Text,
            Headers = OutgoingMail.Headers,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, Emails)
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(email, ResendJson.Tolerant.ResendEmail)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", with);
        return Expect(MailStep.Send, Resend, await AskAsync(request, ReadSentAsync, ResendErrorAsync, cancel));
    }

    /// <summary>One call's outcome: what its 2xx answer read as (null where it was not of its form), or its status and error code, or why there was none.</summary>
    private sealed class Reply<T>
        where T : class
    {
        public T? Value { get; init; }

        public int? Status { get; init; }

        public string? Code { get; init; }

        public string? Failure { get; init; }
    }

    /// <summary>
    /// One call: its 2xx answer read by <paramref name="read"/>; anything else its status and the
    /// error code <paramref name="errorCode"/> finds in it; no answer, why not.
    /// </summary>
    private async Task<Reply<T>> AskAsync<T>(
        HttpRequestMessage request,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> read,
        Func<Stream, CancellationToken, Task<string?>> errorCode,
        CancellationToken cancel
    )
        where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300)
            {
                return new Reply<T> { Status = status, Value = await read(response, limit.Token) };
            }

            string? code = null;
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
                code = await errorCode(body, limit.Token);
            }

            return new Reply<T> { Status = status, Code = code };
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            // The call's own limit, not the caller's: a caller that gives up still cancels.
            return new Reply<T> { Failure = string.Create(CultureInfo.InvariantCulture, $"did not answer within {timeout.TotalSeconds:0.###} s") };
        }
        catch (HttpRequestException failed)
        {
            // The kind of failure alone: the exception's message names the address it was sent to.
            return new Reply<T> { Failure = $"could not be reached ({failed.HttpRequestError})" };
        }
        catch (IOException)
        {
            return new Reply<T> { Failure = "broke off while answering" };
        }
    }

    /// <summary>The value of a call that must succeed, or the step's failure: who answered what, or why it did not.</summary>
    private static T Expect<T>(MailStep step, string who, Reply<T> reply)
        where T : class =>
        reply switch
        {
            { Value: { } value } => value,
            { Failure: { } failure } => throw new MailFailed(step, null, null, $"{who} {failure}"),
            { Status: >= 200 and < 300 } => throw new MailFailed(step, reply.Status, null, $"{who} answered {reply.Status} with what is not the answer it documents"),
            { Code: { } code } => throw new MailFailed(step, reply.Status, code, $"{who} answered {reply.Status} {code}"),
            _ => throw new MailFailed(step, reply.Status, null, $"{who} answered {reply.Status} with no error code"),
        };

    /// <summary>A JSON answer, read to the cap; null for anything else.</summary>
    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken cancel)
        where T : class
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return null;
        }

        await using var body = await response.Content.ReadAsStreamAsync(cancel);
        return await StrictJson.ReadAsync(body, type, cancel);
    }

    /// <summary>The metadata server's answer: a token of the form a bearer token has.</summary>
    private static async Task<string?> ReadTokenAsync(HttpResponseMessage response, CancellationToken cancel) =>
        await ReadJsonAsync(response, ResendJson.Tolerant.MetadataTokenAnswer, cancel) is { AccessToken: var token }
        && token.Length is > 0 and <= TokenLength
        && token.All(c => c is > ' ' and <= '~')
            ? token
            : null;

    /// <summary>Secret Manager's answer: the version's data, base64, which must be a key (<see cref="IsKey"/>) and nothing else.</summary>
    private static async Task<string?> ReadSecretAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        if (await ReadJsonAsync(response, ResendJson.Tolerant.SecretAccess, cancel) is not { Payload.Data: var data } || data.Length > 4 * KeyLength)
        {
            return null;
        }

        var bytes = new byte[data.Length];
        if (!Convert.TryFromBase64String(data, bytes, out var length) || !Ascii.IsValid(bytes.AsSpan(0, length)))
        {
            return null;
        }

        var value = Encoding.ASCII.GetString(bytes, 0, length);
        return IsKey(value) ? value : null;
    }

    /// <summary>Resend's answer to a send: the message's id, plain (ASCII letters, digits and hyphens), so that it may be printed.</summary>
    private static async Task<string?> ReadSentAsync(HttpResponseMessage response, CancellationToken cancel) =>
        await ReadJsonAsync(response, ResendJson.Tolerant.ResendSent, cancel) is { Id: var id }
        && id.Length is > 0 and <= IdLength
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? id
            : null;

    /// <summary>Resend's error name (<c>{"name": "validation_error", …}</c>), held to its form: lower-case letters and underscores. Never its message.</summary>
    private static async Task<string?> ResendErrorAsync(Stream body, CancellationToken cancel) =>
        await StrictJson.ReadAsync(body, ResendJson.Tolerant.ResendError, cancel) is { Name: var name }
        && name.Length is > 0 and <= 64
        && name.All(c => c is (>= 'a' and <= 'z') or '_')
            ? name
            : null;

    /// <summary>A Google API's error status (<c>{"error": {"status": "PERMISSION_DENIED", …}}</c>), held to its form. Never its message.</summary>
    private static async Task<string?> GoogleErrorAsync(Stream body, CancellationToken cancel) =>
        await StrictJson.ReadAsync(body, ResendJson.Tolerant.GoogleErrorAnswer, cancel) is { Error.Status: var status }
        && status.Length is > 0 and <= 64
        && status.All(c => c is (>= 'A' and <= 'Z') or '_')
            ? status
            : null;

    /// <inheritdoc/>
    public void Dispose()
    {
        client.Dispose();
        gate.Dispose();
    }
}

// Classes, not records: a record's ToString writes every value, and these carry a token, a key or
// a message's address and text.

/// <summary>Resend's send: the fields used, in this order.</summary>
internal sealed class ResendEmail
{
    [JsonPropertyName("from")]
    public required string From { get; init; }

    [JsonPropertyName("to")]
    public required string To { get; init; }

    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    [JsonPropertyName("text")]
    public required string Text { get; init; }

    [JsonPropertyName("headers")]
    public required IReadOnlyDictionary<string, string> Headers { get; init; }
}

/// <summary>Resend's answer to a send, of which the id is used.</summary>
internal sealed class ResendSent
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

/// <summary>Resend's error, of which the name is used.</summary>
internal sealed class ResendError
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }
}

/// <summary>The metadata server's token answer, of which the token is used.</summary>
internal sealed class MetadataTokenAnswer
{
    [JsonPropertyName("access_token")]
    public required string AccessToken { get; init; }
}

/// <summary>Secret Manager's answer to an access, of which the payload is used.</summary>
internal sealed class SecretAccess
{
    [JsonPropertyName("payload")]
    public required SecretPayload Payload { get; init; }
}

/// <summary>A version's payload, of which the data is used.</summary>
internal sealed class SecretPayload
{
    [JsonPropertyName("data")]
    public required string Data { get; init; }
}

/// <summary>A Google API's refusal, of which the status is used.</summary>
internal sealed class GoogleErrorAnswer
{
    [JsonPropertyName("error")]
    public required GoogleError Error { get; init; }
}

/// <summary>The error a Google API answers with.</summary>
internal sealed class GoogleError
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }
}

/// <summary>
/// The requests and answers: each field used required, of its type and once, null nowhere; fields
/// added passed over.
/// </summary>
[JsonSerializable(typeof(ResendEmail))]
[JsonSerializable(typeof(ResendSent))]
[JsonSerializable(typeof(ResendError))]
[JsonSerializable(typeof(MetadataTokenAnswer))]
[JsonSerializable(typeof(SecretAccess))]
[JsonSerializable(typeof(GoogleErrorAnswer))]
internal sealed partial class ResendJson : JsonSerializerContext
{
    /// <summary>The context, with the options for what is read and written.</summary>
    public static ResendJson Tolerant { get; } =
        new(
            new JsonSerializerOptions
            {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
                RespectNullableAnnotations = true,
                RespectRequiredConstructorParameters = true,
                AllowDuplicateProperties = false,
            }
        );
}
