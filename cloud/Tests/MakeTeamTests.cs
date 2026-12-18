using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// make-team (#434 B9), the operator's first command, as its job runs it: the sign-in service's
/// login with a command's one connection, told its environment, mailing through a recording
/// sender. What it leaves in the database, the message it mails, every way it is refused or fails
/// with nothing written, and what it prints in each: never the address, and never the link or its
/// token, which every run here is held to (<see cref="HoldsNoLink"/>).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MakeTeamTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    /// <summary>The tokens the command was given in this test, the planted ones: no output holds any of them.</summary>
    private readonly List<byte[]> tokens = [];

    /// <summary>The command, as its job runs it, mailing through a recording sender, with what it printed.</summary>
    private Task<(int Code, string Said)> Run(Deployment? deployment, params string[] arguments) => Run(new RecordingMail(), deployment, arguments, Cancel);

    /// <summary>The command, as its job runs it, mailing with <paramref name="mail"/>, with what it printed, which holds no link and no token.</summary>
    private async Task<(int Code, string Said)> Run(IMailSender? mail, Deployment? deployment, string[] arguments, CancellationToken cancel)
    {
        await using var output = new StringWriter();
        var code = await MakeTeamCommand.RunAsync(arguments, deployment, Open, mail, output, TimeProvider.System, NewToken, cancel);
        var said = output.ToString().ReplaceLineEndings("\n");
        HoldsNoLink(said);
        return (code, said);
    }

    /// <summary>The database as the job opens it: the sign-in service's login, a command's one connection.</summary>
    private MainDatabase? Open() => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command);

    /// <summary>A token as the command makes one, kept to be looked for in what it prints.</summary>
    private byte[] NewToken()
    {
        var token = InvitationLink.NewToken();
        tokens.Add(token);
        return token;
    }

    /// <summary>
    /// What the command printed holds no invitation's link and no token it was given in this test,
    /// in any form a token is written in (base64url as a link has it, base64, hex).
    /// </summary>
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

    /// <summary>The invitation's link in a message the command mailed, read from its text: the one line on the web app.</summary>
    private static (string Link, InvitationLink Read) LinkIn(OutgoingMail mail, Deployment here)
    {
        var link = Assert.Single(mail.Text.Split('\n'), line => line.StartsWith($"{here.WebOrigin}{InvitationLink.Path}#", StringComparison.Ordinal));
        return (link, Assert.IsType<InvitationLink>(InvitationLink.FromFragment(link[(link.IndexOf('#', StringComparison.Ordinal) + 1)..])));
    }

    /// <summary>The last line of a run that made the team, with the recording sender's id.</summary>
    private const string Mailed = "make-team: mailed the owner's invitation to the owner's address; the mail service's id of the message: " + RecordingMail.Id + ".";

    /// <summary>How many rows make-team writes there are, in each table it writes.</summary>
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

    /// <summary>
    /// The team, its owner's person and the owner's invitation made, and the invitation mailed with
    /// the link: the token the command was given, which the database keeps the hash of and never
    /// the token. It prints what it made and that it mailed, with the mail service's id of the
    /// message, and neither the address nor the link.
    /// </summary>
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

        // The link mailed carries the team and the token the command was given, of 256 bits.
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

        // The team's audit row for it, the operator's, which names no address.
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

    /// <summary>
    /// Any environment that mails is one the command runs in: production as staging, each mailing
    /// from its own sender a link on its own sign-in host. (Production's job does not exist until
    /// production's switch is on, and its script refuses it before Google is asked.)
    /// </summary>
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

    public static readonly TheoryData<string?, bool, string> NotWhatItNeeds = new()
    {
        { null, true, "make-team: refused: this environment is not named (INFERNO_ENVIRONMENT), so the owner's invitation cannot be mailed. Nothing is made.\n" },
        { null, false, "make-team: refused: this environment is not named (INFERNO_ENVIRONMENT), so the owner's invitation cannot be mailed. Nothing is made.\n" },
        { "staging", false, "make-team: refused: this environment keeps no mail key (MAIL_KEY_SECRET), so the owner's invitation cannot be mailed. Nothing is made.\n" },
        { "production", false, "make-team: refused: this environment keeps no mail key (MAIL_KEY_SECRET), so the owner's invitation cannot be mailed. Nothing is made.\n" },
    };

    /// <summary>
    /// What an environment that mails has: its name, then its mail key (no sender is made without
    /// it, <see cref="MailSenders.For"/>). Told either not, the command says which and does nothing
    /// at all: no token, no database opened, nothing mailed.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotWhatItNeeds))]
    public async Task WithoutAnEnvironmentOrAMailKeyItRefusesBeforeTheDatabase(string? environment, bool sender, string refused)
    {
        await World.DeployAsync(cluster, Cancel);
        var deployment = Deployment.From(name => name == Deployment.Variable ? environment : null);
        var opened = false;
        var mail = new RecordingMail();
        await using var output = new StringWriter();

        var code = await MakeTeamCommand.RunAsync(
            ["Alpha", "Ada Owner", Address],
            deployment,
            () =>
            {
                opened = true;
                return Open();
            },
            sender ? mail : null,
            output,
            TimeProvider.System,
            NewToken,
            Cancel
        );

        Assert.Equal((1, refused), (code, output.ToString().ReplaceLineEndings("\n")));
        Assert.False(opened);
        Assert.Empty(tokens);
        Assert.Empty(mail.Sent);
        Assert.Equal(Nothing, await Rows());
    }

    /// <summary>What is refused before the database is asked; the output never holds the address.</summary>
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
    public async Task ArgumentsThatAreNotPlainAreRefusedWithNothingWritten(string team, string owner, string address, string why)
    {
        await World.DeployAsync(cluster, Cancel);

        var (code, said) = await Run(Deployment.Staging, team, owner, address);

        Assert.Equal(1, code);
        Assert.StartsWith($"make-team: refused: {why}", said);
        Assert.EndsWith(". Nothing is made.\n", said);
        Assert.DoesNotContain(address, said, StringComparison.Ordinal);
        Assert.Empty(tokens);
        Assert.Equal(Nothing, await Rows());
    }

    public static readonly TheoryData<string[]> NotThree = new([], ["Alpha", "Ada Owner"], ["Alpha", "Ada Owner", Address, "more"]);

    [Theory]
    [MemberData(nameof(NotThree))]
    public async Task NotThreeArgumentsIsAUsageAndWritesNothing(string[] arguments)
    {
        await World.DeployAsync(cluster, Cancel);

        var (code, said) = await Run(Deployment.Staging, arguments);

        Assert.Equal((2, "usage: make-team TEAM OWNER-NAME ADDRESS\n"), (code, said));
        Assert.Equal(Nothing, await Rows());
    }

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

    /// <summary>
    /// An address an account has, or another team has a pending invitation to, is invited all the
    /// same (#434 slice 6): the account joins the new team by accepting with its passkey (#433,
    /// ruling 97), and of two invitations to an address that has no account the first accepted
    /// makes it.
    /// </summary>
    [Fact]
    public async Task AnAddressThatAnAccountOrAnotherInvitationHoldsIsInvitedAllTheSame()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);

        Assert.Equal(0, (await Run(Deployment.Staging, "Bravo", "Bo Owner", "Owner@Alpha.Example")).Code);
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

    /// <summary>
    /// The owner's invitation counts as a member's does (#433, ruling 98): at the environment's day
    /// (staging's 6, every team's invitations and the owners and admins mailed of a break-glass
    /// together) and at the address's 3 in 24 hours (one
    /// revoked, which keeps its address, among them), the command says so, makes and mails
    /// nothing, and prints no address. Past them, it makes the team.
    /// </summary>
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
        // Two of the day's are owners and admins mailed of a break-glass, which take room from invitations.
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

    /// <summary>
    /// One transaction: whichever statement fails, nothing of the team is left. Each case takes
    /// away, by hand, the right one statement needs.
    /// </summary>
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

    /// <summary>
    /// Mailing (#434, slice 5): the owner's invitation is sent before the team is committed (no
    /// row is yet to be seen from outside the transaction when it goes), to the address as it is
    /// stored, from staging's sender, with the one link the team's invitation opens.
    /// </summary>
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

    /// <summary>The longest names and address the command takes are mailed as they are: what it takes, a message can hold.</summary>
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

    /// <summary>An address that has an account is mailed its invitation as any other (#434 slice 6).</summary>
    [Fact]
    public async Task AnAddressThatHasAnAccountIsMailed()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var mail = new RecordingMail();

        var (code, _) = await Run(mail, Deployment.Staging, ["Bravo", "Bo Owner", "owner@alpha.example"], Cancel);

        Assert.Equal(0, code);
        Assert.Equal("owner@alpha.example", (await DecodedMail.PostedAsync(Assert.Single(mail.Sent))).To);
    }

    /// <summary>A send that fails (here at reading the key) rolls everything back, and says the mail failed, with nothing of the mail in it.</summary>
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

    /// <summary>
    /// A send whose end is not known (no answer, the mail service's own failure, or a success not
    /// of the form documented) rolls back too, and says in its one line, the last, that the
    /// message may still arrive, dead. A refusal says nothing of the kind (above).
    /// </summary>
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

    /// <summary>
    /// A commit that fails after the send leaves a link that opens nothing: the command says so,
    /// with the mail service's id of the message, and that it cannot be sent again. The failure is
    /// planted as a deferred trigger, which refuses at the commit and nowhere before it.
    /// </summary>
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

    /// <summary>A run cancelled between the send and the commit says the link is dead, and is still cancelled.</summary>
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

    /// <summary>
    /// Through the mail service's own sender, as the job mails (<see cref="ResendMail"/> over
    /// <see cref="PlantedResend"/>): the message is posted with the link the command was given, and
    /// the last line carries Resend's id of it. A refusal is the failure's own text, and nothing is
    /// made. Neither holds the link or the far end's words.
    /// </summary>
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

        // The key, tied to another domain than the sender's, is refused.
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

    /// <summary>The program starts the command by its name, and is the service without one.</summary>
    [Fact]
    public void TheProgramRunsTheCommandByItsName()
    {
        // The tests' environment names none, so the command refuses before anything.
        Assert.Null(Deployment.FromEnvironment());
        Assert.Equal(2, SignInService.Main(["make-team"]));
        Assert.Equal(1, SignInService.Main(["make-team", "Alpha", "Ada Owner", Address]));
    }

    /// <summary>The role the data layer takes for the sign-in service is the roles script's.</summary>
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

    /// <summary>
    /// The statements' form (#443 K10.4): a statement is made only from a constant (the analyser
    /// holds the argument; nothing but the one factory makes one). That each binds its team is the
    /// statement check's, which reads it from the plan (<see cref="StatementCheckTests"/>).
    /// </summary>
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
