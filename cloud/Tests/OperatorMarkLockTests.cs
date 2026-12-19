using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The operator's mark of a team with no owner, and its restore (#433, ruling 108), against each
/// step that can meet them, with real concurrency, in both orders where there are two: the team's
/// owner's invitation accepted, by a new account and by one that exists, which is the one way a team
/// with no owner gains one; the owner's own mark from the members page, of a team with an owner; the command run twice at
/// once; and an acceptance while the operator restores the team. Each step is the data layer's own method on a way to the database of
/// its own; the first is stopped inside it, by its stood-in log or by a row the test holds, and the
/// second sent to wait on what the first holds. Then the test lets go, and what each found is
/// asserted. The job runner's claim against a restore is PurgeLockTests', by the owner's restore,
/// which sends the same statement (SignInSql.RestoreTeam) on the same held registry row; the
/// operator's restore against the claim has no case of its own.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class OperatorMarkLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>Where the stood-in log stops a transaction, and lets it go.</summary>
    private sealed class Gate
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task PassAsync()
        {
            Reached.SetResult();
            await Go.Task;
        }
    }

    private static T Done<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Done>(step).Made;

    private static string Why<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Refused>(step).Why;

    /// <summary>The operator's mark, by the data layer's own method; stopped at its log's entry where a gate is given.</summary>
    private async Task<SignInStep<OperatorMarkMoved>> MarkAsync(Guid team, string name, Gate? gate = null)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command);
        return await new SignInDatabase(database).MarkTeamByOperatorAsync(team, name, _ => gate?.PassAsync() ?? Task.CompletedTask, Cancel);
    }

    /// <summary>The operator's restore, by the data layer's own method; stopped at its log's entry where a gate is given.</summary>
    private async Task<SignInStep<OperatorMarkMoved>> RestoreAsync(Guid team, Gate? gate = null)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command);
        return await new SignInDatabase(database).RestoreTeamByOperatorAsync(team, _ => gate?.PassAsync() ?? Task.CompletedTask, Cancel);
    }

    // --- The owner's invitation accepted ----------------------------------------------------------

    /// <summary>
    /// Alpha, with no owner, its owner's invitation pending: to a new address, or to the address of
    /// bravo's owner's account, which then accepts it.
    /// </summary>
    private sealed record Scene(Guid Alpha, InvitationKey Key, Guid Invitation, TeamOf? Account);

    private async Task<Scene> SceneAsync(bool byAccount)
    {
        await World.DeployAsync(cluster, Cancel);
        var account = byAccount ? await World.MakeTeamAsync(cluster, "bravo", Cancel) : null;
        var (alpha, token) = await OperatorMarkTests.OwnerlessAsync(cluster, "alpha", World.OwnerAddress(byAccount ? "bravo" : "alpha"), Cancel);
        var invitation = await Look<Guid>("select id from team.invitation where team_id = @team", ("team", alpha));
        return new Scene(alpha, new InvitationKey(alpha, token), invitation, account);
    }

    /// <summary>The invitation's link opened by the data layer's own method: a registration's ceremony, or an assertion's where the address has an account.</summary>
    private async Task<Guid> OpenAsync(Scene scene)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var opened = Assert.IsType<InvitationOpening.Opened>(
            await new SignInDatabase(database).OpenInvitationAsync(
                scene.Key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                Cancel
            )
        );
        Assert.Equal(scene.Account is not null, opened.HasAccount);
        return opened.Ceremony;
    }

    /// <summary>The invitation accepted by the data layer's own method, the passkey library stood in for: by a new account, or by bravo's owner's.</summary>
    private async Task<InvitationAcceptance> AcceptAsync(Scene scene, Guid ceremony)
    {
        var count = scene.Account is { } account
            ? await Look<long>(
                "select sign_count from account.credential where user_id = @user and credential_id = @credential",
                ("user", account.User),
                ("credential", account.Credential)
            )
            : 0;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            scene.Key,
            ceremony,
            scene.Account is null ? World.Adult : null,
            World.Today,
            (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16))),
            (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(scene.Account!.User, scene.Account.Credential, (uint)count + 1)),
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    /// <summary>Alpha's status, its owner's invitation, and its memberships and owners.</summary>
    private Task<string> StateAsync(Scene scene) =>
        Look<string>(
            """
            select format('%s by %s, %s, members %s, owners %s',
                (select status from operator.team where id = @team),
                (select coalesce(deleted_by::text, 'nobody') from operator.team where id = @team),
                (select case when accepted_at is null then 'pending' else 'accepted' end from team.invitation where id = @invitation),
                (select count(*) from team.membership where team_id = @team),
                (select count(*) from team.membership where team_id = @team and role = 'owner'))
            """,
            ("team", scene.Alpha),
            ("invitation", scene.Invitation)
        );

    /// <summary>
    /// The mark first, stopped at its log's entry with the registry's row held and moved: the
    /// owner's invitation's acceptance, its passkey verified, waits to share the row, then finds
    /// the team marked and is refused. The team stays marked by nobody, with no member.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMarkFirstRefusesTheOwnersAcceptance(bool byAccount)
    {
        var scene = await SceneAsync(byAccount);
        var ceremony = await OpenAsync(scene);
        var gate = new Gate();
        var marking = MarkAsync(scene.Alpha, "alpha", gate);
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        var accepting = AcceptAsync(scene, ceremony);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(accepting.IsCompleted);

        gate.Go.SetResult();

        Assert.Equal(scene.Alpha, Done(await marking.WaitAsync(Ends, Cancel)).Team);
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("deleted by nobody, pending, members 0, owners 0", await StateAsync(scene));
    }

    /// <summary>
    /// The acceptance first, the registry's row shared and stopped at the invitation, which the
    /// test holds: the mark waits for the row; the acceptance ends with its owner, and the mark,
    /// its team's lock then finding the owner, is refused. The team is active, with its owner.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheOwnersAcceptanceFirstRefusesTheMark(bool byAccount)
    {
        var scene = await SceneAsync(byAccount);
        var ceremony = await OpenAsync(scene);
        Task<InvitationAcceptance> accepting;
        Task<SignInStep<OperatorMarkMoved>> marking;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.invitation where id = @id for update", ("id", scene.Invitation)))
        {
            accepting = AcceptAsync(scene, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            marking = MarkAsync(scene.Alpha, "alpha");
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(marking.IsCompleted);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("the team has an owner, who alone deletes it", Why(await marking.WaitAsync(Ends, Cancel)));
        Assert.Equal("active by nobody, accepted, members 1, owners 1", await StateAsync(scene));
    }

    // --- The owner's own mark ---------------------------------------------------------------------

    /// <summary>Alpha, with its owner, and a team's pass of the owner's for alpha, made now: its hash.</summary>
    private async Task<(TeamOf Alpha, byte[] Pass)> OwnedAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var pass = World.MadeUp();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @pass, now() + interval '5 minutes')",
                Cancel,
                ("user", alpha.User),
                ("team", alpha.Team),
                ("pass", pass)
            );
        }

        return (alpha, pass);
    }

    /// <summary>The owner's mark, from the members page, by the data layer's own method.</summary>
    private async Task<SignInStep<TeamMarked>> OwnersMarkAsync(byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).MarkTeamAsync(pass, "alpha", Cancel);
    }

    /// <summary>The test's hold of alpha's owner's membership, the team's lock: either mark waits there with the registry's row held.</summary>
    private Task<RecoveryLockTests.Held> HoldOwnerAsync(TeamOf alpha) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where team_id = @team and role = 'owner' for update", ("team", alpha.Team));

    private Task<string> MarkedByAsync(TeamOf team) =>
        Look<string>(
            "select status || ' by ' || coalesce(case when deleted_by = @owner then 'the owner' else deleted_by::text end, 'nobody') from operator.team where id = @team",
            ("team", team.Team),
            ("owner", team.User)
        );

    /// <summary>
    /// The owner's mark first, the registry's row held and stopped at the team's lock, which the
    /// test holds: the operator's mark waits for the row. Let go, the owner marks the team, and the
    /// operator's mark then finds it marked and is refused for that, not for its owner.
    /// </summary>
    [Fact]
    public async Task TheOwnersMarkFirstRefusesTheOperators()
    {
        var (alpha, pass) = await OwnedAsync();
        Task<SignInStep<TeamMarked>> owners;
        Task<SignInStep<OperatorMarkMoved>> operators;
        await using (await HoldOwnerAsync(alpha))
        {
            owners = OwnersMarkAsync(pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            operators = MarkAsync(alpha.Team, "alpha");
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(owners.IsCompleted || operators.IsCompleted);
        }

        Assert.IsType<SignInStep<TeamMarked>.Done>(await owners.WaitAsync(Ends, Cancel));
        Assert.Equal("the team is deleted, not active", Why(await operators.WaitAsync(Ends, Cancel)));
        Assert.Equal("deleted by the owner", await MarkedByAsync(alpha));
    }

    /// <summary>
    /// The operator's mark first, the registry's row held and stopped at the team's lock, which the
    /// test holds: the owner's mark waits for the row. Let go, the operator finds the owner and is
    /// refused, and the owner's mark then marks the team.
    /// </summary>
    [Fact]
    public async Task TheOperatorsMarkFirstFindsTheOwnerAndTheOwnersThenMarks()
    {
        var (alpha, pass) = await OwnedAsync();
        Task<SignInStep<OperatorMarkMoved>> operators;
        Task<SignInStep<TeamMarked>> owners;
        await using (await HoldOwnerAsync(alpha))
        {
            operators = MarkAsync(alpha.Team, "alpha");
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            owners = OwnersMarkAsync(pass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(operators.IsCompleted || owners.IsCompleted);
        }

        Assert.Equal("the team has an owner, who alone deletes it", Why(await operators.WaitAsync(Ends, Cancel)));
        Assert.IsType<SignInStep<TeamMarked>.Done>(await owners.WaitAsync(Ends, Cancel));
        Assert.Equal("deleted by the owner", await MarkedByAsync(alpha));
    }

    // --- The operator's command run twice at once ---------------------------------------------------

    /// <summary>
    /// The mark run twice on one team, the first stopped at its log's entry with the registry's row
    /// held and moved: the second waits for the row, then finds the team marked and is refused, and
    /// writes no entry. The team is marked once.
    /// </summary>
    [Fact]
    public async Task AMarkFirstRefusesASecondMark()
    {
        await World.DeployAsync(cluster, Cancel);
        var (alpha, _) = await OperatorMarkTests.OwnerlessAsync(cluster, "alpha", World.OwnerAddress("alpha"), Cancel);
        var gate = new Gate();
        var first = MarkAsync(alpha, "alpha", gate);
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        var second = MarkAsync(alpha, "alpha", new Gate());
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(second.IsCompleted);

        gate.Go.SetResult();

        Assert.Equal(alpha, Done(await first.WaitAsync(Ends, Cancel)).Team);
        Assert.Equal("the team is deleted, not active", Why(await second.WaitAsync(Ends, Cancel)));
        Assert.Equal(
            "deleted, 1 mark",
            await Look<string>(
                "select (select status from operator.team where id = @team) || ', ' || (select count(*) from team.audit_outbox where team_id = @team and action = 'team marked for deletion') || ' mark'",
                ("team", alpha)
            )
        );
    }

    /// <summary>
    /// The restore run twice on one team the operator marked, the first stopped at its log's entry
    /// with the registry's row held and moved back: the second waits for the row, then finds the
    /// team active and is refused. The team is restored once.
    /// </summary>
    [Fact]
    public async Task ARestoreFirstRefusesASecondRestore()
    {
        await World.DeployAsync(cluster, Cancel);
        var (alpha, _) = await OperatorMarkTests.OwnerlessAsync(cluster, "alpha", World.OwnerAddress("alpha"), Cancel);
        Done(await MarkAsync(alpha, "alpha"));
        var gate = new Gate();
        var first = RestoreAsync(alpha, gate);
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        var second = RestoreAsync(alpha, new Gate());
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(second.IsCompleted);

        gate.Go.SetResult();

        Assert.Equal(alpha, Done(await first.WaitAsync(Ends, Cancel)).Team);
        Assert.Equal("the team is active, not marked with its 14 days running", Why(await second.WaitAsync(Ends, Cancel)));
        Assert.Equal(
            "active, 1 restore",
            await Look<string>(
                "select (select status from operator.team where id = @team) || ', ' || (select count(*) from team.audit_outbox where team_id = @team and action = 'team restored') || ' restore'",
                ("team", alpha)
            )
        );
    }

    // --- The restore against the owner's acceptance ------------------------------------------------

    /// <summary>
    /// The operator's restore under way, stopped at its log's entry with the registry's row held and
    /// moved back to active: the owner's acceptance, of an invitation opened before the mark, reads
    /// the team as last committed, marked, and is refused at once, waiting for nothing. Once the
    /// restore ends, the invitation, still pending, is accepted. The other order has no window: an
    /// acceptance of a marked team is refused at its first read and holds nothing after it, and the
    /// operator's restore of a team that gained an owner is refused (planted, in
    /// <see cref="OperatorMarkTests"/>), since the team's lock is taken after the registry's row.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAcceptanceDuringTheRestoreIsRefusedAndAcceptedAfterIt(bool byAccount)
    {
        var scene = await SceneAsync(byAccount);
        var ceremony = await OpenAsync(scene);
        Done(await MarkAsync(scene.Alpha, "alpha"));
        var gate = new Gate();
        var restoring = RestoreAsync(scene.Alpha, gate);
        await gate.Reached.Task.WaitAsync(Ends, Cancel);

        Assert.IsType<InvitationAcceptance.Refused>(await AcceptAsync(scene, ceremony).WaitAsync(Ends, Cancel));
        Assert.False(restoring.IsCompleted);
        gate.Go.SetResult();

        Assert.Equal(scene.Alpha, Done(await restoring.WaitAsync(Ends, Cancel)).Team);
        Assert.Equal("active by nobody, pending, members 0, owners 0", await StateAsync(scene));
        Assert.IsType<InvitationAcceptance.Accepted>(await AcceptAsync(scene, await OpenAsync(scene)));
        Assert.Equal("active by nobody, accepted, members 1, owners 1", await StateAsync(scene));
    }
}
