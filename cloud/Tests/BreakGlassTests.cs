using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The break-glass (#434 B9; #433, rulings 72 and 110), as its job runs it: the sign-in service's
/// login with a command's one connection, mailing through a recording sender and writing the
/// operator's log through a recording one. What an opening makes, mails and logs; what an end
/// removes and logs; every refusal and failure, with nothing written; an ended support membership
/// replaced; and the log's writer against a stand-in for Cloud Storage. What it prints never holds
/// the reason or an address. The races are <see cref="BreakGlassLockTests"/>.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class BreakGlassTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    internal const string Reason = "Looking into a report of abuse";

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

    /// <summary>A log that keeps what it is given, or fails as told: the stand-in for the operator's log in a test.</summary>
    internal sealed class RecordingLog : IOperatorLog
    {
        public List<(string Name, byte[] Entry)> Written { get; } = [];

        public Exception? Fails { get; init; }

        /// <summary>How many entries it takes in all before it fails, as Storage that stops answering would; null for no end.</summary>
        public int? TakesAtMost { get; set; }

        public Task WriteAsync(string name, byte[] entry, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (Fails is not null)
            {
                throw Fails;
            }

            if (Written.Count >= TakesAtMost)
            {
                throw new OperatorLogFailed("Storage stopped answering");
            }

            // As Storage's ifGenerationMatch=0: an entry is never replaced.
            if (Written.Any(each => each.Name == name))
            {
                throw new OperatorLogFailed("Storage answered 412: an entry of that name is there already, and is never replaced");
            }

            Written.Add((name, entry));
            return Task.CompletedTask;
        }
    }

    /// <summary>A sender that sends <paramref name="sends"/> and then fails, as a mail service that stops answering would.</summary>
    private sealed class FailingAfter(int sends) : IMailSender
    {
        public List<OutgoingMail> Sent { get; } = [];

        public Task<string?> SendAsync(OutgoingMail mail, CancellationToken cancel)
        {
            if (Sent.Count >= sends)
            {
                throw new MailFailed(MailStep.Send, 503, null, "the mail service answered 503");
            }

            Sent.Add(mail);
            return Task.FromResult<string?>(RecordingMail.Id);
        }
    }

    /// <summary>The command, as its job runs it, with what it printed.</summary>
    internal static async Task<(int Code, string Said)> RunAsync(
        TestCluster cluster,
        string[] arguments,
        IMailSender? mail,
        IOperatorLog? log,
        Deployment? deployment,
        CancellationToken cancel
    )
    {
        await using var output = new StringWriter();
        var code = await BreakGlassCommand.RunAsync(
            arguments,
            deployment,
            () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
            mail,
            log,
            "break-glass-t3st",
            output,
            TimeProvider.System,
            cancel
        );
        return (code, output.ToString().ReplaceLineEndings("\n"));
    }

    private Task<(int Code, string Said)> Run(IMailSender? mail, IOperatorLog? log, params string[] arguments) =>
        RunAsync(cluster, arguments, mail, log, Deployment.Staging, Cancel);

    internal static string[] Opening(Guid team, Guid person, int hours = 24, string reason = Reason) =>
        ["open", team.ToString("D"), person.ToString("D"), hours.ToString(CultureInfo.InvariantCulture), reason];

    internal static string[] Ending(Guid team, Guid person) => ["end", team.ToString("D"), person.ToString("D")];

    /// <summary>A team with an admin whose address is verified, and a person on the support list.</summary>
    internal static async Task<(TeamOf Alpha, (Guid Membership, Guid User) Admin, (Guid Id, Guid User, string Address) Sam)> SetUpAsync(
        TestCluster cluster,
        CancellationToken cancel
    )
    {
        await World.DeployAsync(cluster, cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update account.user_account set email_verified_at = now() where id = @id", cancel, ("id", admin.User));
        }

        return (alpha, admin, await SupportGrantTests.ListedAsync(cluster, "Sam", cancel));
    }

    private Task<(TeamOf Alpha, (Guid Membership, Guid User) Admin, (Guid Id, Guid User, string Address) Sam)> SetUpAsync() => SetUpAsync(cluster, Cancel);

    /// <summary>How many rows there are of what an opening or an end writes.</summary>
    private Task<string> Rows() =>
        Look<string>(
            """
            select format('memberships %s, people %s, events %s, audit rows %s, passes %s, sign-ins live %s',
                (select count(*) from team.membership), (select count(*) from team.person),
                (select count(*) from account.user_security_event), (select count(*) from team.audit_outbox),
                (select count(*) from account.page_pass), (select count(*) from account.sign_in where revoked_at is null))
            """
        );

    /// <summary>Whether the guard admits a request with the sign-in's token.</summary>
    private async Task<bool> AdmittedAsync(byte[] hash)
    {
        try
        {
            await World.AsServerAsync(cluster, hash, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel);
            return true;
        }
        catch (PostgresException refused) when (refused.SqlState == "28000")
        {
            return false;
        }
    }

    /// <summary>
    /// The operator opens a team to a person on the support list for 24 hours: a viewer, never
    /// scoped, by the operator, ending 24 hours after it was made by the database's clock, with the
    /// team's person for that support person; the trigger's audit row says "by the operator"; the
    /// support account's event and an event for each of the owner and the admin, each of whom is
    /// mailed once with the team, the name, the reason and the end and no link; and one entry in
    /// the operator's log with ids and times alone. The guard admits the support account's
    /// sign-in. Then the operator ends it: the membership goes with the sign-in, a second entry is
    /// written, and the guard refuses. What it printed holds neither the reason nor an address.
    /// </summary>
    [Fact]
    public async Task TheOperatorOpensATeamToSupportMailsItsOwnerAndAdminsLogsItAndEndsIt()
    {
        var (alpha, admin, sam) = await SetUpAsync();
        var mail = new RecordingMail();
        var log = new RecordingLog();

        var (code, said) = await Run(mail, log, Opening(alpha.Team, sam.Id, reason: "  " + Reason + "  "));

        Assert.Equal(0, code);
        Assert.StartsWith(BreakGlassCommand.Done + " opened team " + alpha.Team, said, StringComparison.Ordinal);
        Assert.Contains("mailed 2 owners and admins", said, StringComparison.Ordinal);
        Assert.DoesNotContain(Reason, said, StringComparison.Ordinal);
        Assert.DoesNotContain("@", said, StringComparison.Ordinal);

        var membership = await Look<Guid>("select id from team.membership where user_id = @user", ("user", sam.User));
        Assert.Equal(
            $"viewer f {Reason} t 86400 Inferno Racing support (Sam) {sam.Id}",
            await Look<string>(
                """
                select format('%s %s %s %s %s %s %s', m.role, m.scoped, m.support_reason, m.by_operator,
                    extract(epoch from m.ends_at - m.created_at)::int, p.name, p.support_person_id)
                from team.membership m join team.person p on p.team_id = m.team_id and p.id = m.person_id
                where m.id = @id
                """,
                ("id", membership)
            )
        );
        Assert.Equal(
            1L,
            await Look<long>(
                "select count(*) from team.audit_outbox where target_id = @id and action = 'membership made' and actor_kind = 'operator' and position('by the operator' in detail) > 0",
                ("id", membership)
            )
        );
        var ends = await Look<DateTime>("select ends_at from team.membership where id = @id", ("id", membership));
        var until = $"until {ends:yyyy-MM-dd HH:mm} UTC";
        Assert.Equal(
            $"let in by the operator: let in to alpha by Inferno Racing {until}",
            await Look<string>("select string_agg(kind || ': ' || detail, '; ') from account.user_security_event where user_id = @user", ("user", sam.User))
        );
        Assert.Equal(
            2L,
            await Look<long>(
                "select count(*) from account.user_security_event where kind = 'told of a break-glass' and user_id in (@owner, @admin) and detail = @detail",
                ("owner", alpha.User),
                ("admin", admin.User),
                ("detail", $"Inferno Racing let support in to alpha {until}")
            )
        );

        var adminsAddress = await Look<string>("select email from account.user_account where id = @id", ("id", admin.User));
        Assert.Equal(new[] { World.OwnerAddress("alpha"), adminsAddress }.Order(StringComparer.Ordinal), mail.Sent.Select(each => each.Recipient).Order(StringComparer.Ordinal));
        Assert.All(
            mail.Sent,
            each =>
            {
                Assert.Equal(BreakGlassMail.Subject, each.Subject);
                Assert.Contains("the team \"alpha\"", each.Text, StringComparison.Ordinal);
                Assert.Contains("Inferno Racing has let Sam, of its support", each.Text, StringComparison.Ordinal);
                Assert.Contains($"Why: {Reason}\n", each.Text, StringComparison.Ordinal);
                Assert.Contains($"{ends:yyyy-MM-dd HH:mm} UTC", each.Text, StringComparison.Ordinal);
                Assert.Contains("without the team's consent", each.Text, StringComparison.Ordinal);
                Assert.DoesNotContain("://", each.Text, StringComparison.Ordinal);
            }
        );

        var (name, entry) = Assert.Single(log.Written);
        Assert.Equal($"break-glass/{membership:D}-opening.json", name);
        Assert.Contains(name, said, StringComparison.Ordinal);
        var text = Encoding.UTF8.GetString(entry);
        Assert.DoesNotContain(Reason, text, StringComparison.Ordinal);
        Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        using (var json = JsonDocument.Parse(entry))
        {
            Assert.Equal(
                ["action", "team", "supportPerson", "account", "membership", "at", "endsAt", "execution"],
                json.RootElement.EnumerateObject().Select(each => each.Name)
            );
            Assert.Equal("break-glass opening", json.RootElement.GetProperty("action").GetString());
            Assert.Equal(alpha.Team, json.RootElement.GetProperty("team").GetGuid());
            Assert.Equal(sam.Id, json.RootElement.GetProperty("supportPerson").GetGuid());
            Assert.Equal(sam.User, json.RootElement.GetProperty("account").GetGuid());
            Assert.Equal(membership, json.RootElement.GetProperty("membership").GetGuid());
            Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(ends, DateTimeKind.Utc)), json.RootElement.GetProperty("endsAt").GetDateTimeOffset());
            Assert.Equal("break-glass-t3st", json.RootElement.GetProperty("execution").GetString());
        }

        var signIn = await World.SignInAsync(cluster, alpha.Team, sam.User, Cancel);
        Assert.True(await AdmittedAsync(signIn));

        var (endCode, endSaid) = await Run(mail, log, Ending(alpha.Team, sam.Id));
        Assert.Equal(0, endCode);
        Assert.Matches(
            $"^{Regex.Escape($"{BreakGlassCommand.Done} ended membership {membership} of {sam.Id} in team {alpha.Team} (\"alpha\"), with 1 sign-ins, 0 passes and 0 codes there; ")}"
                + $"the operator's log keeps break-glass/{membership:D}-ending-[0-9a-f-]{{36}}\\.json\\.\n$",
            endSaid
        );
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", sam.User)));
        Assert.False(await AdmittedAsync(signIn));
        Assert.Equal(2, log.Written.Count);
        Assert.Equal(
            1L,
            await Look<long>(
                "select count(*) from team.audit_outbox where target_id = @id and action = 'membership removed' and actor_kind = 'operator'",
                ("id", membership)
            )
        );
        Assert.Equal(
            1L,
            await Look<long>("select count(*) from account.user_security_event where user_id = @user and kind = 'support ended'", ("user", sam.User))
        );
        Assert.Equal(2, mail.Sent.Count);
    }

    /// <summary>
    /// What the command refuses before the database and in it, each with nothing written, nobody
    /// mailed and nothing logged: arguments that are not ids or hours; hours outside 1 to 72; a
    /// reason too short, or that could be read as a link or an address, or that holds a format
    /// character; an environment with no name, no mail key or no log; no team or no person on the
    /// list of that id; a person taken off the list; a team that is not active; a team with no
    /// owner; an account that is a member already, by the team's grant; a team with nobody to mail;
    /// and a day whose mail of this kind would pass the ceiling.
    /// </summary>
    [Fact]
    public async Task WhatIsRefusedWritesNothingMailsNobodyAndLogsNothing()
    {
        var (alpha, _, sam) = await SetUpAsync();
        var bo = await SupportGrantTests.ListedAsync(cluster, "Bo", Cancel);
        var cy = await SupportGrantTests.ListedAsync(cluster, "Cy", Cancel);
        await HandAsync("update operator.support_person set removed_at = now() where id = @id", ("id", cy.Id));
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await HandAsync("update operator.team set status = 'suspended', status_reason = 'A test' where id = @id", ("id", bravo.Team));
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        await HandAsync("update account.user_account set email_verified_at = null where id = @id", ("id", charlie.User));
        var orphan = Guid.CreateVersion7();
        await HandAsync(
            "insert into operator.team (id, name) values (@id, 'orphan'); insert into team.team (team_id) values (@id);",
            ("id", orphan)
        );
        Assert.IsType<SignInStep<SupportGranted>.Done>(
            await SupportGrantTests.GrantAsync(cluster, await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel), bo.Id, Cancel)
        );
        var before = await Rows();
        var mail = new RecordingMail();
        var log = new RecordingLog();

        async Task RefusedAsync(string why, string[] arguments, Deployment? deployment = null, bool noMail = false, bool noLog = false)
        {
            var (code, said) = await RunAsync(cluster, arguments, noMail ? null : mail, noLog ? null : log, deployment ?? Deployment.Staging, Cancel);
            Assert.Equal((1, $"break-glass: refused: {why}. Nothing is made.\n"), (code, said));
        }

        var team = alpha.Team.ToString("D");
        var person = sam.Id.ToString("D");
        await RefusedAsync("the team or the support person is not an id", ["open", "alpha", person, "24", Reason]);
        await RefusedAsync("the team or the support person is not an id", ["open", team, "Sam", "24", Reason]);
        await RefusedAsync("the hours are not a whole number", ["open", team, person, "24.5", Reason]);
        await RefusedAsync("the hours are not 1 to 72", Opening(alpha.Team, sam.Id, hours: 0));
        await RefusedAsync("the hours are not 1 to 72", Opening(alpha.Team, sam.Id, hours: 73));
        await RefusedAsync("the reason is not 10 to 500 characters", Opening(alpha.Team, sam.Id, reason: "Too short"));
        await RefusedAsync("the reason holds a format character", Opening(alpha.Team, sam.Id, reason: "Looking into" + char.ConvertFromUtf32(0x200B) + " a report"));
        await RefusedAsync(
            "the reason holds an @, as an address has, and it is mailed to the team",
            Opening(alpha.Team, sam.Id, reason: "A report from someone@example.com")
        );
        await RefusedAsync(
            "the reason holds a full stop between a letter or a digit and two letters, as a web address has, and it is mailed to the team",
            Opening(alpha.Team, sam.Id, reason: "See the report at example.com today")
        );
        Assert.Equal((1, $"break-glass: refused: this environment is not named ({Deployment.Variable}), so the team cannot be mailed. Nothing is made.\n"), await RunAsync(cluster, Opening(alpha.Team, sam.Id), mail, log, null, Cancel));
        await RefusedAsync($"this environment keeps no mail key ({MailKeySecret.Variable}), so the team cannot be mailed", Opening(alpha.Team, sam.Id), noMail: true);
        await RefusedAsync($"this environment names no operator's log ({StorageOperatorLog.Variable})", Opening(alpha.Team, sam.Id), noLog: true);
        await RefusedAsync("no team has the id", Opening(Guid.CreateVersion7(), sam.Id));
        await RefusedAsync("nobody on the support list has the id", Opening(alpha.Team, Guid.CreateVersion7()));
        await RefusedAsync("nobody on the support list has the id", Opening(alpha.Team, cy.Id));
        await RefusedAsync("the team is suspended, and a break-glass is opened on an active team only", Opening(bravo.Team, sam.Id));
        await RefusedAsync("the team has no owner, so it can take no member", Opening(orphan, sam.Id));
        await RefusedAsync("the support account has a membership of the team that is no ended support membership", Opening(alpha.Team, bo.Id));
        await RefusedAsync("none of the team's owner and admins has a verified address to be mailed at", Opening(charlie.Team, sam.Id));

        // Staging's day is 6 invitations and owners and admins told of a break-glass together: with
        // the day's invitations moved to yesterday, 4 invitations and one told leave no room for
        // alpha's two.
        await HandAsync("update team.invitation set created_at = created_at - interval '1 day'");
        for (var i = 0; i < MailDay.Staging.Invitations - 2; i++)
        {
            await HandAsync(
                """
                insert into team.invitation (team_id, email, role, invited_by, token_hash, expires_at, created_at)
                values (@team, @email, 'viewer', @by, @hash, now() + interval '7 days', now())
                """,
                ("team", bravo.Team),
                ("email", $"planted{i}@example.com"),
                ("by", bravo.Person),
                ("hash", World.MadeUp())
            );
        }

        await HandAsync("insert into account.user_security_event (user_id, kind, detail) values (@user, 'told of a break-glass', 'planted')", ("user", bravo.User));
        before = await Rows();
        await RefusedAsync(
            "this environment has made 5 invitations and break-glass notices in the UTC day, and this one would mail 2: more than the 6 it mails",
            Opening(alpha.Team, sam.Id)
        );
        await HandAsync("update account.user_security_event set at = now() - interval '1 day' where detail = 'planted'");
        await HandAsync("update team.invitation set created_at = now() - interval '1 day' where email like 'planted%'");

        Assert.Equal(before, await Rows());
        Assert.Empty(mail.Sent);
        Assert.Empty(log.Written);
        Assert.Equal(0, (await Run(mail, log, Opening(alpha.Team, sam.Id))).Code);
    }

    /// <summary>
    /// A log that takes no entry, a send that fails, and a send that fails after another was sent:
    /// each rolls the opening back whole, and the command says what is left behind: nothing, or an
    /// entry of the opening rolled back, and how many were mailed.
    /// </summary>
    [Fact]
    public async Task ALogOrAMailThatFailsRollsTheOpeningBack()
    {
        var (alpha, _, sam) = await SetUpAsync();
        var before = await Rows();

        var refusing = new RecordingLog { Fails = new OperatorLogFailed("Storage answered 403 to the entry's upload") };
        var mail = new RecordingMail();
        var (code, said) = await Run(mail, refusing, Opening(alpha.Team, sam.Id));
        Assert.Equal(
            (1, "break-glass: failed: the operator's log took no entry (Storage answered 403 to the entry's upload). Nothing is made, and nobody was mailed.\n"),
            (code, said)
        );
        Assert.Empty(mail.Sent);
        Assert.Equal(before, await Rows());

        foreach (var sends in new[] { 0, 1 })
        {
            var log = new RecordingLog();
            var failing = new FailingAfter(sends);
            (code, said) = await Run(failing, log, Opening(alpha.Team, sam.Id));
            var (name, _) = Assert.Single(log.Written);
            Assert.Equal(1, code);
            Assert.StartsWith($"break-glass: failed: the mail to the team's owner and admins failed after {sends} of 2 were sent", said, StringComparison.Ordinal);
            Assert.EndsWith($"Nothing is made; the operator's log keeps {name}, an entry of the opening rolled back, and those mailed were told of it.\n", said, StringComparison.Ordinal);
            Assert.Equal(sends, failing.Sent.Count);
            Assert.Equal(before, await Rows());
        }
    }

    /// <summary>
    /// A support membership the team let in, ended by its time, is replaced by a break-glass, which
    /// is given a person of its own (never the grant's, which the web server could remove while the
    /// opening is under way) and ends every way in the account still held: the old sign-in stays
    /// refused.
    /// </summary>
    [Fact]
    public async Task AnEndedSupportMembershipIsReplacedWithItsPersonAndItsWaysInEnded()
    {
        var (alpha, _, sam) = await SetUpAsync();
        var granted = Assert.IsType<SignInStep<SupportGranted>.Done>(
            await SupportGrantTests.GrantAsync(cluster, await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel), sam.Id, Cancel)
        ).Made;
        var person = await Look<Guid>("select person_id from team.membership where id = @id", ("id", granted.Membership));
        var signIn = await World.SignInAsync(cluster, alpha.Team, sam.User, Cancel);
        await HandAsync(
            "update team.membership set created_at = now() - interval '2 days', ends_at = now() - interval '1 day' where id = @id",
            ("id", granted.Membership)
        );
        Assert.False(await AdmittedAsync(signIn));

        var (code, said) = await Run(new RecordingMail(), new RecordingLog(), Opening(alpha.Team, sam.Id));

        Assert.Equal(0, code);
        Assert.Contains(", replacing an ended support membership and ending 1 earlier ways in;", said, StringComparison.Ordinal);
        var made = await Look<Guid>("select person_id from team.membership where user_id = @user and by_operator", ("user", sam.User));
        Assert.NotEqual(person, made);
        Assert.Equal(
            (1L, "Inferno Racing support (Sam)"),
            (
                await Look<long>("select count(*) from team.membership where user_id = @user", ("user", sam.User)),
                await Look<string>("select name from team.person where id = @id and support_person_id = @list and removed_at is null", ("id", made), ("list", sam.Id))
            )
        );
        Assert.False(await AdmittedAsync(signIn));
    }

    /// <summary>
    /// Each owner or admin told of a break-glass counts as one of the environment's invitations of the
    /// day (staging's 6), as no ruling gives the notices a day of their own: an opening that mails
    /// two fills a day of four invitations. Then an opening on another team is refused with nothing
    /// written, logged or mailed, and a member's invitation is not made now. With the notices moved
    /// to the day before, both have room again.
    /// </summary>
    [Fact]
    public async Task TheOwnersAndAdminsToldShareTheInvitationsDay()
    {
        var (alpha, _, sam) = await SetUpAsync();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await HandAsync("update team.invitation set created_at = created_at - interval '1 day'");
        for (var i = 0; i < MailDay.Staging.Invitations - 2; i++)
        {
            await HandAsync(
                """
                insert into team.invitation (team_id, email, role, invited_by, token_hash, expires_at, created_at)
                values (@team, @email, 'viewer', @by, @hash, now() + interval '7 days', now())
                """,
                ("team", bravo.Team),
                ("email", $"planted{i}@example.com"),
                ("by", bravo.Person),
                ("hash", World.MadeUp())
            );
        }

        var (mail, log) = (new RecordingMail(), new RecordingLog());
        Assert.Equal(0, (await Run(mail, log, Opening(alpha.Team, sam.Id))).Code);
        Assert.Equal((2, 1), (mail.Sent.Count, log.Written.Count));
        Assert.Equal(2L, await Look<long>("select count(*) from account.user_security_event where kind = 'told of a break-glass'"));

        var before = await Rows();
        Assert.Equal(
            (
                1,
                "break-glass: refused: this environment has made 6 invitations and break-glass notices in the UTC day, and this one would mail 1: more than the 6 it mails. Nothing is made.\n"
            ),
            await Run(mail, log, Opening(bravo.Team, sam.Id))
        );
        Assert.Equal((before, 2, 1), (await Rows(), mail.Sent.Count, log.Written.Count));

        var pass = World.MadeUp();
        await HandAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            ("user", bravo.User),
            ("team", bravo.Team),
            ("hash", pass)
        );
        async Task<Inviting> InviteAsync(string address)
        {
            var now = DateTimeOffset.UtcNow;
            await using var database = cluster.Service(TestCluster.Logins.SignIn);
            var step = await new SignInDatabase(database).InviteMemberAsync(
                new MemberToInvite(
                    pass,
                    "viewer",
                    address,
                    "Val Viewer",
                    null,
                    World.MadeUp(),
                    now + MakeTeamCommand.InvitationLifetime,
                    Asks.DayOf(now),
                    now - Invitations.Window,
                    MailDay.Staging.Invitations,
                    Invitations.PerTeam,
                    Invitations.PerAddress
                ),
                _ => Task.CompletedTask,
                Cancel
            );
            return Assert.IsType<SignInStep<Inviting>.Done>(step).Made;
        }

        var invitations = await Look<long>("select count(*) from team.invitation");
        Assert.Equal(new Inviting.NotNow("this environment has made 6 invitations and break-glass notices in the UTC day"), await InviteAsync("val@example.com"));
        Assert.Equal(invitations, await Look<long>("select count(*) from team.invitation"));

        await HandAsync("update account.user_security_event set at = at - interval '1 day' where kind = 'told of a break-glass'");
        Assert.IsType<Inviting.Made>(await InviteAsync("val@example.com"));
        Assert.Equal(0, (await Run(mail, log, Opening(bravo.Team, sam.Id))).Code);
        Assert.Equal((3, 2), (mail.Sent.Count, log.Written.Count));
    }

    /// <summary>
    /// The web server may not remove the person a live break-glass names (security-review's
    /// finding: removed, the break-glass was shut out of the guard and hidden from the members page
    /// while its membership stayed live). It may still remove an ordinary member's person and the
    /// person of the team's own grant of support; once the operator has ended the break-glass, it
    /// may remove that person too.
    /// </summary>
    [Fact]
    public async Task TheWebServerCannotRemoveTheBreakGlassesPersonUntilItEnds()
    {
        var (alpha, admin, sam) = await SetUpAsync();
        var bo = await SupportGrantTests.ListedAsync(cluster, "Bo", Cancel);
        var pass = await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        var granted = Assert.IsType<SignInStep<SupportGranted>.Done>(await SupportGrantTests.GrantAsync(cluster, pass, bo.Id, Cancel)).Made;
        var (mail, log) = (new RecordingMail(), new RecordingLog());
        Assert.Equal(0, (await Run(mail, log, Opening(alpha.Team, sam.Id))).Code);

        Task<Guid> PersonOf(Guid membership) => Look<Guid>("select person_id from team.membership where id = @id", ("id", membership));
        var glass = await Look<Guid>("select person_id from team.membership where team_id = @team and user_id = @user", ("team", alpha.Team), ("user", sam.User));
        var samsSignIn = await World.SignInAsync(cluster, alpha.Team, sam.User, Cancel);
        var adminsSignIn = await World.SignInAsync(cluster, alpha.Team, admin.User, Cancel);

        // An admin's request, as the web server, committed (security-review's probe).
        async Task<string> RemoveAsServerAsync(string statement, params (string, object)[] parameters)
        {
            await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
            await using var connection = await database.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await World.EnterAsync(connection, adminsSignIn, Cancel);
            try
            {
                var rows = await connection.RunAsync(statement, Cancel, parameters);
                await transaction.CommitAsync(Cancel);
                return $"removed {rows}";
            }
            catch (PostgresException refused)
            {
                return $"{refused.SqlState}: {refused.MessageText}";
            }
        }

        Assert.Equal(
            $"42501: person {glass} is let in by a break-glass, which only the operator ends",
            await RemoveAsServerAsync("update team.person set removed_at = now() where support_person_id = @id", ("id", sam.Id))
        );
        Assert.Equal(
            $"42501: person {glass} is let in by a break-glass, which only the operator ends",
            await RemoveAsServerAsync("update team.person set removed_at = now() where id = @id", ("id", glass))
        );

        // The owner's request is refused as the admin's is.
        var ownersSignIn = await World.SignInAsync(cluster, alpha.Team, alpha.User, Cancel);
        await using (var database = cluster.As(TestCluster.Logins.Server, errorDetail: true))
        {
            await using var connection = await database.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await World.EnterAsync(connection, ownersSignIn, Cancel);
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                connection.RunAsync("update team.person set removed_at = now() where id = @id", Cancel, ("id", glass))
            );
            Assert.Equal(("42501", $"person {glass} is let in by a break-glass, which only the operator ends"), (refused.SqlState, refused.MessageText));
        }

        Assert.True(await AdmittedAsync(samsSignIn));
        Assert.Equal(1L, await Look<long>("select count(*) from team.person where id = @id and removed_at is null", ("id", glass)));
        Assert.Equal("removed 1", await RemoveAsServerAsync("update team.person set removed_at = now() where id = @id", ("id", await PersonOf(granted.Membership))));

        Assert.Equal(0, (await Run(mail, log, Ending(alpha.Team, sam.Id))).Code);
        Assert.Equal("removed 1", await RemoveAsServerAsync("update team.person set removed_at = now() where id = @id", ("id", glass)));
        Assert.False(await AdmittedAsync(samsSignIn));

        // Opened again, the break-glass is given a person not removed, and admits.
        Assert.Equal(0, (await Run(mail, log, Opening(alpha.Team, sam.Id))).Code);
        var again = await Look<Guid>("select person_id from team.membership where team_id = @team and user_id = @user", ("team", alpha.Team), ("user", sam.User));
        Assert.NotEqual(glass, again);
        Assert.Equal(1L, await Look<long>("select count(*) from team.person where id = @id and removed_at is null", ("id", again)));
        Assert.True(await AdmittedAsync(await World.SignInAsync(cluster, alpha.Team, sam.User, Cancel)));

        // An ordinary member's person, the admin's own here, is removed as before.
        Assert.Equal("removed 1", await RemoveAsServerAsync("update team.person set removed_at = now() where id = @id", ("id", await PersonOf(admin.Membership))));
    }

    /// <summary>
    /// Taking a person off the support list ends their break-glasses, and the operator's log is
    /// given an entry of each ending before the commit, as `break-glass end` gives one. Without a
    /// log, or with a log that takes no entry, the removal changes nothing; one rolled back after
    /// the log took an entry can be run again, as an ending's name is the attempt's; a removal that
    /// ends no break-glass needs no log.
    /// </summary>
    [Fact]
    public async Task TakingAPersonOffTheListLogsTheEndOfEachBreakGlass()
    {
        var (alpha, _, sam) = await SetUpAsync();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (mail, log) = (new RecordingMail(), new RecordingLog());
        Assert.Equal(0, (await Run(mail, log, Opening(alpha.Team, sam.Id))).Code);
        Assert.Equal(0, (await Run(mail, log, Opening(bravo.Team, sam.Id))).Code);
        Task<Guid> MembershipIn(Guid team) =>
            Look<Guid>("select id from team.membership where team_id = @team and user_id = @user", ("team", team), ("user", sam.User));
        var (inAlpha, inBravo) = (await MembershipIn(alpha.Team), await MembershipIn(bravo.Team));

        async Task<(int Code, string Said)> RemoveAsync(IOperatorLog? with)
        {
            using var output = new StringWriter();
            var code = await SupportPersonCommand.RunAsync(
                ["remove", sam.Id.ToString("D")],
                () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
                with,
                "support-person-t3st",
                output,
                TimeProvider.System,
                Cancel
            );
            return (code, output.ToString().ReplaceLineEndings("\n"));
        }

        var before = await Rows();
        Assert.Equal(
            (
                1,
                $"support-person: failed: the operator's log took no entry (this environment names no operator's log ({StorageOperatorLog.Variable}), and 2 break-glasses would end with no entry). Nothing is changed.\n"
            ),
            await RemoveAsync(null)
        );
        Assert.Equal(
            (1, "support-person: failed: the operator's log took no entry (the bucket is away). Nothing is changed.\n"),
            await RemoveAsync(new RecordingLog { Fails = new OperatorLogFailed("the bucket is away") })
        );

        // The log takes the first ending's entry and stops: rolled back, the entry kept.
        log.TakesAtMost = log.Written.Count + 1;
        var (stopped, stoppedSaid) = await RemoveAsync(log);
        Assert.Equal(1, stopped);
        Assert.Matches(
            $"^support-person: failed: the operator's log took no entry \\(Storage stopped answering\\)\\. Nothing is changed; "
                + $"the operator's log keeps break-glass/{inAlpha:D}-ending-[0-9a-f-]{{36}}\\.json, entries of an ending rolled back\\.\n$",
            stoppedSaid
        );
        Assert.Equal(before, await Rows());
        Assert.Equal(3, log.Written.Count);

        // Run again, it is given new names, and the log takes them.
        log.TakesAtMost = null;
        var (code, said) = await RemoveAsync(log);
        Assert.Equal(0, code);
        Assert.Equal(5, log.Written.Count);
        var endings = log.Written[3..];
        Assert.Matches($"^break-glass/{inAlpha:D}-ending-[0-9a-f-]{{36}}\\.json$", endings[0].Name);
        Assert.Matches($"^break-glass/{inBravo:D}-ending-[0-9a-f-]{{36}}\\.json$", endings[1].Name);
        Assert.NotEqual(log.Written[2].Name, endings[0].Name);
        Assert.EndsWith(
            $"there; 2 were break-glasses, and the operator's log keeps {endings[0].Name}, {endings[1].Name}.\n",
            said,
            StringComparison.Ordinal
        );
        foreach (var ((_, entry), (team, membership)) in endings.Zip([(alpha.Team, inAlpha), (bravo.Team, inBravo)]))
        {
            using var json = JsonDocument.Parse(entry);
            Assert.Equal(
                ("break-glass ending", team, sam.Id, sam.User, membership, "support-person-t3st"),
                (
                    json.RootElement.GetProperty("action").GetString(),
                    json.RootElement.GetProperty("team").GetGuid(),
                    json.RootElement.GetProperty("supportPerson").GetGuid(),
                    json.RootElement.GetProperty("account").GetGuid(),
                    json.RootElement.GetProperty("membership").GetGuid(),
                    json.RootElement.GetProperty("execution").GetString()
                )
            );
        }

        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", sam.User)));

        // One with no break-glass is taken off with no log at all.
        var cy = await SupportGrantTests.ListedAsync(cluster, "Cy", Cancel);
        using var plain = new StringWriter();
        Assert.Equal(
            0,
            await SupportPersonCommand.RunAsync(
                ["remove", cy.Id.ToString("D")],
                () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
                null,
                null,
                plain,
                TimeProvider.System,
                Cancel
            )
        );
        Assert.EndsWith("codes there.\n", plain.ToString().ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    /// <summary>
    /// What an end refuses, each with nothing changed and nothing logged: no ids; no log; nobody on
    /// the list of that id; no team of that id; no membership; the team's own grant, live, which is
    /// the team's to end; and a break-glass ended by its time.
    /// </summary>
    [Fact]
    public async Task WhatAnEndRefusesChangesNothing()
    {
        var (alpha, _, sam) = await SetUpAsync();
        var bo = await SupportGrantTests.ListedAsync(cluster, "Bo", Cancel);
        var cy = await SupportGrantTests.ListedAsync(cluster, "Cy", Cancel);
        Assert.IsType<SignInStep<SupportGranted>.Done>(
            await SupportGrantTests.GrantAsync(cluster, await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel), bo.Id, Cancel)
        );
        var log = new RecordingLog();
        Assert.Equal(0, (await Run(new RecordingMail(), log, Opening(alpha.Team, cy.Id))).Code);
        await HandAsync(
            "update team.membership set created_at = now() - interval '2 days', ends_at = now() - interval '1 day' where user_id = @user",
            ("user", cy.User)
        );
        log.Written.Clear();
        var before = await Rows();

        async Task RefusedAsync(string why, string[] arguments, bool noLog = false)
        {
            var (code, said) = await RunAsync(cluster, arguments, null, noLog ? null : log, Deployment.Staging, Cancel);
            Assert.Equal((1, $"break-glass: refused: {why}. Nothing is changed.\n"), (code, said));
        }

        await RefusedAsync("the team or the support person is not an id", ["end", "alpha", sam.Id.ToString("D")]);
        await RefusedAsync($"this environment names no operator's log ({StorageOperatorLog.Variable})", Ending(alpha.Team, sam.Id), noLog: true);
        await RefusedAsync(
            "nobody on the support list has the id (taking a person off the list ends every break-glass of theirs)",
            Ending(alpha.Team, Guid.CreateVersion7())
        );
        await RefusedAsync("no team has the id", Ending(Guid.CreateVersion7(), sam.Id));
        await RefusedAsync("the support account has no membership of the team", Ending(alpha.Team, sam.Id));
        await RefusedAsync("the support account's membership of the team is the team's own, which the team ends", Ending(alpha.Team, bo.Id));
        await RefusedAsync("the break-glass has ended already", Ending(alpha.Team, cy.Id));
        Assert.Equal(["usage: break-glass open TEAM SUPPORT-PERSON-ID HOURS REASON | end TEAM SUPPORT-PERSON-ID"], (await Run(null, log, "end")).Said.TrimEnd('\n').Split('\n'));

        Assert.Equal(before, await Rows());
        Assert.Empty(log.Written);
    }

    /// <summary>
    /// The notice leaves out a team's name that could be read as a link, saying "your team", and
    /// refuses a reason or a name that could.
    /// </summary>
    [Fact]
    public void TheNoticeHoldsNoLink()
    {
        var ends = new DateTimeOffset(2026, 12, 18, 9, 30, 0, TimeSpan.Zero);
        var mail = BreakGlassMail.Compose(Deployment.Staging, "owner@alpha.example", "alpha.racing", "Sam", BreakGlassTests.Reason, ends);
        Assert.Contains("into your team\n", mail.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("alpha.racing", mail.Text, StringComparison.Ordinal);
        Assert.Contains("2026-12-18 09:30 UTC", mail.Text, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => BreakGlassMail.Compose(Deployment.Staging, "owner@alpha.example", "alpha", "Sam", "Open https://example.com now", ends));
        Assert.Throws<ArgumentException>(() => BreakGlassMail.Compose(Deployment.Staging, "owner@alpha.example", "alpha", "sam@example.com", BreakGlassTests.Reason, ends));
    }

    /// <summary>
    /// The log's writer against a stand-in for the metadata server and Cloud Storage: the token is
    /// asked for with the metadata header and Storage's scope; the entry is uploaded once, by POST
    /// to the bucket's upload endpoint, with the token, as JSON, only if no object of that name
    /// exists, under its name escaped. A 412 (the name taken) and any other answer but 200 fail
    /// the entry; so does a token that is not one. A bucket name with a dot or a capital is refused.
    /// </summary>
    [Fact]
    public async Task TheLogWritesEachEntryOnceAndNeverOverAnother()
    {
        var asked = new List<HttpRequestMessage>();
        var bodies = new List<string>();
        var upload = HttpStatusCode.OK;
        var token = """{"access_token":"ya29.planted","expires_in":3599,"token_type":"Bearer"}""";
        using var handler = new StandIn(async request =>
        {
            asked.Add(request);
            bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync());
            return request.RequestUri!.Host == "metadata.google.internal"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(token, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(upload);
        });
        using var log = new StorageOperatorLog("inferno-racing-staging-operator-log", handler);

        await log.WriteAsync("break-glass/0193a1b2-0000-7000-8000-000000000001-opening.json", Encoding.UTF8.GetBytes("""{"action":"x"}"""), Cancel);

        Assert.Equal(2, asked.Count);
        Assert.Equal(
            "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/devstorage.read_write",
            asked[0].RequestUri!.OriginalString
        );
        Assert.Equal(["Google"], asked[0].Headers.GetValues("Metadata-Flavor"));
        Assert.Equal(HttpMethod.Post, asked[1].Method);
        Assert.Equal(
            "https://storage.googleapis.com/upload/storage/v1/b/inferno-racing-staging-operator-log/o?uploadType=media&ifGenerationMatch=0&name=break-glass%2F0193a1b2-0000-7000-8000-000000000001-opening.json",
            asked[1].RequestUri!.OriginalString
        );
        Assert.Equal("Bearer ya29.planted", asked[1].Headers.Authorization!.ToString());
        Assert.Equal("application/json", asked[1].Content!.Headers.ContentType!.MediaType);
        Assert.Equal("""{"action":"x"}""", bodies[1]);

        upload = HttpStatusCode.PreconditionFailed;
        Assert.Equal(
            "Storage answered 412: an entry of that name is there already, and is never replaced",
            (await Assert.ThrowsAsync<OperatorLogFailed>(() => log.WriteAsync("break-glass/x.json", [], Cancel))).Message
        );
        upload = HttpStatusCode.Forbidden;
        Assert.Equal(
            "Storage answered 403 to the entry's upload",
            (await Assert.ThrowsAsync<OperatorLogFailed>(() => log.WriteAsync("break-glass/x.json", [], Cancel))).Message
        );
        token = """{"access_token":"two words"}""";
        Assert.Equal(
            "the metadata server answered no token",
            (await Assert.ThrowsAsync<OperatorLogFailed>(() => log.WriteAsync("break-glass/x.json", [], Cancel))).Message
        );

        foreach (var bucket in new[] { "a.b.example", "Inferno", "ab", "-inferno", "inferno racing" })
        {
            Assert.Throws<ArgumentException>(() => new StorageOperatorLog(bucket, handler));
        }
    }

    /// <summary>A handler that answers each request as told.</summary>
    private sealed class StandIn(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}
