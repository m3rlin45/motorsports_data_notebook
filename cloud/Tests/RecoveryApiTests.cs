using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// Recovery by email through the sign-in service's routes (#434, "The email address, and
/// recovery"; slice 5), with the passkey library and a software authenticator: the whole way from
/// the address to a new passkey, what is refused and how, and the ask's one answer, the same in
/// what it says and in when it is given whatever became of the address.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class RecoveryApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task Hand(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    private Task Plant(Guid user, int count) => World.PlantRecoveriesAsync(cluster, user, count, Cancel);

    [GeneratedRegex(@"/recovery#([A-Za-z0-9_-]{43})\n")]
    private static partial Regex LinkInText();

    private static string AskBody(string address) => new JsonObject { ["address"] = address }.ToJsonString();

    private static string OpenBody(string token) => new JsonObject { ["token"] = token }.ToJsonString();

    private static string FinishBody(string token, Guid ceremony, string credential) =>
        new JsonObject { ["token"] = token, ["ceremony"] = ceremony.ToString("D"), ["credential"] = JsonNode.Parse(credential) }.ToJsonString();

    /// <summary>An owner enrolled through the invitation's routes: the team, the account, and the authenticator holding the passkey.</summary>
    private async Task<(Guid Team, Guid Account, SoftAuthenticator Key)> EnrolAsync(SignInSite site)
    {
        var token = InvitationLink.NewToken();
        TeamMaking.Made made;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            made = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam("Alpha Racing", "Ada Owner", Address, InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var link = new InvitationLink(made.Team, token);
        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult)).Status);
        return (made.Team, SoftAuthenticator.UserHandleOf(opened.Options), key);
    }

    /// <summary>The account's pass by the passkey, or the refusal's status.</summary>
    private static async Task<Answer> SignInAsync(SignInSite site, SoftAuthenticator key, uint count)
    {
        var begun = await site.BeginAsync();
        return await site.FinishAsync(begun.Ceremony, key.Assert(begun.Options, SignInSite.Origin, count));
    }

    /// <summary>A session's token the whole way through the routes: pass, team's pass, code, token.</summary>
    private static async Task<string> SessionAsync(SignInSite site, Guid team, SoftAuthenticator key, uint count)
    {
        var pass = (await SignInAsync(site, key, count)).Json.GetProperty("pass").GetString()!;
        var teamPass = (await site.TeamAsync(pass, team)).Json.GetProperty("pass").GetString()!;
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var code = (await site.CodeAsync(teamPass, challenge)).Json.GetProperty("code").GetString()!;
        var token = await site.TokenAsync(code, verifier);
        Assert.Equal(HttpStatusCode.OK, token.Status);
        return token.Json.GetProperty("token").GetString()!;
    }

    /// <summary>
    /// The whole way: the address asked for (in another case than it was given), the link mailed
    /// to the account's address, the page's ceremony for the account (its address shown, no
    /// passkey of it excluded), the new passkey saved. The old passkey signs in no more, the old
    /// session is refused by the guard, and the new passkey signs in. No line of the service's log
    /// holds the address or the link's token.
    /// </summary>
    [Fact]
    public async Task ARecoveryByTheRoutesReplacesThePasskeyAndEndsTheSession()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var (team, account, old) = await EnrolAsync(site);
        var session = await SessionAsync(site, team, old, 1);

        var asked = await site.PostAsync(SignInApi.AskRecoveryPath, AskBody("Ada@Example.COM"));
        Assert.Equal((HttpStatusCode.OK, "{}", true, "application/json"), (asked.Status, asked.Body, asked.NoStore, asked.MediaType));

        var mail = Assert.Single(((RecordingMail)site.Mail).Sent);
        Assert.Equal((Address, RecoveryMail.Subject), (mail.Recipient, mail.Subject));
        var token = LinkInText().Match(mail.Text).Groups[1].Value;
        Assert.Contains($"https://auth.staging.inferno.racing/recovery#{token}\n", mail.Text, StringComparison.Ordinal);
        Assert.Equal(
            $"{account} {Convert.ToHexStringLower(SHA256.HashData(Base64Url.DecodeFromChars(token)))}, 30 minutes",
            await Look<string>("select format('%s %s, %s minutes', user_id, encode(token_hash, 'hex'), extract(epoch from expires_at - created_at)::int / 60) from account.recovery")
        );

        var opened = await site.PostAsync(SignInApi.OpenRecoveryPath, OpenBody(token));
        Assert.Equal((HttpStatusCode.OK, true), (opened.Status, opened.NoStore));
        Assert.Equal(Address, opened.Json.GetProperty("address").GetString());
        var options = opened.Options;
        Assert.Equal(account, SoftAuthenticator.UserHandleOf(options));
        Assert.Equal((Address, Address), (options.GetProperty("user").GetProperty("name").GetString(), options.GetProperty("user").GetProperty("displayName").GetString()));
        Assert.True(!options.TryGetProperty("excludeCredentials", out var excluded) || excluded.GetArrayLength() == 0);
        Assert.Equal("required", options.GetProperty("authenticatorSelection").GetProperty("userVerification").GetString());

        var key = new SoftAuthenticator();
        var finished = await site.PostAsync(SignInApi.FinishRecoveryPath, FinishBody(token, opened.Ceremony, key.Register(options, SignInSite.Origin)));
        Assert.Equal((HttpStatusCode.OK, """{"recovered":true}""", true), (finished.Status, finished.Body, finished.NoStore));

        Assert.Equal(
            $"place 1, id {Convert.ToHexStringLower(key.CredentialId)}",
            await Look<string>("select string_agg(format('place %s, id %s', place, encode(credential_id, 'hex')), '; ') from account.credential where user_id = @user", ("user", account))
        );
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsServerAsync(
                cluster,
                SHA256.HashData(Base64Url.DecodeFromChars(session)),
                connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel),
                Cancel
            )
        );
        Assert.Equal("guard: refused", refused.MessageText);
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), ((await SignInAsync(site, old, 2)).Status, (await SignInAsync(site, old, 3)).Body));
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(site, key, 1)).Status);

        // The link is spent.
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), ((await site.PostAsync(SignInApi.OpenRecoveryPath, OpenBody(token))).Status, Answer.RefusedBody));

        Assert.Contains(site.Log.Lines, line => line.StartsWith("Information: Recovery ", StringComparison.Ordinal) && line.Contains(" was mailed to its account's address in ", StringComparison.Ordinal));
        Assert.Contains(site.Log.Lines, line => line.StartsWith("Information: Recovery ", StringComparison.Ordinal) && line.Contains(" was finished: passkey ", StringComparison.Ordinal));
        Assert.DoesNotContain(
            site.Log.Lines,
            line => line.Contains(Address, StringComparison.OrdinalIgnoreCase) || line.Contains(token, StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// An address that is not one a link can be mailed to is refused at once; a link that names
    /// nothing, or is not a token, or a ceremony that is not the link's, is refused with the one
    /// answer that says nothing of why; and nothing is mailed.
    /// </summary>
    [Fact]
    public async Task WhatIsRefusedSaysNothingOfWhy()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await EnrolAsync(site);

        foreach (var address in new[] { "ada", "adé@example.com", "ada@example.com bob@example.com", "" })
        {
            var asked = await site.PostAsync(SignInApi.AskRecoveryPath, AskBody(address));
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (asked.Status, asked.Body));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.AskRecoveryPath, """{"address":"ada@example.com","more":1}""")).Status);
        foreach (var token in new[] { Secret.New().Text, "abc", "" })
        {
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), ((await site.PostAsync(SignInApi.OpenRecoveryPath, OpenBody(token))).Status, Answer.RefusedBody));
            var finished = await site.PostAsync(SignInApi.FinishRecoveryPath, FinishBody(token, Guid.CreateVersion7(), "{}"));
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (finished.Status, finished.Body));
        }

        Assert.Empty(((RecordingMail)site.Mail).Sent);
        Assert.Equal(0L, await Look<long>("select count(*) from account.recovery"));
    }

    /// <summary>A sender that never answers until it is given up.</summary>
    private sealed class SilentMail : IMailSender
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancel);
            throw new InvalidOperationException("A delay without end ended.");
        }
    }

    private static Task Until(Func<bool> holds, string what) => Until(holds, () => what);

    /// <param name="what">What is said if it never holds, made then.</param>
    private static async Task Until(Func<bool> holds, Func<string> what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!holds())
        {
            if (DateTime.UtcNow >= until)
            {
                Assert.Fail(what());
            }

            await Task.Delay(5, Cancel);
        }
    }

    /// <summary>What a failure says of the service's log: its last lines.</summary>
    private static string Logged(SignInSite site) => $"; the log's last lines:\n{string.Join("\n", site.Log.Lines.TakeLast(10))}";

    /// <summary>An answer as the page receives it: the status, every header but the date, the body.</summary>
    private static Task<string> AskAsync(SignInSite site, string address) => AskWithAsync(site, AskBody(address), Cancel);

    /// <inheritdoc cref="AskAsync"/>
    /// <param name="body">What is sent, whatever it is.</param>
    /// <param name="cancel">The asker's own: cancelled, the request is aborted.</param>
    private static async Task<string> AskWithAsync(SignInSite site, string body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, SignInApi.AskRecoveryPath) { Content = new StringContent(body, Encoding.UTF8) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.TryAddWithoutValidation("Origin", SignInSite.Origin);
        request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, ApiRoutes.WriteHeaderValue);
        using var response = await site.Client.SendAsync(request, cancel);
        var headers = response
            .Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .Select(header => $"{header.Key}: {string.Join(", ", header.Value)}")
            .Order(StringComparer.Ordinal);
        return $"{(int)response.StatusCode}\n{string.Join("\n", headers)}\n\n{await response.Content.ReadAsStringAsync(cancel)}";
    }

    /// <summary>
    /// Every ask is answered the same, in status, headers and body, and at the same moment, the
    /// floor after the address was read, and not a tick before: whether an account has the
    /// address or not, at its own cap or the environment's, when the send fails at once, throws what
    /// the work does not answer, or never answers (given up at the budget), when the database
    /// cannot be reached, and when it does not
    /// answer by the budget (the account's row held by another transaction: the ask's is rolled
    /// back, and nothing is made or mailed). What became of each is in the service's log alone,
    /// and no line of it holds the address.
    /// </summary>
    [Fact]
    public async Task EveryAskIsAnsweredTheSameAtTheFloor()
    {
        var unreachable = new DatabaseSettings("127.0.0.1", "inferno", "nobody", 1);
        var cases = new (string What, string Address, IMailSender Mail, bool Reachable, string Logged)[]
        {
            ("an address no account has", "nobody@example.com", new RecordingMail(), true, "Warning: A recovery was asked for an address that no account has"),
            ("an account's address", World.OwnerAddress("alpha"), new RecordingMail(), true, "Information: Recovery "),
            ("an account at its cap", World.OwnerAddress("bravo"), new RecordingMail(), true, "Warning: A recovery was asked for an account that has been mailed 3 within 24 hours"),
            (
                "the environment at its most, for an address's first link",
                World.OwnerAddress("alpha"),
                new RecordingMail(),
                true,
                $"Error: A recovery was asked when this environment has mailed {SignIn.MailDay.Staging.RecoveriesAtMost} recoveries in the UTC day, the most it mails"
            ),
            (
                "the environment at its count for an address's later links",
                World.OwnerAddress("alpha"),
                new RecordingMail(),
                true,
                $"Error: A recovery was asked for an account mailed one within 24 hours when this environment has mailed {SignIn.MailDay.Staging.Recoveries} recoveries in the UTC day"
            ),
            (
                "a send that fails",
                World.OwnerAddress("alpha"),
                new RecordingMail { Fails = new MailFailed(MailStep.Send, 503, null, "the mail service answered 503") },
                true,
                "Error: A recovery's link could not be said to be mailed: mail: the message cannot be said to be sent"
            ),
            (
                "a send that never answers",
                World.OwnerAddress("alpha"),
                new SilentMail(),
                true,
                "Error: An ask for a recovery was cut at 2500 ms, the most it may take, while its link was being sent"
            ),
            (
                "a send that throws what the work does not answer",
                World.OwnerAddress("alpha"),
                new RecordingMail { Fails = new InvalidOperationException("planted") },
                true,
                "Error: An ask for a recovery failed in a way its work does not answer (InvalidOperationException): what became of it is unknown."
            ),
            ("a database that cannot be reached", World.OwnerAddress("alpha"), new RecordingMail(), false, "Error: The database failed an ask for a recovery"),
            (
                "a database that does not answer by the budget",
                World.OwnerAddress("alpha"),
                new RecordingMail(),
                true,
                "Error: An ask for a recovery was cut at 2500 ms, the most it may take, before the database answered"
            ),
        };

        var answers = new List<string>();
        foreach (var (what, address, mail, reachable, logged) in cases)
        {
            await World.DeployAsync(cluster, Cancel);
            var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
            var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
            switch (what)
            {
                case "an account at its cap":
                    await Plant(bravo.User, SignIn.Recovery.PerAddress);
                    break;
                case "the environment at its most, for an address's first link":
                    await Plant(bravo.User, SignIn.MailDay.Staging.RecoveriesAtMost);
                    break;
                case "the environment at its count for an address's later links":
                    await Plant(bravo.User, SignIn.MailDay.Staging.Recoveries - 1);
                    await Plant(alpha.User, 1);
                    break;
            }

            var clock = new ManualClock(DateTimeOffset.UtcNow);
            var floor = clock.GetUtcNow() + SignIn.Asks.Floor;
            await using var site = new SignInSite(
                cluster,
                mail: mail,
                clock: clock,
                database: reachable ? null : MainDatabase.Open(unreachable)
            );

            // The time is moved to the budget first, which gives up a send or a transaction still
            // running, and then to a tick before the floor.
            var holds = what == "a database that does not answer by the budget";
            await using var held = holds
                ? await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.user_account where id = @user for update", ("user", alpha.User))
                : null;
            var answering = AskAsync(site, address);
            if (holds)
            {
                await RecoveryLockTests.WaitingAsync(cluster, 1);
            }
            else
            {
                await Until(() => clock.Waits(floor) || (mail is SilentMail silent && silent.Entered.Task.IsCompleted), $"{what}: the ask never came to wait");
            }

            clock.Advance(SignIn.Asks.Budget);
            await Until(() => clock.Waits(floor), $"{what}: the ask never came to wait for the floor");
            clock.Advance(SignIn.Asks.Floor - SignIn.Asks.Budget - TimeSpan.FromTicks(1));
            await Task.Delay(100, Cancel);
            Assert.False(answering.IsCompleted, $"{what}: answered before the floor");
            clock.Advance(TimeSpan.FromTicks(1));
            answers.Add(await answering.WaitAsync(TimeSpan.FromSeconds(30), Cancel));

            Assert.Contains(site.Log.Lines, line => line.StartsWith(logged, StringComparison.Ordinal));
            Assert.DoesNotContain(site.Log.Lines, line => line.Contains(address, StringComparison.OrdinalIgnoreCase));
            var sent = mail is RecordingMail recording ? recording.Sent.Count : 0;
            Assert.Equal(what == "an account's address" ? 1 : 0, sent);
            if (holds)
            {
                Assert.Equal(0L, await Look<long>("select count(*) from account.recovery"));
            }
        }

        Assert.StartsWith("200\n", answers[0], StringComparison.Ordinal);
        Assert.Contains("no-store", answers[0], StringComparison.Ordinal);
        Assert.EndsWith("\n\n{}", answers[0], StringComparison.Ordinal);
        Assert.All(answers, answer => Assert.Equal(answers[0], answer));
    }

    /// <summary>
    /// An ask whose asker goes away is carried to its end: for an account's address the recovery
    /// is made and its link mailed, and for an address no account has neither, wherever the ask
    /// was when its request was aborted, and the request is let go at the floor, as every ask's
    /// is; the log says the asker went away and where the ask was.
    /// "Before the lookup" is the ask waiting for the accounts' table, which the test holds; "after
    /// the commit" is the abort as the send begins; "during the send", while the send waits;
    /// "before the answer" while the answer waits for the floor.
    /// </summary>
    [Theory]
    [InlineData("before the lookup", true, "before the database answered")]
    [InlineData("before the lookup", false, "before the database answered")]
    [InlineData("after the commit", true, "while its link was being sent")]
    [InlineData("during the send", true, "while its link was being sent")]
    [InlineData("before the answer", true, "after its work, before its answer was due")]
    [InlineData("before the answer", false, "after its work, before its answer was due")]
    public async Task AnAskWhoseAskerWentAwayIsCarriedToItsEnd(string when, bool known, string logged)
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var address = known ? World.OwnerAddress("alpha") : "nobody@example.com";
        using var away = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mail = new RecordingMail
        {
            Sending = async () =>
            {
                if (when == "after the commit")
                {
                    await away.CancelAsync();
                }

                sending.TrySetResult();
                if (when == "during the send")
                {
                    await go.Task;
                }
            },
        };
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var floor = clock.GetUtcNow() + SignIn.Asks.Floor;
        var aborted = new AbortedRequest();
        await using var site = new SignInSite(cluster, mail: mail, clock: clock, more: services => services.AddSingleton<IStartupFilter>(aborted));

        // The ask is let go only after its asker went away and the service has seen it.
        Task<string> asking;
        if (when == "before the lookup")
        {
            var held = await RecoveryLockTests.Held.BeginAsync(cluster, "lock table account.user_account in exclusive mode");
            try
            {
                asking = AskWithAsync(site, AskBody(address), away.Token);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await away.CancelAsync();
                await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
            }
            finally
            {
                await held.DisposeAsync();
            }
        }
        else
        {
            asking = AskWithAsync(site, AskBody(address), away.Token);
            switch (when)
            {
                case "after the commit":
                    await sending.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    break;
                case "during the send":
                    await sending.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    await away.CancelAsync();
                    await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    go.TrySetResult();
                    break;
                default:
                    await Until(() => clock.Waits(floor), "the ask never came to wait for the floor");
                    await away.CancelAsync();
                    await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    break;
            }
        }

        // Its work done, the ask waits for its floor, and is let go at it: the test's client is
        // answered (with its own cancellation) when the service lets the request go.
        await Until(() => clock.Waits(floor), "the ask never came to wait for the floor");
        Assert.False(aborted.Ended.Task.IsCompleted, "the ask was let go before its floor");
        clock.Advance(floor - clock.GetUtcNow());
        await aborted.Ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(TimeSpan.FromSeconds(30), Cancel));

        var line = $"Warning: The asker of a recovery went away {logged}: the ask was carried to its end, as the line before it says.";
        await Until(() => site.Log.Lines.Contains(line), () => $"never logged: {line}{Logged(site)}");
        var lines = site.Log.Lines;
        Assert.Equal([], lines.Where(one => one.StartsWith("Error: ", StringComparison.Ordinal)));
        Assert.StartsWith(
            known ? "Information: Recovery " : "Warning: A recovery was asked for an address that no account has",
            lines[^2],
            StringComparison.Ordinal
        );
        Assert.Equal(line, lines[^1]);
        Assert.Equal((known ? 1L : 0L, known ? 1 : 0), (await Look<long>("select count(*) from account.recovery"), mail.Sent.Count));
        Assert.DoesNotContain(lines, one => one.Contains(address, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// An instance takes <see cref="SignIn.Asks.AtOnce"/> asks at once. One more is answered
    /// at once, before its body is read, with the gate's one answer, the same whatever the body
    /// holds (an account's address, an address no account has, not JSON, nothing), and nothing is
    /// written or mailed for it; once one of those in hand is answered, the next is taken.
    /// </summary>
    [Fact]
    public async Task AnInstanceTakesAtMostItsCountOfAsksAtOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail, clock: clock);

        // One ask, and a second later the rest of the most: each waits for its floor.
        var first = clock.GetUtcNow() + SignIn.Asks.Floor;
        var inHand = new List<Task<string>> { AskAsync(site, "nobody@example.com") };
        await Until(() => clock.Waiting(first) == 1, "the first ask never came to wait for its floor");
        clock.Advance(TimeSpan.FromSeconds(1));
        var rest = clock.GetUtcNow() + SignIn.Asks.Floor;
        inHand.AddRange(Enumerable.Range(1, SignIn.Asks.AtOnce - 1).Select(i => AskAsync(site, $"nobody{i}@example.com")));
        await Until(() => clock.Waiting(rest) == SignIn.Asks.AtOnce - 1, "the rest never came to wait for their floor");

        // Turned away at once: the time does not move, and an ask taken would wait for it.
        var mark = site.Log.Lines.Count;
        string[] bodies = [AskBody(World.OwnerAddress("alpha")), AskBody("nobody@example.com"), "not json", ""];
        var turnedAway = new List<string>();
        foreach (var body in bodies)
        {
            turnedAway.Add(await AskWithAsync(site, body, Cancel).WaitAsync(TimeSpan.FromSeconds(30), Cancel));
        }

        Assert.StartsWith("503\n", turnedAway[0], StringComparison.Ordinal);
        Assert.Contains("no-store", turnedAway[0], StringComparison.Ordinal);
        Assert.EndsWith("\n\n{\"error\":\"busy\"}", turnedAway[0], StringComparison.Ordinal);
        Assert.All(turnedAway, answer => Assert.Equal(turnedAway[0], answer));
        Assert.Equal(
            Enumerable.Repeat($"Warning: An ask for a recovery was turned away unread: this instance has {SignIn.Asks.AtOnce} in hand.", bodies.Length),
            site.Log.Since(mark)
        );
        Assert.Equal((0L, 0), (await Look<long>("select count(*) from account.recovery"), mail.Sent.Count));
        Assert.All(inHand, ask => Assert.False(ask.IsCompleted));

        // The first answered, the next is taken in its place, and one more is still turned away.
        clock.Advance(first - clock.GetUtcNow());
        Assert.StartsWith("200\n", await inHand[0].WaitAsync(TimeSpan.FromSeconds(30), Cancel), StringComparison.Ordinal);
        var next = clock.GetUtcNow() + SignIn.Asks.Floor;
        var taken = AskAsync(site, World.OwnerAddress("alpha"));
        await Until(() => clock.Waiting(next) == 1, "the next ask was not taken");
        Assert.Equal(turnedAway[0], await AskWithAsync(site, AskBody("nobody@example.com"), Cancel).WaitAsync(TimeSpan.FromSeconds(30), Cancel));

        clock.Advance(SignIn.Asks.Floor);
        foreach (var ask in inHand.Skip(1).Append(taken))
        {
            Assert.StartsWith("200\n", await ask.WaitAsync(TimeSpan.FromSeconds(30), Cancel), StringComparison.Ordinal);
        }

        Assert.Equal((1L, 1), (await Look<long>("select count(*) from account.recovery"), mail.Sent.Count));
    }

    /// <summary>On the service's own clock too, the answer is not given before the floor.</summary>
    [Fact]
    public async Task OnTheRealClockTheAnswerWaitsForTheFloor()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var watch = Stopwatch.StartNew();

        var asked = await site.PostAsync(SignInApi.AskRecoveryPath, AskBody("nobody@example.com"));

        Assert.Equal((HttpStatusCode.OK, "{}"), (asked.Status, asked.Body));
        Assert.True(watch.Elapsed >= SignIn.Asks.Floor - TimeSpan.FromMilliseconds(20), $"answered after {watch.Elapsed}");
    }
}
