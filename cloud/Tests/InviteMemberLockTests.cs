using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// An invitation against the steps that run beside it (#434 B1, B4; #433, rulings 98, 102 and
/// 104; slice 6), with real concurrency and in both orders, each step by the data layer's own
/// method: the first stopped inside it by a lock the test holds, the second sent to wait on what
/// the first holds. Against an acceptance of the earlier invitation to the address it replaces;
/// against the inviter's removal, the lowering of their role and their being scoped; and against
/// another invitation to the same address, or naming the same person. The team's lock puts every
/// step of the members page in a line, and the invitation's row decides between it and an
/// acceptance.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class InviteMemberLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    /// <summary>What the test holds to stop a step of the team at its first row that names the team's anchor: an audit row, a person.</summary>
    private const string TeamsAnchor = "select from team.team where team_id = @team for update";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>A team's pass for the account, planted in the database: its hash.</summary>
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

    /// <summary>An invitation, by the data layer's own method, of a new person by name or one of the team's, no count reached; nothing is mailed.</summary>
    private async Task<SignInStep<Inviting>> InviteAsync(byte[] pass, string role, string address, string? name = "Dee Driver", Guid? person = null, bool scoped = false)
    {
        var now = DateTimeOffset.UtcNow;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).InviteMemberAsync(
            new MemberToInvite(
                pass,
                role,
                address,
                person is null ? name : null,
                person,
                World.MadeUp(),
                now + MakeTeamCommand.InvitationLifetime,
                Asks.DayOf(now),
                now - Invitations.Window,
                100,
                100,
                100,
                scoped
            ),
            _ => Task.CompletedTask,
            Cancel
        );
    }

    /// <summary>
    /// Two steps at once: the first begun while the test holds a row (<paramref name="hold"/>),
    /// and once it waits, the second; once both wait, and the second waits on the first (on a
    /// lock the first holds, not on the test's alone), the test lets go, and both are awaited.
    /// </summary>
    private async Task<(TFirst First, TSecond Second)> RaceAsync<TFirst, TSecond>(
        string hold,
        (string, object) held,
        Func<Task<TFirst>> first,
        Func<Task<TSecond>> second
    )
    {
        Task<TFirst> firsts;
        Task<TSecond> seconds;
        await using (var holding = await RecoveryLockTests.Held.BeginAsync(cluster, hold, held))
        {
            firsts = first();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            seconds = second();
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(firsts.IsCompleted || seconds.IsCompleted);
            Assert.True(
                await Look<bool>(
                    """
                    select exists (
                        select from pg_stat_activity waiting
                        cross join lateral unnest(pg_blocking_pids(waiting.pid)) as blocking (pid)
                        join pg_stat_activity first on first.pid = blocking.pid and first.wait_event_type = 'Lock'
                        where waiting.datname = current_database() and waiting.wait_event_type = 'Lock'
                    )
                    """
                ),
                "the second step does not wait on the first"
            );
        }

        return (await firsts.WaitAsync(Ends, Cancel), await seconds.WaitAsync(Ends, Cancel));
    }

    /// <summary>The team's invitations to the address, oldest first: each pending, revoked or accepted, and its audit rows.</summary>
    private Task<string> InvitationsToAsync(Guid team, string address) =>
        Look<string>(
            """
            select coalesce(string_agg(format('%s %s, audited %s', i.role,
                case when i.revoked_at is not null then 'revoked' when i.accepted_at is not null then 'accepted' else 'pending' end,
                (select string_agg(split_part(a.action, ' ', 2), ' and ' order by a.id) from team.audit_outbox a where a.team_id = @team and a.target_id = i.id)),
                '; ' order by i.created_at, i.id), 'none')
            from team.invitation i where i.team_id = @team and i.email = @address
            """,
            ("team", team),
            ("address", address)
        );

    /// <summary>
    /// A team, a driver's invitation to it made by its owner, opened (its registration ceremony
    /// begun, as the invitation's page does), and the owner's team pass.
    /// </summary>
    private async Task<(TeamOf Team, InvitationKey Key, Guid Invitation, Guid Ceremony, Guid Account, byte[] Pass)> OpenedAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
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
                ("team", team.Team),
                ("person", person),
                ("invitation", invitation),
                ("by", team.Person),
                ("token", token)
            );
        }

        var key = new InvitationKey(team.Team, token);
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
        return (team, key, invitation, opened.Ceremony, account, await TeamPassAsync(team.User, team.Team));
    }

    /// <summary>The acceptance, by the data layer's own method, the passkey library stood in for.</summary>
    private async Task<InvitationAcceptance> AcceptAsync(InvitationKey key, Guid ceremony)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            World.Adult,
            World.Today,
            (state, _) =>
                Task.FromResult<VerifiedPasskey?>(
                    new VerifiedPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16), RandomNumberGenerator.GetBytes(77), 0, true, ["internal"])
                ),
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    /// <summary>
    /// The acceptance of the earlier invitation first: it has closed the invitation and is stopped
    /// at the account it makes, whose id the test holds a row of. The invitation to the same
    /// address, sent then, reads the earlier one as pending and waits on its row to revoke it.
    /// Once the test lets go, the acceptance commits; the revocation finds the invitation
    /// accepted and leaves it, and the address, read after it, is now a member's: the invitation
    /// is not made now, and nothing of it is left.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstLeavesTheInvitationToItsAddressNotMade()
    {
        var (team, key, _, ceremony, account, pass) = await OpenedAsync();

        var (accepted, inviting) = await RaceAsync(
            "insert into account.user_account (id, email) values (@id, 'holding@example.com')",
            ("id", account),
            () => AcceptAsync(key, ceremony),
            () => InviteAsync(pass, "viewer", "dan@example.com")
        );

        Assert.IsType<InvitationAcceptance.Accepted>(accepted);
        Assert.Equal(
            new Inviting.NotNow("an account with the address has a membership of the team"),
            Assert.IsType<SignInStep<Inviting>.Done>(inviting).Made
        );
        Assert.Equal("none", await InvitationsToAsync(team.Team, "dan@example.com"));
        Assert.Equal("driver", await Look<string>("select role from team.membership where user_id = @user", ("user", account)));
    }

    /// <summary>
    /// The invitation first: it has revoked the earlier invitation to the address and is stopped
    /// at its audit row. The acceptance of the earlier one, sent then, waits on its row. Once the
    /// test lets go, the invitation is made, and the acceptance finds the earlier one revoked:
    /// refused, it makes no account and no membership.
    /// </summary>
    [Fact]
    public async Task AnInvitationFirstRefusesTheAcceptanceOfTheOneItReplaced()
    {
        var (team, key, _, ceremony, account, pass) = await OpenedAsync();

        var (inviting, accepted) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => InviteAsync(pass, "viewer", "dan@example.com"),
            () => AcceptAsync(key, ceremony)
        );

        Assert.Equal(1, Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(inviting).Made).Revoked);
        Assert.IsType<InvitationAcceptance.Refused>(accepted);
        Assert.Equal("driver revoked, audited revoked; viewer pending, audited made", await InvitationsToAsync(team.Team, "dan@example.com"));
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_account where id = @id", ("id", account)));
    }

    /// <summary>A team, an engineer of it, and the passes of both.</summary>
    private async Task<(TeamOf Team, (Guid Membership, Guid User) Engineer, byte[] OwnersPass, byte[] EngineersPass)> CrewAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var engineer = await World.AddMemberAsync(cluster, team, "Eve Engineer", "engineer", Cancel);
        return (team, engineer, await TeamPassAsync(team.User, team.Team), await TeamPassAsync(engineer.User, team.Team));
    }

    private async Task<SignInStep<MemberRemoved>> RemoveAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(pass, membership, Cancel);
    }

    private async Task<SignInStep<RoleChanged>> ChangeRoleAsync(byte[] pass, Guid membership, string role)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).ChangeRoleAsync(pass, membership, role, Cancel);
    }

    /// <summary>
    /// The engineer's removal first, stopped at its audit row with the team's lock held; the
    /// engineer's invitation, sent then, waits for the team's lock. Once the removal commits, the
    /// engineer is no member: the invitation is refused and nothing is written.
    /// </summary>
    [Fact]
    public async Task ARemovalFirstRefusesTheRemovedMembersInvitation()
    {
        var (team, engineer, ownersPass, engineersPass) = await CrewAsync();

        var (removed, inviting) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => RemoveAsync(ownersPass, engineer.Membership),
            () => InviteAsync(engineersPass, "driver", "dee@example.com")
        );

        Assert.IsType<SignInStep<MemberRemoved>.Done>(removed);
        Assert.IsType<SignInStep<Inviting>.Refused>(inviting);
        Assert.Equal("none", await InvitationsToAsync(team.Team, "dee@example.com"));
        Assert.Equal(0L, await Look<long>("select count(*) from team.person where name = 'Dee Driver'"));
    }

    /// <summary>
    /// The engineer's invitation first, stopped at the person it makes with the team's lock held;
    /// the engineer's removal, sent then, waits for the team's lock. Once the invitation commits,
    /// the removal revokes it with the rest the engineer made (#433, ruling 104).
    /// </summary>
    [Fact]
    public async Task AnInvitationFirstIsRevokedByTheInvitersRemoval()
    {
        var (team, engineer, ownersPass, engineersPass) = await CrewAsync();

        var (inviting, removed) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => InviteAsync(engineersPass, "driver", "dee@example.com"),
            () => RemoveAsync(ownersPass, engineer.Membership)
        );

        Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(inviting).Made);
        Assert.Equal(1, Assert.IsType<SignInStep<MemberRemoved>.Done>(removed).Made.Invitations);
        Assert.Equal("driver revoked, audited made and revoked", await InvitationsToAsync(team.Team, "dee@example.com"));
    }

    /// <summary>
    /// The engineer made scoped first, by hand (no step of this release scopes a member), in a
    /// transaction that holds the team's lock; the engineer's invitation with no scope, sent then,
    /// waits for the team's lock. Once the scope commits, the membership read again under the
    /// locks is scoped: refused, nothing written. Marked scoped, the same invitation is made.
    /// </summary>
    [Fact]
    public async Task AnEngineerScopedFirstIsRefusedAnInvitationWithNoScope()
    {
        var (team, engineer, _, engineersPass) = await CrewAsync();
        await using var hand = cluster.AsSuperuser();
        await using var connection = await hand.OpenConnectionAsync(Cancel);
        await using var scoping = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync(SignInSql.HoldTeam.Text, Cancel, ("team", team.Team));
        await connection.RunAsync("update team.membership set scoped = true where id = @id", Cancel, ("id", engineer.Membership));

        var inviting = InviteAsync(engineersPass, "driver", "dee@example.com");
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(inviting.IsCompleted);
        await scoping.CommitAsync(Cancel);

        Assert.IsType<SignInStep<Inviting>.Refused>(await inviting.WaitAsync(Ends, Cancel));
        Assert.Equal("none", await InvitationsToAsync(team.Team, "dee@example.com"));
        Assert.IsType<SignInStep<Inviting>.Done>(await InviteAsync(engineersPass, "driver", "dee@example.com", scoped: true));
        Assert.Equal("driver pending, audited made", await InvitationsToAsync(team.Team, "dee@example.com"));
    }

    /// <summary>
    /// The engineer's invitation with no scope first, stopped at its audit row with the
    /// engineer's membership shared; the engineer made scoped by hand, sent then, waits for that
    /// membership. The invitation commits unscoped and stays pending once the scope commits: a
    /// member scoped after inviting keeps the invitations they made, which the scope editor (#438),
    /// the first step that scopes a member, must settle.
    /// </summary>
    [Fact]
    public async Task AnInvitationFirstStaysUnscopedWhenItsEngineerIsScopedAfter()
    {
        var (team, engineer, _, engineersPass) = await CrewAsync();

        var (inviting, scoped) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => InviteAsync(engineersPass, "driver", "dee@example.com"),
            async () =>
            {
                await using var hand = cluster.AsSuperuser();
                await using var connection = await hand.OpenConnectionAsync(Cancel);
                return await connection.RunAsync("update team.membership set scoped = true where id = @id", Cancel, ("id", engineer.Membership));
            }
        );

        Assert.IsType<SignInStep<Inviting>.Done>(inviting);
        Assert.Equal(1, scoped);
        Assert.Equal("driver pending, audited made", await InvitationsToAsync(team.Team, "dee@example.com"));
        Assert.False(await Look<bool>("select bool_or(scoped) from team.invitation where team_id = @team and email = 'dee@example.com'", ("team", team.Team)));
    }

    /// <summary>
    /// The engineer made a viewer first, stopped at its audit row with the team's lock held; the
    /// engineer's invitation of a driver, sent then, waits for the team's lock. Once the change
    /// commits, the role read again under the locks invites nobody: refused, nothing written.
    /// </summary>
    [Fact]
    public async Task ALoweredRoleFirstRefusesTheInvitationItNoLongerMakes()
    {
        var (team, engineer, ownersPass, engineersPass) = await CrewAsync();

        var (changed, inviting) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => ChangeRoleAsync(ownersPass, engineer.Membership, "viewer"),
            () => InviteAsync(engineersPass, "driver", "dee@example.com")
        );

        Assert.IsType<SignInStep<RoleChanged>.Done>(changed);
        Assert.IsType<SignInStep<Inviting>.Refused>(inviting);
        Assert.Equal("none", await InvitationsToAsync(team.Team, "dee@example.com"));
    }

    /// <summary>
    /// The admin made an engineer first, stopped at its audit row with the team's lock held; the
    /// admin's invitation naming one of the team's people, sent then, waits for the team's lock.
    /// Once the change commits, the role read again under the locks names none of the team's
    /// people: refused, nothing written.
    /// </summary>
    [Fact]
    public async Task ALoweredAdminFirstIsRefusedOneOfTheTeamsPeople()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, team, "Ada Admin", "admin", Cancel);
        var (ownersPass, adminsPass) = (await TeamPassAsync(team.User, team.Team), await TeamPassAsync(admin.User, team.Team));
        var fay = Guid.CreateVersion7();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("insert into team.person (team_id, id, name) values (@team, @id, 'Fay Former')", Cancel, ("team", team.Team), ("id", fay));
        }

        var (changed, inviting) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => ChangeRoleAsync(ownersPass, admin.Membership, "engineer"),
            () => InviteAsync(adminsPass, "driver", "fay@example.com", name: null, person: fay)
        );

        Assert.IsType<SignInStep<RoleChanged>.Done>(changed);
        Assert.IsType<SignInStep<Inviting>.Refused>(inviting);
        Assert.Equal("none", await InvitationsToAsync(team.Team, "fay@example.com"));
    }

    /// <summary>
    /// The admin's invitation naming one of the team's people first, stopped at the invitation it
    /// writes; the admin made an engineer, sent then, waits for the team's lock. Once the
    /// invitation commits, the change keeps it: a change of role revokes the invitations of roles
    /// the new one does not invite, and an engineer invites drivers. What it is pinned here; that a
    /// lowered admin's invitation naming one of the team's people stays is the lead's to rule on.
    /// </summary>
    [Fact]
    public async Task AnInvitationOfTheTeamsPersonFirstIsKeptByTheInvitersLoweredRole()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, team, "Ada Admin", "admin", Cancel);
        var (ownersPass, adminsPass) = (await TeamPassAsync(team.User, team.Team), await TeamPassAsync(admin.User, team.Team));
        var fay = Guid.CreateVersion7();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("insert into team.person (team_id, id, name) values (@team, @id, 'Fay Former')", Cancel, ("team", team.Team), ("id", fay));
        }

        var (inviting, changed) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => InviteAsync(adminsPass, "driver", "fay@example.com", name: null, person: fay),
            () => ChangeRoleAsync(ownersPass, admin.Membership, "engineer")
        );

        Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(inviting).Made);
        Assert.Equal(0, Assert.IsType<SignInStep<RoleChanged>.Done>(changed).Made.Invitations);
        Assert.Equal("driver pending, audited made", await InvitationsToAsync(team.Team, "fay@example.com"));
    }

    /// <summary>
    /// The engineer's invitation of a driver first, stopped at the person it makes; the engineer
    /// made a viewer, sent then, waits for the team's lock. Once the invitation commits, the change
    /// revokes it, as one a viewer does not make.
    /// </summary>
    [Fact]
    public async Task AnInvitationFirstIsRevokedByTheInvitersLoweredRole()
    {
        var (team, engineer, ownersPass, engineersPass) = await CrewAsync();

        var (inviting, changed) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => InviteAsync(engineersPass, "driver", "dee@example.com"),
            () => ChangeRoleAsync(ownersPass, engineer.Membership, "viewer")
        );

        Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(inviting).Made);
        Assert.Equal(1, Assert.IsType<SignInStep<RoleChanged>.Done>(changed).Made.Invitations);
        Assert.Equal("driver revoked, audited made and revoked", await InvitationsToAsync(team.Team, "dee@example.com"));
    }

    /// <summary>
    /// Two invitations to one address at once, the owner's and an admin's, in both orders: the
    /// first stopped at the person it makes, the second waiting for the team's lock. The second
    /// finds the first pending and replaces it: one invitation to the address is pending.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoInvitationsToOneAddressLeaveOnePending(bool ownerFirst)
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, team, "Ada Admin", "admin", Cancel);
        var (ownersPass, adminsPass) = (await TeamPassAsync(team.User, team.Team), await TeamPassAsync(admin.User, team.Team));
        var (firstPass, secondPass) = ownerFirst ? (ownersPass, adminsPass) : (adminsPass, ownersPass);

        var (first, second) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => InviteAsync(firstPass, "driver", "dee@example.com"),
            () => InviteAsync(secondPass, "viewer", "dee@example.com")
        );

        Assert.Equal(0, Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(first).Made).Revoked);
        Assert.Equal(1, Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(second).Made).Revoked);
        Assert.Equal("driver revoked, audited made and revoked; viewer pending, audited made", await InvitationsToAsync(team.Team, "dee@example.com"));
    }

    /// <summary>
    /// Two invitations naming one of the team's people at once, the owner's and an admin's, in both
    /// orders: the first stopped at the invitation it writes, the second waiting for the team's lock. The
    /// second finds the person invited and is not made now: one invitation names them.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoInvitationsNamingOnePersonMakeOne(bool ownerFirst)
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, team, "Ada Admin", "admin", Cancel);
        var (ownersPass, adminsPass) = (await TeamPassAsync(team.User, team.Team), await TeamPassAsync(admin.User, team.Team));
        var (firstPass, secondPass) = ownerFirst ? (ownersPass, adminsPass) : (adminsPass, ownersPass);
        var fay = Guid.CreateVersion7();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("insert into team.person (team_id, id, name) values (@team, @id, 'Fay Former')", Cancel, ("team", team.Team), ("id", fay));
        }

        var (first, second) = await RaceAsync(
            TeamsAnchor,
            ("team", team.Team),
            () => InviteAsync(firstPass, "driver", "fay@example.com", person: fay),
            () => InviteAsync(secondPass, "viewer", "fay.again@example.com", person: fay)
        );

        Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(first).Made);
        Assert.IsType<Inviting.NotNow>(Assert.IsType<SignInStep<Inviting>.Done>(second).Made);
        Assert.Equal(1L, await Look<long>("select count(*) from team.invitation where person_id = @id", ("id", fay)));
    }
}
