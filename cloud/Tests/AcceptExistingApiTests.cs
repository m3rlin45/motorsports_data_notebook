using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// An invitation accepted by an account that exists (#434 slice 6; #433, ruling 97), through the
/// sign-in service's routes, with the passkey library and the data layer, end to end: the
/// invitation's page asks for the passkey of the account that has the invitation's address, and
/// tells nothing else of it; the answer makes the membership, and the account goes on signed in to
/// the new team as after an enrolment. What would let another account, or a stale answer, join is
/// refused, alike.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AcceptExistingApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private TestCluster Cluster => cluster;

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

    /// <summary>
    /// A team made for the address, and its owner enrolled through the routes with a passkey of
    /// the authenticator's: the account's id and the team's.
    /// </summary>
    private async Task<(Guid Account, Guid Team)> EnrolledAsync(SignInSite site, SoftAuthenticator key, string team, string address)
    {
        var token = InvitationLink.NewToken();
        TeamMaking.Made made;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            made = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam(team, "Ada Owner", address, InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var link = new InvitationLink(made.Team, token);
        var opened = await site.OpenAsync(link);
        Assert.False(opened.Json.GetProperty("hasAccount").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult)).Status);
        return (SoftAuthenticator.UserHandleOf(opened.Options), made.Team);
    }

    /// <summary>An invitation planted in the team, pending for seven days, naming a new person: its link, its id and the person's.</summary>
    private async Task<(InvitationLink Link, Guid Invitation, Guid Person)> InvitedAsync(Guid team, Guid by, string address = Address, string role = "driver")
    {
        var (token, invitation, person) = (InvitationLink.NewToken(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await Hand(
            """
            insert into team.person (team_id, id, name) values (@team, @person, 'Ada Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @id, @email, @role, @person, @by, @hash, now() + interval '7 days')
            """,
            ("team", team),
            ("person", person),
            ("id", invitation),
            ("email", address),
            ("role", role),
            ("by", by),
            ("hash", InvitationLink.HashOf(token))
        );
        return (new InvitationLink(team, token), invitation, person);
    }

    /// <summary>The world of most tests, after the deploy: Ada enrolled as alpha's owner, bravo made with its own owner, and Ada invited to bravo as a driver.</summary>
    private async Task<World2> WorldAsync(SignInSite site)
    {
        var key = new SoftAuthenticator();
        var (account, alpha) = await EnrolledAsync(site, key, "Alpha Racing", Address);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (link, invitation, person) = await InvitedAsync(bravo.Team, bravo.Person);
        return new World2(key, account, alpha, bravo, link, invitation, person);
    }

    internal sealed record World2(SoftAuthenticator Key, Guid Account, Guid Alpha, TeamOf Bravo, InvitationLink Link, Guid Invitation, Guid Person);

    /// <summary>How the account stands in bravo, and the invitation: what a refusal leaves as it was.</summary>
    private Task<string> StandingAsync(World2 world) =>
        Look<string>(
            """
            select format('memberships %s, joined %s, invitation %s',
                (select count(*) from team.membership where team_id = @team and user_id = @user),
                (select count(*) from account.user_security_event where user_id = @user and kind = 'joined'),
                (select case when accepted_at is null then 'pending' else 'accepted' end from team.invitation where id = @invitation))
            """,
            ("team", world.Bravo.Team),
            ("user", world.Account),
            ("invitation", world.Invitation)
        );

    [Fact]
    public async Task AnAccountAcceptsWithItsOwnPasskeyAndGoesOnSignedInToTheTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var world = await WorldAsync(site);
        var accounts = await Look<long>("select count(*) from account.user_account");

        // The opening: what the page shows is the invitation's, and of the account only that
        // there is one. The options name no account and list no passkey, as a sign-in's.
        var opened = await site.OpenAsync(world.Link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Equal(
            ["ceremony", "options", "teamName", "role", "address", "personName", "guardianConsent", "hasAccount"],
            opened.Json.EnumerateObject().Select(property => property.Name)
        );
        Assert.Equal(
            ("bravo", "driver", Address, "Ada Driver", true),
            (
                opened.Json.GetProperty("teamName").GetString(),
                opened.Json.GetProperty("role").GetString(),
                opened.Json.GetProperty("address").GetString(),
                opened.Json.GetProperty("personName").GetString(),
                opened.Json.GetProperty("hasAccount").GetBoolean()
            )
        );
        var options = opened.Options;
        Assert.Equal("auth.staging.inferno.racing", options.GetProperty("rpId").GetString());
        Assert.Equal("required", options.GetProperty("userVerification").GetString());
        Assert.False(options.TryGetProperty("user", out _));
        Assert.True(!options.TryGetProperty("allowCredentials", out var allowed) || allowed.GetArrayLength() == 0);

        var accepted = await site.AcceptAsync(world.Link, opened.Ceremony, world.Key.Assert(options, SignInSite.Origin));
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal(["pass", "team"], accepted.Json.EnumerateObject().Select(property => property.Name));
        Assert.Equal(world.Bravo.Team, accepted.Json.GetProperty("team").GetGuid());
        var pass = accepted.Json.GetProperty("pass").GetString()!;

        // Exactly what it leaves: no account, no passkey; the membership as the invitation names
        // it, its audit row the account's; the invitation accepted; the passkey's use and the
        // team joined, on the account; the account's pass; the ceremony used.
        Assert.Equal(accounts, await Look<long>("select count(*) from account.user_account"));
        var passkey = await Look<Guid>("select id from account.credential where user_id = @user", ("user", world.Account));
        var membership = await Look<Guid>(
            "select id from team.membership where team_id = @team and user_id = @user",
            ("team", world.Bravo.Team),
            ("user", world.Account)
        );
        Assert.Equal(
            $"alpha owner; bravo driver person {world.Person}, not scoped, no end",
            await Look<string>(
                """
                select string_agg(format('%s %s', case when team_id = @alpha then 'alpha' else 'bravo' end, role)
                    || case when team_id = @bravo then format(' person %s, %s, %s', person_id, case when scoped then 'scoped' else 'not scoped' end, coalesce(ends_at::text, 'no end')) else '' end,
                    '; ' order by team_id <> @alpha)
                from team.membership where user_id = @user
                """,
                ("alpha", world.Alpha),
                ("bravo", world.Bravo.Team),
                ("user", world.Account)
            )
        );
        Assert.Equal(
            $"user | {world.Account} | membership made | membership {membership}",
            await Look<string>(
                "select concat_ws(' | ', actor_kind, actor_id, action, target_kind || ' ' || target_id) from team.audit_outbox where team_id = @team and target_id = @id",
                ("team", world.Bravo.Team),
                ("id", membership)
            )
        );
        Assert.Equal(
            "accepted, no address",
            await Look<string>(
                "select case when accepted_at is not null then 'accepted' end || ', ' || coalesce(email, 'no address') from team.invitation where id = @id",
                ("id", world.Invitation)
            )
        );
        Assert.Equal(
            $"passkey used: passkey {passkey}; joined: the team bravo, by invitation {world.Invitation}, passkey {passkey}",
            await Look<string>(
                "select string_agg(kind || ': ' || detail, '; ' order by kind desc) from account.user_security_event where user_id = @user and kind in ('passkey used', 'joined')",
                ("user", world.Account)
            )
        );
        Assert.Equal(
            "no team, the answer's hash",
            await Look<string>(
                "select coalesce('team ' || team_id, 'no team') || ', the answer''s hash' from account.page_pass where pass_hash = @hash and user_id = @user",
                ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass))),
                ("user", world.Account)
            )
        );
        Assert.Equal(
            $"invitation sign-in, used, team {world.Bravo.Team}, invitation {world.Invitation}",
            await Look<string>(
                "select format('%s, %s, team %s, invitation %s', kind, case when used_at is not null then 'used' end, team_id, invitation_id) from account.webauthn_ceremony where id = @id",
                ("id", opened.Ceremony)
            )
        );

        // The page goes on with the pass to the new team, and the account's other team is still its.
        Assert.Equal(HttpStatusCode.OK, (await site.TeamAsync(pass, world.Bravo.Team)).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.TeamAsync(pass, world.Alpha)).Status);

        // Used, the link opens nothing more.
        Assert.Equal(HttpStatusCode.BadRequest, (await site.OpenAsync(world.Link)).Status);
    }

    /// <summary>What is done between the opening and the answer, and the answer given, by name: each refused alike, the ceremony used, nothing else written.</summary>
    private static readonly Dictionary<string, Func<AcceptExistingApiTests, SignInSite, World2, JsonElement, Task<string>>> AnswersRefused = new()
    {
        {
            "another account's passkey, of the same site",
            async (test, site, world, options) =>
            {
                var other = new SoftAuthenticator();
                await test.EnrolledAsync(site, other, "Charlie", "cy@example.com");
                return other.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the account's passkey gone since it was read",
            async (test, _, world, options) =>
            {
                await test.Hand("delete from account.credential where user_id = @user", ("user", world.Account));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the account's address changed",
            async (test, _, world, options) =>
            {
                await test.Hand("update account.user_account set email = 'ada.new@example.com' where id = @user", ("user", world.Account));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the invitation revoked",
            async (test, _, world, options) =>
            {
                await test.Hand("update team.invitation set revoked_at = now() where id = @id", ("id", world.Invitation));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the invitation expired",
            async (test, _, world, options) =>
            {
                await test.Hand("update team.invitation set expires_at = now() - interval '1 second' where id = @id", ("id", world.Invitation));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "its person removed",
            async (test, _, world, options) =>
            {
                await test.Hand("update team.person set removed_at = now() where id = @id", ("id", world.Person));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the account a member of the team already",
            async (test, _, world, options) =>
            {
                await World.JoinAsync(test.Cluster, world.Bravo.Team, world.Account, "Ada Again", "viewer", Cancel);
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the account's membership of the team ended",
            async (test, _, world, options) =>
            {
                var membership = await World.JoinAsync(test.Cluster, world.Bravo.Team, world.Account, "Ada Again", "viewer", Cancel);
                await test.Hand("update team.membership set ends_at = now() - interval '1 second' where id = @id", ("id", membership));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the invitation's person a member by another account",
            async (test, _, world, options) =>
            {
                var other = await World.AddMemberAsync(test.Cluster, world.Bravo, "Someone Else", "viewer", Cancel);
                await test.Hand("update team.membership set person_id = @person where id = @id", ("person", world.Person), ("id", other.Membership));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        // The ages, by the account's stored birth date (#433, rulings 16, 94 and 95): it is not asked.
        {
            "the account with no birth date stored",
            async (test, _, world, options) =>
            {
                await test.Hand("update account.user_account set birth_date = null where id = @user", ("user", world.Account));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the account 13 tomorrow",
            async (test, _, world, options) =>
            {
                await test.Hand("update account.user_account set birth_date = @born where id = @user", ("born", World.Today.AddYears(-13).AddDays(1)), ("user", world.Account));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        {
            "the account 16 tomorrow, by an invitation that carries no guardian's consent",
            async (test, _, world, options) =>
            {
                await test.Hand("update account.user_account set birth_date = @born where id = @user", ("born", World.Today.AddYears(-16).AddDays(1)), ("user", world.Account));
                return world.Key.Assert(options, SignInSite.Origin);
            }
        },
        { "the user not verified", (_, _, world, options) => Task.FromResult(world.Key.Assert(options, SignInSite.Origin, flags: SoftAuthenticator.Present)) },
        { "an answer signed for another origin", (_, _, world, options) => Task.FromResult(world.Key.Assert(options, "https://evil.example")) },
        {
            "a challenge never asked",
            (_, _, world, options) => Task.FromResult(world.Key.Assert(options, SignInSite.Origin, challenge: Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))))
        },
        { "an empty credential", (_, _, _, _) => Task.FromResult("{}") },
    };

    public static readonly TheoryData<string> Refusals = [.. AnswersRefused.Keys];

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task WhatWouldLetAnotherOrAStaleAnswerJoinIsRefused(string what)
    {
        var answerWith = AnswersRefused[what];
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var world = await WorldAsync(site);
        var opened = await site.OpenAsync(world.Link);
        var credential = await answerWith(this, site, world, opened.Options);
        var traces = await TracesAsync();

        var answer = await site.AcceptAsync(world.Link, opened.Ceremony, credential);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal(
            "ceremony used, invitation not accepted, joined 0, membership 0",
            await Look<string>(
                """
                select format('ceremony %s, invitation %s, joined %s, membership %s',
                    (select case when used_at is null then 'unused' else 'used' end from account.webauthn_ceremony where id = @ceremony),
                    (select case when accepted_at is null then 'not accepted' else 'accepted' end from team.invitation where id = @invitation),
                    (select count(*) from account.user_security_event where user_id = @user and kind = 'joined'),
                    (select count(*) from team.membership where team_id = @team and person_id = @person and user_id = @user))
                """,
                ("ceremony", opened.Ceremony),
                ("invitation", world.Invitation),
                ("user", world.Account),
                ("team", world.Bravo.Team),
                ("person", world.Person)
            )
        );
        // No account is touched by a refusal: none of these comes as far as a passkey's counter, and
        // no event is written, of the invitation's account or of the passkey's.
        Assert.Equal(traces, await TracesAsync());
    }

    /// <summary>Every passkey's counter and last use, and every account's events: what a refusal must leave as it was.</summary>
    private Task<string> TracesAsync() =>
        Look<string>(
            """
            select concat_ws(' / ',
                (select string_agg(format('%s %s %s', user_id, sign_count, last_used_at), ', ' order by id) from account.credential),
                (select string_agg(format('%s %s', user_id, kind), ', ' order by id) from account.user_security_event))
            """
        );

    /// <summary>
    /// A scoped invitation, or one that carries a guardian's consent, accepted by an account that
    /// exists (#433, rulings 95 and 96): the membership is scoped, or carries the consent, as the
    /// invitation did, with whoever invited as who confirmed it; the page is told of the consent.
    /// The account's stored birth date passes on the day it is 13 or 16, as the invitation asks.
    /// </summary>
    [Theory]
    [InlineData("scoped = true", 16, "scoped; no consent; consent shown false")]
    [InlineData("guardian_consent_at = now()", 13, "not scoped; consent by the inviter; consent shown true")]
    [InlineData("scoped = true, guardian_consent_at = now()", 13, "scoped; consent by the inviter; consent shown true")]
    public async Task AScopedOrConsentBearingInvitationArrivesOnTheMembership(string set, int age, string arrived)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var world = await WorldAsync(site);
        await Hand($"update team.invitation set {set} where id = @id", ("id", world.Invitation));
        await Hand("update account.user_account set birth_date = @born where id = @user", ("born", World.Today.AddYears(-age)), ("user", world.Account));

        var opened = await site.OpenAsync(world.Link);
        var accepted = await site.AcceptAsync(world.Link, opened.Ceremony, world.Key.Assert(opened.Options, SignInSite.Origin));

        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal(
            arrived,
            await Look<string>(
                """
                select format('%s; %s; consent shown %s',
                    case when m.scoped then 'scoped' else 'not scoped' end,
                    case when m.guardian_consent_at is null and m.guardian_consent_by is null then 'no consent'
                        when m.guardian_consent_at = i.guardian_consent_at and m.guardian_consent_by = i.invited_by then 'consent by the inviter'
                        else 'another consent' end,
                    @shown)
                from team.membership m join team.invitation i on i.team_id = m.team_id and i.person_id = m.person_id
                where m.team_id = @team and m.user_id = @user and i.id = @invitation
                """,
                ("team", world.Bravo.Team),
                ("user", world.Account),
                ("invitation", world.Invitation),
                ("shown", opened.Json.GetProperty("guardianConsent").GetBoolean().ToString().ToLowerInvariant())
            )
        );
    }

    /// <summary>
    /// An account that exists is not asked (#433, ruling 94): a birth date or a country sent with
    /// its passkey's answer is refused, and nothing but the ceremony's use is written.
    /// </summary>
    [Fact]
    public async Task ADeclarationSentWithAnAccountsPasskeyIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var world = await WorldAsync(site);
        var opened = await site.OpenAsync(world.Link);
        var traces = await TracesAsync();

        var answer = await site.AcceptAsync(world.Link, opened.Ceremony, world.Key.Assert(opened.Options, SignInSite.Origin), World.Adult);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal("memberships 0, joined 0, invitation pending", await StandingAsync(world));
        Assert.Equal(traces, await TracesAsync());
        Assert.NotNull(await Look<DateTime?>("select used_at from account.webauthn_ceremony where id = @id", ("id", opened.Ceremony)));
    }

    /// <summary>A good answer, given again: the ceremony is used, and the second joins nothing.</summary>
    [Fact]
    public async Task ASpentCeremonyIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var world = await WorldAsync(site);
        var opened = await site.OpenAsync(world.Link);
        var credential = world.Key.Assert(opened.Options, SignInSite.Origin);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(world.Link, opened.Ceremony, credential)).Status);

        var again = await site.AcceptAsync(world.Link, opened.Ceremony, credential);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (again.Status, again.Body));
        Assert.Equal("memberships 1, joined 1, invitation accepted", await StandingAsync(world));
    }

    /// <summary>
    /// The invitation's ceremony is no sign-in's: a sign-in's finish refuses it and leaves it
    /// unused, and the invitation is then accepted with it.
    /// </summary>
    [Fact]
    public async Task ASignInsFinishCannotUseAnInvitationsCeremony()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var world = await WorldAsync(site);
        var opened = await site.OpenAsync(world.Link);

        var finished = await site.FinishAsync(opened.Ceremony, world.Key.Assert(opened.Options, SignInSite.Origin));

        Assert.Equal(HttpStatusCode.BadRequest, finished.Status);
        Assert.False(await Look<bool>("select used_at is not null from account.webauthn_ceremony where id = @id", ("id", opened.Ceremony)));
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(world.Link, opened.Ceremony, world.Key.Assert(opened.Options, SignInSite.Origin))).Status);
    }

    /// <summary>
    /// make-team names an address that has an account (#434 slice 6; #433, ruling 97), the whole
    /// way: the command run as its job runs it, its mail (which says nothing of an account), the
    /// link opened, the account's passkey, the team's pass, the code and the web app's token. The
    /// account owns the new team, which has that one owner, and a session in it; its role in its
    /// first team is unchanged, and so is its session there.
    /// </summary>
    [Fact]
    public async Task AnAccountNamedByMakeTeamBecomesTheOwnerOfASecondTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var key = new SoftAuthenticator();
        var (account, alpha) = await EnrolledAsync(site, key, "Alpha Racing", Address);
        var alphaSession = await SessionAsync(site, key, alpha, 1);

        var mail = new RecordingMail();
        await using (var output = new StringWriter())
        {
            Assert.Equal(
                0,
                await MakeTeamCommand.RunAsync(
                    ["Delta", "Ada Owner", Address],
                    Deployment.Staging,
                    () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
                    mail,
                    output,
                    TimeProvider.System,
                    InvitationLink.NewToken,
                    Cancel
                )
            );
        }

        var text = (await DecodedMail.PostedAsync(Assert.Single(mail.Sent))).Text;
        Assert.DoesNotContain("account", text, StringComparison.OrdinalIgnoreCase);
        var link = InvitationLink.FromFragment(Regex.Match(text, @"/invited#(\S+)").Groups[1].Value)!;

        var opened = await site.OpenAsync(link);
        Assert.True(opened.Json.GetProperty("hasAccount").GetBoolean());
        var accepted = await site.AcceptAsync(link, opened.Ceremony, key.Assert(opened.Options, SignInSite.Origin, 2));
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal(link.Team, accepted.Json.GetProperty("team").GetGuid());
        var deltaSession = await TokenAsync(site, accepted.Json.GetProperty("pass").GetString()!, link.Team);

        Assert.Equal(
            $"{account} owner",
            await Look<string>("select string_agg(user_id || ' ' || role, '; ') from team.membership where team_id = @team", ("team", link.Team))
        );
        Assert.Equal(
            "owner",
            await Look<string>("select role from team.membership where team_id = @team and user_id = @user", ("team", alpha), ("user", account))
        );
        Assert.Equal(link.Team, await TeamOfAsync(deltaSession));
        Assert.Equal(alpha, await TeamOfAsync(alphaSession));
    }

    /// <summary>A session's token for the team, from the account's pass, by the routes: the team's pass, the code, the token.</summary>
    private static async Task<string> TokenAsync(SignInSite site, string pass, Guid team)
    {
        var teamPass = (await site.TeamAsync(pass, team)).Json.GetProperty("pass").GetString()!;
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var code = (await site.CodeAsync(teamPass, challenge)).Json.GetProperty("code").GetString()!;
        var token = await site.TokenAsync(code, verifier);
        Assert.Equal(HttpStatusCode.OK, token.Status);
        return token.Json.GetProperty("token").GetString()!;
    }

    /// <summary>A session's token the whole way from a sign-in by the passkey, with its counter at <paramref name="count"/>.</summary>
    private static async Task<string> SessionAsync(SignInSite site, SoftAuthenticator key, Guid team, uint count)
    {
        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, key.Assert(begun.Options, SignInSite.Origin, count));
        return await TokenAsync(site, finished.Json.GetProperty("pass").GetString()!, team);
    }

    /// <summary>The team the guard admits a session's token to.</summary>
    private Task<Guid> TeamOfAsync(string token) =>
        World.AsServerAsync(
            cluster,
            SHA256.HashData(Base64Url.DecodeFromChars(token)),
            connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel),
            Cancel
        );
}
