using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;

namespace InfernoCloud.SignIn;

// The operator's log (#434 B9; infra/modules/platform/operator_log.tf): a bucket whose entries are each written
// once, under a name no entry has yet, and never replaced; with its retention locked, nobody removes one before
// its time, the project's owner included. A command of the operator's writes its entry before its transaction
// commits, so a step that is made has its entry; an entry therefore names an act begun ("opening", "ending"),
// which the team's audit row shows made or not. An entry holds ids and times, never a reason, a name or an
// address.
public interface IOperatorLog
{
    Task WriteAsync(string name, byte[] entry, CancellationToken cancel);
}

public sealed class OperatorLogFailed(string message) : Exception(message);

public sealed class StorageOperatorLog : IOperatorLog, IDisposable
{
    public const string Variable = "INFERNO_OPERATOR_LOG";
    public const string VaultVariable = "INFERNO_VAULT_OPERATOR_LOG";

    internal const string StorageScope = "https://www.googleapis.com/auth/devstorage.read_write";

    internal const string MetadataToken = $"http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes={StorageScope}";

    internal const string Upload = "https://storage.googleapis.com/upload/storage/v1/b/";

    private const int TokenLength = 4096;

    private readonly HttpClient client;
    private StorageOperatorLog? replica;

    public StorageOperatorLog(string bucket, HttpMessageHandler handler)
    {
        if (!IsBucket(bucket))
        {
            throw new ArgumentException("The operator's log's bucket is not a name Storage gives: 3 to 63 lower-case letters, digits, - and _.", nameof(bucket));
        }

        Bucket = bucket;
        client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    public string Bucket { get; }

    public static StorageOperatorLog? FromEnvironment()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } bucket)
        {
            return null;
        }
        var log = new StorageOperatorLog(bucket, ResendMail.Handler());
        if (Environment.GetEnvironmentVariable(VaultVariable) is { Length: > 0 } vault)
        {
            if (vault == bucket)
            {
                throw new InvalidOperationException("The independent operator log must be a separate bucket.");
            }
            log.replica = new StorageOperatorLog(vault, ResendMail.Handler());
        }
        return log;
    }

    internal static bool IsBucket(string bucket) =>
        bucket.Length is >= 3 and <= 63
        && bucket.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_')
        && char.IsAsciiLetterOrDigit(bucket[0])
        && char.IsAsciiLetterOrDigit(bucket[^1]);

    public async Task WriteAsync(string name, byte[] entry, CancellationToken cancel)
    {
        OperatorLogFailed? sourceFailure = null;
        try
        {
            await WriteOneAsync(name, entry, cancel);
        }
        catch (OperatorLogFailed failed) when (replica is not null)
        {
            sourceFailure = failed;
        }
        if (replica is not null)
        {
            await replica.WriteOneAsync(name, entry, cancel);
        }
        if (sourceFailure is not null)
        {
            throw sourceFailure;
        }
    }

    private async Task WriteOneAsync(string name, byte[] entry, CancellationToken cancel)
    {
        string token;
        using (var asking = new HttpRequestMessage(HttpMethod.Get, MetadataToken))
        {
            asking.Headers.Add("Metadata-Flavor", "Google");
            using var answer = await SendAsync(asking, "the metadata server", cancel);
            if (answer.StatusCode != HttpStatusCode.OK)
            {
                throw new OperatorLogFailed($"the metadata server answered {(int)answer.StatusCode} to the token's request");
            }

            token = await ReadTokenAsync(answer, cancel) ?? throw new OperatorLogFailed("the metadata server answered no token");
        }

        var at = $"{Upload}{Bucket}/o?uploadType=media&ifGenerationMatch=0&name={Uri.EscapeDataString(name)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, at) { Content = new ByteArrayContent(entry) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendAsync(request, "Storage", cancel);
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                return;
            case HttpStatusCode.PreconditionFailed:
                throw new OperatorLogFailed("Storage answered 412: an entry of that name is there already, and is never replaced");
            default:
                throw new OperatorLogFailed($"Storage answered {(int)response.StatusCode} to the entry's upload");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string whom, CancellationToken cancel)
    {
        try
        {
            return await client.SendAsync(request, cancel);
        }
        catch (HttpRequestException failed)
        {
            throw new OperatorLogFailed($"{whom} could not be reached ({failed.HttpRequestError})");
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new OperatorLogFailed($"{whom} did not answer within {client.Timeout.TotalSeconds} seconds");
        }
    }

    private static async Task<string?> ReadTokenAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancel);
            return await JsonSerializer.DeserializeAsync(body, OperatorLogJson.Default.LogToken, cancel) is { AccessToken: { Length: > 0 and <= TokenLength } token }
                && token.All(c => c is > ' ' and <= '~')
                ? token
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        client.Dispose();
        replica?.Dispose();
    }
}

public static class OperatorLogEntry
{
    // The entry, as JSON, of a break-glass being opened or ended, and its name: the membership's id, which is
    // time-ordered, and the action; an ending's name carries a fresh id of the attempt too, as an end rolled back
    // after its entry was written ends the same membership when run again, and the log never replaces an entry (an
    // opening makes a new membership each time). It is written before the transaction commits, so it names an act
    // begun, not one made: the team's audit row (the membership made or removed, by the operator) says whether it
    // was, and the run's last line says so too.
    public static (string Name, byte[] Entry) BreakGlass(
        string action,
        Guid team,
        Guid supportPerson,
        Guid account,
        Guid membership,
        DateTimeOffset at,
        DateTimeOffset? endsAt,
        string? execution
    )
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("action", action);
            json.WriteString("team", team);
            json.WriteString("supportPerson", supportPerson);
            json.WriteString("account", account);
            json.WriteString("membership", membership);
            json.WriteString("at", at.ToUniversalTime());
            if (endsAt is { } ends)
            {
                json.WriteString("endsAt", ends.ToUniversalTime());
            }

            if (execution is not null)
            {
                json.WriteString("execution", execution);
            }

            json.WriteEndObject();
        }

        var suffix = action switch
        {
            "break-glass opening" => "opening",
            "break-glass ending" => "ending",
            _ => throw new ArgumentException("The action is not a break-glass's opening or ending.", nameof(action)),
        };
        var name = suffix == "ending" ? $"break-glass/{membership:D}-ending-{Guid.CreateVersion7():D}.json" : $"break-glass/{membership:D}-opening.json";
        return (name, buffer.ToArray());
    }
}

public static class OperatorActionEntry
{
    // Key the log by action ID and write it before taking the action. The entry records an attempt.
    public static (string Name, byte[] Entry) Of(ActionTaken action, DateTimeOffset at, string execution)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("action", action.Refused is null ? "operator action begun" : "operator action refused");
            json.WriteString("id", action.Id);
            json.WriteString("kind", action.Kind);
            json.WriteString("operator", action.Operator);
            json.WriteString("session", action.Session);
            if (action.ApprovedWith is { } historicalKey)
            {
                json.WriteString("approvedWith", historicalKey);
            }
            else
            {
                json.WriteString("approvalMethod", "iap");
            }
            if (action.TeamId is { } team)
            {
                json.WriteString("team", team);
            }

            if (action.SupportPersonId is { } person)
            {
                json.WriteString("supportPerson", person);
            }

            if (action.Hours is { } hours)
            {
                json.WriteNumber("hours", hours);
            }

            json.WriteString("askedAt", action.AskedAt.ToUniversalTime());
            json.WriteString("approvedAt", action.ApprovedAt.ToUniversalTime());
            json.WriteString("at", at.ToUniversalTime());
            json.WriteString("execution", execution);
            if (action.Refused is { } refused)
            {
                json.WriteString("refused", refused);
            }

            json.WriteEndObject();
        }

        return ($"actions/{action.Id:D}.json", buffer.ToArray());
    }
}

internal sealed record LogToken([property: JsonPropertyName("access_token")] string? AccessToken);

[JsonSerializable(typeof(LogToken))]
internal sealed partial class OperatorLogJson : JsonSerializerContext;
