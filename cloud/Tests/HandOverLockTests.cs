using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The team handed over while another step runs on the team or on the heir's account (#434 B4;
/// #433, ruling 92; slice 6), with real concurrency and in both orders: two hand-overs at once;
/// a hand-over against the heir's removal, against a change of the heir's role, against the
/// heir's recovery, against a change of the heir's address, against a step of the former
/// owner's that waited (a change of an admin's role, and an invitation an admin may not make as
/// the owner did), against the deletion of the heir's account and of the former owner's,
/// and against an invitation into the team accepted by an account that exists; and the heir's
/// pick of a team, which waits, since the heir's account is held.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class HandOverLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private const string NotTheOwner = "the account is admin in the pass's team, and the owner alone hands the team over";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>A team's pass for the account, made now as the passkey makes one (five minutes), planted in the database: its hash.</summary>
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

    /// <summary>The hand-over itself, on a way to the database of its own.</summary>
    private async Task<SignInStep<HandOver>> HandOverAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).HandOverAsync(pass, membership, DateOnly.FromDateTime(DateTime.UtcNow), Cancel);
    }

    /// <summary>
    /// The hand-over as the step makes it, in a transaction of the sign-in service's own: held,
    /// once made, until <paramref name="until"/> ends, then committed.
    /// </summary>
    /// <param name="took">Told once the hand-over is made.</param>
    private async Task<SignInStep<HandOver>> HeldHandOverAsync(byte[] pass, Guid membership, Task until, TaskCompletionSource took)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                var made = await SignInDatabase.HandOverAsync(transaction, pass, membership, DateOnly.FromDateTime(DateTime.UtcNow));
                Assert.True(made is SignInStep<HandOver>.Done { Made.Made: true }, $"the held hand-over was {made}");
                took.TrySetResult();
                await until;
                return made;
            },
            Cancel
        );
    }

    /// <summary>
    /// A change of a role made as its step makes one, in a transaction of the sign-in service's
    /// own: held, once made, until <paramref name="until"/> ends, then committed.
    /// </summary>
    private async Task HeldChangeAsync(byte[] pass, (Guid Membership, Guid User) target, string role, Task until, TaskCompletionSource took)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                var actor = await SignInDatabase.HoldMembersStepAsync(transaction, pass, [new AccountHold(target.User, SignInSql.ShareAccount)]);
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
        return await new SignInDatabase(database).ChangeRoleAsync(pass, membership, role, Cancel);
    }

    private async Task<SignInStep<MemberRemoved>> RemoveAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(pass, membership, Cancel);
    }

    /// <summary>The team's live roles, oldest membership first, and its events of a hand-over.</summary>
    private Task<string> TeamAsync(Guid team) =>
        Look<string>(
            """
            select string_agg(m.role, ' ' order by m.created_at, m.id)
                || '; told: ' || coalesce((
                    select string_agg(e.detail, ', ' order by e.at)
                    from account.user_security_event e where e.kind = 'team handed over'), 'none')
            from team.membership m where m.team_id = @team
            """,
            ("team", team)
        );

    /// <summary>
    /// Alpha's owner, an admin, and the heir: bravo's owner, a driver of alpha's too, whose
    /// passkey may sign in, recover and change its address; each of age. The owner's and the
    /// admin's team passes, fresh.
    /// </summary>
    private sealed record Crew(TeamOf Alpha, TeamOf Bravo, (Guid Membership, Guid User) Admin, (Guid Membership, Guid User) Heir, byte[] OwnersPass, byte[] AdminsPass);

    private async Task<Crew> CrewAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var heir = (await World.JoinAsync(cluster, alpha.Team, bravo.User, "Hal Heir", "driver", Cancel), bravo.User);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "update account.user_account set birth_date = current_date - interval '30 years' where id = any(@users)",
                Cancel,
                ("users", new[] { alpha.User, admin.User, bravo.User })
            );
        }

        return new Crew(alpha, bravo, admin, heir, await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(admin.User, alpha.Team));
    }

    /// <summary>
    /// Two hand-overs by the owner at once, to the heir and to the admin, each first in turn: the
    /// second waits on the team's lock, which the first moves, takes the new owner's row, reads its
    /// actor an admin and is refused. The team has one owner: the first's.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfTwoHandOversAtOnceTheSecondIsRefused(bool heirFirst)
    {
        var crew = await CrewAsync();
        var (first, second) = heirFirst ? (crew.Heir, crew.Admin) : (crew.Admin, crew.Heir);
        var secondPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handing = HeldHandOverAsync(crew.OwnersPass, first.Membership, letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var again = HandOverAsync(secondPass, second.Membership);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(again.IsCompleted);
        letGo.SetResult();
        await handing.WaitAsync(Ends, Cancel);

        Assert.Equal(NotTheOwner, Assert.IsType<SignInStep<HandOver>.Refused>(await again.WaitAsync(Ends, Cancel)).Why);
        Assert.Equal(
            heirFirst
                ? "admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner"
                : "admin owner driver; told: the team alpha, from owner to admin, the team alpha, from admin to owner",
            await TeamAsync(crew.Alpha.Team)
        );
    }

    /// <summary>
    /// The hand-over first: the owner's removal of the heir waits for it, then finds its actor an
    /// admin and its target the owner, and is refused. The heir owns the team.
    /// </summary>
    [Fact]
    public async Task ARemovalOfTheHeirThatWaitedOnTheHandOverIsRefused()
    {
        var crew = await CrewAsync();
        var removersPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handing = HeldHandOverAsync(crew.OwnersPass, crew.Heir.Membership, letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var removing = RemoveAsync(removersPass, crew.Heir.Membership);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(removing.IsCompleted);
        letGo.SetResult();
        await handing.WaitAsync(Ends, Cancel);

        Assert.Equal(
            "the actor is admin and the membership owner, which that role may not remove",
            Assert.IsType<SignInStep<MemberRemoved>.Refused>(await removing.WaitAsync(Ends, Cancel)).Why
        );
        Assert.Equal("admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>
    /// The removal first, held at the team's lock (the owner's row, held by the test) after it took
    /// the heir's account's row; the hand-over, which read the heir's membership live before any
    /// lock, comes to wait for that row. Once the removal commits, the hand-over reads the
    /// membership again under its locks, finds it gone, and is refused. The owner keeps the team.
    /// </summary>
    [Fact]
    public async Task AHandOverThatWaitedOnTheHeirsRemovalIsRefused()
    {
        var crew = await CrewAsync();
        var removersPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        Task<SignInStep<MemberRemoved>> removing;
        Task<SignInStep<HandOver>> handing;
        await using (
            var held = await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "select id from team.membership where team_id = @team and role = 'owner' for no key update",
                ("team", crew.Alpha.Team)
            )
        )
        {
            removing = RemoveAsync(removersPass, crew.Heir.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            handing = HandOverAsync(crew.OwnersPass, crew.Heir.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel));
        Assert.Equal(
            "the membership is no longer live, or no longer the account's it was",
            Assert.IsType<SignInStep<HandOver>.Refused>(await handing.WaitAsync(Ends, Cancel)).Why
        );
        Assert.Equal("owner admin; told: none", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>
    /// The hand-over first: the owner's change of the heir's role waits for it (on the heir's
    /// account, then the team's lock), then finds the heir the owner, and is refused.
    /// </summary>
    [Fact]
    public async Task AChangeOfTheHeirsRoleThatWaitedOnTheHandOverIsRefused()
    {
        var crew = await CrewAsync();
        var changersPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handing = HeldHandOverAsync(crew.OwnersPass, crew.Heir.Membership, letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var changing = ChangeAsync(changersPass, crew.Heir.Membership, "viewer");
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(changing.IsCompleted);
        letGo.SetResult();
        await handing.WaitAsync(Ends, Cancel);

        Assert.Equal(
            "the membership is the owner's, which a hand-over alone changes",
            Assert.IsType<SignInStep<RoleChanged>.Refused>(await changing.WaitAsync(Ends, Cancel)).Why
        );
        Assert.Equal("admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>
    /// The change of the heir's role first, held: the hand-over waits for it, then reads the heir's
    /// membership again under its locks and hands the team to the viewer the heir now is, which its
    /// events say.
    /// </summary>
    [Fact]
    public async Task AHandOverThatWaitedOnAChangeOfTheHeirsRoleReadsTheNewRole()
    {
        var crew = await CrewAsync();
        var changersPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changing = HeldChangeAsync(changersPass, crew.Heir, "viewer", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var handing = HandOverAsync(crew.OwnersPass, crew.Heir.Membership);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(handing.IsCompleted);
        letGo.SetResult();
        await changing.WaitAsync(Ends, Cancel);

        Assert.Equal("viewer", Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel)).Made.ToRole);
        Assert.Equal("admin admin owner; told: the team alpha, from owner to admin, the team alpha, from viewer to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>An invitation by the data layer's own method, of a new person by name, no count reached; nothing is mailed.</summary>
    private async Task<SignInStep<Inviting>> InviteAsync(byte[] pass, string role, string address)
    {
        var now = DateTimeOffset.UtcNow;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).InviteMemberAsync(
            new MemberToInvite(
                pass,
                role,
                address,
                "Fay Friend",
                null,
                World.MadeUp(),
                now + MakeTeamCommand.InvitationLifetime,
                Asks.DayOf(now),
                now - Invitations.Window,
                100,
                100,
                100
            ),
            _ => Task.CompletedTask,
            Cancel
        );
    }

    /// <summary>
    /// The admin's invitation of an admin to an address, planted pending, and the owner's of a
    /// driver to it, which replaces it only as the owner: an admin revokes no admin's invitation
    /// but their own (<see cref="SignInDatabase.MayRevoke"/>). The test's own read of the team's
    /// invitations to the address, oldest first: each role, whether pending or revoked, and whose.
    /// </summary>
    private async Task<Func<Task<string>>> AdminsInvitationAsync(Crew crew, string address)
    {
        var admins = await Look<Guid>("select person_id from team.membership where id = @id", ("id", crew.Admin.Membership));
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Fay Friend');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @invitation, @email, 'admin', @person, @by, @token, now() + interval '7 days');
                """,
                Cancel,
                ("team", crew.Alpha.Team),
                ("person", Guid.CreateVersion7()),
                ("invitation", Guid.CreateVersion7()),
                ("email", address),
                ("by", admins),
                ("token", World.MadeUp())
            );
        }

        return () =>
            Look<string>(
                """
                select string_agg(format('%s %s by %s', role, case when revoked_at is null then 'pending' else 'revoked' end,
                    case invited_by when @admin then 'the admin' when @owner then 'the former owner' end), '; ' order by created_at, id)
                from team.invitation where team_id = @team and email = @address
                """,
                ("admin", admins),
                ("owner", crew.Alpha.Person),
                ("team", crew.Alpha.Team),
                ("address", address)
            );
    }

    /// <summary>
    /// The owner's invitation of a driver to an address an admin's invitation of an admin is
    /// pending to, against the hand-over. The hand-over first: the invitation waits on the team's
    /// lock, which the hand-over moves, takes the new owner's row, reads its actor an admin, who may
    /// not revoke another admin's invitation, and is not made now; the admin's stays pending. The
    /// invitation first, stopped at the admin's invitation it revokes (its row, held by the test,
    /// which the hand-over never touches) with the team's lock taken: the hand-over waits on the
    /// lock; the invitation, made as the owner's, replaces the admin's, and the hand-over is then
    /// made.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInvitationOfTheFormerOwnersThatWaitedOnTheHandOverIsAnAdmins(bool handOverFirst)
    {
        var crew = await CrewAsync();
        var invitersPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var invitations = await AdminsInvitationAsync(crew, "fay@example.com");
        Task<SignInStep<Inviting>> inviting;
        if (handOverFirst)
        {
            var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handing = HeldHandOverAsync(crew.OwnersPass, crew.Heir.Membership, letGo.Task, took);
            await took.Task.WaitAsync(Ends, Cancel);
            inviting = InviteAsync(invitersPass, "driver", "fay@example.com");
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(inviting.IsCompleted);
            letGo.SetResult();
            await handing.WaitAsync(Ends, Cancel);

            Assert.IsType<Inviting.NotNow>(Assert.IsType<SignInStep<Inviting>.Done>(await inviting.WaitAsync(Ends, Cancel)).Made);
            Assert.Equal("admin pending by the admin", await invitations());
        }
        else
        {
            Task<SignInStep<HandOver>> handing;
            await using (
                await RecoveryLockTests.Held.BeginAsync(
                    cluster,
                    "select from team.invitation where team_id = @team and email = @address for update",
                    ("team", crew.Alpha.Team),
                    ("address", "fay@example.com")
                )
            )
            {
                inviting = InviteAsync(invitersPass, "driver", "fay@example.com");
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                handing = HandOverAsync(crew.OwnersPass, crew.Heir.Membership);
                await RecoveryLockTests.WaitingAsync(cluster, 2);
                Assert.False(inviting.IsCompleted || handing.IsCompleted);
            }

            Assert.Equal(1, Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(await inviting.WaitAsync(Ends, Cancel)).Made).Revoked);
            Assert.True(Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel)).Made.Made);
            Assert.Equal("admin revoked by the admin; driver pending by the former owner", await invitations());
        }

        Assert.Equal("admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>
    /// The former owner's step that waited on the hand-over: their change of the admin's role,
    /// which an owner may make, waits on the team's lock the hand-over moves, takes the new owner's
    /// row, reads its actor an admin, and is refused (an admin's role is the owner's alone to
    /// change). The other way round, the change is made first and the hand-over waits, then is made.
    /// </summary>
    [Fact]
    public async Task AStepOfTheFormerOwnersThatWaitedOnTheHandOverIsTakenAsAnAdmins()
    {
        var crew = await CrewAsync();
        var changersPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handing = HeldHandOverAsync(crew.OwnersPass, crew.Heir.Membership, letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var changing = ChangeAsync(changersPass, crew.Admin.Membership, "engineer");
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(changing.IsCompleted);
        letGo.SetResult();
        await handing.WaitAsync(Ends, Cancel);

        Assert.Equal("an admin's role is changed by the owner alone", Assert.IsType<SignInStep<RoleChanged>.Refused>(await changing.WaitAsync(Ends, Cancel)).Why);
        Assert.Equal("admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <inheritdoc cref="AStepOfTheFormerOwnersThatWaitedOnTheHandOverIsTakenAsAnAdmins"/>
    [Fact]
    public async Task AStepOfTheOwnersMadeBeforeTheHandOverStands()
    {
        var crew = await CrewAsync();
        var changersPass = await TeamPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var changing = HeldChangeAsync(changersPass, crew.Admin, "engineer", letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        var handing = HandOverAsync(crew.OwnersPass, crew.Heir.Membership);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(handing.IsCompleted);
        letGo.SetResult();
        await changing.WaitAsync(Ends, Cancel);

        Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel));
        Assert.Equal("admin engineer owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>
    /// The heir's recovery and the hand-over run in a line on the heir's account's row, which both
    /// hold: the recovery first, stopped while its answer is verified, and the hand-over waits on
    /// it; or the hand-over first, and the recovery waits. Both are made either way; the recovery
    /// tells both teams the account is a member of.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheHeirsRecoveryAndTheHandOverRunInALine(bool recoveryFirst)
    {
        var crew = await CrewAsync();
        var (asking, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("bravo"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var ceremony = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony;
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        Task<SignInStep<Recovered>> Recover() =>
            World.FinishRecoveryAsync(
                cluster,
                link,
                ceremony,
                RandomNumberGenerator.GetBytes(16),
                Cancel,
                async (state, _) =>
                {
                    reached.TrySetResult();
                    await go.Task;
                    return World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16));
                }
            );

        Task<SignInStep<Recovered>> recovering;
        Task<SignInStep<HandOver>> handing;
        if (recoveryFirst)
        {
            recovering = Recover();
            await reached.Task.WaitAsync(Ends, Cancel);
            handing = HandOverAsync(crew.OwnersPass, crew.Heir.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(handing.IsCompleted);
            go.SetResult();
        }
        else
        {
            var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handing = HeldHandOverAsync(crew.OwnersPass, crew.Heir.Membership, letGo.Task, took);
            await took.Task.WaitAsync(Ends, Cancel);
            go.SetResult();
            recovering = Recover();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(recovering.IsCompleted);
            letGo.SetResult();
        }

        Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel));
        Assert.Equal(2, Assert.IsType<SignInStep<Recovered>.Done>(await recovering.WaitAsync(Ends, Cancel)).Made.TeamsTold);
        Assert.Equal("admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>
    /// A change of the heir's address and the hand-over run in a line on the heir's account's row:
    /// the confirmation first, stopped before it commits, and the hand-over waits on it before it
    /// takes the team's lock, which another step of the team takes meanwhile; or the hand-over
    /// first, and the confirmation waits. Both are made either way.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChangeOfTheHeirsAddressAndTheHandOverRunInALine(bool addressFirst)
    {
        var crew = await CrewAsync();
        var asked = await World.AccountPassAsync(cluster, crew.Bravo.User, crew.Bravo.Credential, Cancel);
        var (asking, link) = await World.AskAddressChangeAsync(cluster, asked, "hal.heir@example.com", Cancel);
        Assert.IsType<AddressAsking.Made>(asking);
        var confirming = await World.AccountPassAsync(cluster, crew.Bravo.User, crew.Bravo.Credential, Cancel);
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        Task<SignInStep<AddressChanged>> Confirm() =>
            World.ConfirmAddressAsync(
                cluster,
                confirming,
                link,
                Cancel,
                async _ =>
                {
                    reached.TrySetResult();
                    await go.Task;
                }
            );

        Task<SignInStep<AddressChanged>> changing;
        Task<SignInStep<HandOver>> handing;
        if (addressFirst)
        {
            changing = Confirm();
            await reached.Task.WaitAsync(Ends, Cancel);
            handing = HandOverAsync(crew.OwnersPass, crew.Heir.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(handing.IsCompleted);
            var teams = await RecoveryLockTests
                .Held.BeginAsync(cluster, "select id from team.membership where team_id = @team and role = 'owner' for no key update", ("team", crew.Alpha.Team))
                .WaitAsync(TimeSpan.FromSeconds(5), Cancel);
            await teams.DisposeAsync();
            go.SetResult();
        }
        else
        {
            var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            handing = HeldHandOverAsync(crew.OwnersPass, crew.Heir.Membership, letGo.Task, took);
            await took.Task.WaitAsync(Ends, Cancel);
            go.SetResult();
            changing = Confirm();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(changing.IsCompleted);
            letGo.SetResult();
        }

        Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<AddressChanged>.Done>(await changing.WaitAsync(Ends, Cancel));
        Assert.Equal("hal.heir@example.com", await Look<string>("select email from account.user_account where id = @user", ("user", crew.Bravo.User)));
        Assert.Equal("admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(crew.Alpha.Team));
    }

    /// <summary>
    /// The heir's account is held by the hand-over, and not shared, since what it may do in the
    /// team changes: the heir's pick of the team, a step of signing in that shares the account,
    /// waits until the hand-over commits.
    /// </summary>
    [Fact]
    public async Task TheHeirsPickOfTheTeamWaitsForTheHandOver()
    {
        var crew = await CrewAsync();
        var heirsPass = await World.AccountPassAsync(cluster, crew.Bravo.User, crew.Bravo.Credential, Cancel);
        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handing = HeldHandOverAsync(crew.OwnersPass, crew.Heir.Membership, letGo.Task, took);
        await took.Task.WaitAsync(Ends, Cancel);

        Task<SignInStep<PassOfTeam>> picking;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            picking = new SignInDatabase(database).PickTeamAsync(heirsPass, crew.Alpha.Team, World.MadeUp(), Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(picking.IsCompleted);
            letGo.SetResult();
            await handing.WaitAsync(Ends, Cancel);
            Assert.IsType<SignInStep<PassOfTeam>.Done>(await picking.WaitAsync(Ends, Cancel));
        }
    }

    // --- A deletion of either account, and an acceptance into the team ----------------------------

    /// <summary>
    /// Alpha's owner, and Dee, a driver of alpha's who owns no team, both of age, each with a
    /// passkey and an account's pass made now by it, as a deletion takes; the owner's team pass,
    /// fresh.
    /// </summary>
    private sealed record Line(TeamOf Alpha, (Guid Membership, Guid User) Dee, byte[] DeesPass, byte[] OwnersAccountPass, byte[] OwnersPass);

    private async Task<Line> LineAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var dee = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var (deesPass, ownersAccountPass) = (World.MadeUp(), World.MadeUp());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                update account.user_account set birth_date = current_date - interval '30 years' where id = any(@users);
                insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
                values (@dee, 1, @credential, @key, 3, true, '{internal}');
                insert into account.page_pass (user_id, pass_hash, expires_at)
                values (@dee, @deesPass, now() + interval '5 minutes'), (@owner, @ownersPass, now() + interval '5 minutes');
                """,
                Cancel,
                ("users", new[] { alpha.User, dee.User }),
                ("dee", dee.User),
                ("credential", RandomNumberGenerator.GetBytes(16)),
                ("key", RandomNumberGenerator.GetBytes(77)),
                ("deesPass", deesPass),
                ("owner", alpha.User),
                ("ownersPass", ownersAccountPass)
            );
        }

        return new Line(alpha, dee, deesPass, ownersAccountPass, await TeamPassAsync(alpha.User, alpha.Team));
    }

    /// <summary>The account's deletion, by the data layer's own method, with its fresh pass and its address as the page shows it.</summary>
    private async Task<SignInStep<AccountDeletion>> DeleteAsync(Guid user, byte[] pass)
    {
        var address = await Look<string>("select email from account.user_account where id = @id", ("id", user));
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(pass, address, Cancel);
    }

    /// <summary>
    /// The test's hold of an account's passkeys: a deletion that holds the account waits there,
    /// nothing yet read of its memberships, and an acceptance with the account there, the team's
    /// lock taken, as it moves its passkey's counter.
    /// </summary>
    private Task<RecoveryLockTests.Held> HoldPasskeysAsync(Guid user) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from account.credential where user_id = @user for update", ("user", user));

    private const string AccountGone = "the locks found no live team pass, an account gone, or no live membership of the account";

    /// <summary>
    /// The hand-over first, Dee's account held: Dee's deletion waits for the account, then reads
    /// Dee the owner and is answered so, nothing written. The deletion first, stopped at Dee's
    /// passkeys (held by the test) with the account held: the hand-over waits for the account,
    /// then finds it gone and is refused. The owner keeps the team.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheHeirsDeletionAndTheHandOverRunInALine(bool handOverFirst)
    {
        var line = await LineAsync();
        if (handOverFirst)
        {
            var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handing = HeldHandOverAsync(line.OwnersPass, line.Dee.Membership, letGo.Task, took);
            await took.Task.WaitAsync(Ends, Cancel);
            var deleting = DeleteAsync(line.Dee.User, line.DeesPass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(deleting.IsCompleted);
            letGo.SetResult();
            await handing.WaitAsync(Ends, Cancel);

            Assert.Equal(
                new AccountDeletion(line.Dee.User, Deleted: false, OwnsTeam: true, 0, 0),
                Assert.IsType<SignInStep<AccountDeletion>.Done>(await deleting.WaitAsync(Ends, Cancel)).Made
            );
            Assert.Equal("admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(line.Alpha.Team));
        }
        else
        {
            Task<SignInStep<AccountDeletion>> deleting;
            Task<SignInStep<HandOver>> handing;
            await using (await HoldPasskeysAsync(line.Dee.User))
            {
                deleting = DeleteAsync(line.Dee.User, line.DeesPass);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                handing = HandOverAsync(line.OwnersPass, line.Dee.Membership);
                await RecoveryLockTests.WaitingAsync(cluster, 2);
                Assert.False(handing.IsCompleted);
            }

            Assert.Equal(
                new AccountDeletion(line.Dee.User, Deleted: true, OwnsTeam: false, 1, 0),
                Assert.IsType<SignInStep<AccountDeletion>.Done>(await deleting.WaitAsync(Ends, Cancel)).Made
            );
            Assert.Equal(AccountGone, Assert.IsType<SignInStep<HandOver>.Refused>(await handing.WaitAsync(Ends, Cancel)).Why);
            Assert.Equal("owner; told: none", await TeamAsync(line.Alpha.Team));
        }
    }

    /// <summary>
    /// The hand-over first, the owner's account shared: the owner's deletion waits for the account,
    /// then reads the owner an admin, and deletes the account, its one membership with it, and its
    /// event of the hand-over; Dee owns the team. The deletion first, stopped at the owner's
    /// passkeys (held by the test) with the account held: the hand-over waits for the account; the
    /// deletion reads the owner the owner and is answered so, nothing written, and the hand-over
    /// then hands the team over.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFormerOwnersDeletionAndTheHandOverRunInALine(bool handOverFirst)
    {
        var line = await LineAsync();
        if (handOverFirst)
        {
            var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handing = HeldHandOverAsync(line.OwnersPass, line.Dee.Membership, letGo.Task, took);
            await took.Task.WaitAsync(Ends, Cancel);
            var deleting = DeleteAsync(line.Alpha.User, line.OwnersAccountPass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(deleting.IsCompleted);
            letGo.SetResult();
            await handing.WaitAsync(Ends, Cancel);

            Assert.Equal(
                new AccountDeletion(line.Alpha.User, Deleted: true, OwnsTeam: false, 1, 0),
                Assert.IsType<SignInStep<AccountDeletion>.Done>(await deleting.WaitAsync(Ends, Cancel)).Made
            );
            Assert.Equal("owner; told: the team alpha, from driver to owner", await TeamAsync(line.Alpha.Team));
        }
        else
        {
            Task<SignInStep<AccountDeletion>> deleting;
            Task<SignInStep<HandOver>> handing;
            await using (await HoldPasskeysAsync(line.Alpha.User))
            {
                deleting = DeleteAsync(line.Alpha.User, line.OwnersAccountPass);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                handing = HandOverAsync(line.OwnersPass, line.Dee.Membership);
                await RecoveryLockTests.WaitingAsync(cluster, 2);
                Assert.False(handing.IsCompleted);
            }

            Assert.Equal(
                new AccountDeletion(line.Alpha.User, Deleted: false, OwnsTeam: true, 0, 0),
                Assert.IsType<SignInStep<AccountDeletion>.Done>(await deleting.WaitAsync(Ends, Cancel)).Made
            );
            Assert.True(Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel)).Made.Made);
            Assert.Equal("admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner", await TeamAsync(line.Alpha.Team));
        }
    }

    /// <summary>
    /// Charlie's owner invited into alpha as a driver by alpha's owner, the invitation's link
    /// opened (an assertion's ceremony, since the address has an account): the team, the key and
    /// the ceremony.
    /// </summary>
    private async Task<(TeamOf Charlie, InvitationKey Key, Guid Ceremony)> CharlieInvitedAsync(Line line)
    {
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var token = World.MadeUp();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Cy Charlie');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @invitation, @email, 'driver', @person, @by, @token, now() + interval '7 days');
                """,
                Cancel,
                ("team", line.Alpha.Team),
                ("person", Guid.CreateVersion7()),
                ("invitation", Guid.CreateVersion7()),
                ("email", World.OwnerAddress("charlie")),
                ("by", line.Alpha.Person),
                ("token", token)
            );
        }

        var key = new InvitationKey(line.Alpha.Team, token);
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
        return (charlie, key, opened.Ceremony);
    }

    /// <summary>The acceptance by charlie's owner's passkey, by the data layer's own method, the passkey library stood in for: the counter one above the one stored.</summary>
    private async Task<InvitationAcceptance> AcceptAsync(TeamOf charlie, InvitationKey key, Guid ceremony)
    {
        var count = await Look<long>(
            "select sign_count from account.credential where user_id = @user and credential_id = @credential",
            ("user", charlie.User),
            ("credential", charlie.Credential)
        );
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            null,
            World.Today,
            (_, _) => throw new InvalidOperationException("The ceremony is an assertion."),
            (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(charlie.User, charlie.Credential, (uint)count + 1)),
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    /// <summary>
    /// An invitation into alpha accepted by an account that exists, charlie's owner's. The
    /// hand-over first: the acceptance waits on the team's lock, which the hand-over moves, asks
    /// for it once more, takes the new owner's row, and joins. The acceptance first, stopped at its
    /// passkey (held by the test) with the team's lock taken: the hand-over waits on the lock, and
    /// hands the team over once the member has joined. Both are made either way, and the team ends
    /// the same.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAcceptanceIntoTheTeamAndTheHandOverRunInALine(bool handOverFirst)
    {
        var line = await LineAsync();
        var (charlie, key, ceremony) = await CharlieInvitedAsync(line);
        Task<InvitationAcceptance> accepting;
        if (handOverFirst)
        {
            var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var took = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handing = HeldHandOverAsync(line.OwnersPass, line.Dee.Membership, letGo.Task, took);
            await took.Task.WaitAsync(Ends, Cancel);
            accepting = AcceptAsync(charlie, key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(accepting.IsCompleted);
            letGo.SetResult();
            await handing.WaitAsync(Ends, Cancel);
        }
        else
        {
            Task<SignInStep<HandOver>> handing;
            await using (await HoldPasskeysAsync(charlie.User))
            {
                accepting = AcceptAsync(charlie, key, ceremony);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                handing = HandOverAsync(line.OwnersPass, line.Dee.Membership);
                await RecoveryLockTests.WaitingAsync(cluster, 2);
                Assert.False(handing.IsCompleted || accepting.IsCompleted);
            }

            Assert.True(Assert.IsType<SignInStep<HandOver>.Done>(await handing.WaitAsync(Ends, Cancel)).Made.Made);
        }

        Assert.Equal(line.Alpha.Team, Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel)).Team);
        Assert.Equal(
            "admin owner driver; told: the team alpha, from owner to admin, the team alpha, from driver to owner",
            await TeamAsync(line.Alpha.Team)
        );
    }

    /// <summary>
    /// The heir's membership given to another account by hand (no step of the sign-in service
    /// changes whose a membership is), in a transaction that holds the heir's account; the
    /// hand-over, sent then, read the membership as the heir's and waits for that account. Once the change commits, the membership read again under the locks
    /// is another account's, whom the step does not hold: refused, nothing written, though that
    /// account is of age and a live member (P3-2). Given before the hand-over is sent, the
    /// membership is read as the other account's from the first, and that account, held, is
    /// handed the team.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AHandOverRefusesAMembershipThatIsAnotherAccountsOnceItHoldsTheLocks(bool givenWhileWaiting)
    {
        var crew = await CrewAsync();
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        const string Give = "update team.membership set user_id = @user where id = @id";
        (string, object)[] given = [("user", charlie.User), ("id", crew.Heir.Membership)];
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("update account.user_account set birth_date = current_date - interval '30 years' where id = @user", Cancel, ("user", charlie.User));
        await using var connection = await hand.OpenConnectionAsync(Cancel);
        await using var giving = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync(SignInSql.HoldAccount.Text, Cancel, ("Id", crew.Heir.User));
        if (!givenWhileWaiting)
        {
            await connection.RunAsync(Give, Cancel, given);
            await giving.CommitAsync(Cancel);
        }

        var handing = HandOverAsync(crew.OwnersPass, crew.Heir.Membership);
        if (givenWhileWaiting)
        {
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(handing.IsCompleted);
            await connection.RunAsync(Give, Cancel, given);
            await giving.CommitAsync(Cancel);
        }

        var handed = await handing.WaitAsync(Ends, Cancel);
        if (givenWhileWaiting)
        {
            Assert.Equal(
                "the membership is no longer live, or no longer the account's it was",
                Assert.IsType<SignInStep<HandOver>.Refused>(handed).Why
            );
            Assert.Equal("owner admin driver; told: none", await TeamAsync(crew.Alpha.Team));
        }
        else
        {
            Assert.True(handed is SignInStep<HandOver>.Done { Made.Made: true }, $"the hand-over was {handed}");
            Assert.Equal(
                "admin admin owner; told: the team alpha, from owner to admin, the team alpha, from driver to owner",
                await TeamAsync(crew.Alpha.Team)
            );
            Assert.Equal(charlie.User, await Look<Guid>("select user_id from team.membership where team_id = @team and role = 'owner'", ("team", crew.Alpha.Team)));
        }
    }
}
