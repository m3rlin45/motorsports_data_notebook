namespace InfernoCloud.Data;

public sealed partial class SystemDatabase(MainDatabase database)
{
    internal const string Role = "system_role";

    public Task<IReadOnlyList<DeviceCancellation>> DeviceCancellationsAsync(CancellationToken cancel) =>
        database.InTransactionAsync<IReadOnlyList<DeviceCancellation>>(Role, async transaction =>
        {
            var batch = await transaction.WayInAsync<DeviceCancellationBatch>(
                """
                select coalesce(array_agg(team_id order by team_id, id), array[]::uuid[]) as team_ids,
                    coalesce(array_agg(id order by team_id, id), array[]::uuid[]) as ids,
                    coalesce(array_agg(session_url order by team_id, id), array[]::text[]) as session_urls
                from guard.device_cancel_candidates()
                """, null);
            return batch.Ids.Select((id, index) => new DeviceCancellation(batch.TeamIds[index], id, batch.SessionUrls[index])).ToArray();
        }, cancel);

    public Task<bool> FinishDeviceCancellationAsync(DeviceCancellation item, CancellationToken cancel, DateTime? retainUntil = null) =>
        database.InTransactionAsync(Role, transaction => transaction.WayInAsync<bool>(
            "select guard.device_reconcile(@TeamId, @Id, @SessionUrl, @RetainUntil)",
            new { item.TeamId, item.Id, item.SessionUrl, RetainUntil = retainUntil }), cancel);

    public const int MostOfAKind = 5000;

    // The most statements of ceremonies a run sends, where every other kind's is `MostOfAKind`: anyone may make a
    // ceremony by begin, and the most begin lets the sign-in service's instances make in an hour, between two
    // runs, is 2 x (2 a second x 3,600 + a burst of 20) = 14,440 (#661), well over the others' most. This is above
    // it with room, so that a flood held at that rate is taken every hour and the table stays bounded, about
    // 30,000 rows: a ceremony lives 5 minutes, then the hour after it expired, then up to an hour to the next run.
    // Its transactions are each one row still, and the run longer only while a flood lasts.
    public const int MostCeremonies = 20_000;

    // The longest a statement of the sweep waits for a row another transaction holds before the kind gives up,
    // well under the database's wait before it looks for a deadlock (one second, PostgreSQL's default; the
    // instance's flags leave it so, database.tf). The sweep holds a row only inside the one statement that deletes
    // it (a recovery, and then its ceremonies by the cascade), so whatever comes to wait on it began waiting after
    // the sweep did, and the sweep gives up first: in a deadlock with a step of a person's it is the sweep that
    // ends, never the step.
    public static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(200);

    public const string SignInKept = "30 days";

    public Task<IReadOnlyList<Swept>> SweepAsync(CancellationToken cancel) => SweepAsync(MostOfAKind, MostCeremonies, cancel);

    internal async Task<IReadOnlyList<Swept>> SweepAsync(int mostOfAKind, int mostCeremonies, CancellationToken cancel)
    {
        var swept = new List<Swept>();
        swept.Add(await SweepAsync("ceremonies", SystemSql.SweepCeremony, mostCeremonies, cancel));
        swept.Add(await SweepAsync("passes", SystemSql.SweepPass, mostOfAKind, cancel));
        swept.Add(await SweepAsync("codes", SystemSql.SweepCode, mostOfAKind, cancel));
        swept.Add(await SweepAsync("recoveries", SystemSql.SweepRecovery, mostOfAKind, cancel));
        swept.Add(await SweepAsync("changes of address", SystemSql.SweepAddressChange, mostOfAKind, cancel));
        swept.Add(await SweepAsync("sign-ins ended over 30 days ago", SystemSql.SweepSignIn, mostOfAKind, cancel));
        swept.Add(await SweepAsync("uses of a sign-in that is gone", SystemSql.SweepSignInUse, mostOfAKind, cancel));
        return swept;
    }

    private async Task<Swept> SweepAsync(string kind, Statement<None, SweptRow> statement, int most, CancellationToken cancel)
    {
        var rows = 0;
        try
        {
            for (var sent = 0; sent < most; sent++)
            {
                var one = await database.InTransactionAsync(
                    Role,
                    async transaction =>
                    {
                        await transaction.WaitAtMostAsync(LongestWait);
                        return await transaction.ReadOneAsync(statement, None.Value);
                    },
                    cancel
                );
                if (one.Picked is null)
                {
                    return new Swept(kind, rows, SweepEnd.NoneLeft, null);
                }

                if (one.Gone is not null)
                {
                    rows++;
                }
            }

            return new Swept(kind, rows, SweepEnd.Most, null);
        }
        catch (DatabaseException waited) when (waited.SqlState is LockNotAvailable or DeadlockDetected)
        {
            return new Swept(kind, rows, SweepEnd.GaveUp, waited.Message);
        }
        catch (DatabaseException failed)
        {
            return new Swept(kind, rows, SweepEnd.Failed, failed.Message);
        }
    }

    public Task<Swept> ClearAddressesAsync(CancellationToken cancel) =>
        TeamByTeamAsync("addresses of closed invitations", SystemSql.ClearInvitationAddresses, None.Value, null, Cleared, cancel);

    public const int MostAuditEntriesAStatement = 1000;

    public const int MostAuditStatementsATeam = 20;

    public Task<Swept> DeleteAgedAuditEntriesAsync(CancellationToken cancel) =>
        TeamByTeamAsync(
            "audit entries past 180 days",
            SystemSql.DeleteAgedAuditEntries,
            new AtMost(MostAuditEntriesAStatement),
            MostAuditEntriesAStatement,
            Deleted,
            cancel
        );

    internal const string ForgetSupportEntries = "select guard.support_forget() as deleted";

    // The deletion of the support reader's entries past their 180 days (`ForgetSupportEntries`): one call of the
    // guard's function for every entry, in a transaction of its own, which gives up past `LongestWait` as every
    // kind does and is left to the next run, and fails the run where it fails otherwise. How many entries were
    // deleted, and how the deletion ended.
    public async Task<Swept> DeleteAgedSupportEntriesAsync(CancellationToken cancel)
    {
        const string kind = "support reader's entries past 180 days";
        try
        {
            var rows = await database.InTransactionAsync(
                Role,
                async transaction =>
                {
                    await transaction.WaitAtMostAsync(LongestWait);
                    return (await transaction.WayInAsync<SupportForgotten>(ForgetSupportEntries, null)).Deleted;
                },
                cancel
            );
            return new Swept(kind, rows, SweepEnd.NoneLeft, null);
        }
        catch (DatabaseException waited) when (waited.SqlState is LockNotAvailable or DeadlockDetected)
        {
            return new Swept(kind, 0, SweepEnd.GaveUp, waited.Message);
        }
        catch (DatabaseException failed)
        {
            return new Swept(kind, 0, SweepEnd.Failed, failed.Message);
        }
    }

    private async Task<Swept> TeamByTeamAsync<TArguments>(
        string kind,
        Statement<TArguments, None> statement,
        TArguments arguments,
        int? most,
        string done,
        CancellationToken cancel
    )
        where TArguments : notnull
    {
        var (rows, finished, atMost, gaveUp, failed) = (0, 0, 0, 0, 0);
        string? firstGaveUp = null, firstFailed = null;
        Swept Ended(SweepEnd end)
        {
            var teams = most is null
                ? $"teams: {finished} finished, {gaveUp} given up, {failed} failed"
                : $"teams: {finished} finished, {atMost} at the most, {gaveUp} given up, {failed} failed";
            return failed > 0 || end == SweepEnd.Failed
                ? new Swept(kind, rows, SweepEnd.Failed, firstFailed, done, teams)
                : new Swept(kind, rows, end, end == SweepEnd.GaveUp ? firstGaveUp : null, done, teams);
        }

        try
        {
            for (var after = Guid.Empty; ;)
            {
                var team = await database.InTransactionAsync(Role, transaction => transaction.ReadOptionalAsync(SystemSql.NextTeam, new TeamAfter(after)), cancel);
                if (team is null)
                {
                    return Ended(gaveUp > 0 ? SweepEnd.GaveUp : atMost > 0 ? SweepEnd.Most : SweepEnd.NoneLeft);
                }

                after = team.Id;
                try
                {
                    for (var sent = 1; ; sent++)
                    {
                        var wrote = await database.InTransactionAsync(
                            Role,
                            async transaction =>
                            {
                                await transaction.WaitAtMostAsync(LongestWait);
                                return await transaction.RunAsync(statement, arguments, team.Id);
                            },
                            cancel
                        );
                        rows += wrote;
                        if (most is not { } bound || wrote < bound)
                        {
                            finished++;
                            break;
                        }

                        if (sent == MostAuditStatementsATeam)
                        {
                            atMost++;
                            break;
                        }
                    }
                }
                catch (DatabaseException waited) when (waited.SqlState is LockNotAvailable or DeadlockDetected)
                {
                    gaveUp++;
                    firstGaveUp ??= waited.Message;
                }
                catch (DatabaseException refused)
                {
                    failed++;
                    firstFailed ??= refused.Message;
                }
            }
        }
        catch (DatabaseException unread)
        {
            firstFailed ??= unread.Message;
            return Ended(SweepEnd.Failed);
        }
    }

    // The operator's records past their ages, deleted by the guard's function (Functions.cs), which answers how
    // many: an action's address a day after its approval or its touch's expiry; an action never approved 180 days
    // after its touch expired, any other 180 days after its latest time; a ceremony and an enrolment a day after
    // they expired; a session 180 days after it expired. An action holds a person's address, a team's name or a
    // reason given; a session, a ceremony or an enrolment, a hash or a challenge. The role is given nothing on
    // them: the ages are the function's, and nothing this sends widens them. Not team by team: they are no team's.
    // A call of the guard's, which the statement check refuses in a statement, so it goes by the way in as the web
    // server's entry does (`Transaction.WayInAsync{TRow}`; #674).
    internal const string ForgetOperatorRecords = "select guard.operator_forget() as deleted";

    // The deletion of the operator's records past their ages (`ForgetOperatorRecords`): one call of the guard's
    // function for every row, in a transaction of its own, which gives up past `LongestWait` as every kind does
    // and is left to the next run, and fails the run where it fails otherwise. Two steps write rows it deletes:
    // the master tool's enrolment (a session it ends, an enrolment it closes) and the operator-action command (an
    // approved action it takes past its hour, and its address); the function takes the tables in their order, and
    // a row one of them holds the run waits for at most its 200 ms, long before the database looks for a deadlock,
    // so the step is never the one ended. How many rows were deleted, and how the deletion ended.
    public async Task<Swept> DeleteAgedOperatorRecordsAsync(CancellationToken cancel)
    {
        const string kind = "operator's records past their ages";
        try
        {
            var rows = await database.InTransactionAsync(
                Role,
                async transaction =>
                {
                    await transaction.WaitAtMostAsync(LongestWait);
                    return (await transaction.WayInAsync<OperatorForgotten>(ForgetOperatorRecords, null)).Deleted;
                },
                cancel
            );
            return new Swept(kind, rows, SweepEnd.NoneLeft, null);
        }
        catch (DatabaseException waited) when (waited.SqlState is LockNotAvailable or DeadlockDetected)
        {
            return new Swept(kind, 0, SweepEnd.GaveUp, waited.Message);
        }
        catch (DatabaseException failed)
        {
            return new Swept(kind, 0, SweepEnd.Failed, failed.Message);
        }
    }

    private const string Cleared = "cleared";

    private const string Deleted = "deleted";

    private const string LockNotAvailable = "55P03";

    private const string DeadlockDetected = "40P01";
}

internal sealed record OperatorForgotten(int Deleted);

internal sealed record SupportForgotten(int Deleted);

public enum SweepEnd
{
    NoneLeft,

    Most,

    // A statement waited for a row another transaction held, and gave up (or the database ended it to end a
    // deadlock): the kind is left to the next run. Not a failure of the run.
    GaveUp,

    Failed,
}

public sealed record Swept(string Kind, int Rows, SweepEnd End, string? Why, string Done = "deleted", string? Teams = null)
{
    public override string ToString() =>
        (
            End switch
            {
                SweepEnd.NoneLeft => $"{Kind}: {Rows} {Done}, none left",
                SweepEnd.Most => $"{Kind}: {Rows} {Done}, the most a run tries; the next run goes on",
                SweepEnd.GaveUp => $"{Kind}: {Rows} {Done}, then gave up on a row another transaction held ({Why}); the next run goes on",
                _ => $"{Kind}: {Rows} {Done}, then failed: {Why}",
            }
        ) + (Teams is null ? "" : $"; {Teams}");
}

public sealed record DeviceCancellation(Guid TeamId, Guid Id, string? SessionUrl);

internal sealed class DeviceCancellationBatch
{
    public Guid[] TeamIds { get; init; } = [];
    public Guid[] Ids { get; init; } = [];
    public string?[] SessionUrls { get; init; } = [];
}
