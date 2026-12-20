using InfernoCloud.Data;
using InfernoCloud.Schema;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of audit entries past their 180 days against what runs beside it,
/// with real concurrency, in both orders. No step updates or deletes an entry: every step that
/// writes one adds it, which takes no lock the deletion takes, and the deletion takes none an
/// addition needs, so neither waits for the other. Only another deletion of the same entries
/// meets it on a row; whichever commits first deletes them, and the other finds them gone. (A
/// team's deletion would too, by the key's cascade; no step deletes a team yet.)
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuditAgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a step that waits for nothing may take, far more than it needs: the run's own wait
    /// is its 200 ms (<see cref="SystemDatabase.LongestWait"/>), and an addition is given this as its
    /// wait for a lock, so that one that waits is refused rather than left hanging.
    /// </summary>
    private static readonly TimeSpan Unwaited = TimeSpan.FromSeconds(5);

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A run of the deletion, as the job runs it, on a way to the database of the runner's own: what it said.</summary>
    private async Task<string> DeleteAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).DeleteAgedAuditEntriesAsync(Cancel)).ToString();
    }

    private async Task<long> CountAsync(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<long>(sql, Cancel, parameters);
    }

    /// <summary>Alpha, with one entry written 181 days ago: its id.</summary>
    private async Task<(TeamOf Alpha, Guid Old)> OneOldEntryAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        return (alpha, await AuditAgeTests.PlantAsync(hand, alpha.Team, "181 days"));
    }

    /// <summary>
    /// An entry of alpha's added by the sign-in service, as the operator's commands add one
    /// (<see cref="SignInSql.AuditOperator"/>), against the deletion. The entry first, its
    /// transaction held open: the run deletes the old entry without waiting and leaves the new one,
    /// which it cannot see. The deletion first, its transaction held open: the entry is added
    /// without waiting. Either way the old entry goes and the new one stays.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEntryAddedAndTheDeletion(bool entryFirst)
    {
        var (alpha, old) = await OneOldEntryAsync();
        var added = Guid.CreateVersion7();
        (string, object)[] entry =
        [
            ("team", alpha.Team),
            ("Id", added),
            ("Action", "test entry"),
            ("Target", alpha.Team),
            ("TargetKind", "team"),
            ("Detail", "added beside the deletion"),
        ];

        if (entryFirst)
        {
            await using var adding = await Holding.BeginAsync(cluster, Logins.SignIn, Roles.SignIn);
            Assert.Equal(1, await adding.RunAsync(SignInSql.AuditOperator.Text, entry));
            Assert.Equal(
                "audit entries past 180 days: 1 deleted, none left; teams: 1 finished, 0 at the most, 0 given up, 0 failed",
                await DeleteAsync().WaitAsync(Unwaited, Cancel)
            );
            await adding.CommitAsync();
        }
        else
        {
            await using var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role);
            Assert.Equal(1, await deleting.RunAsync(SystemSql.DeleteAgedAuditEntries.Text, ("team", alpha.Team), ("Most", SystemDatabase.MostAuditEntriesAStatement)));
            await using (var adding = await Holding.BeginAsync(cluster, Logins.SignIn, Roles.SignIn))
            {
                await adding.RunAsync($"set local lock_timeout = {(int)Unwaited.TotalMilliseconds}");
                Assert.Equal(1, await adding.RunAsync(SignInSql.AuditOperator.Text, entry));
                await adding.CommitAsync();
            }

            await deleting.CommitAsync();
        }

        Assert.Equal(0L, await CountAsync("select count(*) from team.audit_outbox where id = @id", ("id", old)));
        Assert.Equal(1L, await CountAsync("select count(*) from team.audit_outbox where id = @id", ("id", added)));
    }

    /// <summary>
    /// Two deletions' statements at once under the runner's role: the first deletes the old entry
    /// and holds it; the second, which found it too, waits. The first committed, the second finds
    /// it gone and counts nothing; the first let go, the second deletes it. The runner's login has
    /// one connection, so two runs do not meet like this; the second is the superuser become the
    /// role, and waits as long as it takes, where a run waits its 200 ms.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoDeletionsAtOnceDeleteAnEntryOnce(bool firstCommits)
    {
        var (alpha, old) = await OneOldEntryAsync();
        await using var second = await Holding.BeginAsSuperuserAsync(cluster);
        await second.RunAsync($"set local role {SystemDatabase.Role}");
        Task<int> said;
        await using (var first = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
        {
            Assert.Equal(1, await first.RunAsync(SystemSql.DeleteAgedAuditEntries.Text, ("team", alpha.Team), ("Most", SystemDatabase.MostAuditEntriesAStatement)));
            said = second.RunAsync(SystemSql.DeleteAgedAuditEntries.Text, ("team", alpha.Team), ("Most", SystemDatabase.MostAuditEntriesAStatement));
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            if (firstCommits)
            {
                await first.CommitAsync();
            }
        }

        Assert.Equal(firstCommits ? 0 : 1, await said.WaitAsync(Ends, Cancel));
        await second.CommitAsync();
        Assert.Equal(0L, await CountAsync("select count(*) from team.audit_outbox where id = @id", ("id", old)));
    }
}
