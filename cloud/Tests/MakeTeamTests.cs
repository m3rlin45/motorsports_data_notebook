using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

// make-team (#434 B9), the operator's first command, as its job runs it: the sign-in service's login with a
// command's one connection, told its environment, mailing through a recording sender. What it leaves in the
// database, the message it mails, every way it is refused or fails with nothing written, and what it prints in
// each: never the address, and never the link or its token, which every run here is held to (`HoldsNoLink`).
[Collection(DatabaseCollection.Name)]
public sealed class MakeTeamTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    private readonly List<byte[]> tokens = [];

    private Task<(int Code, string Said)> Run(Deployment? deployment, params string[] arguments) => Run(new RecordingMail(), deployment, arguments, Cancel);

    private async Task<(int Code, string Said)> Run(IMailSender? mail, Deployment? deployment, string[] arguments, CancellationToken cancel, bool isTest = false)
    {
        await using var output = new StringWriter();
        var code = await MakeTeamCommand.RunAsync(arguments, deployment, Open, mail, output, TimeProvider.System, NewToken, cancel, isTest);
        var said = output.ToString().ReplaceLineEndings("\n");
        HoldsNoLink(said);
        return (code, said);
    }

    private MainDatabase? Open() => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command);

    private byte[] NewToken()
    {
        var token = InvitationLink.NewToken();
        tokens.Add(token);
        return token;
    }

    private void HoldsNoLink(string said)
    {
        Assert.DoesNotContain($"{InvitationLink.Path}#", said, StringComparison.Ordinal);
        foreach (var token in tokens)
        {
            foreach (var form in new[] { Base64Url.EncodeToString(token), Convert.ToBase64String(token), Convert.ToHexString(token) })
            {
                Assert.DoesNotContain(form, said, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private static (string Link, InvitationLink Read) LinkIn(OutgoingMail mail, Deployment here)
    {
        var link = Assert.Single(mail.Text.Split('\n'), line => line.StartsWith($"{here.WebOrigin}{InvitationLink.Path}#", StringComparison.Ordinal));
        return (link, Assert.IsType<InvitationLink>(InvitationLink.FromFragment(link[(link.IndexOf('#', StringComparison.Ordinal) + 1)..])));
    }

    private const string Mailed = "make-team: mailed the owner's invitation to the owner's address; the mail service's id of the message: " + RecordingMail.Id + ".";

    private async Task<string> Rows()
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select format('registry %s, anchors %s, people %s, invitations %s, audit rows %s',
                (select count(*) from operator.team), (select count(*) from team.team), (select count(*) from team.person),
                (select count(*) from team.invitation), (select count(*) from team.audit_outbox))
            """,
            Cancel
        );
    }

    private const string Nothing = "registry 0, anchors 0, people 0, invitations 0, audit rows 0";

    [Fact]
    public async Task ItMakesTheTeamItsOwnerAndTheInvitationAndMailsTheLink()
    {
        await World.DeployAsync(cluster, Cancel);
        var mail = new RecordingMail();

        var (code, said) = await Run(mail, Deployment.Staging, ["Alpha Racing, Inc.", "Ada Owner", "Ada@Example.COM"], Cancel);

        Assert.Equal(0, code);
        Assert.DoesNotContain(Address, said, StringComparison.OrdinalIgnoreCase);
        var lines = said.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("make-team: made team ", lines[0]);
        Assert.Equal(Mailed, lines[1]);
        Assert.StartsWith(MakeTeamCommand.Mailed, lines[1]);

        var (_, link) = LinkIn(Assert.Single(mail.Sent), Deployment.Staging);
        Assert.Equal(Convert.ToHexString(Assert.Single(tokens)), Convert.ToHexString(link.Token));
        Assert.Equal(256, link.Token.Length * 8);
        Assert.Contains($"made team {link.Team} (\"Alpha Racing, Inc.\")", lines[0]);

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            $"Alpha Racing, Inc. active, anchor {link.Team}",
            await look.ScalarAsync<string>(
                "select format('%s %s, anchor %s', o.name, o.status, t.team_id) from operator.team o join team.team t on t.team_id = o.id",
                Cancel
            )
        );
        var person = await look.ScalarAsync<Guid>(
            "select id from team.person where team_id = @team and name = 'Ada Owner' and removed_at is null",
            Cancel,
            ("team", link.Team)
        );
        Assert.Contains($"its owner's person {person} (\"Ada Owner\")", lines[0]);
        Assert.Equal(
            $"{Address} owner {person} pending, 7 days",
            await look.ScalarAsync<string>(
                """
                select format('%s %s %s %s, %s days', email, role, person_id, case when accepted_at is null then 'pending' end,
                    round(extract(epoch from expires_at - created_at) / 86400))
                from team.invitation where team_id = @team and token_hash = @hash
                """,
                Cancel,
                ("team", link.Team),
                ("hash", SHA256.HashData(link.Token))
            )
        );
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>("select count(*) from team.invitation where token_hash = @token", Cancel, ("token", link.Token))
        );

        var invitation = await look.ScalarAsync<Guid>("select id from team.invitation where team_id = @team", Cancel, ("team", link.Team));
        Assert.Contains($"the owner's invitation {invitation}", lines[0]);
        Assert.Equal(
            $"operator | - | team made | team {link.Team} | owner's person {person}, invited by invitation {invitation}",
            await look.ScalarAsync<string>(
                """
                select concat_ws(' | ', actor_kind, coalesce(actor_id::text, '-'), action, target_kind || ' ' || target_id, detail)
                from team.audit_outbox where team_id = @team
                """,
                Cancel,
                ("team", link.Team)
            )
        );
        Assert.Equal("registry 1, anchors 1, people 1, invitations 1, audit rows 1", await Rows());
    }

    [Theory]
    [InlineData("staging")]
    [InlineData("production")]
    public async Task EachEnvironmentMailsFromItsSenderALinkOnItsSignInHost(string environment)
    {
        await World.DeployAsync(cluster, Cancel);
        var here = Deployment.From(name => name == Deployment.Variable ? environment : null)!;
        var mail = new RecordingMail();

        var (code, said) = await Run(mail, here, ["Alpha", "Ada Owner", Address], Cancel);

        Assert.Equal(0, code);
        Assert.Equal(Mailed, said.TrimEnd('\n').Split('\n')[^1]);
        var sent = Assert.Single(mail.Sent);
        Assert.Equal((here.SenderName, here.SenderAddress), (sent.SenderName, sent.SenderAddress));
        var (_, link) = LinkIn(sent, here);
        Assert.Equal(Convert.ToHexString(Assert.Single(tokens)), Convert.ToHexString(link.Token));
    }

#if DEBUG
    /// <summary>
    /// A run at a desk (a Debug build's only) mails through the desk, which prints the message with
    /// its link for the sign-in host on localhost, as a desk has no mail service; the command's own
    /// lines hold no link, and no id, the desk having none.
    /// </summary>
    [Fact]
    public async Task InALocalRunTheDeskPrintsTheMessageWithItsLink()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var printed = new StringWriter();

        var (code, said) = await Run(new DeskMail(printed), Deployment.Local, ["Alpha Racing", "Ada Owner", Address], Cancel);

        Assert.Equal(0, code);
        Assert.Equal($"{MakeTeamCommand.Mailed}.", said.TrimEnd('\n').Split('\n')[^1]);
        var message = printed.ToString().ReplaceLineEndings("\n");
        Assert.StartsWith($"{DeskMail.Printed}\n", message);
        var link = Assert.Single(message.Split('\n'), line => line.StartsWith("http://localhost:8080/invited#", StringComparison.Ordinal));
        var read = Assert.IsType<InvitationLink>(InvitationLink.FromFragment(link[(link.IndexOf('#', StringComparison.Ordinal) + 1)..]));
        Assert.Equal(Convert.ToHexString(Assert.Single(tokens)), Convert.ToHexString(read.Token));
        Assert.Equal("registry 1, anchors 1, people 1, invitations 1, audit rows 1", await Rows());
    }
#endif

    [Fact]
    public async Task LongNamesAndAddressesAreRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var longest = $"{new string('a', 64)}@{new string('b', 63)}.{new string('c', 63)}.{new string('d', 61)}";
        Assert.Equal(MakeTeamCommand.AddressLength, longest.Length);

        Assert.Equal(1, (await Run(Deployment.Staging, new string('t', MakeTeamCommand.NameLength + 1), "Ada", Address)).Code);
        Assert.Equal(1, (await Run(Deployment.Staging, "Alpha", new string('o', MakeTeamCommand.NameLength + 1), Address)).Code);
        Assert.Equal(1, (await Run(Deployment.Staging, "Alpha", "Ada", $"{new string('a', 65)}@example.com")).Code);
        Assert.Equal(1, (await Run(Deployment.Staging, "Alpha", "Ada", longest + "d")).Code);
        Assert.Equal(Nothing, await Rows());

        Assert.Equal(0, (await Run(Deployment.Staging, new string('t', MakeTeamCommand.NameLength), new string('o', MakeTeamCommand.NameLength), longest)).Code);
    }

    [Fact]
    public async Task AnAddressThatAnAccountOrAnotherInvitationHoldsIsInvitedAllTheSame()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);

        var mail = new RecordingMail();
        var (code, _) = await Run(mail, Deployment.Staging, ["Bravo", "Bo Owner", "Owner@Alpha.Example"], Cancel);
        Assert.Equal(0, code);
        Assert.Equal("owner@alpha.example", (await DecodedMail.PostedAsync(Assert.Single(mail.Sent))).To);

        Assert.Equal(0, (await Run(Deployment.Staging, "Charlie", "Cy Owner", Address)).Code);
        Assert.Equal(0, (await Run(Deployment.Staging, "Delta", "Di Owner", "ADA@example.com")).Code);

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "owner@alpha.example 1 pending, ada@example.com 2 pending",
            await look.ScalarAsync<string>(
                """
                select format('owner@alpha.example %s pending, %s %s pending',
                    count(*) filter (where accepted_at is null and email = 'owner@alpha.example'),
                    @email, count(*) filter (where accepted_at is null and email = @email))
                from team.invitation where team_id <> @alpha
                """,
                Cancel,
                ("email", Address),
                ("alpha", alpha.Team)
            )
        );
    }

    [Fact]
    public async Task AtTheCountsNothingIsMadeOrMailed()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var hand = cluster.AsSuperuser();
        async Task PlantAsync(string address, string made, bool revoked = false) =>
            await hand.RunAsync(
                """
                insert into team.invitation (team_id, email, role, invited_by, token_hash, expires_at, created_at, revoked_at)
                values (@team, @email, 'viewer', @by, @hash, now() + interval '7 days', now() - cast(@made as interval), case when @revoked then now() end)
                """,
                Cancel,
                ("team", alpha.Team),
                ("email", address),
                ("by", alpha.Person),
                ("hash", World.MadeUp()),
                ("made", made),
                ("revoked", revoked)
            );
        for (var i = 1; i < MailDay.Staging.Invitations - 2; i++)
        {
            await PlantAsync($"other{i}@example.com", "0 hours");
        }

        for (var i = 0; i < 2; i++)
        {
            await hand.RunAsync(
                "insert into account.user_security_event (user_id, kind, detail) values (@user, 'told of a break-glass', 'planted')",
                Cancel,
                ("user", alpha.User)
            );
        }

        var before = await Rows();
        var mail = new RecordingMail();
        var day = await Run(mail, Deployment.Staging, ["Bravo", "Bo Owner", Address], Cancel);
        Assert.Equal(1, day.Code);
        Assert.StartsWith("make-team: refused: this environment has made 6 invitations and break-glass notices in the UTC day, the most it mails. Nothing is made", day.Said, StringComparison.Ordinal);
        Assert.Equal(before, await Rows());

        await hand.RunAsync("update team.invitation set created_at = created_at - interval '25 hours'", Cancel);
        await hand.RunAsync("update account.user_security_event set at = at - interval '25 hours' where detail = 'planted'", Cancel);
        await PlantAsync(Address, "23 hours", revoked: true);
        await PlantAsync(Address, "1 hour", revoked: true);
        await PlantAsync(Address, "0 hours", revoked: true);
        var counted = await Rows();
        var window = await Run(mail, Deployment.Staging, ["Bravo", "Bo Owner", Address], Cancel);
        Assert.Equal(1, window.Code);
        Assert.StartsWith("make-team: refused: the owner's address has been sent 3 invitations within 24 hours. Nothing is made.", window.Said, StringComparison.Ordinal);
        Assert.DoesNotContain(Address, day.Said + window.Said, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(mail.Sent);
        Assert.Equal(counted, await Rows());
        Assert.NotEqual(before, counted);

        await hand.RunAsync("update team.invitation set created_at = created_at - interval '25 hours' where email = @email", Cancel, ("email", Address));
        Assert.Equal(0, (await Run(mail, Deployment.Staging, ["Bravo", "Bo Owner", Address], Cancel)).Code);
        Assert.Single(mail.Sent);
    }

    // A test team's invitation (#976) is held and not mailed, so it leaves the day's to the others; the address's
    // window is held to it as to any.
    [Fact]
    public async Task TestTeamsInvitationsAreHeldAndLeaveTheDaysAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        var mail = new RecordingMail();
        for (var each = 0; each <= MailDay.Staging.Invitations; each++)
        {
            var (code, said) = await Run(mail, Deployment.Staging, ["Tango", "Tess Owner", $"tess{each}@inferno.invalid"], Cancel, isTest: true);
            Assert.Equal(0, code);
            Assert.DoesNotContain("@inferno.invalid", said, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith($"\n{MakeTeamCommand.Held}.\n", said, StringComparison.Ordinal);
        }

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            MailDay.Staging.Invitations + 1L,
            await look.ScalarAsync<long>(
                """
                select count(*) from operator.held_mail h
                join team.invitation i on i.email = h.address
                join operator.team t on t.id = i.team_id and t.is_test
                where h.kind = 'invitation' and h.link like '%/invited#' || t.id || '.%'
                """,
                Cancel
            )
        );
        Assert.Empty(mail.Sent);
        Assert.Equal(0, (await Run(mail, Deployment.Staging, ["Alpha", "Ada Owner", Address], Cancel)).Code);
        Assert.Single(mail.Sent);

        for (var each = 1; each < Invitations.PerAddress; each++)
        {
            Assert.Equal(0, (await Run(mail, Deployment.Staging, ["Tango", "Tess Owner", "tess0@inferno.invalid"], Cancel, isTest: true)).Code);
        }

        var window = await Run(mail, Deployment.Staging, ["Tango", "Tess Owner", "tess0@inferno.invalid"], Cancel, isTest: true);
        Assert.Equal(1, window.Code);
        Assert.StartsWith("make-team: refused: the owner's address has been sent 3 invitations within 24 hours. Nothing is made.", window.Said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATestTeamWhoseInvitationCannotBeHeldIsNotMade()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("revoke insert (link) on operator.held_mail from signin_role", Cancel);
        }

        var mail = new RecordingMail();
        var (code, said) = await Run(mail, Deployment.Staging, ["Tango", "Tess Owner", "tess@inferno.invalid"], Cancel, isTest: true);

        Assert.Equal((1, "make-team: failed: the database refused (42501 permission denied for table held_mail).\n"), (code, said));
        Assert.Empty(mail.Sent);
        Assert.Equal(Nothing, await Rows());
    }

    [Theory]
    [InlineData("revoke insert on operator.team from signin_role")]
    [InlineData("revoke insert on team.team from signin_role")]
    [InlineData("revoke insert on team.person from signin_role")]
    [InlineData("revoke insert on team.invitation from signin_role")]
    [InlineData("revoke insert on team.audit_outbox from signin_role")]
    public async Task WhicheverStatementFailsNothingIsLeft(string planted)
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(planted, Cancel);
        }

        var (code, said) = await Run(Deployment.Staging, "Alpha", "Ada Owner", Address);

        Assert.Equal(1, code);
        Assert.StartsWith("make-team: failed: the database refused (42501 permission denied for table ", said);
        Assert.DoesNotContain(Address, said, StringComparison.Ordinal);
        Assert.Single(tokens);
        Assert.Equal(Nothing, await Rows());
    }

    [Fact]
    public async Task TheInvitationIsMailedBeforeTheTeamIsCommitted()
    {
        await World.DeployAsync(cluster, Cancel);
        string? seen = null;
        var mail = new RecordingMail { Sending = async () => seen = await Rows() };

        var (code, said) = await Run(mail, Deployment.Staging, ["東京レーシング", "Ada Owner", "Ada@Example.COM"], Cancel);

        Assert.Equal(0, code);
        Assert.Equal(Nothing, seen);
        Assert.Equal("registry 1, anchors 1, people 1, invitations 1, audit rows 1", await Rows());
        Assert.DoesNotContain(Address, said, StringComparison.OrdinalIgnoreCase);
        var lines = said.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("make-team: made team ", lines[0]);
        Assert.Equal(Mailed, lines[1]);

        var sent = Assert.Single(mail.Sent);
        Assert.Equal(Address, sent.Recipient);
        var (link, opened) = LinkIn(sent, Deployment.Staging);
        var read = await DecodedMail.PostedAsync(sent);
        Assert.Equal(Address, read.To);
        Assert.Equal(("Inferno Racing (staging)", Deployment.Staging.SenderAddress), (read.FromName, read.FromAddress));
        Assert.Contains("the team \"東京レーシング\" on Inferno Racing", read.Text);
        Assert.StartsWith("Hello Ada Owner,", read.Text);
        Assert.Contains($"\n{link}\n", read.Text);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            1L,
            await look.ScalarAsync<long>(
                "select count(*) from team.invitation where team_id = @team and token_hash = @hash and email = @email",
                Cancel,
                ("team", opened.Team),
                ("hash", SHA256.HashData(opened.Token)),
                ("email", Address)
            )
        );
    }

    [Fact]
    public async Task TheLongestArgumentsTakenAreMailed()
    {
        await World.DeployAsync(cluster, Cancel);
        var mail = new RecordingMail();
        var team = new string('t', MakeTeamCommand.NameLength);
        var owner = new string('o', MakeTeamCommand.NameLength);

        var (code, _) = await Run(mail, Deployment.Staging, [team, owner, MailTests.Longest], Cancel);

        Assert.Equal(0, code);
        var read = await DecodedMail.PostedAsync(Assert.Single(mail.Sent));
        Assert.Equal(MailTests.Longest, read.To);
        Assert.StartsWith($"Hello {owner},\n", read.Text);
        Assert.Contains($"\"{team}\"", read.Text);
    }

    [Fact]
    public async Task AFailedSendRollsTheTeamBack()
    {
        await World.DeployAsync(cluster, Cancel);
        var mail = new RecordingMail { Fails = new MailFailed(MailStep.Key, 403, "PERMISSION_DENIED", "Secret Manager answered 403 PERMISSION_DENIED") };

        var (code, said) = await Run(mail, Deployment.Staging, ["Alpha", "Ada Owner", Address], Cancel);

        Assert.Equal(1, code);
        Assert.Equal(
            "make-team: failed: the owner's invitation was not mailed (mail: the mail key could not be read: Secret Manager answered 403 PERMISSION_DENIED). Nothing is made.\n",
            said
        );
        Assert.Equal(Nothing, await Rows());
        Assert.Empty(mail.Sent);
        Assert.Single(tokens);
    }

    [Theory]
    [InlineData(null, "Resend did not answer within 10 s")]
    [InlineData(503, "Resend answered 503 with no error code")]
    [InlineData(200, "Resend answered 200 with what is not the answer it documents")]
    public async Task ASendWhoseEndIsNotKnownSaysTheLinkMayArriveDead(int? status, string detail)
    {
        await World.DeployAsync(cluster, Cancel);
        var mail = new RecordingMail { Fails = new MailFailed(MailStep.Send, status, null, detail) };

        var (code, said) = await Run(mail, Deployment.Staging, ["Alpha", "Ada Owner", Address], Cancel);

        Assert.Equal(1, code);
        Assert.Equal(
            $"make-team: failed: whether the owner's invitation was mailed is not known (mail: the message cannot be said to be sent: {detail}). "
                + "Nothing is made, and if the message arrives, its link opens nothing.\n",
            said
        );
        Assert.Single(tokens);
        Assert.Equal(Nothing, await Rows());
    }

    [Fact]
    public async Task ACommitThatFailsAfterTheSendIsReportedAsADeadLink()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                create function public.refuse_commit() returns trigger language plpgsql as $$
                begin raise exception 'planted: the commit fails'; end $$;
                create constraint trigger refuse_commit after insert on team.team
                    deferrable initially deferred for each row execute function public.refuse_commit();
                """,
                Cancel
            );
        }

        var mail = new RecordingMail();

        var (code, said) = await Run(mail, Deployment.Staging, ["Alpha", "Ada Owner", Address], Cancel);

        Assert.Equal(1, code);
        Assert.Equal(Convert.ToHexString(Assert.Single(tokens)), Convert.ToHexString(LinkIn(Assert.Single(mail.Sent), Deployment.Staging).Read.Token));
        Assert.Equal(
            $"make-team: failed after the owner's invitation was mailed (the mail service's id of the message: {RecordingMail.Id}): the database refused "
                + "(P0001 planted: the commit fails). Nothing is made, and the link the owner was mailed opens nothing; it cannot be sent again, since only "
                + "its token's hash was kept. Run make-team again.\n",
            said
        );
        Assert.DoesNotContain(Address, said, StringComparison.Ordinal);
        Assert.Equal(Nothing, await Rows());
    }

    [Fact]
    public async Task ARunCancelledAfterTheSendIsReportedAsADeadLink()
    {
        await World.DeployAsync(cluster, Cancel);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var mail = new RecordingMail { Sending = () => stop.CancelAsync() };
        await using var output = new StringWriter();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MakeTeamCommand.RunAsync(["Alpha", "Ada Owner", Address], Deployment.Staging, Open, mail, output, TimeProvider.System, NewToken, stop.Token)
        );

        Assert.Equal(Convert.ToHexString(Assert.Single(tokens)), Convert.ToHexString(LinkIn(Assert.Single(mail.Sent), Deployment.Staging).Read.Token));
        var said = output.ToString().ReplaceLineEndings("\n");
        HoldsNoLink(said);
        Assert.Equal(
            $"make-team: cancelled after the owner's invitation was mailed (the mail service's id of the message: {RecordingMail.Id}). Nothing is made, "
                + "and the link the owner was mailed opens nothing; it cannot be sent again, since only its token's hash was kept. Run make-team again.\n",
            said
        );
        Assert.Equal(Nothing, await Rows());
    }

    [Fact]
    public async Task ThroughResendTheIdIsPrintedAndARefusalIsTheFailuresText()
    {
        await World.DeployAsync(cluster, Cancel);
        var resend = new PlantedResend();
        using var mail = new ResendMail(resend, PlantedResend.Secret, ResendMail.Timeout, resend.Clock);

        var (code, said) = await Run(mail, Deployment.Staging, ["Alpha", "Ada Owner", Address], Cancel);

        Assert.Equal(0, code);
        Assert.Equal(
            $"{MakeTeamCommand.Mailed}; the mail service's id of the message: 49a3999c-0ce1-4ea6-ab68-afcd6dc2e701.",
            said.TrimEnd('\n').Split('\n')[^1]
        );
        var posted = DecodedMail.Of(Assert.Single(resend.Requests, request => request.Address == ResendMail.Emails).Body);
        Assert.Contains($"{Base64Url.EncodeToString(Assert.Single(tokens))}\n", posted.Text);

        resend.KeyDomain = "example.org";
        (code, said) = await Run(mail, Deployment.Staging, ["Bravo", "Bo Owner", "bo@example.com"], Cancel);

        Assert.Equal(
            (
                1,
                "make-team: failed: the owner's invitation was not mailed (mail: the message cannot be said to be sent: Resend answered 403, "
                    + "refusing the key for the sender's domain). Nothing is made.\n"
            ),
            (code, said)
        );
        Assert.Equal(2, tokens.Count);
        Assert.Equal("registry 1, anchors 1, people 1, invitations 1, audit rows 1", await Rows());
    }

    [Fact]
    public void TheProgramRunsTheCommandByItsName()
    {
        // The tests' environment names none, so the command refuses before anything.
        Assert.Null(Deployment.FromEnvironment());
        Assert.Equal(2, SignInService.Main(["make-team"]));
        Assert.Equal(1, SignInService.Main(["make-team", "Alpha", "Ada Owner", Address]));
    }

    [Fact]
    public void TheDataLayerTakesTheSignInServicesRole() => Assert.Equal(Roles.SignIn, SignInDatabase.Role);

    [Fact]
    public void ALinkCarriesItsTeamAndItsTokenAndNothingElseReadsAsOne()
    {
        var link = new InvitationLink(Guid.CreateVersion7(), InvitationLink.NewToken());

        Assert.Matches("^https://app\\.example\\.test/invited#[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\\.[A-Za-z0-9_-]{43}$", link.At("https://app.example.test"));
        var read = Assert.IsType<InvitationLink>(InvitationLink.FromFragment(link.Fragment));
        Assert.Equal((link.Team, Convert.ToHexString(link.Token)), (read.Team, Convert.ToHexString(read.Token)));
        Assert.Equal(SHA256.HashData(link.Token), link.Hash);
        Assert.NotEqual(Convert.ToHexString(link.Token), Convert.ToHexString(InvitationLink.NewToken()));

        var token = link.Fragment[37..];
        foreach (
            var fragment in new[]
            {
                "",
                link.Team.ToString("D"),
                $"{link.Team:N}.{token}",
                $"{link.Team:D}{token}",
                $"{link.Team:D}.{token[..42]}",
                $"{link.Team:D}.{token}A",
                $"{link.Team:D}.{token}=",
                $"{link.Team:D}.{token[..42]}+",
                $"{link.Team:D}.{token[..42]}/",
                $"{link.Team:D}.{token[..42]} ",
            }
        )
        {
            Assert.Null(InvitationLink.FromFragment(fragment));
        }
    }

    [Fact]
    public void AStatementIsMadeOnlyFromAConstant()
    {
        var type = typeof(Statement<None, None>);
        Assert.All(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), constructor => Assert.True(constructor.IsPrivate));
        var factory = Assert.Single(type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        Assert.Equal("Of", factory.Name);
        Assert.NotNull(Assert.Single(factory.GetParameters()).GetCustomAttribute<ConstantExpectedAttribute>());
    }
}

public sealed class MakeTeamValidationTests
{
    private const string Address = "ada@example.com";

    private static async Task<(int Code, string Said)> RunAsync(string[] arguments, Deployment? deployment, bool sender = true, bool isTest = false)
    {
        var mail = new RecordingMail();
        using var output = new StringWriter();
        var code = await MakeTeamCommand.RunAsync(
            arguments,
            deployment,
            () => throw new InvalidOperationException("make-team opened its database before rejecting the input."),
            sender ? mail : null,
            output,
            TimeProvider.System,
            () => throw new InvalidOperationException("make-team made a token before rejecting the input."),
            TestContext.Current.CancellationToken,
            isTest
        );

        var said = output.ToString().ReplaceLineEndings("\n");
        Assert.DoesNotContain(Address, said, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain($"{InvitationLink.Path}#", said, StringComparison.Ordinal);
        Assert.Empty(mail.Sent);
        return (code, said);
    }

    public static readonly TheoryData<string?, bool, string> NotWhatItNeeds = new()
    {
        { null, true, "make-team: refused: this environment is not named (INFERNO_ENVIRONMENT), so the owner's invitation cannot be mailed. Nothing is made.\n" },
        { null, false, "make-team: refused: this environment is not named (INFERNO_ENVIRONMENT), so the owner's invitation cannot be mailed. Nothing is made.\n" },
        { "staging", false, "make-team: refused: this environment keeps no mail key (MAIL_KEY_SECRET), so the owner's invitation cannot be mailed. Nothing is made.\n" },
        { "production", false, "make-team: refused: this environment keeps no mail key (MAIL_KEY_SECRET), so the owner's invitation cannot be mailed. Nothing is made.\n" },
    };

    [Theory]
    [MemberData(nameof(NotWhatItNeeds))]
    public async Task WithoutAnEnvironmentOrAMailKeyItRefusesBeforeTheDatabase(string? environment, bool sender, string refused)
    {
        var deployment = Deployment.From(name => name == Deployment.Variable ? environment : null);

        var (code, said) = await RunAsync(["Alpha", "Ada Owner", Address], deployment, sender);

        Assert.Equal((1, refused), (code, said));
    }

    [Theory]
    [InlineData("", "Ada Owner", Address, "the team's name is empty")]
    [InlineData("   ", "Ada Owner", Address, "the team's name is empty")]
    [InlineData(" Alpha", "Ada Owner", Address, "the team's name begins or ends with a space")]
    [InlineData("Alpha\nBeta", "Ada Owner", Address, "the team's name holds a control character")]
    [InlineData("Alpha", "", Address, "the owner's name is empty")]
    [InlineData("Alpha", "Ada\u0000", Address, "the owner's name holds a control character")]
    [InlineData("Alpha\u2028Beta", "Ada Owner", Address, "the team's name holds a control character or a line break")]
    [InlineData("Alpha", "Ada\u2029Owner", Address, "the owner's name holds a control character or a line break")]
    [InlineData("Alpha\u202Eateb", "Ada Owner", Address, "the team's name holds a character that turns the direction of the text")]
    [InlineData("Alpha", "Ada\u2066Owner", Address, "the owner's name holds a character that turns the direction of the text")]
    [InlineData("Alpha", "Ada Owner", "ada!x@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@-example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", ".ada@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@example", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@exa mple.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@example..com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", " ada@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "adé@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "Ada Owner <ada@example.com>", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "Ada@Inferno.Invalid", "the owner's address is under inferno.invalid, which is for test teams")]
    public async Task ArgumentsThatAreNotPlainAreRefusedBeforeTheDatabase(string team, string owner, string address, string why)
    {
        var (code, said) = await RunAsync([team, owner, address], Deployment.Staging);

        Assert.Equal(1, code);
        Assert.StartsWith($"make-team: refused: {why}", said);
        Assert.EndsWith(". Nothing is made.\n", said);
        Assert.DoesNotContain(address, said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATestTeamIsRefusedAnywhereButOnStagingAndForAnyOtherAddress()
    {
        string[] arguments = ["Tango", "Tess Owner", "tess@inferno.invalid"];
        var elsewhere = (1, "make-team: refused: a test team is made on staging alone. Nothing is made.\n");
        Assert.Equal(elsewhere, await RunAsync(arguments, Deployment.Production, isTest: true));
#if DEBUG
        Assert.Equal(elsewhere, await RunAsync(arguments, Deployment.Local, isTest: true));
#endif
        Assert.Equal(1, (await RunAsync(arguments, null, isTest: true)).Code);
        Assert.Equal(
            (1, "make-team: refused: the owner's address is not under inferno.invalid, as a test team's is. Nothing is made.\n"),
            await RunAsync(["Tango", "Tess Owner", Address], Deployment.Staging, isTest: true)
        );
    }

    public static readonly TheoryData<string[]> NotThree = new([], ["Alpha", "Ada Owner"], ["Alpha", "Ada Owner", Address, "more"]);

    [Theory]
    [MemberData(nameof(NotThree))]
    public async Task WrongArgumentCountPrintsUsageBeforeTheDatabase(string[] arguments)
    {
        var (code, said) = await RunAsync(arguments, Deployment.Staging);

        Assert.Equal((2, "usage: make-team TEAM OWNER-NAME ADDRESS\n"), (code, said));
    }
}
