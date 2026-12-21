using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// Signing in on the sign-in host and the web app's session by redirect (#434 B2; slice 4), end to
/// end through the sign-in service's routes with a software authenticator: the passkey, the pass,
/// the team, the code, the token, the guard's entry with it, the sign-out; and every refusal, each
/// for its own reason as the service's log says it, leaving nothing made.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SignInTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The web app's page a sign-in returns to, in staging.</summary>
    private const string ReturnTo = "https://staging.inferno.racing/signed-in";

    /// <summary>The start of every line the API logs for a refusal.</summary>
    private const string RefusedAt = "Warning: A sign-in step was refused at ";

    private const string LibraryRefused = "Warning: A sign-in was refused by the passkey library: ";

    /// <summary>
    /// A person enrolled through the invitation's routes: the team, the account, the authenticator
    /// holding the passkey, and the account's pass the enrolment answered.
    /// </summary>
    public sealed record Enrolled(Guid Team, Guid Account, SoftAuthenticator Key, string EnrolmentPass);

    private async Task<Enrolled> EnrolAsync(SignInSite site, string team = "Alpha Racing", string address = "ada@example.com", bool rs256 = false)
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
        var key = new SoftAuthenticator(rs256);
        var opened = await site.OpenAsync(link);
        var accepted = await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        return new Enrolled(made.Team, SoftAuthenticator.UserHandleOf(opened.Options), key, accepted.Json.GetProperty("pass").GetString()!);
    }

    /// <summary>A PKCE verifier as the web app makes one, and its S256 challenge.</summary>
    private static (string Verifier, string Challenge) NewPkce()
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    /// <summary>The account's pass, by a passkey answered with <paramref name="count"/>.</summary>
    private static async Task<string> PassAsync(SignInSite site, Enrolled who, uint count = 0)
    {
        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, who.Key.Assert(begun.Options, SignInSite.Origin, count));
        Assert.Equal(HttpStatusCode.OK, finished.Status);
        return finished.Json.GetProperty("pass").GetString()!;
    }

    private static async Task<string> TeamPassAsync(SignInSite site, Enrolled who, Guid? team = null, uint count = 0)
    {
        var picked = await site.TeamAsync(await PassAsync(site, who, count), team ?? who.Team);
        Assert.Equal(HttpStatusCode.OK, picked.Status);
        return picked.Json.GetProperty("pass").GetString()!;
    }

    /// <summary>A code for the team, as the web app's page is handed it, and the verifier the web app kept.</summary>
    private static async Task<(string Code, string Verifier)> CodeAsync(SignInSite site, Enrolled who, Guid? team = null)
    {
        var (verifier, challenge) = NewPkce();
        var made = await site.CodeAsync(await TeamPassAsync(site, who, team), challenge);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        return (made.Json.GetProperty("code").GetString()!, verifier);
    }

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

    /// <summary>How many passes, codes, sign-ins and security events there are: what a refusal must leave as it found.</summary>
    private Task<string> Made() =>
        Look<string>(
            """
            select format('passes %s, codes %s, sign-ins %s, events %s',
                (select count(*) from account.page_pass), (select count(*) from account.auth_code),
                (select count(*) from account.sign_in), (select count(*) from account.user_security_event))
            """
        );

    /// <summary>
    /// A driver of the owner's team, enrolled through the invitation's routes: the team's person
    /// and the invitation are written by hand, as the members tool will write them.
    /// </summary>
    private async Task<Enrolled> EnrolDriverAsync(SignInSite site, Enrolled owner, string address = "dee@example.com")
    {
        var (person, token) = (Guid.CreateVersion7(), InvitationLink.NewToken());
        await Hand("insert into team.person (team_id, id, name) values (@team, @person, 'Bea Driver')", ("team", owner.Team), ("person", person));
        await Hand(
            """
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @id, @email, 'driver', @person, (select o.person_id from team.invitation o where o.team_id = @team and o.role = 'owner'), @hash, now() + interval '7 days')
            """,
            ("team", owner.Team),
            ("id", Guid.CreateVersion7()),
            ("email", address),
            ("person", person),
            ("hash", InvitationLink.HashOf(token))
        );
        var link = new InvitationLink(owner.Team, token);
        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(link);
        var accepted = await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        return new Enrolled(owner.Team, SoftAuthenticator.UserHandleOf(opened.Options), key, accepted.Json.GetProperty("pass").GetString()!);
    }

    /// <summary>A member's membership of the team ended (an owner's has no end: the database holds it to none).</summary>
    private Task EndMembershipAsync(Enrolled who) =>
        Hand(
            "update team.membership set ends_at = now() - interval '1 second' where team_id = @team and user_id = @user",
            ("team", who.Team),
            ("user", who.Account)
        );

    /// <summary>The team the guard admits a request to with the hash of <paramref name="token"/>; it refuses with 28000.</summary>
    private Task<Guid> EnteredAsync(string token) =>
        World.AsServerAsync(
            cluster,
            SHA256.HashData(Base64Url.DecodeFromChars(token)),
            connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel),
            Cancel
        );

    /// <summary>
    /// The whole way, with an ES256 key and with an RS256 one (what Windows Hello commonly
    /// makes): the passkey on the sign-in host, the account's pass and its one team, the team's
    /// pass, the code, view secret and return address, the token redeemed by the web app's server,
    /// a request the guard admits to the team with its hash; then the sign-out, after which the
    /// guard refuses it. Exactly what each step leaves, and no cookie, every answer no-store.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGoodSignInEndsInASessionTheGuardAdmitsAndSigningOutEndsIt(bool rs256)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site, rs256: rs256);
        var answers = new List<Answer>();

        // Begin: options for a discoverable passkey, for nobody.
        var begun = await site.BeginAsync();
        answers.Add(begun);
        Assert.Equal(HttpStatusCode.OK, begun.Status);
        Assert.Equal(["ceremony", "options"], begun.Json.EnumerateObject().Select(property => property.Name));
        var options = begun.Options;
        Assert.Equal(
            ("auth.staging.inferno.racing", "required", 300000, 43),
            (
                options.GetProperty("rpId").GetString(),
                options.GetProperty("userVerification").GetString(),
                options.GetProperty("timeout").GetInt32(),
                options.GetProperty("challenge").GetString()!.Length
            )
        );
        Assert.True(!options.TryGetProperty("allowCredentials", out var allowed) || allowed.GetArrayLength() == 0);
        Assert.DoesNotContain(who.Account.ToString("D"), begun.Body, StringComparison.OrdinalIgnoreCase);

        // Finish: the account's pass, identity and teams.
        var finished = await site.FinishAsync(begun.Ceremony, who.Key.Assert(options, SignInSite.Origin, count: 1));
        answers.Add(finished);
        Assert.Equal(HttpStatusCode.OK, finished.Status);
        Assert.Equal(["pass", "teams", "deleting", "account"], finished.Json.EnumerateObject().Select(property => property.Name));
        Assert.Equal(who.Account, finished.Json.GetProperty("account").GetGuid());
        Assert.Empty(finished.Json.GetProperty("deleting").EnumerateArray());
        var pass = finished.Json.GetProperty("pass").GetString()!;
        Assert.Equal(32, Base64Url.DecodeFromChars(pass).Length);
        Assert.Equal(
            $$"""[{"id":"{{who.Team}}","name":"Alpha Racing","role":"owner"}]""",
            finished.Json.GetProperty("teams").GetRawText()
        );

        // Team: a pass for the account and the team.
        var picked = await site.TeamAsync(pass, who.Team);
        answers.Add(picked);
        Assert.Equal(["pass"], picked.Json.EnumerateObject().Select(property => property.Name));
        var teamPass = picked.Json.GetProperty("pass").GetString()!;
        Assert.NotEqual(pass, teamPass);

        // Code: the code, the compiled return address and the separate read-only secret.
        var (verifier, challenge) = NewPkce();
        var coded = await site.CodeAsync(teamPass, challenge);
        answers.Add(coded);
        Assert.Equal(["code", "returnTo", "view"], coded.Json.EnumerateObject().Select(property => property.Name));
        Assert.Equal(ReturnTo, coded.Json.GetProperty("returnTo").GetString());
        var code = coded.Json.GetProperty("code").GetString()!;
        var view = coded.Json.GetProperty("view").GetString()!;
        var viewBytes = Base64Url.DecodeFromChars(view);
        Assert.Equal((43, 32), (view.Length, viewBytes.Length));
        Assert.DoesNotContain(view, new[] { pass, teamPass, code });
        var viewHash = SHA256.HashData(viewBytes);

        // Token: the web app's server, with no Origin.
        var redeemed = await site.TokenAsync(code, verifier);
        answers.Add(redeemed);
        Assert.Equal(["token"], redeemed.Json.EnumerateObject().Select(property => property.Name));
        var token = redeemed.Json.GetProperty("token").GetString()!;
        Assert.NotEqual(view, token);
        Assert.Equal(who.Team, await EnteredAsync(token));

        // Exactly what it leaves.
        Assert.Equal(
            "authentication, used, no team, no invitation",
            await Look<string>(
                """
                select format('%s, %s, %s, %s', kind, case when used_at is not null then 'used' end,
                    coalesce(team_id::text, 'no team'), coalesce(invitation_id::text, 'no invitation'))
                from account.webauthn_ceremony where kind = 'authentication'
                """
            )
        );
        Assert.Equal("count 1, used", await Look<string>("select format('count %s, %s', sign_count, case when last_used_at is not null then 'used' end) from account.credential"));
        // The enrolment's pass, the finish's, and the team's, which ends when the finish's does.
        Assert.Equal(
            $"""
            {who.Account} no team, 5 minutes
            {who.Account} no team, 5 minutes
            {who.Account} team {who.Team}, ends with the finish's
            """,
            await Look<string>(
                """
                select string_agg(format('%s %s, %s', p.user_id, coalesce('team ' || p.team_id, 'no team'),
                    case when p.team_id is null then (round(extract(epoch from p.expires_at - p.created_at) / 60))::text || ' minutes'
                         when p.expires_at = (select f.expires_at from account.page_pass f where f.pass_hash = @pass) then 'ends with the finish''s' end), e'\n'
                    order by p.team_id nulls first)
                from account.page_pass p
                """,
                ("pass", SHA256.HashData(Base64Url.DecodeFromChars(pass)))
            )
        );
        Assert.Equal(
            $"{who.Account} team {who.Team}, web, used, 60 seconds, challenge {Convert.ToHexStringLower(Base64Url.DecodeFromChars(challenge))}, the view's hash",
            await Look<string>(
                """
                select format('%s team %s, %s, %s, %s seconds, challenge %s, %s', user_id, team_id, client,
                    case when used_at is not null then 'used' end, round(extract(epoch from expires_at - created_at)), encode(pkce_challenge, 'hex'),
                    case when view_hash = @view then 'the view''s hash' end)
                from account.auth_code
                """,
                ("view", viewHash)
            )
        );
        var signIn = await Look<Guid>("select id from account.sign_in");
        Assert.Equal(
            $"{who.Account} team {who.Team}, browser, the token's hash, 90 days, not asserted, not revoked, last seen, the view's hash, the binding's hash",
            await Look<string>(
                """
                select format('%s team %s, %s, %s, %s days, %s, %s, %s, %s, %s', s.user_id, s.team_id, s.kind,
                    case when s.credential_hash = @hash then 'the token''s hash' end, round(extract(epoch from s.expires_at - s.created_at) / 86400),
                    case when s.asserted_at is null then 'not asserted' end, case when s.revoked_at is null then 'not revoked' end,
                    case when u.last_seen_at is not null then 'last seen' end,
                    case when s.view_hash = @view then 'the view''s hash' end,
                    case when s.view_binding_hash = @binding then 'the binding''s hash' end)
                from account.sign_in s join account.sign_in_use u on u.sign_in_id = s.id
                """,
                ("hash", SHA256.HashData(Base64Url.DecodeFromChars(token))),
                ("view", viewHash),
                ("binding", SessionSecrets.ViewBindingHashOf(token))
            )
        );
        var passkey = await Look<Guid>("select id from account.credential");
        Assert.Equal(
            $"""
            enrolled
            passkey used: passkey {passkey}
            signed in: sign-in {signIn} to team {who.Team}
            """,
            await Look<string>(
                "select string_agg(case when kind = 'enrolled' then kind else kind || ': ' || detail end, e'\n' order by at, id) from account.user_security_event"
            )
        );

        // Signing out ends it, and the guard refuses it at once; a second time changes nothing.
        var revoked = await site.RevokeAsync(token);
        answers.Add(revoked);
        Assert.Equal((HttpStatusCode.OK, "{}"), (revoked.Status, revoked.Body));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => EnteredAsync(token));
        Assert.Equal(("28000", "guard: refused"), (refused.SqlState, refused.MessageText));
        var ended = await Look<DateTime>("select revoked_at from account.sign_in");
        var again = await site.RevokeAsync(token);
        Assert.Equal((HttpStatusCode.OK, "{}"), (again.Status, again.Body));
        Assert.Equal(ended, await Look<DateTime>("select revoked_at from account.sign_in"));
        Assert.Equal(
            $"signed out: sign-in {signIn} to team {who.Team}",
            await Look<string>("select string_agg(kind || ': ' || detail, e'\n') from account.user_security_event where kind = 'signed out'")
        );

        Assert.All(answers, answer => Assert.Equal((true, false, "application/json"), (answer.NoStore, answer.SetsCookie, answer.MediaType)));
    }

    /// <summary>
    /// Enrolling by invitation signs in (#433 rulings 88, 101): the pass the enrolment answered is
    /// the new account's, for no team, and goes on by the sign-in's own routes, the team's (which
    /// finds the membership the enrolment made live) and the code's, to a session the guard admits
    /// to the invitation's team. No passkey is asked for a second time, and the enrolment and the
    /// sign-in are the account's two events.
    /// </summary>
    [Fact]
    public async Task AnEnrolmentsPassGoesOnToASessionOfTheInvitationsTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);

        var picked = await site.TeamAsync(who.EnrolmentPass, who.Team);
        Assert.Equal(HttpStatusCode.OK, picked.Status);
        var (verifier, challenge) = NewPkce();
        var coded = await site.CodeAsync(picked.Json.GetProperty("pass").GetString()!, challenge);
        Assert.Equal((HttpStatusCode.OK, ReturnTo), (coded.Status, coded.Json.GetProperty("returnTo").GetString()));
        var redeemed = await site.TokenAsync(coded.Json.GetProperty("code").GetString()!, verifier);
        Assert.Equal(HttpStatusCode.OK, redeemed.Status);

        Assert.Equal(who.Team, await EnteredAsync(redeemed.Json.GetProperty("token").GetString()!));
        Assert.Equal(
            $"{who.Account} no team, 5 minutes; {who.Account} team {who.Team}, ends with the first",
            await Look<string>(
                """
                select string_agg(format('%s %s, %s', p.user_id, coalesce('team ' || p.team_id, 'no team'),
                    case when p.team_id is null then (round(extract(epoch from p.expires_at - p.created_at) / 60))::text || ' minutes'
                         when p.expires_at = (select f.expires_at from account.page_pass f where f.team_id is null) then 'ends with the first' end), '; '
                    order by p.team_id nulls first)
                from account.page_pass p
                """
            )
        );
        var signIn = await Look<Guid>("select id from account.sign_in");
        Assert.Equal(
            $"enrolled; signed in: sign-in {signIn} to team {who.Team}",
            await Look<string>(
                "select string_agg(case when kind = 'enrolled' then kind else kind || ': ' || detail end, '; ' order by at, id) from account.user_security_event"
            )
        );
        Assert.Equal("count 0, never used", await Look<string>("select format('count %s, %s', sign_count, coalesce(last_used_at::text, 'never used')) from account.credential"));
    }

    /// <summary>
    /// The enrolment's pass is an account's pass like any other: it names no team, so the code's
    /// route refuses it until the team's route has found the membership; that route refuses it for
    /// a team the account is not a member of, or whose membership has ended, and once its five
    /// minutes are over. Nothing is made by a refusal.
    /// </summary>
    [Theory]
    [InlineData("for the code, without the team", "code", "the pass is the account's, where a team's is needed")]
    [InlineData("for a team the account is not a member of", "team", "the account has no live membership of the team")]
    [InlineData("for the invitation's team, once the membership has ended", "team", "the account has no live membership of the team")]
    [InlineData("after its five minutes", "team", "the pass has expired")]
    public async Task AnEnrolmentsPassIsRefusedForItsReason(string what, string step, string reason)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var owner = await EnrolAsync(site);
        var who = await EnrolDriverAsync(site, owner);
        var team = who.Team;
        switch (what)
        {
            case "for a team the account is not a member of":
                team = (await EnrolAsync(site, team: "Bravo Racing", address: "bea@example.com")).Team;
                break;
            case "for the invitation's team, once the membership has ended":
                await EndMembershipAsync(who);
                break;
            case "after its five minutes":
                await Hand(
                    "update account.page_pass set expires_at = now() - interval '1 second' where pass_hash = @hash",
                    ("hash", SHA256.HashData(Base64Url.DecodeFromChars(who.EnrolmentPass)))
                );
                break;
        }

        var before = await Made();
        var mark = site.Log.Lines.Count;

        var answer = step == "code" ? await site.CodeAsync(who.EnrolmentPass, NewPkce().Challenge) : await site.TeamAsync(who.EnrolmentPass, team);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([$"{RefusedAt}{step}: {reason}."], site.Log.Since(mark));
        Assert.Equal(before, await Made());
    }

    /// <summary>The web app's origin, for a page that must link to it and cannot know it from its own address.</summary>
    [Fact]
    public async Task ThePagesAreToldTheWebAppsOrigin()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);

        var told = await site.PostAsync(SignInApi.WebAppPath, "{}");

        Assert.Equal((HttpStatusCode.OK, """{"webApp":"https://staging.inferno.racing"}"""), (told.Status, told.Body));
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.WebAppPath, """{"origin":"https://evil.example"}""")).Status);
    }

    /// <summary>
    /// The teams of the finish's answer are the account's live memberships, by name: not one
    /// ended, nor one whose person was removed, nor one in a team that is not active; and the
    /// team picked is the one the sign-in admits to.
    /// </summary>
    [Fact]
    public async Task TheTeamsAreTheAccountsLiveMembershipsAndThePickIsTheSignInsTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site, team: "Zulu Racing");
        var others = new Dictionary<string, Guid>();
        foreach (var name in new[] { "Bravo Racing", "Ended Racing", "Removed Racing", "Suspended Racing" })
        {
            var other = await World.MakeTeamAsync(cluster, name.Replace(" ", "-", StringComparison.Ordinal).ToLowerInvariant(), Cancel);
            await Hand("update operator.team set name = @name where id = @team", ("name", name), ("team", other.Team));
            await World.AsSignInAsync(
                cluster,
                async connection =>
                {
                    var person = Guid.CreateVersion7();
                    await connection.RunAsync(
                        "insert into team.person (team_id, id, name) values (@team, @person, 'Ada')",
                        Cancel,
                        ("team", other.Team),
                        ("person", person)
                    );
                    await connection.RunAsync(
                        "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @id, @person, @user, 'driver')",
                        Cancel,
                        ("team", other.Team),
                        ("id", Guid.CreateVersion7()),
                        ("person", person),
                        ("user", who.Account)
                    );
                },
                Cancel
            );
            others[name] = other.Team;
        }

        await Hand("update team.membership set ends_at = now() - interval '1 second' where team_id = @team and user_id = @user", ("team", others["Ended Racing"]), ("user", who.Account));
        await Hand("update team.person set removed_at = now() where team_id = @team and name = 'Ada'", ("team", others["Removed Racing"]));
        await Hand("update operator.team set status = 'suspended' where id = @team", ("team", others["Suspended Racing"]));

        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, who.Key.Assert(begun.Options, SignInSite.Origin));

        Assert.Equal(
            $$"""[{"id":"{{others["Bravo Racing"]}}","name":"Bravo Racing","role":"driver"},{"id":"{{who.Team}}","name":"Zulu Racing","role":"owner"}]""",
            finished.Json.GetProperty("teams").GetRawText()
        );
        var picked = await site.TeamAsync(finished.Json.GetProperty("pass").GetString()!, others["Bravo Racing"]);
        var (verifier, challenge) = NewPkce();
        var code = (await site.CodeAsync(picked.Json.GetProperty("pass").GetString()!, challenge)).Json.GetProperty("code").GetString()!;
        var token = (await site.TokenAsync(code, verifier)).Json.GetProperty("token").GetString()!;
        Assert.Equal(others["Bravo Racing"], await EnteredAsync(token));
    }

    /// <summary>An account with no live membership signs in on the host and is listed no team.</summary>
    [Fact]
    public async Task AnAccountWithNoLiveMembershipIsListedNoTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolDriverAsync(site, await EnrolAsync(site));
        await EndMembershipAsync(who);

        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, who.Key.Assert(begun.Options, SignInSite.Origin));

        Assert.Equal((HttpStatusCode.OK, "[]"), (finished.Status, finished.Json.GetProperty("teams").GetRawText()));
    }

    /// <summary>
    /// An account whose one team is being deleted (#433, ruling 107) signs in on the host and is
    /// listed no team to pick, and the team apart, as its owner's: the page says it is being deleted
    /// and where to restore it, and a pick of it is refused.
    /// </summary>
    [Fact]
    public async Task ATeamBeingDeletedIsListedApartAndCannotBePicked()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site, team: "Zulu Racing");
        await TeamDeletionTests.MarkAsync(cluster, who.Team, who.Account, Cancel);

        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, who.Key.Assert(begun.Options, SignInSite.Origin));

        Assert.Equal(
            (HttpStatusCode.OK, "[]", """[{"name":"Zulu Racing","own":true}]"""),
            (finished.Status, finished.Json.GetProperty("teams").GetRawText(), finished.Json.GetProperty("deleting").GetRawText())
        );
        Assert.Equal(HttpStatusCode.BadRequest, (await site.TeamAsync(finished.Json.GetProperty("pass").GetString()!, who.Team)).Status);
    }

    public static readonly TheoryData<string, uint, Func<Enrolled, JsonElement, string>> WrongAnswers = new()
    {
        {
            "another origin",
            0,
            (who, options) => who.Key.Assert(options, "https://staging.inferno.racing")
        },
        {
            "no user verification",
            0,
            (who, options) => who.Key.Assert(options, SignInSite.Origin, flags: SoftAuthenticator.Present)
        },
        {
            "a passkey of no account",
            0,
            (_, options) =>
                new SoftAuthenticator().Assert(options, SignInSite.Origin, userHandle: Encoding.UTF8.GetBytes(Guid.CreateVersion7().ToString("D")))
        },
        {
            "a passkey the account does not hold",
            0,
            (who, options) => new SoftAuthenticator().Assert(options, SignInSite.Origin, userHandle: who.Key.UserHandle)
        },
        {
            "a counter that does not rise",
            5,
            (who, options) => who.Key.Assert(options, SignInSite.Origin, count: 5)
        },
        {
            "a counter that falls to zero",
            5,
            (who, options) => who.Key.Assert(options, SignInSite.Origin, count: 0)
        },
    };

    /// <summary>
    /// An answer the library refuses is logged, and the response leaves out the reason. The
    /// refusal uses the ceremony, makes no pass or security event, and leaves the passkey's
    /// counter and last use as they were. A good answer to a fresh ceremony is then taken.
    /// </summary>
    [Theory]
    [MemberData(nameof(WrongAnswers))]
    public async Task AnAnswerTheLibraryRefusesUsesTheCeremonyAndMakesNothing(
        string what,
        uint stored,
        Func<Enrolled, JsonElement, string> answerWith
    )
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);
        await Hand("update account.credential set sign_count = @count", ("count", (long)stored));
        var before = await Made();
        var begun = await site.BeginAsync();
        var mark = site.Log.Lines.Count;

        var answer = await site.FinishAsync(begun.Ceremony, answerWith(who, begun.Options));

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Collection(
            site.Log.Since(mark),
            line =>
            {
                Assert.StartsWith(LibraryRefused, line, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(line[LibraryRefused.Length..]));
            },
            line => Assert.Equal(RefusedAt + "finish: the passkey library refused the answer.", line)
        );
        Assert.Equal(before, await Made());
        Assert.Equal($"count {stored}, never used", await Look<string>("select format('count %s, %s', sign_count, coalesce(last_used_at::text, 'never used')) from account.credential"));
        Assert.True(await Look<bool>("select used_at is not null from account.webauthn_ceremony where id = @id", ("id", begun.Ceremony)), what);
        await PassAsync(site, who, stored + 1);
    }

    /// <summary>A ceremony answered a second time, or after it ended, is refused before the library is asked.</summary>
    [Theory]
    [InlineData("used")]
    [InlineData("expired")]
    [InlineData("a registration's")]
    [InlineData("unknown")]
    public async Task ACeremonyThatIsNotOpenIsRefused(string what)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);
        var begun = await site.BeginAsync();
        var ceremony = begun.Ceremony;
        switch (what)
        {
            case "used":
                Assert.Equal(HttpStatusCode.OK, (await site.FinishAsync(ceremony, who.Key.Assert(begun.Options, SignInSite.Origin, count: 1))).Status);
                break;
            case "expired":
                await Hand("update account.webauthn_ceremony set expires_at = now() - interval '1 second' where id = @id", ("id", ceremony));
                break;
            case "a registration's":
                ceremony = await Look<Guid>("select id from account.webauthn_ceremony where kind = 'registration'");
                await Hand("update account.webauthn_ceremony set used_at = null, expires_at = now() + interval '5 minutes' where id = @id", ("id", ceremony));
                break;
            default:
                ceremony = Guid.CreateVersion7();
                break;
        }

        var before = await Made();
        var mark = site.Log.Lines.Count;

        var answer = await site.FinishAsync(ceremony, who.Key.Assert(begun.Options, SignInSite.Origin, count: 2));

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([RefusedAt + "finish: the ceremony is not open: unknown, used or expired."], site.Log.Since(mark));
        Assert.Equal(before, await Made());
    }

    /// <summary>
    /// The database holds the counter whatever the library does: with the library stood in for
    /// and taking every answer, a counter that does not rise above the stored one is refused
    /// (nothing written but the ceremony used), and one that rises, or zero over zero, is taken.
    /// </summary>
    [Theory]
    [InlineData(5u, 5u, false)]
    [InlineData(5u, 4u, false)]
    [InlineData(5u, 0u, false)]
    [InlineData(5u, 6u, true)]
    [InlineData(0u, 0u, true)]
    [InlineData(0u, 1u, true)]
    public async Task TheDatabaseHoldsTheCounterWhateverTheLibraryTakes(uint stored, uint answered, bool taken)
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var site = new SignInSite(cluster))
        {
            await EnrolAsync(site);
        }

        await Hand("update account.credential set sign_count = @count", ("count", (long)stored));
        var (account, credential) = (await Look<Guid>("select user_id from account.credential"), await Look<byte[]>("select credential_id from account.credential"));
        var before = await Made();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var opened = await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel);

        var step = await signIn.FinishSignInAsync(
            opened.Ceremony,
            (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(account, credential, answered)),
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );

        if (taken)
        {
            Assert.IsType<SignInStep<SignedIn>.Done>(step);
            Assert.Equal((long)answered, await Look<long>("select sign_count from account.credential"));
        }
        else
        {
            Assert.Equal(
                "the passkey's counter did not rise above the one stored, or the passkey is gone",
                Assert.IsType<SignInStep<SignedIn>.Refused>(step).Why
            );
            Assert.Equal((before, (long)stored), (await Made(), await Look<long>("select sign_count from account.credential")));
            Assert.True(await Look<bool>("select used_at is not null from account.webauthn_ceremony where id = @id", ("id", opened.Ceremony)));
        }
    }

    /// <summary>A pass the team route must not take, each for its own reason, and nothing made.</summary>
    [Theory]
    [InlineData("expired", "the pass has expired")]
    [InlineData("another account's team", "the account has no live membership of the team")]
    [InlineData("a team the account left", "the account has no live membership of the team")]
    [InlineData("a team whose person of the account was removed", "the account has no live membership of the team")]
    [InlineData("a team suspended", "the account has no live membership of the team")]
    [InlineData("a team's pass", "the pass is a team's, where the account's is needed")]
    [InlineData("a pass nobody was given", "no pass has the hash")]
    [InlineData("not a pass", "the pass is not 32 bytes in base64url")]
    public async Task ThePickOfATeamIsRefusedForItsReason(string what, string reason)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolDriverAsync(site, await EnrolAsync(site));
        var pass = await PassAsync(site, who);
        var team = who.Team;
        switch (what)
        {
            case "expired":
                await Hand("update account.page_pass set expires_at = now() - interval '1 second'");
                break;
            case "another account's team":
                team = (await EnrolAsync(site, team: "Bravo Racing", address: "bea@example.com")).Team;
                break;
            case "a team the account left":
                await EndMembershipAsync(who);
                break;
            case "a team whose person of the account was removed":
                await Hand("update team.person set removed_at = now() where team_id = @team and name = 'Bea Driver'", ("team", who.Team));
                break;
            case "a team suspended":
                await Hand("update operator.team set status = 'suspended' where id = @team", ("team", who.Team));
                break;
            case "a team's pass":
                pass = await TeamPassAsync(site, who, count: 1);
                break;
            case "a pass nobody was given":
                pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                break;
            default:
                pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(31));
                break;
        }

        var before = await Made();
        var mark = site.Log.Lines.Count;

        var answer = await site.TeamAsync(pass, team);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([$"{RefusedAt}team: {reason}."], site.Log.Since(mark));
        Assert.Equal(before, await Made());
    }

    /// <summary>A code the code route must not make, each for its own reason, and nothing made.</summary>
    [Theory]
    [InlineData("the account's pass", "the pass is the account's, where a team's is needed")]
    [InlineData("an expired team's pass", "the pass has expired")]
    [InlineData("a pass nobody was given", "no pass has the hash")]
    public async Task ACodeIsRefusedForThePassesReason(string what, string reason)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);
        var pass = what switch
        {
            "the account's pass" => await PassAsync(site, who),
            "an expired team's pass" => await TeamPassAsync(site, who),
            _ => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
        };
        if (what == "an expired team's pass")
        {
            await Hand("update account.page_pass set expires_at = now() - interval '1 second' where team_id is not null");
        }

        var before = await Made();
        var mark = site.Log.Lines.Count;

        var answer = await site.CodeAsync(pass, NewPkce().Challenge);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([$"{RefusedAt}code: {reason}."], site.Log.Since(mark));
        Assert.Equal(before, await Made());
    }

    /// <summary>
    /// A challenge that is not S256's (the base64url of exactly 32 bytes, no padding, in its one
    /// spelling) is refused, and no code made: a text of 43 characters whose last one sets the
    /// bits past the 32nd byte is not one.
    /// </summary>
    [Theory]
    [InlineData(31, "")]
    [InlineData(33, "")]
    [InlineData(32, "=")]
    [InlineData(0, "")]
    [InlineData(-1, "")]
    [InlineData(-2, "")]
    public async Task AChallengeThatIsNotThirtyTwoBytesIsRefused(int bytes, string padding)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var pass = await TeamPassAsync(site, await EnrolAsync(site));
        var challenge = bytes switch
        {
            -1 => Convert.ToBase64String(Enumerable.Repeat((byte)0xFB, 32).ToArray()).TrimEnd('='),
            -2 => new string('A', 42) + "B",
            _ => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes)) + padding,
        };
        var before = await Made();
        var mark = site.Log.Lines.Count;

        var answer = await site.CodeAsync(pass, challenge);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([$"{RefusedAt}code: the challenge is not 32 bytes in base64url."], site.Log.Since(mark));
        Assert.Equal(before, await Made());
    }

    /// <summary>
    /// A code redeemed wrongly, each for its own reason, and no sign-in made: twice, after it
    /// ended, with the wrong verifier (which spends it: the right one is refused after), and when
    /// the membership ended between the code and the token.
    /// </summary>
    [Theory]
    [InlineData("twice", "the code is not open: unknown, used or expired")]
    [InlineData("expired", "the code is not open: unknown, used or expired")]
    [InlineData("the wrong verifier", "the verifier does not answer the code's challenge")]
    [InlineData("the membership ended since", "the account has no live membership of the code's team")]
    [InlineData("a code nobody was given", "the code is not open: unknown, used or expired")]
    public async Task ACodeRedeemedWronglyMakesNoSignIn(string what, string reason)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolDriverAsync(site, await EnrolAsync(site));
        var (code, verifier) = await CodeAsync(site, who);
        var given = verifier;
        switch (what)
        {
            case "twice":
                Assert.Equal(HttpStatusCode.OK, (await site.TokenAsync(code, verifier)).Status);
                break;
            case "expired":
                await Hand("update account.auth_code set expires_at = now() - interval '1 second'");
                break;
            case "the wrong verifier":
                given = NewPkce().Verifier;
                break;
            case "the membership ended since":
                await EndMembershipAsync(who);
                break;
            default:
                code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                break;
        }

        var signIns = await Look<long>("select count(*) from account.sign_in");
        var mark = site.Log.Lines.Count;

        var answer = await site.TokenAsync(code, given);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([$"{RefusedAt}token: {reason}."], site.Log.Since(mark));
        Assert.Equal(signIns, await Look<long>("select count(*) from account.sign_in"));
        if (what != "a code nobody was given")
        {
            // Spent, unless it had ended (an update finds no code to spend then): the right
            // verifier is refused after it.
            Assert.Equal(what != "expired", await Look<bool>("select bool_and(used_at is not null) from account.auth_code"));
            var after = await site.TokenAsync(code, verifier);
            Assert.Equal(HttpStatusCode.BadRequest, after.Status);
            Assert.Equal(signIns, await Look<long>("select count(*) from account.sign_in"));
        }
    }

    /// <summary>
    /// A verifier that is not one (RFC 7636: 43 to 128 characters of letters, digits and
    /// <c>-._~</c>) is refused with the request, before the code is looked at: it is not spent.
    /// </summary>
    [Theory]
    [InlineData(42, "")]
    [InlineData(129, "")]
    [InlineData(43, "+")]
    [InlineData(43, "=")]
    [InlineData(43, " ")]
    public async Task AVerifierThatIsNotOneIsRefusedWithoutSpendingTheCode(int length, string odd)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var (code, verifier) = await CodeAsync(site, await EnrolAsync(site));
        var mark = site.Log.Lines.Count;

        var answer = await site.TokenAsync(code, new string('a', length - odd.Length) + odd);

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([$"{RefusedAt}token: the verifier is not 43 to 128 unreserved characters."], site.Log.Since(mark));
        Assert.Equal(HttpStatusCode.OK, (await site.TokenAsync(code, verifier)).Status);
    }

    /// <summary>Verifiers of either end of RFC 7636's lengths, and of every character it allows, redeem their codes.</summary>
    [Theory]
    [InlineData("0123456789abcdefghijklmnopqrstuvwxyzABCDEFG")]
    [InlineData("-._~-._~-._~-._~-._~-._~-._~-._~-._~-._~-._")]
    public async Task EveryVerifierRfc7636AllowsRedeemsItsCode(string verifier)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);
        var count = 0u;
        foreach (var given in new[] { verifier, string.Concat(Enumerable.Repeat(verifier, 3))[..128] })
        {
            var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(given)));
            var code = (await site.CodeAsync(await TeamPassAsync(site, who, count: ++count), challenge)).Json.GetProperty("code").GetString()!;
            Assert.Equal(HttpStatusCode.OK, (await site.TokenAsync(code, given)).Status);
        }
    }

    public static readonly TheoryData<string, string, string?> BrowsersAtTheServersRoutes = new()
    {
        { "the sign-in host's page", SignInSite.Origin, ApiRoutes.WriteHeaderValue },
        { "the web app's page", "https://staging.inferno.racing", null },
        { "an opaque origin", "null", null },
        { "a site of another", "https://evil.example", null },
    };

    /// <summary>
    /// The web app's server's routes are refused to any request that carries an <c>Origin</c>,
    /// which every browser's POST does, the sign-in host's own pages included, before the body is
    /// read: the code is not spent and no sign-in ended.
    /// </summary>
    [Theory]
    [MemberData(nameof(BrowsersAtTheServersRoutes))]
    public async Task TheServersRoutesAreForbiddenToABrowser(string what, string origin, string? header)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);
        var (code, verifier) = await CodeAsync(site, who);

        var redeemed = await site.TokenAsync(code, verifier, origin: origin, header: header);
        Assert.Equal((HttpStatusCode.Forbidden, """{"error":"forbidden"}"""), (redeemed.Status, redeemed.Body));
        Assert.False(await Look<bool>("select bool_or(used_at is not null) from account.auth_code"), what);

        var token = (await site.TokenAsync(code, verifier)).Json.GetProperty("token").GetString()!;
        var revoked = await site.RevokeAsync(token, origin: origin, header: header);
        Assert.Equal((HttpStatusCode.Forbidden, """{"error":"forbidden"}"""), (revoked.Status, revoked.Body));
        Assert.Equal(who.Team, await EnteredAsync(token));
    }

    /// <summary>
    /// The pages' routes are refused to a request with no <c>Origin</c>, as the web app's server
    /// would send, before the body is read: no ceremony, pass or code is made.
    /// </summary>
    [Fact]
    public async Task ThePagesRoutesAreForbiddenToAServer()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);
        var pass = await PassAsync(site, who);
        var teamPass = await TeamPassAsync(site, who, count: 1);
        var before = (await Made(), await Look<long>("select count(*) from account.webauthn_ceremony"));

        foreach (
            var (path, body) in new[]
            {
                (SignInApi.BeginPath, "{}"),
                (SignInApi.WebAppPath, "{}"),
                (SignInApi.TeamPath, new JsonObject { ["pass"] = pass, ["team"] = who.Team.ToString("D") }.ToJsonString()),
                (SignInApi.CodePath, new JsonObject { ["pass"] = teamPass, ["challenge"] = NewPkce().Challenge }.ToJsonString()),
            }
        )
        {
            var answer = await site.PostAsync(path, body, origin: null, header: null);
            Assert.Equal((HttpStatusCode.Forbidden, """{"error":"forbidden"}"""), (answer.Status, answer.Body));
        }

        Assert.Equal(before, (await Made(), await Look<long>("select count(*) from account.webauthn_ceremony")));
    }

    /// <summary>A token that names no sign-in is answered as one that does, and changes nothing; one that is not a token is refused.</summary>
    [Fact]
    public async Task RevokingATokenThatNamesNoSignInIsAnsweredTheSame()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await EnrolAsync(site);
        var before = await Made();

        var answer = await site.RevokeAsync(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)));

        Assert.Equal((HttpStatusCode.OK, "{}"), (answer.Status, answer.Body));
        Assert.Equal(before, await Made());
        var mark = site.Log.Lines.Count;
        Assert.Equal(HttpStatusCode.BadRequest, (await site.RevokeAsync("not a token")).Status);
        Assert.Equal([$"{RefusedAt}revoke: the token is not 32 bytes in base64url."], site.Log.Since(mark));
    }

    /// <summary>
    /// An answer with a property twice is not read: what the library reads and what is held here
    /// again must be one answer.
    /// </summary>
    [Fact]
    public async Task AnAnswerWithAPropertyTwiceIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var who = await EnrolAsync(site);
        var begun = await site.BeginAsync();
        var good = who.Key.Assert(begun.Options, SignInSite.Origin);
        var unverified = JsonNode.Parse(who.Key.Assert(begun.Options, SignInSite.Origin, flags: SoftAuthenticator.Present))!["response"]!["authenticatorData"]!.GetValue<string>();
        var twice = good.Replace("\"authenticatorData\":", $"\"authenticatorData\":\"{unverified}\",\"authenticatorData\":", StringComparison.Ordinal);
        var before = await Made();
        var mark = site.Log.Lines.Count;

        var answer = await site.PostAsync(SignInApi.FinishPath, $$"""{"ceremony":"{{begun.Ceremony}}","credential":{{twice}}}""");

        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (answer.Status, answer.Body));
        Assert.Equal([$"{RefusedAt}finish: the body is not the route's JSON."], site.Log.Since(mark));
        Assert.Equal(before, await Made());
    }

    /// <summary>
    /// What came of the one request to finish, as it leaves the service's own pipeline: the
    /// exception that left it, or null and the status it answered. Nothing is caught: an exception
    /// goes on as it came.
    /// </summary>
    private sealed class FinishEnding : IStartupFilter
    {
        public TaskCompletionSource<Exception?> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Status { get; private set; }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(
                    async (HttpContext context, RequestDelegate following) =>
                    {
                        if (!context.Request.Path.Equals(SignInApi.FinishPath, StringComparison.OrdinalIgnoreCase))
                        {
                            await following(context);
                            return;
                        }

                        try
                        {
                            await following(context);
                            Status = context.Response.StatusCode;
                            Ended.TrySetResult(null);
                        }
                        catch (Exception failed)
                        {
                            Ended.TrySetResult(failed);
                            throw;
                        }
                    }
                );
                next(app);
            };
    }

    /// <summary>
    /// A request given up while the passkey library waits on the database (its question whether
    /// the account exists, held up by a lock) still cancels: the cancellation leaves the route as
    /// one, is taken neither for a refused passkey (400) nor for the database's failure (503,
    /// logged as an error), the service's log has nothing of it, and the transaction is rolled
    /// back, the ceremony's spending with it. The test host runs as Development, whose developer
    /// exception page answers an aborted request's cancellation with 499 and logs it at debug, and
    /// sets that status for nothing else; a deployed service has no such page, and the web server
    /// logs an aborted request's cancellation at debug, not as an error.
    /// </summary>
    [Fact]
    public async Task ARequestGivenUpInsideThePasskeyLibraryStillCancels()
    {
        await World.DeployAsync(cluster, Cancel);
        var ending = new FinishEnding();
        await using var site = new SignInSite(cluster, more: services => services.AddSingleton<IStartupFilter>(ending));
        var who = await EnrolAsync(site);
        var begun = await site.BeginAsync();
        var before = await Made();
        var mark = site.Log.Lines.Count;

        await using var hold = cluster.AsSuperuser();
        await using var holding = await hold.OpenConnectionAsync(Cancel);
        await using var held = await holding.BeginTransactionAsync(Cancel);
        await holding.RunAsync("lock table account.user_account in access exclusive mode", Cancel);

        var body = new JsonObject
        {
            ["ceremony"] = begun.Ceremony.ToString("D"),
            ["credential"] = JsonNode.Parse(who.Key.Assert(begun.Options, SignInSite.Origin, 1)),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, SignInApi.FinishPath)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Origin", SignInSite.Origin);
        request.Headers.TryAddWithoutValidation(ApiRoutes.WriteHeader, ApiRoutes.WriteHeaderValue);
        using var giveUp = new CancellationTokenSource();
        var sending = site.Client.SendAsync(request, giveUp.Token);

        // The library's question, waiting on the lock: the ceremony is spent by then, in the
        // request's transaction.
        for (var tries = 0; await Look<long>(Waiting) == 0; tries++)
        {
            Assert.True(tries < 200, "the library's question never waited on the lock");
            await Task.Delay(50, Cancel);
        }

        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        var left = await ending.Ended.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        await held.RollbackAsync(Cancel);

        Assert.Equal((null, StatusCodes.Status499ClientClosedRequest), (left, ending.Status));
        Assert.Empty(site.Log.Since(mark));
        Assert.Equal(before, await Made());
        Assert.True(await Look<bool>("select used_at is null from account.webauthn_ceremony where id = @id", ("id", begun.Ceremony)));
    }

    /// <summary>The account lookup's statement, waiting on a lock.</summary>
    private const string Waiting = """
        select count(*) from pg_stat_activity
        where wait_event_type = 'Lock' and query like 'select exists (select from account.user_account where id = %'
        """;
}
