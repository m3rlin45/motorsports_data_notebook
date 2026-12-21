using InfernoCloud.Data;
using InfernoCloud.Schema;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class AuditAgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Unwaited = TimeSpan.FromSeconds(5);

    private static readonly Logins Logins = TestCluster.Logins;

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

    private async Task<(TeamOf Alpha, Guid Old)> OneOldEntryAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        return (alpha, await AuditAgeTests.PlantAsync(hand, alpha.Team, "181 days"));
    }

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
