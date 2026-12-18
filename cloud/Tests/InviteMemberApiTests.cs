using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// Inviting a member by mail through the sign-in service's route (#434 B1, B4, B9; #433, rulings
/// 93, 98, 101 and 102; slice 6): the mail sent before the invitation commits, and the link it
/// holds enrolling the person as the role invited; who invites whom; an earlier invitation to the
/// address replaced; a member's address, a person who may not be invited, and the counts, each
/// answered alike; and what is refused. No line of the log holds the address or the link. The
/// passes are planted in the database, and the mail is recorded, never sent.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed partial class InviteMemberApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string NotNowBody = """{"error":"not-now"}""";

    private const string UnavailableBody = """{"error":"unavailable"}""";

    [GeneratedRegex(@"/invited#(\S+)")]
    private static partial Regex LinkInText();

    private static string Body(string pass, string role, string address, string? name = null, Guid? person = null) =>
        new JsonObject
        {
            ["pass"] = pass,
            ["role"] = role,
            ["address"] = address,
            ["name"] = name,
            ["person"] = person?.ToString(),
        }.ToJsonString();

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    /// <summary>A pass planted in the database, the account's or a team's: the token the page would hold.</summary>
    private async Task<string> PlantedPassAsync(Guid user, Guid? team)
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await HandAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            ("user", user),
            ("team", team is { } given ? given : (object)DBNull.Value),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass)))
        );
        return pass;
    }

    private Task<Guid> PersonOfAsync(Guid membership) =>
        Look<Guid>("select person_id from team.membership where id = @membership", ("membership", membership));

    /// <summary>An invitation planted in the team, pending, made by <paramref name="by"/>, to the address, as the role: its id.</summary>
    private async Task<Guid> PlantedInvitationAsync(Guid team, string address, string role, Guid by, string made = "0 hours")
    {
        var id = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into team.invitation (team_id, id, email, role, invited_by, token_hash, expires_at, created_at)
            values (@team, @id, @email, @role, @by, @hash, now() + interval '7 days', now() - cast(@made as interval))
            """,
            ("team", team),
            ("id", id),
            ("email", address),
            ("role", role),
            ("by", by),
            ("hash", World.MadeUp()),
            ("made", made)
        );
        return id;
    }

    /// <summary>The team's invitations to the address, oldest first: role, person's name, who invited, pending or not.</summary>
    private Task<string> InvitationsToAsync(Guid team, string address) =>
        Look<string>(
            """
            select coalesce(string_agg(format('%s %s by %s, %s', i.role, p.name, i.invited_by,
                case when i.revoked_at is not null then 'revoked' when i.accepted_at is not null then 'accepted' else 'pending' end), '; '
                order by i.created_at, i.id), 'none')
            from team.invitation i left join team.person p on p.team_id = i.team_id and p.id = i.person_id
            where i.team_id = @team and i.email = @address
            """,
            ("team", team),
            ("address", address)
        );

    /// <summary>The team's audit rows of invitations, oldest first.</summary>
    private Task<string> AuditsAsync(Guid team) =>
        Look<string>(
            """
            select coalesce(string_agg(format('%s %s: %s %s, %s', actor_kind, actor_id, action, target_id, detail), '; ' order by id), 'none')
            from team.audit_outbox where team_id = @team and action in ('invitation made', 'invitation revoked')
            """,
            ("team", team)
        );

    /// <summary>The link a mail holds.</summary>
    private static InvitationLink LinkOf(OutgoingMail mail) => InvitationLink.FromFragment(LinkInText().Match(mail.Text).Groups[1].Value)!;

    /// <summary>No line of the log since <paramref name="mark"/> holds any of <paramref name="secrets"/>.</summary>
    private static void NoneLogged(SignInSite site, int mark, params string[] secrets)
    {
        foreach (var line in site.Log.Since(mark))
        {
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>
    /// The owner invites a new person as a driver, the address given in another case. The mail is
    /// sent while the invitation is not yet committed, to the address as an account keeps it,
    /// naming the team, the person, the inviter and the role, with the link to the web app. The
    /// invitation names the new person and the owner's person as who invited, for 7 days, with the
    /// team's audit row (its role and person, not its address). The log holds neither the address
    /// nor the link. The link, opened and accepted through the invitation's routes, makes the
    /// person a driver of the team.
    /// </summary>
    [Fact]
    public async Task AnInvitationIsMailedBeforeItCommitsAndItsLinkMakesADriver()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        long seenWhileSending = -1;
        var mail = new RecordingMail
        {
            Sending = async () => seenWhileSending = await Look<long>("select count(*) from team.invitation where email = 'dee@example.com'"),
        };
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);

        var mark = site.Log.Lines.Count;
        var invited = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "driver", "Dee@Example.COM", name: "Dee Driver"));

        Assert.Equal((HttpStatusCode.OK, """{"invited":true}""", true), (invited.Status, invited.Body, invited.NoStore));
        Assert.Equal(0L, seenWhileSending);
        var sent = Assert.Single(mail.Sent);
        Assert.Equal(("dee@example.com", MemberInvitationMail.Subject), (sent.Recipient, sent.Subject));
        var link = LinkOf(sent);
        Assert.Equal(alpha.Team, link.Team);
        Assert.Contains($"{Deployment.Staging.WebOrigin}/invited#{link.Fragment}\n", sent.Text, StringComparison.Ordinal);
        Assert.Contains("Owner of alpha invites you to join the team \"alpha\"", sent.Text, StringComparison.Ordinal);
        Assert.Contains("as a driver.", sent.Text, StringComparison.Ordinal);

        var invitation = await Look<Guid>("select id from team.invitation where email = 'dee@example.com'");
        var person = await Look<Guid>("select person_id from team.invitation where id = @id", ("id", invitation));
        Assert.Equal(
            $"driver Dee Driver by {alpha.Person}, pending, 7 days, not scoped, no consent, {Convert.ToHexStringLower(link.Hash)}",
            await Look<string>(
                """
                select format('%s %s by %s, pending, %s days, %s, %s, %s', i.role, p.name, i.invited_by, round(extract(epoch from i.expires_at - now()) / 86400),
                    case when i.scoped then 'scoped' else 'not scoped' end, case when i.guardian_consent_at is null then 'no consent' else 'consent' end,
                    encode(i.token_hash, 'hex'))
                from team.invitation i join team.person p on p.team_id = i.team_id and p.id = i.person_id where i.id = @id
                """,
                ("id", invitation)
            )
        );
        Assert.Equal($"person {alpha.Person}: invitation made {invitation}, role driver, person {person}", await AuditsAsync(alpha.Team));
        Assert.Equal(2, site.Log.Since(mark).Count(line => line.Contains($"Invitation {invitation} of team {alpha.Team}", StringComparison.Ordinal)));
        NoneLogged(site, mark, "dee@example.com", link.Fragment, Base64Url.EncodeToString(link.Token));

        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult)).Status);
        Assert.Equal(
            $"driver {person}, dee@example.com",
            await Look<string>(
                """
                select format('%s %s, %s', m.role, m.person_id, u.email) from team.membership m join account.user_account u on u.id = m.user_id
                where m.team_id = @team and m.person_id = @person
                """,
                ("team", alpha.Team),
                ("person", person)
            )
        );
    }

    /// <summary>
    /// The two marks asked on the page (#433, rulings 95, 96 and 103): an engineer invites a
    /// driver scoped and says a parent or guardian has agreed; the invitation is scoped, its
    /// consent confirmed then, and its audit row says both. The link, accepted by someone of 14,
    /// makes a scoped driver whose membership carries the consent and, as who confirmed it, the
    /// engineer's person. An invitation with neither mark carries neither.
    /// </summary>
    [Fact]
    public async Task AScopedInvitationWithAGuardiansConsentMakesAScopedMemberOf14()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var engineerPerson = await PersonOfAsync(engineer.Membership);
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(engineer.User, alpha.Team);
        var body = JsonNode.Parse(Body(pass, "driver", "kit@example.com", name: "Kit Junior"))!.AsObject();
        body["scoped"] = true;
        body["guardianConsent"] = true;

        var invited = await site.PostAsync(SignInApi.InviteMemberPath, body.ToJsonString());

        Assert.Equal(HttpStatusCode.OK, invited.Status);
        var invitation = await Look<Guid>("select id from team.invitation where email = 'kit@example.com'");
        var person = await Look<Guid>("select person_id from team.invitation where id = @id", ("id", invitation));
        Assert.Equal(
            $"scoped, consent at its making, by {engineerPerson}",
            await Look<string>(
                """
                select format('%s, %s, by %s', case when scoped then 'scoped' else 'not scoped' end,
                    case when guardian_consent_at = created_at then 'consent at its making' else coalesce(guardian_consent_at::text, 'no consent') end, invited_by)
                from team.invitation where id = @id
                """,
                ("id", invitation)
            )
        );
        Assert.Equal($"person {engineerPerson}: invitation made {invitation}, role driver, person {person}, scoped, a guardian's consent", await AuditsAsync(alpha.Team));

        var link = LinkOf(Assert.Single(mail.Sent));
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.True(opened.Json.GetProperty("guardianConsent").GetBoolean());
        var accepted = await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), new Declared(World.Today.AddYears(-14), "NZ"));
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        Assert.Equal(
            $"driver, scoped, consent as the invitation's, by {engineerPerson}",
            await Look<string>(
                """
                select format('%s, %s, %s, by %s', m.role, case when m.scoped then 'scoped' else 'not scoped' end,
                    case when m.guardian_consent_at = i.guardian_consent_at then 'consent as the invitation''s' else 'another consent' end, m.guardian_consent_by)
                from team.membership m join team.invitation i on i.team_id = m.team_id and i.id = @invitation
                where m.team_id = @team and m.person_id = @person
                """,
                ("invitation", invitation),
                ("team", alpha.Team),
                ("person", person)
            )
        );

        var plain = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "viewer", "lee@example.com", name: "Lee Viewer"));
        Assert.Equal(HttpStatusCode.OK, plain.Status);
        Assert.Equal(
            "not scoped, no consent",
            await Look<string>(
                "select format('%s, %s', case when scoped then 'scoped' else 'not scoped' end, case when guardian_consent_at is null then 'no consent' else 'consent' end) from team.invitation where email = 'lee@example.com'"
            )
        );
    }

    /// <summary>
    /// A scoped member invites scoped members alone (#433, ruling 96): a scoped engineer's
    /// invitation not marked scoped is refused with the one answer, writing and mailing nothing;
    /// marked, it is made scoped. The members page tells the engineer they are scoped.
    /// </summary>
    [Fact]
    public async Task AScopedMembersInvitationIsScopedOrRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        await HandAsync("update team.membership set scoped = true where id = @id", ("id", engineer.Membership));
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(engineer.User, alpha.Team);

        var read = await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = pass }.ToJsonString());
        Assert.Equal((HttpStatusCode.OK, true), (read.Status, read.Json.GetProperty("scoped").GetBoolean()));

        var mark = site.Log.Lines.Count;
        var refused = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "driver", "kit@example.com", name: "Kit Junior"));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
        Assert.Contains("Warning: A sign-in step was refused at member invite: the actor is scoped, and invites nobody who is not.", site.Log.Since(mark));
        Assert.Equal(1L, await Look<long>("select count(*) from team.invitation"));
        Assert.Equal("none", await AuditsAsync(alpha.Team));
        Assert.Empty(mail.Sent);

        var body = JsonNode.Parse(Body(pass, "driver", "kit@example.com", name: "Kit Junior"))!.AsObject();
        body["scoped"] = true;
        var invited = await site.PostAsync(SignInApi.InviteMemberPath, body.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, invited.Status);
        Assert.True(await Look<bool>("select scoped from team.invitation where email = 'kit@example.com'"));
    }

    /// <summary>The mail, word for word, for each role a member is invited to; the owner's role is no member's to be mailed.</summary>
    [Fact]
    public void TheMailNamesTheInviterTheTeamAndTheRole()
    {
        var link = new InvitationLink(Guid.Parse("0193a1b2-0000-7000-8000-000000000001"), new byte[32]);
        var mail = MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", "Alpha Racing", "Dee Driver", "Ada Owner", "engineer", link);
        Assert.Equal(
            """
            Hello Dee Driver,

            Ada Owner invites you to join the team "Alpha Racing" on Inferno Racing
            as an engineer.

            To accept, open this link:

            https://staging.inferno.racing/invited#0193a1b2-0000-7000-8000-000000000001.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA

            The link works once, within 7 days. If you were not
            expecting this invitation, ignore it: nothing happens unless the
            link is opened.

            """.ReplaceLineEndings("\n"),
            mail.Text
        );
        Assert.Equal(("dee@example.com", "You are invited to a team on Inferno Racing"), (mail.Recipient, mail.Subject));
        Assert.Equal(
            ["as an admin.", "as an engineer.", "as a driver.", "as a viewer."],
            SignInDatabase.RolesToGive.Select(role =>
                MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", "Alpha Racing", "Dee Driver", "Ada Owner", role, link)
                    .Text.Split('\n')[3]
            )
        );
        Assert.Throws<ArgumentException>(() => MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", "Alpha Racing", "Dee Driver", "Ada Owner", "owner", link));
    }

    /// <summary>
    /// No name reaches a header: the subject is the constant and the sender the environment's,
    /// whatever the names (one beyond ASCII among them, which a header would refuse), and the
    /// recipient is the one address. A name that would break a line is refused in each of the three
    /// places a name goes, and so is an address that is more than one plain address.
    /// </summary>
    [Fact]
    public void NoNameReachesAHeaderAndALineBreakIsRefused()
    {
        var link = new InvitationLink(Guid.Parse("0193a1b2-0000-7000-8000-000000000001"), new byte[32]);
        var mail = MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", "アルファ Racing", "Dee Driver", "Ada Owner", "driver", link);
        Assert.Equal(
            (MemberInvitationMail.Subject, "dee@example.com", Deployment.Staging.SenderName, Deployment.Staging.SenderAddress),
            (mail.Subject, mail.Recipient, mail.SenderName, mail.SenderAddress)
        );

        string[] breaking = ["Ada\r\nBcc Eve", "Ada\nOwner", "Ada\rOwner", "Ada\tOwner", "Ada\u0085Owner", "Ada\u2028Owner", "Ada\u2029Owner"];
        foreach (var name in breaking)
        {
            Assert.Throws<ArgumentException>(() => MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", name, "Dee Driver", "Ada Owner", "driver", link));
            Assert.Throws<ArgumentException>(() => MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", "Alpha Racing", name, "Ada Owner", "driver", link));
            Assert.Throws<ArgumentException>(() => MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", "Alpha Racing", "Dee Driver", name, "driver", link));
        }

        string[] notOne = ["dee@example.com\r\nBcc: eve@example.com", "dee@example.com\n", "dee@example.com, eve@example.com", "Dee <dee@example.com>"];
        foreach (var address in notOne)
        {
            Assert.Throws<ArgumentException>(() => MemberInvitationMail.Compose(Deployment.Staging, address, "Alpha Racing", "Dee Driver", "Ada Owner", "driver", link));
        }
    }

    /// <summary>
    /// Each stored name that could be read as an address or a link is left out of the mail alone,
    /// with words in its place, and named for the log; a name that would break a line is still
    /// refused, the composer's last guard.
    /// </summary>
    [Fact]
    public void EachStoredNameThatCouldBeALinkIsLeftOutAlone()
    {
        var link = new InvitationLink(Guid.Parse("0193a1b2-0000-7000-8000-000000000001"), new byte[32]);
        string Opening(string team, string person, string inviter) =>
            string.Join('\n', MemberInvitationMail.Compose(Deployment.Staging, "dee@example.com", team, person, inviter, "driver", link).Text.Split('\n')[..4]);

        Assert.Equal("Hello,\n\nAda Owner invites you to join the team \"Alpha Racing\" on Inferno Racing\nas a driver.", Opening("Alpha Racing", "dee@example.com", "Ada Owner"));
        Assert.Equal("Hello Dee Driver,\n\nA member of the team invites you to join the team \"Alpha Racing\" on Inferno Racing\nas a driver.", Opening("Alpha Racing", "Dee Driver", "see www.example.com"));
        Assert.Equal("Hello Dee Driver,\n\nAda Owner invites you to join a team on Inferno Racing\nas a driver.", Opening("Alpha https://example.net", "Dee Driver", "Ada Owner"));
        Assert.Empty(MemberInvitationMail.LeftOut("Alpha Racing", "J.R. Smith", "Ada Owner"));
        Assert.Equal(
            [MemberInvitationMail.TeamsName, MemberInvitationMail.PersonsName, MemberInvitationMail.InvitersName],
            MemberInvitationMail.LeftOut("x.example", "a@b", "c://d")
        );
        Assert.Throws<ArgumentException>(() => Opening("Alpha Racing", "dee@example.com\nBcc", "Ada Owner"));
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

    /// <summary>
    /// A mail that cannot be sent, or is not sent within <see cref="Invitations.SendBudget"/> (given
    /// up at it and not a tick before): the answer is 503, and nothing is left, neither the
    /// invitation, nor its person, nor its audit row, and the earlier invitation to the address it
    /// replaced is pending still, with no audit row of its revocation. Asked again where the mail
    /// is sent, it is made, and the earlier one revoked.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMailThatIsNotSentLeavesNothing(bool neverAnswers)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var earlier = await PlantedInvitationAsync(alpha.Team, "dee@example.com", "viewer", alpha.Person);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);
        var silent = new SilentMail();
        IMailSender failing = neverAnswers ? silent : new RecordingMail { Fails = new MailFailed(MailStep.Send, 503, null, "the mail service answered 503") };
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using (var site = new SignInSite(cluster, mail: failing, clock: clock))
        {
            var mark = site.Log.Lines.Count;
            var inviting = site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "driver", "dee@example.com", name: "Dee Driver"));
            if (neverAnswers)
            {
                await silent.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
                clock.Advance(Invitations.SendBudget - TimeSpan.FromTicks(1));
                await Task.Delay(100, Cancel);
                Assert.False(inviting.IsCompleted, "the mail was given up before its budget");
                clock.Advance(TimeSpan.FromTicks(1));
            }

            var refused = await inviting.WaitAsync(TimeSpan.FromSeconds(30), Cancel);

            Assert.Equal((HttpStatusCode.ServiceUnavailable, UnavailableBody, true), (refused.Status, refused.Body, refused.NoStore));
            var logged = neverAnswers
                ? "Error: An invitation's mail was given up at 5000 ms, the most its send may take, so the invitation was rolled back"
                : "Error: An invitation's mail could not be said to be sent, so the invitation was rolled back";
            Assert.Contains(site.Log.Since(mark), line => line.StartsWith(logged, StringComparison.Ordinal));
            NoneLogged(site, mark, "dee@example.com");
        }

        Assert.Equal($"viewer  by {alpha.Person}, pending", await InvitationsToAsync(alpha.Team, "dee@example.com"));
        Assert.Equal(0L, await Look<long>("select count(*) from team.person where name = 'Dee Driver'"));
        Assert.Equal("none", await AuditsAsync(alpha.Team));

        await using (var site = new SignInSite(cluster))
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "driver", "dee@example.com", name: "Dee Driver"))).Status);
        }

        Assert.Equal(
            $"viewer  by {alpha.Person}, revoked; driver Dee Driver by {alpha.Person}, pending",
            await InvitationsToAsync(alpha.Team, "dee@example.com")
        );
        Assert.StartsWith($"person {alpha.Person}: invitation revoked {earlier}, role viewer; person {alpha.Person}: invitation made ", await AuditsAsync(alpha.Team), StringComparison.Ordinal);
    }

    /// <summary>
    /// Who invites whom (#433, rulings 93 and 102): the owner and an admin invite an admin, an
    /// engineer, a driver or a viewer; an engineer, a driver or a viewer; a driver and a viewer
    /// invite nobody. No one is invited to be the owner, nor to a role there is not. Each refusal
    /// is the one answer, and writes nothing. (The invitations made are moved to the day before,
    /// so that no count is reached.)
    /// </summary>
    [Fact]
    public async Task EachRoleInvitesTheRolesItMay()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var site = new SignInSite(cluster);
        var passes = new Dictionary<string, string> { ["owner"] = await PlantedPassAsync(alpha.User, alpha.Team) };
        foreach (var role in new[] { "admin", "engineer", "driver", "viewer" })
        {
            var member = await World.AddMemberAsync(cluster, alpha, $"The {role}", role, Cancel);
            passes[role] = await PlantedPassAsync(member.User, alpha.Team);
        }

        var answered = new List<string>();
        foreach (var (actor, pass) in passes)
        {
            foreach (var role in new[] { "owner", "admin", "engineer", "driver", "viewer", "boss" })
            {
                var invited = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, role, $"{actor}-{role}@example.com", name: $"A {role}"));
                answered.Add($"{actor} {role}: {(invited.Status == HttpStatusCode.OK ? "invited" : invited.Body)}");
                await HandAsync("update team.invitation set created_at = created_at - interval '2 days'");
            }
        }

        var refused = Answer.RefusedBody;
        Assert.Equal(
            [
                $"owner owner: {refused}",
                "owner admin: invited",
                "owner engineer: invited",
                "owner driver: invited",
                "owner viewer: invited",
                $"owner boss: {refused}",
                $"admin owner: {refused}",
                "admin admin: invited",
                "admin engineer: invited",
                "admin driver: invited",
                "admin viewer: invited",
                $"admin boss: {refused}",
                $"engineer owner: {refused}",
                $"engineer admin: {refused}",
                $"engineer engineer: {refused}",
                "engineer driver: invited",
                "engineer viewer: invited",
                $"engineer boss: {refused}",
                $"driver owner: {refused}",
                $"driver admin: {refused}",
                $"driver engineer: {refused}",
                $"driver driver: {refused}",
                $"driver viewer: {refused}",
                $"driver boss: {refused}",
                $"viewer owner: {refused}",
                $"viewer admin: {refused}",
                $"viewer engineer: {refused}",
                $"viewer driver: {refused}",
                $"viewer viewer: {refused}",
                $"viewer boss: {refused}",
            ],
            answered
        );
        Assert.Equal(10L, await Look<long>("select count(*) from team.invitation where team_id = @team and role <> 'owner'", ("team", alpha.Team)));
        Assert.Equal(10L, await Look<long>("select count(*) from team.audit_outbox where team_id = @team and action = 'invitation made'", ("team", alpha.Team)));
    }

    /// <summary>
    /// An earlier pending invitation of the team to the address is replaced where the member who
    /// invites may revoke it (as <see cref="SignInDatabase.MayRevoke"/> says): an engineer replaces
    /// their own, the owner an engineer's, each revocation with its audit row. One the engineer may
    /// not revoke (the owner's) is not replaced: the answer is the one "not now", and nothing is
    /// written. The link of a replaced invitation opens nothing.
    /// </summary>
    [Fact]
    public async Task AnEarlierInvitationIsReplacedWhereTheInviterMayRevokeIt()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var engineerPerson = await PersonOfAsync(engineer.Membership);
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var (ownersPass, engineersPass) = (await PlantedPassAsync(alpha.User, alpha.Team), await PlantedPassAsync(engineer.User, alpha.Team));
        await PlantedInvitationAsync(alpha.Team, "owners@example.com", "viewer", alpha.Person);

        var mark = site.Log.Lines.Count;
        var notNow = await site.PostAsync(SignInApi.InviteMemberPath, Body(engineersPass, "driver", "owners@example.com", name: "Not Now"));
        Assert.Equal((HttpStatusCode.TooManyRequests, NotNowBody, true), (notNow.Status, notNow.Body, notNow.NoStore));
        Assert.Contains(site.Log.Since(mark), line => line.StartsWith("Warning: An invitation was not made now: the team's pending invitation", StringComparison.Ordinal));
        NoneLogged(site, mark, "owners@example.com");
        Assert.Equal($"viewer  by {alpha.Person}, pending", await InvitationsToAsync(alpha.Team, "owners@example.com"));
        Assert.Equal(0L, await Look<long>("select count(*) from team.person where name = 'Not Now'"));
        Assert.Empty(mail.Sent);

        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(engineersPass, "driver", "dee@example.com", name: "Dee One"))).Status);
        var first = LinkOf(mail.Sent[^1]);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(engineersPass, "viewer", "dee@example.com", name: "Dee Two"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(ownersPass, "engineer", "dee@example.com", name: "Dee Three"))).Status);

        Assert.Equal(
            $"driver Dee One by {engineerPerson}, revoked; viewer Dee Two by {engineerPerson}, revoked; engineer Dee Three by {alpha.Person}, pending",
            await InvitationsToAsync(alpha.Team, "dee@example.com")
        );
        Assert.Equal(
            $"{engineerPerson} made; {engineerPerson} revoked; {engineerPerson} made; {alpha.Person} revoked; {alpha.Person} made",
            await Look<string>(
                """
                select string_agg(format('%s %s', actor_id, split_part(action, ' ', 2)), '; ' order by id)
                from team.audit_outbox where team_id = @team and action in ('invitation made', 'invitation revoked')
                """,
                ("team", alpha.Team)
            )
        );
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), ((await site.OpenAsync(first)).Status, (await site.OpenAsync(first)).Body));
    }

    /// <summary>
    /// An address that an account with a membership of the team has is not invited, whatever its
    /// case: the owner's, a driver's, and one whose membership has ended. The answer is the one
    /// "not now", and nothing is written or mailed. An address an account has with a membership of
    /// another team only is invited.
    /// </summary>
    [Fact]
    public async Task AMembersAddressIsNotInvited()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var ended = await World.AddMemberAsync(cluster, alpha, "Ed Ended", "viewer", Cancel);
        await HandAsync("update team.membership set ends_at = now() - interval '1 hour' where id = @id", ("id", ended.Membership));
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);

        var mark = site.Log.Lines.Count;
        foreach (var address in new[] { World.OwnerAddress("alpha").ToUpperInvariant(), $"member@{driver.User:N}.example", $"member@{ended.User:N}.example" })
        {
            var notNow = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "viewer", address, name: "A Member"));
            Assert.Equal((HttpStatusCode.TooManyRequests, NotNowBody), (notNow.Status, notNow.Body));
        }

        Assert.Equal(
            3,
            site.Log.Since(mark).Count(line => line == "Warning: An invitation was not made now: an account with the address has a membership of the team.")
        );
        NoneLogged(site, mark, World.OwnerAddress("alpha"), "member@");
        Assert.Equal(0L, await Look<long>("select count(*) from team.person where name = 'A Member'"));
        Assert.Empty(mail.Sent);

        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "viewer", World.OwnerAddress("bravo"), name: "Bo Bravo"))).Status);
        Assert.Equal(World.OwnerAddress("bravo"), Assert.Single(mail.Sent).Recipient);
        _ = bravo;
    }

    /// <summary>
    /// One of the team's people is invited again by their id: one with no membership and no
    /// pending invitation. The invitation names them, no person is made, and its link, accepted,
    /// makes that person a member. The same person again
    /// (now invited), a removed person, a member's person and the other team's person are each the
    /// one "not now", and nothing is written.
    /// </summary>
    [Fact]
    public async Task OneOfTheTeamsPeopleIsInvitedWhereTheyMayBe()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var (former, removed, bravos) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandAsync(
            """
            insert into team.person (team_id, id, name) values (@alpha, @former, 'Fay Former');
            insert into team.person (team_id, id, name, removed_at) values (@alpha, @removed, 'Rob Removed', now());
            insert into team.person (team_id, id, name) values (@bravo, @bravos, 'Bo Bravo');
            """,
            ("alpha", alpha.Team),
            ("former", former),
            ("removed", removed),
            ("bravo", bravo.Team),
            ("bravos", bravos)
        );
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);
        var people = await Look<long>("select count(*) from team.person");

        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "driver", "fay@example.com", person: former))).Status);
        Assert.Equal($"driver Fay Former by {alpha.Person}, pending", await InvitationsToAsync(alpha.Team, "fay@example.com"));
        Assert.StartsWith("Hello Fay Former,", Assert.Single(mail.Sent).Text, StringComparison.Ordinal);

        var mark = site.Log.Lines.Count;
        var i = 0;
        foreach (var person in new[] { former, removed, await PersonOfAsync(driver.Membership), bravos })
        {
            var notNow = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "driver", $"other{i++}@example.com", person: person));
            Assert.Equal((HttpStatusCode.TooManyRequests, NotNowBody), (notNow.Status, notNow.Body));
        }

        Assert.Equal(4, site.Log.Since(mark).Count(line => line.StartsWith("Warning: An invitation was not made now: the person named is not one", StringComparison.Ordinal)));
        Assert.Equal(people, await Look<long>("select count(*) from team.person"));
        Assert.Equal(0L, await Look<long>("select count(*) from team.invitation where email like 'other%'"));

        // The link, opened and accepted through the invitation's routes, makes the same person a driver.
        var link = LinkOf(Assert.Single(mail.Sent));
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, new SoftAuthenticator().Register(opened.Options, SignInSite.Origin), World.Adult)).Status);
        Assert.Equal("driver", await Look<string>("select role from team.membership where team_id = @team and person_id = @person", ("team", alpha.Team), ("person", former)));
    }

    /// <summary>
    /// Names stored before a name that could be read as an address or a link was refused, which
    /// nothing renames: the team's, the inviter's, and that of one of the team's people invited
    /// again. Each is left out of the mail with words in its place, and the invitation is still made
    /// and sent; the log says which were left out, and never the names or the address.
    /// </summary>
    [Fact]
    public async Task StoredNamesThatCouldBeLinksAreLeftOutAndTheInvitationGoes()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var former = Guid.CreateVersion7();
        await HandAsync(
            """
            update operator.team set name = 'Alpha www.example.com' where id = @alpha;
            update team.person set name = 'Ada a@example.org' where team_id = @alpha and id = @owner;
            insert into team.person (team_id, id, name) values (@alpha, @former, 'Fay https://example.net');
            """,
            ("alpha", alpha.Team),
            ("owner", alpha.Person),
            ("former", former)
        );
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);
        var mark = site.Log.Lines.Count;

        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "driver", "fay@example.com", person: former))).Status);

        var sent = Assert.Single(mail.Sent);
        Assert.StartsWith("Hello,\n\nA member of the team invites you to join a team on Inferno Racing\nas a driver.\n", sent.Text, StringComparison.Ordinal);
        Assert.Equal(MemberInvitationMail.Subject, sent.Subject);
        Assert.Contains(
            site.Log.Since(mark),
            line => line.Contains("is mailed without the team's name and the invited person's name and the inviter's name, stored before", StringComparison.Ordinal)
        );
        NoneLogged(site, mark, "www.example.com", "a@example.org", "https://example.net", "fay@example.com");
        Assert.Equal($"driver Fay https://example.net by {alpha.Person}, pending", await InvitationsToAsync(alpha.Team, "fay@example.com"));
    }

    /// <summary>
    /// An invitation this step makes to the address of an account that is a member of another team
    /// (#433, ruling 97) is opened as one an account has, and accepted with that account's own
    /// passkey: the account joins as the person and the role invited, and no account is made.
    /// </summary>
    [Fact]
    public async Task AnInvitationToAnotherTeamsAccountIsAcceptedWithItsOwnPasskey()
    {
        await World.DeployAsync(cluster, Cancel);
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);

        // Ada, alpha's owner, enrolled through the routes with the key's passkey.
        var key = new SoftAuthenticator();
        var token = InvitationLink.NewToken();
        TeamMaking.Made alpha;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            alpha = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam("Alpha Racing", "Ada Owner", "ada@example.com", InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var own = new InvitationLink(alpha.Team, token);
        var enrolling = await site.OpenAsync(own);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(own, enrolling.Ceremony, key.Register(enrolling.Options, SignInSite.Origin), World.Adult)).Status);
        var account = SoftAuthenticator.UserHandleOf(enrolling.Options);

        // Bravo's owner invites her address from the members page.
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var pass = await PlantedPassAsync(bravo.User, bravo.Team);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "engineer", "ada@example.com", name: "Ada Engineer"))).Status);
        var accounts = await Look<long>("select count(*) from account.user_account");

        var link = LinkOf(Assert.Single(mail.Sent));
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.True(opened.Json.GetProperty("hasAccount").GetBoolean());
        var accepted = await site.AcceptAsync(link, opened.Ceremony, key.Assert(opened.Options, SignInSite.Origin));
        Assert.Equal((HttpStatusCode.OK, bravo.Team), (accepted.Status, accepted.Json.GetProperty("team").GetGuid()));

        Assert.Equal(accounts, await Look<long>("select count(*) from account.user_account"));
        // The membership is the invitation's person, as its role.
        Assert.Equal(
            "engineer",
            await Look<string>(
                """
                select m.role from team.membership m
                join team.invitation i on i.team_id = m.team_id and i.person_id = m.person_id and i.role = m.role and i.accepted_at is not null
                where m.team_id = @team and m.user_id = @user
                """,
                ("team", bravo.Team),
                ("user", account)
            )
        );
        Assert.Equal(
            "alpha owner Ada Owner; bravo engineer Ada Engineer",
            await Look<string>(
                """
                select string_agg(format('%s %s %s', case when m.team_id = @alpha then 'alpha' else 'bravo' end, m.role, p.name), '; ' order by m.team_id <> @alpha)
                from team.membership m join team.person p on p.team_id = m.team_id and p.id = m.person_id
                where m.user_id = @user
                """,
                ("alpha", alpha.Team),
                ("user", account)
            )
        );
    }

    /// <summary>
    /// What is refused, with the one answer, writing and mailing nothing: a reader who is a driver
    /// or a viewer, or whose pass is the account's and not a team's; a request that names both a
    /// new person and one of the team's, or neither; a name that cannot be one; an address that is
    /// not plain; an admin scoped (ruling 103); and a request that names what is not the page's to
    /// say, a team or who invited.
    /// </summary>
    [Fact]
    public async Task WhatMayNotBeAskedIsRefusedAlike()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var viewer = await World.AddMemberAsync(cluster, alpha, "Val Viewer", "viewer", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);
        var fay = Guid.CreateVersion7();
        await HandAsync("insert into team.person (team_id, id, name) values (@team, @id, 'Fay Former')", ("team", alpha.Team), ("id", fay));

        JsonObject With(params (string Key, JsonNode? Value)[] changes)
        {
            var body = JsonNode.Parse(Body(pass, "driver", "dee@example.com", name: "Dee Driver"))!.AsObject();
            foreach (var (key, value) in changes)
            {
                body[key] = value;
            }

            return body;
        }

        string[] bodies =
        [
            Body(await PlantedPassAsync(driver.User, alpha.Team), "viewer", "dee@example.com", name: "Dee Driver"),
            Body(await PlantedPassAsync(viewer.User, alpha.Team), "viewer", "dee@example.com", name: "Dee Driver"),
            Body(await PlantedPassAsync(alpha.User, null), "viewer", "dee@example.com", name: "Dee Driver"),
            Body(pass, "driver", "dee@example.com", name: "Dee Driver", person: fay),
            Body(pass, "driver", "dee@example.com"),
            Body(pass, "driver", "dee@example.com", name: "Dee\nDriver"),
            Body(pass, "driver", "dee@example.com", name: " "),
            Body(pass, "driver", "dee@example.com", name: "see www.example.com/x"),
            Body(pass, "driver", "dee@example.com", name: "Dee dee@example.com"),
            Body(pass, "driver", "dee@example.com", name: new string('d', Invitations.NameLength + 1)),
            // An engineer who knows the id of one of the team's people, whom their page never offers.
            Body(await PlantedPassAsync(engineer.User, alpha.Team), "driver", "dee@example.com", person: fay),
            Body(pass, "driver", "Dee Driver <dee@example.com>", name: "Dee Driver"),
            With(("role", "admin"), ("scoped", true)).ToJsonString(),
            With(("scoped", "yes")).ToJsonString(),
            With(("team", alpha.Team.ToString())).ToJsonString(),
            With(("invitedBy", Guid.CreateVersion7().ToString())).ToJsonString(),
        ];
        foreach (var body in bodies)
        {
            var refused = await site.PostAsync(SignInApi.InviteMemberPath, body);
            Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (refused.Status, refused.Body, refused.NoStore));
        }

        Assert.Equal(1L, await Look<long>("select count(*) from team.invitation"));
        Assert.Equal("none", await AuditsAsync(alpha.Team));
        Assert.Empty(mail.Sent);
    }

    /// <summary>
    /// The counts of staging (#433, ruling 98), each answered with the one "not now", which says
    /// nothing of which count or of another team, and nothing written or mailed: the environment's
    /// day, which another team's invitations and make-team's fill; and an address's 24 hours, which
    /// another team's invitations to it fill, one of them revoked and keeping its address. Moved to
    /// the day before, the environment's invitations no longer count.
    /// </summary>
    [Fact]
    public async Task StagingsCountsAnswerNotNowAndNameNoTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var mail = new RecordingMail();
        await using var site = new SignInSite(cluster, mail: mail);
        var pass = await PlantedPassAsync(alpha.User, alpha.Team);
        // Two made by make-team, and four of bravo's: six, staging's day.
        for (var i = 0; i < MailDay.Staging.Invitations - 2; i++)
        {
            await PlantedInvitationAsync(bravo.Team, $"bravo{i}@example.com", "viewer", bravo.Person);
        }

        var mark = site.Log.Lines.Count;
        var day = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "viewer", "dee@example.com", name: "Dee Driver"));
        Assert.Equal((HttpStatusCode.TooManyRequests, NotNowBody, true), (day.Status, day.Body, day.NoStore));
        Assert.Equal(["Warning: An invitation was not made now: this environment has made 6 invitations and break-glass notices in the UTC day."], site.Log.Since(mark).Where(line => line.StartsWith("Warning", StringComparison.Ordinal)));

        await HandAsync("update team.invitation set created_at = created_at - interval '25 hours'");
        var twice = await PlantedInvitationAsync(bravo.Team, "dee@example.com", "viewer", bravo.Person, "23 hours");
        await HandAsync("update team.invitation set revoked_at = now() where id = @id", ("id", twice));
        await PlantedInvitationAsync(bravo.Team, "dee@example.com", "viewer", bravo.Person, "1 hour");
        await PlantedInvitationAsync(bravo.Team, "dee@example.com", "viewer", bravo.Person);
        mark = site.Log.Lines.Count;
        var address = await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "viewer", "dee@example.com", name: "Dee Driver"));
        Assert.Equal((HttpStatusCode.TooManyRequests, NotNowBody, true), (address.Status, address.Body, address.NoStore));
        Assert.Equal(["Warning: An invitation was not made now: the address has been invited 3 times in its window."], site.Log.Since(mark).Where(line => line.StartsWith("Warning", StringComparison.Ordinal)));
        NoneLogged(site, 0, "dee@example.com", bravo.Team.ToString());
        Assert.Empty(mail.Sent);
        Assert.Equal(0L, await Look<long>("select count(*) from team.invitation where team_id = @team and role <> 'owner'", ("team", alpha.Team)));

        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.InviteMemberPath, Body(pass, "viewer", "eve@example.com", name: "Eve"))).Status);
    }
}
