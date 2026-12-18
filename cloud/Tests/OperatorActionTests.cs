using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Master;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The job operator-action as the tests start it: the command run in this process, as its job runs
/// it (the sign-in service's login, a command's one connection, told staging), mailing through a
/// recording sender and writing the operator's log to a recording log. Real Cloud Run starts an
/// execution and answers at once; this runs it first.
/// </summary>
internal sealed class InProcessActionJob(TestCluster cluster) : IOperatorActionJob
{
    public RecordingMail Mail { get; } = new();

    /// <summary>The operator's log every execution writes to.</summary>
    public BreakGlassTests.RecordingLog Log { get; } = new();

    /// <summary>When set, a start fails, as Cloud Run refusing it would.</summary>
    public bool Fails { get; set; }

    /// <summary>How many times it was asked to start.</summary>
    public int Starts { get; private set; }

    /// <summary>What each execution printed, and its exit code.</summary>
    public List<(int Exit, string Said)> Runs { get; } = [];

    public async Task<bool> StartAsync(CancellationToken cancel)
    {
        Starts++;
        if (Fails)
        {
            return false;
        }

        Runs.Add(await RunAsync(cluster, Mail, $"operator-action-{Starts}", cancel, Log));
        return true;
    }

    /// <summary>One execution of the command, named <paramref name="execution"/>, writing to <paramref name="log"/> (a new log where none is given).</summary>
    public static async Task<(int Exit, string Said)> RunAsync(
        TestCluster cluster,
        IMailSender mail,
        string execution,
        CancellationToken cancel,
        IOperatorLog? log = null
    )
    {
        await using var output = new StringWriter();
        var exit = await OperatorActionCommand.RunAsync(
            [],
            execution,
            Deployment.Staging,
            () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
            mail,
            log ?? new BreakGlassTests.RecordingLog(),
            output,
            TimeProvider.System,
            InvitationLink.NewToken,
            cancel
        );
        return (exit, output.ToString().ReplaceLineEndings("\n"));
    }
}

/// <summary>
/// The operator's actions (#434 B9; slice 8, part C), end to end: asked for through the master
/// tool's routes, approved by a touch of a software key, done by the command operator-action, and
/// read in the record. What a touch approves and nothing else; what each role may write of an
/// action; and what the command refuses to do.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class OperatorActionTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Refused = """{"error":"refused"}""";

    private const byte HardwareKey = SoftAuthenticator.Present | SoftAuthenticator.Verified | SoftAuthenticator.Attested;

    private const string Owner = "owner@new-team.example";

    /// <summary>An operator with two keys, signed in: the session, and the key in use, whose counter rises with each touch.</summary>
    private sealed class Operator(string session, SoftAuthenticator key)
    {
        private uint count = 1;

        public string Session { get; } = session;

        /// <summary>The key's answer to an action's options.</summary>
        public string Touch(MasterAnswer asked) => key.Assert(asked.Json.GetProperty("options"), MasterSite.Origin, ++count);

        /// <summary>A second session of the operator's, signed in with the same key; the first stays live.</summary>
        public async Task<string> SignInAgainAsync(MasterSite site)
        {
            var opened = await site.PostAsync(MasterApi.SignInBeginRoute);
            var signedIn = await site.PostAsync(MasterApi.SignInFinishRoute, MasterSite.AnswerBody(opened.Ceremony, key.Assert(opened.Options, MasterSite.Origin, ++count)));
            return Assert.IsType<string>(signedIn.Session);
        }
    }

    /// <summary>An operator enrolled by the command, with a first key and a second added under its touch (unless <paramref name="keys"/> is 1), signed in.</summary>
    private async Task<Operator> OperatorAsync(MasterSite site, string name = "Ada Operator", int keys = 2)
    {
        var token = Secret.New();
        await using (var output = new StringWriter())
        {
            var exit = await MasterEnrolCommand.RunAsync(
                [name, Convert.ToHexStringLower(token.Hash)],
                () => cluster.Service(TestCluster.Logins.Master, pool: 1),
                output,
                Cancel
            );
            Assert.True(exit == 0, output.ToString());
        }

        var key = new SoftAuthenticator();
        var opened = await site.PostAsync(MasterApi.EnrolBeginRoute, new JsonObject { ["token"] = token.Text }.ToJsonString());
        var enrolled = await site.PostAsync(MasterApi.EnrolFinishRoute, MasterSite.AnswerBody(opened.Ceremony, key.Register(opened.Options, MasterSite.Origin, flags: HardwareKey)));
        var session = Assert.IsType<string>(enrolled.Session);
        if (keys == 1)
        {
            return new Operator(session, key);
        }

        var begun = await site.PostAsync(MasterApi.KeyBeginRoute, session: session);
        var approved = await site.PostAsync(MasterApi.KeyApproveRoute, MasterSite.AnswerBody(begun.Ceremony, key.Assert(begun.Options, MasterSite.Origin, 1)), session);
        var added = await site.PostAsync(
            MasterApi.KeyFinishRoute,
            MasterSite.AnswerBody(approved.Ceremony, new SoftAuthenticator().Register(approved.Options, MasterSite.Origin, flags: HardwareKey)),
            session
        );
        Assert.Equal(HttpStatusCode.OK, added.Status);
        return new Operator(session, key);
    }

    private static string MakeTeamBody(string name = "New Team", string owner = "Bea Owner", string email = Owner) =>
        new JsonObject { ["name"] = name, ["ownerName"] = owner, ["email"] = email }.ToJsonString();

    private static string BreakGlassBody(Guid team, Guid person, int? hours = null, string? reason = null)
    {
        var body = new JsonObject { ["team"] = team.ToString("D"), ["supportPerson"] = person.ToString("D") };
        if (hours is { } length)
        {
            body["hours"] = length;
            body["reason"] = reason;
        }

        return body.ToJsonString();
    }

    /// <summary>The operator who asked for an action, and the row of the key that approved it.</summary>
    private async Task<(Guid Operator, Guid Key)> KeyThatApprovedAsync(Guid action)
    {
        await using var look = cluster.AsSuperuser();
        return (
            await look.ScalarAsync<Guid>("select operator_id from operator.operator_action where id = @id", Cancel, ("id", action)),
            await look.ScalarAsync<Guid>("select approved_with from operator.operator_action where id = @id", Cancel, ("id", action))
        );
    }

    private static string ApproveBody(MasterAnswer asked, string credential) =>
        new JsonObject { ["action"] = ActionOf(asked).ToString("D"), ["credential"] = JsonNode.Parse(credential) }.ToJsonString();

    private static Guid ActionOf(MasterAnswer asked) => asked.Json.GetProperty("action").GetGuid();

    private static string SentenceOf(MasterAnswer asked) => asked.Json.GetProperty("sentence").GetString()!;

    /// <summary>The action asked for and approved, in the operator's session.</summary>
    private static async Task<MasterAnswer> ApproveAsync(MasterSite site, Operator who, MasterAnswer asked) =>
        await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(asked, who.Touch(asked)), who.Session);

    private async Task<T> ScalarAsync<T>(string query)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(query, Cancel);
    }

    /// <summary>
    /// make team, end to end: the sentence names the team, its owner and the address before the
    /// touch; the touch approves it and starts the job, which makes the team and mails the owner,
    /// as make-team does; the record shows how it ended, and the address is gone from the database.
    /// </summary>
    [Fact]
    public async Task ATeamIsMadeOnceTheOperatorTouchesTheirKey()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);

        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(email: "Owner@New-Team.example"), ada.Session);
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        Assert.Equal("Make the team “New Team”, and mail its owner, Bea Owner, an invitation at owner@new-team.example.", SentenceOf(asked));
        Assert.Equal(0, job.Starts);

        var approved = await ApproveAsync(site, ada, asked);
        Assert.Equal((HttpStatusCode.OK, """{"approved":true,"started":true}"""), (approved.Status, approved.Body));
        var (exit, said) = Assert.Single(job.Runs);
        Assert.True(exit == 0, said);
        Assert.DoesNotContain(Owner, said, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Owner, Assert.Single(job.Mail.Sent).Recipient);
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action_address"));
        Assert.Equal("operator-action-1", await ScalarAsync<string>("select execution from operator.operator_action"));

        var record = await site.PostAsync(MasterApi.ActionsRoute, "{}", ada.Session);
        var shown = Assert.Single(record.Json.GetProperty("actions").EnumerateArray());
        Assert.Equal("Make the team “New Team”", shown.GetProperty("what").GetString());
        Assert.Equal("ended", shown.GetProperty("stands").GetString());
        Assert.Equal("Ada Operator", shown.GetProperty("operator").GetString());
        Assert.StartsWith("make-team: made team ", shown.GetProperty("outcome").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("owner@", record.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The support list kept from the tool: an account put on it, then taken off it, each by its own touch.</summary>
    [Fact]
    public async Task APersonIsPutOnTheSupportListAndTakenOff()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);

        var add = await site.PostAsync(
            MasterApi.SupportAddRoute,
            new JsonObject { ["email"] = World.OwnerAddress("alpha"), ["name"] = "Inferno Racing support" }.ToJsonString(),
            ada.Session
        );
        Assert.Equal(
            $"Put the account of {World.OwnerAddress("alpha")} on the support list as “Inferno Racing support”: a team's owner or admin may then let them see that team for up to 72 hours.",
            SentenceOf(add)
        );
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, add)).Status);
        var person = await ScalarAsync<Guid>($"select id from operator.support_person where user_id = '{team.User}' and removed_at is null");

        var record = await site.PostAsync(MasterApi.ActionsRoute, "{}", ada.Session);
        Assert.Equal(person, Assert.Single(record.Json.GetProperty("supportList").EnumerateArray()).GetProperty("id").GetGuid());

        var remove = await site.PostAsync(MasterApi.SupportRemoveRoute, new JsonObject { ["supportPerson"] = person.ToString("D") }.ToJsonString(), ada.Session);
        Assert.Equal("Take “Inferno Racing support” off the support list, and end at once every team's support membership of theirs.", SentenceOf(remove));
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, remove)).Status);

        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.support_person where removed_at is null"));
        Assert.All(job.Runs, run => Assert.True(run.Exit == 0, run.Said));
        Assert.Equal(2L, await ScalarAsync<long>("select count(*) from operator.operator_action where outcome like 'support-person: done:%'"));
    }

    /// <summary>
    /// A touch approves the one action whose challenge it answered: an answer to one action is
    /// refused for a second of the same content, which stays unapproved; and an action is
    /// approved once.
    /// </summary>
    [Fact]
    public async Task AnApprovalIsForItsOneActionAndOnlyOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var first = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        var second = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        Assert.Equal(SentenceOf(first), SentenceOf(second));

        var answer = ada.Touch(first);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(second, answer), ada.Session)));
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(first, answer), ada.Session)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await ApproveAsync(site, ada, first)));

        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.operator_action where approved_at is not null"));
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));
        Assert.Single(job.Runs);
    }

    /// <summary>Two answers to one action at once: one approves it and starts the job, the other is refused.</summary>
    [Fact]
    public async Task TwoApprovalsOfOneActionAtOnceApproveItOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        var one = ada.Touch(asked);
        var two = ada.Touch(asked);

        var answers = await Task.WhenAll(
            site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(asked, one), ada.Session),
            site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(asked, two), ada.Session)
        );

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(answer => answer.Status).Order());
        Assert.Equal(1, job.Starts);
    }

    /// <summary>A touch is refused for an action past its five minutes, and for one asked in another session, whoever's key answers.</summary>
    [Fact]
    public async Task AnActionExpiredOrOfAnotherSessionIsNotApproved()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);

        var expired = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(
                "update operator.operator_action set asked_at = asked_at - interval '5 minutes'",
                Cancel
            );
        }

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await ApproveAsync(site, ada, expired)));

        var bea = await OperatorAsync(site, "Bea Operator");
        var beas = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), bea.Session);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(beas, bea.Touch(beas)), ada.Session)));
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(beas, ada.Touch(beas)), bea.Session)));

        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where approved_at is not null"));
        Assert.Equal(0, job.Starts);
    }

    /// <summary>
    /// An action is approved only from the session it was asked in: from a second session of the
    /// same operator, signed in with the same key and touching it, it is refused and stays
    /// unapproved; from its own session the same action is then approved.
    /// </summary>
    [Fact]
    public async Task AnActionAskedInOneSessionIsNotApprovedFromAnotherOfTheSameOperator()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var second = await ada.SignInAgainAsync(site);
        Assert.Equal(2L, await ScalarAsync<long>("select count(*) from operator.operator_session where ended_at is null"));
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(asked, ada.Touch(asked)), second)));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where approved_at is not null"));
        Assert.Equal(0, job.Starts);

        Assert.Equal("""{"approved":true,"started":false}""", (await ApproveAsync(site, ada, asked)).Body);
    }

    /// <summary>What a route is given is held to the command's own rules before anything is written; a person not on the list is refused.</summary>
    [Theory]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"","ownerName":"Bea Owner","email":"owner@new-team.example"}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"bea@example.com","email":"owner@new-team.example"}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"not an address"}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"owner@new-team.example","hours":3}""")]
    [InlineData(MasterApi.SupportAddRoute, """{"email":"owner@new-team.example","name":"see www.example.com"}""")]
    [InlineData(MasterApi.SupportRemoveRoute, """{"supportPerson":"0193a1b2-0000-7000-8000-000000000001"}""")]
    [InlineData(
        MasterApi.BreakGlassOpenRoute,
        """{"team":"0193a1b2-0000-7000-8000-000000000001","supportPerson":"0193a1b2-0000-7000-8000-000000000002","hours":"4","reason":"Looking into a report of abuse"}"""
    )]
    [InlineData(
        MasterApi.BreakGlassOpenRoute,
        """{"team":"0193a1b2-0000-7000-8000-000000000001","supportPerson":"0193a1b2-0000-7000-8000-000000000002","hours":4,"reason":"Looking into a report of abuse"}"""
    )]
    [InlineData(MasterApi.BreakGlassEndRoute, """{"team":"0193a1b2-0000-7000-8000-000000000001","supportPerson":"0193a1b2-0000-7000-8000-000000000002"}""")]
    [InlineData(
        MasterApi.BreakGlassEndRoute,
        """{"team":"0193a1b2-0000-7000-8000-000000000001","supportPerson":"0193a1b2-0000-7000-8000-000000000002","hours":4}"""
    )]
    public async Task WhatTheCommandWouldRefuseIsNotAskedFor(string route, string body)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(route, body, ada.Session)));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action"));
    }

    /// <summary>The hours and reasons break-glass open refuses: out of 1 to 72, too short or too long once trimmed, a link, an address.</summary>
    public static TheoryData<int, string> BreakGlassesRefused =>
        new()
        {
            { 0, "Looking into a report of abuse" },
            { 73, "Looking into a report of abuse" },
            { 4, "  Too short  " },
            { 4, string.Concat(Enumerable.Repeat("Looking into a report of abuse. ", 16)) + "Still looking." },
            { 4, "A report of abuse, see www.example.com" },
            { 4, "A report of abuse from someone@example.com" },
        };

    /// <summary>
    /// A break-glass's reason and hours are held to break-glass open's rules (BreakGlassReason)
    /// before anything is written, for a team in the registry and a person on the list, which the
    /// route would otherwise take: the hours 1 to 72, the reason 10 to 500 characters once trimmed,
    /// and nothing in it a mail program could read as an address or a link.
    /// </summary>
    [Theory]
    [MemberData(nameof(BreakGlassesRefused))]
    public async Task ABreakGlassReasonOrHoursTheCommandWouldRefuseIsNotAskedFor(int hours, string reason)
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session)).Status);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, hours, reason), ada.Session)));
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.operator_action"));
    }

    /// <summary>
    /// A break-glass's reason and hours are held to break-glass open's rules (BreakGlassReason)
    /// before anything is written, for a team in the registry and a person on the list, which the
    /// route would otherwise take: the hours 1 to 72, the reason 10 to 500 characters once trimmed,
    /// and nothing in it a mail program could read as an address or a link.
    /// </summary>
    [Theory]
    [InlineData(0, "Looking into a report of abuse")]
    [InlineData(73, "Looking into a report of abuse")]
    [InlineData(4, "  Too short  ")]
    [InlineData(4, "A report of abuse, see www.example.com")]
    [InlineData(4, "A report of abuse from someone@example.com")]
    public async Task ABreakGlassReasonOrHoursTheCommandWouldRefuseIsNotAskedFor(int hours, string reason)
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session)).Status);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, hours, reason), ada.Session)));
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.operator_action"));
    }

    /// <summary>
    /// A start that fails leaves the action approved and waiting; the job started again takes it.
    /// The command run again after takes nothing: an action is done once.
    /// </summary>
    [Fact]
    public async Task AnActionWhoseJobDidNotStartIsTakenByTheNext()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);

        Assert.Equal("""{"approved":true,"started":false}""", (await ApproveAsync(site, ada, asked)).Body);
        var waiting = await site.PostAsync(MasterApi.ActionsRoute, "{}", ada.Session);
        Assert.Equal("approved, waiting for the job", Assert.Single(waiting.Json.GetProperty("actions").EnumerateArray()).GetProperty("stands").GetString());

        job.Fails = false;
        Assert.Equal("""{"started":true}""", (await site.PostAsync(MasterApi.ActionRunRoute, "{}", ada.Session)).Body);
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));

        var (exit, said) = await InProcessActionJob.RunAsync(cluster, job.Mail, "again", Cancel);
        Assert.Equal(0, exit);
        Assert.EndsWith("operator-action: done: took 0 actions.\n", said, StringComparison.Ordinal);
        Assert.Single(job.Mail.Sent);
    }

    /// <summary>
    /// The command does not do an approval over an hour old, nor one whose key is no longer a live
    /// key of a live operator (the operator's keys replaced, or the operator removed, since);
    /// either is ended with why, and its address deleted.
    /// </summary>
    [Theory]
    [InlineData("update operator.operator_action set approved_at = approved_at - interval '61 minutes'", "refused: not started within an hour of its approval, which is over")]
    [InlineData("delete from operator.operator_credential", "refused: the key that approved it is no longer a live key of a live operator")]
    [InlineData(
        "delete from operator.operator_credential where id = (select approved_with from operator.operator_action)",
        "refused: the key that approved it is no longer a live key of a live operator"
    )]
    [InlineData("update operator.operator_account set removed_at = now()", "refused: the key that approved it is no longer a live key of a live operator")]
    public async Task AnApprovalTooOldOrOfAKeyGoneIsNotDone(string since, string outcome)
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, asked)).Status);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(since, Cancel);
        }

        var (exit, said) = await InProcessActionJob.RunAsync(cluster, job.Mail, "late", Cancel);

        Assert.Equal(0, exit);
        Assert.Contains($"(make team): {outcome}.", said, StringComparison.Ordinal);
        Assert.Equal(outcome, await ScalarAsync<string>("select outcome from operator.operator_action"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action_address"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));
        Assert.Empty(job.Mail.Sent);
    }

    /// <summary>Two executions at once take two actions, one each; with one action, one takes it and the other finds none.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public async Task TwoExecutionsAtOnceTakeEachActionOnce(int actions)
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        for (var i = 0; i < actions; i++)
        {
            var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody($"Team {i}", email: $"owner{i}@new-team.example"), ada.Session);
            Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, asked)).Status);
        }

        var mail = new RecordingMail();
        var runs = await Task.WhenAll(InProcessActionJob.RunAsync(cluster, mail, "one", Cancel), InProcessActionJob.RunAsync(cluster, mail, "two", Cancel));

        Assert.All(runs, run => Assert.True(run.Exit == 0, run.Said));
        Assert.Equal(actions, mail.Sent.Count);
        Assert.Equal((long)actions, await ScalarAsync<long>("select count(*) from operator.team where name like 'Team %'"));
        Assert.Equal((long)actions, await ScalarAsync<long>("select count(*) from operator.operator_action where outcome like 'make-team: made team %'"));
    }

    /// <summary>
    /// What a sentence was made of, gone between the sentence and the touch, refuses the touch: an
    /// address deleted, or the person to take off the list taken off it already. Nothing starts.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActionWhoseContentIsGoneBeforeTheTouchIsNotApproved(bool supportPerson)
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        MasterAnswer asked;
        string gone;
        if (supportPerson)
        {
            await using (var output = new StringWriter())
            {
                Assert.Equal(
                    0,
                    await SupportPersonCommand.RunAsync(
                        ["add", World.OwnerAddress("alpha"), "Inferno Racing support"],
                        () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
                        null,
                        null,
                        output,
                        TimeProvider.System,
                        Cancel
                    )
                );
            }

            var person = await ScalarAsync<Guid>($"select id from operator.support_person where user_id = '{team.User}'");
            asked = await site.PostAsync(MasterApi.SupportRemoveRoute, new JsonObject { ["supportPerson"] = person.ToString("D") }.ToJsonString(), ada.Session);
            gone = "update operator.support_person set removed_at = now()";
        }
        else
        {
            asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
            gone = "delete from operator.operator_action_address";
        }

        Assert.Equal(HttpStatusCode.OK, asked.Status);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(gone, Cancel);
        }

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await ApproveAsync(site, ada, asked)));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where approved_at is not null"));
        Assert.Equal(0, job.Starts);
    }

    /// <summary>An operator with one key asks for nothing, reads no record and starts no job: two keys before anything.</summary>
    [Fact]
    public async Task AnOperatorWithOneKeyIsRefusedEveryActionRoute()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site, keys: 1);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session)));
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionsRoute, "{}", ada.Session)));
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionRunRoute, "{}", ada.Session)));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action"));
        Assert.Equal(0, job.Starts);
    }

    /// <summary>
    /// A break-glass for a team the registry does not have is not asked for, though its person is on
    /// the list; one asked for a team that leaves the registry before the touch is not approved.
    /// </summary>
    [Fact]
    public async Task ABreakGlassOfATeamNotInTheRegistryIsNotAskedForNorApproved()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);

        Assert.Equal(
            (HttpStatusCode.BadRequest, Refused),
            Said(await site.PostAsync(MasterApi.BreakGlassEndRoute, BreakGlassBody(Guid.CreateVersion7(), sam.Id), ada.Session))
        );
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action"));

        var end = await site.PostAsync(MasterApi.BreakGlassEndRoute, BreakGlassBody(alpha.Team, sam.Id), ada.Session);
        Assert.Equal(HttpStatusCode.OK, end.Status);
        await using (var look = cluster.AsSuperuser())
        {
            // As a purge leaves the registry, by hand: the team's rows first, then its registry row.
            await look.RunAsync("alter table operator.team disable trigger user", Cancel);
            await look.RunAsync($"delete from team.team where team_id = '{alpha.Team}'", Cancel);
            await look.RunAsync($"delete from operator.team where id = '{alpha.Team}'", Cancel);
            await look.RunAsync("alter table operator.team enable trigger user", Cancel);
        }

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await ApproveAsync(site, ada, end)));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where approved_at is not null"));
        Assert.Equal(0, job.Starts);
    }

    /// <summary>
    /// A break-glass from the tool, end to end: opened, the sentence naming the team, the person of
    /// the list, the hours and the whole reason before the touch; the job opens it as break-glass
    /// open does, mailing the team's owner and admins, and the operator's log has the action's entry
    /// and the opening's. Then ended by a second touch: the membership goes, with the action's entry
    /// and the ending's. Neither the record nor what the job printed holds the reason or an address.
    /// </summary>
    [Fact]
    public async Task ABreakGlassIsOpenedAndEndedEachOnATouch()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);

        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, "  " + BreakGlassTests.Reason + "  "), ada.Session);
        Assert.Equal(HttpStatusCode.OK, open.Status);
        Assert.Equal(
            $"Open the team “alpha” ({alpha.Team:D}) to “Sam” of the support list ({sam.Id:D}), as a viewer, for 4 hours, without the team's consent, "
                + "ending first every sign-in, pass and code of theirs there and taking the place of an ended support membership of theirs; "
                + $"its owner and admins are mailed that it is open, until when, and why: “{BreakGlassTests.Reason}”.",
            SentenceOf(open)
        );
        Assert.Equal((HttpStatusCode.OK, """{"approved":true,"started":true}"""), Said(await ApproveAsync(site, ada, open)));
        var (exit, said) = Assert.Single(job.Runs);
        Assert.True(exit == 0, said);
        Assert.Contains("break-glass: done: opened team " + alpha.Team, said, StringComparison.Ordinal);
        Assert.Equal(2, job.Mail.Sent.Count);
        var membership = await ScalarAsync<Guid>($"select id from team.membership where user_id = '{sam.User}' and by_operator");
        Assert.Equal(
            "viewer 14400",
            await ScalarAsync<string>($"select role || ' ' || extract(epoch from ends_at - created_at)::int from team.membership where id = '{membership}'")
        );
        var opened = ActionOf(open);
        Assert.Equal([$"actions/{opened:D}.json", $"break-glass/{membership:D}-opening.json"], job.Log.Written.Select(entry => entry.Name));

        var end = await site.PostAsync(MasterApi.BreakGlassEndRoute, BreakGlassBody(alpha.Team, sam.Id), ada.Session);
        Assert.Equal(
            $"End the break-glass of “Sam” of the support list ({sam.Id:D}) in the team “alpha” ({alpha.Team:D}) now, with every sign-in, pass and code of theirs there.",
            SentenceOf(end)
        );
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, end)).Status);
        Assert.True(job.Runs[1].Exit == 0, job.Runs[1].Said);
        Assert.Equal(0L, await ScalarAsync<long>($"select count(*) from team.membership where id = '{membership}'"));
        var names = job.Log.Written.Select(entry => entry.Name).ToList();
        Assert.Equal(4, names.Count);
        Assert.Equal($"actions/{ActionOf(end):D}.json", names[2]);
        Assert.StartsWith($"break-glass/{membership:D}-ending-", names[3], StringComparison.Ordinal);

        var record = await site.PostAsync(MasterApi.ActionsRoute, "{}", ada.Session);
        Assert.Equal(
            ["End the break-glass of “Sam” in “alpha”", "Open “alpha” to “Sam” for 4 hours, without its consent"],
            record.Json.GetProperty("actions").EnumerateArray().Select(action => action.GetProperty("what").GetString())
        );
        Assert.All(record.Json.GetProperty("actions").EnumerateArray(), action => Assert.Equal("ended", action.GetProperty("stands").GetString()));
        foreach (var text in new[] { record.Body, job.Runs[0].Said, job.Runs[1].Said })
        {
            Assert.DoesNotContain(BreakGlassTests.Reason, text, StringComparison.Ordinal);
            Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// What the sentences say beyond the membership is what the steps do: a sign-in, a pass and a
    /// code of the support account's in the team, made before the opening, are ended by it, and a
    /// code made while it is open is ended with it.
    /// </summary>
    [Fact]
    public async Task ABreakGlassEndsTheSupportAccountsSignInsPassesAndCodesThereAsItsSentencesSay()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        await PlantAsync(alpha.Team, sam.User, signIn: true);

        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session);
        Assert.Contains("ending first every sign-in, pass and code of theirs there", SentenceOf(open), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, open)).Status);
        Assert.True(job.Runs[0].Exit == 0, job.Runs[0].Said);
        Assert.Equal("passes 0, codes 0, sign-ins 0", await LiveAsync(alpha.Team, sam.User));

        await PlantAsync(alpha.Team, sam.User, signIn: false);
        Assert.Equal("passes 1, codes 1, sign-ins 0", await LiveAsync(alpha.Team, sam.User));
        var end = await site.PostAsync(MasterApi.BreakGlassEndRoute, BreakGlassBody(alpha.Team, sam.Id), ada.Session);
        Assert.EndsWith("with every sign-in, pass and code of theirs there.", SentenceOf(end), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, end)).Status);
        Assert.True(job.Runs[1].Exit == 0, job.Runs[1].Said);
        Assert.Contains("with 0 sign-ins, 1 passes and 1 codes there", job.Runs[1].Said, StringComparison.Ordinal);
        Assert.Equal("passes 0, codes 0, sign-ins 0", await LiveAsync(alpha.Team, sam.User));
    }

    /// <summary>A pass and an unused code of the account's in the team, and a sign-in where asked, as the sign-in host makes them.</summary>
    private async Task PlantAsync(Guid team, Guid user, bool signIn)
    {
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            Cancel,
            ("user", user),
            ("team", team),
            ("hash", World.MadeUp())
        );
        await look.RunAsync(
            "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) "
                + "values (@user, @team, 'web', @hash, @challenge, now() + interval '1 minute')",
            Cancel,
            ("user", user),
            ("team", team),
            ("hash", World.MadeUp()),
            ("challenge", World.MadeUp())
        );
        if (signIn)
        {
            await look.RunAsync(
                "insert into account.sign_in (user_id, team_id, kind, credential_hash, expires_at) values (@user, @team, 'browser', @hash, now() + interval '90 days')",
                Cancel,
                ("user", user),
                ("team", team),
                ("hash", World.MadeUp())
            );
        }
    }

    /// <summary>The account's passes, unused codes and unrevoked sign-ins in the team, counted.</summary>
    private async Task<string> LiveAsync(Guid team, Guid user)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select format('passes %s, codes %s, sign-ins %s',
                (select count(*) from account.page_pass where team_id = @team and user_id = @user),
                (select count(*) from account.auth_code where team_id = @team and user_id = @user and used_at is null),
                (select count(*) from account.sign_in where team_id = @team and user_id = @user and revoked_at is null))
            """,
            Cancel,
            ("team", team),
            ("user", user)
        );
    }

    /// <summary>
    /// The entry of each action the command takes: ids, the kind, the hours and times, written as
    /// the action starts; never a name, a reason or an address, though the action has each.
    /// </summary>
    [Fact]
    public async Task EachActionHasAnEntryOfIdsAndTimesAlone()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var made = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, made)).Status);
        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, open)).Status);

        var (operatorId, key) = await KeyThatApprovedAsync(ActionOf(open));
        var entries = job.Log.Written.Where(entry => entry.Name.StartsWith("actions/", StringComparison.Ordinal)).ToList();
        Assert.Equal([$"actions/{ActionOf(made):D}.json", $"actions/{ActionOf(open):D}.json"], entries.Select(entry => entry.Name));
        using var entry = JsonDocument.Parse(entries[1].Entry);
        Assert.Equal(
            [
                "action=operator action begun",
                $"id={ActionOf(open):D}",
                "kind=break-glass open",
                $"operator={operatorId:D}",
                $"approvedWith={key:D}",
                $"team={alpha.Team:D}",
                $"supportPerson={sam.Id:D}",
                "hours=4",
                "askedAt",
                "approvedAt",
                "at",
                "execution=operator-action-2",
            ],
            entry.RootElement.EnumerateObject().Select(property => property.Name.EndsWith("At", StringComparison.Ordinal) || property.Name == "at"
                ? property.Name
                : $"{property.Name}={property.Value}")
        );
        foreach (var (_, written) in entries)
        {
            var text = System.Text.Encoding.UTF8.GetString(written);
            Assert.DoesNotContain(BreakGlassTests.Reason, text, StringComparison.Ordinal);
            Assert.DoesNotContain("New Team", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Bea Owner", text, StringComparison.Ordinal);
            Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// An action whose entry the operator's log does not take is not done: ended failed, its
    /// address gone, nothing made and nobody mailed, and never taken again. With no log named,
    /// the command takes no action at all: it waits, approved, for a run that has one.
    /// </summary>
    [Fact]
    public async Task NoActionIsDoneWithoutItsEntry()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session))).Status);

        await using (var output = new StringWriter())
        {
            var none = await OperatorActionCommand.RunAsync(
                [],
                "no log",
                Deployment.Staging,
                () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
                job.Mail,
                null,
                output,
                TimeProvider.System,
                InvitationLink.NewToken,
                Cancel
            );
            Assert.Equal(1, none);
            Assert.Equal(
                "operator-action: refused: this environment names no operator's log (INFERNO_OPERATOR_LOG), which each action is written to. No action is taken.\n",
                output.ToString().ReplaceLineEndings("\n")
            );
        }

        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where started_at is not null"));

        var failing = new BreakGlassTests.RecordingLog { Fails = new OperatorLogFailed("Storage stopped answering") };
        var (exit, said) = await InProcessActionJob.RunAsync(cluster, job.Mail, "failing log", Cancel, failing);
        Assert.Equal(1, exit);
        const string Outcome = "operator-action: failed: the operator's log took no entry of the action (Storage stopped answering). Nothing is done.";
        Assert.Contains(Outcome, said, StringComparison.Ordinal);
        Assert.Equal(Outcome, await ScalarAsync<string>("select outcome from operator.operator_action"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action_address"));
        Assert.Empty(job.Mail.Sent);

        var (again, saidAgain) = await InProcessActionJob.RunAsync(cluster, job.Mail, "again", Cancel);
        Assert.Equal(0, again);
        Assert.EndsWith("operator-action: done: took 0 actions.\n", saidAgain, StringComparison.Ordinal);
    }

    /// <summary>
    /// A person taken off the support list by an action, while a break-glass of theirs is open:
    /// the break-glass ends with them, and the log has the action's entry and the ending's, as
    /// support-person remove by hand writes it.
    /// </summary>
    [Fact]
    public async Task APersonTakenOffTheListByAnActionEndsTheirBreakGlassWithItsEntry()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, open)).Status);
        var membership = await ScalarAsync<Guid>($"select id from team.membership where user_id = '{sam.User}' and by_operator");

        var remove = await site.PostAsync(MasterApi.SupportRemoveRoute, new JsonObject { ["supportPerson"] = sam.Id.ToString("D") }.ToJsonString(), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, remove)).Status);

        Assert.True(job.Runs[1].Exit == 0, job.Runs[1].Said);
        Assert.Equal(0L, await ScalarAsync<long>($"select count(*) from team.membership where id = '{membership}'"));
        var names = job.Log.Written.Select(entry => entry.Name).ToList();
        Assert.Equal(4, names.Count);
        Assert.Equal($"actions/{ActionOf(remove):D}.json", names[2]);
        Assert.StartsWith($"break-glass/{membership:D}-ending-", names[3], StringComparison.Ordinal);
    }

    /// <summary>
    /// A removal from the list, approved while a break-glass of the person's is open, run where no
    /// operator's log is named: not taken, so the break-glass it would end stays open, with no
    /// ending unwritten; the person stays on the list and the action waits, approved and not
    /// started. A run that has the log then takes it, ending the break-glass with its entry.
    /// </summary>
    [Fact]
    public async Task ARemovalThatWouldEndABreakGlassWaitsForARunWithTheLog()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var log = new BreakGlassTests.RecordingLog();
        var mail = new RecordingMail();
        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, open)).Status);
        var (opened, saidOpening) = await InProcessActionJob.RunAsync(cluster, mail, "opening", Cancel, log);
        Assert.True(opened == 0, saidOpening);
        var membership = await ScalarAsync<Guid>($"select id from team.membership where user_id = '{sam.User}' and by_operator");

        var remove = await site.PostAsync(MasterApi.SupportRemoveRoute, new JsonObject { ["supportPerson"] = sam.Id.ToString("D") }.ToJsonString(), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, remove)).Status);
        await using (var output = new StringWriter())
        {
            var none = await OperatorActionCommand.RunAsync(
                [],
                "no log",
                Deployment.Staging,
                () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
                mail,
                null,
                output,
                TimeProvider.System,
                InvitationLink.NewToken,
                Cancel
            );
            Assert.Equal(1, none);
        }

        Assert.Equal(0L, await ScalarAsync<long>($"select count(*) from operator.operator_action where id = '{ActionOf(remove)}' and started_at is not null"));
        Assert.Equal(0L, await ScalarAsync<long>($"select count(*) from operator.support_person where id = '{sam.Id}' and removed_at is not null"));
        Assert.Equal(1L, await ScalarAsync<long>($"select count(*) from team.membership where id = '{membership}' and ends_at > now()"));
        Assert.Equal(2, log.Written.Count);

        var (removed, saidRemoval) = await InProcessActionJob.RunAsync(cluster, mail, "removal", Cancel, log);
        Assert.True(removed == 0, saidRemoval);
        Assert.Equal(0L, await ScalarAsync<long>($"select count(*) from team.membership where id = '{membership}'"));
        Assert.Equal($"actions/{ActionOf(remove):D}.json", log.Written[2].Name);
        Assert.StartsWith($"break-glass/{membership:D}-ending-", log.Written[3].Name, StringComparison.Ordinal);
    }

    /// <summary>
    /// The command's own rules for a break-glass, reached with no check of the tool's in front: an
    /// approved opening written as a held master service could write it, for a person who is not on
    /// the list, is ended refused by break-glass open's step, with its entry, and nothing is made.
    /// </summary>
    [Fact]
    public async Task ABreakGlassForSomeoneOffTheListIsRefusedByItsCommand()
    {
        var (alpha, _, _) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        await OperatorAsync(site);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(
                $$"""
                insert into operator.operator_action (operator_id, session_id, kind, team_id, support_person_id, reason, hours, state,
                    approved_at, approved_with)
                select o.id, uuidv7(), 'break-glass open', '{{alpha.Team}}', uuidv7(), '{{BreakGlassTests.Reason}}', 4, '{}',
                    now(), c.id
                from operator.operator_account o join operator.operator_credential c on c.operator_id = o.id and c.place = 1
                """,
                Cancel
            );
        }

        var log = new BreakGlassTests.RecordingLog();
        var mail = new RecordingMail();
        var (exit, said) = await InProcessActionJob.RunAsync(cluster, mail, "held master", Cancel, log);

        Assert.Equal(0, exit);
        Assert.Contains("(break-glass open): break-glass: refused: ", said, StringComparison.Ordinal);
        Assert.StartsWith("break-glass: refused: ", await ScalarAsync<string>("select outcome from operator.operator_action"), StringComparison.Ordinal);
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from team.membership where by_operator"));
        Assert.StartsWith("actions/", Assert.Single(log.Written).Name, StringComparison.Ordinal);
        Assert.Empty(mail.Sent);
    }

    /// <summary>
    /// A break-glass on a team that is not active is asked for and approved, the registry having
    /// it, and refused by break-glass open's own step: nothing is made and nobody is mailed, and
    /// the action's entry says it was begun.
    /// </summary>
    [Fact]
    public async Task ABreakGlassOnATeamNotActiveIsRefusedByItsCommand()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync($"update operator.team set status = 'suspended', status_reason = 'unpaid' where id = '{alpha.Team}'", Cancel);
        }

        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 1, BreakGlassTests.Reason), ada.Session);
        Assert.Contains(" for 1 hour, ", SentenceOf(open), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, open)).Status);

        var (exit, said) = Assert.Single(job.Runs);
        Assert.Equal(0, exit);
        Assert.Contains("(break-glass open): break-glass: refused: ", said, StringComparison.Ordinal);
        Assert.StartsWith("break-glass: refused: ", await ScalarAsync<string>("select outcome from operator.operator_action"), StringComparison.Ordinal);
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from team.membership where by_operator"));
        Assert.Empty(job.Mail.Sent);
        Assert.Equal($"actions/{ActionOf(open):D}.json", Assert.Single(job.Log.Written).Name);
    }

    /// <summary>
    /// The command's own checks, reached with no check of the tool's in front, on an approved make
    /// team written as a held master service could write it: one approved with a live key of
    /// another live operator is ended refused, as one whose key is gone; one with no address is
    /// ended refused for it. Neither is done.
    /// </summary>
    [Theory]
    [InlineData("Bea Operator", true, "refused: the key that approved it is no longer a live key of a live operator")]
    [InlineData("Ada Operator", false, "refused: its address is gone")]
    public async Task TheCommandChecksTheKeysOperatorAndTheAddressItself(string keyOf, bool address, string outcome)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        await OperatorAsync(site);
        await OperatorAsync(site, "Bea Operator");
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(
                $$"""
                with action as (
                    insert into operator.operator_action (operator_id, session_id, kind, name, state, approved_at, approved_with)
                    select o.id, uuidv7(), 'make team', 'New Team', '{}', now(),
                        (select c.id from operator.operator_credential c join operator.operator_account k on k.id = c.operator_id
                         where k.name = @keyOf and c.place = 1)
                    from operator.operator_account o where o.name = 'Ada Operator'
                    returning id)
                insert into operator.operator_action_address (action_id, email, owner_name)
                select id, '{{Owner}}', 'Bea Owner' from action where @address
                """,
                Cancel,
                ("keyOf", keyOf),
                ("address", address)
            );
        }

        var mail = new RecordingMail();
        var (exit, said) = await InProcessActionJob.RunAsync(cluster, mail, "written", Cancel);

        Assert.Equal(0, exit);
        Assert.Contains($"(make team): {outcome}.", said, StringComparison.Ordinal);
        Assert.Equal(outcome, await ScalarAsync<string>("select outcome from operator.operator_action"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action_address"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));
        Assert.Empty(mail.Sent);
    }

    /// <summary>The command takes no arguments: what it does is in the actions' rows alone.</summary>
    [Fact]
    public async Task TheCommandTakesNoArguments()
    {
        await using var output = new StringWriter();
        var exit = await OperatorActionCommand.RunAsync(
            ["make-team", "Team", "Owner", "owner@example.com"],
            "by hand",
            Deployment.Staging,
            () => throw new InvalidOperationException("The command opened its database."),
            new RecordingMail(),
            new BreakGlassTests.RecordingLog(),
            output,
            TimeProvider.System,
            InvitationLink.NewToken,
            Cancel
        );

        Assert.Equal(2, exit);
    }

    /// <summary>
    /// Of an action, the master tool's role may insert what it asks with and update its approval,
    /// nothing else: not what the sentence was made of, not how it ended, not a row written
    /// approved; and an address it may add, never change or delete.
    /// </summary>
    [Theory]
    [InlineData("update operator.operator_action set name = 'Other Team'")]
    [InlineData("update operator.operator_action set kind = 'support person add'")]
    [InlineData("update operator.operator_action set state = state")]
    [InlineData("update operator.operator_action set asked_at = asked_at")]
    [InlineData("update operator.operator_action set outcome = 'done'")]
    [InlineData("update operator.operator_action set started_at = now()")]
    [InlineData("update operator.operator_action_address set email = 'other@example.com'")]
    [InlineData("delete from operator.operator_action_address")]
    [InlineData("delete from operator.operator_action")]
    [InlineData("update operator.support_person set name = 'Someone Else'")]
    [InlineData("update operator.team set name = 'Other Team'")]
    [InlineData(
        "insert into operator.operator_action (operator_id, session_id, kind, name, state, asked_at) "
            + "select operator_id, session_id, kind, name, state, now() - interval '1 hour' from operator.operator_action"
    )]
    [InlineData(
        "insert into operator.operator_action (operator_id, session_id, kind, name, state, approved_at, approved_with) "
            + "select operator_id, session_id, kind, name, state, now(), uuidv7() from operator.operator_action"
    )]
    public async Task OfAnActionTheToolMayWriteItsAskingAndItsApprovalAlone(string statement)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session)).Status);

        await RefusedAsync(TestCluster.Logins.Master, Roles.Master, statement);
    }

    /// <summary>
    /// Of an action, the sign-in service's role may write how it ended and nothing the sentence was
    /// made of: it may delete an address and never change one, and it approves nothing. Of the
    /// operator's accounts and keys it reads whether one is live, nothing more.
    /// </summary>
    [Theory]
    [InlineData("update operator.operator_action set name = 'Other Team'")]
    [InlineData("update operator.operator_action set kind = 'support person add'")]
    [InlineData("update operator.operator_action set support_person_id = uuidv7()")]
    [InlineData("update operator.operator_action set team_id = uuidv7()")]
    [InlineData("update operator.operator_action set reason = 'Another reason'")]
    [InlineData("update operator.operator_action set hours = 72")]
    [InlineData("update operator.operator_action set state = state")]
    [InlineData("update operator.operator_action set approved_at = now()")]
    [InlineData("update operator.operator_action set approved_with = uuidv7()")]
    [InlineData("update operator.operator_action_address set email = 'other@example.com'")]
    [InlineData("update operator.operator_action_address set owner_name = 'Someone Else'")]
    [InlineData("insert into operator.operator_action_address (action_id, email) select id, 'other@example.com' from operator.operator_action")]
    [InlineData("delete from operator.operator_action")]
    [InlineData("update operator.operator_account set removed_at = now()")]
    [InlineData("update operator.support_person set name = 'Someone Else'")]
    [InlineData("update operator.team set name = 'Other Team'")]
    [InlineData("select public_key from operator.operator_credential")]
    [InlineData("select name from operator.operator_account")]
    public async Task OfAnActionTheCommandMayWriteHowItEndedAlone(string statement)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session)).Status);

        await RefusedAsync(TestCluster.Logins.SignIn, Roles.SignIn, statement);
    }

    /// <summary>The statement, sent as the role, is refused for want of a right.</summary>
    private async Task RefusedAsync(string login, string role, string statement)
    {
        await using var database = cluster.As(login, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync($"set local role {role}", Cancel);
        var failed = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => connection.RunAsync(statement, Cancel));
        Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, failed.SqlState);
    }

    private static (HttpStatusCode, string) Said(MasterAnswer answer) => (answer.Status, answer.Body);
}
