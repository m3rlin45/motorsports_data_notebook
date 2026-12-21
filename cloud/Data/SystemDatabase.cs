namespace InfernoCloud.Data;

/// <summary>
/// The job runner's way to the main database (#434 B8): its role, and the work it does there. A
/// run is several pieces of work, each its own transactions; one that fails or gives up is told
/// and the next still runs, and what one leaves undone the next run finishes.
/// </summary>
/// <param name="database">The main database, signed in to as the job runner's login.</param>
public sealed class SystemDatabase(MainDatabase database)
{
    /// <summary>The role the job runner's login takes in every transaction (Schema/Roles.cs).</summary>
    internal const string Role = "system_role";

    /// <summary>
    /// The most statements of one kind a run sends, each deleting at most one row in a transaction
    /// of its own (<see cref="SystemSql"/>): this bounds a run's time; what is left the next run
    /// takes, and the run says so.
    /// </summary>
    public const int MostOfAKind = 5000;

    /// <summary>
    /// The most statements of ceremonies a run sends, where every other kind's is
    /// <see cref="MostOfAKind"/>: anyone may make a ceremony by begin, and the most begin lets the
    /// sign-in service's instances make in an hour, between two runs, is 2 x (2 a second x 3,600 +
    /// a burst of 20) = 14,440 (#661), well over the others' most. This is above it with room, so
    /// that a flood held at that rate is taken every hour and the table stays bounded, about
    /// 30,000 rows: a ceremony lives 5 minutes, then the hour after it expired, then up to an hour
    /// to the next run. Its transactions are each one row still, and the run longer only while a
    /// flood lasts.
    /// </summary>
    public const int MostCeremonies = 20_000;

    /// <summary>
    /// The longest a statement of the sweep waits for a row another transaction holds before the
    /// kind gives up, well under the database's wait before it looks for a deadlock (one second,
    /// PostgreSQL's default; the instance's flags leave it so, database.tf). The sweep holds a row
    /// only inside the one statement that deletes it (a recovery, and then its ceremonies by the
    /// cascade), so whatever comes to wait on it began waiting after the sweep did, and the sweep
    /// gives up first: in a deadlock with a step of a person's it is the sweep that ends, never
    /// the step.
    /// </summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// How long a sign-in is kept after it ended, revoked or past its end (#615), as PostgreSQL
    /// reads an interval: the sweep's statement (<see cref="SystemSql.SweepSignIn"/>) and the
    /// trigger that bounds the runner's delete (Functions.cs) are written with it, and the members
    /// page says a member with no sign-in left was not active in that long (members.js, which a
    /// test holds to it). Built without a ruling: 30 days are the logs' (#442 J3).
    /// </summary>
    public const string SignInKept = "30 days";

    /// <summary>
    /// The sweep of the account tables: what has expired or been used and is past its age, of
    /// every account, deleted kind by kind (<see cref="SystemSql"/>).
    /// </summary>
    /// <param name="cancel">Stops the sweep between two rows.</param>
    /// <returns>Each kind, in the order swept: how many rows went, and how the kind ended.</returns>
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

    /// <summary>
    /// One kind: a statement a transaction until one finds nothing due. A statement that picked a
    /// row and deleted none found it gone, or no longer due, once the transaction it waited for let
    /// it go; the kind goes on, and only a statement that picks nothing says that none is left.
    /// </summary>
    /// <param name="most">The most statements of the kind the run sends.</param>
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

    /// <summary>
    /// The clearing of closed invitations' addresses (<see cref="SystemSql.ClearInvitationAddresses"/>),
    /// team by team (<see cref="TeamByTeamAsync"/>). What one update holds is bounded by the
    /// invitations a team may make (<see cref="SystemSql.ClearInvitationAddresses"/>), so
    /// <see cref="MostOfAKind"/> is not needed here.
    /// </summary>
    /// <param name="cancel">Stops the clearing between two teams.</param>
    /// <returns>How many addresses were cleared, how many teams ended each way, and how the clearing ended.</returns>
    public Task<Swept> ClearAddressesAsync(CancellationToken cancel) =>
        TeamByTeamAsync("addresses of closed invitations", SystemSql.ClearInvitationAddresses, None.Value, null, Cleared, cancel);

    /// <summary>
    /// The most audit entries one statement deletes (<see cref="SystemSql.DeleteAgedAuditEntries"/>):
    /// a team's backlog goes a thousand at a time, each in a transaction of its own, so that no
    /// statement comes near the database's limit on one (30 seconds, the runner's login's).
    /// </summary>
    public const int MostAuditEntriesAStatement = 1000;

    /// <summary>
    /// The most statements of the deletion of audit entries a run sends a team: what is left of a
    /// team's backlog past them the next run takes, and the run says so, so that one team's
    /// backlog neither holds the teams after it nor runs the job past its time.
    /// </summary>
    public const int MostAuditStatementsATeam = 20;

    /// <summary>
    /// The deletion of audit entries past their 180 days (<see cref="SystemSql.DeleteAgedAuditEntries"/>),
    /// team by team (<see cref="TeamByTeamAsync"/>): at most <see cref="MostAuditEntriesAStatement"/>
    /// a statement, and the team's statement sent again while one deletes that many, at most
    /// <see cref="MostAuditStatementsATeam"/> times a team.
    /// </summary>
    /// <param name="cancel">Stops the deletion between two statements.</param>
    /// <returns>How many entries were deleted, how many teams ended each way, and how the deletion ended.</returns>
    public Task<Swept> DeleteAgedAuditEntriesAsync(CancellationToken cancel) =>
        TeamByTeamAsync(
            "audit entries past 180 days",
            SystemSql.DeleteAgedAuditEntries,
            new AtMost(MostAuditEntriesAStatement),
            MostAuditEntriesAStatement,
            Deleted,
            cancel
        );

    /// <summary>
    /// The support reader's entries whose hour ended over 180 days ago, deleted by the guard's
    /// function (Functions.cs), which answers how many. An entry holds the reader's login, a
    /// person's address, and the reason given, free text that may name a team's people. The role is
    /// given nothing on the entries: the age is the function's, and nothing this sends widens it.
    /// Not team by team: an entry's team is a bare id, and one whose team is purged stays all the
    /// same. No step updates or deletes an entry, the guard's read takes no lock, and one being
    /// added is no row the delete takes, so it waits only for another run's deletion. A call of the
    /// guard's, which the statement check refuses in a statement, so it goes by the way in as the
    /// web server's entry does (<see cref="Transaction.WayInAsync{TRow}"/>; #678).
    /// </summary>
    internal const string ForgetSupportEntries = "select guard.support_forget() as deleted";

    /// <summary>
    /// The deletion of the support reader's entries past their 180 days
    /// (<see cref="ForgetSupportEntries"/>): one call of the guard's function for every
    /// entry, in a transaction of its own, which gives up past <see cref="LongestWait"/> as every kind
    /// does and is left to the next run, and fails the run where it fails otherwise.
    /// </summary>
    /// <param name="cancel">Stops the deletion before it is sent.</param>
    /// <returns>How many entries were deleted, and how the deletion ended.</returns>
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

    /// <summary>
    /// A kind that goes team by team through the registry, by id: a statement a team, bound to it,
    /// in a transaction of its own. A team whose row another transaction holds past
    /// <see cref="LongestWait"/> is given up, and one whose statement fails otherwise is failed;
    /// either is left to the next run, and the next team is still done. Where the statement writes
    /// at most a given number of rows, it is sent again while it writes that many, at most
    /// <see cref="MostAuditStatementsATeam"/> times a team; a team left so is counted, and the rest
    /// of it is the next run's. Otherwise a run sends one statement a team. The teams are counted by
    /// how they ended, and none is named: the log holds no team's id.
    /// </summary>
    /// <param name="kind">What the rows are, in words for the run's log.</param>
    /// <param name="statement">The team's statement, which answers how many rows it wrote.</param>
    /// <param name="arguments">Its arguments, beside the team.</param>
    /// <param name="most">The most rows the statement writes; null where it is not bounded so.</param>
    /// <param name="done">What it does to each row, in the run's log.</param>
    /// <param name="cancel">Stops the kind between two statements.</param>
    /// <returns>
    /// How many rows the statements wrote, how many teams ended each way, and how the kind ended:
    /// failed where any team failed, or the registry could not be read; given up where any was;
    /// at the most where a team was left at its most statements.
    /// </returns>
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
            // The registry's next team could not be read: the teams after it wait for the next run.
            firstFailed ??= unread.Message;
            return Ended(SweepEnd.Failed);
        }
    }

    /// <summary>
    /// The operator's records past their ages, deleted by the guard's function (Functions.cs),
    /// which answers how many: an action's address a day after its approval or its touch's
    /// expiry; an action never approved 180 days after its touch expired, any other 180 days
    /// after its latest time; a ceremony and an enrolment a day after they expired; a session 180 days
    /// after it expired. An action holds a person's address, a team's name or a reason given; a
    /// session, a ceremony or an enrolment, a hash or a challenge. The role is given nothing on
    /// them: the ages are the function's, and nothing this sends widens them. Not team by team:
    /// they are no team's. A call of the guard's, which the statement check refuses in a
    /// statement, so it goes by the way in as the web server's entry does
    /// (<see cref="Transaction.WayInAsync{TRow}"/>; #674).
    /// </summary>
    internal const string ForgetOperatorRecords = "select guard.operator_forget() as deleted";

    /// <summary>
    /// The deletion of the operator's records past their ages (<see cref="ForgetOperatorRecords"/>):
    /// one call of the guard's function for every row, in a transaction of its own, which gives up
    /// past <see cref="LongestWait"/> as every kind does and is left to the next run, and fails the
    /// run where it fails otherwise. Two steps write rows it deletes: the master tool's enrolment
    /// (a session it ends, an enrolment it closes) and the operator-action command (an approved
    /// action it takes past its hour, and its address); the function takes the tables in their
    /// order, and a row one of them holds the run waits for at most its 200 ms, long before the
    /// database looks for a deadlock, so the step is never the one ended.
    /// </summary>
    /// <param name="cancel">Stops the deletion before it is sent.</param>
    /// <returns>How many rows were deleted, and how the deletion ended.</returns>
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

    /// <summary>What the clearing does to a row, in the run's log.</summary>
    private const string Cleared = "cleared";

    /// <summary>What the deletion of old audit entries does to a row, in the run's log.</summary>
    private const string Deleted = "deleted";

    /// <summary>A statement waited past <see cref="LongestWait"/> for a row another transaction held.</summary>
    private const string LockNotAvailable = "55P03";

    /// <summary>The database ended the statement to end a deadlock.</summary>
    private const string DeadlockDetected = "40P01";
}

/// <summary>How many of the operator's records the guard's function deleted (<see cref="SystemDatabase.ForgetOperatorRecords"/>).</summary>
internal sealed record OperatorForgotten(int Deleted);

/// <summary>How many of the support reader's entries the guard's function deleted (<see cref="SystemDatabase.ForgetSupportEntries"/>).</summary>
internal sealed record SupportForgotten(int Deleted);

/// <summary>How a kind of the sweep ended in a run.</summary>
public enum SweepEnd
{
    /// <summary>A statement found nothing of the kind due.</summary>
    NoneLeft,

    /// <summary>
    /// The run sent the most statements of a kind it sends (<see cref="SystemDatabase.MostOfAKind"/>;
    /// of ceremonies <see cref="SystemDatabase.MostCeremonies"/>), or of a team
    /// (<see cref="SystemDatabase.MostAuditStatementsATeam"/>); the next run goes on.
    /// </summary>
    Most,

    /// <summary>
    /// A statement waited for a row another transaction held, and gave up (or the database ended it
    /// to end a deadlock): the kind is left to the next run. Not a failure of the run.
    /// </summary>
    GaveUp,

    /// <summary>The database refused a statement, or could not be reached: the run fails.</summary>
    Failed,
}

/// <summary>One kind of row the sweep or the deletion of old audit entries deletes, or whose address the clearing clears, as a run left it.</summary>
/// <param name="Kind">What the rows are, in words for the run's log.</param>
/// <param name="Rows">How many went, or were cleared.</param>
/// <param name="End">How the kind ended.</param>
/// <param name="Why">Why it gave up or failed, as the data layer says it (<see cref="DatabaseException"/>); null where it did neither.</param>
/// <param name="Done">What was done to each row, in the run's log.</param>
/// <param name="Teams">How many teams ended each way, where the kind goes team by team; never which.</param>
public sealed record Swept(string Kind, int Rows, SweepEnd End, string? Why, string Done = "deleted", string? Teams = null)
{
    /// <summary>The kind as a line of the run's log.</summary>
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
