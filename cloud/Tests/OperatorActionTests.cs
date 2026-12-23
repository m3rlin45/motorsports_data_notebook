using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Master;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

internal sealed class InProcessActionJob(TestCluster cluster) : IOperatorActionJob
{
    public RecordingMail Mail { get; } = new();

    public BreakGlassTests.RecordingLog Log { get; } = new();

    public bool Fails { get; set; }

    public int Starts { get; private set; }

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

    public static async Task<(int Exit, string Said)> RunAsync(
        TestCluster cluster,
        IMailSender mail,
        string execution,
        CancellationToken cancel,
        IOperatorLog? log = null,
        Deployment? deployment = null
    )
    {
        await using var output = new StringWriter();
        var exit = await OperatorActionCommand.RunAsync(
            [],
            execution,
            deployment ?? Deployment.Staging,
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

[Collection(DatabaseCollection.Name)]
public sealed class OperatorActionTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Refused = """{"error":"refused"}""";

    private const string Owner = "owner@new-team.example";

    private sealed record Operator(string Session, string? Assertion);

    private static async Task<Operator> OperatorAsync(MasterSite site, string? assertion = null, string? previous = null)
    {
        var signedIn = await site.PostAsync(MasterApi.SignInRoute, "{}", previous, assertion: assertion);
        Assert.Equal(HttpStatusCode.OK, signedIn.Status);
        return new Operator(Assert.IsType<string>(signedIn.Session), assertion);
    }

    private static string MakeTeamBody(string name = "New Team", string owner = "Bea Owner", string email = Owner) =>
        new JsonObject { ["name"] = name, ["ownerName"] = owner, ["email"] = email }.ToJsonString();

    private const string TestOwner = "owner@inferno.invalid";

    private const string TestTeamBody = $$"""{"name":"Tango","ownerName":"Tess Owner","email":"{{TestOwner}}","isTest":true}""";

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

    private async Task<(Guid Operator, Guid Session)> ApproverAsync(Guid action)
    {
        await using var look = cluster.AsSuperuser();
        return (
            await look.ScalarAsync<Guid>("select operator_id from operator.operator_action where id = @id", Cancel, ("id", action)),
            await look.ScalarAsync<Guid>("select session_id from operator.operator_action where id = @id", Cancel, ("id", action))
        );
    }

    private static string ConfirmationOf(MasterAnswer asked) => asked.Json.GetProperty("confirmation").GetString()!;

    private static string ApproveBody(MasterAnswer asked, string confirmation) =>
        new JsonObject { ["action"] = ActionOf(asked).ToString("D"), ["confirmation"] = confirmation }.ToJsonString();

    private static Guid ActionOf(MasterAnswer asked) => asked.Json.GetProperty("action").GetGuid();

    private static string SentenceOf(MasterAnswer asked) => asked.Json.GetProperty("sentence").GetString()!;

    private static async Task<MasterAnswer> ApproveAsync(MasterSite site, Operator who, MasterAnswer asked) =>
        await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(asked, ConfirmationOf(asked)), who.Session, assertion: who.Assertion);

    private async Task<T> ScalarAsync<T>(string query)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(query, Cancel);
    }

    [Fact]
    public async Task ATeamIsMadeOnceTheOperatorConfirmsTheAction()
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
        Assert.Equal(IapSigner.Operator, shown.GetProperty("operator").GetString());
        Assert.StartsWith("make-team: made team ", shown.GetProperty("outcome").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("owner@", record.Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnStagingAServiceAccountApprovesTheActionItAskedFor()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var account = await OperatorAsync(site, IapSigner.Shared.Assertion(email: IapSigner.Pipeline, subject: IapSigner.PipelineSubject));
        Assert.Equal(IapSigner.PipelineSubject, await ScalarAsync<string>("select iap_subject from operator.operator_account"));

        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), account.Session, assertion: account.Assertion);
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ApproveAsync(site, account with { Assertion = null }, asked)).Status);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, account, asked)).Status);

        var (exit, said) = Assert.Single(job.Runs);
        Assert.True(exit == 0, said);
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));
    }

    // The whole way with no person and no mailbox (#976, #977): a service account asks for a test team, approves it,
    // reads its owner's link and opens the invitation with it.
    [Fact]
    public async Task OnStagingAServiceAccountMakesATestTeamAndOpensItsOwnersInvitation()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var account = await OperatorAsync(site, IapSigner.Shared.Assertion(email: IapSigner.Pipeline, subject: IapSigner.PipelineSubject));
        Task<MasterAnswer> PostAsync(string route, string body = "{}") => site.PostAsync(route, body, account.Session, assertion: account.Assertion);

        var asked = await PostAsync(MasterApi.MakeTeamRoute, TestTeamBody);
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        Assert.Equal($"Make the test team “Tango”, and hold the invitation of its owner, Tess Owner, at {TestOwner}: it is not mailed.", SentenceOf(asked));
        Assert.Equal("""{"approved":true,"started":true}""", (await ApproveAsync(site, account, asked)).Body);
        var (exit, said) = Assert.Single(job.Runs);
        Assert.True(exit == 0, said);

        var shown = Assert.Single((await PostAsync(MasterApi.ActionsRoute)).Json.GetProperty("actions").EnumerateArray());
        Assert.Equal("Make the test team “Tango”", shown.GetProperty("what").GetString());
        var team = Assert.Single((await PostAsync(MasterApi.HomeRoute)).Json.GetProperty("teams").EnumerateArray());
        Assert.Equal(("Tango", true), (team.GetProperty("name").GetString(), team.GetProperty("isTest").GetBoolean()));

        var held = await PostAsync(MasterApi.HeldLinkRoute, $$"""{"email":"{{TestOwner}}","kind":"{{HeldMail.Invitation}}"}""");
        Assert.Equal(HttpStatusCode.OK, held.Status);
        var link = held.Json.GetProperty("link").GetString()!;
        var opens = $"{Deployment.Staging.WebOrigin}{InvitationLink.Path}#";
        Assert.StartsWith(opens, link, StringComparison.Ordinal);
        var invitation = Assert.IsType<InvitationLink>(InvitationLink.FromFragment(link[opens.Length..]));
        Assert.Equal(team.GetProperty("id").GetGuid(), invitation.Team);
        await using var signIn = new SignInSite(cluster);
        var opened = await signIn.OpenAsync(invitation);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        Assert.Contains("Tango", opened.Body, StringComparison.Ordinal);

        Assert.Empty(job.Mail.Sent);
        foreach (var secret in new[] { TestOwner, link[opens.Length..] })
        {
            Assert.DoesNotContain(secret, said + shown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(site.Log.Lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    // The same calls: a service account's are all refused, and a person's from the one that asks for the test team.
    [Fact]
    public async Task InProductionNobodyMakesATestTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job, deployment: Deployment.Production);
        var (audience, origin) = (Deployment.Production.MasterIapAudience, Deployment.Production.MasterOrigin);
        var account = IapSigner.Shared.Assertion(audience, IapSigner.Pipeline, subject: IapSigner.PipelineSubject);
        var person = IapSigner.Shared.Assertion(audience);
        var session = (await site.PostAsync(MasterApi.SignInRoute, origin: origin, assertion: person)).Session;
        Assert.NotNull(session);

        var approve = new JsonObject { ["action"] = Guid.CreateVersion7().ToString("D"), ["confirmation"] = Secret.New().Text }.ToJsonString();
        foreach (
            var (route, body, asPerson) in new[]
            {
                (MasterApi.SignInRoute, "{}", HttpStatusCode.OK),
                (MasterApi.MakeTeamRoute, TestTeamBody, HttpStatusCode.BadRequest),
                (MasterApi.ActionApproveRoute, approve, HttpStatusCode.BadRequest),
                (MasterApi.HeldLinkRoute, $$"""{"email":"{{TestOwner}}","kind":"{{HeldMail.Invitation}}"}""", HttpStatusCode.NotFound),
            }
        )
        {
            Assert.Equal((route, HttpStatusCode.Forbidden), (route, (await site.PostAsync(route, body, session, origin, assertion: account)).Status));
            if (route != MasterApi.SignInRoute)
            {
                Assert.Equal((route, asPerson), (route, (await site.PostAsync(route, body, session, origin, assertion: person)).Status));
            }
        }

        Assert.Contains(site.Log.Lines, line => line.Contains("a test team is made on staging alone", StringComparison.Ordinal));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action"));
        Assert.Equal(0, job.Starts);
    }

    // An action that asks for one, run by a job of another environment: no route of production's writes it.
    [Fact]
    public async Task TheCommandRefusesATestTeamAnywhereButOnStaging()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, TestTeamBody, ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, asked)).Status);

        var (exit, said) = await InProcessActionJob.RunAsync(cluster, job.Mail, "elsewhere", Cancel, deployment: Deployment.Production);

        Assert.True(exit == 0, said);
        Assert.Equal("make-team: refused: a test team is made on staging alone. Nothing is made.", await ScalarAsync<string>("select outcome from operator.operator_action"));
        Assert.Equal(0L, await ScalarAsync<long>("select (select count(*) from operator.team) + (select count(*) from operator.held_mail)"));
        Assert.Empty(job.Mail.Sent);
    }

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

        var answer = ConfirmationOf(first);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(second, answer), ada.Session)));
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(first, answer), ada.Session)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await ApproveAsync(site, ada, first)));

        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.operator_action where iap_approved_at is not null"));
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.team where name = 'New Team'"));
        Assert.Single(job.Runs);
    }

    [Fact]
    public async Task TwoApprovalsOfOneActionAtOnceApproveItOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        var body = ApproveBody(asked, ConfirmationOf(asked));

        var answers = await Task.WhenAll(
            site.PostAsync(MasterApi.ActionApproveRoute, body, ada.Session),
            site.PostAsync(MasterApi.ActionApproveRoute, body, ada.Session)
        );

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(answer => answer.Status).Order());
        Assert.Equal(1, job.Starts);
    }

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

        var otherSubject = IapSigner.Shared.Assertion(subject: "accounts.google.com:5416789");
        var bea = await OperatorAsync(site, otherSubject);
        var beas = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), bea.Session, assertion: otherSubject);
        var approval = ApproveBody(beas, ConfirmationOf(beas));
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.PostAsync(MasterApi.ActionApproveRoute, approval, bea.Session)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(MasterApi.ActionApproveRoute, approval, ada.Session)).Status);
        Assert.Equal(2L, await ScalarAsync<long>("select count(*) from operator.operator_account where iap_subject is not null"));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where iap_approved_at is not null"));
        Assert.Equal(0, job.Starts);
    }

    [Fact]
    public async Task AnActionAskedInOneSessionIsNotApprovedFromAnotherOfTheSameOperator()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var second = await OperatorAsync(site);
        Assert.Equal(2L, await ScalarAsync<long>("select count(*) from operator.operator_session where ended_at is null"));
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.ActionApproveRoute, ApproveBody(asked, ConfirmationOf(asked)), second.Session)));
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where iap_approved_at is not null"));
        Assert.Equal(0, job.Starts);

        Assert.Equal("""{"approved":true,"started":false}""", (await ApproveAsync(site, ada, asked)).Body);
    }

    [Theory]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"","ownerName":"Bea Owner","email":"owner@new-team.example"}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"bea@example.com","email":"owner@new-team.example"}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"not an address"}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"owner@new-team.example","hours":3}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"Owner@Inferno.Invalid"}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"owner@inferno.invalid","isTest":false}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"owner@new-team.example","isTest":true}""")]
    [InlineData(MasterApi.MakeTeamRoute, """{"name":"New Team","ownerName":"Bea Owner","email":"owner@inferno.invalid","isTest":"true"}""")]
    [InlineData(MasterApi.SupportAddRoute, """{"email":"owner@new-team.example","name":"see www.example.com"}""")]
    [InlineData(MasterApi.SupportAddRoute, """{"email":"sam@inferno.invalid","name":"Sam","isTest":true}""")]
    [InlineData(MasterApi.SupportAddRoute, """{"email":"sam@inferno.invalid","name":"Sam"}""")]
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

    [Theory]
    [InlineData(73, "Looking into a report of abuse")]
    [InlineData(4, "A report of abuse, see www.example.com")]
    public async Task ABreakGlassReasonOrHoursTheCommandWouldRefuseIsNotAskedFor(int hours, string reason)
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session)).Status);

        Assert.Equal((HttpStatusCode.BadRequest, Refused), Said(await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, hours, reason), ada.Session)));
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.operator_action"));
    }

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

    [Theory]
    [InlineData("update operator.operator_action set iap_approved_at = iap_approved_at - interval '61 minutes'", "refused: not started within an hour of its approval, which is over")]
    [InlineData("update operator.operator_account set removed_at = now()", "refused: the IAP operator who approved it is no longer active")]
    public async Task AnExpiredApprovalOrAnApprovalFromARemovedOperatorIsRefused(string since, string outcome)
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActionWhoseContentIsGoneBeforeConfirmationIsNotApproved(bool supportPerson)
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
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where iap_approved_at is not null"));
        Assert.Equal(0, job.Starts);
    }

    [Fact]
    public async Task RotatingASessionEndsTheOldCookieAndItsPendingActions()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        var next = await OperatorAsync(site, previous: ada.Session);

        Assert.Equal(HttpStatusCode.Unauthorized, (await ApproveAsync(site, ada, asked)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ApproveAsync(site, next, asked)).Status);
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.operator_session where ended_at is not null"));
        Assert.Equal(0, job.Starts);
    }

    [Fact]
    public async Task APreIapSessionIsRefusedEvenForTheSameOperator()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        await OperatorAsync(site);
        var oldSession = Secret.New();
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(
                """
                insert into operator.operator_session (operator_id, token_hash, created_at, expires_at)
                select id, @hash, now(), now() + interval '10 minutes' from operator.operator_account
                """,
                Cancel,
                ("hash", oldSession.Hash)
            );
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), oldSession.Text)).Status);
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action"));
        Assert.Equal(0, job.Starts);
    }

    [Fact]
    public async Task ARemovedSubjectCannotSignBackInAsANewOperator()
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster);
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync("update operator.operator_account set removed_at = now()", Cancel);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await ApproveAsync(site, ada, asked)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.PostAsync(MasterApi.SignInRoute, "{}")).Status);
        Assert.Equal(1L, await ScalarAsync<long>("select count(*) from operator.operator_account"));
        Assert.Equal(0, job.Starts);
    }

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
        Assert.Equal(0L, await ScalarAsync<long>("select count(*) from operator.operator_action where iap_approved_at is not null"));
        Assert.Equal(0, job.Starts);
    }

    [Fact]
    public async Task ABreakGlassIsOpenedAndEndedWithSeparateConfirmations()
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
        Assert.All(record.Json.GetProperty("actions").EnumerateArray(), action =>
        {
            Assert.Equal("ended", action.GetProperty("stands").GetString());
            Assert.Equal(IapSigner.Operator, action.GetProperty("operator").GetString());
        });
        var withoutOperatorAddress = record.Body.Replace(IapSigner.Operator, "", StringComparison.Ordinal);
        foreach (var text in new[] { withoutOperatorAddress, job.Runs[0].Said, job.Runs[1].Said })
        {
            Assert.DoesNotContain(BreakGlassTests.Reason, text, StringComparison.Ordinal);
            Assert.DoesNotContain("@", text, StringComparison.Ordinal);
            Assert.DoesNotContain("accounts.google.com:", text, StringComparison.Ordinal);
            Assert.DoesNotContain(ConfirmationOf(open), text, StringComparison.Ordinal);
        }
    }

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

        var (operatorId, sessionId) = await ApproverAsync(ActionOf(open));
        var entries = job.Log.Written.Where(entry => entry.Name.StartsWith("actions/", StringComparison.Ordinal)).ToList();
        Assert.Equal([$"actions/{ActionOf(made):D}.json", $"actions/{ActionOf(open):D}.json"], entries.Select(entry => entry.Name));
        using var entry = JsonDocument.Parse(entries[1].Entry);
        Assert.Equal(
            [
                "action=operator action begun",
                $"id={ActionOf(open):D}",
                "kind=break-glass open",
                $"operator={operatorId:D}",
                $"session={sessionId:D}",
                "approvalMethod=iap",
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
            Assert.DoesNotContain("accounts.google.com:", text, StringComparison.Ordinal);
            Assert.DoesNotContain(ConfirmationOf(open), text, StringComparison.Ordinal);
        }
    }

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

    [Fact]
    public async Task ABreakGlassForSomeoneOffTheListIsRefusedByItsCommand()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var open = await site.PostAsync(MasterApi.BreakGlassOpenRoute, BreakGlassBody(alpha.Team, sam.Id, 4, BreakGlassTests.Reason), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, open)).Status);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync("update operator.support_person set removed_at = now() where id = @id", Cancel, ("id", sam.Id));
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

    [Theory]
    [InlineData("update operator.operator_action set approved_at = iap_approved_at, approved_with = uuidv7(), iap_approved_at = null, confirmation_hash = null",
        "refused: the action was approved before IAP confirmation")]
    [InlineData("delete from operator.operator_action_address", "refused: its address is gone")]
    public async Task TheCommandRefusesLegacyApprovalsAndMissingAddresses(string changed, string outcome)
    {
        await World.DeployAsync(cluster, Cancel);
        var job = new InProcessActionJob(cluster) { Fails = true };
        await using var site = new MasterSite(cluster, job);
        var ada = await OperatorAsync(site);
        var asked = await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(site, ada, asked)).Status);
        await using (var look = cluster.AsSuperuser())
        {
            await look.RunAsync(changed, Cancel);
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

    [Fact]
    public async Task OfAnActionTheToolMayWriteItsAskingAndItsApprovalAlone()
    {
        string[] statements =
        [
            "update operator.operator_action set name = 'Other Team'",
            "update operator.operator_action set kind = 'support person add'",
            "update operator.operator_action set is_test = true",
            "update operator.operator_action set state = state",
            "update operator.operator_action set confirmation_hash = confirmation_hash",
            "update operator.operator_action set asked_at = asked_at",
            "update operator.operator_account set iap_subject = iap_subject",
            "update operator.operator_action set outcome = 'done'",
            "update operator.operator_action set started_at = now()",
            "update operator.operator_action_address set email = 'other@example.com'",
            "delete from operator.operator_action_address",
            "delete from operator.operator_action",
            "update operator.support_person set name = 'Someone Else'",
            "update operator.team set name = 'Other Team'",
            "insert into operator.operator_action (operator_id, session_id, kind, name, state, asked_at) "
                + "select operator_id, session_id, kind, name, state, now() - interval '1 hour' from operator.operator_action",
            "insert into operator.operator_action (operator_id, session_id, kind, name, state, approved_at, approved_with) "
                + "select operator_id, session_id, kind, name, state, now(), uuidv7() from operator.operator_action",
        ];

        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session)).Status);

        await Assert.AllAsync(statements, statement => RefusedAsync(TestCluster.Logins.Master, Roles.Master, statement));
    }

    [Fact]
    public async Task OfAnActionTheCommandMayWriteHowItEndedAlone()
    {
        string[] statements =
        [
            "update operator.operator_action set name = 'Other Team'",
            "update operator.operator_action set kind = 'support person add'",
            "update operator.operator_action set support_person_id = uuidv7()",
            "update operator.operator_action set team_id = uuidv7()",
            "update operator.operator_action set reason = 'Another reason'",
            "update operator.operator_action set hours = 72",
            "update operator.operator_action set is_test = true",
            "update operator.operator_action set state = state",
            "update operator.operator_action set confirmation_hash = confirmation_hash",
            "update operator.operator_action set approved_at = now()",
            "update operator.operator_action set iap_approved_at = now()",
            "update operator.operator_action set approved_with = uuidv7()",
            "update operator.operator_action_address set email = 'other@example.com'",
            "update operator.operator_action_address set owner_name = 'Someone Else'",
            "insert into operator.operator_action_address (action_id, email) select id, 'other@example.com' from operator.operator_action",
            "delete from operator.operator_action",
            "update operator.operator_account set removed_at = now()",
            "update operator.support_person set name = 'Someone Else'",
            "update operator.team set name = 'Other Team'",
            "select public_key from operator.operator_credential",
            "select name from operator.operator_account",
        ];

        await World.DeployAsync(cluster, Cancel);
        await using var site = new MasterSite(cluster, new InProcessActionJob(cluster));
        var ada = await OperatorAsync(site);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(MasterApi.MakeTeamRoute, MakeTeamBody(), ada.Session)).Status);

        await Assert.AllAsync(statements, statement => RefusedAsync(TestCluster.Logins.SignIn, Roles.SignIn, statement));
    }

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
