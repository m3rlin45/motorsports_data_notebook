using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The order in which a step of the members page takes its locks (#434, slice 6;
/// <see cref="SignInDatabase.HoldMembersStepAsync"/>), with real concurrency: two steps of one
/// team run one after the other, and the page's read waits for neither; two actors who name each
/// other's accounts both end, with no deadlock; the hand-over waits on a step, and a key's
/// check does not; and a step that waited on the hand-over takes the new owner's row as the team's
/// lock.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MembersLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    /// <summary>A team's pass for the account, unexpired, planted in the database: its hash.</summary>
    private async Task<byte[]> TeamPassAsync(Guid user, Guid team)
    {
        var hash = World.MadeUp();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            Cancel,
            ("user", user),
            ("team", team),
            ("hash", hash)
        );
        return hash;
    }

    /// <summary>
    /// A step's locks taken in a transaction of the sign-in service's own, on a way to the
    /// database of its own; held, once taken, until <paramref name="until"/> ends, then committed.
    /// </summary>
    /// <param name="took">Told who acts, once the locks are taken.</param>
    private async Task<ActingMember?> StepAsync(
        byte[] pass,
        IReadOnlyList<AccountHold> others,
        Task? until = null,
        TaskCompletionSource<ActingMember?>? took = null
    )
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                var actor = await SignInDatabase.HoldMembersStepAsync(transaction, pass, others);
                took?.TrySetResult(actor);
                if (until is not null)
                {
                    await until;
                }

                return actor;
            },
            Cancel
        );
    }

    /// <summary>
    /// Two steps of one team, by its owner and an admin: the second waits for the first's team
    /// lock until the first ends, and then takes it. The page's read, by the admin, meanwhile
    /// waits for nothing.
    /// </summary>
    [Fact]
    public async Task TwoStepsOfOneTeamRunOneAfterTheOther()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var (ownersPass, adminsPass) = (await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(admin.User, alpha.Team));
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource<ActingMember?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = StepAsync(ownersPass, [], letGo.Task, took);
        var firstActor = await took.Task.WaitAsync(Ends, Cancel);
        Assert.Equal((alpha.Membership, "owner"), (firstActor!.Membership, firstActor.Role));
        var second = StepAsync(adminsPass, []);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(second.IsCompleted);

        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var read = Assert.IsType<SignInStep<MembersPage>.Done>(await new SignInDatabase(database).ReadMembersAsync(adminsPass, Cancel).WaitAsync(Ends, Cancel));
            Assert.Equal(2, Assert.IsType<MembersPage.Whole>(read.Made).Members.Count);
        }

        Assert.False(second.IsCompleted);
        letGo.SetResult();
        await first.WaitAsync(Ends, Cancel);
        var then = await second.WaitAsync(Ends, Cancel);
        Assert.Equal((admin.Membership, "admin"), (then!.Membership, then.Role));
    }

    /// <summary>
    /// Two admins, each naming the other's account (as one removing the other would): both wait
    /// on the account with the lower id, held by the test, and once it is let go both end, one
    /// after the other, with no deadlock. Taken each in its own order (the actor's own account
    /// first), the two would wait on each other.
    /// </summary>
    [Fact]
    public async Task TwoActorsWhoNameEachOthersAccountsBothEnd()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var one = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var other = await World.AddMemberAsync(cluster, alpha, "Bea Admin", "admin", Cancel);
        var (onesPass, othersPass) = (await TeamPassAsync(one.User, alpha.Team), await TeamPassAsync(other.User, alpha.Team));

        Task<ActingMember?> ones;
        Task<ActingMember?> others;
        await using (
            var held = await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "select id from account.user_account where id = @id for update",
                ("id", one.User.CompareTo(other.User) < 0 ? one.User : other.User)
            )
        )
        {
            ones = StepAsync(onesPass, [new AccountHold(other.User, SignInSql.HoldAccount)]);
            others = StepAsync(othersPass, [new AccountHold(one.User, SignInSql.HoldAccount)]);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        var ended = await Task.WhenAll(ones, others).WaitAsync(Ends, Cancel);
        Assert.Equal([one.Membership, other.Membership], ended.Select(actor => actor!.Membership));
    }

    /// <summary>The heir's account given a birth date of age to own a team (#433, ruling 94).</summary>
    private async Task OfAgeAsync(Guid user)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("update account.user_account set birth_date = current_date - interval '30 years' where id = @user", Cancel, ("user", user));
    }

    /// <summary>
    /// A step holds the team's lock: the hand-over (<see cref="SignInDatabase.HandOverAsync(byte[], Guid, DateOnly, CancellationToken)"/>)
    /// waits until the step ends, as a second step would (the role's unique index is a partial
    /// one, which no key can use, so its update of the owner's role takes no stronger lock than the
    /// step's), while what a row that points at the owner's membership by a key takes
    /// (`for key share`) is let by at once.
    /// </summary>
    [Fact]
    public async Task AHandOverWaitsOnAStepAndAKeyDoesNot()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var heir = await World.AddMemberAsync(cluster, alpha, "Hal Heir", "admin", Cancel);
        await OfAgeAsync(heir.User);
        var (ownersPass, handersPass) = (await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(alpha.User, alpha.Team));
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource<ActingMember?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = StepAsync(ownersPass, [], letGo.Task, took);
        Assert.NotNull(await took.Task.WaitAsync(Ends, Cancel));

        var keyed = await RecoveryLockTests
            .Held.BeginAsync(cluster, "select id from team.membership where id = @id for key share", ("id", alpha.Membership))
            .WaitAsync(Ends, Cancel);
        await keyed.DisposeAsync();

        Task<SignInStep<HandOver>> handing;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            handing = new SignInDatabase(database).HandOverAsync(handersPass, heir.Membership, DateOnly.FromDateTime(DateTime.UtcNow), Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(handing.IsCompleted);

            letGo.SetResult();
            await step.WaitAsync(Ends, Cancel);
            Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel));
        }
    }

    /// <summary>
    /// The hand-over, held once made, holds the owner's row while a step waits on it as the team's
    /// lock. Once the hand-over commits, the team's lock asked once finds no row (the row waited on
    /// is no longer the owner's, and the new owner's was not one when the statement began); the
    /// step, which asks once more, takes the new owner's. Its actor is the former owner, who goes
    /// on with the role the hand-over left: admin.
    /// </summary>
    [Fact]
    public async Task AStepThatWaitedOnAHandOverTakesTheNewOwnersRow()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var heir = await World.AddMemberAsync(cluster, alpha, "Hal Heir", "admin", Cancel);
        await OfAgeAsync(heir.User);
        var (handersPass, formerOwnersPass) = (await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(alpha.User, alpha.Team));
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var made = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var handing = database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                var handed = await SignInDatabase.HandOverAsync(transaction, handersPass, heir.Membership, DateOnly.FromDateTime(DateTime.UtcNow));
                made.TrySetResult();
                await letGo.Task;
                return handed;
            },
            Cancel
        );
        await made.Task.WaitAsync(Ends, Cancel);

        var once = database.InTransactionAsync(
            SignInDatabase.Role,
            transaction => transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(alpha.Team)),
            Cancel
        );
        var step = StepAsync(formerOwnersPass, []);
        await RecoveryLockTests.WaitingAsync(cluster, 2);
        letGo.SetResult();
        Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel));

        Assert.Null(await once.WaitAsync(Ends, Cancel));
        var actor = await step.WaitAsync(Ends, Cancel);
        Assert.Equal((alpha.Membership, "admin"), (actor!.Membership, actor.Role));

        await using var superuser = cluster.AsSuperuser();
        Assert.Equal(heir.Membership, await superuser.ScalarAsync<Guid>("select id from team.membership where team_id = @team and role = 'owner'", Cancel, ("team", alpha.Team)));
    }
}
