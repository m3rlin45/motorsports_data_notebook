using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's clearing of closed invitations' addresses (#434 B8) against what runs beside
/// it, with real concurrency, in both orders. The clearing holds the closed invitations of one team
/// at a time and waits on nothing else, so it meets a step only on such an invitation's row: a
/// revocation, one by one or a member's all at once, an acceptance, or the deletion of the person
/// it names, each begun while the invitation was still open (a step begun after it closed finds it
/// closed and leaves it). Whichever commits first decides, and the
/// other finds the row as that left it. A team whose invitation is held past the clearing's wait is
/// given up and left to the next run, and the next team is still cleared.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ClearAddressLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private static readonly Logins Logins = TestCluster.Logins;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>A run of the clearing, as the job runs it, on a way to the database of the runner's own: what it said.</summary>
    private async Task<string> ClearAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).ClearAddressesAsync(Cancel)).ToString();
    }

    /// <summary>
    /// A transaction under a login become its role, held open until it is committed or let go
    /// (rolled back). Its clock is its start: what it does later, it does as of then.
    /// </summary>
    internal sealed class Holding(NpgsqlDataSource source, NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool ended;

        public static async Task<Holding> BeginAsync(TestCluster cluster, string login, string role)
        {
            var source = cluster.As(login, errorDetail: true);
            var connection = await source.OpenConnectionAsync(Cancel);
            var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync($"set local role {role}", Cancel);
            return new Holding(source, connection, transaction);
        }

        /// <summary>The same, on a connection of the superuser's: no role, no policy.</summary>
        public static async Task<Holding> BeginAsSuperuserAsync(TestCluster cluster)
        {
            var source = cluster.AsSuperuser();
            var connection = await source.OpenConnectionAsync(Cancel);
            var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync("select 1", Cancel);
            return new Holding(source, connection, transaction);
        }

        public Task<int> RunAsync(string sql, params (string, object)[] parameters) => connection.RunAsync(sql, Cancel, parameters);

        public Task<T> ScalarAsync<T>(string sql, params (string, object)[] parameters) => connection.ScalarAsync<T>(sql, Cancel, parameters);

        public async Task CommitAsync()
        {
            await transaction.CommitAsync(Cancel);
            ended = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (!ended)
            {
                await transaction.RollbackAsync(Cancel);
            }

            await transaction.DisposeAsync();
            await connection.DisposeAsync();
            await source.DisposeAsync();
        }
    }

    /// <summary>
    /// Alpha, with Pat, a person of the team with no membership, and an invitation to Pat made
    /// 26 hours ago.
    /// </summary>
    private async Task<(TeamOf Alpha, Guid Pat, Guid Invitation)> PlantInvitationAsync(bool open = true)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (pat, invitation) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        await hand.RunAsync("insert into team.person (team_id, id, name) values (@team, @id, 'Pat Example')", Cancel, ("team", alpha.Team), ("id", pat));
        await ClearAddressTests.PlantAsync(hand, alpha.Team, invitation, "pat@example.com", "26 hours", open ? "1 hour" : "-1 hour", person: pat);
        return (alpha, pat, invitation);
    }

    /// <summary>
    /// Expire the invitation between the two transaction starts. At read committed, the first
    /// transaction sees the new expiry when it writes, with now() still set to its earlier start.
    /// </summary>
    private async Task ExpireAsync(Guid team, Guid invitation, Holding competing)
    {
        var began = await competing.ScalarAsync<DateTime>("select now()");
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        Assert.Equal(
            1,
            await hand.RunAsync(
                """
                update team.invitation set expires_at = clock_timestamp()
                where team_id = @team and id = @id and expires_at > statement_timestamp()
                    and statement_timestamp() > @began
                """,
                Cancel,
                ("team", team),
                ("id", invitation),
                ("began", began)
            )
        );
    }

    /// <summary>The clearing's statement for alpha, in a transaction of the runner's own held open: the clearing first.</summary>
    private async Task<Holding> ClearingHeldAsync(Guid team)
    {
        var held = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role);
        Assert.Equal(1, await held.RunAsync(SystemSql.ClearInvitationAddresses.Text, ("team", team)));
        return held;
    }

    private Task<string> AddressOfAsync(Guid invitation) =>
        Look<string>("select coalesce(email, 'none') || ', ' || case when revoked_at is not null then 'revoked' when accepted_at is not null then 'accepted' else 'neither' end || ', ' || coalesce(person_id::text, 'no person') from team.invitation where id = @id", ("id", invitation));

    /// <summary>
    /// A revocation begun while the invitation was open, its update sent once it has expired,
    /// against the clearing. The revocation first: the clearing waits, finds the invitation revoked
    /// and still closed, and clears it. The clearing first: the revocation waits, finds no address,
    /// and revokes nothing, as for one no longer pending.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARevocationAndTheClearingOfOneInvitation(bool revocationFirst)
    {
        var (alpha, pat, invitation) = await PlantInvitationAsync();
        await using var revoking = await Holding.BeginAsync(cluster, Logins.SignIn, Roles.SignIn);
        await ExpireAsync(alpha.Team, invitation, revoking);
        (string, object)[] of = [("team", alpha.Team), ("Invitation", invitation)];

        if (revocationFirst)
        {
            Assert.Equal(1, await revoking.RunAsync(SignInSql.RevokeInvitation.Text, of));
            var clearing = ClearAsync();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await revoking.CommitAsync();
            Assert.Equal("addresses of closed invitations: 1 cleared, none left; teams: 1 finished, 0 given up, 0 failed", await clearing.WaitAsync(Ends, Cancel));
            Assert.Equal($"none, revoked, {pat}", await AddressOfAsync(invitation));
        }
        else
        {
            Task<int> revoked;
            await using (var clearing = await ClearingHeldAsync(alpha.Team))
            {
                revoked = revoking.RunAsync(SignInSql.RevokeInvitation.Text, of);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await clearing.CommitAsync();
            }

            Assert.Equal(0, await revoked.WaitAsync(Ends, Cancel));
            await revoking.CommitAsync();
            Assert.Equal($"none, neither, {pat}", await AddressOfAsync(invitation));
            Assert.Equal("addresses of closed invitations: 0 cleared, none left; teams: 1 finished, 0 given up, 0 failed", await ClearAsync());
        }
    }

    /// <summary>
    /// An acceptance begun while the invitation was open, its update sent once it has expired,
    /// against the clearing. The acceptance first: it clears the address itself, and the clearing,
    /// once it has waited, finds the invitation accepted, counts nothing and says none is left. The
    /// clearing first: the acceptance waits, finds no address, and accepts nothing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAcceptanceAndTheClearingOfOneInvitation(bool acceptanceFirst)
    {
        var (alpha, pat, invitation) = await PlantInvitationAsync();
        await using var accepting = await Holding.BeginAsync(cluster, Logins.SignIn, Roles.SignIn);
        await ExpireAsync(alpha.Team, invitation, accepting);
        (string, object)[] of = [("team", alpha.Team), ("Invitation", invitation)];

        if (acceptanceFirst)
        {
            Assert.Equal(1, await accepting.RunAsync(SignInSql.CloseInvitation.Text, of));
            var clearing = ClearAsync();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await accepting.CommitAsync();
            Assert.Equal("addresses of closed invitations: 0 cleared, none left; teams: 1 finished, 0 given up, 0 failed", await clearing.WaitAsync(Ends, Cancel));
            Assert.Equal($"none, accepted, {pat}", await AddressOfAsync(invitation));
        }
        else
        {
            Task<int> accepted;
            await using (var clearing = await ClearingHeldAsync(alpha.Team))
            {
                accepted = accepting.RunAsync(SignInSql.CloseInvitation.Text, of);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await clearing.CommitAsync();
            }

            Assert.Equal(0, await accepted.WaitAsync(Ends, Cancel));
            await accepting.CommitAsync();
            Assert.Equal($"none, neither, {pat}", await AddressOfAsync(invitation));
        }
    }

    /// <summary>
    /// A member's invitations revoked all at once, as their removal does (those that name them) and
    /// as a lowered role or a deleted account does (those they made), begun while the invitation
    /// was open, its update sent once it has expired, against the clearing. The revocation first:
    /// the clearing waits, finds the invitation revoked and still closed, and clears it. The
    /// clearing first: the revocation waits, finds no address, and revokes nothing, so that no
    /// audit row is written for an invitation that had closed.
    /// </summary>
    [Theory]
    [InlineData("naming the member", true)]
    [InlineData("naming the member", false)]
    [InlineData("made by the member", true)]
    [InlineData("made by the member", false)]
    public async Task AMembersRevocationsAndTheClearingOfTheirInvitation(string which, bool revocationFirst)
    {
        var (alpha, pat, invitation) = await PlantInvitationAsync();
        await using var revoking = await Holding.BeginAsync(cluster, Logins.SignIn, Roles.SignIn);
        await ExpireAsync(alpha.Team, invitation, revoking);
        // The planted invitation was made by a person whose id is its own (ClearAddressTests).
        var (statement, of) = which == "naming the member"
            ? (SignInSql.RevokeInvitationsOfMember.Text, new (string, object)[] { ("team", alpha.Team), ("Person", pat), ("User", Guid.CreateVersion7()) })
            : (SignInSql.RevokeInvitationsMadeBy.Text, [("team", alpha.Team), ("Person", invitation), ("Kept", Array.Empty<string>())]);

        if (revocationFirst)
        {
            Assert.Equal(1, await revoking.RunAsync(statement, of));
            var clearing = ClearAsync();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await revoking.CommitAsync();
            Assert.Equal("addresses of closed invitations: 1 cleared, none left; teams: 1 finished, 0 given up, 0 failed", await clearing.WaitAsync(Ends, Cancel));
            Assert.Equal($"none, revoked, {pat}", await AddressOfAsync(invitation));
        }
        else
        {
            Task<int> revoked;
            await using (var clearing = await ClearingHeldAsync(alpha.Team))
            {
                revoked = revoking.RunAsync(statement, of);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await clearing.CommitAsync();
            }

            Assert.Equal(0, await revoked.WaitAsync(Ends, Cancel));
            await revoking.CommitAsync();
            Assert.Equal($"none, neither, {pat}", await AddressOfAsync(invitation));
        }
    }

    /// <summary>
    /// The person an invitation names deleted (the key leaves the invitation naming none), against
    /// the clearing. Either first, the other waits for the invitation's row and then does its own
    /// part: the invitation ends with neither its address nor its person.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APersonDeletedAndTheClearingOfTheirInvitation(bool deletionFirst)
    {
        var (alpha, pat, invitation) = await PlantInvitationAsync(open: false);
        const string Delete = "delete from team.person where team_id = @team and id = @id";

        if (deletionFirst)
        {
            await using (var deleting = await Holding.BeginAsSuperuserAsync(cluster))
            {
                Assert.Equal(1, await deleting.RunAsync(Delete, ("team", alpha.Team), ("id", pat)));
                var clearing = ClearAsync();
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await deleting.CommitAsync();
                Assert.Equal("addresses of closed invitations: 1 cleared, none left; teams: 1 finished, 0 given up, 0 failed", await clearing.WaitAsync(Ends, Cancel));
            }
        }
        else
        {
            await using var deleting = await Holding.BeginAsSuperuserAsync(cluster);
            Task<int> deleted;
            await using (var clearing = await ClearingHeldAsync(alpha.Team))
            {
                deleted = deleting.RunAsync(Delete, ("team", alpha.Team), ("id", pat));
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await clearing.CommitAsync();
            }

            Assert.Equal(1, await deleted.WaitAsync(Ends, Cancel));
            await deleting.CommitAsync();
        }

        Assert.Equal("none, neither, no person", await AddressOfAsync(invitation));
    }

    /// <summary>
    /// Two clearings' statements at once under the runner's role: the first clears the invitation
    /// and holds it; the second, which found it closed too, waits, and once the first commits finds
    /// its address gone and neither clears nor counts it. The update's policy holds this, which
    /// leaves out an invitation with no address (the runner cannot test the address itself). The
    /// runner's login has one connection, so two runs do not meet like this; the second is the
    /// superuser become the role, and waits as long as it takes, where a run waits its 200 ms.
    /// </summary>
    [Fact]
    public async Task TwoClearingsAtOnceClearAnInvitationOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var invitation = Guid.CreateVersion7();
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            await ClearAddressTests.PlantAsync(hand, alpha.Team, invitation, "twice@example.com", "26 hours", "-1 hour");
        }

        await using (var first = await ClearingHeldAsync(alpha.Team))
        await using (var second = await Holding.BeginAsSuperuserAsync(cluster))
        {
            await second.RunAsync($"set local role {SystemDatabase.Role}");
            var said = second.RunAsync(SystemSql.ClearInvitationAddresses.Text, ("team", alpha.Team));
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await first.CommitAsync();
            Assert.Equal(0, await said.WaitAsync(Ends, Cancel));
            await second.CommitAsync();
        }

        Assert.Equal("none", await Look<string>("select coalesce(email, 'none') from team.invitation where id = @id", ("id", invitation)));
    }

    /// <summary>
    /// Alpha's closed invitation held by another transaction past the clearing's wait: alpha is
    /// given up, which the run says, and bravo's is still cleared; once it is let go, the next run
    /// clears alpha's.
    /// </summary>
    [Fact]
    public async Task AHeldInvitationGivesUpItsTeamAndTheNextTeamIsStillCleared()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (held, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            await ClearAddressTests.PlantAsync(hand, alpha.Team, held, "held@example.com", "26 hours", "-1 hour");
            await ClearAddressTests.PlantAsync(hand, bravo.Team, other, "other@example.com", "26 hours", "-1 hour");
        }

        await using (var holding = await Holding.BeginAsSuperuserAsync(cluster))
        {
            await holding.RunAsync("select from team.invitation where team_id = @team and id = @id for update", ("team", alpha.Team), ("id", held));
            var said = await ClearAsync().WaitAsync(Ends, Cancel);
            Assert.StartsWith(
                "addresses of closed invitations: 1 cleared, then gave up on a row another transaction held (the database refused (55P03 ",
                said,
                StringComparison.Ordinal
            );
            Assert.EndsWith("; the next run goes on; teams: 1 finished, 1 given up, 0 failed", said, StringComparison.Ordinal);
        }

        Assert.Equal("none", await Look<string>("select coalesce(email, 'none') from team.invitation where id = @id", ("id", other)));
        Assert.Equal("held@example.com", await Look<string>("select coalesce(email, 'none') from team.invitation where id = @id", ("id", held)));
        Assert.Equal("addresses of closed invitations: 1 cleared, none left; teams: 2 finished, 0 given up, 0 failed", await ClearAsync());
        Assert.Equal("none", await Look<string>("select coalesce(email, 'none') from team.invitation where id = @id", ("id", held)));
    }
}
