using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Data;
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
/// never an error's <c>message</c>. One refusal is known by its words, since it has no name: a key
/// tied to one domain asked to send from another (<see cref="KeyNotAuthorizedFor"/>); it is a
/// <see cref="MailFailed"/> that holds the fact (<see cref="MailFailed.KeyNotForSendersDomain"/>),
/// the words being compared and never kept. A quota's 429 is a failure like any other: nothing is
/// retried or queued. Nothing is logged here.
/// <para>
/// <see cref="AskForDomainsAsync"/> and <see cref="SendOnceAsync"/> are for the proof
/// (<see cref="ProveMailCommand"/>, TEMPORARY): they never read the key again, so that what the key
/// in Secret Manager does is what they show.
/// </para>
/// </remarks>
public sealed class ResendMail : IMailSender, IDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal const string Emails = "https://api.resend.com/emails";

    internal const string Domains = "https://api.resend.com/domains";

    internal const string KeyNotAuthorizedFor = "This API key is not authorized to send emails from ";

    internal const string UserAgent = "sign-in-service/1.0";

    internal const string CloudPlatformScope = "https://www.googleapis.com/auth/cloud-platform";

    internal const string MetadataToken = $"http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes={CloudPlatformScope}";

    internal const string SecretManager = "https://secretmanager.googleapis.com/v1/";

    internal const int KeyLength = 256;

    private const int TokenLength = 4096;

    private const int IdLength = 128;

    private const string Resend = "Resend";
    private const string Metadata = "the metadata server";
    private const string Secrets = "Secret Manager";

    private static readonly object Unread = new();

    private readonly HttpClient client;
    private readonly MailKeySecret secret;
    private readonly TimeSpan timeout;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? key;

    public ResendMail(MailKeySecret secret)
        : this(Handler(), secret, Timeout) { }

    public ResendMail(HttpMessageHandler handler, MailKeySecret secret, TimeSpan timeout, TimeProvider? clock = null)
    {
        client = new HttpClient(handler, disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        this.secret = secret;
        this.timeout = timeout;
        this.clock = clock ?? TimeProvider.System;
    }

    public static SocketsHttpHandler Handler() =>
        new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

    internal static bool IsKey(string value) =>
        value.Length is > 3 and <= KeyLength && value.StartsWith("re_", StringComparison.Ordinal) && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public async Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel)
    {
        var used = await KeyAsync(null, cancel);
        try
        {
            return await SendWithAsync(used, mail, cancel);
        }
        catch (MailFailed failed) when (failed is { Step: MailStep.Send, Status: 401 or 403 })
        {
            var read = await KeyAsync(used, cancel);
            if (string.Equals(read, used, StringComparison.Ordinal))
            {
                throw;
            }

            return await SendWithAsync(read, mail, cancel);
        }
    }

    // The proof's (TEMPORARY) one send, with the key as first read and never read again. Resend's id of the
    // message.
    internal async Task<string> SendOnceAsync(OutgoingMail mail, CancellationToken cancel) =>
        await SendWithAsync(await KeyAsync(null, cancel), mail, cancel) ?? throw new InvalidOperationException("A test address proves nothing: it is never mailed.");

    internal async Task ReadKeyAsync(CancellationToken cancel) => _ = await KeyAsync(null, cancel);

    internal async Task<Asked> AskForDomainsAsync(CancellationToken cancel)
    {
        var used = await KeyAsync(null, cancel);
        using var request = new HttpRequestMessage(HttpMethod.Get, Domains);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", used);
        var reply = await AskAsync(request, static (_, _) => Task.FromResult<object?>(Unread), (status, body, read) => ResendErrorAsync(status, body, null, read), cancel);
        return new Asked(reply.Status, reply.Code, reply.Failure is { } failure ? $"{Resend} {failure}" : null);
    }

    internal sealed record Asked(int? Status, string? Code, string? Failure);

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

    private async Task<string> ReadAsync(CancellationToken cancel)
    {
        string token;
        using (var asking = new HttpRequestMessage(HttpMethod.Get, MetadataToken))
        {
            asking.Headers.Add("Metadata-Flavor", "Google");
            token = Expect(MailStep.Key, Metadata, await AskAsync(asking, ReadTokenAsync, (_, body, read) => GoogleErrorAsync(body, read), cancel));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{SecretManager}{secret.Name}/versions/latest:access");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return Expect(MailStep.Key, Secrets, await AskAsync(request, ReadSecretAsync, (_, body, read) => GoogleErrorAsync(body, read), cancel));
    }

    // Null, with nothing sent, for a test user's address (#976).
    private async Task<string?> SendWithAsync(string with, OutgoingMail mail, CancellationToken cancel)
    {
        if (TestAddresses.Has(mail.Recipient))
        {
            return null;
        }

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
        // The domain the refusal of a key for another domain must name: the sender's, from the
        // message, never from the answer.
        var sendersDomain = mail.SenderAddress[(mail.SenderAddress.IndexOf('@', StringComparison.Ordinal) + 1)..];
        return Expect(
            MailStep.Send,
            Resend,
            await AskAsync(request, ReadSentAsync, (status, body, read) => ResendErrorAsync(status, body, sendersDomain, read), cancel)
        );
    }

    private sealed class Reply<T>
        where T : class
    {
        public T? Value { get; init; }

        public int? Status { get; init; }

        public string? Code { get; init; }

        public bool KeyNotForSendersDomain { get; init; }

        public string? Failure { get; init; }
    }

    private readonly record struct ErrorRead(string? Code, bool KeyNotForSendersDomain);

    private async Task<Reply<T>> AskAsync<T>(
        HttpRequestMessage request,
        Func<HttpResponseMessage, CancellationToken, Task<T?>> read,
        Func<int, Stream, CancellationToken, Task<ErrorRead>> readError,
        CancellationToken cancel
    )
        where T : class
    {
        using var timed = new CancellationTokenSource(timeout, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, timed.Token);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300)
            {
                return new Reply<T> { Status = status, Value = await read(response, limit.Token) };
            }

            ErrorRead error = default;
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
                error = await readError(status, body, limit.Token);
            }

            return new Reply<T>
            {
                Status = status,
                Code = error.Code,
                KeyNotForSendersDomain = error.KeyNotForSendersDomain,
            };
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return new Reply<T> { Failure = string.Create(CultureInfo.InvariantCulture, $"did not answer within {timeout.TotalSeconds:0.###} s") };
        }
        catch (HttpRequestException failed)
        {
            return new Reply<T> { Failure = $"could not be reached ({failed.HttpRequestError})" };
        }
        catch (IOException)
        {
            return new Reply<T> { Failure = "broke off while answering" };
        }
    }

    private static T Expect<T>(MailStep step, string who, Reply<T> reply)
        where T : class =>
        reply switch
        {
            { Value: { } value } => value,
            { Failure: { } failure } => throw new MailFailed(step, null, null, $"{who} {failure}"),
            { Status: >= 200 and < 300 } => throw new MailFailed(step, reply.Status, null, $"{who} answered {reply.Status} with what is not the answer it documents"),
            { KeyNotForSendersDomain: true } => throw new MailFailed(
                step,
                reply.Status,
                null,
                $"{who} answered {reply.Status}, refusing the key for the sender's domain",
                keyNotForSendersDomain: true
            ),
            { Code: { } code } => throw new MailFailed(step, reply.Status, code, $"{who} answered {reply.Status} {code}"),
            _ => throw new MailFailed(step, reply.Status, null, $"{who} answered {reply.Status} with no error code"),
        };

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

    private static async Task<string?> ReadTokenAsync(HttpResponseMessage response, CancellationToken cancel) =>
        await ReadJsonAsync(response, ResendJson.Tolerant.MetadataTokenAnswer, cancel) is { AccessToken: var token }
        && token.Length is > 0 and <= TokenLength
        && token.All(c => c is > ' ' and <= '~')
            ? token
            : null;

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

    private static async Task<string?> ReadSentAsync(HttpResponseMessage response, CancellationToken cancel) =>
        await ReadJsonAsync(response, ResendJson.Tolerant.ResendSent, cancel) is { Id: var id }
        && id.Length is > 0 and <= IdLength
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? id
            : null;

    private static async Task<ErrorRead> ResendErrorAsync(int status, Stream body, string? sendersDomain, CancellationToken cancel)
    {
        if (await StrictJson.ReadAsync(body, ResendJson.Tolerant.ResendError, cancel) is not { } error)
        {
            return default;
        }

        var code = error.Name is { Length: > 0 and <= 64 } name && name.All(c => c is (>= 'a' and <= 'z') or '_') ? name : null;
        var keyNotForSendersDomain =
            status == 403
            && error.Name is null
            && sendersDomain is not null
            && error.Message.ValueKind == JsonValueKind.String
            && error.Message.ValueEquals(KeyNotAuthorizedFor + sendersDomain);
        return new ErrorRead(code, keyNotForSendersDomain);
    }

    private static async Task<ErrorRead> GoogleErrorAsync(Stream body, CancellationToken cancel) =>
        new(
            await StrictJson.ReadAsync(body, ResendJson.Tolerant.GoogleErrorAnswer, cancel) is { Error.Status: var code }
            && code.Length is > 0 and <= 64
            && code.All(c => c is (>= 'A' and <= 'Z') or '_')
                ? code
                : null,
            false
        );

    public void Dispose()
    {
        client.Dispose();
        gate.Dispose();
    }
}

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

internal sealed class ResendSent
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

internal sealed class ResendError
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("message")]
    public JsonElement Message { get; init; }
}

internal sealed class MetadataTokenAnswer
{
    [JsonPropertyName("access_token")]
    public required string AccessToken { get; init; }
}

internal sealed class SecretAccess
{
    [JsonPropertyName("payload")]
    public required SecretPayload Payload { get; init; }
}

internal sealed class SecretPayload
{
    [JsonPropertyName("data")]
    public required string Data { get; init; }
}

internal sealed class GoogleErrorAnswer
{
    [JsonPropertyName("error")]
    public required GoogleError Error { get; init; }
}

internal sealed class GoogleError
{
    [JsonPropertyName("status")]
    public required string Status { get; init; }
}

[JsonSerializable(typeof(ResendEmail))]
[JsonSerializable(typeof(ResendSent))]
[JsonSerializable(typeof(ResendError))]
[JsonSerializable(typeof(MetadataTokenAnswer))]
[JsonSerializable(typeof(SecretAccess))]
[JsonSerializable(typeof(GoogleErrorAnswer))]
internal sealed partial class ResendJson : JsonSerializerContext
{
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
