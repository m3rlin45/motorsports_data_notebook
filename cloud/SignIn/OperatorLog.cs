using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;

namespace InfernoCloud.SignIn;

/// <summary>
/// The operator's log (#434 B9; infra/modules/platform/operator_log.tf): a bucket whose entries are
/// each written once, under a name no entry has yet, and never replaced; with its retention locked,
/// nobody removes one before its time, the project's owner included. A command of the operator's
/// writes its entry before its transaction commits, so a step that is made has its entry; an entry
/// therefore names an act begun ("opening", "ending"), which the team's audit row shows made or not.
/// An entry holds ids and times, never a reason, a name or an address.
/// </summary>
public interface IOperatorLog
{
    /// <summary>Writes an entry under <paramref name="name"/>, which no entry may have yet.</summary>
    /// <exception cref="OperatorLogFailed">The entry cannot be said to be written: why, and nothing of it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled.</exception>
    Task WriteAsync(string name, byte[] entry, CancellationToken cancel);
}

/// <summary>An entry of the operator's log that cannot be said to be written: why, by status alone, with no inner exception.</summary>
public sealed class OperatorLogFailed(string message) : Exception(message);

/// <summary>
/// The operator's log in Cloud Storage: one upload per entry by Storage's JSON API, with the
/// program's own token from the metadata server, that succeeds only if no object of that name
/// exists (<c>ifGenerationMatch=0</c>). The sign-in service's account may create objects in the
/// bucket and do nothing else there, so it neither reads, replaces nor deletes an entry.
/// </summary>
public sealed class StorageOperatorLog : IOperatorLog, IDisposable
{
    /// <summary>What a command is told the bucket's name by.</summary>
    public const string Variable = "INFERNO_OPERATOR_LOG";

    /// <summary>The scope an object's upload asks for: Storage's read and write, of which the account's role allows creating alone.</summary>
    internal const string StorageScope = "https://www.googleapis.com/auth/devstorage.read_write";

    /// <summary>The metadata server's token for the account Cloud Run runs the program as.</summary>
    internal const string MetadataToken = $"http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes={StorageScope}";

    /// <summary>Storage's upload endpoint.</summary>
    internal const string Upload = "https://storage.googleapis.com/upload/storage/v1/b/";

    /// <summary>The longest token taken: Google's are well under it.</summary>
    private const int TokenLength = 4096;

    private readonly HttpClient client;

    /// <summary>The log in <paramref name="bucket"/>, through <paramref name="handler"/>: the network's, or a test's.</summary>
    /// <exception cref="ArgumentException">The bucket's name is not one Storage gives.</exception>
    public StorageOperatorLog(string bucket, HttpMessageHandler handler)
    {
        if (!IsBucket(bucket))
        {
            throw new ArgumentException("The operator's log's bucket is not a name Storage gives: 3 to 63 lower-case letters, digits, - and _.", nameof(bucket));
        }

        Bucket = bucket;
        client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>The bucket's name.</summary>
    public string Bucket { get; }

    /// <summary>The log the environment names (<see cref="Variable"/>), over the network, or null where it names none.</summary>
    public static StorageOperatorLog? FromEnvironment() =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } bucket
            ? new StorageOperatorLog(bucket, ResendMail.Handler())
            : null;

    /// <summary>Whether <paramref name="bucket"/> is a bucket's name as the log's is made: no dot, so never a domain's.</summary>
    internal static bool IsBucket(string bucket) =>
        bucket.Length is >= 3 and <= 63
        && bucket.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_')
        && char.IsAsciiLetterOrDigit(bucket[0])
        && char.IsAsciiLetterOrDigit(bucket[^1]);

    /// <inheritdoc/>
    public async Task WriteAsync(string name, byte[] entry, CancellationToken cancel)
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

    /// <summary>Sends <paramref name="request"/>; a failure to reach <paramref name="whom"/> is said by its kind alone.</summary>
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

    /// <summary>The metadata server's answer: a token of the form a bearer token has.</summary>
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

    /// <inheritdoc/>
    public void Dispose() => client.Dispose();
}

/// <summary>An entry of the operator's log: what was done, to what, when, and by which execution; ids and times alone.</summary>
public static class OperatorLogEntry
{
    /// <summary>
    /// The entry, as JSON, of a break-glass being opened or ended, and its name: the membership's
    /// id, which is time-ordered, and the action; an ending's name carries a fresh id of the attempt
    /// too, as an end rolled back after its entry was written ends the same membership when run
    /// again, and the log never replaces an entry (an opening makes a new membership each time). It is written before the transaction commits, so
    /// it names an act begun, not one made: the team's audit row (the membership made or removed,
    /// by the operator) says whether it was, and the run's last line says so too.
    /// </summary>
    /// <param name="action">"break-glass opening" or "break-glass ending".</param>
    /// <param name="team">The team.</param>
    /// <param name="supportPerson">The person on the support list.</param>
    /// <param name="account">The support account.</param>
    /// <param name="membership">The membership made or ended.</param>
    /// <param name="at">When the command wrote it.</param>
    /// <param name="endsAt">When the break-glass ends, where it was opened.</param>
    /// <param name="execution">The job's execution, where it runs as one.</param>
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

/// <summary>An entry of the operator's log of an action of the master tool's that the job operator-action took.</summary>
public static class OperatorActionEntry
{
    /// <summary>
    /// The entry, as JSON, of an action the command took (slice 8, part C), and its name: the
    /// action's id, which is taken once and never again. Written before the action's step, so it
    /// names an act begun, as the break-glass's do: the action's row says how it ended, and a
    /// break-glass's step writes its own entries besides. An action ended at its taking, never
    /// done, has its entry too, with the command's own words for why. Ids, the kind, the hours and
    /// times: never a name, a reason or an address.
    /// </summary>
    /// <param name="action">The action, as the command took it.</param>
    /// <param name="at">When the command wrote it.</param>
    /// <param name="execution">The job's execution.</param>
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
            json.WriteString("approvedWith", action.ApprovedWith);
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

/// <summary>The entries of the operator's mark and restore of a team with no owner (<see cref="DeleteTeamCommand"/>).</summary>
public static class TeamDeletionLogEntry
{
    /// <summary>
    /// The entry, as JSON, of a team with no owner being marked for deletion or restored by the
    /// operator (#433, ruling 108), and its name: the team, the act, and a fresh id of the attempt,
    /// as a mark or restore rolled back after its entry was written is run again under a name of its
    /// own, and the log never replaces an entry. It is written before the transaction commits, so it
    /// names an act begun, not one made: the team's audit row (the mark or the restore, by the
    /// operator) says whether it was, and the run's last line says so too. The team's name is not in
    /// it: ids and times alone.
    /// </summary>
    /// <param name="action">"mark" or "restore".</param>
    /// <param name="team">The team.</param>
    /// <param name="markedAt">When the team was marked: by this mark, or by the one a restore takes away.</param>
    /// <param name="purgeAfter">When the mark's 14 days end.</param>
    /// <param name="attempt">The run's own id, which the name carries.</param>
    /// <param name="execution">The job's execution, where it runs as one.</param>
    public static (string Name, byte[] Entry) Of(string action, Guid team, DateTimeOffset markedAt, DateTimeOffset purgeAfter, Guid attempt, string? execution)
    {
        if (action is not ("mark" or "restore"))
        {
            throw new ArgumentException("The action is not a team's mark or restore.", nameof(action));
        }

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("action", $"team {action}");
            json.WriteString("team", team);
            json.WriteString("markedAt", markedAt.ToUniversalTime());
            json.WriteString("purgeAfter", purgeAfter.ToUniversalTime());
            json.WriteString("attempt", attempt);
            if (execution is not null)
            {
                json.WriteString("execution", execution);
            }

            json.WriteEndObject();
        }

        return (NameOf(action, team, attempt), buffer.ToArray());
    }

    /// <summary>The entry's name: the command's folder, the team, the act and the attempt.</summary>
    public static string NameOf(string action, Guid team, Guid attempt) => $"{DeleteTeamCommand.Folder}/{team:D}-{action}-{attempt:D}.json";
}

/// <summary>The metadata server's answer to a token's request.</summary>
internal sealed record LogToken([property: JsonPropertyName("access_token")] string? AccessToken);

[JsonSerializable(typeof(LogToken))]
internal sealed partial class OperatorLogJson : JsonSerializerContext;
