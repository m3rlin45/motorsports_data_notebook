using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

// An account's deletion against each step that can meet it (#434 B8; slice 6), with real concurrency, in both
// orders: the account's recovery, a confirmation of its address, an owner's removal of it, an owner's change of
// its role, the acceptance of an invitation with the account, an invitation the account makes by mail, a sign-in
// under way, an owner's revocation of an invitation it made, and the acceptance of one. Each is the data layer's
// own method; the first is stopped inside it by a row the test holds, and the second sent to wait on what the
// first holds. Then the test lets go, and what the second finds is asserted.
[Collection(DatabaseCollection.Name)]
public sealed class DeleteAccountLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private sealed record Scene(TeamOf Alpha, TeamOf Bravo, Guid Dee, string Address, Guid InAlpha, Guid InBravo, Guid BravoPerson, byte[] Credential, byte[] Pass, Guid OtherPass);

    private async Task<Scene> SceneAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (inAlpha, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Delete", "driver", Cancel);
        var inBravo = await World.JoinAsync(cluster, bravo.Team, dee, "Dee Delete", "admin", Cancel);
        var (credential, pass, other) = (RandomNumberGenerator.GetBytes(16), World.MadeUp(), Guid.CreateVersion7());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                update account.user_account set email_verified_at = now() where id = @user;
                insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
                values (@user, 1, @credential, @key, 3, true, '{internal}');
                insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes');
                insert into account.page_pass (id, user_id, pass_hash, expires_at) values (@other, @user, @otherHash, now() + interval '5 minutes');
                """,
                Cancel,
                ("user", dee),
                ("credential", credential),
                ("key", RandomNumberGenerator.GetBytes(77)),
                ("pass", pass),
                ("other", other),
                ("otherHash", World.MadeUp())
            );
        }

        return new Scene(
            alpha,
            bravo,
            dee,
            await Look<string>("select email from account.user_account where id = @id", ("id", dee)),
            inAlpha,
            inBravo,
            await Look<Guid>("select person_id from team.membership where id = @id", ("id", inBravo)),
            credential,
            pass,
            other
        );
    }

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(Scene scene)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(scene.Pass, scene.Address, Cancel);
    }

    private Task<RecoveryLockTests.Held> HoldMembershipsAsync(Scene scene) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where user_id = @user for update", ("user", scene.Dee));

    private Task<RecoveryLockTests.Held> HoldOtherPassAsync(Scene scene) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from account.page_pass where id = @id for update", ("id", scene.OtherPass));

    private Task<bool> GoneAsync(Guid user) => Look<bool>("select not exists (select from account.user_account where id = @id)", ("id", user));

    private Task<string> AuditedAsync(Guid team, Guid target, string action) =>
        Look<string>(
            "select coalesce(string_agg(actor_kind, ', ' order by id), '') from team.audit_outbox where team_id = @team and target_id = @target and action = @action",
            ("team", team),
            ("target", target),
            ("action", action)
        );

    private static T Done<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Done>(step).Made;

    private async Task<(byte[] Link, Guid Ceremony)> RecoveryAsync(Scene scene)
    {
        var (asking, link) = await World.AskRecoveryAsync(cluster, scene.Address, Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        return (link, Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony);
    }

    [Fact]
    public async Task ARecoveryFirstRefusesTheDeletion()
    {
        var scene = await SceneAsync();
        var (link, ceremony) = await RecoveryAsync(scene);
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var recovering = World.FinishRecoveryAsync(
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
        var deleting = DeleteAsync(scene);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(deleting.IsCompleted);

        go.SetResult();

        Assert.Equal(2, Done(await recovering.WaitAsync(Ends, Cancel)).TeamsTold);
        Assert.Equal("the pass is not an account's pass that is unexpired", Assert.IsType<SignInStep<AccountDeletion>.Refused>(await deleting.WaitAsync(Ends, Cancel)).Why);
        Assert.False(await GoneAsync(scene.Dee));
        Assert.Equal(2L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", scene.Dee)));
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheRecovery()
    {
        var scene = await SceneAsync();
        var (link, ceremony) = await RecoveryAsync(scene);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<Recovered>> recovering;
        await using (await HoldMembershipsAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            recovering = World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(2, Done(await deleting.WaitAsync(Ends, Cancel)).Memberships);
        Assert.IsType<SignInStep<Recovered>.Refused>(await recovering.WaitAsync(Ends, Cancel));
        Assert.True(await GoneAsync(scene.Dee));
        Assert.Equal("", await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "account recovered"));
    }

    private async Task<(byte[] Link, byte[] Confirming)> AddressChangeAsync(Scene scene)
    {
        var asking = World.MadeUp();
        var confirming = World.MadeUp();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes')",
                Cancel,
                ("user", scene.Dee),
                ("pass", asking)
            );
        }

        var (asked, link) = await World.AskAddressChangeAsync(cluster, asking, "dee-new@example.com", Cancel);
        Assert.IsType<AddressAsking.Made>(asked);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes')",
                Cancel,
                ("user", scene.Dee),
                ("pass", confirming)
            );
        }

        return (link, confirming);
    }

    [Fact]
    public async Task AConfirmationFirstRefusesTheDeletionByTheOldAddress()
    {
        var scene = await SceneAsync();
        var (link, confirming) = await AddressChangeAsync(scene);
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var confirmingTask = World.ConfirmAddressAsync(
            cluster,
            confirming,
            link,
            Cancel,
            async _ =>
            {
                reached.SetResult();
                await go.Task;
            }
        );
        await reached.Task.WaitAsync(Ends, Cancel);
        var deleting = DeleteAsync(scene);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(deleting.IsCompleted);

        go.SetResult();

        Done(await confirmingTask.WaitAsync(Ends, Cancel));
        Assert.Equal(
            "the address the page showed is not the account's: another account's passkey, or the address changed since",
            Assert.IsType<SignInStep<AccountDeletion>.Refused>(await deleting.WaitAsync(Ends, Cancel)).Why
        );
        Assert.False(await GoneAsync(scene.Dee));
        Assert.Equal(2L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", scene.Dee)));
        Assert.Equal(("user", ""), (await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "address changed"), await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "membership removed")));
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheConfirmation()
    {
        var scene = await SceneAsync();
        var (link, confirming) = await AddressChangeAsync(scene);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<AddressChanged>> confirmingTask;
        await using (await HoldMembershipsAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            confirmingTask = World.ConfirmAddressAsync(cluster, confirming, link, Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await deleting.WaitAsync(Ends, Cancel)).Deleted);
        Assert.IsType<SignInStep<AddressChanged>.Refused>(await confirmingTask.WaitAsync(Ends, Cancel));
        Assert.Equal("", await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "address changed"));
    }

    private async Task<SignInStep<MemberRemoved>> RemoveAsync(Scene scene, byte[] ownersPass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, ownersPass, scene.InAlpha, Cancel);
    }

    private async Task<byte[]> OwnersPassAsync(TeamOf team)
    {
        var pass = World.MadeUp();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @pass, now() + interval '5 minutes')",
            Cancel,
            ("user", team.User),
            ("team", team.Team),
            ("pass", pass)
        );
        return pass;
    }

    [Fact]
    public async Task ARemovalFirstIsWaitedForAndTheRestDeleted()
    {
        var scene = await SceneAsync();
        var ownersPass = await OwnersPassAsync(scene.Alpha);
        Task<SignInStep<MemberRemoved>> removing;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "select from team.membership where team_id = @team and role = 'owner' for no key update",
                ("team", scene.Alpha.Team)
            )
        )
        {
            removing = RemoveAsync(scene, ownersPass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await removing.WaitAsync(Ends, Cancel));
        Assert.Equal(1, Done(await deleting.WaitAsync(Ends, Cancel)).Memberships);
        Assert.Equal(
            ("person", "user"),
            (await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "membership removed"), await AuditedAsync(scene.Bravo.Team, scene.InBravo, "membership removed"))
        );
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheRemoval()
    {
        var scene = await SceneAsync();
        var ownersPass = await OwnersPassAsync(scene.Alpha);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<MemberRemoved>> removing;
        await using (await HoldMembershipsAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            removing = RemoveAsync(scene, ownersPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(2, Done(await deleting.WaitAsync(Ends, Cancel)).Memberships);
        Assert.IsType<SignInStep<MemberRemoved>.Refused>(await removing.WaitAsync(Ends, Cancel));
        Assert.Equal("user", await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "membership removed"));
    }

    private async Task<SignInStep<RoleChanged>> ChangeRoleAsync(Scene scene, byte[] ownersPass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).ChangeRoleAsync(Permissions.MembersRole, ownersPass, scene.InAlpha, "viewer", Cancel);
    }

    [Fact]
    public async Task ARoleChangeFirstIsWaitedForAndTheAccountThenDeleted()
    {
        var scene = await SceneAsync();
        var deesPerson = await Look<Guid>("select person_id from team.membership where id = @id", ("id", scene.InAlpha));
        var ownersPass = await OwnersPassAsync(scene.Alpha);
        Task<SignInStep<RoleChanged>> changing;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "select from team.membership where team_id = @team and role = 'owner' for no key update",
                ("team", scene.Alpha.Team)
            )
        )
        {
            changing = ChangeRoleAsync(scene, ownersPass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(("driver", "viewer"), Done(await changing.WaitAsync(Ends, Cancel)) is var changed ? (changed.From, changed.To) : default);
        Assert.Equal(2, Done(await deleting.WaitAsync(Ends, Cancel)).Memberships);
        Assert.Equal(
            "membership removed membership " + scene.InAlpha + ", user " + scene.Dee + ", person " + deesPerson + ", role viewer",
            await Look<string>(
                "select action || ' ' || target_kind || ' ' || target_id || ', ' || detail from team.audit_outbox where team_id = @team and target_id = @target and action = 'membership removed'",
                ("team", scene.Alpha.Team),
                ("target", scene.InAlpha)
            )
        );
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheRoleChange()
    {
        var scene = await SceneAsync();
        var ownersPass = await OwnersPassAsync(scene.Alpha);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<RoleChanged>> changing;
        await using (await HoldMembershipsAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            changing = ChangeRoleAsync(scene, ownersPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(2, Done(await deleting.WaitAsync(Ends, Cancel)).Memberships);
        Assert.IsType<SignInStep<RoleChanged>.Refused>(await changing.WaitAsync(Ends, Cancel));
        Assert.Equal("user", await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "membership removed"));
        Assert.Equal("", await AuditedAsync(scene.Alpha.Team, scene.InAlpha, "membership changed"));
    }

    private async Task<(TeamOf Charlie, InvitationKey Key, Guid Invitation, Guid Ceremony)> CharlieInvitesDeeAsync(Scene scene)
    {
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var (invitation, person, token) = (Guid.CreateVersion7(), Guid.CreateVersion7(), World.MadeUp());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Dee Delete');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @invitation, @email, 'driver', @person, @by, @token, now() + interval '7 days');
                """,
                Cancel,
                ("team", charlie.Team),
                ("person", person),
                ("invitation", invitation),
                ("email", scene.Address),
                ("by", charlie.Person),
                ("token", token)
            );
        }

        var key = new InvitationKey(charlie.Team, token);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var opened = Assert.IsType<InvitationOpening.Opened>(
            await new SignInDatabase(database).OpenInvitationAsync(
                key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (_, _) => throw new InvalidOperationException("The address has an account: no registration is opened."),
                _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                Cancel
            )
        );
        Assert.True(opened.HasAccount);
        return (charlie, key, invitation, opened.Ceremony);
    }

    private async Task<InvitationAcceptance> AcceptWithDeesAccountAsync(Scene scene, InvitationKey key, Guid ceremony)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            null,
            World.Today,
            (_, _) => throw new InvalidOperationException("The ceremony is an assertion."),
            (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(scene.Dee, scene.Credential, 4)),
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    private Task<long> MembershipsOfDeeAsync(Scene scene) =>
        Look<long>("select count(*) from team.membership where user_id = @user", ("user", scene.Dee));

    [Fact]
    public async Task AnAcceptanceWithTheAccountFirstIsWaitedForAndItsMembershipDeleted()
    {
        var scene = await SceneAsync();
        var (charlie, key, invitation, ceremony) = await CharlieInvitesDeeAsync(scene);
        Task<InvitationAcceptance> accepting;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "select from team.membership where team_id = @team and role = 'owner' for no key update",
                ("team", charlie.Team)
            )
        )
        {
            accepting = AcceptWithDeesAccountAsync(scene, key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal(3, Done(await deleting.WaitAsync(Ends, Cancel)).Memberships);
        Assert.Equal(0L, await MembershipsOfDeeAsync(scene));
        Assert.Equal(
            1L,
            await Look<long>("select count(*) from team.invitation where id = @id and accepted_at is not null and revoked_at is null", ("id", invitation))
        );
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheAcceptanceWithTheAccount()
    {
        var scene = await SceneAsync();
        var (charlie, key, invitation, ceremony) = await CharlieInvitesDeeAsync(scene);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<InvitationAcceptance> accepting;
        await using (await HoldMembershipsAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            accepting = AcceptWithDeesAccountAsync(scene, key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(2, Done(await deleting.WaitAsync(Ends, Cancel)).Memberships);
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await MembershipsOfDeeAsync(scene));
        Assert.Equal(
            0L,
            await Look<long>("select count(*) from team.invitation where id = @id and (accepted_at is not null or revoked_at is not null)", ("id", invitation))
        );
    }

    private async Task<byte[]> DeesBravoPassAsync(Scene scene)
    {
        var hash = World.MadeUp();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            Cancel,
            ("user", scene.Dee),
            ("team", scene.Bravo.Team),
            ("hash", hash)
        );
        return hash;
    }

    private async Task<SignInStep<Inviting>> DeeInvitesAsync(byte[] pass, Func<Inviting.Made, Task> mailed)
    {
        var now = DateTimeOffset.UtcNow;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).InviteMemberAsync(
            Permissions.MembersInvite, new MemberToInvite(
                pass,
                "driver",
                "new-driver@example.com",
                "Nell New",
                null,
                World.MadeUp(),
                now + MakeTeamCommand.InvitationLifetime,
                Asks.DayOf(now),
                now - Invitations.Window,
                100,
                100,
                100
            ),
            mailed,
            Cancel
        );
    }

    private Task<string> InvitationsToNewDriverAsync(Scene scene) =>
        Look<string>(
            """
            select coalesce(string_agg(case when revoked_at is null then 'pending' else 'revoked' end, ', ' order by id), 'none')
            from team.invitation where team_id = @team and email = 'new-driver@example.com'
            """,
            ("team", scene.Bravo.Team)
        );

    [Fact]
    public async Task AnInvitationTheAccountMadeFirstIsRevokedByTheDeletion()
    {
        var scene = await SceneAsync();
        var pass = await DeesBravoPassAsync(scene);
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var mails = 0;
        var inviting = DeeInvitesAsync(
            pass,
            async _ =>
            {
                mails++;
                reached.SetResult();
                await go.Task;
            }
        );
        await reached.Task.WaitAsync(Ends, Cancel);
        var deleting = DeleteAsync(scene);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(deleting.IsCompleted);

        go.SetResult();

        var made = Assert.IsType<Inviting.Made>(Done(await inviting.WaitAsync(Ends, Cancel)));
        Assert.Equal(1, Done(await deleting.WaitAsync(Ends, Cancel)).Invitations);
        Assert.Equal(1, mails);
        Assert.Equal("revoked", await InvitationsToNewDriverAsync(scene));
        Assert.Equal(("person", "user"), (await AuditedAsync(scene.Bravo.Team, made.Invitation, "invitation made"), await AuditedAsync(scene.Bravo.Team, made.Invitation, "invitation revoked")));
    }

    [Fact]
    public async Task ADeletionFirstLeavesNoInvitationMadeAndNoneMailed()
    {
        var scene = await SceneAsync();
        var pass = await DeesBravoPassAsync(scene);
        var mails = 0;
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<Inviting>> inviting;
        await using (await HoldMembershipsAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            inviting = DeeInvitesAsync(
                pass,
                _ =>
                {
                    mails++;
                    return Task.CompletedTask;
                }
            );
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await deleting.WaitAsync(Ends, Cancel)).Deleted);
        Assert.IsType<SignInStep<Inviting>.Refused>(await inviting.WaitAsync(Ends, Cancel));
        Assert.Equal(0, mails);
        Assert.Equal("none", await InvitationsToNewDriverAsync(scene));
        Assert.Equal(0L, await Look<long>("select count(*) from team.person where team_id = @team and name = 'Nell New'", ("team", scene.Bravo.Team)));
    }

    [Fact]
    public async Task ASignInUnderWayIsWaitedForAndItsPassDeleted()
    {
        var scene = await SceneAsync();
        var signInPass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Task<SignInStep<SignedIn>> signingIn;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (
            await RecoveryLockTests.Held.BeginAsync(cluster, "lock table account.user_security_event in share mode")
        )
        {
            signingIn = RecoveryTests.FinishSignInAsync(new SignInDatabase(database), scene.Dee, scene.Credential, 4, signInPass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await signingIn.WaitAsync(Ends, Cancel));
        Assert.True(Done(await deleting.WaitAsync(Ends, Cancel)).Deleted);
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", signInPass)));
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheSignIn()
    {
        var scene = await SceneAsync();
        var signInPass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<SignedIn>> signingIn;
        await using (await HoldMembershipsAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            signingIn = RecoveryTests.FinishSignInAsync(new SignInDatabase(database), scene.Dee, scene.Credential, 4, signInPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.True(Done(await deleting.WaitAsync(Ends, Cancel)).Deleted);
        Assert.IsType<SignInStep<SignedIn>.Refused>(await signingIn.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", signInPass)));
    }

    private async Task<(InvitationKey Key, Guid Invitation, Guid Ceremony, Guid Account)> InvitationAsync(Scene scene)
    {
        var (invitation, person, token) = (Guid.CreateVersion7(), Guid.CreateVersion7(), World.MadeUp());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Dan Driver');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @invitation, 'dan@example.com', 'driver', @person, @by, @token, now() + interval '7 days');
                """,
                Cancel,
                ("team", scene.Bravo.Team),
                ("person", person),
                ("invitation", invitation),
                ("by", scene.BravoPerson),
                ("token", token)
            );
        }

        var key = new InvitationKey(scene.Bravo.Team, token);
        Guid account = default;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var opened = Assert.IsType<InvitationOpening.Opened>(
            await new SignInDatabase(database).OpenInvitationAsync(
                key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) =>
                {
                    account = registrant.Account;
                    return Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D")));
                },
                World.NoSignIn,
                Cancel
            )
        );
        return (key, invitation, opened.Ceremony, account);
    }

    private async Task<SignInStep<Guid>> RevokeAsync(byte[] ownersPass, Guid invitation)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RevokeInvitationAsync(Permissions.InvitationRevoke, ownersPass, invitation, Cancel);
    }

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

    // Bravo's owner revokes the invitation first, stopped at its audit row (the test holds bravo's anchor row,
    // which the row's key shares; the deletion's audit rows in bravo wait on it too). Once let go, the revocation
    // commits and the deletion, finding the invitation revoked, leaves it: one revocation, one audit row, the
    // owner's.
    [Fact]
    public async Task ARevocationFirstLeavesTheDeletionNothingToRevoke()
    {
        var scene = await SceneAsync();
        var (_, invitation, _, _) = await InvitationAsync(scene);
        var ownersPass = await OwnersPassAsync(scene.Bravo);
        Task<SignInStep<Guid>> revoking;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", scene.Bravo.Team)))
        {
            revoking = RevokeAsync(ownersPass, invitation);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(invitation, Done(await revoking.WaitAsync(Ends, Cancel)));
        Assert.Equal(0, Done(await deleting.WaitAsync(Ends, Cancel)).Invitations);
        Assert.Equal("person", await AuditedAsync(scene.Bravo.Team, invitation, "invitation revoked"));
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheRevocation()
    {
        var scene = await SceneAsync();
        var (_, invitation, _, _) = await InvitationAsync(scene);
        var ownersPass = await OwnersPassAsync(scene.Bravo);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<Guid>> revoking;
        await using (await HoldOtherPassAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            revoking = RevokeAsync(ownersPass, invitation);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(1, Done(await deleting.WaitAsync(Ends, Cancel)).Invitations);
        Assert.IsType<SignInStep<Guid>.Refused>(await revoking.WaitAsync(Ends, Cancel));
        Assert.Equal("user", await AuditedAsync(scene.Bravo.Team, invitation, "invitation revoked"));
    }

    [Fact]
    public async Task AnAcceptanceFirstLeavesTheDeletionNothingToRevoke()
    {
        var scene = await SceneAsync();
        var (key, invitation, ceremony, account) = await InvitationAsync(scene);
        Task<InvitationAcceptance> accepting;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "insert into account.user_account (id, email) values (@id, 'holding@example.com')",
                ("id", account)
            )
        )
        {
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal(0, Done(await deleting.WaitAsync(Ends, Cancel)).Invitations);
        Assert.Equal("", await AuditedAsync(scene.Bravo.Team, invitation, "invitation revoked"));
        Assert.Equal(1L, await Look<long>("select count(*) from team.membership where team_id = @team and user_id = @user", ("team", scene.Bravo.Team), ("user", account)));
    }

    [Fact]
    public async Task ADeletionFirstRefusesTheAcceptance()
    {
        var scene = await SceneAsync();
        var (key, invitation, ceremony, account) = await InvitationAsync(scene);
        Task<SignInStep<AccountDeletion>> deleting;
        Task<InvitationAcceptance> accepting;
        await using (await HoldOtherPassAsync(scene))
        {
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(1, Done(await deleting.WaitAsync(Ends, Cancel)).Invitations);
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("user", await AuditedAsync(scene.Bravo.Team, invitation, "invitation revoked"));
        Assert.True(await GoneAsync(account));
    }
}
