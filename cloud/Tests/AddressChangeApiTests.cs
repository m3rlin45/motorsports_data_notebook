using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

// The account's page and a change of its address through the sign-in service's routes (#434, "The email address,
// and recovery"; slice 5), with the passkey library and a software authenticator: the whole way from the page to
// the new address and the old one told, what is refused and how, the ask's one answer, the same in what it says
// and in when it is given whatever the address and whatever became of the ask, and a notice that cannot be sent.
[Collection(DatabaseCollection.Name)]
public sealed partial class AddressChangeApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    private const string NewAddress = "grace@example.com";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    [GeneratedRegex(@"/address#([A-Za-z0-9_-]{43})\n")]
    private static partial Regex LinkInText();

    private static string PassBody(string pass) => new JsonObject { ["pass"] = pass }.ToJsonString();

    private static string AskBody(string pass, string address) => new JsonObject { ["pass"] = pass, ["address"] = address }.ToJsonString();

    private static string ConfirmBody(string pass, string token) => new JsonObject { ["pass"] = pass, ["token"] = token }.ToJsonString();

    private static string RecoveryBody(string address) => new JsonObject { ["address"] = address }.ToJsonString();

    private static async Task<Answer> PostAskAsync(SignInSite site, ManualClock clock, string path, string body)
    {
        var floor = clock.GetUtcNow() + SignIn.Asks.Floor;
        var answering = site.PostAsync(path, body);
        await Until(() => answering.IsCompleted || clock.Waits(floor), () => $"the ask never came to wait for its floor{Logged(site)}");
        clock.Advance(SignIn.Asks.Floor);
        return await answering.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
    }

    private async Task<string> PlantedPassAsync(Guid user)
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @hash, now() + interval '5 minutes')",
            Cancel,
            ("user", user),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass)))
        );
        return pass;
    }

    private async Task<(Guid Team, Guid Account, SoftAuthenticator Key)> EnrolAsync(SignInSite site, string name = "Alpha Racing", string address = Address)
    {
        var token = InvitationLink.NewToken();
        TeamMaking.Made made;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            made = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam(name, "Ada Owner", address, InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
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

    private static async Task<string> PassAsync(SignInSite site, SoftAuthenticator key, uint count)
    {
        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, key.Assert(begun.Options, SignInSite.Origin, count));
        Assert.Equal(HttpStatusCode.OK, finished.Status);
        return finished.Json.GetProperty("pass").GetString()!;
    }

    [Fact]
    public async Task AChangeByTheRoutesMovesTheAddressAndTellsTheOldOne()
    {
        await World.DeployAsync(cluster, Cancel);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);
        var mail = (RecordingMail)site.Mail;
        var (team, account, key) = await EnrolAsync(site);
        var pass = await PassAsync(site, key, 1);
        var teamPass = (await site.TeamAsync(pass, team)).Json.GetProperty("pass").GetString()!;
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var code = (await site.CodeAsync(teamPass, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))))).Json.GetProperty("code").GetString()!;
        var session = (await site.TokenAsync(code, verifier)).Json.GetProperty("token").GetString()!;

        var page = await site.PostAsync(SignInApi.ReadAccountPath, PassBody(pass));
        Assert.Equal((HttpStatusCode.OK, true), (page.Status, page.NoStore));
        Assert.Equal(Address, page.Json.GetProperty("address").GetString());
        Assert.Equal(
            "signed in, passkey used, enrolled",
            string.Join(", ", page.Json.GetProperty("events").EnumerateArray().Select(each => each.GetProperty("kind").GetString()))
        );
        var latest = page.Json.GetProperty("events")[0];
        Assert.Equal(["id", "kind", "at", "detail"], latest.EnumerateObject().Select(member => member.Name));
        Assert.Equal(TimeSpan.Zero, latest.GetProperty("at").GetDateTimeOffset().Offset);

        var askedAt = clock.GetUtcNow();
        var asked = await PostAskAsync(site, clock, SignInApi.AskAddressPath, AskBody(pass, "Grace@Example.COM"));
        Assert.Equal((HttpStatusCode.OK, "{}", true, "application/json"), (asked.Status, asked.Body, asked.NoStore, asked.MediaType));
        var linkMail = Assert.Single(mail.Sent);
        Assert.Equal((NewAddress, AddressChangeMail.LinkSubject), (linkMail.Recipient, linkMail.Subject));
        var token = LinkInText().Match(linkMail.Text).Groups[1].Value;
        Assert.Contains($"https://auth.staging.inferno.racing/address#{token}\n", linkMail.Text, StringComparison.Ordinal);
        Assert.Equal(
            $"{account} {NewAddress} {Convert.ToHexStringLower(SHA256.HashData(Base64Url.DecodeFromChars(token)))}, 00:30:00",
            await Look<string>(
                "select format('%s %s %s, %s', user_id, new_email, encode(token_hash, 'hex'), expires_at - @asked) from account.address_change",
                ("asked", askedAt)
            )
        );

        var confirming = await PassAsync(site, key, 2);
        var confirmed = await site.PostAsync(SignInApi.ConfirmAddressPath, ConfirmBody(confirming, token));
        Assert.Equal((HttpStatusCode.OK, """{"changed":true}""", true), (confirmed.Status, confirmed.Body, confirmed.NoStore));
        Assert.Equal(2, mail.Sent.Count);
        var notice = mail.Sent[1];
        Assert.Equal((Address, AddressChangeMail.NoticeSubject), (notice.Recipient, notice.Subject));
        Assert.DoesNotContain("grace", notice.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ada", notice.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(NewAddress, await Look<string>("select email from account.user_account where id = @user", ("user", account)));

        var after = await site.PostAsync(SignInApi.ReadAccountPath, PassBody(confirming));
        Assert.Equal(NewAddress, after.Json.GetProperty("address").GetString());
        var changed = after.Json.GetProperty("events")[0];
        Assert.Equal("address changed", changed.GetProperty("kind").GetString());
        Assert.StartsWith("by change ", changed.GetProperty("detail").GetString(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await site.BeginAsync()).Status);
        await PassAsync(site, key, 3);
        Assert.Equal(
            team,
            await World.AsServerAsync(
                cluster,
                SHA256.HashData(Base64Url.DecodeFromChars(session)),
                connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel),
                Cancel
            )
        );

        Assert.Equal(HttpStatusCode.OK, (await PostAskAsync(site, clock, SignInApi.AskRecoveryPath, RecoveryBody(Address))).Status);
        Assert.Equal(2, mail.Sent.Count);
        Assert.Equal(HttpStatusCode.OK, (await PostAskAsync(site, clock, SignInApi.AskRecoveryPath, RecoveryBody(NewAddress))).Status);
        Assert.Equal((NewAddress, RecoveryMail.Subject), (mail.Sent[2].Recipient, mail.Sent[2].Subject));

        Assert.Contains(site.Log.Lines, line => line.StartsWith("Information: Change of address ", StringComparison.Ordinal) && line.EndsWith(" was made.", StringComparison.Ordinal));
        Assert.DoesNotContain(
            site.Log.Lines,
            line =>
                line.Contains("ada@", StringComparison.OrdinalIgnoreCase)
                || line.Contains("grace@", StringComparison.OrdinalIgnoreCase)
                || line.Contains(token, StringComparison.Ordinal)
                || line.Contains(pass, StringComparison.Ordinal)
                || line.Contains(confirming, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task WhatIsRefusedIsRefusedAtOnceAndSaysNothingOfWhy()
    {
        await World.DeployAsync(cluster, Cancel);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);
        var (team, _, key) = await EnrolAsync(site);
        var (_, _, bravosKey) = await EnrolAsync(site, "Bravo Racing", "bravo@example.com");
        var pass = await PassAsync(site, key, 1);
        var teamPass = (await site.TeamAsync(pass, team)).Json.GetProperty("pass").GetString()!;
        var bravosPass = await PassAsync(site, bravosKey, 1);
        var bravosLink = Secret.New();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "insert into account.address_change (user_id, new_email, token_hash, expires_at) select user_id, 'planted@example.com', @link, now() + interval '30 minutes' from account.page_pass where pass_hash = @hash",
                Cancel,
                ("link", bravosLink.Hash),
                ("hash", SHA256.HashData(Base64Url.DecodeFromChars(bravosPass)))
            );
        }

        var ended = await PassAsync(site, key, 2);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update account.page_pass set expires_at = now() - interval '1 second' where pass_hash = @hash", Cancel, ("hash", SHA256.HashData(Base64Url.DecodeFromChars(ended))));
        }

        async Task<Answer> RefusedAsync(string path, string body, string step, string why)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(path, body);
            Assert.Equal([$"Warning: A sign-in step was refused at {step}: {why}."], site.Log.Since(mark));
            return answer;
        }

        var notAccounts = "the pass is not an account's pass that is unexpired";
        var notLive = new[] { Secret.New().Text, teamPass, ended };
        var refused = new List<Answer>
        {
            await RefusedAsync(SignInApi.ReadAccountPath, PassBody(teamPass), "account read", notAccounts),
            await RefusedAsync(SignInApi.ReadAccountPath, PassBody(ended), "account read", notAccounts),
            await RefusedAsync(SignInApi.AskAddressPath, AskBody(teamPass, NewAddress), "address ask", notAccounts),
            await RefusedAsync(SignInApi.AskAddressPath, AskBody(ended, NewAddress), "address ask", notAccounts),
            await RefusedAsync(SignInApi.AskAddressPath, AskBody(pass, "grace"), "address ask", "the address is not a plain one"),
            await RefusedAsync(SignInApi.ConfirmAddressPath, ConfirmBody(teamPass, bravosLink.Text), "address confirm", notAccounts),
            await RefusedAsync(SignInApi.ConfirmAddressPath, ConfirmBody(ended, bravosLink.Text), "address confirm", notAccounts),
            await RefusedAsync(SignInApi.ConfirmAddressPath, ConfirmBody(pass, bravosLink.Text), "address confirm", "the link names another account's change of address"),
            await RefusedAsync(
                SignInApi.ConfirmAddressPath,
                ConfirmBody(pass, Secret.New().Text),
                "address confirm",
                "the link names no change of address that can be made: unknown, made, ended or expired"
            ),
        };
        foreach (var each in notLive.Append("abc"))
        {
            refused.Add(await site.PostAsync(SignInApi.ReadAccountPath, PassBody(each)));
            refused.Add(await site.PostAsync(SignInApi.AskAddressPath, AskBody(each, NewAddress)));
            refused.Add(await site.PostAsync(SignInApi.ConfirmAddressPath, ConfirmBody(each, Secret.New().Text)));
        }

        foreach (var address in new[] { "grace", "grâce@example.com", "grace@example.com bob@example.com", "" })
        {
            refused.Add(await site.PostAsync(SignInApi.AskAddressPath, AskBody(pass, address)));
        }

        foreach (var token in new[] { Secret.New().Text, "abc", "", bravosLink.Text })
        {
            refused.Add(await site.PostAsync(SignInApi.ConfirmAddressPath, ConfirmBody(pass, token)));
        }

        refused.Add(await site.PostAsync(SignInApi.ReadAccountPath, """{"pass":"x","more":1}"""));
        refused.Add(await site.PostAsync(SignInApi.AskAddressPath, $$"""{"pass":"{{pass}}"}"""));
        refused.Add(await site.PostAsync(SignInApi.ConfirmAddressPath, "not json"));

        Assert.All(refused, answer => Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (answer.Status, answer.Body, answer.NoStore)));
        Assert.Empty(((RecordingMail)site.Mail).Sent);
        Assert.Equal(1L, await Look<long>("select count(*) from account.address_change"));
        Assert.Equal(Address, await Look<string>("select email from account.user_account where email = @email", ("email", Address)));
    }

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

    private static string Logged(SignInSite site) => $"; the log's last lines:\n{string.Join("\n", site.Log.Lines.TakeLast(10))}";

    private static async Task<string> AnswerOfAsync(SignInSite site, string path, string body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8) };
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

    [Fact]
    public async Task EveryAskIsAnsweredTheSameAtTheFloor()
    {
        var cases = new (string What, string Address, IMailSender Mail, string Logged)[]
        {
            ("a free address", NewAddress, new RecordingMail(), "Information: Change of address "),
            ("another account's address", World.OwnerAddress("bravo"), new RecordingMail(), "Warning: Change of address "),
            ("the account's own address", World.OwnerAddress("alpha"), new RecordingMail(), "Warning: Change of address "),
            ("an invited address", World.OwnerAddress("charlie"), new RecordingMail(), "Warning: Change of address "),
            ("the account at its count", NewAddress, new RecordingMail(), "Warning: A change of address was asked for by an account that has asked for 3 within 24 hours"),
            (
                "the environment at its count",
                NewAddress,
                new RecordingMail(),
                $"Error: A change of address was asked for when this environment's accounts have asked for {SignIn.MailDay.Staging.AddressChanges} in the UTC day"
            ),
            (
                "a send that fails",
                NewAddress,
                new RecordingMail { Fails = new MailFailed(MailStep.Send, 503, null, "the mail service answered 503") },
                "Error: A change of address's link could not be said to be mailed: mail: the message cannot be said to be sent"
            ),
            ("a send that never answers", NewAddress, new SilentMail(), "Error: An ask for a change of address was cut at 2500 ms, the most it may take, while its link was being sent"),
            ("a database that fails", NewAddress, new RecordingMail(), "Error: The database failed an ask for a change of address"),
            (
                "a database that does not answer by the budget",
                NewAddress,
                new RecordingMail(),
                "Error: An ask for a change of address was cut at 2500 ms, the most it may take, before the database answered"
            ),
        };

        var answers = new List<string>();
        foreach (var (what, address, mail, logged) in cases)
        {
            await World.DeployAsync(cluster, Cancel);
            var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
            var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
            await using (var database = cluster.Service(TestCluster.Logins.SignIn))
            {
                Assert.IsType<TeamMaking.Made>(
                    await new SignInDatabase(database).MakeTeamAsync(
                        new NewTeam("charlie", "Owner of charlie", World.OwnerAddress("charlie"), World.MadeUp(), DateTimeOffset.UtcNow.AddDays(7)),
                        World.Unmailed,
                        Cancel
                    )
                );
            }

            switch (what)
            {
                case "the account at its count":
                    await World.PlantAddressChangesAsync(cluster, alpha.User, SignIn.AddressChange.PerAccount, Cancel);
                    break;
                case "the environment at its count":
                    await World.PlantAddressChangesAsync(cluster, bravo.User, SignIn.MailDay.Staging.AddressChanges, Cancel);
                    break;
            }

            var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            await using (var hand = cluster.AsSuperuser())
            {
                await hand.RunAsync(
                    "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @hash, now() + interval '5 minutes')",
                    Cancel,
                    ("user", alpha.User),
                    ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass)))
                );
            }

            var clock = new ManualClock(DateTimeOffset.UtcNow);
            var floor = clock.GetUtcNow() + SignIn.Asks.Floor;
            await using var site = new SignInSite(cluster, mail: mail, clock: clock);

            // The time is moved to the budget first, which gives up a send or a transaction still
            // running, and then to a tick before the floor.
            var holds = what.StartsWith("a database", StringComparison.Ordinal);
            await using var held = holds
                ? await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.user_account where id = @user for update", ("user", alpha.User))
                : null;
            var answering = AnswerOfAsync(site, SignInApi.AskAddressPath, AskBody(pass, address), Cancel);
            if (holds)
            {
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                if (what == "a database that fails")
                {
                    await using var look = cluster.AsSuperuser();
                    await look.RunAsync(
                        "select pg_terminate_backend(pid) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'",
                        Cancel
                    );
                }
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
            string[] addresses = [NewAddress, World.OwnerAddress("alpha"), World.OwnerAddress("bravo"), World.OwnerAddress("charlie"), pass];
            Assert.DoesNotContain(site.Log.Lines, line => addresses.Any(each => line.Contains(each, StringComparison.OrdinalIgnoreCase)));
            string[] mailed = what == "a free address" ? [NewAddress] : [];
            Assert.Equal(mailed, mail is RecordingMail recording ? recording.Sent.Select(each => each.Recipient) : []);
            Assert.Equal(World.OwnerAddress("alpha"), await Look<string>("select email from account.user_account where id = @user", ("user", alpha.User)));
        }

        Assert.StartsWith("200\n", answers[0], StringComparison.Ordinal);
        Assert.Contains("no-store", answers[0], StringComparison.Ordinal);
        Assert.EndsWith("\n\n{}", answers[0], StringComparison.Ordinal);
        Assert.All(answers, answer => Assert.Equal(answers[0], answer));
    }

    [Fact]
    public async Task OneGateTakesTheAsksOfBothKinds()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var pass = await PlantedPassAsync(alpha.User);

        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);
        var floor = clock.GetUtcNow() + SignIn.Asks.Floor;
        var half = SignIn.Asks.AtOnce / 2;
        var inHand = Enumerable
            .Range(0, half)
            .Select(i => AnswerOfAsync(site, SignInApi.AskRecoveryPath, new JsonObject { ["address"] = $"nobody{i}@example.com" }.ToJsonString(), Cancel))
            .Concat(Enumerable.Range(0, SignIn.Asks.AtOnce - half).Select(i => AnswerOfAsync(site, SignInApi.AskAddressPath, AskBody(pass, $"new{i}@example.com"), Cancel)))
            .ToList();
        await Until(() => clock.Waiting(floor) == SignIn.Asks.AtOnce, "the asks never all came to wait for their floor");

        var mark = site.Log.Lines.Count;
        var recovery = await AnswerOfAsync(site, SignInApi.AskRecoveryPath, new JsonObject { ["address"] = "nobody@example.com" }.ToJsonString(), Cancel);
        var change = await AnswerOfAsync(site, SignInApi.AskAddressPath, AskBody(pass, NewAddress), Cancel);

        Assert.StartsWith("503\n", recovery, StringComparison.Ordinal);
        Assert.EndsWith("\n\n{\"error\":\"busy\"}", recovery, StringComparison.Ordinal);
        Assert.Equal(recovery, change);
        Assert.Equal(
            [
                $"Warning: An ask for a recovery was turned away unread: this instance has {SignIn.Asks.AtOnce} in hand.",
                $"Warning: An ask for a change of address was turned away unread: this instance has {SignIn.Asks.AtOnce} in hand.",
            ],
            site.Log.Since(mark)
        );

        clock.Advance(SignIn.Asks.Floor);
        foreach (var ask in inHand)
        {
            Assert.StartsWith("200\n", await ask.WaitAsync(TimeSpan.FromSeconds(30), Cancel), StringComparison.Ordinal);
        }

        var next = clock.GetUtcNow() + SignIn.Asks.Floor;
        var taken = AnswerOfAsync(site, SignInApi.AskAddressPath, AskBody(pass, NewAddress), Cancel);
        await Until(() => clock.Waiting(next) == 1, "the next ask was not taken");
        clock.Advance(SignIn.Asks.Floor);
        Assert.StartsWith("200\n", await taken.WaitAsync(TimeSpan.FromSeconds(30), Cancel), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAskWhoseAskerWentAwayIsCarriedToItsEnd()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var pass = await PlantedPassAsync(alpha.User);

        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var floor = clock.GetUtcNow() + SignIn.Asks.Floor;
        var mail = new RecordingMail();
        var aborted = new AbortedRequest();
        await using var site = new SignInSite(cluster, mail: mail, clock: clock, more: services => services.AddSingleton<IStartupFilter>(aborted));
        using var away = CancellationTokenSource.CreateLinkedTokenSource(Cancel);

        var asking = AnswerOfAsync(site, SignInApi.AskAddressPath, AskBody(pass, NewAddress), away.Token);
        await Until(() => clock.Waits(floor), "the ask never came to wait for the floor");
        await away.CancelAsync();
        await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);

        clock.Advance(SignIn.Asks.Floor);
        await aborted.Ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(TimeSpan.FromSeconds(30), Cancel));
        var line = "Warning: The asker of a change of address went away after its work, before its answer was due: the ask was carried to its end, as the line before it says.";
        await Until(() => site.Log.Lines.Contains(line), () => $"never logged: {line}{Logged(site)}");

        Assert.StartsWith("Information: Change of address ", site.Log.Lines[^2], StringComparison.Ordinal);
        Assert.Equal((1L, 1), (await Look<long>("select count(*) from account.address_change"), mail.Sent.Count));
    }

    [Theory]
    [InlineData("recovery", true)]
    [InlineData("recovery", false)]
    [InlineData("change", true)]
    [InlineData("change", false)]
    public async Task AnAskWhoseAskerWentAwayKeepsItsPlaceUntilItsFloor(string kind, bool mailed)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var pass = await PlantedPassAsync(alpha.User);
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mail = new RecordingMail
        {
            Sending = async () =>
            {
                sending.TrySetResult();
                await go.Task;
            },
        };
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var aborted = new AbortedRequest();
        await using var site = new SignInSite(cluster, mail: mail, clock: clock, more: services => services.AddSingleton<IStartupFilter>(aborted));
        var (path, body) =
            kind == "recovery"
                ? (SignInApi.AskRecoveryPath, RecoveryBody(mailed ? World.OwnerAddress("alpha") : "nobody@example.com"))
                : (SignInApi.AskAddressPath, AskBody(pass, mailed ? NewAddress : World.OwnerAddress("bravo")));

        var floor = clock.GetUtcNow() + SignIn.Asks.Floor;
        using var away = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var asking = AnswerOfAsync(site, path, body, away.Token);
        if (mailed)
        {
            await sending.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        }
        else
        {
            await Until(() => clock.Waits(floor), "the ask never came to wait for its floor");
        }

        // The rest of the gate, read a second later: their floor is a second after the ask's.
        clock.Advance(TimeSpan.FromSeconds(1));
        var later = clock.GetUtcNow() + SignIn.Asks.Floor;
        var rest = Enumerable
            .Range(0, SignIn.Asks.AtOnce - 1)
            .Select(i => AnswerOfAsync(site, SignInApi.AskRecoveryPath, RecoveryBody($"nobody{i}@example.com"), Cancel))
            .ToList();
        await Until(() => clock.Waiting(later) == SignIn.Asks.AtOnce - 1, "the rest never came to wait for their floor");

        // The asker goes away; a link being sent is let go after the service has seen it.
        await away.CancelAsync();
        await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        go.TrySetResult();
        await Until(() => clock.Waits(floor) || aborted.Ended.Task.IsCompleted, "the ask neither came to wait for its floor nor was let go");
        Assert.False(aborted.Ended.Task.IsCompleted, "the ask was let go before its floor");

        // A tick before the floor its place is still taken; at the floor it is given back.
        clock.Advance(floor - clock.GetUtcNow() - TimeSpan.FromTicks(1));
        var busy = await AnswerOfAsync(site, SignInApi.AskRecoveryPath, "", Cancel);
        Assert.StartsWith("503\n", busy, StringComparison.Ordinal);
        Assert.EndsWith("\n\n{\"error\":\"busy\"}", busy, StringComparison.Ordinal);
        Assert.False(aborted.Ended.Task.IsCompleted, "the ask was let go before its floor");

        clock.Advance(TimeSpan.FromTicks(1));
        await aborted.Ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking.WaitAsync(TimeSpan.FromSeconds(30), Cancel));
        var taken = await AnswerOfAsync(site, SignInApi.AskRecoveryPath, "", Cancel);
        Assert.StartsWith("400\n", taken, StringComparison.Ordinal);
        Assert.EndsWith($"\n\n{Answer.RefusedBody}", taken, StringComparison.Ordinal);

        var of = kind == "recovery" ? "a recovery" : "a change of address";
        var when = mailed ? "while its link was being sent" : "after its work, before its answer was due";
        Assert.Contains($"Warning: The asker of {of} went away {when}: the ask was carried to its end, as the line before it says.", site.Log.Lines);
        Assert.Equal(mailed ? 1 : 0, mail.Sent.Count);

        clock.Advance(SignIn.Asks.Floor);
        foreach (var each in rest)
        {
            Assert.StartsWith("200\n", await each.WaitAsync(TimeSpan.FromSeconds(30), Cancel), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ThePassTheChangeWasAskedWithDoesNotConfirmIt()
    {
        await World.DeployAsync(cluster, Cancel);
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using var site = new SignInSite(cluster, clock: clock);
        var mail = (RecordingMail)site.Mail;
        var (_, account, key) = await EnrolAsync(site);
        var pass = await PassAsync(site, key, 1);
        Assert.Equal(HttpStatusCode.OK, (await PostAskAsync(site, clock, SignInApi.AskAddressPath, AskBody(pass, NewAddress))).Status);
        var token = LinkInText().Match(Assert.Single(mail.Sent).Text).Groups[1].Value;

        var mark = site.Log.Lines.Count;
        var refused = await AnswerOfAsync(site, SignInApi.ConfirmAddressPath, ConfirmBody(pass, token), Cancel);

        Assert.Equal(
            ["Warning: A sign-in step was refused at address confirm: the pass was not made after the change was asked for: confirming takes the passkey again."],
            site.Log.Since(mark)
        );
        Assert.StartsWith("400\n", refused, StringComparison.Ordinal);
        Assert.Equal(await AnswerOfAsync(site, SignInApi.ConfirmAddressPath, ConfirmBody(pass, Secret.New().Text), Cancel), refused);
        Assert.Single(mail.Sent);
        Assert.Equal(
            $"{Address}, the change pending",
            await Look<string>(
                """
                select format('%s, the change %s', (select email from account.user_account where id = @user),
                    (select case when used_at is null and ended_at is null then 'pending' else 'not pending' end from account.address_change))
                """,
                ("user", account)
            )
        );

        var confirmed = await site.PostAsync(SignInApi.ConfirmAddressPath, ConfirmBody(await PassAsync(site, key, 2), token));
        Assert.Equal((HttpStatusCode.OK, """{"changed":true}"""), (confirmed.Status, confirmed.Body));
        Assert.Equal(NewAddress, await Look<string>("select email from account.user_account where id = @user", ("user", account)));
    }

    private sealed class HeldMail : IMailSender
    {
        public List<OutgoingMail> Sent { get; } = [];

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<Task>? AtTheEnd { get; init; }

        public Exception? Fails { get; init; }

        public async Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel)
        {
            Entered.TrySetResult();
            await Go.Task.WaitAsync(cancel);
            if (AtTheEnd is not null)
            {
                await AtTheEnd();
            }

            if (Fails is not null)
            {
                throw Fails;
            }

            Sent.Add(mail);
            return RecordingMail.Id;
        }
    }

    [Theory]
    [InlineData("before the notice")]
    [InlineData("during the send")]
    [InlineData("after the send")]
    [InlineData("during a send that fails")]
    [InlineData("during a send that never answers")]
    public async Task AnAskerWhoGoesAwayOnceTheNoticeIsBegunCutsNothing(string when)
    {
        await World.DeployAsync(cluster, Cancel);
        string token;
        SoftAuthenticator key;
        Guid account;
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using (var site = new SignInSite(cluster, clock: clock))
        {
            (_, account, key) = await EnrolAsync(site);
            Assert.Equal(HttpStatusCode.OK, (await PostAskAsync(site, clock, SignInApi.AskAddressPath, AskBody(await PassAsync(site, key, 1), NewAddress))).Status);
            token = LinkInText().Match(Assert.Single(((RecordingMail)site.Mail).Sent).Text).Groups[1].Value;
        }

        using var away = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var aborted = new AbortedRequest();

        // The asker goes away as the send ends, and the service has seen it before the send returns.
        async Task GoAwayAsync()
        {
            await away.CancelAsync();
            await aborted.Seen.Task;
        }

        var held = new HeldMail
        {
            AtTheEnd = when == "after the send" ? GoAwayAsync : null,
            Fails = when == "during a send that fails" ? new MailFailed(MailStep.Send, 503, null, "the mail service answered 503") : null,
        };
        var silent = new SilentMail();
        await using var confirmingSite = new SignInSite(
            cluster,
            mail: when == "during a send that never answers" ? silent : held,
            clock: clock,
            more: services => services.AddSingleton<IStartupFilter>(aborted)
        );
        var pass = await PassAsync(confirmingSite, key, 2);
        var holding = when == "before the notice"
            ? await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.user_account where id = @user for update", ("user", account))
            : null;
        try
        {
            var confirming = AnswerOfAsync(confirmingSite, SignInApi.ConfirmAddressPath, ConfirmBody(pass, token), away.Token);
            switch (when)
            {
                case "before the notice":
                    await RecoveryLockTests.WaitingAsync(cluster, 1);
                    await away.CancelAsync();
                    await aborted.Ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    break;
                case "after the send":
                    held.Go.TrySetResult();
                    break;
                case "during a send that never answers":
                    await silent.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    await away.CancelAsync();
                    await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    clock.Advance(SignIn.AddressChange.NoticeBudget);
                    break;
                default:
                    await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    await away.CancelAsync();
                    await aborted.Seen.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                    held.Go.TrySetResult();
                    break;
            }

            await aborted.Ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => confirming.WaitAsync(TimeSpan.FromSeconds(30), Cancel));
        }
        finally
        {
            if (holding is not null)
            {
                await holding.DisposeAsync();
            }
        }

        var made = when is "during the send" or "after the send";
        Assert.Equal(
            made ? $"{NewAddress}, the change made, address changed" : $"{Address}, the change pending, no event",
            await Look<string>(
                """
                select format('%s, the change %s, %s', (select email from account.user_account where id = @user),
                    (select case when used_at is not null then 'made' when ended_at is not null then 'ended' else 'pending' end from account.address_change),
                    (select coalesce(max(kind), 'no event') from account.user_security_event where kind = 'address changed'))
                """,
                ("user", account)
            )
        );
        Assert.Equal(made ? new[] { (Address, AddressChangeMail.NoticeSubject) } : [], held.Sent.Select(each => (each.Recipient, each.Subject)));
        var lines = confirmingSite.Log.Lines;
        switch (when)
        {
            case "during the send":
            case "after the send":
                Assert.Contains(lines, line => line.StartsWith("Information: Change of address ", StringComparison.Ordinal) && line.EndsWith(" was made.", StringComparison.Ordinal));
                Assert.DoesNotContain(lines, line => line.StartsWith("Error: ", StringComparison.Ordinal));
                break;
            case "during a send that fails":
                Assert.Contains(
                    lines,
                    line =>
                        line.StartsWith(
                            "Error: The notice of a change of address could not be said to be sent, so the change was rolled back: mail: the message cannot be said to be sent",
                            StringComparison.Ordinal
                        )
                );
                break;
            case "during a send that never answers":
                Assert.Contains(
                    "Error: The notice of a change of address was given up at 5000 ms, the most its send may take, so the change was rolled back, and the message given up may still arrive.",
                    lines
                );
                break;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANoticeThatIsNotSentRollsTheChangeBack(bool neverAnswers)
    {
        await World.DeployAsync(cluster, Cancel);
        string token;
        SoftAuthenticator key;
        Guid account;
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using (var site = new SignInSite(cluster, clock: clock))
        {
            (_, account, key) = await EnrolAsync(site);
            Assert.Equal(HttpStatusCode.OK, (await PostAskAsync(site, clock, SignInApi.AskAddressPath, AskBody(await PassAsync(site, key, 1), NewAddress))).Status);
            token = LinkInText().Match(Assert.Single(((RecordingMail)site.Mail).Sent).Text).Groups[1].Value;
        }

        var silent = new SilentMail();
        IMailSender failing = neverAnswers ? silent : new RecordingMail { Fails = new MailFailed(MailStep.Send, 503, null, "the mail service answered 503") };
        await using (var site = new SignInSite(cluster, mail: failing, clock: clock))
        {
            var confirming = site.PostAsync(SignInApi.ConfirmAddressPath, ConfirmBody(await PassAsync(site, key, 2), token));
            if (neverAnswers)
            {
                await silent.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                clock.Advance(SignIn.AddressChange.NoticeBudget - TimeSpan.FromTicks(1));
                await Task.Delay(100, Cancel);
                Assert.False(confirming.IsCompleted, "the notice was given up before its budget");
                clock.Advance(TimeSpan.FromTicks(1));
            }

            var refused = await confirming.WaitAsync(TimeSpan.FromSeconds(30), Cancel);

            Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"error":"unavailable"}""", true), (refused.Status, refused.Body, refused.NoStore));
            var logged = neverAnswers
                ? "Error: The notice of a change of address was given up at 5000 ms, the most its send may take, so the change was rolled back, and the message given up may still arrive."
                : "Error: The notice of a change of address could not be said to be sent, so the change was rolled back: mail: the message cannot be said to be sent";
            Assert.Contains(site.Log.Lines, line => line.StartsWith(logged, StringComparison.Ordinal));
        }

        Assert.Equal(
            $"{Address}, the change pending, no event",
            await Look<string>(
                """
                select format('%s, the change %s, %s', (select email from account.user_account where id = @user),
                    (select case when used_at is null and ended_at is null then 'pending' else 'not pending' end from account.address_change),
                    (select coalesce(max(kind), 'no event') from account.user_security_event where kind = 'address changed'))
                """,
                ("user", account)
            )
        );

        await using (var site = new SignInSite(cluster, clock: clock))
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.ConfirmAddressPath, ConfirmBody(await PassAsync(site, key, 3), token))).Status);
            Assert.Equal(Address, Assert.Single(((RecordingMail)site.Mail).Sent).Recipient);
        }

        Assert.Equal(NewAddress, await Look<string>("select email from account.user_account where id = @user", ("user", account)));
    }

    [Fact]
    public void TheTwoMailsSayWhatTheyAreForAndNameNoAddress()
    {
        var link = AddressChangeMail.Link(Deployment.Staging, NewAddress, "TOKEN");
        Assert.Equal(
            """
            Hello,

            Someone asked to make this the address of an Inferno Racing
            account.

            To confirm it, open this link and use the account's passkey:

            https://auth.staging.inferno.racing/address#TOKEN

            The link works once, within 30 minutes. Opening it changes nothing:
            the address changes only when the account's passkey confirms
            it.

            If you did not ask for this, ignore it: nothing changes.

            """.ReplaceLineEndings("\n"),
            link.Text
        );
        Assert.Equal(("Confirm your new address for Inferno Racing", NewAddress), (link.Subject, link.Recipient));

        var notice = AddressChangeMail.Notice(Deployment.Staging, Address, new DateTimeOffset(2026, 12, 12, 21, 5, 0, TimeSpan.FromHours(9)));
        Assert.Equal(
            """
            Hello,

            The Inferno Racing account that had this address was given
            another address on 12 December 2026 at 12:05 UTC. Mail for the account,
            a recovery's link included, now goes to the other address and
            no longer to this one.

            Signing in is unchanged: the account's passkeys still sign it
            in.

            If you did not do this, tell the owner of your team.

            """.ReplaceLineEndings("\n"),
            notice.Text
        );
        Assert.Equal(("The address of your Inferno Racing account was changed", Address), (notice.Subject, notice.Recipient));
    }
}
