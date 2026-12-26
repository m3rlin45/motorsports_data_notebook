using InfernoCloud.Data;

namespace InfernoCloud.Tests;

// A member's role changed while another step of the members page of the same team runs (#434 B4; #433, ruling 91;
// slice 6), with real concurrency and in both orders: an admin demoted while their own change waits is refused,
// and so is an admin's change of a member the owner made an admin meanwhile; taken the other way round, both
// changes are made, one after the other. A change against a removal of the same member, both ways round: the
// change of a member removed meanwhile is refused, and an admin's removal of a member the owner made an admin
// meanwhile is refused too.
[Collection(DatabaseCollection.Name)]
public sealed class ChangeRoleLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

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

    private async Task HeldChangeAsync(byte[] pass, (Guid Membership, Guid User) target, string role, Task until, TaskCompletionSource took)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                var actor = await SignInDatabase.HoldMembersStepAsync(transaction, Permissions.MembersRole, pass, [new AccountHold(target.User, SignInSql.ShareAccount)]);
                Assert.NotNull(actor);
                await transaction.ActAsAsync(Actor.Person(actor.Person));
                Assert.Equal(
                    1,
                    await transaction.RunAsync(SignInSql.ChangeRole, new RoleChange(actor.Team, target.Membership, target.User, role, actor.Role))
                );
                took.TrySetResult();
                await until;
                return 0;
            },
            Cancel
        );
    }

    private async Task<SignInStep<RoleChanged>> ChangeAsync(byte[] pass, Guid membership, string role)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).ChangeRoleAsync(Permissions.MembersRole, pass, membership, role, Cancel);
    }

    private async Task<string> StateOfAsync((Guid Membership, Guid User) member)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select m.role
                || ', audited ' || (select count(*) from team.audit_outbox a where a.target_id = m.id and a.action = 'membership changed')
                || ', told ' || (select count(*) from account.user_security_event e where e.user_id = m.user_id and e.kind = 'role changed')
            from team.membership m where m.id = @id
            """,
            Cancel,
            ("id", member.Membership)
        );
    }

    private sealed record Crew(TeamOf Alpha, (Guid Membership, Guid User) Admin, (Guid Membership, Guid User) Driver, byte[] OwnersPass, byte[] AdminsPass);

    private async Task<Crew> CrewAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        return new Crew(alpha, admin, driver, await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(admin.User, alpha.Team));
    }

    [Fact]
    public async Task AnAdminDemotedWhileTheirChangeWaitsIsRefused()
    {
        var crew = await CrewAsync();
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var demoting = HeldChangeAsync(crew.OwnersPass, crew.Admin, "engineer", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var changing = ChangeAsync(crew.AdminsPass, crew.Driver.Membership, "viewer");
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(changing.IsCompleted);
        letGo.SetResult();
        await demoting.WaitAsync(Ends, Cancel);

        await Assert.ThrowsAsync<RoleRefused>(() => changing.WaitAsync(Ends, Cancel));
        Assert.Equal("engineer, audited 1, told 0", await StateOfAsync(crew.Admin));
        Assert.Equal("driver, audited 0, told 0", await StateOfAsync(crew.Driver));
    }

    [Fact]
    public async Task AnAdminsChangeMadeBeforeTheirDemotionStands()
    {
        var crew = await CrewAsync();
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changing = HeldChangeAsync(crew.AdminsPass, crew.Driver, "viewer", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var demoting = ChangeAsync(crew.OwnersPass, crew.Admin.Membership, "engineer");
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(demoting.IsCompleted);
        letGo.SetResult();
        await changing.WaitAsync(Ends, Cancel);

        Assert.IsType<SignInStep<RoleChanged>.Done>(await demoting.WaitAsync(Ends, Cancel));
        Assert.Equal("engineer, audited 1, told 1", await StateOfAsync(crew.Admin));
        Assert.Equal("viewer, audited 1, told 0", await StateOfAsync(crew.Driver));
    }

    [Fact]
    public async Task AnAdminsChangeOfAMemberMadeAnAdminMeanwhileIsRefused()
    {
        var crew = await CrewAsync();
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raising = HeldChangeAsync(crew.OwnersPass, crew.Driver, "admin", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var changing = ChangeAsync(crew.AdminsPass, crew.Driver.Membership, "viewer");
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(changing.IsCompleted);
        letGo.SetResult();
        await raising.WaitAsync(Ends, Cancel);

        Assert.IsType<SignInStep<RoleChanged>.Refused>(await changing.WaitAsync(Ends, Cancel));
        Assert.Equal("admin, audited 1, told 0", await StateOfAsync(crew.Driver));
    }

    [Fact]
    public async Task AnAdminsChangeMadeBeforeTheOwnersStands()
    {
        var crew = await CrewAsync();
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changing = HeldChangeAsync(crew.AdminsPass, crew.Driver, "viewer", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var raising = ChangeAsync(crew.OwnersPass, crew.Driver.Membership, "admin");
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(raising.IsCompleted);
        letGo.SetResult();
        await changing.WaitAsync(Ends, Cancel);

        Assert.IsType<SignInStep<RoleChanged>.Done>(await raising.WaitAsync(Ends, Cancel));
        Assert.Equal("admin, audited 2, told 1", await StateOfAsync(crew.Driver));
    }

    private async Task<SignInStep<MemberRemoved>> RemoveAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, pass, membership, Cancel);
    }

    private async Task<bool> StandsAsync((Guid Membership, Guid User) member)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<bool>("select exists (select from team.membership where id = @id)", Cancel, ("id", member.Membership));
    }

    [Fact]
    public async Task AChangeOfAMemberRemovedMeanwhileIsRefused()
    {
        var crew = await CrewAsync();
        var invitation = Guid.CreateVersion7();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                select @team, @id, 'again@example.com', 'driver', person_id, @by, @hash, now() + interval '7 days' from team.membership where id = @membership
                """,
                Cancel,
                ("team", crew.Alpha.Team),
                ("id", invitation),
                ("by", crew.Alpha.Person),
                ("hash", World.MadeUp()),
                ("membership", crew.Driver.Membership)
            );
        }

        Task<SignInStep<MemberRemoved>> removing;
        Task<SignInStep<RoleChanged>> changing;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.invitation where id = @id for update", ("id", invitation)))
        {
            removing = RemoveAsync(crew.OwnersPass, crew.Driver.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            changing = ChangeAsync(crew.OwnersPass, crew.Driver.Membership, "viewer");
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(changing.IsCompleted);
        }

        Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<RoleChanged>.Refused>(await changing.WaitAsync(Ends, Cancel));
        Assert.False(await StandsAsync(crew.Driver));
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>(
                "select count(*) from account.user_security_event where user_id = @user and kind = 'role changed'",
                Cancel,
                ("user", crew.Driver.User)
            )
        );
    }

    [Fact]
    public async Task AnAdminsRemovalOfAMemberMadeAnAdminMeanwhileIsRefused()
    {
        var crew = await CrewAsync();
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var raising = HeldChangeAsync(crew.OwnersPass, crew.Driver, "admin", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var removing = RemoveAsync(crew.AdminsPass, crew.Driver.Membership);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(removing.IsCompleted);
        letGo.SetResult();
        await raising.WaitAsync(Ends, Cancel);

        Assert.IsType<SignInStep<MemberRemoved>.Refused>(await removing.WaitAsync(Ends, Cancel));
        Assert.True(await StandsAsync(crew.Driver));
        Assert.Equal("admin, audited 1, told 0", await StateOfAsync(crew.Driver));
    }

    [Fact]
    public async Task ARemovalAfterAChangeOfRoleRemovesTheMember()
    {
        var crew = await CrewAsync();
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changing = HeldChangeAsync(crew.OwnersPass, crew.Driver, "viewer", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var removing = RemoveAsync(crew.OwnersPass, crew.Driver.Membership);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(removing.IsCompleted);
        letGo.SetResult();
        await changing.WaitAsync(Ends, Cancel);

        Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel));
        Assert.False(await StandsAsync(crew.Driver));
    }
}
