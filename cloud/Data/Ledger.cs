using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

/// <summary>
/// The ledger (#434 B8, K8; infra/modules/platform/ledger.tf): a bucket of entries, each of what was
/// deleted for good and when, written once under a name no entry has yet and never replaced, so
/// that after the database is restored from a backup the deletions made since can be made again.
/// An entry holds ids and times, never a name or an address. The job runner writes one before it
/// deletes what the entry names, and only for what can no longer be kept (a team claimed for its
/// purge), so an entry is never untrue once written.
/// </summary>
public interface ILedger
{
    /// <summary>
    /// Writes an entry under <paramref name="name"/>, unless an entry of that name is there already:
    /// that one is kept, as the ledger never replaces one.
    /// </summary>
    /// <returns>True where this wrote it; false where it was there already.</returns>
    /// <exception cref="LedgerFailed">The entry cannot be said to be there: why, and nothing of it.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled.</exception>
    Task<bool> WriteAsync(string name, byte[] entry, CancellationToken cancel);
}

/// <summary>An entry of the ledger that cannot be said to be there: why, by status alone, with no inner exception.</summary>
public sealed class LedgerFailed(string message) : Exception(message);

/// <summary>
/// The ledger in Cloud Storage: one upload per entry by Storage's JSON API, with the program's own
/// token from the metadata server, that succeeds only if no object of that name exists
/// (<c>ifGenerationMatch=0</c>); Storage answers 412 where one does. The job runner's account may
/// create objects in the bucket and do nothing else there, so it neither reads, replaces nor
/// deletes an entry. No package: the two requests are plain HTTP.
/// </summary>
public sealed class StorageLedger : ILedger, IDisposable
{
    /// <summary>What the job is told the bucket's name by.</summary>
    public const string Variable = "INFERNO_LEDGER";

    /// <summary>
    /// What the job is told the operator's log's bucket by (infra/modules/platform/operator_log.tf):
    /// a bucket of the same kind, each entry written once, where the purge writes the ending of a
    /// break-glass it ends.
    /// </summary>
    public const string OperatorLogVariable = "INFERNO_OPERATOR_LOG";

    /// <summary>The scope an object's upload asks for: Storage's read and write, of which the account's role allows creating alone.</summary>
    internal const string StorageScope = "https://www.googleapis.com/auth/devstorage.read_write";

    /// <summary>The metadata server's token for the account Cloud Run runs the program as.</summary>
    internal const string MetadataToken = $"http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes={StorageScope}";

    /// <summary>Storage's upload endpoint.</summary>
    internal const string Upload = "https://storage.googleapis.com/upload/storage/v1/b/";

    /// <summary>The longest token taken: Google's are well under it.</summary>
    private const int TokenLength = 4096;

    private readonly HttpClient client;

    /// <summary>The ledger in <paramref name="bucket"/>, through <paramref name="handler"/>: the network's, or a test's.</summary>
    /// <exception cref="ArgumentException">The bucket's name is not one Storage gives.</exception>
    public StorageLedger(string bucket, HttpMessageHandler handler)
    {
        if (!IsBucket(bucket))
        {
            throw new ArgumentException("The ledger's bucket is not a name Storage gives: 3 to 63 lower-case letters, digits, - and _.", nameof(bucket));
        }

        Bucket = bucket;
        client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>The bucket's name.</summary>
    public string Bucket { get; }

    /// <summary>The bucket the environment names by <paramref name="variable"/> (the ledger's, or the operator's log's), over the network, or null where it names none.</summary>
    public static StorageLedger? FromEnvironment(string variable = Variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } bucket
            ? new StorageLedger(bucket, new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            : null;

    /// <summary>Whether <paramref name="bucket"/> is a bucket's name as the ledger's is made: no dot, so never a domain's.</summary>
    internal static bool IsBucket(string bucket) =>
        bucket.Length is >= 3 and <= 63
        && bucket.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_')
        && char.IsAsciiLetterOrDigit(bucket[0])
        && char.IsAsciiLetterOrDigit(bucket[^1]);

    /// <inheritdoc/>
    public async Task<bool> WriteAsync(string name, byte[] entry, CancellationToken cancel)
    {
        string token;
        using (var asking = new HttpRequestMessage(HttpMethod.Get, MetadataToken))
        {
            asking.Headers.Add("Metadata-Flavor", "Google");
            using var answer = await SendAsync(asking, "the metadata server", cancel);
            if (answer.StatusCode != HttpStatusCode.OK)
            {
                throw new LedgerFailed($"the metadata server answered {(int)answer.StatusCode} to the token's request");
            }

            token = await ReadTokenAsync(answer, cancel) ?? throw new LedgerFailed("the metadata server answered no token");
        }

        var at = $"{Upload}{Bucket}/o?uploadType=media&ifGenerationMatch=0&name={Uri.EscapeDataString(name)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, at) { Content = new ByteArrayContent(entry) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendAsync(request, "Storage", cancel);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => true,
            // An entry of that name is there: written by an earlier run, and never replaced.
            HttpStatusCode.PreconditionFailed => false,
            _ => throw new LedgerFailed($"Storage answered {(int)response.StatusCode} to the entry's upload"),
        };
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
            throw new LedgerFailed($"{whom} could not be reached ({failed.HttpRequestError})");
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new LedgerFailed($"{whom} did not answer within {client.Timeout.TotalSeconds} seconds");
        }
    }

    /// <summary>The metadata server's answer: a token of the form a bearer token has.</summary>
    private static async Task<string?> ReadTokenAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancel);
            return await JsonSerializer.DeserializeAsync(body, LedgerJson.Default.LedgerToken, cancel) is { AccessToken: { Length: > 0 and <= TokenLength } token }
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

/// <summary>An entry of the ledger: what was deleted for good, and when; ids and times alone.</summary>
public static class LedgerEntry
{
    /// <summary>
    /// The entry, as JSON, of a team purged, and its name: the team and the time of the mark it is
    /// purged by. A team claimed is purged by that mark and no other, so a run that wrote the entry
    /// and ended before the deletion finds its entry there when run again, under the same name, and
    /// goes on; a team restored after a recovery of the database and marked again has a mark of
    /// another time, and so an entry of its own.
    /// </summary>
    /// <param name="team">The team.</param>
    /// <param name="deletedAt">When it was marked.</param>
    /// <param name="purgeAfter">When its 14 days ended, or when purge now brought them to.</param>
    /// <param name="deletedBy">The account that marked it; null where the operator did.</param>
    /// <param name="at">When the run wrote the entry.</param>
    /// <param name="execution">The job's execution, where it runs as one.</param>
    public static (string Name, byte[] Entry) TeamPurged(Guid team, DateTime deletedAt, DateTime purgeAfter, Guid? deletedBy, DateTimeOffset at, string? execution)
    {
        var marked = DateTime.SpecifyKind(deletedAt, DateTimeKind.Utc);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("kind", "team purged");
            json.WriteString("team", team);
            json.WriteString("deletedAt", marked);
            json.WriteString("purgeAfter", DateTime.SpecifyKind(purgeAfter, DateTimeKind.Utc));
            json.WriteString("deletedBy", deletedBy is { } by ? by.ToString("D") : "operator");
            json.WriteString("at", at.ToUniversalTime());
            if (execution is not null)
            {
                json.WriteString("execution", execution);
            }

            json.WriteEndObject();
        }

        var name = $"team-purged/{team:D}-{marked.ToString("yyyyMMdd'T'HHmmss.ffffff'Z'", CultureInfo.InvariantCulture)}.json";
        return (name, buffer.ToArray());
    }

    /// <summary>
    /// The operator's log's entry, as JSON, of a break-glass the purge ends, and its name: the entry
    /// the sign-in service writes as the operator's break-glass end (InfernoCloud.SignIn's
    /// OperatorLogEntry, which LedgerTests holds this to), field for field. Its name carries a fresh
    /// id of the attempt as well as the membership's, as an ending's does: written before the
    /// deletion commits, it names an act begun, and a deletion rolled back after it is written ends
    /// the same membership when run again, while the log never replaces an entry.
    /// </summary>
    /// <param name="team">The team.</param>
    /// <param name="supportPerson">The person on the support list, as the break-glass's team person names it; null where it names none.</param>
    /// <param name="account">The support account.</param>
    /// <param name="membership">The break-glass's membership.</param>
    /// <param name="at">When the run wrote it.</param>
    /// <param name="execution">The job's execution, where it runs as one.</param>
    public static (string Name, byte[] Entry) BreakGlassEnding(Guid team, Guid? supportPerson, Guid account, Guid membership, DateTimeOffset at, string? execution)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("action", "break-glass ending");
            json.WriteString("team", team);
            if (supportPerson is { } person)
            {
                json.WriteString("supportPerson", person);
            }

            json.WriteString("account", account);
            json.WriteString("membership", membership);
            json.WriteString("at", at.ToUniversalTime());
            if (execution is not null)
            {
                json.WriteString("execution", execution);
            }

            json.WriteEndObject();
        }

        return ($"break-glass/{membership:D}-ending-{Guid.CreateVersion7():D}.json", buffer.ToArray());
    }
}

/// <summary>The metadata server's answer to a token's request.</summary>
internal sealed record LedgerToken([property: JsonPropertyName("access_token")] string? AccessToken);

[JsonSerializable(typeof(LedgerToken))]
internal sealed partial class LedgerJson : JsonSerializerContext;
