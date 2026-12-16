using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A removal against the steps that run beside it (#434 B4, B8; #443 K8; slice 6), with real
/// concurrency and both orders: a code redeemed, or made and redeemed, while a member is removed
/// leaves no live sign-in that the person's next membership would find; members who remove each
/// other both end, with no deadlock; and the member's own recovery runs before or after the
/// removal, never beside it.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RemoveMemberLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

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

    /// <summary>A team's pass for the account, unexpired, planted in the database: its hash.</summary>
    private async Task<byte[]> TeamPassAsync(Guid user, Guid team)
    {
        var hash = World.MadeUp();
        await HandAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            ("user", user),
            ("team", team),
            ("hash", hash)
        );
        return hash;
    }

    /// <summary>A removal, in a transaction of the sign-in service's own, on a way to the database of its own.</summary>
    private async Task<SignInStep<MemberRemoved>> RemoveAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(pass, membership, Cancel);
    }

    /// <summary>How many of the account's sign-ins to the team are live.</summary>
    private Task<long> LiveSignInsAsync(Guid user, Guid team) =>
        Look<long>(
            "select count(*) from account.sign_in where user_id = @user and team_id = @team and revoked_at is null",
            ("user", user),
            ("team", team)
        );

    /// <summary>
    /// The redeem first: it shares the account's row and waits on its code's row, which the test
    /// holds; the removal comes to wait for the account's row. Once let go the redeem makes its
    /// sign-in, and the removal, after it, ends it with the rest.
    /// </summary>
    [Fact]
    public async Task ACodeRedeemedFirstIsWaitedForAndItsSignInEnded()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var ownersPass = await TeamPassAsync(alpha.User, alpha.Team);
        var (code, session) = (World.MadeUp(), World.MadeUp());
        await HandAsync(
            "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@user, @team, 'web', @code, @code, now() + interval '1 minute')",
            ("user", driver.User),
            ("team", alpha.Team),
            ("code", code)
        );

        Task<SignInStep<SignInMade>> redeeming;
        Task<SignInStep<MemberRemoved>> removing;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.auth_code where code_hash = @code for update", ("code", code)))
        {
            redeeming = RedeemAsync(code, session);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            removing = RemoveAsync(ownersPass, driver.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<SignInMade>.Done>(await redeeming.WaitAsync(Ends, Cancel));
        Assert.Equal(1, Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel)).Made.SignIns);
        Assert.Equal(0L, await LiveSignInsAsync(driver.User, alpha.Team));
        Assert.Equal(
            "revoked",
            await Look<string>("select case when revoked_at is null then 'live' else 'revoked' end from account.sign_in where credential_hash = @hash", ("hash", session))
        );
    }

    /// <summary>
    /// The removal first: held, by a transaction of the test's that holds the row of an invitation
    /// it is to revoke, after it removed the membership and ended the account's ways in to the
    /// team. A code made from the member's pass in that time, and redeemed, would find the pass and
    /// the membership still there, and leave a sign-in live: they wait for the account's row
    /// instead, and once the removal commits the code is refused, so nothing is made.
    /// </summary>
    [Fact]
    public async Task ACodeMadeWhileTheRemovalRunsWaitsAndIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var (ownersPass, driversPass) = (await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(driver.User, alpha.Team));
        var invitation = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            select @team, @id, 'again@example.com', 'driver', person_id, @by, @hash, now() + interval '7 days' from team.membership where id = @membership
            """,
            ("team", alpha.Team),
            ("id", invitation),
            ("by", alpha.Person),
            ("hash", World.MadeUp()),
            ("membership", driver.Membership)
        );
        var (code, session) = (World.MadeUp(), World.MadeUp());

        Task<SignInStep<MemberRemoved>> removing;
        Task<string> stepping;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.invitation where id = @id for update", ("id", invitation)))
        {
            removing = RemoveAsync(ownersPass, driver.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            stepping = CodeThenRedeemAsync(driversPass, code, session);
            await Task.WhenAny(stepping, RecoveryLockTests.WaitingAsync(cluster, 2));
        }

        Assert.Equal(1, Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel)).Made.Invitations);
        Assert.Equal("the code was refused", await stepping.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await LiveSignInsAsync(driver.User, alpha.Team));
    }

    private async Task<SignInStep<SignInMade>> RedeemAsync(byte[] code, byte[] session)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RedeemCodeAsync(code, code, new SessionToMake(session, DateTimeOffset.UtcNow.AddDays(90)), Cancel);
    }

    /// <summary>A code made with the team's pass, then redeemed: what came of it.</summary>
    private async Task<string> CodeThenRedeemAsync(byte[] pass, byte[] code, byte[] session)
    {
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            if (await new SignInDatabase(database).MakeCodeAsync(pass, new CodeToMake(code, code, DateTimeOffset.UtcNow.AddSeconds(60)), Cancel) is not SignInStep<PassOfTeam>.Done)
            {
                return "the code was refused";
            }
        }

        return await RedeemAsync(code, session) is SignInStep<SignInMade>.Done ? "a sign-in was made" : "the redeem was refused";
    }

    /// <summary>
    /// The owner removes an admin while the admin tries to remove the owner, and two admins each
    /// try to remove the other: each step names the other's account. Both of a pair wait on the
    /// account with the lower id, held by the test, and once it is let go both end, with no
    /// deadlock: the owner's removal is done, and every attempt on the owner or on an admin by an
    /// admin is refused.
    /// </summary>
    [Fact]
    public async Task MembersWhoRemoveEachOtherBothEnd()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var one = await World.AddMemberAsync(cluster, alpha, "Bea Admin", "admin", Cancel);
        var other = await World.AddMemberAsync(cluster, alpha, "Cy Admin", "admin", Cancel);

        async Task<(SignInStep<MemberRemoved> First, SignInStep<MemberRemoved> Second)> EachOtherAsync(
            (Guid Membership, Guid User) first,
            (Guid Membership, Guid User) second
        )
        {
            var (firstPass, secondPass) = (await TeamPassAsync(first.User, alpha.Team), await TeamPassAsync(second.User, alpha.Team));
            Task<SignInStep<MemberRemoved>> firsts;
            Task<SignInStep<MemberRemoved>> seconds;
            await using (
                var held = await RecoveryLockTests.Held.BeginAsync(
                    cluster,
                    "select id from account.user_account where id = @id for update",
                    ("id", first.User.CompareTo(second.User) < 0 ? first.User : second.User)
                )
            )
            {
                firsts = RemoveAsync(firstPass, second.Membership);
                seconds = RemoveAsync(secondPass, first.Membership);
                await RecoveryLockTests.WaitingAsync(cluster, 2);
            }

            var ended = await Task.WhenAll(firsts, seconds).WaitAsync(Ends, Cancel);
            return (ended[0], ended[1]);
        }

        var (owners, admins) = await EachOtherAsync((alpha.Membership, alpha.User), admin);
        Assert.IsType<SignInStep<MemberRemoved>.Done>(owners);
        Assert.IsType<SignInStep<MemberRemoved>.Refused>(admins);

        var (ones, others) = await EachOtherAsync(one, other);
        Assert.Equal(
            "the actor is admin and the membership admin, which that role may not remove",
            Assert.IsType<SignInStep<MemberRemoved>.Refused>(ones).Why
        );
        Assert.Equal(
            "the actor is admin and the membership admin, which that role may not remove",
            Assert.IsType<SignInStep<MemberRemoved>.Refused>(others).Why
        );
        Assert.Equal(
            "owner, admin, admin",
            await Look<string>("select string_agg(role, ', ' order by created_at, id) from team.membership where team_id = @team", ("team", alpha.Team))
        );
    }

    /// <summary>
    /// A member of alpha who owns bravo, so that their account can be recovered by its address; the
    /// recovery asked and opened.
    /// </summary>
    private async Task<(TeamOf Alpha, TeamOf Bravo, Guid Membership, byte[] Link, Guid Ceremony)> RecoverableMemberAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var membership = await World.JoinAsync(cluster, alpha.Team, bravo.User, "Bea Bravo", "driver", Cancel);
        var (asking, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("bravo"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var opened = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel));
        return (alpha, bravo, membership, link, opened.Ceremony);
    }

    /// <summary>How many of alpha's audit rows of an action name the membership.</summary>
    private Task<long> AuditedAsync(Guid team, Guid membership, string action) =>
        Look<long>(
            "select count(*) from team.audit_outbox where team_id = @team and target_id = @membership and action = @action",
            ("team", team),
            ("membership", membership),
            ("action", action)
        );

    /// <summary>
    /// The member's recovery first: it holds the account's row while its answer is verified, and
    /// the removal comes to wait for it. The recovery tells alpha, of which the account is still a
    /// member; then the removal removes the membership.
    /// </summary>
    [Fact]
    public async Task TheMembersRecoveryFirstIsWaitedFor()
    {
        var (alpha, _, membership, link, ceremony) = await RecoverableMemberAsync();
        var ownersPass = await TeamPassAsync(alpha.User, alpha.Team);
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var finishing = World.FinishRecoveryAsync(
            cluster,
            link,
            ceremony,
            RandomNumberGenerator.GetBytes(16),
            Cancel,
            async (state, _) =>
            {
                reached.SetResult();
                await go.Task;
                return World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16));
            }
        );
        await reached.Task.WaitAsync(Ends, Cancel);
        var removing = RemoveAsync(ownersPass, membership);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(removing.IsCompleted);

        go.SetResult();

        Assert.Equal(2, Assert.IsType<SignInStep<Recovered>.Done>(await finishing.WaitAsync(Ends, Cancel)).Made.TeamsTold);
        Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel));
        Assert.Equal((1L, 1L), (await AuditedAsync(alpha.Team, membership, "account recovered"), await AuditedAsync(alpha.Team, membership, "membership removed")));
    }

    /// <summary>
    /// The removal first: held at the team's lock (the owner's row, held by the test) after it took
    /// the member's account's row; the recovery comes to wait for that row. Once the removal
    /// commits, the recovery finds the account a member of bravo alone, and tells bravo alone.
    /// </summary>
    [Fact]
    public async Task ARemovalFirstIsWaitedForByTheMembersRecovery()
    {
        var (alpha, bravo, membership, link, ceremony) = await RecoverableMemberAsync();
        var ownersPass = await TeamPassAsync(alpha.User, alpha.Team);
        Task<SignInStep<MemberRemoved>> removing;
        Task<SignInStep<Recovered>> finishing;
        await using (
            var held = await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "select id from team.membership where team_id = @team and role = 'owner' for no key update",
                ("team", alpha.Team)
            )
        )
        {
            removing = RemoveAsync(ownersPass, membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            finishing = World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel));
        Assert.Equal(1, Assert.IsType<SignInStep<Recovered>.Done>(await finishing.WaitAsync(Ends, Cancel)).Made.TeamsTold);
        Assert.Equal((0L, 1L), (await AuditedAsync(alpha.Team, membership, "account recovered"), await AuditedAsync(alpha.Team, membership, "membership removed")));
        Assert.Equal(1L, await Look<long>("select count(*) from team.audit_outbox where team_id = @team and action = 'account recovered'", ("team", bravo.Team)));
    }
}
