using InfernoCloud.Data;
using InfernoCloud.Schema;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SupportAgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Unwaited = TimeSpan.FromSeconds(5);

    private static readonly Logins Logins = TestCluster.Logins;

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

    private async Task<(TeamOf Alpha, Guid Old)> OneOldEntryAsync()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        return (alpha, await SupportAgeTests.PlantAsync(hand, alpha.Team, "181 days"));
    }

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
