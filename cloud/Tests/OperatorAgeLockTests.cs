using InfernoCloud.Data;
using InfernoCloud.Schema;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of the operator's records past their ages, by the guard's function,
/// against what runs beside it, with real concurrency, in both orders. Two steps write rows it
/// deletes: the master tool's new enrolment ends an operator's sessions and closes its
/// enrolments, in that order; the operator-action command takes an approved action past its hour,
/// ends it and deletes its address, in that order; each the deletion's. The step holding them
/// first, the run gives up at its 200 ms and the step goes on; the run holding them first, the
/// step waits for it, or passes over an action it deletes, and goes on. Another deletion of the
/// same rows waits; whichever commits first deletes them, and the other finds them gone.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class OperatorAgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    /// <summary>How long a run that gives up may take, far more than it needs: its own wait is its 200 ms (<see cref="SystemDatabase.LongestWait"/>).</summary>
    private static readonly TimeSpan Unwaited = TimeSpan.FromSeconds(5);

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A run of the deletion, as the job runs it, on a way to the database of the runner's own: what it said.</summary>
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

    /// <summary>
    /// The master tool's enrolment of an operator that replaces its keys, as it ends the operator's
    /// sessions and closes its enrolments (MasterDatabase), against the deletion. The step first,
    /// its transaction held open: the run gives up, deleting nothing, and the step commits; the
    /// next run deletes both. The deletion first, its transaction held open: the step waits for
    /// it, and once it commits finds both gone and commits.
    /// </summary>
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

    /// <summary>
    /// The operator-action command against the deletion, on an action approved and never started:
    /// two days ago, whose address is due and its row not; or 181 days ago, both due. The command
    /// first, its transaction held open as it takes the action, ends it refused and deletes its
    /// address: the run gives up, deleting nothing, and the next deletes nothing of it either, the
    /// action just ended. The deletion first, its transaction held open: the command, as the job
    /// runs it, waits for the address and then ends the action refused; or, the action itself
    /// deleted, passes over it and finds none waiting. Either way the address is gone.
    /// </summary>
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

    /// <summary>An action as it stands: whether it ended, how, and how many addresses it has; or gone.</summary>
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

    /// <summary>
    /// Two deletions at once under the runner's role: the first deletes the old rows and holds
    /// them; the second, which found them too, waits. The first committed, the second finds them
    /// gone and counts nothing; the first let go, the second deletes them. The runner's login has
    /// one connection, so two runs do not meet like this; the second is the superuser become the
    /// role, and waits as long as it takes, where a run waits its 200 ms.
    /// </summary>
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
