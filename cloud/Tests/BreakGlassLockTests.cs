using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The break-glass (#434 B9) against the steps that run beside it, with real concurrency: an
/// opening and a team's grant of the same account, both orders; an opening while the team removes
/// that account's ended support membership; an end while the support account picks the team, with
/// a pass it took before. Each takes the support account first and the team's lock after, so each
/// pair runs in a line and none waits on the other in a circle.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class BreakGlassLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private const string TeamsLock = "select from team.membership where team_id = @team and role = 'owner' for update";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task<(int Code, string Said)> OpenAsync(Guid team, Guid person) =>
        BreakGlassTests.RunAsync(cluster, BreakGlassTests.Opening(team, person), new RecordingMail(), new BreakGlassTests.RecordingLog(), Deployment.Staging, Cancel);

    private Task<(int Code, string Said)> EndAsync(Guid team, Guid person) =>
        BreakGlassTests.RunAsync(cluster, BreakGlassTests.Ending(team, person), null, new BreakGlassTests.RecordingLog(), Deployment.Staging, Cancel);

    /// <summary>The account's memberships of the team that are live, and how many of them the operator's.</summary>
    private Task<string> LiveAsync(Guid user, Guid team) =>
        Look<string>(
            "select format('%s live, %s by the operator', count(*), count(*) filter (where by_operator)) from team.membership where user_id = @user and team_id = @team and ends_at > now()",
            ("user", user),
            ("team", team)
        );

    /// <summary>
    /// The team's grant first: it holds the support account and waits on the team's lock, which the
    /// test holds; the opening waits on the account. Once let go the grant is made, and the
    /// opening, after it, finds the membership live and is refused.
    /// </summary>
    [Fact]
    public async Task AGrantFirstMakesTheOpeningThatWaitedRefuse()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var pass = await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel);

        Task<SignInStep<SupportGranted>> granting;
        Task<(int Code, string Said)> opening;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            granting = SupportGrantTests.GrantAsync(cluster, pass, sam.Id, Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            opening = OpenAsync(alpha.Team, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<SupportGranted>.Done>(await granting.WaitAsync(Ends, Cancel));
        var opened = await opening.WaitAsync(Ends, Cancel);
        Assert.Equal(
            (1, "break-glass: refused: the support account has a membership of the team that is no ended support membership. Nothing is made.\n"),
            opened
        );
        Assert.Equal("1 live, 0 by the operator", await LiveAsync(sam.User, alpha.Team));
    }

    /// <summary>
    /// The opening first: it holds the support account and waits on the team's lock, which the test
    /// holds; the team's grant waits on the account. Once let go the break-glass is opened, and the
    /// grant, after it, finds the membership live and is refused.
    /// </summary>
    [Fact]
    public async Task AnOpeningFirstMakesTheGrantThatWaitedRefuse()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var pass = await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel);

        Task<(int Code, string Said)> opening;
        Task<SignInStep<SupportGranted>> granting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            opening = OpenAsync(alpha.Team, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            granting = SupportGrantTests.GrantAsync(cluster, pass, sam.Id, Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(0, (await opening.WaitAsync(Ends, Cancel)).Code);
        Assert.IsType<SignInStep<SupportGranted>.Refused>(await granting.WaitAsync(Ends, Cancel));
        Assert.Equal("1 live, 1 by the operator", await LiveAsync(sam.User, alpha.Team));
    }

    /// <summary>
    /// The team removes the account's ended support membership while the operator opens: the
    /// removal holds the account and waits on the team's lock, which the test holds; the opening
    /// waits on the account. Once let go the removal is made, and the opening, after it, finds no
    /// membership and opens.
    /// </summary>
    [Fact]
    public async Task AnOpeningWhileTheTeamRemovesTheEndedMembershipOpensAfterIt()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var pass = await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        var granted = Assert.IsType<SignInStep<SupportGranted>.Done>(await SupportGrantTests.GrantAsync(cluster, pass, sam.Id, Cancel)).Made;
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "update team.membership set created_at = now() - interval '2 days', ends_at = now() - interval '1 day' where id = @id",
                Cancel,
                ("id", granted.Membership)
            );
        }

        Task<SignInStep<MemberRemoved>> removing;
        Task<(int Code, string Said)> opening;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            removing = RemoveAsync(pass, granted.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            opening = OpenAsync(alpha.Team, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel));
        var opened = await opening.WaitAsync(Ends, Cancel);
        Assert.Equal(0, opened.Code);
        Assert.DoesNotContain("replacing", opened.Said, StringComparison.Ordinal);
        Assert.Equal("1 live, 1 by the operator", await LiveAsync(sam.User, alpha.Team));
    }

    /// <summary>
    /// The support account picks the team while the operator ends the break-glass: the end holds
    /// the account and waits on the team's lock, which the test holds; the pick shares the account
    /// and waits. Once let go the end removes the membership with the pass the account took before,
    /// and the pick, after it, finds no membership and is refused.
    /// </summary>
    [Fact]
    public async Task APickDuringTheEndFindsNothingAndAPassBeforeItEndsWithIt()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        Assert.Equal(0, (await OpenAsync(alpha.Team, sam.Id)).Code);
        var before = await PickAsync(await SupportGrantTests.PassAsync(cluster, sam.User, null, Cancel), alpha.Team);
        Assert.IsType<SignInStep<PassOfTeam>.Done>(before);
        Assert.Equal(1L, await Look<long>("select count(*) from account.page_pass where user_id = @user and team_id = @team", ("user", sam.User), ("team", alpha.Team)));
        var samsPass = await SupportGrantTests.PassAsync(cluster, sam.User, null, Cancel);

        Task<(int Code, string Said)> ending;
        Task<SignInStep<PassOfTeam>> picking;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            ending = EndAsync(alpha.Team, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            picking = PickAsync(samsPass, alpha.Team);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        var ended = await ending.WaitAsync(Ends, Cancel);
        Assert.Equal(0, ended.Code);
        Assert.Contains("with 0 sign-ins, 1 passes and 0 codes there", ended.Said, StringComparison.Ordinal);
        Assert.IsType<SignInStep<PassOfTeam>.Refused>(await picking.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where user_id = @user and team_id = @team", ("user", sam.User), ("team", alpha.Team)));
        Assert.Equal("0 live, 0 by the operator", await LiveAsync(sam.User, alpha.Team));
    }

    private async Task<SignInStep<MemberRemoved>> RemoveAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(pass, membership, Cancel);
    }

    private async Task<SignInStep<PassOfTeam>> PickAsync(byte[] pass, Guid team)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).PickTeamAsync(pass, team, World.MadeUp(), Cancel);
    }
    /// <summary>An operator's log that stops inside its write, until let go: the opening's transaction open.</summary>
    private sealed class PausingLog : IOperatorLog
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WriteAsync(string name, byte[] entry, CancellationToken cancel)
        {
            Reached.TrySetResult();
            await Go.Task.WaitAsync(cancel);
        }
    }

    /// <summary>
    /// The web server removes the support person's team person while an opening is under way, the
    /// opening stopped in its log's write (security-review's race): the person an earlier, ended,
    /// break-glass was given is the web server's to remove, as nothing live names it, and the
    /// opening never takes it, but makes a person of its own, which the web server cannot see
    /// until the membership is committed with it; then the trigger refuses its removal.
    /// </summary>
    [Fact]
    public async Task TheWebServerRemovingAnEarlierPersonDuringAnOpeningLeavesTheBreakGlassIn()
    {
        var (alpha, admin, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        Assert.Equal(0, (await OpenAsync(alpha.Team, sam.Id)).Code);
        Assert.Equal(0, (await EndAsync(alpha.Team, sam.Id)).Code);
        var earlier = await Look<Guid>("select id from team.person where support_person_id = @id", ("id", sam.Id));
        var adminsSignIn = await World.SignInAsync(cluster, alpha.Team, admin.User, Cancel);

        async Task<string> RemoveAsServerAsync(Guid person)
        {
            await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
            await using var connection = await database.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await World.EnterAsync(connection, adminsSignIn, Cancel);
            await connection.RunAsync("set local lock_timeout = '5s'", Cancel);
            try
            {
                var rows = await connection.RunAsync("update team.person set removed_at = now() where id = @id", Cancel, ("id", person));
                await transaction.CommitAsync(Cancel);
                return $"removed {rows}";
            }
            catch (PostgresException refused)
            {
                return $"{refused.SqlState}: {refused.MessageText}";
            }
        }

        var log = new PausingLog();
        var opening = BreakGlassTests.RunAsync(cluster, BreakGlassTests.Opening(alpha.Team, sam.Id), new RecordingMail(), log, Deployment.Staging, Cancel);
        await log.Reached.Task.WaitAsync(Ends, Cancel);
        Assert.Equal("removed 1", await RemoveAsServerAsync(earlier));
        log.Go.SetResult();
        Assert.Equal(0, (await opening.WaitAsync(Ends, Cancel)).Code);

        var person = await Look<Guid>("select person_id from team.membership where team_id = @team and user_id = @user", ("team", alpha.Team), ("user", sam.User));
        Assert.NotEqual(earlier, person);
        Assert.Equal(1L, await Look<long>("select count(*) from team.person where id = @id and removed_at is null", ("id", person)));
        Assert.Equal($"42501: person {person} is let in by a break-glass, which only the operator ends", await RemoveAsServerAsync(person));
        Assert.Equal("1 live, 1 by the operator", await LiveAsync(sam.User, alpha.Team));
    }

    /// <summary>
    /// A team's deletion mark under way while the operator opens: a stand-in for the mark holds the
    /// team's registry row for update and moves its status; the opening holds the support account
    /// and waits on the row. Once the stand-in commits, the opening reads the status under its hold
    /// and is refused, with nothing made and nobody mailed.
    /// </summary>
    [Fact]
    public async Task AnOpeningWaitsForAMarkUnderWayAndIsRefused()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var mail = new RecordingMail();
        var log = new BreakGlassTests.RecordingLog();

        Task<(int Code, string Said)> opening;
        await using (var mark = cluster.AsSuperuser())
        {
            await using var connection = await mark.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync("select from operator.team where id = @team for update", Cancel, ("team", alpha.Team));
            opening = BreakGlassTests.RunAsync(cluster, BreakGlassTests.Opening(alpha.Team, sam.Id), mail, log, Deployment.Staging, Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await connection.RunAsync(
                "update operator.team set status = 'suspended', status_reason = 'A stand-in for the mark' where id = @team",
                Cancel,
                ("team", alpha.Team)
            );
            await transaction.CommitAsync(Cancel);
        }

        Assert.Equal(
            (1, "break-glass: refused: the team is suspended, and a break-glass is opened on an active team only. Nothing is made.\n"),
            await opening.WaitAsync(Ends, Cancel)
        );
        Assert.Equal((0, 0), (mail.Sent.Count, log.Written.Count));
        Assert.Equal("0 live, 0 by the operator", await LiveAsync(sam.User, alpha.Team));
    }
}
