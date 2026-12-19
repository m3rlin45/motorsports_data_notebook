using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A team's mark by its owner (#433, ruling 107; 0010) against each step that can meet it, with
/// real concurrency, in both orders: another mark, an invitation's acceptance, a step of the
/// members page, a hand-over and the owner's account deleted. Each step is the data layer's own
/// method on a way to the database of its own; the first is stopped inside it by a row the test
/// holds, and the second sent to wait on what the first holds. Then the test lets go, and what
/// each found is asserted. The mark takes the registry's row before the team's lock, as the
/// restore and purge now do (<see cref="TeamDeletionLockTests"/>), so none of these deadlocks.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class TeamMarkLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>
    /// Alpha, active, with its owner, an admin of age and a pending invitation the admin made to a
    /// new address naming a new person; three passes of the owner's for alpha and one of the
    /// account's alone, one of the admin's for alpha, all made now.
    /// </summary>
    private sealed record Scene(TeamOf Alpha, Guid AdminMembership, Guid Admin, Guid Invitation, byte[] Pass, byte[] OtherPass, byte[] ThirdPass, byte[] AccountPass, byte[] AdminPass);

    private async Task<Scene> SceneAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (adminMembership, admin) = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var (invitation, token) = (Guid.CreateVersion7(), World.MadeUp());
        var (pass, other, third, account, admins) = (World.MadeUp(), World.MadeUp(), World.MadeUp(), World.MadeUp(), World.MadeUp());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                update account.user_account set birth_date = date '1985-07-21' where id = @admin;
                insert into team.person (team_id, id, name) values (@team, @person, 'Dee Driver');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @invitation, 'dee@example.com', 'driver', @person, (select person_id from team.membership where id = @adminMembership), @token, now() + interval '7 days');
                insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @pass, now() + interval '5 minutes');
                insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @other, now() + interval '5 minutes');
                insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @third, now() + interval '5 minutes');
                insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @account, now() + interval '5 minutes');
                insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@admin, @team, @admins, now() + interval '5 minutes');
                """,
                Cancel,
                ("admin", admin),
                ("team", alpha.Team),
                ("person", Guid.CreateVersion7()),
                ("invitation", invitation),
                ("adminMembership", adminMembership),
                ("token", token),
                ("user", alpha.User),
                ("pass", pass),
                ("other", other),
                ("third", third),
                ("account", account),
                ("admins", admins)
            );
        }

        return new Scene(alpha, adminMembership, admin, invitation, pass, other, third, account, admins);
    }

    private async Task<SignInStep<TeamMarked>> MarkAsync(byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).MarkTeamAsync(pass, "alpha", Cancel);
    }

    /// <summary>
    /// The test's hold of alpha's owner's membership, the team's lock: a mark waits there with the
    /// registry's row held and the account shared, and so does a step of the members page.
    /// </summary>
    private Task<RecoveryLockTests.Held> HoldTeamAsync(Scene scene) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where team_id = @team and role = 'owner' for update", ("team", scene.Alpha.Team));

    /// <summary>Alpha as it ends: its status, the invitation's state and the team's roles, oldest first.</summary>
    private Task<string> StateAsync(Scene scene) =>
        Look<string>(
            """
            select format('%s; invitation %s; %s',
                (select status from operator.team where id = @team),
                (select case when accepted_at is not null then 'accepted' when revoked_at is not null then 'revoked' else 'pending' end
                    from team.invitation where id = @invitation),
                (select string_agg(role, ' ' order by created_at, id) from team.membership where team_id = @team))
            """,
            ("team", scene.Alpha.Team),
            ("invitation", scene.Invitation)
        );

    private static T Done<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Done>(step).Made;

    private static string Why<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Refused>(step).Why;

    // --- Two marks ----------------------------------------------------------------------------------

    /// <summary>The first mark stopped at the team's lock: the second waits for the registry's row, then finds the team marked and is refused.</summary>
    [Fact]
    public async Task AMarkFirstRefusesASecond()
    {
        var scene = await SceneAsync();
        Task<SignInStep<TeamMarked>> first;
        Task<SignInStep<TeamMarked>> second;
        await using (await HoldTeamAsync(scene))
        {
            first = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            second = MarkAsync(scene.OtherPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(scene.Alpha.Team, Done(await first.WaitAsync(Ends, Cancel)).Team);
        Assert.Equal("the team is not active", Why(await second.WaitAsync(Ends, Cancel)));
        Assert.Equal(1L, await Look<long>("select count(*) from team.audit_outbox where team_id = @team and action = 'team marked for deletion'", ("team", scene.Alpha.Team)));
        Assert.Equal("deleted; invitation pending; owner admin", await StateAsync(scene));
    }

    // --- An invitation's acceptance -------------------------------------------------------------

    private static InvitationKey KeyOf(Scene scene, byte[] token) => new(scene.Alpha.Team, token);

    /// <summary>A second invitation of alpha's, to a new address naming a new person, whose token the test knows: its key and id.</summary>
    private async Task<(InvitationKey Key, Guid Invitation)> InvitedAsync(Scene scene)
    {
        var (token, invitation) = (World.MadeUp(), Guid.CreateVersion7());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Eve Driver');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @id, 'eve@example.com', 'driver', @person, @by, @token, now() + interval '7 days')
                """,
                Cancel,
                ("team", scene.Alpha.Team),
                ("person", Guid.CreateVersion7()),
                ("id", invitation),
                ("by", scene.Alpha.Person),
                ("token", token)
            );
        }

        return (KeyOf(scene, token), invitation);
    }

    /// <summary>The invitation's link opened by the data layer's own method: a registration's ceremony, the address having no account.</summary>
    private async Task<Guid> OpenAsync(InvitationKey key)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return Assert.IsType<InvitationOpening.Opened>(
                await new SignInDatabase(database).OpenInvitationAsync(
                    key,
                    DateTimeOffset.UtcNow.AddMinutes(5),
                    (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                    World.NoSignIn,
                    Cancel
                )
            )
            .Ceremony;
    }

    /// <summary>The invitation accepted by a new account, by the data layer's own method, the passkey library stood in for.</summary>
    private async Task<InvitationAcceptance> AcceptAsync(InvitationKey key, Guid ceremony)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            World.Adult,
            World.Today,
            (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16))),
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    private Task<string> AcceptedAsync(Guid invitation) =>
        Look<string>("select case when accepted_at is null then 'pending' else 'accepted' end from team.invitation where id = @id", ("id", invitation));

    /// <summary>
    /// The mark first, stopped at the team's lock with the registry's row held: an acceptance with
    /// its passkey verified waits to share the row, then finds the team marked and is refused; the
    /// invitation stays pending and the team has no new member.
    /// </summary>
    [Fact]
    public async Task AMarkFirstRefusesTheAcceptance()
    {
        var scene = await SceneAsync();
        var (key, invitation) = await InvitedAsync(scene);
        var ceremony = await OpenAsync(key);
        Task<SignInStep<TeamMarked>> marking;
        Task<InvitationAcceptance> accepting;
        await using (await HoldTeamAsync(scene))
        {
            marking = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await marking.WaitAsync(Ends, Cancel));
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("pending", await AcceptedAsync(invitation));
        Assert.Equal("deleted; invitation pending; owner admin", await StateAsync(scene));
    }

    /// <summary>
    /// The acceptance first, the registry's row shared and stopped at the invitation, which the test
    /// holds: the mark waits for the row; the acceptance ends with its member, and the mark then
    /// marks the team with the member in it.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstThenTheMark()
    {
        var scene = await SceneAsync();
        var (key, invitation) = await InvitedAsync(scene);
        var ceremony = await OpenAsync(key);
        Task<InvitationAcceptance> accepting;
        Task<SignInStep<TeamMarked>> marking;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.invitation where id = @id for update", ("id", invitation)))
        {
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            marking = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Done(await marking.WaitAsync(Ends, Cancel));
        Assert.Equal("accepted", await AcceptedAsync(invitation));
        Assert.Equal("deleted; invitation pending; owner admin driver", await StateAsync(scene));
    }

    // --- A step of the members page -------------------------------------------------------------

    private async Task<SignInStep<Guid>> RevokeAsync(Scene scene)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RevokeInvitationAsync(scene.AdminPass, scene.Invitation, Cancel);
    }

    /// <summary>
    /// The admin's revocation of an invitation first, stopped at the admin's own membership with the
    /// team's lock held: the mark waits for the team's lock with the registry's row held; the
    /// invitation is revoked, and the mark then marks the team.
    /// </summary>
    [Fact]
    public async Task AMembersStepFirstThenTheMark()
    {
        var scene = await SceneAsync();
        Task<SignInStep<Guid>> revoking;
        Task<SignInStep<TeamMarked>> marking;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where id = @id for update", ("id", scene.AdminMembership)))
        {
            revoking = RevokeAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            marking = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await revoking.WaitAsync(Ends, Cancel));
        Done(await marking.WaitAsync(Ends, Cancel));
        Assert.Equal("deleted; invitation revoked; owner admin", await StateAsync(scene));
    }

    /// <summary>
    /// The mark first, stopped at the team's lock: the admin's revocation waits there behind it,
    /// then finds no live membership of an active team and is refused; the invitation stays pending.
    /// </summary>
    [Fact]
    public async Task AMarkFirstRefusesAMembersStep()
    {
        var scene = await SceneAsync();
        Task<SignInStep<TeamMarked>> marking;
        Task<SignInStep<Guid>> revoking;
        await using (await HoldTeamAsync(scene))
        {
            marking = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            revoking = RevokeAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await marking.WaitAsync(Ends, Cancel));
        Why(await revoking.WaitAsync(Ends, Cancel));
        Assert.Equal("deleted; invitation pending; owner admin", await StateAsync(scene));
    }

    // --- A hand-over ------------------------------------------------------------------------------

    private async Task<SignInStep<HandOver>> HandOverAsync(Scene scene, byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).HandOverAsync(pass, scene.AdminMembership, World.Today, Cancel);
    }

    /// <summary>
    /// The hand-over to the admin first, stopped as it makes the admin the owner, the team's lock
    /// held and moved: the mark waits for the team's lock with the registry's row held, then takes
    /// the new owner's and finds its account an admin, and is refused: the team stays active, with
    /// its new owner.
    /// </summary>
    [Fact]
    public async Task AHandOverFirstRefusesTheMark()
    {
        var scene = await SceneAsync();
        Task<SignInStep<HandOver>> handing;
        Task<SignInStep<TeamMarked>> marking;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where id = @id for update", ("id", scene.AdminMembership)))
        {
            handing = HandOverAsync(scene, scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            marking = MarkAsync(scene.OtherPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await handing.WaitAsync(Ends, Cancel)).Made);
        Assert.Equal("the account is no longer the team's owner under the step's locks", Why(await marking.WaitAsync(Ends, Cancel)));
        Assert.Equal("active; invitation pending; admin owner", await StateAsync(scene));
    }

    /// <summary>
    /// The mark first, stopped at the team's lock: the hand-over waits there behind it, then finds no
    /// live membership of an active team and is refused; the team is marked with its owner as it was.
    /// </summary>
    [Fact]
    public async Task AMarkFirstRefusesTheHandOver()
    {
        var scene = await SceneAsync();
        Task<SignInStep<TeamMarked>> marking;
        Task<SignInStep<HandOver>> handing;
        await using (await HoldTeamAsync(scene))
        {
            marking = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            handing = HandOverAsync(scene, scene.OtherPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await marking.WaitAsync(Ends, Cancel));
        Why(await handing.WaitAsync(Ends, Cancel));
        Assert.Equal("deleted; invitation pending; owner admin", await StateAsync(scene));
    }

    // --- The owner's account deleted ---------------------------------------------------------------

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(Scene scene)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(scene.AccountPass, World.OwnerAddress("alpha"), Cancel);
    }

    /// <summary>
    /// The deletion first, stopped at the account's passkeys with the account held: the mark waits
    /// to share the account; the deletion finds the account owns a team and deletes nothing, and
    /// the mark then marks the team.
    /// </summary>
    [Fact]
    public async Task ADeletionFirstFindsTheAccountOwnsATeamThenTheMark()
    {
        var scene = await SceneAsync();
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<TeamMarked>> marking;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.credential where user_id = @user for update", ("user", scene.Alpha.User)))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            marking = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        var deletion = Done(await deleting.WaitAsync(Ends, Cancel));
        Assert.Equal((false, true), (deletion.Deleted, deletion.OwnsTeam));
        Done(await marking.WaitAsync(Ends, Cancel));
        Assert.Equal("deleted; invitation pending; owner admin", await StateAsync(scene));
    }

    /// <summary>
    /// The mark first, stopped at the team's lock with the account shared: the deletion waits to
    /// hold the account; the team is marked, and the deletion then finds the account owns it, marked,
    /// and deletes nothing.
    /// </summary>
    [Fact]
    public async Task AMarkFirstThenTheDeletionFindsTheAccountOwnsATeam()
    {
        var scene = await SceneAsync();
        Task<SignInStep<TeamMarked>> marking;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (await HoldTeamAsync(scene))
        {
            marking = MarkAsync(scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await marking.WaitAsync(Ends, Cancel));
        var deletion = Done(await deleting.WaitAsync(Ends, Cancel));
        Assert.Equal((false, true), (deletion.Deleted, deletion.OwnsTeam));
        Assert.Equal("deleted; invitation pending; owner admin", await StateAsync(scene));
    }
}
