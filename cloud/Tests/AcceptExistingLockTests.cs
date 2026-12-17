using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// An invitation accepted by an account that exists (#434 slice 6; #433, ruling 97) against the
/// steps that run beside it, with real concurrency and both orders: the account's recovery and
/// the confirmation of a change of its address, each before or after the acceptance and never
/// beside; a revocation of the invitation, and the removal of the member who made it (#433,
/// ruling 104); a second acceptance into the same team, of the same account or the same person;
/// and two registrations to one new address, of which one makes the account and the other is
/// then accepted with it. Each step is the data layer's own method on a way to the database of
/// its own, the passkey library stood in for; the first is stopped inside it, after it has taken
/// what decides, by a row the test holds or by its own stood-in step, and the second is sent to
/// wait on it.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AcceptExistingLockTests(TestCluster cluster)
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

    /// <summary>Where a stood-in step stops a transaction, and lets it go.</summary>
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

    /// <summary>
    /// Alpha's owner, and bravo with its owner; an invitation of bravo's, made by
    /// <paramref name="by"/> (bravo's owner's person unless given), to alpha's owner's address,
    /// naming a new person, as a driver.
    /// </summary>
    private async Task<(TeamOf Alpha, TeamOf Bravo, InvitationKey Key, Guid Invitation)> SetUpAsync(Func<TeamOf, Task<Guid>>? by = null)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var inviter = by is null ? bravo.Person : await by(bravo);
        var (key, invitation) = await InviteAsync(bravo.Team, World.OwnerAddress("alpha"), inviter, Guid.CreateVersion7());
        return (alpha, bravo, key, invitation);
    }

    /// <summary>An invitation planted in the team, pending, to the address, naming the person (made where the team has none of the id): its key and id.</summary>
    private async Task<(InvitationKey Key, Guid Invitation)> InviteAsync(Guid team, string address, Guid by, Guid person)
    {
        var (invitation, token) = (Guid.CreateVersion7(), World.MadeUp());
        await HandAsync(
            """
            insert into team.person (team_id, id, name) values (@team, @person, 'Ada Driver') on conflict do nothing;
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @invitation, @email, 'driver', @person, @by, @token, now() + interval '7 days');
            """,
            ("team", team),
            ("person", person),
            ("invitation", invitation),
            ("email", address),
            ("by", by),
            ("token", token)
        );
        return (new InvitationKey(team, token), invitation);
    }

    /// <summary>The invitation's link opened, by the data layer's own method: its ceremony, an assertion's, since the address has an account.</summary>
    private async Task<Guid> OpenAsync(InvitationKey key)
    {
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
        return opened.Ceremony;
    }

    /// <summary>
    /// The acceptance, by the data layer's own method, the passkey library stood in for: the
    /// answer is taken as the account's passkey, its counter <paramref name="above"/> the one
    /// stored when the acceptance is sent.
    /// </summary>
    private async Task<InvitationAcceptance> AcceptAsync(InvitationKey key, Guid ceremony, Guid account, byte[] credential, uint above = 1)
    {
        var count = await Look<long>(
            "select sign_count from account.credential where user_id = @user and credential_id = @credential",
            ("user", account),
            ("credential", credential)
        );
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            null,
            World.Today,
            (_, _) => throw new InvalidOperationException("The ceremony is an assertion."),
            (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(account, credential, (uint)count + above)),
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    /// <summary>A team's pass for the account, planted: its hash.</summary>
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

    /// <summary>The invitation, the account's memberships of the team, its 'joined' events, and the acceptance's ceremony.</summary>
    private Task<string> StateAsync(Guid invitation, Guid account, Guid team, Guid ceremony) =>
        Look<string>(
            """
            select concat_ws(', ',
                (select concat_ws(' ', coalesce(email, 'no address'), case when accepted_at is not null then 'accepted' end,
                    case when revoked_at is not null then 'revoked' end) from team.invitation where id = @invitation),
                (select count(*) || ' membership' from team.membership where team_id = @team and user_id = @account),
                (select count(*) || ' joined' from account.user_security_event where user_id = @account and kind = 'joined'),
                (select case when used_at is null then 'ceremony unused' else 'ceremony used' end from account.webauthn_ceremony where id = @ceremony))
            """,
            ("invitation", invitation),
            ("account", account),
            ("team", team),
            ("ceremony", ceremony)
        );

    /// <summary>
    /// The recovery first: it holds the account, and is stopped at its passkey library's step. The
    /// acceptance, its answer verified against the passkey the recovery is deleting, comes to wait
    /// for the account's row. Once the recovery commits, the passkey, read again under the hold, is
    /// gone: refused, the acceptance leaves the invitation pending, and the account's new passkey
    /// then accepts it.
    /// </summary>
    [Fact]
    public async Task ARecoveryFirstRefusesTheAcceptanceWithThePasskeyItDeleted()
    {
        var (alpha, bravo, key, invitation) = await SetUpAsync();
        var (asking, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var recovery = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel));
        var ceremony = await OpenAsync(key);
        var (gate, renewed) = (new Gate(), RandomNumberGenerator.GetBytes(16));

        var recovering = World.FinishRecoveryAsync(
            cluster,
            link,
            recovery.Ceremony,
            renewed,
            Cancel,
            async (state, _) =>
            {
                await gate.PassAsync();
                return World.NewPasskey(Guid.Parse(state), renewed);
            }
        );
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        var accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(recovering.IsCompleted || accepting.IsCompleted);
        gate.Go.SetResult();

        Assert.IsType<SignInStep<Recovered>.Done>(await recovering.WaitAsync(Ends, Cancel));
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("owner@alpha.example, 0 membership, 0 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
        Assert.IsType<InvitationAcceptance.Accepted>(await AcceptAsync(key, await OpenAsync(key), alpha.User, renewed));
    }

    /// <summary>
    /// The acceptance first: it shares the account, and waits for bravo's lock, which the test
    /// holds. The recovery comes to wait for the account's row. Once let go, the acceptance makes
    /// the membership and the account's pass, and the recovery, after it, deletes that pass with
    /// the account's passkeys; the membership stays.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstIsWaitedForByTheRecovery()
    {
        var (alpha, bravo, key, invitation) = await SetUpAsync();
        var (asking, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var recovery = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel));
        var ceremony = await OpenAsync(key);

        Task<InvitationAcceptance> accepting;
        Task<SignInStep<Recovered>> recovering;
        await using (
            var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where id = @id for update", ("id", bravo.Membership))
        )
        {
            accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            recovering = World.FinishRecoveryAsync(cluster, link, recovery.Ceremony, RandomNumberGenerator.GetBytes(16), Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(accepting.IsCompleted || recovering.IsCompleted);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<Recovered>.Done>(await recovering.WaitAsync(Ends, Cancel));
        Assert.Equal("no address accepted, 1 membership, 1 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where user_id = @user", ("user", alpha.User)));
    }

    /// <summary>
    /// The confirmation of a change of the account's address first: it holds the account whole,
    /// has changed the address, and is stopped at its notice. The acceptance comes to wait for the
    /// account's row. Once the change commits, the account's address, read under the hold, is no
    /// longer the invitation's: refused, the acceptance leaves the invitation pending.
    /// </summary>
    [Fact]
    public async Task AChangeOfAddressFirstRefusesTheAcceptance()
    {
        var (alpha, bravo, key, invitation) = await SetUpAsync();
        var pass = await World.AccountPassAsync(cluster, alpha.User, alpha.Credential, Cancel);
        var (asking, link) = await World.AskAddressChangeAsync(cluster, pass, "ada.new@example.com", Cancel);
        Assert.IsType<AddressAsking.Made>(asking);
        var confirming = await World.AccountPassAsync(cluster, alpha.User, alpha.Credential, Cancel);
        var ceremony = await OpenAsync(key);
        var gate = new Gate();

        var changing = World.ConfirmAddressAsync(cluster, confirming, link, Cancel, _ => gate.PassAsync());
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        var accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(changing.IsCompleted || accepting.IsCompleted);
        gate.Go.SetResult();

        Assert.IsType<SignInStep<AddressChanged>.Done>(await changing.WaitAsync(Ends, Cancel));
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("owner@alpha.example, 0 membership, 0 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
    }

    /// <summary>
    /// The acceptance first: it shares the account, and waits for bravo's lock, which the test
    /// holds. The confirmation comes to wait for the account's row. Once let go, the acceptance
    /// makes the membership, and the confirmation, after it, changes the address and tells bravo
    /// too, in its audit row for the new membership.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstIsWaitedForByTheChangeOfAddress()
    {
        var (alpha, bravo, key, invitation) = await SetUpAsync();
        var pass = await World.AccountPassAsync(cluster, alpha.User, alpha.Credential, Cancel);
        var (asking, link) = await World.AskAddressChangeAsync(cluster, pass, "ada.new@example.com", Cancel);
        Assert.IsType<AddressAsking.Made>(asking);
        var confirming = await World.AccountPassAsync(cluster, alpha.User, alpha.Credential, Cancel);
        var ceremony = await OpenAsync(key);

        Task<InvitationAcceptance> accepting;
        Task<SignInStep<AddressChanged>> changing;
        await using (
            var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where id = @id for update", ("id", bravo.Membership))
        )
        {
            accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            changing = World.ConfirmAddressAsync(cluster, confirming, link, Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(accepting.IsCompleted || changing.IsCompleted);
        }

        var accepted = Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<AddressChanged>.Done>(await changing.WaitAsync(Ends, Cancel));
        Assert.Equal("no address accepted, 1 membership, 1 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
        Assert.Equal(
            1L,
            await Look<long>(
                "select count(*) from team.audit_outbox where team_id = @team and target_id = @membership and action = 'address changed'",
                ("team", bravo.Team),
                ("membership", accepted.Membership)
            )
        );
    }

    /// <summary>
    /// The revocation first: it holds bravo's lock, has revoked the invitation, and is stopped at
    /// its audit row, whose key to the team's anchor row waits on the test's hold of that row. The
    /// acceptance comes to wait for bravo's lock. Once let go, the revocation commits, and the
    /// acceptance finds the invitation revoked: refused, nothing made.
    /// </summary>
    [Fact]
    public async Task ARevocationFirstRefusesTheAcceptance()
    {
        var (alpha, bravo, key, invitation) = await SetUpAsync();
        var pass = await TeamPassAsync(bravo.User, bravo.Team);
        var ceremony = await OpenAsync(key);

        Task<SignInStep<Guid>> revoking;
        Task<InvitationAcceptance> accepting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", bravo.Team)))
        {
            revoking = RevokeAsync(pass, invitation);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(revoking.IsCompleted || accepting.IsCompleted);
        }

        Assert.IsType<SignInStep<Guid>.Done>(await revoking.WaitAsync(Ends, Cancel));
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("owner@alpha.example revoked, 0 membership, 0 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
    }

    /// <summary>
    /// The acceptance first: it holds bravo's lock, has closed the invitation, and is stopped at
    /// the membership it makes, whose key to the team's anchor row waits on the test's hold. The
    /// revocation comes to wait for bravo's lock. Once let go, the acceptance commits, and the
    /// revocation finds the invitation accepted: refused, no audit row.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstRefusesTheRevocation()
    {
        var (alpha, bravo, key, invitation) = await SetUpAsync();
        var pass = await TeamPassAsync(bravo.User, bravo.Team);
        var ceremony = await OpenAsync(key);

        Task<InvitationAcceptance> accepting;
        Task<SignInStep<Guid>> revoking;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", bravo.Team)))
        {
            accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            revoking = RevokeAsync(pass, invitation);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(accepting.IsCompleted || revoking.IsCompleted);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<Guid>.Refused>(await revoking.WaitAsync(Ends, Cancel));
        Assert.Equal("no address accepted, 1 membership, 1 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
        Assert.Equal(0L, await Look<long>("select count(*) from team.audit_outbox where action = 'invitation revoked' and target_id = @id", ("id", invitation)));
    }

    /// <summary>The revocation, by the data layer's own method, with a team's pass.</summary>
    private async Task<SignInStep<Guid>> RevokeAsync(byte[] pass, Guid invitation)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RevokeInvitationAsync(pass, invitation, Cancel);
    }

    /// <summary>The removal, by the data layer's own method, with a team's pass.</summary>
    private async Task<SignInStep<MemberRemoved>> RemoveAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(pass, membership, Cancel);
    }

    /// <summary>
    /// The removal of the admin who made the invitation first (#433, ruling 104): it holds
    /// bravo's lock, and is stopped at the membership it removes, whose audit row waits on the
    /// test's hold of the anchor row. The acceptance comes to wait for bravo's lock. Once let go,
    /// the removal revokes the invitation the admin made, and the acceptance finds it revoked.
    /// </summary>
    [Fact]
    public async Task TheInvitersRemovalFirstRefusesTheAcceptance()
    {
        (Guid Membership, Guid User) admin = default;
        var (alpha, bravo, key, invitation) = await SetUpAsync(async bravo =>
        {
            admin = await World.AddMemberAsync(cluster, bravo, "Ann Admin", "admin", Cancel);
            return await Look<Guid>("select person_id from team.membership where id = @id", ("id", admin.Membership));
        });
        var pass = await TeamPassAsync(bravo.User, bravo.Team);
        var ceremony = await OpenAsync(key);

        Task<SignInStep<MemberRemoved>> removing;
        Task<InvitationAcceptance> accepting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", bravo.Team)))
        {
            removing = RemoveAsync(pass, admin.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(removing.IsCompleted || accepting.IsCompleted);
        }

        Assert.Equal(1, Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel)).Made.Invitations);
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("owner@alpha.example revoked, 0 membership, 0 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
    }

    /// <summary>
    /// The acceptance first: it holds bravo's lock and is stopped at the membership it makes. The
    /// removal of the admin who made the invitation comes to wait for bravo's lock. Once let go,
    /// the acceptance commits, and the removal finds the invitation accepted, not pending: the
    /// member who joined by it stays.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstIsKeptByTheInvitersRemoval()
    {
        (Guid Membership, Guid User) admin = default;
        var (alpha, bravo, key, invitation) = await SetUpAsync(async bravo =>
        {
            admin = await World.AddMemberAsync(cluster, bravo, "Ann Admin", "admin", Cancel);
            return await Look<Guid>("select person_id from team.membership where id = @id", ("id", admin.Membership));
        });
        var pass = await TeamPassAsync(bravo.User, bravo.Team);
        var ceremony = await OpenAsync(key);

        Task<InvitationAcceptance> accepting;
        Task<SignInStep<MemberRemoved>> removing;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", bravo.Team)))
        {
            accepting = AcceptAsync(key, ceremony, alpha.User, alpha.Credential);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            removing = RemoveAsync(pass, admin.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(accepting.IsCompleted || removing.IsCompleted);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal(0, Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel)).Made.Invitations);
        Assert.Equal("no address accepted, 1 membership, 1 joined, ceremony used", await StateAsync(invitation, alpha.User, bravo.Team, ceremony));
    }

    /// <summary>
    /// Two acceptances into bravo at once, by two invitations: of one account for two people, or of
    /// two accounts for one person. The first holds bravo's lock and is stopped at the membership
    /// it makes; the second comes to wait for bravo's lock. Once let go, the first commits, and the
    /// second finds the account, or the person, a member: refused, rather than failing on the
    /// membership's unique keys. Which goes first is the theory's.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task OfTwoAcceptancesIntoOneTeamTheSecondIsRefused(bool firstOfTheTwo, bool onePerson)
    {
        var (alpha, bravo, key, invitation) = await SetUpAsync();
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var (other, otherCredential) = onePerson ? (charlie.User, charlie.Credential) : (alpha.User, alpha.Credential);
        var person = await Look<Guid>("select person_id from team.invitation where id = @id", ("id", invitation));
        var (otherKey, otherInvitation) = await InviteAsync(
            bravo.Team,
            World.OwnerAddress(onePerson ? "charlie" : "alpha"),
            bravo.Person,
            onePerson ? person : Guid.CreateVersion7()
        );
        var steps = new[] { (Key: key, Ceremony: await OpenAsync(key), User: alpha.User, Credential: alpha.Credential), (Key: otherKey, Ceremony: await OpenAsync(otherKey), User: other, Credential: otherCredential) };
        var (first, second) = firstOfTheTwo ? (steps[0], steps[1]) : (steps[1], steps[0]);

        Task<InvitationAcceptance> accepting;
        Task<InvitationAcceptance> following;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", bravo.Team)))
        {
            accepting = AcceptAsync(first.Key, first.Ceremony, first.User, first.Credential);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            following = AcceptAsync(second.Key, second.Ceremony, second.User, second.Credential, above: 2);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(accepting.IsCompleted || following.IsCompleted);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        Assert.IsType<InvitationAcceptance.Refused>(await following.WaitAsync(Ends, Cancel));
        Assert.Equal(
            "1 accepted, 1 pending, 1 membership",
            await Look<string>(
                """
                select format('%s accepted, %s pending, %s membership',
                    count(*) filter (where accepted_at is not null), count(*) filter (where accepted_at is null),
                    (select count(*) from team.membership where team_id = @team and (user_id = any(@users) or person_id = @person)))
                from team.invitation where id = any(@invitations)
                """,
                ("team", bravo.Team),
                ("users", new[] { alpha.User, other }),
                ("person", person),
                ("invitations", new[] { invitation, otherInvitation })
            )
        );
        Assert.Equal(
            2L,
            await Look<long>(
                "select count(*) from account.webauthn_ceremony where id = any(@ids) and used_at is not null",
                ("ids", new[] { first.Ceremony, second.Ceremony })
            )
        );
    }

    /// <summary>
    /// Two registrations to one new address, by alpha's invitation and bravo's, both opened while
    /// the address had no account. The first has made the account and is stopped at the membership
    /// it makes, whose key to its team's anchor row waits on the test's hold. The second comes to
    /// wait on the address's unique key. Once let go, the first commits, and the second makes no
    /// account: refused, it is rolled back whole, its ceremony unused, and its invitation, opened again, is accepted with the
    /// passkey the first saved. Which goes first is the theory's.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfTwoRegistrationsToOneAddressTheSecondIsAcceptedBySigningIn(bool alphaFirst)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        const string Address = "new@example.com";
        var (alphaKey, alphaInvitation) = await InviteAsync(alpha.Team, Address, alpha.Person, Guid.CreateVersion7());
        var (bravoKey, bravoInvitation) = await InviteAsync(bravo.Team, Address, bravo.Person, Guid.CreateVersion7());
        var (first, second) = alphaFirst ? ((alphaKey, alpha.Team), (bravoKey, bravo.Team)) : ((bravoKey, bravo.Team), (alphaKey, alpha.Team));
        var (firstCeremony, firstAccount) = await OpenRegistrationAsync(first.Item1);
        var (secondCeremony, secondAccount) = await OpenRegistrationAsync(second.Item1);
        var (firstCredential, secondCredential) = (RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(16));

        Task<InvitationAcceptance> registering;
        Task<InvitationAcceptance> following;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.team where team_id = @team for update", ("team", first.Item2)))
        {
            registering = RegisterAsync(first.Item1, firstCeremony, firstCredential);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            following = RegisterAsync(second.Item1, secondCeremony, secondCredential);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(registering.IsCompleted || following.IsCompleted);
        }

        Assert.Equal(firstAccount, Assert.IsType<InvitationAcceptance.Accepted>(await registering.WaitAsync(Ends, Cancel)).Account);
        Assert.IsType<InvitationAcceptance.Refused>(await following.WaitAsync(Ends, Cancel));
        Assert.Equal(
            "accounts 1, passkeys 1, memberships 1, pending 1",
            await Look<string>(
                """
                select format('accounts %s, passkeys %s, memberships %s, pending %s',
                    (select count(*) from account.user_account where email = @email or id = any(@accounts)),
                    (select count(*) from account.credential where user_id = any(@accounts)),
                    (select count(*) from team.membership where user_id = any(@accounts)),
                    (select count(*) from team.invitation where id = any(@invitations) and accepted_at is null))
                """,
                ("email", Address),
                ("accounts", new[] { firstAccount, secondAccount }),
                ("invitations", new[] { alphaInvitation, bravoInvitation })
            )
        );

        // Rolled back whole, the second has not used its ceremony either.
        Assert.False(await Look<bool>("select used_at is not null from account.webauthn_ceremony where id = @id", ("id", secondCeremony)));

        var accepted = Assert.IsType<InvitationAcceptance.Accepted>(await AcceptAsync(second.Item1, await OpenAsync(second.Item1), firstAccount, firstCredential));
        Assert.Equal((firstAccount, second.Item2), (accepted.Account, accepted.Team));
    }

    /// <summary>The invitation's link opened while its address has no account: the registration's ceremony, and the account's id it names.</summary>
    private async Task<(Guid Ceremony, Guid Account)> OpenRegistrationAsync(InvitationKey key)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var opened = Assert.IsType<InvitationOpening.Opened>(
            await new SignInDatabase(database).OpenInvitationAsync(
                key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                World.NoSignIn,
                Cancel
            )
        );
        Assert.False(opened.HasAccount);
        return (opened.Ceremony, Guid.Parse(await Look<string>("select state from account.webauthn_ceremony where id = @id", ("id", opened.Ceremony))));
    }

    /// <summary>A registration's answer accepted, by the data layer's own method, the passkey library stood in for: a new passkey of the id given.</summary>
    private async Task<InvitationAcceptance> RegisterAsync(InvitationKey key, Guid ceremony, byte[] credential)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            World.Adult,
            World.Today,
            (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), credential)),
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }
}
