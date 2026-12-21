using System.Buffers.Text;
using System.Net;
using System.Text;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

// The limit on anonymous begin (#646): each instance starts at most `Begins.Burst` sign-in ceremonies at once and
// `Begins.PerSecond` a second after, by a bucket of its own, apart from the asks' gate. A begin past it is
// answered "busy" before its body is read, and writes nothing: no ceremony, no event, and no log line that names
// anything of its caller.
[Collection(DatabaseCollection.Name)]
public sealed class BeginLimitTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Busy = """{"error":"busy"}""";

    private async Task<T> Look<T>(string sql)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel);
    }

    private Task<string> Written() =>
        Look<string>(
            """
            select format('ceremonies %s, events %s, passes %s',
                (select count(*) from account.webauthn_ceremony), (select count(*) from account.user_security_event),
                (select count(*) from account.page_pass))
            """
        );

    [Fact]
    public void TheBucketGivesItsBurstAndFillsByTheClockAtItsRate()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var bucket = new BeginBucket(clock, Begins.PerSecond, Begins.Burst);

        Assert.All(Enumerable.Range(0, Begins.Burst).Select(_ => bucket.Take()), take => Assert.Equal(new BeginTake(true, null), take));
        Assert.Equal(new BeginTake(false, 1), bucket.Take());
        Assert.Equal(new BeginTake(false, null), bucket.Take());

        // One a second's rate later: one, and no more.
        clock.Advance(TimeSpan.FromSeconds(1.0 / Begins.PerSecond));
        Assert.Equal(new BeginTake(true, null), bucket.Take());
        Assert.Equal(new BeginTake(false, null), bucket.Take());

        clock.Advance(TimeSpan.FromSeconds(0.5 / Begins.PerSecond));
        Assert.Equal(new BeginTake(false, null), bucket.Take());
        clock.Advance(TimeSpan.FromSeconds(0.5 / Begins.PerSecond));
        Assert.Equal(new BeginTake(true, null), bucket.Take());

        clock.Advance(Begins.LogEvery + TimeSpan.FromHours(1));
        Assert.All(Enumerable.Range(0, Begins.Burst).Select(_ => bucket.Take()), take => Assert.True(take.Taken));
        Assert.Equal(new BeginTake(false, 4), bucket.Take());
    }

    [Fact]
    public async Task ABeginPastTheBucketIsAnsweredBusyAndWritesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);

        for (var i = 0; i < Begins.Burst; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await site.BeginAsync()).Status);
        }

        var before = await Written();
        Assert.Equal($"ceremonies {Begins.Burst}, events 0, passes 0", before);

        const string Marked = "caller-mark-7f3a";
        void Dress(HttpRequestMessage request)
        {
            request.Headers.TryAddWithoutValidation("User-Agent", $"agent-{Marked}");
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.77");
            request.Headers.TryAddWithoutValidation("Cookie", $"__session={Marked}");
        }

        var mark = site.Log.Lines.Count;
        var turned = await site.PostAsync(SignInApi.BeginPath, $"not json {Marked}", dress: Dress);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Busy, true, false), (turned.Status, turned.Body, turned.NoStore, turned.SetsCookie));
        Assert.Equal(
            [$"Warning: Begins were turned away unread: 1 since the last such line; an instance starts {Begins.PerSecond} a second, {Begins.Burst} at once."],
            site.Log.Since(mark)
        );
        var again = await site.PostAsync(SignInApi.BeginPath, "{}", dress: Dress);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Busy), (again.Status, again.Body));
        Assert.Single(site.Log.Since(mark));
        Assert.DoesNotContain(site.Log.Lines, line => line.Contains(Marked, StringComparison.Ordinal) || line.Contains("203.0.113.77", StringComparison.Ordinal));
        Assert.Equal(before, await Written());

        clock.Advance(TimeSpan.FromSeconds(1.0 / Begins.PerSecond));
        Assert.Equal(HttpStatusCode.OK, (await site.BeginAsync()).Status);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Busy), ((await site.BeginAsync()).Status, (await site.BeginAsync()).Body));
        Assert.Equal($"ceremonies {Begins.Burst + 1}, events 0, passes 0", await Written());
    }

    [Fact]
    public async Task TheBucketAndTheAsksGateSayNothingOfEachOther()
    {
        await World.DeployAsync(cluster, Cancel);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);

        for (var i = 0; i < Begins.Burst; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await site.BeginAsync()).Status);
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await site.BeginAsync()).Status);
        var floor = clock.GetUtcNow() + Asks.Floor;
        var asks = Enumerable.Range(0, Asks.AtOnce).Select(i => AskAsync(site, $"nobody{i}@example.com")).ToList();
        await Until(() => clock.Waiting(floor) == Asks.AtOnce, "the asks never came to wait for their floor");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Busy), await AskAsync(site, "one.more@example.com"));

        clock.Advance(TimeSpan.FromSeconds(1.0 / Begins.PerSecond));
        Assert.Equal(HttpStatusCode.OK, (await site.BeginAsync()).Status);

        clock.Advance(floor - clock.GetUtcNow());
        Assert.All(await Task.WhenAll(asks), answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
    }

    private static readonly string[] UnderTheBucket = ["SignInSql.BeginAssertion"];

    private static readonly string[] ByALinksToken = ["SignInSql.BeginInvitationSignIn", "SignInSql.BeginRecovery", "SignInSql.BeginRegistration"];

    private static readonly string[] ByAPass = ["SignInSql.BeginNewPasskey"];

    [Fact]
    public async Task EveryCeremonyIsBegunUnderTheBucketOrByALinksTokenOrByAPass()
    {
        var (statements, _) = StatementScan.OfTheBuild();
        Assert.Equal(
            [.. UnderTheBucket.Concat(ByALinksToken).Concat(ByAPass).Order(StringComparer.Ordinal)],
            statements
                .Where(found => found.Text.Contains("insert into account.webauthn_ceremony", StringComparison.OrdinalIgnoreCase))
                .Select(found => found.Name)
                .Order(StringComparer.Ordinal)
        );

        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var token = Base64Url.EncodeToString(World.MadeUp());
        var ceremonies = await Look<long>("select count(*) from account.webauthn_ceremony");
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await site.PostAsync(SignInApi.OpenPath, $$"""{"team":"{{team.Team:D}}","token":"{{token}}"}""")).Status
        );
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.OpenRecoveryPath, $$"""{"token":"{{token}}"}""")).Status);
        Assert.Equal(ceremonies, await Look<long>("select count(*) from account.webauthn_ceremony"));
    }

    [Fact]
    public async Task APasskeysCeremonyIsBegunOnlyByTheAccountsFreshPass()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var address = World.OwnerAddress("alpha");

        async Task<string> PlantedAsync(string ago, Guid? team = null)
        {
            var pass = Base64Url.EncodeToString(World.MadeUp());
            await using var hand = cluster.AsSuperuser();
            await hand.RunAsync(
                """
                insert into account.page_pass (user_id, team_id, pass_hash, created_at, expires_at)
                values (@user, @team, @hash, now() - cast(@ago as interval), now() - cast(@ago as interval) + interval '5 minutes')
                """,
                Cancel,
                ("user", alpha.User),
                ("team", team is { } given ? (object)given : DBNull.Value),
                ("hash", System.Security.Cryptography.SHA256.HashData(Base64Url.DecodeFromChars(pass))),
                ("ago", ago)
            );
            return pass;
        }

        string Body(string? pass) => new System.Text.Json.Nodes.JsonObject { ["pass"] = pass, ["address"] = address, ["name"] = null }.ToJsonString();
        var ceremonies = await Look<long>("select count(*) from account.webauthn_ceremony");

        foreach (
            var body in new[]
            {
                $$"""{"address":"{{address}}","name":null}""",
                Body(Base64Url.EncodeToString(World.MadeUp())),
                Body(await PlantedAsync("6 minutes")),
                Body(await PlantedAsync("3 minutes")),
                Body(await PlantedAsync("0 minutes", alpha.Team)),
            }
        )
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.BeginPasskeyPath, body)).Status);
        }

        Assert.Equal(ceremonies, await Look<long>("select count(*) from account.webauthn_ceremony"));
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.BeginPasskeyPath, Body(await PlantedAsync("0 minutes")))).Status);
        Assert.Equal(ceremonies + 1, await Look<long>("select count(*) from account.webauthn_ceremony"));
    }

    private static async Task<(HttpStatusCode Status, string Body)> AskAsync(SignInSite site, string address)
    {
        var answer = await site.PostAsync(SignInApi.AskRecoveryPath, $$"""{"address":"{{address}}"}""");
        return (answer.Status, answer.Body);
    }

    private static async Task Until(Func<bool> holds, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!holds())
        {
            if (DateTime.UtcNow >= until)
            {
                Assert.Fail(what);
            }

            await Task.Delay(5, Cancel);
        }
    }
}
