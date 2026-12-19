using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The ledger's writer (#434 B8; Data/Ledger.cs) against a stand-in for the metadata server and
/// Storage: what it asks each, and what it makes of each answer; and a team's entry, its name and
/// what it holds, ids and times alone.
/// </summary>
public sealed class LedgerTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The metadata server and Storage stood in for: each request kept, each answered as told.</summary>
    private sealed class StoodIn(HttpStatusCode token, string tokenBody, HttpStatusCode upload) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string? Authorization, string? Flavor, string? Type, string Body)> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Asked.Add(
                (
                    request.Method,
                    request.RequestUri!.AbsoluteUri,
                    request.Headers.Authorization?.ToString(),
                    request.Headers.TryGetValues("Metadata-Flavor", out var flavor) ? string.Join(",", flavor) : null,
                    request.Content?.Headers.ContentType?.ToString(),
                    request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel)
                )
            );
            return request.RequestUri.Host == "metadata.google.internal"
                ? new HttpResponseMessage(token) { Content = new StringContent(tokenBody) }
                : new HttpResponseMessage(upload) { Content = new StringContent("{}") };
        }
    }

    private const string Token = """{"access_token":"ya29.a-token","expires_in":3599,"token_type":"Bearer"}""";

    private static readonly byte[] Entry = Encoding.UTF8.GetBytes("""{"kind":"team purged"}""");

    /// <summary>
    /// An entry uploaded once, to the bucket named, under its name, only if no object has it, with
    /// the program's token for Storage alone: written where Storage takes it; there already where it
    /// answers 412, which the ledger never replaces.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.PreconditionFailed, false)]
    public async Task AnEntryIsUploadedOnlyWhereNoneHasItsName(HttpStatusCode answer, bool written)
    {
        var stoodIn = new StoodIn(HttpStatusCode.OK, Token, answer);
        using var ledger = new StorageLedger("example-ledger", stoodIn);

        Assert.Equal(written, await ledger.WriteAsync("team-purged/a b.json", Entry, Cancel));

        Assert.Equal(2, stoodIn.Asked.Count);
        var (method, uri, authorization, flavor, _, _) = stoodIn.Asked[0];
        Assert.Equal(
            (HttpMethod.Get, "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/devstorage.read_write", null, "Google"),
            (method, uri, authorization, flavor)
        );
        var upload = stoodIn.Asked[1];
        Assert.Equal(
            (
                HttpMethod.Post,
                "https://storage.googleapis.com/upload/storage/v1/b/example-ledger/o?uploadType=media&ifGenerationMatch=0&name=team-purged%2Fa%20b.json",
                "Bearer ya29.a-token",
                null,
                "application/json",
                """{"kind":"team purged"}"""
            ),
            upload
        );
    }

    /// <summary>
    /// Every other answer is a failure, said by its status or kind alone: the token refused, no token,
    /// a token that is not one, the upload refused. Nothing is uploaded without a token.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, Token, HttpStatusCode.OK, "the metadata server answered 500 to the token's request", 1)]
    [InlineData(HttpStatusCode.OK, "{}", HttpStatusCode.OK, "the metadata server answered no token", 1)]
    [InlineData(HttpStatusCode.OK, "not json", HttpStatusCode.OK, "the metadata server answered no token", 1)]
    [InlineData(HttpStatusCode.OK, """{"access_token":"two words"}""", HttpStatusCode.OK, "the metadata server answered no token", 1)]
    [InlineData(HttpStatusCode.OK, Token, HttpStatusCode.Forbidden, "Storage answered 403 to the entry's upload", 2)]
    [InlineData(HttpStatusCode.OK, Token, HttpStatusCode.ServiceUnavailable, "Storage answered 503 to the entry's upload", 2)]
    public async Task AnyOtherAnswerFails(HttpStatusCode token, string tokenBody, HttpStatusCode upload, string why, int asked)
    {
        var stoodIn = new StoodIn(token, tokenBody, upload);
        using var ledger = new StorageLedger("example-ledger", stoodIn);

        var failed = await Assert.ThrowsAsync<LedgerFailed>(() => ledger.WriteAsync("team-purged/x.json", Entry, Cancel));

        Assert.Equal((why, null), (failed.Message, failed.InnerException));
        Assert.Equal(asked, stoodIn.Asked.Count);
    }

    /// <summary>A bucket's name with a dot, upper case, or out of length is refused before anything is asked.</summary>
    [Theory]
    [InlineData("ex.ample")]
    [InlineData("Example-ledger")]
    [InlineData("ab")]
    [InlineData("-example")]
    public void ABucketNameStorageDoesNotGiveIsRefused(string bucket) =>
        Assert.Throws<ArgumentException>(() => new StorageLedger(bucket, new StoodIn(HttpStatusCode.OK, Token, HttpStatusCode.OK)));

    /// <summary>
    /// A team's entry: named for the team and its mark's time, so that the same claim's entry has
    /// one name however often it is written, and a later mark of the same team another; holding the
    /// kind, the team, the mark's two times, who marked it (an account's id, or the operator), when
    /// it was written and by which execution, and nothing else.
    /// </summary>
    [Fact]
    public void ATeamsEntryIsNamedForItsMarkAndHoldsIdsAndTimes()
    {
        var team = Guid.Parse("01940000-0000-7000-8000-000000000001");
        var by = Guid.Parse("01940000-0000-7000-8000-000000000002");
        var marked = new DateTime(2026, 12, 3, 4, 5, 6, DateTimeKind.Utc).AddTicks(1234560);
        var due = marked.AddDays(14);
        var at = new DateTimeOffset(2026, 12, 17, 9, 7, 0, TimeSpan.FromHours(9));

        var (name, entry) = LedgerEntry.TeamPurged(team, marked, due, by, at, "jobs-abcde");
        var (again, _) = LedgerEntry.TeamPurged(team, marked, due, by, at.AddHours(1), null);
        var (later, _) = LedgerEntry.TeamPurged(team, marked.AddDays(20), due.AddDays(20), by, at, null);
        var (byOperator, operatorEntry) = LedgerEntry.TeamPurged(team, marked, due, null, at, null);

        Assert.Equal("team-purged/01940000-0000-7000-8000-000000000001-20261203T040506.123456Z.json", name);
        Assert.Equal(name, again);
        Assert.Equal(name, byOperator);
        Assert.NotEqual(name, later);
        Assert.Equal(
            """{"kind":"team purged","team":"01940000-0000-7000-8000-000000000001","deletedAt":"2026-12-03T04:05:06.123456Z","purgeAfter":"2026-12-17T04:05:06.123456Z","deletedBy":"01940000-0000-7000-8000-000000000002","at":"2026-12-17T00:07:00+00:00","execution":"jobs-abcde"}""",
            Encoding.UTF8.GetString(entry)
        );
        Assert.Equal("operator", JsonNode.Parse(operatorEntry)!["deletedBy"]!.GetValue<string>());
        Assert.Null(JsonNode.Parse(operatorEntry)!["execution"]);
    }

    /// <summary>
    /// A break-glass's ending as the purge writes it to the operator's log: the sign-in service's
    /// entry of the operator's own end, byte for byte, named for the membership and a fresh attempt,
    /// so that two attempts at the same ending have two names.
    /// </summary>
    [Fact]
    public void ABreakGlasssEndingIsTheOperatorsOwnEntryNamedForItsAttempt()
    {
        var team = Guid.Parse("01940000-0000-7000-8000-000000000001");
        var person = Guid.Parse("01940000-0000-7000-8000-000000000002");
        var account = Guid.Parse("01940000-0000-7000-8000-000000000003");
        var membership = Guid.Parse("01940000-0000-7000-8000-000000000004");
        var at = new DateTimeOffset(2026, 12, 17, 9, 7, 0, TimeSpan.FromHours(9));

        var (name, entry) = LedgerEntry.BreakGlassEnding(team, person, account, membership, at, "jobs-abcde");
        var (again, _) = LedgerEntry.BreakGlassEnding(team, person, account, membership, at, "jobs-abcde");
        var (_, operators) = InfernoCloud.SignIn.OperatorLogEntry.BreakGlass("break-glass ending", team, person, account, membership, at, null, "jobs-abcde");

        Assert.Equal(Encoding.UTF8.GetString(operators), Encoding.UTF8.GetString(entry));
        Assert.Matches("^break-glass/01940000-0000-7000-8000-000000000004-ending-[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[0-9a-f]{4}-[0-9a-f]{12}\\.json$", name);
        Assert.NotEqual(name, again);
    }
}
