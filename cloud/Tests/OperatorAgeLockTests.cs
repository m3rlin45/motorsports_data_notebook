using InfernoCloud.Data;
using InfernoCloud.Schema;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class OperatorAgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Unwaited = TimeSpan.FromSeconds(5);

    private static readonly Logins Logins = TestCluster.Logins;

    private async Task<string> DeleteAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).DeleteAgedOperatorRecordsAsync(Cancel)).ToString();
    }

    private async Task<long> LeftAsync(Guid session, Guid enrolment)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<long>(
            "select (select count(*) from operator.operator_session where id = @s) + (select count(*) from operator.operator_enrolment where id = @e)",
            Cancel,
            ("s", session),
            ("e", enrolment)
        );
    }

    /// <summary>An operator with a session that expired 181 days ago and was never ended, and an enrolment that expired two days ago and was never used.</summary>
    private async Task<(Guid Operator, Guid Session, Guid Enrolment)> OldRecordsAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        var who = await OperatorAgeTests.OperatorAsync(hand);
        return (who, await OperatorAgeTests.PlantAsync(hand, who, "session", "181 days"), await OperatorAgeTests.PlantAsync(hand, who, "enrolment", "2 days"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheMasterToolsEnrolmentAndTheDeletion(bool stepFirst)
    {
        var (who, session, enrolment) = await OldRecordsAsync();
        await using var step = await Holding.BeginAsync(cluster, Logins.Master, Roles.Master);

        if (stepFirst)
        {
            Assert.Equal(1, await step.RunAsync(MasterSql.EndSessionsOf.Text, ("Operator", who)));
            Assert.Equal(1, await step.RunAsync(MasterSql.CloseEnrolmentsOf.Text, ("Operator", who)));
            Assert.StartsWith(
                $"{OperatorAgeTests.Kind}: 0 deleted, then gave up on a row another transaction held (",
                await DeleteAsync().WaitAsync(Unwaited, Cancel),
                StringComparison.Ordinal
            );
            await step.CommitAsync();
            Assert.Equal(2L, await LeftAsync(session, enrolment));
            Assert.Equal($"{OperatorAgeTests.Kind}: 2 deleted, none left", await DeleteAsync());
        }
        else
        {
            await using (var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
            {
                Assert.Equal(2, await deleting.ScalarAsync<int>(SystemDatabase.ForgetOperatorRecords));
                var ending = step.RunAsync(MasterSql.EndSessionsOf.Text, ("Operator", who));
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await deleting.CommitAsync();
                Assert.Equal(0, await ending.WaitAsync(Ends, Cancel));
            }

            Assert.Equal(0, await step.RunAsync(MasterSql.CloseEnrolmentsOf.Text, ("Operator", who)));
            await step.CommitAsync();
        }

        Assert.Equal(0L, await LeftAsync(session, enrolment));
    }

    [Theory]
    [InlineData(true, "2 days")]
    [InlineData(false, "2 days")]
    [InlineData(true, "181 days")]
    [InlineData(false, "181 days")]
    public async Task TheOperatorActionCommandAndTheDeletion(bool commandFirst, string approved)
    {
        await World.DeployAsync(cluster, Cancel);
        Guid action;
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            action = await OperatorAgeTests.PlantAsync(hand, await OperatorAgeTests.OperatorAsync(hand), "approved", approved);
        }

        const string Refused = "refused: not started within an hour of its approval, which is over";
        var old = approved == "181 days";
        if (commandFirst)
        {
            await using (var command = await Holding.BeginAsync(cluster, Logins.SignIn, SignInDatabase.Role))
            {
                Assert.Equal(action, await command.ScalarAsync<Guid>(SignInSql.TakeAction.Text));
                Assert.Equal(1, await command.RunAsync(SignInSql.StartAction.Text, ("Action", action), ("Execution", "operator-action-test")));
                Assert.Equal(1, await command.RunAsync(SignInSql.EndAction.Text, ("Action", action), ("Outcome", Refused)));
                Assert.Equal(1, await command.RunAsync(SignInSql.ClearActionAddress.Text, ("Action", action)));
                Assert.StartsWith(
                    $"{OperatorAgeTests.Kind}: 0 deleted, then gave up on a row another transaction held (",
                    await DeleteAsync().WaitAsync(Unwaited, Cancel),
                    StringComparison.Ordinal
                );
                await command.CommitAsync();
            }

            Assert.Equal($"{OperatorAgeTests.Kind}: 0 deleted, none left", await DeleteAsync());
            Assert.Equal($"ended, {Refused}, address 0", await ActionAsync(action));
        }
        else
        {
            await using var database = cluster.Service(Logins.SignIn);
            await using (var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
            {
                Assert.Equal(old ? 2 : 1, await deleting.ScalarAsync<int>(SystemDatabase.ForgetOperatorRecords));
                var taking = new SignInDatabase(database).TakeActionAsync("operator-action-test", Cancel);
                if (old)
                {
                    Assert.Null(await taking.WaitAsync(Unwaited, Cancel));
                    await deleting.CommitAsync();
                }
                else
                {
                    await RecoveryLockTests.WaitingAsync(cluster, 1);
                    await deleting.CommitAsync();
                    var taken = await taking.WaitAsync(Ends, Cancel);
                    Assert.Equal((action, Refused), (taken?.Id ?? Guid.Empty, taken?.Refused));
                }
            }

            Assert.Equal(old ? "gone" : $"ended, {Refused}, address 0", await ActionAsync(action));
        }
    }

    private async Task<string> ActionAsync(Guid action)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select coalesce(
                (select case when a.ended_at is null then 'not ended' else 'ended' end || ', ' || coalesce(a.outcome, 'no outcome')
                    || ', address ' || (select count(*) from operator.operator_action_address d where d.action_id = a.id)
                 from operator.operator_action a where a.id = @id),
                'gone')
            """,
            Cancel,
            ("id", action)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoDeletionsAtOnceDeleteARecordOnce(bool firstCommits)
    {
        var (_, session, enrolment) = await OldRecordsAsync();
        await using var second = await Holding.BeginAsSuperuserAsync(cluster);
        await second.RunAsync($"set local role {SystemDatabase.Role}");
        Task<int> said;
        await using (var first = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
        {
            Assert.Equal(2, await first.ScalarAsync<int>(SystemDatabase.ForgetOperatorRecords));
            said = second.ScalarAsync<int>(SystemDatabase.ForgetOperatorRecords);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            if (firstCommits)
            {
                await first.CommitAsync();
            }
        }

        Assert.Equal(firstCommits ? 0 : 2, await said.WaitAsync(Ends, Cancel));
        await second.CommitAsync();
        Assert.Equal(0L, await LeftAsync(session, enrolment));
    }
}
