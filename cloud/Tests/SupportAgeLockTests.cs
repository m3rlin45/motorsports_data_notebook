using InfernoCloud.Data;
using InfernoCloud.Schema;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of the support reader's entries past their 180 days, by the guard's
/// function, against what runs beside it, with real concurrency, in both orders. No step updates
/// or deletes an entry: the guard's function adds one, which takes no lock the deletion takes, and
/// reads a login's latest without a lock, and the deletion takes none an addition or a read
/// needs, so neither waits for the other. Only another deletion of the same entries meets it on a
/// row; whichever commits first deletes them, and the other finds them gone.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SupportAgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a step that waits for nothing may take, far more than it needs: the run's own wait
    /// is its 200 ms (<see cref="SystemDatabase.LongestWait"/>), and the reader's entry is given
    /// this as its wait for a lock, so that one that waits is refused rather than left hanging.
    /// </summary>
    private static readonly TimeSpan Unwaited = TimeSpan.FromSeconds(5);

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A run of the deletion, as the job runs it, on a way to the database of the runner's own: what it said.</summary>
    private async Task<string> DeleteAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).DeleteAgedSupportEntriesAsync(Cancel)).ToString();
    }

    private async Task<long> CountAsync(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<long>(sql, Cancel, parameters);
    }

    /// <summary>Alpha, with one entry of the reader's whose hour ended 181 days ago: its id.</summary>
    private async Task<(TeamOf Alpha, Guid Old)> OneOldEntryAsync()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        return (alpha, await SupportAgeTests.PlantAsync(hand, alpha.Team, "181 days"));
    }

    /// <summary>
    /// The reader entering alpha by the guard's function, and reading the team it entered, against
    /// the deletion. The entry first, its transaction held open: the run deletes the old entry
    /// without waiting and leaves the new one. The deletion first, its transaction held open: the
    /// reader enters and reads without waiting. Either way the old entry goes, the new one stays,
    /// and the reader reads alpha.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnEntryMadeAndTheDeletion(bool entryFirst)
    {
        var (alpha, old) = await OneOldEntryAsync();
        const string Enter = "select guard.support_enter(@team, 'Looking into a report from the team')";
        const string Reads = "select coalesce((select guard.support_team_id())::text, 'none')";

        if (entryFirst)
        {
            await using (var entering = await Holding.BeginAsync(cluster, TestCluster.Reader, Roles.Support))
            {
                await entering.RunAsync(Enter, ("team", alpha.Team));
                Assert.Equal(
                    "support reader's entries past 180 days: 1 deleted, none left",
                    await DeleteAsync().WaitAsync(Unwaited, Cancel)
                );
                await entering.CommitAsync();
            }

            await using var reading = await Holding.BeginAsync(cluster, TestCluster.Reader, Roles.Support);
            Assert.Equal(alpha.Team.ToString(), await reading.ScalarAsync<string>(Reads));
        }
        else
        {
            await using var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role);
            Assert.Equal(1, await deleting.ScalarAsync<int>(SystemDatabase.ForgetSupportEntries));
            await using (var entering = await Holding.BeginAsync(cluster, TestCluster.Reader, Roles.Support))
            {
                await entering.RunAsync($"set local lock_timeout = {(int)Unwaited.TotalMilliseconds}");
                await entering.RunAsync(Enter, ("team", alpha.Team));
                await entering.CommitAsync();
            }

            await using (var reading = await Holding.BeginAsync(cluster, TestCluster.Reader, Roles.Support))
            {
                await reading.RunAsync($"set local lock_timeout = {(int)Unwaited.TotalMilliseconds}");
                Assert.Equal(alpha.Team.ToString(), await reading.ScalarAsync<string>(Reads));
            }

            await deleting.CommitAsync();
        }

        Assert.Equal(0L, await CountAsync("select count(*) from operator.support_entry where id = @id", ("id", old)));
        Assert.Equal(1L, await CountAsync("select count(*) from operator.support_entry"));
    }

    /// <summary>
    /// Two deletions at once under the runner's role: the first deletes the old entry and holds
    /// it; the second, which found it too, waits. The first committed, the second finds it gone
    /// and counts nothing; the first let go, the second deletes it. The runner's login has one
    /// connection, so two runs do not meet like this; the second is the superuser become the role,
    /// and waits as long as it takes, where a run waits its 200 ms.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoDeletionsAtOnceDeleteAnEntryOnce(bool firstCommits)
    {
        var (_, old) = await OneOldEntryAsync();
        await using var second = await Holding.BeginAsSuperuserAsync(cluster);
        await second.RunAsync($"set local role {SystemDatabase.Role}");
        Task<int> said;
        await using (var first = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
        {
            Assert.Equal(1, await first.ScalarAsync<int>(SystemDatabase.ForgetSupportEntries));
            said = second.ScalarAsync<int>(SystemDatabase.ForgetSupportEntries);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            if (firstCommits)
            {
                await first.CommitAsync();
            }
        }

        Assert.Equal(firstCommits ? 0 : 1, await said.WaitAsync(Ends, Cancel));
        await second.CommitAsync();
        Assert.Equal(0L, await CountAsync("select count(*) from operator.support_entry where id = @id", ("id", old)));
    }
}
